using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// <b>Oracle 的「批量插入并原子返回自增 Id」</b>（<see cref="IBulkInsertIdentityDialect"/>）。
    /// <para>
    /// 走数组绑定 + <c>RETURNING id INTO :outIds</c> —— 输出参数也是一个数组，
    /// 长度等于实体数，顺序与绑定数组一致（Oracle 的数组绑定语义）。
    /// </para>
    /// <para>
    /// ★ <b>与 <see cref="OracleDialect.BulkInsert"/> 的关系</b>：SQL 形态、列数组、null 标记
    /// 全部复用（同一 partial 类里的私有方法），唯一区别是多一个输出参数。
    /// 这样两份实现的判据不会漂。
    /// </para>
    /// </summary>
    public sealed partial class OracleDialect : IBulkInsertIdentityDialect
    {
        /// <inheritdoc />
        public IdentitySource IdentitySource
        {
            get { return IdentitySource.Native; }
        }

        /// <inheritdoc />
        /// <remarks>
        /// Oracle 报 <see cref="BulkPath.MultiRowValues"/>：虽然走的是<b>数组绑定</b>（单条 INSERT
        /// 重复执行 N 次），但语义就是「逐行 INSERT + 逐行 RETURNING」，与多行 VALUES 同类；
        /// 它不是「灌临时表再合并」。用 <see cref="BulkPath.NativeBulk"/> 会让人以为是
        /// 原生批量通道（那是 <c>IBulkInsertDialect.BulkInsert</c> 的路径），本条路径并不经过它。
        /// </remarks>
        public BulkPath PathUsed
        {
            get { return BulkPath.MultiRowValues; }
        }

        /// <inheritdoc />
        public IReadOnlyList<long> BulkInsertReturningIdentity(
            DbConnection connection,
            DbTransaction transaction,
            string schema,
            string tableName,
            IList<ColumnInfo> columns,
            IList<object> entities,
            ColumnInfo identityColumn)
        {
            OracleConnection oracleConnection = connection as OracleConnection;
            if (oracleConnection == null)
            {
                throw new NotSupportedException(
                    "Oracle 方言的批量插入通道要求底层连接是 Oracle.ManagedDataAccess.Client.OracleConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 OracleConnection 作为连接工厂。",
                    "批量插入",
                    DialectName,
                    null);
            }

            if (identityColumn == null)
            {
                throw new ArgumentNullException("identityColumn");
            }

            if (entities == null || entities.Count == 0)
            {
                throw new ArgumentException("entities 不能为空。", "entities");
            }

            string target = RenderQualifiedTarget(schema, tableName);

            List<string> columnRefs = new List<string>(columns.Count);
            for (int i = 0; i < columns.Count; i++)
            {
                columnRefs.Add(QuoteIdentifier(columns[i].ColumnName));
            }

            const string outParameterName = ":outIds";

            string sql = "INSERT INTO " + target
                + " (" + string.Join(", ", columnRefs) + ")"
                + " VALUES (" + string.Join(", ", BuildParamNames(columns)) + ")"
                + " RETURNING " + QuoteIdentifier(identityColumn.ColumnName)
                + " INTO " + outParameterName;

            using (OracleCommand command = oracleConnection.CreateCommand())
            {
                command.CommandText = sql;
                command.BindByName = true;
                command.ArrayBindCount = entities.Count;

                if (transaction != null)
                {
                    command.Transaction = transaction as OracleTransaction;
                }

                // 输入：与 BulkInsert 逐字相同（列数组 + null 标记）。
                for (int c = 0; c < columns.Count; c++)
                {
                    ColumnInfo column = columns[c];
                    // ★ D358：必须与 <see cref="BuildColumnArray"/> 同口径取 <c>ProviderType</c>。
                    //   取 <c>ClrType</c> 时「string → byte[]」会按 <c>Varchar2</c> 绑定，
                    //   ODP.NET 把字节当十六进制文本解析 ⇒ ORA-24381 / ORA-01465（invalid hex number）。
                    OracleDbType dbType = ResolveOracleDbType(column.ProviderType);
                    Array values = BuildColumnArray(column, entities);

                    OracleParameter parameter = new OracleParameter(":" + column.ColumnName, dbType);
                    parameter.Value = values;
                    parameter.ArrayBindStatus = BuildBindStatus(column, entities);
                    command.Parameters.Add(parameter);
                }

                // 输出：RETURNING 的目标数组。
                OracleDbType identityDbType = ResolveOracleDbType(identityColumn.ClrType);
                OracleParameter outParameter = new OracleParameter(
                    outParameterName, identityDbType, ParameterDirection.Output);
                outParameter.Size = entities.Count;
                command.Parameters.Add(outParameter);

                command.ExecuteNonQuery();

                Array returned = outParameter.Value as Array;
                if (returned == null)
                {
                    throw new InvalidOperationException(
                        "Oracle 的 RETURNING … INTO 没有回填输出参数 —— 目标表的 "
                        + identityColumn.ColumnName + " 可能不是自增列。");
                }

                List<long> ids = new List<long>(returned.Length);
                for (int i = 0; i < returned.Length; i++)
                {
                    object item = returned.GetValue(i);

                    // ★ Oracle 的输出数组元素是 OracleDecimal（NUMBER 的驱动类型），
                    //   它不是 IConvertible —— 直接 Convert.ToInt64 会抛 InvalidCastException。
                    if (item is OracleDecimal)
                    {
                        item = ((OracleDecimal)item).Value;
                    }

                    ids.Add(Convert.ToInt64(item, CultureInfo.InvariantCulture));
                }

                if (ids.Count != entities.Count)
                {
                    throw new InvalidOperationException(
                        "Oracle RETURNING 返回了 " + ids.Count.ToString(CultureInfo.InvariantCulture)
                        + " 个 Id，但实体有 " + entities.Count.ToString(CultureInfo.InvariantCulture)
                        + " 个 —— 不能按位置回填。");
                }

                return ids;
            }
        }
    }
}
