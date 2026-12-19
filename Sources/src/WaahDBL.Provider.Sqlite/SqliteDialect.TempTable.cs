using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>SQLite 的临时表实现（<c>CREATE TEMP TABLE</c>）。</summary>
    public sealed partial class SqliteDialect : ITempTableDialect, ITempTableAsyncDialect
    {
        /// <summary>SQLite 的 DDL 在事务内可回滚，不存在隐式提交。</summary>
        bool ITempTableDialect.TempTableDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>SQLite 的 <c>AUTOINCREMENT</c> 允许显式插值，无需包裹。</summary>
        bool ITempTableDialect.NeedsIdentityInsertWrap
        {
            get { return false; }
        }

        string ITempTableDialect.MapTempTableName(string logicalName)
        {
            return logicalName;
        }

        /// <summary>临时表在 <c>temp</c> schema 里，引用时不需要限定。</summary>
        string ITempTableDialect.MapTempTableSchema(string entitySchema)
        {
            return null;
        }

        string ITempTableDialect.FormatTempTableRef(string mappedName, string schema)
        {
            return QuoteIdentifier(mappedName);
        }

        /// <summary>
        /// 建表：自增列要写成 <c>INTEGER PRIMARY KEY AUTOINCREMENT</c>（SQLite 只认这一种形态）。
        /// <para>
        /// 因此：<b>单个</b>自增主键列 ⇒ 内联写法；多列主键或非自增 ⇒ 普通列 + 表级 <c>PRIMARY KEY</c>。
        /// </para>
        /// </summary>
        string ITempTableDialect.RenderCreateTempTable(
            string mappedName, string schema, IReadOnlyList<ColumnInfo> columns,
            IList<IList<ColumnInfo>> uniqueConstraints)
        {
            ColumnInfo inlineIdentity = FindInlineAutoIncrement(columns);

            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE TEMP TABLE ").Append(QuoteIdentifier(mappedName)).Append(" (");

            for (int i = 0; i < columns.Count; i++)
            {
                ColumnInfo column = columns[i];
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(column.ColumnName)).Append(' ');

                if (object.ReferenceEquals(column, inlineIdentity))
                {
                    // SQLite 的唯一自增形态：必须是 INTEGER PRIMARY KEY AUTOINCREMENT。
                    sb.Append("INTEGER PRIMARY KEY AUTOINCREMENT");
                }
                else
                {
                    sb.Append(RenderColumnType(column));
                }
            }

            if (inlineIdentity == null)
            {
                List<ColumnInfo> keys = PrimaryKeys(columns);
                if (keys.Count > 0)
                {
                    sb.Append(", PRIMARY KEY (");
                    for (int i = 0; i < keys.Count; i++)
                    {
                        if (i > 0)
                        {
                            sb.Append(", ");
                        }

                        sb.Append(QuoteIdentifier(keys[i].ColumnName));
                    }

                    sb.Append(')');
                }
            }

            AppendUniqueConstraints(sb, uniqueConstraints);
            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>
        /// 追加表级唯一约束（匿名）。
        /// <para>
        /// 不能省：<c>ON CONFLICT (col)</c> 要求存在匹配的唯一约束，否则 SQLite 直接报
        /// <c>ON CONFLICT clause does not match any PRIMARY KEY or UNIQUE constraint</c>。
        /// </para>
        /// </summary>
        private void AppendUniqueConstraints(StringBuilder sb, IList<IList<ColumnInfo>> uniqueConstraints)
        {
            if (uniqueConstraints == null)
            {
                return;
            }

            for (int i = 0; i < uniqueConstraints.Count; i++)
            {
                IList<ColumnInfo> group = uniqueConstraints[i];
                if (group == null || group.Count == 0)
                {
                    continue;
                }

                sb.Append(", UNIQUE (");
                for (int j = 0; j < group.Count; j++)
                {
                    if (j > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append(QuoteIdentifier(group[j].ColumnName));
                }

                sb.Append(')');
            }
        }

        /// <summary>找出可作为 <c>INTEGER PRIMARY KEY AUTOINCREMENT</c> 的列（唯一自增列且是主键）。</summary>
        private static ColumnInfo FindInlineAutoIncrement(IReadOnlyList<ColumnInfo> columns)
        {
            ColumnInfo found = null;
            int identityCount = 0;

            for (int i = 0; i < columns.Count; i++)
            {
                if (!columns[i].IsIdentity)
                {
                    continue;
                }

                identityCount++;
                found = columns[i];
            }

            if (identityCount != 1 || found == null || !found.IsPrimary)
            {
                return null;
            }

            Type type = Nullable.GetUnderlyingType(found.ClrType) ?? found.ClrType;
            return type == typeof(int) || type == typeof(long) ? found : null;
        }

        /// <summary>
        /// SQLite 的类型亲和（type affinity）：只区分 INTEGER / REAL / TEXT / BLOB 四类。
        /// <para>显式 <c>ExplicitDbType</c> 优先（用户可自行指定，如 <c>NUMERIC</c>）。</para>
        /// </summary>
        private static string RenderColumnType(ColumnInfo column)
        {
            if (!string.IsNullOrEmpty(column.ExplicitDbType))
            {
                return column.ExplicitDbType;
            }

            // ★ D358：取 ProviderType（转换后的类型）—— 与取值处的转换器同口径。
            Type t = Nullable.GetUnderlyingType(column.ProviderType) ?? column.ProviderType;

            if (t == typeof(bool) || t == typeof(byte) || t == typeof(short)
                || t == typeof(int) || t == typeof(long))
            {
                return "INTEGER";
            }

            if (t == typeof(float) || t == typeof(double) || t == typeof(decimal))
            {
                return "REAL";
            }

            if (t == typeof(byte[]))
            {
                return "BLOB";
            }

            return "TEXT";
        }

        private static List<ColumnInfo> PrimaryKeys(IReadOnlyList<ColumnInfo> columns)
        {
            List<ColumnInfo> keys = new List<ColumnInfo>();
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i].IsPrimary)
                {
                    keys.Add(columns[i]);
                }
            }

            return keys;
        }

        string ITempTableDialect.RenderCreateTempIndex(
            string mappedName, string schema, string indexName, IReadOnlyList<ColumnInfo> columns)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE INDEX ").Append(QuoteIdentifier(indexName))
              .Append(" ON ").Append(QuoteIdentifier(mappedName)).Append(" (");

            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(columns[i].ColumnName));
            }

            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>幂等删除：<c>DROP TABLE IF EXISTS</c>。</summary>
        string ITempTableDialect.RenderDropTempTable(string mappedName, string schema)
        {
            // ★ 带 temp 限定：不加的话，临时表已被外部删掉时
            //   `DROP TABLE IF EXISTS "name"` 会落到 main 里的同名实体表上（SQLite 先找 temp、再找 main）。
            return "DROP TABLE IF EXISTS temp." + QuoteIdentifier(mappedName);
        }

        /// <summary>
        /// 探测临时表是否还在：只查 <c>sqlite_temp_master</c>（<c>temp</c> 库的元数据表）。
        /// <para>
        /// <b>不能查 <c>sqlite_master</c></b>：那是 <c>main</c> 库，查到的只可能是同名实体表 ——
        /// 临时表被删掉之后它照样返回一行，等于把最需要发现的情况判成「还在」。
        /// </para>
        /// </summary>
        bool ITempTableDialect.TempTableExists(DbConnection connection, string mappedName, string schema)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT COUNT(*) FROM sqlite_temp_master WHERE type = 'table' AND name = '"
                    + mappedName.Replace("'", "''") + "'";
                return Convert.ToInt32(command.ExecuteScalar()) > 0;
            }
        }
        async System.Threading.Tasks.Task<bool> ITempTableAsyncDialect.TempTableExistsAsync(
            DbConnection connection, string mappedName, string schema,
            System.Threading.CancellationToken cancellationToken)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT COUNT(*) FROM sqlite_temp_master WHERE type = 'table' AND name = '"
                    + mappedName.Replace("'", "''") + "'";
                object raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return Convert.ToInt32(raw) > 0;
            }
        }
    }
}
