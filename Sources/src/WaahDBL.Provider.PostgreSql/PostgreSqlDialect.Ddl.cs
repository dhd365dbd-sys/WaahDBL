using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 的 DDL 渲染（D364）：<c>CREATE / DROP TABLE</c>、加删改列、建删索引。
    /// <para>
    /// <b>改列是多条语句</b>：类型（<c>ALTER COLUMN … TYPE</c>）、可空（<c>SET / DROP NOT NULL</c>）、
    /// 默认值（<c>SET DEFAULT</c>）各是一条。PostgreSQL 的 DDL 在事务内可回滚，
    /// 调用方需要原子性时自己用事务包住。
    /// </para>
    /// <para>
    /// <b><c>DefaultSql</c> 为 null 时不动已有默认值</b>：显式传值才 <c>SET DEFAULT</c>，
    /// 不传就保持原样（本库没有「删默认值」的重载，需要时用 <c>db.Ado</c>）。
    /// </para>
    /// <para>
    /// 注释走独立语句 <c>COMMENT ON TABLE / COLUMN</c>（不限 schema 是否给，给了就全限定）。
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect : IDdlDialect
    {
        /// <inheritdoc />
        public IList<string> RenderCreateTable(DdlTable table)
        {
            return RenderCreateTableCore(table, false);
        }

        /// <inheritdoc />
        /// <remarks>
        /// PostgreSQL 原生支持 <c>CREATE TABLE IF NOT EXISTS</c> 与 <c>CREATE INDEX IF NOT EXISTS</c>，
        /// 都是单条语句、不需要条件块。
        /// <para>
        /// <b>注释会被覆盖</b>：<c>COMMENT ON</c> 本身是「设成这个值」的覆盖语义，
        /// 表已存在时它仍会执行并改写已有注释。这是 PostgreSQL 的语法事实，不是本库的取舍 ——
        /// 要「表已存在就一点都别动」，请先自己判存在再决定要不要调用。
        /// </para>
        /// <para>
        /// <b><c>IF NOT EXISTS</c> 只按名字判</b>：同 schema 下若已有<b>同名但属于别的表</b>的索引，
        /// PostgreSQL 会跳过并只发一个 NOTICE（不报错），不会建到当前表上。
        /// </para>
        /// </remarks>
        public IList<string> RenderCreateTableIfNotExists(DdlTable table)
        {
            return RenderCreateTableCore(table, true);
        }

        private IList<string> RenderCreateTableCore(DdlTable table, bool ifNotExists)
        {
            DdlDefinitionGuard.ValidateTable(table, Name);

            List<string> statements = new List<string>();
            StringBuilder sb = new StringBuilder();
            sb.Append(ifNotExists ? "CREATE TABLE IF NOT EXISTS " : "CREATE TABLE ")
              .Append(QualifiedTableName.Render(this, table.Schema, table.Name))
              .Append(" (");

            for (int i = 0; i < table.Columns.Count; i++)
            {
                sb.Append(i == 0 ? "\r\n    " : ",\r\n    ");
                AppendColumnDefinition(sb, table.Columns[i]);
            }

            AppendPrimaryKey(sb, table);
            AppendUniqueConstraints(sb, table);
            AppendForeignKeys(sb, table);
            AppendCheckConstraints(sb, table);

            sb.Append("\r\n)");
            statements.Add(sb.ToString());

            string target = QualifiedTableName.Render(this, table.Schema, table.Name);
            if (!string.IsNullOrEmpty(table.Comment))
            {
                statements.Add("COMMENT ON TABLE " + target + " IS '" + EscapeLiteral(table.Comment) + "'");
            }

            for (int i = 0; i < table.Columns.Count; i++)
            {
                DdlColumn column = table.Columns[i];
                if (!string.IsNullOrEmpty(column.Comment))
                {
                    statements.Add("COMMENT ON COLUMN " + target + "." + QuoteIdentifier(column.Name)
                        + " IS '" + EscapeLiteral(column.Comment) + "'");
                }
            }

            if (table.Indexes != null)
            {
                for (int i = 0; i < table.Indexes.Count; i++)
                {
                    statements.Add(ifNotExists
                        ? RenderCreateIndexIfNotExists(table.Schema, table.Name, table.Indexes[i])
                        : RenderCreateIndex(table.Schema, table.Name, table.Indexes[i]));
                }
            }

            return statements;
        }

        /// <inheritdoc />
        public string RenderDropTable(string schema, string table)
        {
            return "DROP TABLE " + QualifiedTableName.Render(this, schema, table);
        }

        /// <inheritdoc />
        public string RenderDropTableIfExists(string schema, string table)
        {
            return "DROP TABLE IF EXISTS " + QualifiedTableName.Render(this, schema, table);
        }

        /// <inheritdoc />
        public IList<string> RenderAddColumn(string schema, string table, DdlColumn column)
        {
            DdlDefinitionGuard.ValidateColumn(column, Name);
            ColumnFeatureGuard.ValidatePosition(this, column, false);

            List<string> statements = new List<string>();
            StringBuilder sb = new StringBuilder();
            sb.Append("ALTER TABLE ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" ADD COLUMN ");
            AppendColumnDefinition(sb, column);
            statements.Add(sb.ToString());

            if (!string.IsNullOrEmpty(column.Comment))
            {
                statements.Add("COMMENT ON COLUMN "
                    + QualifiedTableName.Render(this, schema, table) + "." + QuoteIdentifier(column.Name)
                    + " IS '" + EscapeLiteral(column.Comment) + "'");
            }

            return statements;
        }

        /// <inheritdoc />
        public string RenderDropColumn(string schema, string table, string column, bool cascade)
        {
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP COLUMN " + QuoteIdentifier(column) + (cascade ? " CASCADE" : string.Empty);
        }

        /// <inheritdoc />
        public IList<string> RenderAlterColumn(string schema, string table, DdlColumn column)
        {
            DdlDefinitionGuard.ValidateColumn(column, Name);
            ThrowIfDefaultConstraintNameUnsupported(column);
            ColumnFeatureGuard.ValidateConvertUsing(this, column, true);

            if (column.IsIdentity)
            {
                throw new WaahDBL.NotSupportedException(
                    "改列不支持增删自增属性：ALTER COLUMN 只处理类型 / 可空 / 默认值。"
                    + "自增请用 db.Ddl.AddIdentity / DropIdentity（D386）。",
                    "DDL.ALTER COLUMN",
                    Name,
                    null);
            }

            string target = QualifiedTableName.Render(this, schema, table);
            List<string> statements = new List<string>();

            statements.Add("ALTER TABLE " + target + " ALTER COLUMN " + QuoteIdentifier(column.Name)
                + " TYPE " + RenderDdlType(column)
                + (string.IsNullOrEmpty(column.ConvertUsing)
                    ? string.Empty
                    : " USING " + column.ConvertUsing));
            statements.Add("ALTER TABLE " + target + " ALTER COLUMN " + QuoteIdentifier(column.Name)
                + (column.IsNullable ? " DROP NOT NULL" : " SET NOT NULL"));

            if (!string.IsNullOrEmpty(column.DefaultSql))
            {
                statements.Add("ALTER TABLE " + target + " ALTER COLUMN " + QuoteIdentifier(column.Name)
                    + " SET DEFAULT " + column.DefaultSql);
            }

            return statements;
        }

        // ───────────────── 表结构变更（D386） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>CREATE TABLE [IF NOT EXISTS] t AS SELECT …</c>。
        /// <b>CTAS 不复制 NOT NULL 与默认值</b>（真库实测：只给 id 插入时 v 为 NULL、插 NULL 成功），
        /// 也不复制索引 —— 这是 PG 的行为，不是本库省略。
        /// </remarks>
        public string RenderCreateTableAs(string schema, string table, string selectSql, bool ifNotExists)
        {
            return "CREATE TABLE " + (ifNotExists ? "IF NOT EXISTS " : string.Empty)
                + QualifiedTableName.Render(this, schema, table) + " AS " + selectSql;
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>CREATE TABLE t (LIKE src INCLUDING ALL)</c>：默认值、NOT NULL、约束、索引、注释、
        /// 生成列、标识列都跟过来。<b>索引与主键会被改名</b>（真库实测：<c>ix_src_v</c> →
        /// <c>t_v_idx</c>）—— PG 的索引名是 schema 级唯一，不能沿用源表名字。
        /// <b>外键不复制</b>（真库实测）。
        /// </remarks>
        public string RenderCreateTableLike(string schema, string table, string sourceSchema, string sourceTable)
        {
            return "CREATE TABLE " + QualifiedTableName.Render(this, schema, table)
                + " (LIKE " + QualifiedTableName.Render(this, sourceSchema, sourceTable) + " INCLUDING ALL)";
        }

        /// <inheritdoc />
        /// <remarks>
        /// 只给 <c>START WITH</c> / <c>INCREMENT BY</c> 中真正给了的那些，
        /// 不给就整段括号省略（<c>IDENTITY</c> 的默认是 (1,1)）。
        /// <b>列必须已经 NOT NULL</b>，否则真库 55000。
        /// </remarks>
        public string RenderAddIdentity(string schema, string table, string column, long? seed, long? increment)
        {
            string sql = "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ALTER COLUMN " + QuoteIdentifier(column) + " ADD GENERATED BY DEFAULT AS IDENTITY";

            if (!seed.HasValue && !increment.HasValue)
            {
                return sql;
            }

            sql += " (";
            if (seed.HasValue)
            {
                sql += "START WITH " + seed.Value;
            }

            if (seed.HasValue && increment.HasValue)
            {
                sql += " ";
            }

            if (increment.HasValue)
            {
                sql += "INCREMENT BY " + increment.Value;
            }

            return sql + ")";
        }

        /// <inheritdoc />
        public string RenderDropIdentity(string schema, string table, string column)
        {
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ALTER COLUMN " + QuoteIdentifier(column) + " DROP IDENTITY";
        }

        /// <inheritdoc />
        /// <remarks>
        /// PostgreSQL 没有 <c>SET UNUSED</c>：它只有"删掉"和"留着"两种状态，没有中间态。
        /// 想让业务不再看见该列又要保留数据，那是 <c>RENAME COLUMN</c> 的活。
        /// </remarks>
        public string RenderSetColumnUnused(string schema, string table, string column)
        {
            throw new WaahDBL.NotSupportedException(
                "PostgreSQL 没有 SET UNUSED（只有 DROP COLUMN，没有「标记未使用」的中间态，"
                + "也没有「清空未使用列」这一步）。要停止使用某列：改名（RENAME COLUMN）保留数据，"
                + "或 DROP COLUMN [CASCADE] 直接删。",
                "DDL.UNUSED",
                Name,
                null);
        }

        // ───────────────── 改 / 删默认值（D379） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// PostgreSQL 的默认值存在 <c>pg_attrdef</c>，<b>不是具名对象</b> ——
        /// 所以这里不接受约束名（给了就抛，见 <see cref="ThrowIfDefaultConstraintNameGiven"/>）。
        /// 一条语句即可：<c>ALTER COLUMN … SET DEFAULT</c> <b>覆盖</b>旧值，不必先删。
        /// </remarks>
        public string RenderSetColumnDefault(
            string schema, string table, string column, string defaultSql, string constraintName)
        {
            ThrowIfDefaultConstraintNameGiven(constraintName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ALTER COLUMN " + QuoteIdentifier(column) + " SET DEFAULT " + defaultSql;
        }

        /// <inheritdoc />
        /// <remarks>原生 <c>DROP DEFAULT</c>：只去掉默认值，类型 / 可空 / 已有数据都不动。</remarks>
        public string RenderDropColumnDefault(
            string schema, string table, string column, string constraintName)
        {
            ThrowIfDefaultConstraintNameGiven(constraintName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ALTER COLUMN " + QuoteIdentifier(column) + " DROP DEFAULT";
        }

        /// <summary>
        /// 默认值在 PostgreSQL 里没有名字（<c>pg_attrdef</c> 一行，不是 <c>pg_constraint</c> 的对象），
        /// 给了名字就要抛 —— 静默丢掉等于让调用方以为建出了一个能 <c>DROP CONSTRAINT</c> 的对象。
        /// </summary>
        private void ThrowIfDefaultConstraintNameGiven(string constraintName)
        {
            if (string.IsNullOrEmpty(constraintName))
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "PostgreSQL 的默认值不是可命名对象（存在 pg_attrdef，不是 pg_constraint），"
                + "SetColumnDefault / DropColumnDefault 不接受约束名（给的是 \"" + constraintName + "\"）。"
                + "去掉名字即可：改默认值用 ALTER COLUMN … SET DEFAULT，删默认值用 DROP DEFAULT，"
                + "两句都不需要名字。",
                "DDL.DEFAULT",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <see cref="DdlIndex.Online"/> ⇒ <c>CREATE INDEX CONCURRENTLY</c>（D382）。
        /// <para>
        /// <b>两个后果必须由调用方承担</b>：① 该语句<b>不能在事务块内</b>执行（<c>25001</c>）；
        /// ② 失败会留下 <b>INVALID 索引</b> —— 存在但不可用、不报错、查询不走它，
        /// 只能事后查 <c>pg_index.indisvalid</c> 再 <c>DROP</c> 重建。
        /// 本库只发语句，不做校验（多一次往返、且失败时已经晚了）。
        /// </para>
        /// </remarks>
        public string RenderCreateIndex(string schema, string table, DdlIndex index)
        {
            return RenderCreateIndexCore(schema, table, index, false);
        }

        /// <inheritdoc />
        /// <remarks>
        /// PostgreSQL 9.5+ 原生 <c>CREATE INDEX IF NOT EXISTS</c>（本项目基线 16/17）。
        /// <para>
        /// <b>只按名字判、不看表</b>：同 schema 下若已有同名索引（哪怕在别的表上），
        /// 这条语句会跳过并只发 NOTICE，不会报错、也不会建到当前表 —— 与 SQL Server 的
        /// 「名字 + object_id 双条件」不同。要严格按表判断，请用 <c>db.Schema.IndexExists</c>。
        /// </para>
        /// </remarks>
        public string RenderCreateIndexIfNotExists(string schema, string table, DdlIndex index)
        {
            return RenderCreateIndexCore(schema, table, index, true);
        }

        /// <summary>
        /// 建索引的唯一拼装路径（D376）：普通与幂等两个出口只差一个 <c>IF NOT EXISTS</c>。
        /// <para>
        /// <b>为什么必须收口成一份</b>：此前这两个方法各拼一遍 <c>CREATE … INDEX …</c>。
        /// 加 <c>INCLUDE</c> / <c>WHERE</c> 时若只改普通出口，幂等出口会<b>静默建出另一条索引</b>
        /// —— 语句成功、索引也在，但覆盖列与谓词都没了。这正是 P-01「多出口只修一处」。
        /// </para>
        /// </summary>
        private string RenderCreateIndexCore(string schema, string table, DdlIndex index, bool ifNotExists)
        {
            DdlDefinitionGuard.ValidateIndex(index, Name);
            // PG 有 USING 方法、没有聚簇控制（Clustered 是 SS 的概念）。
            IndexFeatureGuard.Validate(this, index, true, false);

            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE ");
            if (index.IsUnique)
            {
                sb.Append("UNIQUE ");
            }

            // D382：CONCURRENTLY 的位置是 CREATE [UNIQUE] INDEX [CONCURRENTLY] [IF NOT EXISTS] ——
            // 在 IF NOT EXISTS 之前，两个都写时顺序不能反。
            if (ifNotExists)
            {
                sb.Append(index.Online ? "INDEX CONCURRENTLY IF NOT EXISTS " : "INDEX IF NOT EXISTS ");
            }
            else
            {
                sb.Append(index.Online ? "INDEX CONCURRENTLY " : "INDEX ");
            }

            sb.Append(QuoteIdentifier(index.Name));
            sb.Append(" ON ").Append(QualifiedTableName.Render(this, schema, table));

            // D383：USING 的位置是 ON <表> [USING <方法>] (<键>) —— 在列清单之前、表名之后。
            //   默认方法（btree）不写，那是噪音；写了别的就必须写明。
            //   方法名只经 DdlDefinitionGuard.IsIdentifier 形态校验（允许扩展注册的方法）。
            if (!string.IsNullOrEmpty(index.Method))
            {
                sb.Append(" USING ").Append(index.Method);
            }

            sb.Append(" (").Append(IndexColumnRenderer.Join(
                this, index.Columns, IndexExpressionSyntax.Parenthesized, false)).Append(')');

            // INCLUDE 必须在 WHERE 之前：PostgreSQL 的语法是
            //   CREATE INDEX … ON t (键) INCLUDE (覆盖列) WHERE 谓词
            AppendIndexInclude(sb, index);
            AppendIndexFilter(sb, index);
            return sb.ToString();
        }

        /// <summary>
        /// <c>INCLUDE (…)</c> 片段（D376，PostgreSQL 11+ 才有）。列名按引用符包住，
        /// 顺序照给定顺序（目录里的 <c>indkey</c> 也是这个顺序）。
        /// </summary>
        private void AppendIndexInclude(StringBuilder sb, DdlIndex index)
        {
            if (index.IncludeColumns == null || index.IncludeColumns.Count == 0)
            {
                return;
            }

            sb.Append(" INCLUDE (");
            for (int i = 0; i < index.IncludeColumns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(index.IncludeColumns[i]));
            }

            sb.Append(')');
        }

        /// <summary>
        /// <c>WHERE …</c> 片段（D376，部分索引）。<b>原样拼原文</b>，不解析、不加引用符。
        /// </summary>
        private static void AppendIndexFilter(StringBuilder sb, DdlIndex index)
        {
            if (index.Filter == null)
            {
                return;
            }

            sb.Append(" WHERE ").Append(index.Filter);
        }

        /// <inheritdoc />
        /// <remarks>
        /// PostgreSQL 的索引是 <b>schema 级</b>对象：<c>ALTER INDEX &lt;schema&gt;.&lt;索引&gt; RENAME TO …</c>，
        /// 语句里<b>不出现表名</b>（<paramref name="table"/> 只为接口对齐）。
        /// </remarks>
        public string RenderRenameIndex(string schema, string table, string indexName, string newName)
        {
            DdlDefinitionGuard.ValidateIndexRename(indexName, newName);
            return "ALTER INDEX " + QualifiedIndexName(schema, indexName)
                + " RENAME TO " + QuoteIdentifier(newName);
        }

        /// <inheritdoc />
        public string RenderDropIndex(string schema, string table, string indexName)
        {
            return RenderDropIndexCore(schema, indexName, false);
        }

        /// <inheritdoc />
        /// <remarks>
        /// PostgreSQL 9.2+ 原生 <c>DROP INDEX IF EXISTS</c>（本项目基线 16/17）。
        /// <para>
        /// 与普通删索引只差一个 <c>IF EXISTS</c>，所以两者收口到同一个拼装函数（P-01）：
        /// 全限定规则（给了 schema 就必须带上）只写一遍。
        /// </para>
        /// <para>
        /// <b>只按名字判、不看表</b>：同 schema 下没有这个索引就跳过并发 NOTICE；
        /// 要严格按表判断，请用 <c>db.Schema.IndexExists</c>。
        /// </para>
        /// </remarks>
        public string RenderDropIndexIfExists(string schema, string table, string indexName)
        {
            return RenderDropIndexCore(schema, indexName, true);
        }

        /// <summary>
        /// 删索引的唯一拼装路径（D380）：普通与幂等两个出口只差一个 <c>IF EXISTS</c>。
        /// </summary>
        private string RenderDropIndexCore(string schema, string indexName, bool ifExists)
        {
            return (ifExists ? "DROP INDEX IF EXISTS " : "DROP INDEX ")
                + QualifiedIndexName(schema, indexName);
        }

        /// <summary>
        /// 索引的限定名（D383）：<b>给了 schema 就必须带上</b>。
        /// <para>
        /// <b>为什么收口成一份</b>：<c>DELETE</c> / <c>REINDEX</c> / <c>COMMENT ON</c> /
        /// <c>ALTER INDEX … RENAME</c> 四类语句都按 <b>schema 级对象</b>定位索引，走的都是
        /// <c>search_path</c>。此前改名与删索引各写了一份同样的三元判断，D383 又要加两个出口 ——
        /// 再复制一次就是四份，其中任何一份漏掉 schema 都会变成「关系不存在」的运行期错误
        /// （真库实测：<c>REINDEX INDEX "ix"</c> 报 <c>42P01</c>，加上 schema 立刻成功）。
        /// </para>
        /// <para>
        /// 调用方没给 schema 时退回裸名（此时依赖 <c>search_path</c>，那是调用方自己的选择）。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="indexName">索引名（裸名）。</param>
        /// <returns>引用符包住的限定名。</returns>
        private string QualifiedIndexName(string schema, string indexName)
        {
            return string.IsNullOrEmpty(schema)
                ? QuoteIdentifier(indexName)
                : QuoteIdentifier(schema) + "." + QuoteIdentifier(indexName);
        }

        // ───────────────── 索引重建与注释（D383） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>REINDEX INDEX &lt;索引&gt;</c>。<b>索引名必须全限定</b> —— 真库实测裸名报
        /// <c>42P01</c>（<c>search_path</c> 里没有测试 schema）。
        /// <para>
        /// <b>不发 <c>CONCURRENTLY</c></b>：那是另一个语义（不阻塞 DML，但不能在事务块内、
        /// 失败会留下 INVALID 索引），而重建的常见场景恰恰是「修一个坏索引」——
        /// 那时并发重建只会更慢且更容易再失败。要并发重建请用 <c>db.Ado</c> 发原句。
        /// </para>
        /// <para>
        /// 重建期间该索引<b>不可用</b>（锁表），这是 <c>REINDEX</c> 的定义，不是本库的取舍。
        /// </para>
        /// </remarks>
        public string RenderRebuildIndex(string schema, string table, string indexName)
        {
            return "REINDEX INDEX " + QualifiedIndexName(schema, indexName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>COMMENT ON INDEX</c> 是覆盖式赋值（不存在的直接写、已存在的直接换），
        /// 所以不需要 <c>IF EXISTS</c>；清空写 <c>IS NULL</c>。
        /// <para>
        /// 与 <see cref="RenderRebuildIndex"/> 共用 <see cref="QualifiedIndexName"/>：
        /// 同样必须全限定，裸名报「关系不存在」（真库实测）。
        /// </para>
        /// </remarks>
        public string RenderSetIndexComment(string schema, string table, string indexName, string comment)
        {
            return "COMMENT ON INDEX " + QualifiedIndexName(schema, indexName)
                + " IS " + RenderCommentValue(comment);
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>PG 不会替你补 NOT NULL</b>：目标列可空时这条语句直接报
        /// 「column … contains null values」或「must be NOT NULL」，本库不预检。
        /// </remarks>
        public string RenderAddPrimaryKey(string schema, string table, IList<string> columns, string constraintName)
        {
            DdlDefinitionGuard.ValidatePrimaryKeyColumns(columns, table);
            string name = DdlDefinitionGuard.ResolvePrimaryKeyName(table, constraintName);

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ADD CONSTRAINT " + QuoteIdentifier(name)
                + " PRIMARY KEY (" + JoinColumns(columns) + ")";
        }

        /// <inheritdoc />
        public string RenderDropPrimaryKey(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.ResolvePrimaryKeyName(table, constraintName);

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CONSTRAINT " + QuoteIdentifier(name);
        }

        // ───────────────── 事后增删其他约束（D373） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// 默认名 <c>UQ_&lt;表&gt;_&lt;首列&gt;</c>，与建表口同一口径。
        /// <b>PG 会把超过 63 字节的标识符静默截断</b> —— 长名字在加的时候成功、
        /// 按原名删时才会报「约束不存在」；需要超长名字请自行缩短。
        /// </remarks>
        public string RenderAddUniqueConstraint(string schema, string table, IList<string> columns, string constraintName)
        {
            DdlDefinitionGuard.ValidateConstraintColumns(columns, table, "加唯一约束");
            string name = DdlDefinitionGuard.ResolveUniqueConstraintName(table, columns, constraintName);

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ADD CONSTRAINT " + QuoteIdentifier(name)
                + " UNIQUE (" + JoinColumns(columns) + ")";
        }

        /// <inheritdoc />
        public string RenderDropUniqueConstraint(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "唯一约束", "constraintName");

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CONSTRAINT " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 目标列上<b>必须有唯一约束 / 主键</b>，否则 PG 报
        /// 「there is no unique constraint matching given keys」（23505 系列的前置检查）。本库不预检。
        /// </remarks>
        public string RenderAddForeignKey(string schema, string table, DdlForeignKey foreignKey)
        {
            DdlDefinitionGuard.ValidateForeignKey(foreignKey);
            DdlDefinitionGuard.ValidateConstraintColumns(foreignKey.Columns, table, "加外键");
            DdlDefinitionGuard.ValidateConstraintColumns(
                foreignKey.ReferencedColumns, foreignKey.ReferencedTable, "加外键（被引用列）");
            string name = DdlDefinitionGuard.ResolveForeignKeyName(table, foreignKey.Columns, foreignKey.Name);

            StringBuilder sb = new StringBuilder();
            sb.Append("ALTER TABLE ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" ADD CONSTRAINT ").Append(QuoteIdentifier(name));
            sb.Append(" FOREIGN KEY (").Append(JoinColumns(foreignKey.Columns)).Append(')');
            sb.Append(" REFERENCES ")
              .Append(QualifiedTableName.Render(this, foreignKey.ReferencedSchema, foreignKey.ReferencedTable));
            sb.Append(" (").Append(JoinColumns(foreignKey.ReferencedColumns)).Append(')');
            AppendReferentialActions(sb, foreignKey);
            return sb.ToString();
        }

        /// <inheritdoc />
        public string RenderDropForeignKey(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "外键", "constraintName");

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CONSTRAINT " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        public string RenderAddCheckConstraint(string schema, string table, string checkExpression, string constraintName)
        {
            DdlDefinitionGuard.ValidateCheckExpression(checkExpression, "checkExpression");
            string name = DdlDefinitionGuard.ResolveCheckConstraintName(table, constraintName);

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ADD CONSTRAINT " + QuoteIdentifier(name)
                + " CHECK (" + checkExpression + ")";
        }

        /// <inheritdoc />
        public string RenderDropCheckConstraint(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "检查约束", "constraintName");

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CONSTRAINT " + QuoteIdentifier(name);
        }

        // ───────────────── 约束改名（D375） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// 原生 <c>ALTER TABLE … RENAME CONSTRAINT</c>，对主键 / 唯一 / 外键 / 检查四种一视同仁
        /// （<c>pg_constraint</c> 里都是同一类对象，改的只是 <c>conname</c>）。
        /// </remarks>
        public string RenderRenameConstraint(string schema, string table, string constraintName, string newName)
        {
            DdlDefinitionGuard.ValidateConstraintRename(constraintName, newName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " RENAME CONSTRAINT " + QuoteIdentifier(constraintName) + " TO " + QuoteIdentifier(newName);
        }

        // ───────────────── 改名与改注释（D369） ─────────────────

        /// <inheritdoc />
        public string RenderRenameTable(string schema, string table, string newName)
        {
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            // RENAME TO 只收新的表名，不能带 schema（迁 schema 是 SET SCHEMA）。
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " RENAME TO " + QuoteIdentifier(newName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>ALTER TABLE &lt;源.表&gt; SET SCHEMA &lt;目标&gt;</c>。真库实测：数据 / 索引 / 约束保留，
        /// 指向它的外键自动改指新 schema；可在事务内执行并回滚；目标 schema 不存在 <c>3F000</c>、
        /// 目标表已存在 <c>42P07</c>、源表不存在 <c>42P01</c>；源 = 目标时静默成功（表原地不动）——
        /// 相同 schema 已由构造路径在构建期拦掉。
        /// </remarks>
        public string RenderSetTableSchema(string schema, string table, string newSchema)
        {
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " SET SCHEMA " + QuoteIdentifier(newSchema);
        }

        /// <inheritdoc />
        public string RenderRenameColumn(string schema, string table, string column, string newName)
        {
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " RENAME COLUMN " + QuoteIdentifier(column) + " TO " + QuoteIdentifier(newName);
        }

        /// <inheritdoc />
        public string RenderSetTableComment(string schema, string table, string comment)
        {
            // COMMENT ON 是覆盖式赋值：不存在的注释直接写入，已存在的直接替换 ⇒ 无需 IF EXISTS。
            return "COMMENT ON TABLE " + QualifiedTableName.Render(this, schema, table)
                + " IS " + RenderCommentValue(comment);
        }

        /// <inheritdoc />
        public string RenderSetColumnComment(string schema, string table, string column, string comment)
        {
            return "COMMENT ON COLUMN " + QualifiedTableName.Render(this, schema, table)
                + "." + QuoteIdentifier(column) + " IS " + RenderCommentValue(comment);
        }

        private static string RenderCommentValue(string comment)
        {
            // null / 空串都是"清除注释"：IS NULL 而不是 IS ''。
            return string.IsNullOrEmpty(comment) ? "NULL" : "'" + EscapeLiteral(comment) + "'";
        }

        // ───────────────────────── 片段 ─────────────────────────

        /// <summary>
        /// 命名默认值约束（D378）：<b>只有 SQL Server 兑现这个名字</b>，其余四家一律构建期抛。
        /// <para>
        /// PostgreSQL 的<b>语法会接受</b> <c>CONSTRAINT x DEFAULT …</c>（列约束的 BNF 允许前缀），
        /// 但<b>不保存这个名字</b>：默认值存在 <c>pg_attrdef</c>，不是 <c>pg_constraint</c> 里的对象，
        /// 事后 <c>DROP CONSTRAINT x</c> 只会报「constraint does not exist」。
        /// 所以这里抛而不是渲染 —— 渲染出来的是个<b>查不到的假名字</b>。
        /// </para>
        /// </summary>
        private void ThrowIfDefaultConstraintNameUnsupported(DdlColumn column)
        {
            if (string.IsNullOrEmpty(column.DefaultConstraintName))
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "列 \"" + column.Name + "\" 给了 DefaultConstraintName（" + column.DefaultConstraintName
                + "），但 PostgreSQL 不保存默认值的名字（默认值在 pg_attrdef，不是具名约束），"
                + "DROP CONSTRAINT 那个名字会报不存在。去掉名字即可；"
                + "要改默认值用 ALTER TABLE … ALTER COLUMN … SET DEFAULT / DROP DEFAULT。",
                "DDL.DEFAULT",
                Name,
                null);
        }

        private void AppendColumnDefinition(StringBuilder sb, DdlColumn column)
        {
            ColumnFeatureGuard.Validate(this, column, true, false, true, false);
            ThrowIfDefaultConstraintNameUnsupported(column);

            sb.Append(QuoteIdentifier(column.Name)).Append(' ');
            sb.Append(RenderDdlType(column));

            // 列级排序规则（D385）：紧跟类型。collation 名是标识符且常带点（"en_US.utf8"），要引号。
            if (!string.IsNullOrEmpty(column.Collate))
            {
                sb.Append(" COLLATE ").Append(QuoteIdentifier(column.Collate));
            }

            // 生成列（D385）：PG 只有 STORED 一种形态（ColumnFeatureGuard 已挡掉 Stored = false）。
            if (!string.IsNullOrEmpty(column.GeneratedSql))
            {
                sb.Append(" GENERATED ALWAYS AS (").Append(column.GeneratedSql).Append(") STORED");

                if (!string.IsNullOrEmpty(column.Check))
                {
                    sb.Append(" CHECK (").Append(column.Check).Append(')');
                }

                return;
            }

            if (column.IsIdentity)
            {
                sb.Append(" GENERATED BY DEFAULT AS IDENTITY");
                if (column.IdentitySeed != null || column.IdentityIncrement != null)
                {
                    // PostgreSQL 10+ 的 IDENTITY 支持序列参数，括号里两个都可省。
                    sb.Append(" (START WITH ").Append(column.IdentitySeed ?? 1);
                    sb.Append(" INCREMENT BY ").Append(column.IdentityIncrement ?? 1).Append(')');
                }
            }

            if (!string.IsNullOrEmpty(column.DefaultSql))
            {
                sb.Append(" DEFAULT ").Append(column.DefaultSql);
            }

            sb.Append(column.IsNullable && !column.IsPrimary && !column.IsIdentity ? " NULL" : " NOT NULL");

            if (!string.IsNullOrEmpty(column.Check))
            {
                sb.Append(" CHECK (").Append(column.Check).Append(')');
            }
        }

        private void AppendPrimaryKey(StringBuilder sb, DdlTable table)
        {
            List<string> keys = new List<string>();
            for (int i = 0; i < table.Columns.Count; i++)
            {
                if (table.Columns[i].IsPrimary)
                {
                    keys.Add(table.Columns[i].Name);
                }
            }

            if (keys.Count == 0)
            {
                return;
            }

            sb.Append(",\r\n    CONSTRAINT ").Append(QuoteIdentifier(
                string.IsNullOrEmpty(table.PrimaryKeyName) ? "PK_" + table.Name : table.PrimaryKeyName));
            sb.Append(" PRIMARY KEY (").Append(JoinColumns(keys)).Append(')');
        }

        private void AppendUniqueConstraints(StringBuilder sb, DdlTable table)
        {
            for (int i = 0; i < table.Columns.Count; i++)
            {
                DdlColumn column = table.Columns[i];
                if (column.IsUnique)
                {
                    sb.Append(",\r\n    CONSTRAINT ").Append(QuoteIdentifier("UQ_" + table.Name + "_" + column.Name));
                    sb.Append(" UNIQUE (").Append(QuoteIdentifier(column.Name)).Append(')');
                }
            }

            if (table.UniqueConstraints == null)
            {
                return;
            }

            for (int i = 0; i < table.UniqueConstraints.Count; i++)
            {
                DdlUniqueConstraint unique = table.UniqueConstraints[i];
                string name = string.IsNullOrEmpty(unique.Name)
                    ? "UQ_" + table.Name + "_" + unique.Columns[0]
                    : unique.Name;

                sb.Append(",\r\n    CONSTRAINT ").Append(QuoteIdentifier(name));
                sb.Append(" UNIQUE (").Append(JoinColumns(unique.Columns)).Append(')');
            }
        }

        private void AppendForeignKeys(StringBuilder sb, DdlTable table)
        {
            if (table.ForeignKeys == null)
            {
                return;
            }

            for (int i = 0; i < table.ForeignKeys.Count; i++)
            {
                DdlForeignKey foreignKey = table.ForeignKeys[i];
                string name = string.IsNullOrEmpty(foreignKey.Name)
                    ? "FK_" + table.Name + "_" + foreignKey.Columns[0]
                    : foreignKey.Name;

                sb.Append(",\r\n    CONSTRAINT ").Append(QuoteIdentifier(name));
                sb.Append(" FOREIGN KEY (").Append(JoinColumns(foreignKey.Columns)).Append(')');
                sb.Append(" REFERENCES ")
                  .Append(QualifiedTableName.Render(this, foreignKey.ReferencedSchema, foreignKey.ReferencedTable));
                sb.Append(" (").Append(JoinColumns(foreignKey.ReferencedColumns)).Append(')');
                AppendReferentialActions(sb, foreignKey);
            }
        }

        /// <summary>
        /// 表级检查约束（D376）。可命名，默认名 <c>CK_&lt;表名&gt;</c> 与事后
        /// <c>AddCheckConstraint</c> 同一口径。表达式原样拼进 <c>CHECK (…)</c>。
        /// </summary>
        private void AppendCheckConstraints(StringBuilder sb, DdlTable table)
        {
            if (table.CheckConstraints == null)
            {
                return;
            }

            for (int i = 0; i < table.CheckConstraints.Count; i++)
            {
                DdlTableCheckConstraint check = table.CheckConstraints[i];
                string name = string.IsNullOrEmpty(check.Name) ? "CK_" + table.Name : check.Name;
                sb.Append(",\r\n    CONSTRAINT ").Append(QuoteIdentifier(name));
                sb.Append(" CHECK (").Append(check.Expression).Append(')');
            }
        }

        /// <summary>
        /// 外键的 <c>ON DELETE</c> / <c>ON UPDATE</c> 片段。<b>建表口与事后加外键共用</b>（D373 / D377）——
        /// 两个出口各写一份时，「SET NULL 漏掉」只会在一半路径上出现。
        /// <para>PostgreSQL 两个子句都支持，顺序固定 <c>ON DELETE</c> 在前。</para>
        /// </summary>
        /// <summary>
        /// 外键的 <c>ON DELETE</c> / <c>ON UPDATE</c> / 延迟属性片段（D373 / D377 / D389）。
        /// <b>建表口与事后加外键共用</b>。
        /// <para>PostgreSQL 三个子句都支持；顺序固定 <c>ON DELETE</c> → <c>ON UPDATE</c> → <c>DEFERRABLE</c>
        /// （语法允许，固定只为了黄金文本稳定）。</para>
        /// </summary>
        private static void AppendReferentialActions(StringBuilder sb, DdlForeignKey foreignKey)
        {
            AppendReferentialAction(sb, "DELETE", foreignKey.OnDelete);
            AppendReferentialAction(sb, "UPDATE", foreignKey.OnUpdate);
            sb.Append(DdlDefinitionGuard.RenderForeignKeyDeferral(foreignKey.Deferral));
        }

        private static void AppendReferentialAction(
            StringBuilder sb, string eventName, DdlReferentialAction action)
        {
            if (action == DdlReferentialAction.Cascade)
            {
                sb.Append(" ON ").Append(eventName).Append(" CASCADE");
            }
            else if (action == DdlReferentialAction.SetNull)
            {
                sb.Append(" ON ").Append(eventName).Append(" SET NULL");
            }
        }

        private string JoinColumns(IList<string> columns)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(columns[i]));
            }

            return sb.ToString();
        }

        private static string EscapeLiteral(string value)
        {
            return value == null ? string.Empty : value.Replace("'", "''");
        }

        private string RenderDdlType(DdlColumn column)
        {
            if (!string.IsNullOrEmpty(column.DbType))
            {
                return column.DbType;
            }

            Type t = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
            if (t.IsEnum)
            {
                t = Enum.GetUnderlyingType(t);
            }

            if (t == typeof(bool)) return "boolean";
            if (t == typeof(Guid)) return "uuid";
            if (t == typeof(decimal)) return "numeric(" + Precision(column) + "," + Scale(column) + ")";
            if (t == typeof(ulong)) return "numeric(20,0)";
            if (t == typeof(DateTime)) return "timestamp";
            if (t == typeof(DateTimeOffset)) return "timestamptz";
            if (t == typeof(DateOnly)) return "date";
            if (t == typeof(TimeOnly)) return "time";
            if (t == typeof(TimeSpan)) return "interval";
            if (t == typeof(byte[])) return "bytea";
            if (t == typeof(string)) return column.Length > 0 ? "varchar(" + column.Length + ")" : "text";

            if (t == typeof(int)) return "integer";
            if (t == typeof(long)) return "bigint";
            if (t == typeof(short)) return "smallint";
            if (t == typeof(byte) || t == typeof(sbyte)) return "smallint";
            if (t == typeof(ushort)) return "integer";
            if (t == typeof(uint)) return "bigint";
            if (t == typeof(float)) return "real";
            if (t == typeof(double)) return "double precision";

            throw new WaahDBL.NotSupportedException(
                "列 \"" + column.Name + "\" 的 CLR 类型 " + t.FullName
                + " 没有到 PostgreSQL 列类型的映射。请改用 DdlColumn.DbType 直接给 SQL 类型。",
                "DDL.TYPE",
                Name,
                null);
        }

        private static int Precision(DdlColumn column)
        {
            return column.Precision > 0 ? column.Precision : 18;
        }

        private static int Scale(DdlColumn column)
        {
            return column.Precision > 0 ? column.Scale : 6;
        }
        // ───────────────────── 序列（D384） ─────────────────────

        /// <inheritdoc />
        /// <remarks>
        /// 与 SQL Server 同一套子句，<b>但 PostgreSQL 没有「关缓存」的子句</b>：
        /// 真库实测 <c>NO CACHE</c> 报 42601 —— PG 里「不缓存」就是 <c>CACHE 1</c>。
        /// 本库因此不渲染 NO CACHE；要「不缓存」请给 <c>Cache = 1</c>。
        /// ★ <c>CACHE 0</c> 报 22023（must be greater than zero），构建期先拦。
        /// </remarks>
        public string RenderCreateSequence(DdlSequence sequence)
        {
            string target = QualifiedTableName.Render(this, sequence.Schema, sequence.Name);
            string sql = "CREATE SEQUENCE " + target;
            if (sequence.StartWith.HasValue)
            {
                sql += " START WITH " + sequence.StartWith.Value.ToString();
            }

            if (sequence.IncrementBy.HasValue)
            {
                sql += " INCREMENT BY " + sequence.IncrementBy.Value.ToString();
            }

            if (sequence.MinValue.HasValue)
            {
                sql += " MINVALUE " + sequence.MinValue.Value.ToString();
            }

            if (sequence.MaxValue.HasValue)
            {
                sql += " MAXVALUE " + sequence.MaxValue.Value.ToString();
            }

            if (sequence.Cache.HasValue)
            {
                sql += " CACHE " + sequence.Cache.Value.ToString();
            }

            sql += sequence.Cycle ? " CYCLE" : " NO CYCLE";
            return sql;
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>RESTART WITH</c> 与 SS 同形；Oracle 是 <c>RESTART START WITH</c>（见接口注释）。
        /// </remarks>
        public IList<string> RenderAlterSequence(DdlSequenceAlter alter)
        {
            string target = QualifiedTableName.Render(this, alter.Schema, alter.Name);
            IList<string> statements = new List<string>();
            if (alter.RestartWith.HasValue)
            {
                statements.Add("ALTER SEQUENCE " + target + " RESTART WITH " + alter.RestartWith.Value.ToString());
            }

            if (alter.IncrementBy.HasValue)
            {
                statements.Add("ALTER SEQUENCE " + target + " INCREMENT BY " + alter.IncrementBy.Value.ToString());
            }

            if (alter.Cache.HasValue)
            {
                statements.Add("ALTER SEQUENCE " + target + " CACHE " + alter.Cache.Value.ToString());
            }

            return statements;
        }

        /// <inheritdoc />
        public string RenderDropSequence(string schema, string sequenceName)
        {
            return "DROP SEQUENCE " + QualifiedTableName.Render(this, schema, sequenceName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>参数是字符串</b>（<c>regclass</c>），所以要把引用过的限定名再包进单引号字面量。
        /// </remarks>
        public string RenderSequenceNextValue(string schema, string sequenceName)
        {
            string target = QualifiedTableName.Render(this, schema, sequenceName);

            // nextval 收的是 regclass（字符串），不是标识符 ⇒ 要写成单引号字面量；
            // 且必须全限定：裸名在 schema 不在 search_path 时报 42P01（真库实测）。
            return "SELECT nextval('" + EscapeLiteral(target) + "')";
        }

        // ───────────────── 库 / schema 作用域（D387） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// 真库实测：可在事务内执行（DDL 可回滚）。
        /// </remarks>
        public string RenderCreateSchema(string name)
        {
            return "CREATE SCHEMA " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>默认 RESTRICT</b>：schema 非空时报 <c>2BP01</c>（真库实测），
        /// 要连带删只能自己发 <c>DROP SCHEMA … CASCADE</c> —— 本库不提供 cascade 参数。
        /// </remarks>
        public string RenderDropSchema(string name)
        {
            return "DROP SCHEMA " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 真库实测：<b>不能在事务块内执行</b>（<c>25001</c>），
        /// 由 <c>DdlCapabilityGuard.EnsureOutsideTransaction</c> 在执行前拦。
        /// </remarks>
        public string RenderCreateDatabase(string name)
        {
            return "CREATE DATABASE " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 同样不能在事务块内执行；也不能删当前连接所在的库（由数据库报错，本库不预检）。
        /// </remarks>
        public string RenderDropDatabase(string name)
        {
            return "DROP DATABASE " + QuoteIdentifier(name);
        }

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <inheritdoc />
        /// <remarks>事务内可用（真库实测）；设置随事务回滚撤销。</remarks>
        public bool SessionForeignKeyChecksRequireOutsideTransaction
        {
            get { return false; }
        }

        /// <inheritdoc />
        public string RenderDisableTableForeignKeyChecks(string schema, string table)
        {
            throw TableForeignKeyChecksNotSupported();
        }

        /// <inheritdoc />
        public string RenderEnableTableForeignKeyChecks(string schema, string table, bool validateExisting)
        {
            throw TableForeignKeyChecksNotSupported();
        }

        /// <inheritdoc />
        /// <remarks>
        /// 真库实测（超管账号）：<c>SET session_replication_role = replica</c> 后孤儿行可写入、
        /// 改回 <c>origin</c> 后新孤儿行被拒，已写入的孤儿行保留。<b>该参数要求超级用户</b>
        /// （或 PG 15+ 对参数授 <c>SET</c> 权限），普通账号执行会被数据库拒绝。
        /// </remarks>
        public string RenderSessionForeignKeyChecks(bool enabled)
        {
            return enabled
                ? "SET session_replication_role = origin"
                : "SET session_replication_role = replica";
        }

        /// <summary>PostgreSQL 没有「只关外键」的表级开关（D388）。</summary>
        private WaahDBL.NotSupportedException TableForeignKeyChecksNotSupported()
        {
            return new WaahDBL.NotSupportedException(
                "PostgreSQL 没有按表只关外键检查的语句：ALTER TABLE … DISABLE TRIGGER ALL 关的是表上全部触发器"
                + "（含用户的业务 / 审计触发器，且要超级用户），SET CONSTRAINTS ALL DEFERRED 只对 DEFERRABLE 外键有效"
                + "（普通外键不是延迟约束）。请改用会话级：db.Ddl.DisableSessionForeignKeyChecks() / "
                + "EnableSessionForeignKeyChecks()（SET session_replication_role = replica / origin，需超级用户或参数授权）。",
                "DDL.FK_CHECK",
                Name,
                null);
        }
    }
}
