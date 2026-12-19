using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>SQL Server 的临时表实现（<c>#name</c>）。</summary>
    public sealed partial class SqlServerDialect : ITempTableDialect, ITempTableAsyncDialect
    {
        /// <summary>
        /// 建/删临时表不是 DDL 式的隐式提交：<c>CREATE TABLE #t</c> 可随事务回滚。
        /// </summary>
        bool ITempTableDialect.TempTableDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>
        /// <c>true</c>：显式插自增列必须 <c>SET IDENTITY_INSERT ... ON/OFF</c> 包裹。
        /// 实测不包裹会抛 <c>Cannot insert explicit value for identity column</c>。
        /// </summary>
        bool ITempTableDialect.NeedsIdentityInsertWrap
        {
            get { return true; }
        }

        /// <summary>SQL Server 的临时表靠 <c>#</c> 前缀识别；用户已写 <c>#</c> 则不重复加。</summary>
        string ITempTableDialect.MapTempTableName(string logicalName)
        {
            return logicalName.StartsWith("#", StringComparison.Ordinal) ? logicalName : "#" + logicalName;
        }

        /// <summary>
        /// 返回 <c>null</c>：<c>#t</c> <b>不能</b>带 schema（<c>[dbo].[#t]</c> 会报对象名无效）。
        /// </summary>
        string ITempTableDialect.MapTempTableSchema(string entitySchema)
        {
            return null;
        }

        string ITempTableDialect.FormatTempTableRef(string mappedName, string schema)
        {
            // 名字加引用符仍然有效（实测 [ #t ] 可建可查），保持与其他表一致的引用风格。
            return QuoteIdentifier(mappedName);
        }

        /// <summary>建表：列类型沿用实体的列渲染，自增列加 <c>IDENTITY(1,1)</c>，主键与唯一约束用表级约束（不命名）。</summary>
        string ITempTableDialect.RenderCreateTempTable(
            string mappedName, string schema, IReadOnlyList<ColumnInfo> columns,
            IList<IList<ColumnInfo>> uniqueConstraints)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE TABLE ").Append(QuoteIdentifier(mappedName)).Append(" (");

            for (int i = 0; i < columns.Count; i++)
            {
                ColumnInfo column = columns[i];
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(column.ColumnName))
                  .Append(' ').Append(RenderColumnType(column));

                if (column.IsIdentity)
                {
                    // 保留自增：用户明确要求「identity + 主键可以接受」。
                    // 显式插入时由核心层用 SET IDENTITY_INSERT 包裹（见 NeedsIdentityInsertWrap）。
                    sb.Append(" IDENTITY(1,1)");
                }
            }

            AppendPrimaryKey(sb, columns);
            AppendUniqueConstraints(sb, uniqueConstraints);
            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>
        /// 追加表级唯一约束（匿名）。
        /// <para>
        /// 不能省：<c>UPSERT</c> 与 PG/SQLite 的 <c>ON CONFLICT (col)</c> 都要求库里真有唯一约束，
        /// 否则一个是语法报错、一个是「静默插入第二行」（MySQL）。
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

        /// <summary>
        /// 追加表级主键（<b>不命名</b>：临时表的具名约束在 tempdb 里跨会话共享名字，容易撞）。
        /// </summary>
        private void AppendPrimaryKey(StringBuilder sb, IReadOnlyList<ColumnInfo> columns)
        {
            List<ColumnInfo> keys = new List<ColumnInfo>();
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i].IsPrimary)
                {
                    keys.Add(columns[i]);
                }
            }

            if (keys.Count == 0)
            {
                return;
            }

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

        /// <summary>
        /// 幂等删除：<c>IF OBJECT_ID('tempdb..#t') IS NOT NULL DROP TABLE [#t]</c>。
        /// <para>
        /// 不用 <c>DROP TABLE IF EXISTS</c>：那是 SQL Server 2016+ 的语法，
        /// <c>OBJECT_ID</c> 判断在更早版本也能用（兼容性优先）。
        /// </para>
        /// </summary>
        string ITempTableDialect.RenderDropTempTable(string mappedName, string schema)
        {
            return "IF OBJECT_ID(" + TempNameLiteral(mappedName) + ") IS NOT NULL DROP TABLE "
                + QuoteIdentifier(mappedName);
        }

        /// <summary>
        /// 探测 <c>#tmp</c> 是否还在：<c>#</c> 表住在 <c>tempdb</c> 且只对<b>本会话</b>可见，
        /// <c>OBJECT_ID('tempdb..#t')</c> 是唯一既准又便宜的判据（它不在 <c>INFORMATION_SCHEMA</c> 里）。
        /// </summary>
        bool ITempTableDialect.TempTableExists(DbConnection connection, string mappedName, string schema)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT CASE WHEN OBJECT_ID(" + TempNameLiteral(mappedName) + ") IS NULL THEN 0 ELSE 1 END";
                return Convert.ToInt32(command.ExecuteScalar()) == 1;
            }
        }
        /// <summary>
        /// 把临时表名写成 SQL Server 的<b>字符串字面量</b>：<c>'tempdb..#t'</c>（P46）。
        /// <para>
        /// <b>为什么需要单独一个方法</b>：临时表名在两类位置出现，规则<b>不同</b> ——
        /// <list type="bullet">
        /// <item><b>标识符位置</b>（<c>DROP TABLE [#t]</c>）：走 <see cref="QuoteIdentifier"/>，
        /// <c>[</c> <c>]</c> 把名字包住，名字里的引号不影响解析；</item>
        /// <item><b>字符串字面量位置</b>（<c>OBJECT_ID('tempdb..#t')</c>）：<b>单引号必须翻倍</b>，
        /// 而标识符引用在这里<b>完全不适用</b>。</item>
        /// </list>
        /// 两者混为一谈就是漏洞：名里带 <c>'</c> 时字面量会被提前闭合，
        /// 后面拼进去的文本就变成 SQL。入口（<c>db.TempTable&lt;T&gt;(名字)</c>）已经用
        /// <c>IdentifierGuard.EnsureLogicalName</c> 挡住了这类名字，但
        /// <see cref="ITempTableDialect"/> 是<b>公开接口</b> —— 直接调用它的人（第三方 provider /
        /// 诊断脚本）不受那道守卫保护，所以这一层必须自己转义。
        /// </para>
        /// <para>
        /// ★ 五个出口（<c>RenderDropTempTable</c> / <c>TempTableExists</c> 同步 / 异步 /
        /// 两份 staging 的 <c>RenderDropStagingTable</c>）此前各写了一遍字符串拼接，
        /// 于是「四份没转义、一份（Oracle 的探测）转了」—— 又是同一不变式多出口。
        /// 现在收成一个方法，改一处即全改。
        /// </para>
        /// </summary>
        /// <param name="mappedName">映射后的临时表名（可能是裸名，也可能已带 <c>#</c>）。</param>
        /// <returns>形如 <c>'tempdb..#t'</c> 的字面量（内部单引号已翻倍）。</returns>
        private static string TempNameLiteral(string mappedName)
        {
            string bare = mappedName.StartsWith("#", StringComparison.Ordinal) ? mappedName : "#" + mappedName;
            return "'tempdb.." + bare.Replace("'", "''") + "'";
        }

        async System.Threading.Tasks.Task<bool> ITempTableAsyncDialect.TempTableExistsAsync(
            DbConnection connection, string mappedName, string schema,
            System.Threading.CancellationToken cancellationToken)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT CASE WHEN OBJECT_ID(" + TempNameLiteral(mappedName) + ") IS NULL THEN 0 ELSE 1 END";
                object raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return Convert.ToInt32(raw) == 1;
            }
        }
    }
}
