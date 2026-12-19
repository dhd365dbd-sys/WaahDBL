using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 的 DDL 渲染（D364）：<c>CREATE / DROP TABLE</c>、加删改列、建删索引。
    /// <para>
    /// 类型映射与临时表（<c>RenderColumnType</c>）同口径，但这里是<b>正式建表</b>：
    /// 字符串缺省 <c>nvarchar(max)</c>，时间用 <c>datetime2</c>（不是 <c>datetime</c>），
    /// <c>TimeSpan</c> 默认 <c>bigint</c>（ticks），<see cref="DdlColumn.StoreTimeSpanAsTime"/>
    /// 为真时落 <c>time</c>。
    /// </para>
    /// <para>
    /// 注释走 <c>sys.sp_addextendedproperty</c> —— 它<b>必须</b>先知道 schema，故表定义没给
    /// <c>Schema</c> 时写注释会在构建期抛，而不是猜 <c>dbo</c>。
    /// </para>
    /// </summary>
    public sealed partial class SqlServerDialect : IDdlDialect
    {
        /// <inheritdoc />
        public IList<string> RenderCreateTable(DdlTable table)
        {
            DdlDefinitionGuard.ValidateTable(table, Name);

            List<string> statements = new List<string>();
            StringBuilder sb = new StringBuilder();
            string target = QualifiedTableName.Render(this, table.Schema, table.Name);

            sb.Append("CREATE TABLE ").Append(target).Append(" (");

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

            if (!string.IsNullOrEmpty(table.Comment))
            {
                statements.Add(RenderExtendedProperty(table.Schema, table.Name, table.Comment, null));
            }

            for (int i = 0; i < table.Columns.Count; i++)
            {
                DdlColumn column = table.Columns[i];
                if (!string.IsNullOrEmpty(column.Comment))
                {
                    statements.Add(RenderExtendedProperty(table.Schema, table.Name, null, column));
                }
            }

            if (table.Indexes != null)
            {
                for (int i = 0; i < table.Indexes.Count; i++)
                {
                    statements.Add(RenderCreateIndex(table.Schema, table.Name, table.Indexes[i]));
                }
            }

            return statements;
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>SQL Server 没有 <c>CREATE TABLE IF NOT EXISTS</c></b>，用 <c>OBJECT_ID</c> 判存在后
        /// 把<b>整批语句</b>（建表 + 注释 + 索引）包进同一个 <c>IF</c> 块。
        /// <para>
        /// 为什么不给每条语句各包一层：表存在时索引与扩展属性<b>也一定已经存在</b>，
        /// 外层判一次就够；逐条判反而会在「表存在但索引被人手工删过」时补建出半套结构 ——
        /// 那不是「幂等建表」的语义。
        /// </para>
        /// </remarks>
        public IList<string> RenderCreateTableIfNotExists(DdlTable table)
        {
            IList<string> inner = RenderCreateTable(table);

            StringBuilder sb = new StringBuilder();
            sb.Append("IF OBJECT_ID(N'")
              .Append(EscapeLiteral(QualifiedTableName.Render(this, table.Schema, table.Name)))
              .Append("', N'U') IS NULL\r\nBEGIN\r\n");

            for (int i = 0; i < inner.Count; i++)
            {
                sb.Append(inner[i]).Append("\r\n");
            }

            sb.Append("END");
            return new string[] { sb.ToString() };
        }

        /// <inheritdoc />
        public string RenderDropTable(string schema, string table)
        {
            return "DROP TABLE " + QualifiedTableName.Render(this, schema, table);
        }

        /// <inheritdoc />
        /// <remarks>SQL Server 2016+ 原生支持 <c>DROP TABLE IF EXISTS</c>（本项目基线 2022）。</remarks>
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
            sb.Append("ALTER TABLE ").Append(QualifiedTableName.Render(this, schema, table)).Append(" ADD ");
            AppendColumnDefinition(sb, column);
            statements.Add(sb.ToString());

            if (!string.IsNullOrEmpty(column.Comment))
            {
                statements.Add(RenderExtendedProperty(schema, table, null, column));
            }

            return statements;
        }

        /// <inheritdoc />
        public string RenderDropColumn(string schema, string table, string column, bool cascade)
        {
            if (cascade)
            {
                throw new WaahDBL.NotSupportedException(
                    "SQL Server 没有 DROP COLUMN … CASCADE。列被索引 / 约束 / 计算列引用时，"
                    + "普通 DROP COLUMN 直接报错 5074「The index '…' is dependent on column '…'」"
                    + "（真库实测），必须先删依赖。",
                    "DDL.DROP COLUMN",
                    Name,
                    null);
            }

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP COLUMN " + QuoteIdentifier(column);
        }

        /// <inheritdoc />
        public IList<string> RenderAlterColumn(string schema, string table, DdlColumn column)
        {
            DdlDefinitionGuard.ValidateColumn(column, Name);
            ColumnFeatureGuard.ValidateConvertUsing(this, column, false);

            if (column.IsIdentity)
            {
                throw new WaahDBL.NotSupportedException(
                    "SQL Server 不能通过 ALTER COLUMN 增删自增属性（列已是/不是 IDENTITY 都改不了）。"
                    + "需要改自增只能重建表。",
                    "DDL.ALTER COLUMN",
                    Name,
                    null);
            }

            if (!string.IsNullOrEmpty(column.Comment))
            {
                throw new WaahDBL.NotSupportedException(
                    "改列不支持同时修改注释；SQL Server 的注释是独立的 sp_addextendedproperty 调用。",
                    "DDL.ALTER COLUMN",
                    Name,
                    null);
            }

            if (!string.IsNullOrEmpty(column.DefaultSql))
            {
                throw new WaahDBL.NotSupportedException(
                    "SQL Server 的 ALTER COLUMN 不接受 DEFAULT（默认值挂在独立约束上）。"
                    + "改默认值请用 db.Ddl.SetColumnDefault / DropColumnDefault（D379），"
                    + "它们发给库的是 ALTER TABLE … ADD CONSTRAINT … DEFAULT … FOR …。",
                    "DDL.ALTER COLUMN",
                    Name,
                    null);
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("ALTER TABLE ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" ALTER COLUMN ").Append(QuoteIdentifier(column.Name)).Append(' ');
            sb.Append(RenderDdlType(column));
            sb.Append(column.IsNullable ? " NULL" : " NOT NULL");

            return new string[] { sb.ToString() };
        }

        // ───────────────── 表结构变更（D386） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// SQL Server 没有 <c>CREATE TABLE … AS SELECT</c>，只有 <c>SELECT … INTO</c>。
        /// 为了接受"任意一条 SELECT"，这里把用户语句包成派生表：
        /// <c>SELECT * INTO t FROM (&lt;select&gt;) AS [__waahdbl_ctas]</c>（真库实测可用）。
        /// 三条由此而来的限制（真库实测）：不能以 <c>WITH</c> 开头（CTE 必须在语句最前）、
        /// 派生表里不能带裸 <c>ORDER BY</c>（要限量请用 <c>TOP</c>）、列名不能重复。
        /// <para>
        /// <b>结构推断是引擎的事</b>：<c>SELECT … INTO</c> 复制 NOT NULL <b>和 IDENTITY</b>、
        /// 不复制默认值与索引（真库实测）。<c>IF NOT EXISTS</c> 在这里没有对应写法 → 抛。
        /// </para>
        /// </remarks>
        public string RenderCreateTableAs(string schema, string table, string selectSql, bool ifNotExists)
        {
            if (ifNotExists)
            {
                throw new WaahDBL.NotSupportedException(
                    "SQL Server 的 SELECT … INTO 没有 IF NOT EXISTS 写法（它本身就是「表必须不存在」）。"
                    + "要幂等请先 db.Schema.TableExists 判断再调用 —— 两步之间没有并发保护。",
                    "DDL.CREATE TABLE AS",
                    Name,
                    null);
            }

            string trimmed = selectSql.TrimStart();
            if (trimmed.Length >= 4
                && string.Compare(trimmed.Substring(0, 4), "WITH", StringComparison.OrdinalIgnoreCase) == 0
                && (trimmed.Length == 4 || char.IsWhiteSpace(trimmed[4])))
            {
                throw new WaahDBL.NotSupportedException(
                    "SQL Server 的 CTAS 走 SELECT … INTO，本库把 SELECT 包进派生表，"
                    + "而派生表里不能以 WITH 开头（CTE 必须在整条语句最前）。"
                    + "请把 CTE 改写成子查询，或直接用 db.Ado 发 SELECT … INTO 原句。",
                    "DDL.CREATE TABLE AS",
                    Name,
                    null);
            }

            return "SELECT * INTO " + QualifiedTableName.Render(this, schema, table)
                + " FROM (" + selectSql + ") AS " + QuoteIdentifier("__waahdbl_ctas");
        }

        /// <inheritdoc />
        /// <remarks>
        /// SQL Server 只能 <c>SELECT * INTO t FROM src WHERE 1 = 0</c>：真库实测它<b>复制 NOT NULL
        /// 与 IDENTITY，但不复制默认值和索引</b>（索引数 = 0）。那正是 LIKE 的全部价值，
        /// 所以这里不降级 —— 要么接受"只有列"，要么用 <c>db.Ado</c> 之后自己补索引。
        /// </remarks>
        public string RenderCreateTableLike(string schema, string table, string sourceSchema, string sourceTable)
        {
            throw new WaahDBL.NotSupportedException(
                "SQL Server 没有 CREATE TABLE … LIKE。SELECT * INTO 只能复制列（含 NOT NULL 与 IDENTITY），"
                + "不复制默认值、约束、索引（真库实测索引数 = 0）。"
                + "要「只拿列结构」，请用 CreateTableAs(\"SELECT * FROM 源表 WHERE 1 = 0\") 再自己补索引；"
                + "要完整结构请用 db.Ado 发原句。",
                "DDL.LIKE",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 真库实测：<c>ALTER TABLE … ALTER COLUMN c INT IDENTITY(1,1)</c> 报
        /// 「Incorrect syntax near the keyword 'IDENTITY'」—— SQL Server 没有任何办法
        /// 给已有列补 IDENTITY，只能新建一列（<c>ADD 新列 INT IDENTITY</c>）再搬数据。
        /// </remarks>
        public string RenderAddIdentity(string schema, string table, string column, long? seed, long? increment)
        {
            throw new WaahDBL.NotSupportedException(
                "SQL Server 不能给已有列加 IDENTITY（真库实测 ALTER COLUMN 带 IDENTITY 是语法错）。"
                + "只能新增一列 INT IDENTITY，把旧列数据搬过去，再删旧列 / 改名；或重建表。",
                "DDL.IDENTITY",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>SQL Server 也没有"去掉 IDENTITY"的写法（真库实测同样是语法错）—— 只能重建表。</remarks>
        public string RenderDropIdentity(string schema, string table, string column)
        {
            throw new WaahDBL.NotSupportedException(
                "SQL Server 不能去掉已有列的 IDENTITY（没有 DROP IDENTITY 语法）。"
                + "只能建新表（不带 IDENTITY）→ 灌数据（SET IDENTITY_INSERT 或直接复制）→ 删旧表 → 改名。",
                "DDL.IDENTITY",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>SQL Server 只有 DROP COLUMN，没有"标记未使用"的中间态。</remarks>
        public string RenderSetColumnUnused(string schema, string table, string column)
        {
            throw new WaahDBL.NotSupportedException(
                "SQL Server 没有 SET UNUSED（只有 DROP COLUMN，没有「标记未使用」的中间态）。"
                + "要停止使用某列：sp_rename 改名保留数据，或 DROP COLUMN 直接删。",
                "DDL.UNUSED",
                Name,
                null);
        }

        // ───────────────── 改 / 删默认值（D379） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// SQL Server 的默认值是<b>独立约束对象</b>，所以「改默认值」不是 <c>ALTER COLUMN</c>
        /// 而是 <c>ADD CONSTRAINT</c>：<b>名字是语法要求的</b>（没有匿名写法），
        /// 未给时按 <c>DF_&lt;表&gt;_&lt;列&gt;</c> 补。
        /// <para>
        /// <b>已有默认值时这条会报错而不是替换</b>（错误 1781：列已有一个 DEFAULT）。
        /// 要「改」先 <c>DropColumnDefault</c> 删掉旧的 —— 本库不替你「先查再删」。
        /// </para>
        /// </remarks>
        public string RenderSetColumnDefault(
            string schema, string table, string column, string defaultSql, string constraintName)
        {
            string name = DdlDefinitionGuard.ResolveDefaultConstraintName(table, column, constraintName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ADD CONSTRAINT " + QuoteIdentifier(name)
                + " DEFAULT " + defaultSql
                + " FOR " + QuoteIdentifier(column);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 按<b>约束名</b>删（SQL Server 没有 <c>ALTER COLUMN … DROP DEFAULT</c>）。
        /// 默认名与 <see cref="RenderSetColumnDefault"/> 同口径；建表时内联默认值由库自动命名
        /// （<c>DF__t__c__1A2B3C</c>），那种情况必须显式传名。
        /// </remarks>
        public string RenderDropColumnDefault(
            string schema, string table, string column, string constraintName)
        {
            string name = DdlDefinitionGuard.ResolveDefaultConstraintName(table, column, constraintName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CONSTRAINT " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        public string RenderCreateIndex(string schema, string table, DdlIndex index)
        {
            DdlDefinitionGuard.ValidateIndex(index, Name);
            // SS 有聚簇控制（Clustered）、没有可插拔方法（Method）。
            // 判据挂在**这里**一份就够：幂等出口 RenderCreateIndexIfNotExists 内部就调本方法，
            // 不会绕过（D383）。
            IndexFeatureGuard.Validate(this, index, false, true);

            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE ");
            if (index.IsUnique)
            {
                sb.Append("UNIQUE ");
            }

            // D383：CLUSTERED / NONCLUSTERED 的位置是 CREATE [UNIQUE] [CLUSTERED|NONCLUSTERED] INDEX。
            //   null 不写（SS 默认非聚簇），显式 false 才写 NONCLUSTERED。
            if (index.Clustered.HasValue)
            {
                sb.Append(index.Clustered.Value ? "CLUSTERED " : "NONCLUSTERED ");
            }

            sb.Append("INDEX ").Append(QuoteIdentifier(index.Name));
            sb.Append(" ON ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" (").Append(IndexColumnRenderer.Join(
                this, index.Columns, IndexExpressionSyntax.Unsupported, false)).Append(')');
            AppendIndexInclude(sb, index);
            AppendIndexFilter(sb, index);
            AppendIndexOptions(sb, index);
            return sb.ToString();
        }

        /// <summary>
        /// <c>WITH (ONLINE = ON)</c> 片段（D382）。<b>必须排在 <c>INCLUDE</c> 与 <c>WHERE</c> 之后</b>：
        /// T-SQL 的 <c>WITH</c> 是整条语句的最后一段，写前面就是语法错误。
        /// <para>
        /// 版次不判：<c>ONLINE = ON</c> 只有企业版 / 开发者版支持，标准版执行时报错。
        /// 本库照渲染 —— 静默降级成离线建，调用方会以为「没锁表」。
        /// </para>
        /// </summary>
        private static void AppendIndexOptions(StringBuilder sb, DdlIndex index)
        {
            if (!index.Online)
            {
                return;
            }

            sb.Append(" WITH (ONLINE = ON)");
        }

        /// <summary>
        /// <c>INCLUDE (…)</c> 片段（D376）。<b>建索引与幂等建索引共用</b> ——
        /// 两处各写一份的话，幂等分支会静默丢掉覆盖列（语句仍成功，只是索引变了形）。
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
        /// <c>WHERE …</c> 片段（D376，SQL Server 称「筛选索引」）。<b>原样拼原文</b>，
        /// 不解析、不加引用符（与 <c>DdlColumn.Check</c> 同一口径）。
        /// <para>
        /// 位置必须在 <c>INCLUDE</c> <b>之后</b>：T-SQL 的语法是
        /// <c>CREATE INDEX … (键) INCLUDE (…) WHERE &lt;谓词&gt;</c>，写反是语法错误。
        /// </para>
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
        /// SQL Server 没有 <c>CREATE INDEX IF NOT EXISTS</c>，用 <c>sys.indexes</c> 判存在后条件执行。
        /// <para>
        /// 判据是「这张表上有没有同名索引」（<c>object_id</c> + <c>name</c>）——
        /// 只看名字会在跨表重名时误判，只看 <c>object_id</c> 又会把「表上已有别的索引」当成命中。
        /// </para>
        /// </remarks>
        public string RenderCreateIndexIfNotExists(string schema, string table, DdlIndex index)
        {
            DdlDefinitionGuard.ValidateIndex(index, Name);

            StringBuilder sb = new StringBuilder();
            sb.Append("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'")
              .Append(EscapeLiteral(index.Name))
              .Append("' AND object_id = OBJECT_ID(N'")
              .Append(EscapeLiteral(QualifiedTableName.Render(this, schema, table)))
              .Append("'))\r\nBEGIN\r\n")
              .Append(RenderCreateIndex(schema, table, index))
              .Append("\r\nEND");
            return sb.ToString();
        }

        /// <inheritdoc />
        public string RenderDropIndex(string schema, string table, string indexName)
        {
            return "DROP INDEX " + QuoteIdentifier(indexName)
                + " ON " + QualifiedTableName.Render(this, schema, table);
        }

        /// <inheritdoc />
        /// <remarks>
        /// SQL Server 没有 <c>DROP INDEX IF EXISTS</c>（2016+ 也没有），用 <c>sys.indexes</c> 判存在后条件执行。
        /// <para>
        /// 判据与 <see cref="RenderCreateIndexIfNotExists"/> 同一口径（<c>name</c> + <c>object_id</c>）：
        /// 只看名字会把别的表上的同名索引当成命中，只看 <c>object_id</c> 又会把「表上已有别的索引」当成命中。
        /// </para>
        /// </remarks>
        public string RenderDropIndexIfExists(string schema, string table, string indexName)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'")
              .Append(EscapeLiteral(indexName))
              .Append("' AND object_id = OBJECT_ID(N'")
              .Append(EscapeLiteral(QualifiedTableName.Render(this, schema, table)))
              .Append("'))\r\nBEGIN\r\n")
              .Append(RenderDropIndex(schema, table, indexName))
              .Append("\r\nEND");
            return sb.ToString();
        }

        /// <inheritdoc />
        /// <remarks>
        /// 走 <c>sp_rename</c>，<c>@objtype</c> 是 <c>'INDEX'</c> —— <b>与约束的 <c>'OBJECT'</c> 不同</b>
        /// （写反了两边都报「参数不对」）。
        /// <para>
        /// ★ <b><c>@objname</c> 对索引是三段 <c>schema.table.index</c></b>，而约束只要两段
        /// <c>schema.constraint</c>（D375 的坑）。原因是归属层级不同：索引挂在<b>表</b>上，
        /// 约束是 <b>schema 级</b>对象。把索引写成两段会报「找不到对象」或改错东西。
        /// </para>
        /// </remarks>
        public string RenderRenameIndex(string schema, string table, string indexName, string newName)
        {
            DdlDefinitionGuard.ValidateIndexRename(indexName, newName);
            return "EXEC sys.sp_rename N'" + EscapeLiteral(ObjectPath(schema, table) + "." + indexName)
                + "', N'" + EscapeLiteral(newName) + "', N'INDEX'";
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// 与建表时的 <c>AppendPrimaryKey</c> 同一个命名口径（<c>PK_&lt;表名&gt;</c>），
        /// 所以「建表 → 删主键」不传名字也能对上。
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
        /// 默认名 <c>UQ_&lt;表&gt;_&lt;首列&gt;</c>，与建表口 <c>AppendUniqueConstraints</c> 同一口径。
        /// 表里已有重复值时由数据库拒绝（建唯一索引失败），本库不预检。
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
        /// SQL Server <b>没有</b> <c>ALTER TABLE … RENAME CONSTRAINT</c>，只能走 <c>sp_rename</c>。
        /// 四种约束（主键 / 唯一 / 外键 / 检查）在 <c>sp_rename</c> 眼里都是 <c>'OBJECT'</c>；
        /// <b>索引才用 <c>'INDEX'</c></b> —— 写成 OBJECT 改索引会报错，反之亦然。
        /// <para>
        /// ★ <b><c>@objname</c> 只能两段：<c>schema.constraint</c>，不能是三段。</b>
        /// <c>sp_rename</c> 把三段名解析成 <c>database.schema.object</c>，于是
        /// <c>myschema.mytable.CK_x</c> 里的 <c>mytable</c> 被当成 schema，
        /// 报的是「@objname 有歧义或 @objtype (OBJECT) 不对」—— 真库实测踩到过。
        /// 约束在 SQL Server 里是 <b>schema 级对象</b>（同 schema 内名字唯一），
        /// 所以拿掉表名不影响定位。
        /// </para>
        /// <para>
        /// <c>@objname</c> 是字符串字面量（不是标识符），所以按 D369 的口径拼点分形态并转义单引号。
        /// </para>
        /// <para>
        /// 官方文档明确警告：改名不会更新引用该约束的依赖对象。本库照渲染、不预检依赖
        /// （那要扫全部模块文本，属于 P-05「按文本猜语义」的禁区）。
        /// </para>
        /// </remarks>
        public string RenderRenameConstraint(string schema, string table, string constraintName, string newName)
        {
            DdlDefinitionGuard.ValidateConstraintRename(constraintName, newName);
            return "EXEC sys.sp_rename N'" + EscapeLiteral(ObjectPath(schema, constraintName))
                + "', N'" + EscapeLiteral(newName) + "', N'OBJECT'";
        }

        // ───────────────── 改名与改注释（D369） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>sp_rename</c> 的 <c>@objname</c> 是<b>字符串字面量</b>而不是标识符，
        /// 所以写 <c>[t]</c> 进去会被当成名字的一部分。这里用 <c>schema.table</c> 的点分原样形态，
        /// 只有名字里真带特殊字符时才需要引号 —— 那种情况交给调用方的 <c>Schema</c> / 表名本身处理。
        /// </remarks>
        public string RenderRenameTable(string schema, string table, string newName)
        {
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            return "EXEC sys.sp_rename N'" + EscapeLiteral(ObjectPath(schema, table))
                + "', N'" + EscapeLiteral(newName) + "', N'OBJECT'";
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>ALTER SCHEMA &lt;目标&gt; TRANSFER &lt;源.表&gt;</c>：目标 schema 写在前面，源写成两段限定名。
        /// 真库实测：数据 / 索引 / 约束保留，指向它的外键自动改指新 schema；可在事务内执行并回滚；
        /// 目标 schema 不存在报「Cannot alter the schema … does not exist」，
        /// 目标表已存在报「The object with name … already exists」；<b>源 = 目标时静默成功</b>
        /// （表原地不动）—— 相同 schema 已由 <c>DdlStatementBuilder.SetTableSchema</c> 在构建期拦掉。
        /// </remarks>
        public string RenderSetTableSchema(string schema, string table, string newSchema)
        {
            return "ALTER SCHEMA " + QuoteIdentifier(newSchema)
                + " TRANSFER " + QualifiedTableName.Render(this, schema, table);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 列改名要求 <c>@objname</c> 写成 <c>schema.table.column</c>，且 <c>@objtype</c> 必须是
        /// <c>'COLUMN'</c> —— 漏了它会按 OBJECT 处理、重命名错对象。<c>@newname</c> 只能是裸名。
        /// </remarks>
        public string RenderRenameColumn(string schema, string table, string column, string newName)
        {
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            return "EXEC sys.sp_rename N'" + EscapeLiteral(ObjectPath(schema, table) + "." + column)
                + "', N'" + EscapeLiteral(newName) + "', N'COLUMN'";
        }

        /// <inheritdoc />
        public string RenderSetTableComment(string schema, string table, string comment)
        {
            return RenderExtendedPropertyStatement(schema, table, null, comment);
        }

        /// <inheritdoc />
        public string RenderSetColumnComment(string schema, string table, string column, string comment)
        {
            return RenderExtendedPropertyStatement(schema, table, column, comment);
        }

        // ───────────────── 索引重建与注释（D383） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>ALTER INDEX &lt;索引&gt; ON &lt;表&gt; REBUILD</c>。<b>表名是必填的</b> ——
        /// SS 的索引挂在表上，光给索引名定位不到（真库实测：漏了 <c>ON</c> 报
        /// 「Incorrect syntax near 'REBUILD'」，报文完全指不出缺了什么）。
        /// <para>
        /// <b>重建期间索引仍可读</b>（SS 的 <c>REBUILD</c> 默认在线读），但要占额外空间与 CPU，
        /// 且会重建统计信息 —— 那是它的用途，不是副作用。
        /// </para>
        /// </remarks>
        public string RenderRebuildIndex(string schema, string table, string indexName)
        {
            return "ALTER INDEX " + QuoteIdentifier(indexName)
                + " ON " + QualifiedTableName.Render(this, schema, table) + " REBUILD";
        }

        /// <inheritdoc />
        /// <remarks>
        /// 走扩展属性：<b>索引的 <c>class = 7</c>，<c>minor_id</c> 是 <c>index_id</c></b> ——
        /// 与表（<c>class = 1</c>、<c>minor_id = 0</c>）和列（<c>minor_id = ColumnId</c>）都不同。
        /// <para>
        /// <b>为什么另开一份而不是复用 <see cref="RenderExtendedPropertyStatement"/></b>：
        /// 那个方法的存在性判据写死为 <c>class = 1</c> + <c>minor_id</c> 的列语义，
        /// 索引需要 <c>class = 7</c> + 子查询取 <c>index_id</c>。判据不同就是不同的事，
        /// 硬塞进一个方法只会让两条判据互相污染。
        /// </para>
        /// <para>
        /// 「先判存在再 update / add」的结构与表 / 列注释一致：<c>sp_updateextendedproperty</c>
        /// 在属性不存在时报错，<c>sp_addextendedproperty</c> 在已存在时报错 —— 两条都只在一半
        /// 情形下成功，所以必须一条 T-SQL 里先判。
        /// </para>
        /// </remarks>
        public string RenderSetIndexComment(string schema, string table, string indexName, string comment)
        {
            if (string.IsNullOrEmpty(schema))
            {
                throw new WaahDBL.NotSupportedException(
                    "SQL Server 的索引注释走 sys.sp_*extendedproperty，它必须知道对象的 schema。"
                    + "请在 schema 参数上显式给出（通常 \"dbo\"），本库不猜默认 schema。",
                    "DDL.COMMENT",
                    Name,
                    null);
            }

            string objectId = "OBJECT_ID(N'" + EscapeLiteral(QualifiedTableName.Render(this, schema, table)) + "')";
            string level = ", @level0type=N'SCHEMA', @level0name=N'" + EscapeLiteral(schema) + "'"
                + ", @level1type=N'TABLE', @level1name=N'" + EscapeLiteral(table) + "'"
                + ", @level2type=N'INDEX', @level2name=N'" + EscapeLiteral(indexName) + "'";
            const string nameArg = "@name=N'MS_Description'";

            StringBuilder sb = new StringBuilder();
            // 存在性判据：class = 7（索引）+ major_id = 表 + minor_id = 该索引的 index_id。
            // 三个条件缺一不可：只判 class + major_id 会在表上多个索引都有注释时命中错的那个。
            sb.Append("IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE name = N'MS_Description'")
              .Append(" AND class = 7 AND major_id = ").Append(objectId)
              .Append(" AND minor_id = (SELECT index_id FROM sys.indexes WHERE object_id = ")
              .Append(objectId).Append(" AND name = N'").Append(EscapeLiteral(indexName)).Append("'))");

            sb.Append(" EXEC sys.sp_updateextendedproperty ").Append(nameArg)
              .Append(", @value=N'").Append(EscapeLiteral(comment)).Append('\'')
              .Append(level);

            if (!string.IsNullOrEmpty(comment))
            {
                sb.Append(" ELSE EXEC sys.sp_addextendedproperty ").Append(nameArg)
                  .Append(", @value=N'").Append(EscapeLiteral(comment)).Append('\'')
                  .Append(level);
            }
            else
            {
                sb.Append(" ELSE SELECT 1");
            }

            return sb.ToString();
        }

        /// <summary>
        /// 改扩属性：<b>一条 T-SQL 里先判存在再决定 update / add</b>。
        /// <para>
        /// <b>为什么不能只发 update</b>：<c>sp_updateextendedproperty</c> 在属性不存在时报
        /// 「属性不存在」，而 <c>sp_addextendedproperty</c> 在已存在时报「属性已存在」——
        /// 两条都只在<b>一半</b>的情形下成功。调用方要的是「设成这个值」，
        /// 不该被迫先查一遍再决定发哪条（那还有并发窗口）。
        /// </para>
        /// <para>
        /// <c>comment</c> 为 null / 空串表示<b>清除</b>注释：属性存在时把它<b>设成空串</b>
        /// （<c>@value=N''</c>），属性不存在时什么都不做。
        /// <b>不是</b> <c>sp_dropextendedproperty</c> —— 那句旧注释与实现不符（P-09）。
        /// 空串与「没有属性」在读侧都体现为「没有注释」，行为上等价；区别只是
        /// <c>sys.extended_properties</c> 里会留一行空值。
        /// </para>
        /// </summary>
        private string RenderExtendedPropertyStatement(
            string schema, string table, string columnName, string comment)
        {
            if (string.IsNullOrEmpty(schema))
            {
                throw new WaahDBL.NotSupportedException(
                    "SQL Server 的表 / 列注释走 sys.sp_*extendedproperty，它必须知道对象的 schema。"
                    + "请在 schema 参数上显式给出（通常 \"dbo\"），本库不猜默认 schema。",
                    "DDL.COMMENT",
                    "SqlServer",
                    null);
            }

            string l0 = ", @level0type=N'SCHEMA', @level0name=N'" + EscapeLiteral(schema) + "'";
            string l1 = ", @level1type=N'TABLE', @level1name=N'" + EscapeLiteral(table) + "'";
            string level = l0 + l1;
            bool isColumn = !string.IsNullOrEmpty(columnName);
            if (isColumn)
            {
                level += ", @level2type=N'COLUMN', @level2name=N'" + EscapeLiteral(columnName) + "'";
            }

            const string nameArg = "@name=N'MS_Description'";
            StringBuilder sb = new StringBuilder();
            sb.Append("IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE name = N'MS_Description'")
              .Append(" AND class = 1 AND major_id = OBJECT_ID(N'")
              .Append(EscapeLiteral(ObjectPath(schema, table))).Append("')");

            if (isColumn)
            {
                sb.Append(" AND minor_id = COLUMNPROPERTY(OBJECT_ID(N'")
                  .Append(EscapeLiteral(ObjectPath(schema, table))).Append("'), N'")
                  .Append(EscapeLiteral(columnName)).Append("', 'ColumnId')");
            }
            else
            {
                sb.Append(" AND minor_id = 0");
            }

            sb.Append(')');

            // 存在 ⇒ update / drop；不存在 ⇒ add（仅当要给值）。
            sb.Append(" EXEC sys.sp_updateextendedproperty ").Append(nameArg)
              .Append(", @value=N'").Append(EscapeLiteral(comment)).Append('\'')
              .Append(level);

            if (!string.IsNullOrEmpty(comment))
            {
                sb.Append(" ELSE EXEC sys.sp_addextendedproperty ").Append(nameArg)
                  .Append(", @value=N'").Append(EscapeLiteral(comment)).Append('\'')
                  .Append(level);
            }
            else
            {
                // 清除时：不存在就什么都不做（避免 drop 报错）。
                sb.Append(" ELSE SELECT 1");
            }

            return sb.ToString();
        }

        /// <summary>把 schema + 表名拼成 <c>sp_rename</c> 的 <c>@objname</c> 形态（点分，无引号）。</summary>
        private static string ObjectPath(string schema, string table)
        {
            return string.IsNullOrEmpty(schema) ? table : schema + "." + table;
        }

        // ───────────────────────── 片段 ─────────────────────────

        private void AppendColumnDefinition(StringBuilder sb, DdlColumn column)
        {
            ColumnFeatureGuard.Validate(this, column, true, true, true, true);

            sb.Append(QuoteIdentifier(column.Name)).Append(' ');

            // 行版本列（D385）：类型由数据库定死，没有再挂其他子句的位置。
            if (column.IsRowVersion)
            {
                sb.Append("ROWVERSION");
                return;
            }

            bool generated = !string.IsNullOrEmpty(column.GeneratedSql);

            // 生成列（D385）：SQL Server 的计算列<b>不能带类型</b> ——
            //   真库实测 `[b] INT AS ([a] * 2)` 报 "Incorrect syntax near the keyword 'AS'"，
            //   正确写法是 `[b] AS ([a] * 2) [PERSISTED]`。
            if (generated)
            {
                sb.Append("AS (").Append(column.GeneratedSql).Append(')');

                // PERSISTED 才是"存下来"；不写就是每次查询时算。
                if (column.Stored)
                {
                    sb.Append(" PERSISTED");
                }

                // 生成列不写 NULL / NOT NULL：值由表达式决定，写与不写都不影响语义，
                //   而五家对"生成列能不能带 NOT NULL"的说法不一致 —— 省略最安全。
                if (!string.IsNullOrEmpty(column.Check))
                {
                    sb.Append(" CHECK (").Append(column.Check).Append(')');
                }

                return;
            }

            sb.Append(RenderDdlType(column));

            // 列级排序规则（D385）：紧跟类型。
            if (!string.IsNullOrEmpty(column.Collate))
            {
                sb.Append(" COLLATE ").Append(column.Collate);
            }

            if (column.IsIdentity)
            {
                // 种子 / 步长：给了就用，没给走 SQL Server 默认的 (1,1)。
                sb.Append(" IDENTITY(")
                  .Append(column.IdentitySeed ?? 1)
                  .Append(',')
                  .Append(column.IdentityIncrement ?? 1)
                  .Append(')');
            }

            if (!string.IsNullOrEmpty(column.DefaultSql))
            {
                // 命名默认约束（D378）：SS 的 DEFAULT 是独立对象，名字就写在这个列约束上。
                //   不给名字时 SQL Server 自己生成 DF__表名__列名__哈希 —— 那个名字只能从目录查到。
                if (!string.IsNullOrEmpty(column.DefaultConstraintName))
                {
                    sb.Append(" CONSTRAINT ").Append(QuoteIdentifier(column.DefaultConstraintName));
                }

                sb.Append(" DEFAULT ").Append(column.DefaultSql);
            }

            // 主键 / 自增列必须是 NOT NULL —— 以数据库事实为准，不照抄 IsNullable。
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
        /// 表级检查约束（D376）。<b>可命名</b>，是事后 <c>DROP CONSTRAINT</c> / <c>RENAME CONSTRAINT</c>
        /// 的前提；默认名 <c>CK_&lt;表名&gt;</c> 与事后 <c>AddCheckConstraint</c> 同一口径。
        /// <para>
        /// 表达式原样拼进 <c>CHECK (…)</c>，本库不解析、不加引用符 —— 与列级
        /// <see cref="DdlColumn.Check"/> 一致。
        /// </para>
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
        /// 这两个出口若各写一份，「SET NULL 漏掉」只会在一半路径上出现。
        /// <para>
        /// 顺序固定 <c>ON DELETE</c> 在前：五家语法都不要求顺序，固定下来只为了让黄金文本稳定。
        /// </para>
        /// </summary>
        private static void AppendReferentialActions(StringBuilder sb, DdlForeignKey foreignKey)
        {
            DdlDefinitionGuard.RequireNoForeignKeyDeferral(
                foreignKey.Deferral,
                DialectName,
                "SQL Server 不支持 DEFERRABLE 外键约束（语法里没有这个关键字，真库实测报 102 语法错）。"
                + "外键只能每条语句末即时检查；如果只是想灌数时跳过检查，请改用表级开关 "
                + "db.Ddl.DisableTableForeignKeyChecks(table, schema)（D388）—— 那是「不检查」，"
                + "而且恢复时可用 validateExisting=true 校验存量行，不是「延迟到提交」。");

            AppendReferentialAction(sb, "DELETE", foreignKey.OnDelete);
            AppendReferentialAction(sb, "UPDATE", foreignKey.OnUpdate);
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

        private static string RenderExtendedProperty(
            string schema, string table, string tableComment, DdlColumn column)
        {
            if (string.IsNullOrEmpty(schema))
            {
                throw new WaahDBL.NotSupportedException(
                    "SQL Server 的表 / 列注释走 sys.sp_addextendedproperty，它必须知道对象的 schema。"
                    + "请在 DdlTable.Schema 上显式给出（通常 \"dbo\"），本库不猜默认 schema。",
                    "DDL.COMMENT",
                    "SqlServer",
                    null);
            }

            string value = column == null ? tableComment : column.Comment;
            StringBuilder sb = new StringBuilder();
            sb.Append("EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'");
            sb.Append(EscapeLiteral(value)).Append('\'');
            sb.Append(", @level0type=N'SCHEMA', @level0name=N'").Append(EscapeLiteral(schema)).Append('\'');
            sb.Append(", @level1type=N'TABLE', @level1name=N'").Append(EscapeLiteral(table)).Append('\'');

            if (column != null)
            {
                sb.Append(", @level2type=N'COLUMN', @level2name=N'")
                  .Append(EscapeLiteral(column.Name)).Append('\'');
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

            if (t == typeof(bool)) return "bit";
            if (t == typeof(Guid)) return "uniqueidentifier";
            if (t == typeof(decimal)) return "decimal(" + Precision(column) + "," + Scale(column) + ")";
            if (t == typeof(ulong)) return "decimal(20,0)";
            if (t == typeof(DateTime)) return "datetime2";
            if (t == typeof(DateTimeOffset)) return "datetimeoffset";
            if (t == typeof(DateOnly)) return "date";
            if (t == typeof(TimeOnly)) return "time";
            if (t == typeof(TimeSpan)) return column.StoreTimeSpanAsTime ? "time" : "bigint";
            if (t == typeof(byte[])) return column.Length > 0 ? "varbinary(" + column.Length + ")" : "varbinary(max)";
            if (t == typeof(string))
            {
                if (column.Length <= 0 || column.Length > 4000)
                {
                    return "nvarchar(max)";
                }

                return "nvarchar(" + column.Length + ")";
            }

            if (t == typeof(int)) return "int";
            if (t == typeof(long)) return "bigint";
            if (t == typeof(short)) return "smallint";
            if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(ushort)) return "int";
            if (t == typeof(uint)) return "bigint";
            if (t == typeof(float)) return "real";
            if (t == typeof(double)) return "float";

            throw UnsupportedType(column, t);
        }

        private static WaahDBL.NotSupportedException UnsupportedType(DdlColumn column, Type clrType)
        {
            return new WaahDBL.NotSupportedException(
                "列 \"" + column.Name + "\" 的 CLR 类型 " + clrType.FullName
                + " 没有到 SqlServer 列类型的映射。请改用 DdlColumn.DbType 直接给 SQL 类型。",
                "DDL.TYPE",
                "SqlServer",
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
        /// 见 <see cref="DdlSequence"/>。不循环写成 <c>NO CYCLE</c>（两个词）。
        /// 真库实测：<c>CACHE 1</c> 接受、<c>CACHE 0</c> 报「must be greater than 0」——
        /// 那是它的下限，本库在构建期先拦（<c>DdlDefinitionGuard.ValidateSequence</c>）。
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
        /// 三项各一条语句 —— 顺序规则各家不同，合并写等于把「顺序」押在方言上。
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
        /// <c>NEXT VALUE FOR</c> 是表达式形态，<b>不是</b>函数 —— 写成 <c>NEXTVAL(…)</c> 是语法错。
        /// </remarks>
        public string RenderSequenceNextValue(string schema, string sequenceName)
        {
            return "SELECT NEXT VALUE FOR " + QualifiedTableName.Render(this, schema, sequenceName);
        }

        // ───────────────── 库 / schema 作用域（D387） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b><c>CREATE SCHEMA</c> 必须是批处理里的第一条语句</b>（官方语法要求）。
        /// 本库每次只发一条命令，天然满足；用户拿 <see cref="DdlApi.Script"/> 拼进大脚本时要注意这一点。
        /// 真库实测：<c>CREATE SCHEMA [x]</c> 可在事务内执行并可回滚（DDL 受事务保护）。
        /// </remarks>
        public string RenderCreateSchema(string name)
        {
            return "CREATE SCHEMA " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// schema 里还有对象时<b>报错</b>（真库实测：
        /// <c>Cannot drop schema 'x' because it is being referenced by object 'y'</c>），
        /// 必须先手工删对象。本库不代做「先清空再删」。
        /// </remarks>
        public string RenderDropSchema(string name)
        {
            return "DROP SCHEMA " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 真库实测：<b>不能在多语句事务内执行</b>
        /// （<c>CREATE DATABASE statement not allowed within multi-statement transaction</c>），
        /// 由 <c>DdlCapabilityGuard.EnsureOutsideTransaction</c> 在执行前拦。
        /// </remarks>
        public string RenderCreateDatabase(string name)
        {
            return "CREATE DATABASE " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        public string RenderDropDatabase(string name)
        {
            return "DROP DATABASE " + QuoteIdentifier(name);
        }

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <inheritdoc />
        /// <remarks>SQL Server 只有表级开关（<c>NOCHECK CONSTRAINT</c>），没有会话级设置。</remarks>
        public bool SessionForeignKeyChecksRequireOutsideTransaction
        {
            get { return false; }
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>逐条按名关</b>而不是 <c>ALTER TABLE … NOCHECK CONSTRAINT ALL</c>：后者会把该表上的
        /// <b>CHECK 约束也一起关掉</b>，不是「只关外键检查」。外键约束挂在子表上（定义在哪张表就关哪张表）。
        /// <para>
        /// 表不存在时用 <c>RAISERROR + RETURN</c> 报错而不是静默成功 —— 目录查不到外键的时候，
        /// 「表不存在」和「表本来就没有外键」必须分得开（真库实测：不存在的表名会得到本库的报错）。
        /// </para>
        /// <para>
        /// 真库实测：事务内可用，且回滚会把约束恢复（<c>ALTER TABLE</c> 是受事务保护的 DDL）。
        /// </para>
        /// </remarks>
        public string RenderDisableTableForeignKeyChecks(string schema, string table)
        {
            return RenderTableForeignKeyChecksBatch(schema, table, "NOCHECK", "关闭");
        }

        /// <inheritdoc />
        public string RenderEnableTableForeignKeyChecks(string schema, string table, bool validateExisting)
        {
            // 真库实测：WITH NOCHECK CHECK 恢复强制但<b>不复验</b>已有行（新写入的孤儿行会被拒）；
            // WITH CHECK CHECK 会校验已有行，有孤儿行时 ALTER TABLE 报外键冲突（约束仍未启用）。
            return RenderTableForeignKeyChecksBatch(
                schema, table,
                validateExisting ? "WITH CHECK CHECK" : "WITH NOCHECK CHECK",
                "开启");
        }

        /// <inheritdoc />
        /// <remarks><b>直接抛</b>：SQL Server 没有会话级开关（没有 <c>SET FOREIGN_KEY_CHECKS</c> 一类的会话设置）。</remarks>
        public string RenderSessionForeignKeyChecks(bool enabled)
        {
            throw new WaahDBL.NotSupportedException(
                "SQL Server 没有会话级的外键检查开关（没有 MySQL 的 SET FOREIGN_KEY_CHECKS / SQLite 的 PRAGMA 那种会话设置）。"
                + "请改用表级：db.Ddl.DisableTableForeignKeyChecks(表) / EnableTableForeignKeyChecks(表) —— "
                + "本库只关该表上的外键约束（NOCHECK CONSTRAINT ALL 会连带关掉 CHECK 约束，所以按 sys.foreign_keys 逐条发）。",
                "DDL.FK_CHECK",
                Name,
                null);
        }

        /// <summary>
        /// 外键开关的唯一拼装口（D388）：按 <c>sys.foreign_keys</c> 取出该表上的外键约束名，逐条发
        /// <c>ALTER TABLE … NOCHECK / WITH NOCHECK CHECK / WITH CHECK CHECK CONSTRAINT [名]</c>。
        /// </summary>
        private string RenderTableForeignKeyChecksBatch(string schema, string table, string verb, string action)
        {
            string qualified = QualifiedTableName.Render(this, schema, table);
            string lit = EscapeLiteral(qualified);

            StringBuilder sb = new StringBuilder();
            sb.Append("IF OBJECT_ID(N'").Append(lit).Append("', N'U') IS NULL\r\n");
            sb.Append("BEGIN\r\n");
            sb.Append("    RAISERROR(N'表 ").Append(lit).Append(" 不存在：无法").Append(action).Append("外键检查。', 16, 1);\r\n");
            sb.Append("    RETURN;\r\n");
            sb.Append("END;\r\n");
            sb.Append("DECLARE @waahdbl_fk NVARCHAR(MAX) = N'';\r\n");
            sb.Append("SELECT @waahdbl_fk = @waahdbl_fk + N'ALTER TABLE ' + QUOTENAME(SCHEMA_NAME(fk.schema_id)) + N'.' + QUOTENAME(OBJECT_NAME(fk.parent_object_id)) + N' ")
              .Append(verb).Append(" CONSTRAINT ' + QUOTENAME(fk.name) + N';'\r\n");
            sb.Append("FROM sys.foreign_keys AS fk\r\n");
            sb.Append("WHERE fk.parent_object_id = OBJECT_ID(N'").Append(lit).Append("');\r\n");
            sb.Append("IF @waahdbl_fk <> N'' EXEC sp_executesql @waahdbl_fk;");
            return sb.ToString();
        }
    }
}
