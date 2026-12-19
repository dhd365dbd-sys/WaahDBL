using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>
    /// <b>SQLite 的「批量插入并原子返回自增 Id」</b>（<see cref="IBulkInsertIdentityDialect"/>）。
    /// <para>
    /// 走 <c>INSERT … VALUES (…),(…) RETURNING rowid</c> —— 与 PostgreSQL 同形。
    /// </para>
    /// <para>
    /// ★ <b>版本门禁</b>：<c>RETURNING</c> 是 <b>SQLite 3.35.0（2021-03）</b>才有的能力。
    /// 本实现<b>不降级</b>（不会退化成「只返回最后一个 <c>last_insert_rowid()</c>」那种
    /// 只在大批量下才出错的做法），版本不够就<b>构建期抛</b>。
    /// </para>
    /// </summary>
    public sealed partial class SqliteDialect : IBulkInsertIdentityDialect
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

            EnsureReturningSupported(connection);

            string target = QualifiedTableName.Render(this, schema, tableName);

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
                        "SQLite RETURNING 返回了 " + ids.Count.ToString(CultureInfo.InvariantCulture)
                        + " 个 Id，但实体有 " + entities.Count.ToString(CultureInfo.InvariantCulture)
                        + " 个 —— 不能按位置回填。");
                }

                return ids;
            }
        }

        /// <summary>
        /// <b>版本门禁</b>：<c>RETURNING</c> 需要 SQLite 3.35.0+。
        /// <para>
        /// 读 <c>sqlite_version()</c> 并比较 —— <b>不尝试降级</b>。
        /// 降级方案（<c>last_insert_rowid() - N + 1</c> 推算）只在单连接且连续分配时成立，
        /// 与 MySQL 的 <c>LAST_INSERT_ID()</c> 不同，SQLite 文档<b>没有</b>「simple insert 无间隙」的保证。
        /// </para>
        /// </summary>
        private static void EnsureReturningSupported(DbConnection connection)
        {
            string versionText;
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT sqlite_version()";
                object raw = command.ExecuteScalar();
                versionText = Convert.ToString(raw, CultureInfo.InvariantCulture);
            }

            Version current;
            if (!Version.TryParse(versionText, out current))
            {
                throw new NotSupportedException(
                    "无法解析 SQLite 版本号 [" + versionText + "]，不能确认是否支持 RETURNING"
                    + "（BulkConfig.ReturnIdentity = true 需要 SQLite 3.35.0+）。");
            }

            Version required = new Version(3, 35, 0);
            if (current < required)
            {
                throw new NotSupportedException(
                    "SQLite " + versionText + " 不支持 RETURNING（需要 3.35.0+，2021-03 发布），"
                    + "因此无法在批量插入时回写自增 Id（BulkConfig.ReturnIdentity = true）。"
                    + "出路：升级 SQLite；或改用 .Output(...) 的单条路径；"
                    + "或自行按业务键回查。");
            }
        }
    }
}
