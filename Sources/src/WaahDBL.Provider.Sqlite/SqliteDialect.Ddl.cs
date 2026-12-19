using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>
    /// SQLite 的 DDL 渲染（D364）：<c>CREATE / DROP TABLE</c>、加删列、建删索引。
    /// <para>
    /// <b>三道结构门禁</b>（SQLite 的 <c>ALTER TABLE</c> 能力只有加列 / 删列）：
    /// <list type="bullet">
    /// <item>改列：<c>SupportsAlterColumn = false</c>，<see cref="DdlCapabilityGuard"/> 已拒绝，
    /// 渲染器里再拒一次以防直接调用；</item>
    /// <item>注释：<c>SupportsDdlComments = false</c>，同样双保险；</item>
    /// <item>加列：SQLite 不允许加 <c>NOT NULL</c> 而没有默认值的列，也不允许加主键 / 唯一 / 自增列</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>自增的唯一形态</b>：<c>INTEGER PRIMARY KEY AUTOINCREMENT</c> 只能落在「单列、<c>int</c>/<c>long</c>、
    /// 且是主键」上；其余形态构建期抛，不做近似改写。
    /// </para>
    /// </summary>
    public sealed partial class SqliteDialect : IDdlDialect
    {
        /// <inheritdoc />
        public IList<string> RenderCreateTable(DdlTable table)
        {
            return RenderCreateTableCore(table, false);
        }

        /// <inheritdoc />
        /// <remarks>
        /// SQLite 原生 <c>CREATE TABLE IF NOT EXISTS</c> 与 <c>CREATE INDEX IF NOT EXISTS</c>，
        /// 逐条幂等，不需要条件块。
        /// <para>
        /// <b>索引名在库内唯一</b>（不分表），所以 <c>CREATE INDEX IF NOT EXISTS</c> 只按名字判 ——
        /// 同名索引若属于别的表，这里会跳过而不报错。
        /// </para>
        /// </remarks>
        public IList<string> RenderCreateTableIfNotExists(DdlTable table)
        {
            return RenderCreateTableCore(table, true);
        }

        private IList<string> RenderCreateTableCore(DdlTable table, bool ifNotExists)
        {
            DdlDefinitionGuard.ValidateTable(table, Name);
            EnsureNoComments(table);

            bool hasInlineIdentity = ValidateIdentity(table);

            List<string> statements = new List<string>();
            StringBuilder sb = new StringBuilder();
            sb.Append(ifNotExists ? "CREATE TABLE IF NOT EXISTS " : "CREATE TABLE ")
              .Append(QualifiedTableName.Render(this, table.Schema, table.Name))
              .Append(" (");

            for (int i = 0; i < table.Columns.Count; i++)
            {
                sb.Append(i == 0 ? "\r\n    " : ",\r\n    ");
                DdlColumn column = table.Columns[i];
                if (column.IsIdentity)
                {
                    sb.Append(QuoteIdentifier(column.Name)).Append(" INTEGER PRIMARY KEY AUTOINCREMENT");

                    // 自增列走这条捷径、不过 AppendColumnDefinition —— CHECK 得在这里补，
                    //   否则「自增 + CHECK」会静默丢掉约束。DEFAULT 不会到这里（守卫已禁自增+默认值）。
                    if (!string.IsNullOrEmpty(column.Check))
                    {
                        sb.Append(" CHECK (").Append(column.Check).Append(')');
                    }
                }
                else
                {
                    AppendColumnDefinition(sb, column);
                }
            }

            if (!hasInlineIdentity)
            {
                AppendPrimaryKey(sb, table);
            }

            AppendUniqueConstraints(sb, table);
            AppendForeignKeys(sb, table);
            AppendCheckConstraints(sb, table);

            sb.Append("\r\n)");
            statements.Add(sb.ToString());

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

            // ★ SQLite 会**接受** AFTER / FIRST 并把列追加到末尾（真库实测：a,b,c,d）——
            //   这种「接受但不做」必须由本库拒绝，不能指望引擎报错。
            ColumnFeatureGuard.ValidatePosition(this, column, false);

            if (!column.IsNullable && string.IsNullOrEmpty(column.DefaultSql))
            {
                throw new WaahDBL.NotSupportedException(
                    "SQLite 的 ALTER TABLE ADD COLUMN 不接受「NOT NULL 且没有默认值」的列"
                    + "（已有行无法填值）。请给 DefaultSql，或建可空列后自行回填。",
                    "DDL.ADD COLUMN",
                    Name,
                    null);
            }

            if (!string.IsNullOrEmpty(column.Comment))
            {
                throw new WaahDBL.NotSupportedException(
                    "SQLite 没有注释语法（SupportsDdlComments = false）。",
                    "DDL.COMMENT",
                    Name,
                    null);
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("ALTER TABLE ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" ADD COLUMN ");
            AppendColumnDefinition(sb, column);
            return new string[] { sb.ToString() };
        }

        /// <inheritdoc />
        public string RenderDropColumn(string schema, string table, string column, bool cascade)
        {
            if (cascade)
            {
                throw new WaahDBL.NotSupportedException(
                    "SQLite 没有 DROP COLUMN … CASCADE。而且列一旦被索引引用，普通 DROP COLUMN 直接报错"
                    + "（真库实测：error in index … after drop column: no such column），必须先 DROP INDEX。",
                    "DDL.DROP COLUMN",
                    Name,
                    null);
            }

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP COLUMN " + QuoteIdentifier(column);
        }

        // ───────────────── 表结构变更（D386） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>CREATE TABLE [IF NOT EXISTS] t AS SELECT …</c>。
        /// 真库实测：SQLite 的 CTAS <b>NOT NULL 与默认值都不复制</b>（插 NULL 成功、v 为 NULL），
        /// 也不复制索引。CTAS 不写列类型，所以新表里的类型是按值亲和出的。
        /// </remarks>
        public string RenderCreateTableAs(string schema, string table, string selectSql, bool ifNotExists)
        {
            return "CREATE TABLE " + (ifNotExists ? "IF NOT EXISTS " : string.Empty)
                + QualifiedTableName.Render(this, schema, table) + " AS " + selectSql;
        }

        /// <inheritdoc />
        /// <remarks>
        /// SQLite 的 <c>CREATE TABLE t AS SELECT * FROM src WHERE 0</c> 连 NOT NULL 都不复制
        /// （真库实测：插 NULL 成功、v 为 NULL），索引当然也没有 —— 拿不到 LIKE 的价值，不降级。
        /// </remarks>
        public string RenderCreateTableLike(string schema, string table, string sourceSchema, string sourceTable)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 没有 CREATE TABLE … LIKE，CTAS (SELECT * FROM 源表 WHERE 0) 连 NOT NULL 都不复制"
                + "（真库实测插 NULL 成功），更不会复制索引。"
                + "要「只拿列」请用 CreateTableAs 再自己补约束；要完整结构请用 db.Ado 发原句。",
                "DDL.LIKE",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// SQLite 的自增是 <c>INTEGER PRIMARY KEY AUTOINCREMENT</c>：它<b>只能挂在建表时的
        /// rowid 别名上</b>，没有 <c>ALTER COLUMN</c> 可以后补（真库实测 ALTER 语法错）。
        /// </remarks>
        public string RenderAddIdentity(string schema, string table, string column, long? seed, long? increment)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不能事后加自增：AUTOINCREMENT 只能建表时写在 INTEGER PRIMARY KEY 上，"
                + "没有 ALTER COLUMN（真库实测语法错）。只能重建表（建新表 → 灌数据 → 删旧表 → 改名）。",
                "DDL.IDENTITY",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>同 <see cref="RenderAddIdentity"/>：SQLite 没有 ALTER COLUMN，只能重建表。</remarks>
        public string RenderDropIdentity(string schema, string table, string column)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不能事后去掉自增：没有 ALTER COLUMN，AUTOINCREMENT 只存在于建表文本里。"
                + "只能重建表（12 步流程）。",
                "DDL.IDENTITY",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>SQLite 只有 DROP COLUMN（3.35+），没有「标记未使用」的中间态。</remarks>
        public string RenderSetColumnUnused(string schema, string table, string column)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 没有 SET UNUSED（只有 DROP COLUMN，没有「标记未使用」的中间态）。"
                + "要停止使用某列：ALTER TABLE … RENAME COLUMN 改名保留数据，或 DROP COLUMN 直接删。",
                "DDL.UNUSED",
                Name,
                null);
        }

        /// <inheritdoc />
        public IList<string> RenderAlterColumn(string schema, string table, DdlColumn column)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不支持修改列定义（只能加列 / 删列）。需要改类型时请重建表并迁移数据。",
                "DDL.ALTER COLUMN",
                Name,
                null);
        }

        // ───────────────── 改 / 删默认值（D379） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// SQLite 没有 <c>ALTER COLUMN</c>，默认值只能在 <c>CREATE TABLE</c> 里写死 ⇒ 抛。
        /// <para>
        /// <b>正常路径走不到这里</b>：能力位 <c>SupportsAlterColumn = false</c>，
        /// <c>DdlStatementBuilder</c> 已经在构建期拦下（与 <see cref="RenderAlterColumn"/> 同一道门禁）。
        /// 这一份是「绕过门面直连方言」时的自保，不是主判据。
        /// </para>
        /// </remarks>
        public string RenderSetColumnDefault(
            string schema, string table, string column, string defaultSql, string constraintName)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不能事后改默认值：它没有 ALTER COLUMN，默认值只能在 CREATE TABLE 里写。"
                + "要换默认值只能「建新表 → 灌数据 → 删旧表 → 改名」（12 步流程），本库不代做。",
                "DDL.DEFAULT",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>同 <see cref="RenderSetColumnDefault"/>：SQLite 事后改不了默认值。</remarks>
        public string RenderDropColumnDefault(
            string schema, string table, string column, string constraintName)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不能事后删默认值：它没有 ALTER COLUMN，默认值只能在 CREATE TABLE 里写。"
                + "要删默认值只能重建表。",
                "DDL.DEFAULT",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <see cref="DdlIndex.Online"/> 在 SQLite 上<b>构建期抛</b>（D382）：
        /// SQLite 是单写者本地库，没有「在线 DDL」这个概念 ——
        /// 既没有可让路的并发写，也没有能声明这件事的语法。
        /// 静默忽略会让调用方以为存在一个「在线建」的承诺，本库不做。
        /// </remarks>
        public string RenderCreateIndex(string schema, string table, DdlIndex index)
        {
            return RenderCreateIndexCore(schema, table, index, false);
        }

        /// <inheritdoc />
        /// <remarks>SQLite 原生 <c>CREATE INDEX IF NOT EXISTS</c>（索引名在库内唯一，只按名字判）。</remarks>
        public string RenderCreateIndexIfNotExists(string schema, string table, DdlIndex index)
        {
            return RenderCreateIndexCore(schema, table, index, true);
        }

        /// <summary>
        /// 建索引的唯一拼装路径（D376）：普通与幂等两个出口只差一个 <c>IF NOT EXISTS</c>。
        /// <para>
        /// <b>为什么收口</b>：此处原本各拼一遍，加 <c>WHERE</c> 时若只改一个出口，
        /// 另一个会静默建出「无谓词」的索引（P-01）。
        /// </para>
        /// </summary>
        private string RenderCreateIndexCore(string schema, string table, DdlIndex index, bool ifNotExists)
        {
            DdlDefinitionGuard.ValidateIndex(index, Name);

            // D382：SQLite 没有在线建索引的概念（单写者本地库，没有需要让路的并发 DML）。
            // 两条出口都在这里拦，幂等分支不会绕过。
            if (index.Online)
            {
                throw new WaahDBL.NotSupportedException(
                    "SQLite 不支持在线建索引（Online = true，索引 \\\"" + index.Name + "\\\"）："
                    + "它是单写者本地库，没有并发 DML 需要让路，也没有声明这件事的语法。"
                    + "去掉 Online 即可 —— 行为不会变差，只是不再声称一个无法验证的承诺。",
                    "DDL.INDEX",
                    Name,
                    null);
            }

            ThrowIfIndexFeaturesUnsupported(index);

            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE ");
            if (index.IsUnique)
            {
                sb.Append("UNIQUE ");
            }

            sb.Append(ifNotExists ? "INDEX IF NOT EXISTS " : "INDEX ")
              .Append(QuoteIdentifier(index.Name));
            sb.Append(" ON ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" (").Append(IndexColumnRenderer.Join(
                this, index.Columns, IndexExpressionSyntax.Bare, false)).Append(')');

            // SQLite 支持部分索引（3.8.0+），语法与 PostgreSQL 一致：… (键) WHERE 谓词。
            if (index.Filter != null)
            {
                sb.Append(" WHERE ").Append(index.Filter);
            }

            return sb.ToString();
        }

        /// <summary>
        /// 覆盖列：SQLite <b>没有</b> <c>INCLUDE</c> → 构建期抛（D376）。
        /// 部分索引（<c>WHERE</c>）它<b>支持</b>，不在拦截范围。
        /// </summary>
        private void ThrowIfIndexFeaturesUnsupported(DdlIndex index)
        {
            // D383：SQLite 只有 B 树、表按 rowid 组织，两项都没有。
            IndexFeatureGuard.Validate(this, index, false, false);

            if (index.IncludeColumns != null && index.IncludeColumns.Count > 0)
            {
                throw new WaahDBL.NotSupportedException(
                    "SQLite 不支持 INCLUDE 覆盖列，索引 " + index.Name + " 的 IncludeColumns 无处安放。"
                    + "把它们并进键列会改变前导列顺序与唯一性判定，那是另一条索引。"
                    + "请把覆盖列写进 Columns（并自行评估顺序），或改用 db.Ado 发方言原句。",
                    "DDL.INDEX",
                    Name,
                    null);
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：SQLite 的索引名只存在于 <c>CREATE INDEX</c> 文本里，
        /// 没有 <c>ALTER INDEX … RENAME</c>；能改的只有表名与列名（<c>ALTER TABLE</c>）。
        /// 重建（DROP + CREATE）会短暂失去索引，且失败时没有回滚兜底，本库不做这种降级。
        /// </remarks>
        public string RenderRenameIndex(string schema, string table, string indexName, string newName)
        {
            DdlDefinitionGuard.ValidateIndexRename(indexName, newName);
            throw new WaahDBL.NotSupportedException(
                "SQLite 不支持索引改名（没有 ALTER INDEX … RENAME，索引名只存在于 CREATE INDEX 文本里）。"
                + "请用 DROP INDEX + CREATE INDEX 重建，或先 db.Schema.ReadDefinitions 读出键列后重建。",
                "DDL.INDEX",
                Name,
                null);
        }

        /// <inheritdoc />
        public string RenderDropIndex(string schema, string table, string indexName)
        {
            return RenderDropIndexCore(indexName, false);
        }

        /// <inheritdoc />
        /// <remarks>
        /// SQLite 原生 <c>DROP INDEX IF EXISTS</c>（索引名在库内唯一，语法不带 <c>ON &lt;表&gt;</c>）。
        /// 与普通删索引收口到同一个拼装函数，差别只有 <c>IF EXISTS</c>。
        /// </remarks>
        public string RenderDropIndexIfExists(string schema, string table, string indexName)
        {
            return RenderDropIndexCore(indexName, true);
        }

        /// <summary>删索引的唯一拼装路径（D380）：普通与幂等两个出口只差一个 <c>IF EXISTS</c>。</summary>
        private string RenderDropIndexCore(string indexName, bool ifExists)
        {
            // SQLite 的索引名在库内唯一，语法不带 ON <表>。
            return (ifExists ? "DROP INDEX IF EXISTS " : "DROP INDEX ") + QuoteIdentifier(indexName);
        }

        // ───────────────── 索引重建与注释（D383） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>REINDEX &lt;索引&gt;</c> —— <b>没有 <c>INDEX</c> 关键字</b>：SQLite 的语法是
        /// <c>REINDEX [schema.]索引名</c>，写成 <c>REINDEX INDEX x</c> 是语法错误（真库实测）。
        /// <para>
        /// 与 PostgreSQL 相反，这里<b>不加</b> <c>indexName</c> 前缀的 schema ——
        /// SQLite 没有 schema 层（附加库名除外），索引名在库内唯一。
        /// </para>
        /// </remarks>
        public string RenderRebuildIndex(string schema, string table, string indexName)
        {
            return "REINDEX " + QuoteIdentifier(indexName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：SQLite 没有注释语法（与表 / 列注释同一事实，能力位
        /// <c>SupportsDdlComments = false</c>）。真库实测 <c>COMMENT ON INDEX</c> 报语法错误。
        /// </remarks>
        public string RenderSetIndexComment(string schema, string table, string indexName, string comment)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不支持索引注释（索引 \"" + indexName + "\"）：它没有任何注释语法"
                + "（与表 / 列注释同一事实）。需要说明请写进应用文档或另建元数据表。",
                "DDL.COMMENT",
                Name,
                null);
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>（能力位 <c>AltersConstraints = false</c>）：SQLite 没有
        /// <c>ALTER TABLE … ADD CONSTRAINT</c>。官方做法是「建新表 → 灌数据 → 删旧表 → 改名」，
        /// 那会重写整表（含索引与触发器），不是一句 ALTER 能表达的，本库不代做。
        /// </remarks>
        public string RenderAddPrimaryKey(string schema, string table, IList<string> columns, string constraintName)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不支持事后加主键：它没有 ALTER TABLE … ADD CONSTRAINT。"
                + "官方做法是「建新表（带主键）→ 灌数据 → 删旧表 → 改名」重建整表。"
                + "本库不代做整表重建；请在 DdlTable 上直接定义主键后重建，或按官方 12 步流程手工迁移。",
                "DDL.CONSTRAINT",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks><b>必定抛出</b>：SQLite 没有 <c>ALTER TABLE … DROP CONSTRAINT</c>。</remarks>
        public string RenderDropPrimaryKey(string schema, string table, string constraintName)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不支持事后删主键：它没有 ALTER TABLE … DROP CONSTRAINT。"
                + "唯一出路是重建整表（建新表 → 灌数据 → 删旧表 → 改名）。"
                + "本库不代做整表重建；请按官方 12 步流程手工迁移。",
                "DDL.CONSTRAINT",
                Name,
                null);
        }

        // ───────────────── 事后增删其他约束（D373） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：SQLite 的 <c>ALTER TABLE</c> 只支持 RENAME / ADD COLUMN / DROP COLUMN，
        /// 没有任何增删表级约束的分支（唯一 / 外键 / 检查都只能写进 <c>CREATE TABLE</c>）。
        /// </remarks>
        public string RenderAddUniqueConstraint(string schema, string table, IList<string> columns, string constraintName)
        {
            throw ConstraintAlterUnsupported("加唯一约束", "UNIQUE");
        }

        /// <inheritdoc />
        /// <remarks><b>必定抛出</b>：同 <see cref="RenderAddUniqueConstraint"/>。</remarks>
        public string RenderDropUniqueConstraint(string schema, string table, string constraintName)
        {
            throw ConstraintAlterUnsupported("删唯一约束", "UNIQUE");
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：SQLite 的外键只能写在 <c>CREATE TABLE</c> 里，事后加不了。
        /// 官方 12 步流程里的「重建整表 + <c>PRAGMA foreign_keys=OFF</c>」本库不代做。
        /// </remarks>
        public string RenderAddForeignKey(string schema, string table, DdlForeignKey foreignKey)
        {
            throw ConstraintAlterUnsupported("加外键", "FOREIGN KEY");
        }

        /// <inheritdoc />
        /// <remarks><b>必定抛出</b>：同 <see cref="RenderAddForeignKey"/>。</remarks>
        public string RenderDropForeignKey(string schema, string table, string constraintName)
        {
            throw ConstraintAlterUnsupported("删外键", "FOREIGN KEY");
        }

        /// <inheritdoc />
        /// <remarks><b>必定抛出</b>：SQLite 的 CHECK 只能写在 <c>CREATE TABLE</c> 的列或表约束里。</remarks>
        public string RenderAddCheckConstraint(string schema, string table, string checkExpression, string constraintName)
        {
            throw ConstraintAlterUnsupported("加检查约束", "CHECK");
        }

        /// <inheritdoc />
        /// <remarks><b>必定抛出</b>：同 <see cref="RenderAddCheckConstraint"/>。</remarks>
        public string RenderDropCheckConstraint(string schema, string table, string constraintName)
        {
            throw ConstraintAlterUnsupported("删检查约束", "CHECK");
        }

        /// <summary>
        /// 六条约束变更共用的否决报文（D373）：SQLite 一句都做不到，差别只在操作名与语法名。
        /// <para>
        /// <b>收成一份的理由</b>：六处各写一段长报文，改一次措辞要改六处，且必然有一处漏改
        /// （P-01）。这里只保留「操作名 + 缺的语法」两个变量。
        /// </para>
        /// </summary>
        private WaahDBL.NotSupportedException ConstraintAlterUnsupported(string operation, string syntax)
        {
            return new WaahDBL.NotSupportedException(
                "SQLite 不支持" + operation + "：它的 ALTER TABLE 没有 ADD / DROP " + syntax
                + "，约束只能写进 CREATE TABLE。"
                + "官方做法是「建新表（带约束）→ 灌数据 → 删旧表 → 改名」重建整表（12 步流程）。"
                + "本库不代做整表重建（会重写全部数据与索引，失败时没有回滚兜底）；"
                + "请按官方流程手工迁移，或用 db.Ado 精确控制每一步。",
                "DDL.CONSTRAINT",
                Name,
                null);
        }

        // ───────────────── 约束改名（D375） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>SQLite 没有 <c>ALTER TABLE … RENAME CONSTRAINT</c>，这里必定抛出。</b>
        /// <para>
        /// <b>为什么不复用 <see cref="ConstraintAlterUnsupported"/></b>：那条报文说的是
        /// 「没有 ADD / DROP 约束」—— 对改名这句话不成立（改名不是增删），照抄会把用户
        /// 引向「那我去 ADD 一个试试」。缺的语法不同，报文就得分开。
        /// </para>
        /// <para>
        /// 约束名在 SQLite 里只存在于 <c>CREATE TABLE</c> 的文本中；改名等价于整表重建，
        /// 而重建要重新解析并重写那段 DDL 文本（P-05 禁区），本库不代做。
        /// </para>
        /// </remarks>
        public string RenderRenameConstraint(string schema, string table, string constraintName, string newName)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不支持约束改名：它没有 ALTER TABLE … RENAME CONSTRAINT，"
                + "约束名只写死在 CREATE TABLE 的文本里。"
                + "唯一做法是整表重建（建新表 → 灌数据 → 删旧表 → 改名，官方 12 步流程），"
                + "本库不代做；请按官方流程手工迁移，或用 db.Ado 精确控制每一步。",
                "DDL.CONSTRAINT",
                Name,
                null);
        }

        // ───────────────── 改名与改注释（D369） ─────────────────

        /// <inheritdoc />
        public string RenderRenameTable(string schema, string table, string newName)
        {
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            // SQLite 的 ALTER TABLE … RENAME TO 也只收裸名（库靠 ATTACH 的别名，不在表名里）。
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " RENAME TO " + QuoteIdentifier(newName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>直接抛</b>：SQLite 的 schema 只是连接上的附件别名（main / temp / <c>ATTACH</c> 的别名），
        /// 没有跨附件库搬表的语句。
        /// </remarks>
        public string RenderSetTableSchema(string schema, string table, string newSchema)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 不支持把表移到另一个 schema：schema 只是连接上的附件别名（main / temp / ATTACH alias），"
                + "没有跨附件库搬表的语句。请在目标库里建新表并 INSERT INTO … SELECT 后删旧表，"
                + "或用 ATTACH 自行控制两库搬迁；本库不代做。",
                "DDL.SCHEMA",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>RENAME COLUMN</c> 需要 SQLite <b>3.25.0+</b>。项目基线是 3.41.2
        /// （见 <c>SqliteDialect.cs</c> 的能力探测注释），更老的运行库会报
        /// <c>near "COLUMN": syntax error</c>。
        /// </remarks>
        public string RenderRenameColumn(string schema, string table, string column, string newName)
        {
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " RENAME COLUMN " + QuoteIdentifier(column) + " TO " + QuoteIdentifier(newName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：SQLite 没有表 / 列注释语法（<c>SupportsDdlComments = false</c>）。
        /// </remarks>
        public string RenderSetTableComment(string schema, string table, string comment)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 没有表注释语法（SupportsDdlComments = false）。",
                "DDL.COMMENT",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：SQLite 没有列注释语法（<c>SupportsDdlComments = false</c>）。
        /// </remarks>
        public string RenderSetColumnComment(string schema, string table, string column, string comment)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 没有列注释语法（SupportsDdlComments = false）。",
                "DDL.COMMENT",
                Name,
                null);
        }

        // ───────────────────────── 片段 ─────────────────────────

        /// <summary>自增校验：单列、int/long、主键、且主键不能是复合。返回是否内联渲染。</summary>
        private bool ValidateIdentity(DdlTable table)
        {
            DdlColumn identity = null;
            int identityCount = 0;
            int primaryCount = 0;

            for (int i = 0; i < table.Columns.Count; i++)
            {
                if (table.Columns[i].IsIdentity)
                {
                    identityCount++;
                    identity = table.Columns[i];
                }

                if (table.Columns[i].IsPrimary)
                {
                    primaryCount++;
                }
            }

            if (identityCount == 0)
            {
                return false;
            }

            string reason = null;
            if (identityCount > 1)
            {
                reason = "SQLite 只允许一个自增列。";
            }
            else if (!identity.IsPrimary || primaryCount != 1)
            {
                reason = "SQLite 的 AUTOINCREMENT 必须挂在单列主键上（不能是复合主键的一部分）。";
            }
            else
            {
                Type t = identity.ClrType;
                if (t != null)
                {
                    t = Nullable.GetUnderlyingType(t) ?? t;
                    if (t.IsEnum)
                    {
                        t = Enum.GetUnderlyingType(t);
                    }

                    if (t != typeof(int) && t != typeof(long))
                    {
                        reason = "SQLite 的 AUTOINCREMENT 只能用于 int / long 列（实际是 " + t.Name + "）。";
                    }
                }
                else
                {
                    reason = "SQLite 判断自增形态需要 ClrType（int / long）；只给 DbType 时无法校验，"
                        + "请在需要自增的列上给出 ClrType = typeof(int) 或 typeof(long)。";
                }
            }

            // SQLite 的 AUTOINCREMENT 语义固定：从 1 起、+1 递增，语法里没有参数位置。
            //   给了种子 / 步长就拒绝 —— 静默忽略会让「从 1000 开始」变成「从 1 开始」。
            if (reason == null && (identity.IdentitySeed != null || identity.IdentityIncrement != null))
            {
                reason = "SQLite 的 AUTOINCREMENT 固定从 1 开始、步长固定为 1，"
                    + "语法里没有种子 / 步长参数（需要特定起始值请在建表后改 sqlite_sequence）。";
            }

            if (reason != null)
            {
                throw new WaahDBL.NotSupportedException(
                    "列 \"" + identity.Name + "\" 的自增无法用 SQLite 表达：" + reason,
                    "DDL.IDENTITY",
                    Name,
                    null);
            }

            return true;
        }

        private void EnsureNoComments(DdlTable table)
        {
            bool hasComments = !string.IsNullOrEmpty(table.Comment);
            if (!hasComments)
            {
                for (int i = 0; i < table.Columns.Count; i++)
                {
                    if (!string.IsNullOrEmpty(table.Columns[i].Comment))
                    {
                        hasComments = true;
                        break;
                    }
                }
            }

            if (hasComments)
            {
                throw new WaahDBL.NotSupportedException(
                    "SQLite 没有注释语法（SupportsDdlComments = false）。",
                    "DDL.COMMENT",
                    Name,
                    null);
            }
        }

        /// <summary>
        /// 命名默认值约束（D378）：<b>只有 SQL Server 兑现这个名字</b>，其余四家一律构建期抛。
        /// <para>
        /// SQLite 的 <c>DEFAULT</c> 只能写在建表语句的列定义里，<c>sqlite_master</c> 里
        /// 也没有「默认值约束」这种对象 ⇒ 名字无处兑现。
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
                + "），但 SQLite 的 DEFAULT 只是列定义里的子句，没有可命名的约束对象。"
                + "去掉名字即可；SQLite 也不能事后改默认值（要改只能重建表）。",
                "DDL.DEFAULT",
                Name,
                null);
        }

        private void AppendColumnDefinition(StringBuilder sb, DdlColumn column)
        {
            ColumnFeatureGuard.Validate(this, column, true, false, true, true);
            ThrowIfDefaultConstraintNameUnsupported(column);

            sb.Append(QuoteIdentifier(column.Name)).Append(' ');
            sb.Append(RenderDdlType(column));

            // 列级排序规则（D385）：紧跟类型。
            if (!string.IsNullOrEmpty(column.Collate))
            {
                sb.Append(" COLLATE ").Append(column.Collate);
            }

            // 生成列（D385）：SQLite 3.31+；省略 VIRTUAL/STORED 时默认 VIRTUAL，这里写出来。
            if (!string.IsNullOrEmpty(column.GeneratedSql))
            {
                sb.Append(" GENERATED ALWAYS AS (").Append(column.GeneratedSql).Append(')');
                sb.Append(column.Stored ? " STORED" : " VIRTUAL");

                if (!string.IsNullOrEmpty(column.Check))
                {
                    sb.Append(" CHECK (").Append(column.Check).Append(')');
                }

                return;
            }

            if (!string.IsNullOrEmpty(column.DefaultSql))
            {
                sb.Append(" DEFAULT ").Append(column.DefaultSql);
            }

            if (!column.IsNullable || column.IsPrimary)
            {
                sb.Append(" NOT NULL");
            }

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

            // SQLite 语法接受 CONSTRAINT 名字并把它留在 sqlite_master 的建表文本里，
            //   但它没有 ALTER TABLE DROP CONSTRAINT，名字无处兑现 —— 照渲染，不丢信息。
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

        /// <summary>
        /// 表级检查约束（D376）。可命名 —— 但 <b>SQLite 只是把名字留在建表文本里</b>：
        /// 它没有 <c>ALTER TABLE DROP CONSTRAINT</c>，名字没有兑现的场所
        /// （与 <see cref="DdlTable.PrimaryKeyName"/> 同一处理：照渲染、不丢信息）。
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
        /// 外键的 <c>ON DELETE</c> / <c>ON UPDATE</c> 片段（D373 / D377）。
        /// <para>
        /// SQLite 只有建表这一条路径（<c>AltersConstraints = false</c>，事后加不了外键），
        /// 但仍抽成一个方法：三种动作的渲染与另外四家同形，改的时候不会漏。
        /// </para>
        /// </summary>
        private static void AppendReferentialActions(StringBuilder sb, DdlForeignKey foreignKey)
        {
            AppendReferentialAction(sb, "DELETE", foreignKey.OnDelete);
            AppendReferentialAction(sb, "UPDATE", foreignKey.OnUpdate);
            // D389：SQLite 只接受 DEFERRABLE [INITIALLY …]，单写 INITIALLY 是语法错（真库实测）；
            // 共用 helper 永远输出带 DEFERRABLE 的完整写法。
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

            if (t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short)
                || t == typeof(ushort) || t == typeof(int) || t == typeof(uint) || t == typeof(long))
            {
                return "INTEGER";
            }

            if (t == typeof(float) || t == typeof(double) || t == typeof(decimal) || t == typeof(ulong))
            {
                return "REAL";
            }

            if (t == typeof(byte[]))
            {
                return "BLOB";
            }

            if (t == typeof(string) || t == typeof(Guid) || t == typeof(DateTime) || t == typeof(DateTimeOffset)
                || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(TimeSpan))
            {
                return "TEXT";
            }

            throw new WaahDBL.NotSupportedException(
                "列 \"" + column.Name + "\" 的 CLR 类型 " + t.FullName
                + " 没有到 SQLite 列类型的映射。请改用 DdlColumn.DbType 直接给 SQL 类型。",
                "DDL.TYPE",
                Name,
                null);
        }
        // ───────────────────── 序列（D384） ─────────────────────

        /// <summary>
        /// 序列族唯一的拒绝出口（D384）：本方言没有序列对象，四条语句全部走这里。
        /// <para>
        /// <b>做成一份</b>而不是四个方法各写一遍报文：报文是构建期否决唯一能给的线索，
        /// 抄四份就会出现「一处改了理由、另一处还是老理由」。
        /// </para>
        /// </summary>
        private WaahDBL.NotSupportedException SequenceNotSupported()
        {
            return new WaahDBL.NotSupportedException(
                "SQLite 没有序列对象：它用 INTEGER PRIMARY KEY AUTOINCREMENT 或 rowid —— 那是列属性，不能跨表共享、不能单独取值。没有等价的 CREATE SEQUENCE，本库不降级成自增列。需要「应用级编号」请自建一张单行表，并在事务里用 UPDATE … RETURNING 维护。",
                "DDL.SEQUENCE",
                Name,
                null);
        }

        /// <inheritdoc />
        public string RenderCreateSequence(DdlSequence sequence)
        {
            throw SequenceNotSupported();
        }

        /// <inheritdoc />
        public IList<string> RenderAlterSequence(DdlSequenceAlter alter)
        {
            throw SequenceNotSupported();
        }

        /// <inheritdoc />
        public string RenderDropSequence(string schema, string sequenceName)
        {
            throw SequenceNotSupported();
        }

        /// <inheritdoc />
        public string RenderSequenceNextValue(string schema, string sequenceName)
        {
            throw SequenceNotSupported();
        }

        // ───────────────── 库 / schema 作用域（D387） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>直接抛</b>：SQLite 的「schema」不是可创建的命名空间，而是<b>连接上的附件别名</b> ——
        /// 只有 <c>main</c> / <c>temp</c>，以及 <c>ATTACH DATABASE 'file' AS alias</c> 加进来的别名。
        /// 别名随连接存活、断开即消失，没有 <c>CREATE SCHEMA</c> 这条语句。
        /// </remarks>
        public string RenderCreateSchema(string name)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 没有 schema 对象：schema 名只是连接上的附件别名（main / temp / ATTACH … AS alias），"
                + "随连接存活、断开即消失，没有 CREATE SCHEMA 语句。"
                + "要隔离对象请把它们放进不同的库文件，用 ATTACH 挂上来。",
                "DDL.SCHEMA",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks><b>直接抛</b>：与 <see cref="RenderCreateSchema"/> 同源 —— 分离别名用 <c>DETACH</c>，那是连接操作。</remarks>
        public string RenderDropSchema(string name)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 没有 schema 对象：拆掉附件别名是连接的 DETACH DATABASE 操作，不是 DDL，"
                + "也不删除任何文件。没有 DROP SCHEMA 语句。",
                "DDL.SCHEMA",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>直接抛</b>：SQLite 的一个「数据库」<b>就是一个文件</b>，由连接串决定 ——
        /// 文件不存在时由驱动在打开连接的那一刻创建，没有 <c>CREATE DATABASE</c> 语句。
        /// 本库不偷偷改连接串或替调用方创建文件（那会绕开调用方的路径 / 权限 / 生命周期管理）。
        /// </remarks>
        public string RenderCreateDatabase(string name)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 的数据库就是一个文件：由连接串的 Data Source 决定，文件不存在时驱动在打开连接时创建，"
                + "没有 CREATE DATABASE 语句。请直接在连接串里指定路径（可用 Mode=ReadWriteCreate）。",
                "DDL.DATABASE",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks><b>直接抛</b>：与 <see cref="RenderCreateDatabase"/> 同源 —— 删文件是文件系统操作，不是 SQL。</remarks>
        public string RenderDropDatabase(string name)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 的数据库就是一个文件：删除它是文件系统操作，不是 SQL 语句，"
                + "也没有 DROP DATABASE。请关闭连接后由调用方自行删除文件（注意 -wal / -shm 附属文件）。",
                "DDL.DATABASE",
                Name,
                null);
        }

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>true</b>：真库实测，事务内写 <c>PRAGMA foreign_keys = OFF</c> 是<b>静默空操作</b>
        /// （读回值仍是 1、孤儿行照样被拒），所以执行路径在构建期拦。
        /// </remarks>
        public bool SessionForeignKeyChecksRequireOutsideTransaction
        {
            get { return true; }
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
        /// 真库实测：<c>PRAGMA foreign_keys = OFF</c> 后孤儿行可写入；<c>= ON</c> 后新孤儿行被拒、
        /// 已写入的孤儿行保留（不追溯校验）。PRAGMA 是连接级的，连接池复用时会泄漏给下一个请求。
        /// </remarks>
        public string RenderSessionForeignKeyChecks(bool enabled)
        {
            return enabled ? "PRAGMA foreign_keys = ON" : "PRAGMA foreign_keys = OFF";
        }

        /// <summary>SQLite 没有按表开关外键检查的语句（D388）。</summary>
        private WaahDBL.NotSupportedException TableForeignKeyChecksNotSupported()
        {
            return new WaahDBL.NotSupportedException(
                "SQLite 没有按表只关外键检查的语句：PRAGMA foreign_keys 是连接级的开关，"
                + "PRAGMA defer_foreign_keys 只在当前事务里把检查延迟到提交时（不是关闭）。"
                + "请改用会话级：db.Ddl.DisableSessionForeignKeyChecks() / EnableSessionForeignKeyChecks()"
                + "（PRAGMA foreign_keys = OFF / ON；注意它在事务内是静默空操作，事务内调用会被拦，"
                + "且连接池会复用会话，务必在 finally 里恢复）。",
                "DDL.FK_CHECK",
                Name,
                null);
        }
    }
}
