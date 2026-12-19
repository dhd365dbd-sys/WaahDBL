using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// <b>MySQL 的「批量插入并回写自增 Id」</b>（<see cref="IBulkInsertIdentityDialect"/>，D353）。
    /// <para>
    /// ★ <b>这是五家里唯一 <see cref="IdentitySource.AfterQuery"/> 的实现</b> ——
    /// 不走返回子句（MySQL 没有 <c>RETURNING</c>），而是：
    /// </para>
    /// <list type="number">
    /// <item>用<b>单条多行</b> <c>VALUES</c> 插入（不能 <c>LOAD DATA</c>、不能 <c>INSERT … SELECT</c>）；</item>
    /// <item>同一会话读 <c>LAST_INSERT_ID()</c>（这条语句分配的<b>第一个</b>自增值）；</item>
    /// <item>逐个 <c>+1</c> 推算（第 i 行 = <c>第一个 + i</c>）。</item>
    /// </list>
    /// <para>
    /// <b>为什么推算可信</b>：MySQL 官方文档 §17.6.1.6 明确 ——
    /// </para>
    /// <quote>
    /// “If the only statements executing are <b>‘simple inserts’</b> where the number of rows
    /// to be inserted is known ahead of time, there are no gaps in the numbers generated
    /// for a single statement.”
    /// </quote>
    /// <para>
    /// 三种 <c>innodb_autoinc_lock_mode</c>（0 / 1 / 2）下都成立 ——
    /// <b>`bulk inserts`（<c>INSERT … SELECT</c> / <c>LOAD DATA</c>）才有间隙</b>，多行 <c>VALUES</c> 没有。
    /// </para>
    /// <para>
    /// ★ <b>与 <c>Native</c> 的语义差别（必须让调用方知道）</b>：Id 不是数据库"随结果一起返回"的，
    /// 而是「同一条语句分配 + 事后推算」—— 期间若有别的会话插入，它们的行<b>不会</b>混进本批
    /// （<c>LAST_INSERT_ID()</c> 是会话级的），但<b>「本批的 Id 集合连续」这个前提</b>是推算的基础。
    /// </para>
    /// </summary>
    public sealed partial class MySqlDialect : IBulkInsertIdentityDialect
    {
        /// <inheritdoc />
        public IdentitySource IdentitySource
        {
            get { return IdentitySource.AfterQuery; }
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

            // 1. 单条多行 VALUES —— 只有 "simple insert" 才保证单语句内无间隙。
            System.Text.StringBuilder sql = new System.Text.StringBuilder();
            sql.Append("INSERT INTO ").Append(target)
                .Append(" (");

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
                        value = BulkValueNormalizer.Normalize(columns[c], value);

                        DbParameter parameter = command.CreateParameter();
                        parameter.ParameterName = "@p" + parameterIndex.ToString(CultureInfo.InvariantCulture);
                        parameter.Value = value ?? DBNull.Value;
                        command.Parameters.Add(parameter);
                        parameterIndex++;
                    }
                }

                int affected = command.ExecuteNonQuery();

                if (affected != entities.Count)
                {
                    throw new InvalidOperationException(
                        "MySQL 批量插入影响行数（" + affected.ToString(CultureInfo.InvariantCulture)
                        + "）与实体数（" + entities.Count.ToString(CultureInfo.InvariantCulture)
                        + "）不一致 —— 无法推算 Id（可能被 IGNORE / 触发器干扰）。"
                        + "请用 .Output(...) 的单条路径，或按业务键回查。");
                }
            }

            // 2. 同会话读第一个 Id（必须紧跟上一条 INSERT，中间不能有别的 INSERT）。
            long first;
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT LAST_INSERT_ID()";
                command.Transaction = transaction;
                object raw = command.ExecuteScalar();

                if (raw == null || raw == DBNull.Value)
                {
                    throw new InvalidOperationException(
                        "MySQL 的 LAST_INSERT_ID() 返回 NULL —— 目标表的 "
                        + identityColumn.ColumnName + " 可能不是自增列。");
                }

                first = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
            }

            if (first <= 0)
            {
                throw new InvalidOperationException(
                    "MySQL 的 LAST_INSERT_ID() 返回 " + first.ToString(CultureInfo.InvariantCulture)
                    + "（应 > 0）—— 本次插入可能没有生成自增值。"
                    + "目标表的 " + identityColumn.ColumnName + " 是自增列吗？");
            }

            // 3. 步长：<c>auto_increment_increment</c> 默认 1，但<b>多主复制 / Galera 集群常设成 2、3</b>。
            //    ★ 不读它会<b>静默错 Id</b>：库分配 101,103,105…，而 first+i 给出 101,102,103… ——
            //    除第一行外全部错位，且 affected == Count 拦不住（D357）。
            long increment;
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT @@auto_increment_increment";
                command.Transaction = transaction;
                object rawStep = command.ExecuteScalar();

                if (rawStep == null || rawStep == DBNull.Value)
                {
                    throw new InvalidOperationException(
                        "读不到 MySQL 的 @@auto_increment_increment —— 无法推算自增 Id。"
                        + "请改用 .Output(...) 的单条路径。");
                }

                increment = Convert.ToInt64(rawStep, CultureInfo.InvariantCulture);
            }

            if (increment < 1)
            {
                throw new InvalidOperationException(
                    "MySQL 的 auto_increment_increment = " + increment.ToString(CultureInfo.InvariantCulture)
                    + "（应 >= 1）—— 会话配置异常，无法推算自增 Id。");
            }

            // 4. 推算：第 i 行 = first + i × 步长。
            //    「单语句内无间隙」是官方保证（§17.6.1.6），但**间隙为 0 不等于步长为 1** ——
            //    步长是会话可配的，必须按它算。
            List<long> ids = new List<long>(entities.Count);
            for (int i = 0; i < entities.Count; i++)
            {
                ids.Add(first + (i * increment));
            }

            return ids;
        }
    }
}
