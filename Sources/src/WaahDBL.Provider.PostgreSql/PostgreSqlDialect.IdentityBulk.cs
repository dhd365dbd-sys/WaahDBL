using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// <b>PostgreSQL 的「批量插入并原子返回自增 Id」</b>（<see cref="IBulkInsertIdentityDialect"/>）。
    /// <para>
    /// 走 <c>INSERT INTO t (cols) VALUES (…), (…) RETURNING id</c> ——
    /// <b>不用</b> <c>COPY</c>（它不支持 <c>RETURNING</c>）。
    /// </para>
    /// <para>
    /// <b>顺序为什么可信</b>：真库实测 1000 行（含精度截断与重复值）
    /// <c>RETURNING</c> 顺序与 <c>VALUES</c> 逐行一致，0 错位
    /// （见 <c>PostgreSqlReturningOrderTests</c>）。
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect : IBulkInsertIdentityDialect
    {
        /// <inheritdoc />
        public IdentitySource IdentitySource
        {
            get { return IdentitySource.Native; }
        }

        /// <inheritdoc />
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
            if (connection == null)
            {
                throw new ArgumentNullException("connection");
            }

            if (columns == null || columns.Count == 0)
            {
                throw new ArgumentException("columns 不能为空。", "columns");
            }

            if (entities == null || entities.Count == 0)
            {
                throw new ArgumentException("entities 不能为空。", "entities");
            }

            if (identityColumn == null)
            {
                throw new ArgumentNullException("identityColumn");
            }

            string target = QualifiedTableName.Render(this, schema, tableName);

            // 1. 构造 INSERT … VALUES (…),(…) RETURNING <id>
            System.Text.StringBuilder sql = new System.Text.StringBuilder();
            sql.Append("INSERT INTO ").Append(target).Append(" (");

            for (int c = 0; c < columns.Count; c++)
            {
                if (c > 0)
                {
                    sql.Append(", ");
                }

                sql.Append(QuoteIdentifier(columns[c].ColumnName));
            }

            sql.Append(") VALUES ");

            int parameterIndex = 0;
            for (int e = 0; e < entities.Count; e++)
            {
                if (e > 0)
                {
                    sql.Append(", ");
                }

                sql.Append('(');
                for (int c = 0; c < columns.Count; c++)
                {
                    if (c > 0)
                    {
                        sql.Append(", ");
                    }

                    sql.Append("@p").Append(parameterIndex.ToString(CultureInfo.InvariantCulture));
                    parameterIndex++;
                }

                sql.Append(')');
            }

            sql.Append(" RETURNING ").Append(QuoteIdentifier(identityColumn.ColumnName));

            // 2. 执行并逐行读 Id
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = sql.ToString();
                command.Transaction = transaction;

                parameterIndex = 0;
                for (int e = 0; e < entities.Count; e++)
                {
                    for (int c = 0; c < columns.Count; c++)
                    {
                        object value = columns[c].Property.GetValue(entities[e], null);

                        // ★ D341/D342：与其它通道走同一个归一入口（uint / 窄整数 / ulong / DateTime.Kind / 值转换器）。
                        value = BulkValueNormalizer.Normalize(columns[c], value);

                        DbParameter parameter = command.CreateParameter();
                        parameter.ParameterName = "@p" + parameterIndex.ToString(CultureInfo.InvariantCulture);
                        parameter.Value = value ?? DBNull.Value;
                        command.Parameters.Add(parameter);
                        parameterIndex++;
                    }
                }

                List<long> ids = new List<long>(entities.Count);

                using (DbDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        ids.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
                    }
                }

                if (ids.Count != entities.Count)
                {
                    throw new InvalidOperationException(
                        "PostgreSQL RETURNING 返回了 " + ids.Count.ToString(CultureInfo.InvariantCulture)
                        + " 个 Id，但实体有 " + entities.Count.ToString(CultureInfo.InvariantCulture)
                        + " 个 —— 不能按位置回填。");
                }

                return ids;
            }
        }
    }
}
