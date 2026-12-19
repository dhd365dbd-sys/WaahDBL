using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// MySQL 的 DDL 渲染（D364）：<c>CREATE / DROP TABLE</c>、加删改列、建删索引。
    /// <para>
    /// <b>改列是整列重定义</b>：MySQL 没有「只改类型」的写法，<c>MODIFY COLUMN</c> 必须给全整列
    /// （类型 / 可空 / 默认 / 注释）。本库只渲染 <see cref="DdlColumn"/> 里给到的部分 ——
    /// <b>没给的默认值 / 注释会被丢</b>，这是 MySQL 语法本身的行为，不是本库的省略。
    /// 改列前请把列的完整定义传进来。
    /// </para>
    /// <para>
    /// 注释走内联 <c>COMMENT</c>（列上、表尾），不需要额外语句。
    /// </para>
    /// </summary>
    public sealed partial class MySqlDialect : IDdlDialect
    {
        /// <inheritdoc />
        public IList<string> RenderCreateTable(DdlTable table)
        {
            return RenderCreateTableCore(table, false);
        }

        /// <inheritdoc />
        /// <remarks>
        /// MySQL 原生 <c>CREATE TABLE IF NOT EXISTS</c>，但<b>索引必须内联进建表语句</b>。
        /// <para>
        /// <b>为什么不能沿用「建表 + 逐条 CREATE INDEX」</b>：MySQL 没有
        /// <c>CREATE INDEX IF NOT EXISTS</c>。表已存在时 <c>CREATE TABLE IF NOT EXISTS</c> 静默跳过，
        /// 后面那条 <c>CREATE INDEX</c> 就会撞上已存在的索引名报 <c>ER_DUP_KEYNAME</c> ——
        /// 整个「幂等」立刻破功。内联成 <c>KEY</c> 定义后，整批只有一条语句，天然原子。
        /// </para>
        /// <para>
        /// 因此<b>本方言的幂等建表只返回 1 条语句</b>，普通建表仍返回「建表 + N 条索引」。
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

            if (ifNotExists)
            {
                AppendInlineIndexes(sb, table);
            }

            sb.Append("\r\n)");

            long? identitySeed = FindIdentitySeed(table);
            if (identitySeed != null)
            {
                // MySQL 的起始值是表级选项，不是列级 —— 与其余四家形态不同，但语义一致。
                sb.Append(" AUTO_INCREMENT = ").Append(identitySeed.Value);
            }

            if (!string.IsNullOrEmpty(table.Comment))
            {
                sb.Append(" COMMENT='").Append(EscapeLiteral(table.Comment)).Append('\'');
            }

            statements.Add(sb.ToString());

            if (!ifNotExists && table.Indexes != null)
            {
                for (int i = 0; i < table.Indexes.Count; i++)
                {
                    statements.Add(RenderCreateIndex(table.Schema, table.Name, table.Indexes[i]));
                }
            }

            return statements;
        }

        /// <summary>
        /// 把索引写成建表语句里的 <c>KEY</c> / <c>UNIQUE KEY</c> 子句（仅幂等建表用）。
        /// <para>方向照写：MySQL 8.0 支持降序索引，<c>KEY idx (a DESC)</c> 合法。</para>
        /// </summary>
        private void AppendInlineIndexes(StringBuilder sb, DdlTable table)
        {
            if (table.Indexes == null)
            {
                return;
            }

            for (int i = 0; i < table.Indexes.Count; i++)
            {
                DdlIndex index = table.Indexes[i];

                // 内联 KEY 与独立 CREATE INDEX 是同一件事的两个出口，能力判据共用一份（D376）。
                ThrowIfIndexFeaturesUnsupported(index);

                // D382：内联 KEY 子句没有 ALGORITHM / LOCK 的位置，Online 在这里<b>无处表达</b>。
                // 不静默丢掉：同一个 DdlIndex 走 CreateTable 时是在线建（RenderCreateIndex 会带
                // ALGORITHM/LOCK），走 CreateTableIfNotExists 时却变成离线 —— 那种不一致
                // 只有报错才看得见。
                if (index.Online)
                {
                    throw new WaahDBL.NotSupportedException(
                        "MySQL 的幂等建表把索引内联成 CREATE TABLE 里的 KEY 子句，"
                        + "那里接受不了 ALGORITHM / LOCK，Online 无法表达（索引 \\\""
                        + index.Name + "\\\"）。"
                        + "在线建索引只能事后发 CREATE INDEX：把这个索引从 DdlTable.Indexes 里去掉，"
                        + "建完表再调 CreateIndex(online: true)；或者去掉 Online。",
                        "DDL.INDEX",
                        Name,
                        null);
                }

                sb.Append(",\r\n    ");
                sb.Append(index.IsUnique ? "UNIQUE KEY " : "KEY ");
                sb.Append(QuoteIdentifier(index.Name));
                sb.Append(" (").Append(IndexColumnRenderer.Join(
                this, index.Columns, IndexExpressionSyntax.Parenthesized, true)).Append(')');
            }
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
            ColumnFeatureGuard.ValidatePosition(this, column, true);

            StringBuilder sb = new StringBuilder();
            sb.Append("ALTER TABLE ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" ADD COLUMN ");
            AppendColumnDefinition(sb, column);

            // 加列位置（D386）：只有 MySQL 有 FIRST / AFTER（真库实测顺序真的变了）。
            if (column.First)
            {
                sb.Append(" FIRST");
            }
            else if (!string.IsNullOrEmpty(column.AfterColumn))
            {
                sb.Append(" AFTER ").Append(QuoteIdentifier(column.AfterColumn));
            }

            return new string[] { sb.ToString() };
        }

        /// <inheritdoc />
        public string RenderDropColumn(string schema, string table, string column, bool cascade)
        {
            if (cascade)
            {
                throw new WaahDBL.NotSupportedException(
                    "MySQL 没有 DROP COLUMN … CASCADE。普通 DROP COLUMN 已经会连带删掉该列参与的单列索引"
                    + "（真库实测：索引随之消失），但外键不会连带 —— 有外键时必须先 DROP FOREIGN KEY，"
                    + "本库不替你猜外键名。",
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
                    "改列不支持增删自增属性：ALTER COLUMN 只处理类型 / 可空 / 默认值 / 注释。",
                    "DDL.ALTER COLUMN",
                    Name,
                    null);
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("ALTER TABLE ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" MODIFY COLUMN ");
            AppendColumnDefinition(sb, column);
            return new string[] { sb.ToString() };
        }

        // ───────────────── 表结构变更（D386） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>CREATE TABLE [IF NOT EXISTS] t AS SELECT …</c>。
        /// 真库实测：MySQL 的 CTAS <b>会复制 NOT NULL 与默认值</b>（只给 id 插入时 v 得到 7、
        /// 插 NULL 被拒），但<b>不复制索引</b> —— 这一点与 PostgreSQL（两者都不复制）不同。
        /// </remarks>
        public string RenderCreateTableAs(string schema, string table, string selectSql, bool ifNotExists)
        {
            return "CREATE TABLE " + (ifNotExists ? "IF NOT EXISTS " : string.Empty)
                + QualifiedTableName.Render(this, schema, table) + " AS " + selectSql;
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>CREATE TABLE t LIKE src</c>：真库实测复制列 / NOT NULL / 默认值 /
        /// 索引（<b>保留原名</b> <c>ix_src_v</c>）/ 主键。<b>外键不复制</b>。
        /// </remarks>
        public string RenderCreateTableLike(string schema, string table, string sourceSchema, string sourceTable)
        {
            return "CREATE TABLE " + QualifiedTableName.Render(this, schema, table)
                + " LIKE " + QualifiedTableName.Render(this, sourceSchema, sourceTable);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>不做</b>：MySQL 的 <c>MODIFY</c> 必须<b>重述完整列定义</b>（类型 / 可空 / 默认值 / 注释），
        /// 本库手上只有一个列名 —— 重述就得猜类型与可空性，猜错就是静默改列（D369 的老坑）。
        /// 另外它还有一条硬前置：<b>自增列必须已经是一个键</b>（真库实测「there can be only one
        /// auto column and it must be defined as a key」）。
        /// </remarks>
        public string RenderAddIdentity(string schema, string table, string column, long? seed, long? increment)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 不能只凭列名加自增：ALTER TABLE … MODIFY 必须重述完整列定义"
                + "（类型 / 可空 / 默认值 / 注释），本库不猜这些；而且该列必须已经是一个键"
                + "（真库实测：无键时报 there can be only one auto column and it must be defined as a key）。"
                + "请自己发 ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " MODIFY " + QuoteIdentifier(column) + " <完整列定义> NOT NULL AUTO_INCREMENT。",
                "DDL.IDENTITY",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>不做</b>：去掉 AUTO_INCREMENT 同样要 <c>MODIFY</c> 重述完整列定义，
        /// 而 <c>MODIFY c INT</c> 会<b>顺带把可空性改掉</b>（原本 NOT NULL 的列变成可空）——
        /// 静默改列比拒绝更糟。
        /// </remarks>
        public string RenderDropIdentity(string schema, string table, string column)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 不能只凭列名去掉自增：MODIFY 必须重述完整列定义，"
                + "而 MODIFY c INT 会把列的可空性与默认值一起改掉（真库实测：不加 NOT NULL 就变可空）。"
                + "请自己发 ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " MODIFY " + QuoteIdentifier(column) + " <完整列定义，保留 NOT NULL / 默认值>。",
                "DDL.IDENTITY",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>MySQL 只有 DROP COLUMN，没有"标记未使用"的中间态。</remarks>
        public string RenderSetColumnUnused(string schema, string table, string column)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 没有 SET UNUSED（只有 DROP COLUMN，没有「标记未使用」的中间态）。"
                + "要停止使用某列：RENAME COLUMN 改名保留数据，或 DROP COLUMN 直接删。",
                "DDL.UNUSED",
                Name,
                null);
        }

        // ───────────────── 改 / 删默认值（D379） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// MySQL 的默认值是列属性，<b>不是具名对象</b> —— 给了约束名就抛。
        /// 用 <c>ALTER COLUMN … SET DEFAULT</c> 而<b>不是</b> <c>MODIFY COLUMN</c>：
        /// 后者要重写完整列定义，只给默认值会把类型 / 可空 / 自增 / 注释一起丢掉（D369 的老坑）。
        /// <para>
        /// <b>8.0.13+ 的表达式默认值必须自带括号</b>：<c>SET DEFAULT (uuid())</c> 合法、
        /// <c>SET DEFAULT uuid()</c> 语法错。本库原样透传 <c>defaultSql</c>，括号由调用方写
        /// （字面量如 <c>0</c> / <c>'x'</c> 不需要括号）。
        /// </para>
        /// </remarks>
        public string RenderSetColumnDefault(
            string schema, string table, string column, string defaultSql, string constraintName)
        {
            ThrowIfDefaultConstraintNameGiven(constraintName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ALTER COLUMN " + QuoteIdentifier(column) + " SET DEFAULT " + defaultSql;
        }

        /// <inheritdoc />
        /// <remarks>原生 <c>DROP DEFAULT</c>：只去掉默认值，不动类型 / 可空 / 数据。</remarks>
        public string RenderDropColumnDefault(
            string schema, string table, string column, string constraintName)
        {
            ThrowIfDefaultConstraintNameGiven(constraintName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ALTER COLUMN " + QuoteIdentifier(column) + " DROP DEFAULT";
        }

        /// <summary>
        /// 默认值在 MySQL 里是列属性（<c>information_schema.COLUMNS.COLUMN_DEFAULT</c>），
        /// 没有可命名的约束对象 —— 给了名字就要抛。
        /// </summary>
        private void ThrowIfDefaultConstraintNameGiven(string constraintName)
        {
            if (string.IsNullOrEmpty(constraintName))
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "MySQL 的默认值是列属性，没有可命名的约束对象，SetColumnDefault / DropColumnDefault "
                + "不接受约束名（给的是 \"" + constraintName + "\"）。"
                + "去掉名字即可：改默认值用 ALTER COLUMN … SET DEFAULT，删默认值用 DROP DEFAULT。",
                "DDL.DEFAULT",
                Name,
                null);
        }

        /// <inheritdoc />
        public string RenderCreateIndex(string schema, string table, DdlIndex index)
        {
            DdlDefinitionGuard.ValidateIndex(index, Name);
            ThrowIfIndexFeaturesUnsupported(index);

            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE ");
            if (index.IsUnique)
            {
                sb.Append("UNIQUE ");
            }

            sb.Append("INDEX ").Append(QuoteIdentifier(index.Name));
            sb.Append(" ON ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" (").Append(IndexColumnRenderer.Join(
                this, index.Columns, IndexExpressionSyntax.Parenthesized, true)).Append(')');

            // D382：MySQL 的在线 DDL 只能由 ALGORITHM / LOCK 表达。官方语法里这两个子句就在
            // CREATE INDEX 末尾（"… [index_option] [algorithm_option | lock_option] …"），
            // 语义与 ALTER TABLE 相同。
            // 两个都写是刻意的：INPLACE 拒绝「复制整表」，LOCK=NONE 拒绝「挡住 DML」；
            // 实际做不到时（如多值索引）服务器会报错 —— 那正是我们要的，绝不悄悄锁表。
            // ★ 分隔符是**空格**不是逗号：`CREATE INDEX` 的语法是
            //   `[algorithm_option | lock_option] ...`，逗号是 `ALTER TABLE` 子句间的分隔符。
            //   写成 `ALGORITHM=INPLACE, LOCK=NONE` 会被服务器拒（真库实测 1064），
            //   而方言用例当初按同一份错误假设断言，于是两边一起错、文本还绿。
            if (index.Online)
            {
                sb.Append(" ALGORITHM=INPLACE LOCK=NONE");
            }

            return sb.ToString();
        }

        /// <summary>
        /// 部分索引谓词与 <c>INCLUDE</c> 覆盖列：MySQL <b>两样都没有</b> → 构建期抛（D376）。
        /// <para>
        /// <b>为什么不降级</b>：丢掉 <c>WHERE</c> 会建出覆盖全表的索引（体积与写放大都变，
        /// 但语句成功、索引可用）；把 <c>INCLUDE</c> 列并进键列会改变键的前导顺序与唯一性判定 ——
        /// 那是另一条索引。两种「近似」都是静默的语义改变，本库不做。
        /// </para>
        /// <para>
        /// <b>两个出口都调它</b>：<see cref="RenderCreateIndex"/> 与幂等建表里的
        /// <see cref="AppendInlineIndexes"/>。判据只有这一份。
        /// </para>
        /// </summary>
        private void ThrowIfIndexFeaturesUnsupported(DdlIndex index)
        {
            // D383：MySQL 既没有可插拔的索引方法（USING HASH 会被静默忽略），
            //   也没有聚簇控制（聚簇性由「是不是主键」决定）。两项一起判，判据只在 IndexFeatureGuard 一份。
            IndexFeatureGuard.Validate(this, index, false, false);

            if (index.Filter != null)
            {
                throw new WaahDBL.NotSupportedException(
                    "MySQL 不支持部分（筛选）索引，索引 " + index.Name + " 的 Filter 无处安放。"
                    + "静默丢掉谓词会建出一个覆盖全表的索引 —— 语句成功、索引可用，但体积与写放大都变了。"
                    + "请去掉 Filter，或改用 db.Ado 发方言原句。",
                    "DDL.INDEX",
                    Name,
                    null);
            }

            if (index.IncludeColumns != null && index.IncludeColumns.Count > 0)
            {
                throw new WaahDBL.NotSupportedException(
                    "MySQL 不支持 INCLUDE 覆盖列，索引 " + index.Name + " 的 IncludeColumns 无处安放。"
                    + "把它们并进键列会改变前导列顺序与唯一性判定，那是另一条索引。"
                    + "请把覆盖列写进 Columns（并自行评估顺序），或改用 db.Ado 发方言原句。",
                    "DDL.INDEX",
                    Name,
                    null);
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：MySQL 没有 <c>CREATE INDEX IF NOT EXISTS</c>，也没有匿名块
        /// （写不出「捕获错误码再判断」的等价物）。<c>PREPARE</c> 拼字符串那套既不能参数化、
        /// 又把 SQL 文本再次拼进 SQL，本库不做。
        /// <para>
        /// 调用方应改用 <c>db.Schema.IndexExists</c> 先判再建。两步之间没有并发保护，
        /// 但 MySQL 本身也给不出原子写法 —— 这是方言事实，不是本库的省略。
        /// </para>
        /// </remarks>
        public string RenderCreateIndexIfNotExists(string schema, string table, DdlIndex index)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 不支持 CREATE INDEX IF NOT EXISTS（没有该语法，也没有匿名块）。"
                + "请用 db.Schema.IndexExists 先判断再建索引；两步之间没有并发保护，"
                + "但 MySQL 本身提供不了原子写法。",
                "DDL.INDEX",
                Name,
                null);
        }

        /// <inheritdoc />
        public string RenderDropIndex(string schema, string table, string indexName)
        {
            return "DROP INDEX " + QuoteIdentifier(indexName)
                + " ON " + QualifiedTableName.Render(this, schema, table);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：MySQL 的 <c>DROP INDEX</c> 语法里没有 <c>IF EXISTS</c>
        /// （<c>ALTER TABLE … DROP INDEX</c> 同样没有），也没有匿名块可以捕获错误码。
        /// <para>
        /// 调用方应改用 <c>db.Schema.IndexExists</c> 先判再删。两步之间没有并发保护，
        /// 但 MySQL 本身也给不出原子写法 —— 这是方言事实，不是本库的省略。
        /// </para>
        /// <para>
        /// 不返回「先查目录再拼 <c>DROP</c>」的多语句：那会把一次原子操作拆成两次网络往返，
        /// 且条件判断发生在库外，失败时调用方拿到的错误指向查询而不是删除。
        /// </para>
        /// </remarks>
        public string RenderDropIndexIfExists(string schema, string table, string indexName)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 不支持 DROP INDEX IF EXISTS（没有该语法，也没有匿名块）。"
                + "请用 db.Schema.IndexExists 先判断再删索引；两步之间没有并发保护，"
                + "但 MySQL 本身提供不了原子写法。",
                "DDL.INDEX",
                Name,
                null);
        }

        // ───────────────── 索引重建与注释（D383） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：MySQL 既没有 <c>REINDEX</c>（真库实测 1064），
        /// 也没有 <c>ALTER INDEX … REBUILD</c>（同样 1064）—— 本库不给它编一个等价物。
        /// <para>
        /// <b>为什么不降级成 <c>OPTIMIZE TABLE</c></b>：它是<b>整表</b>操作
        /// （重建表 + 重建全部索引 + 更新统计 + 回收碎片），不是「按定义重写这一个索引」。
        /// 对「这个索引被写坏了、想只修它」的调用方，那是量级完全不同的动作，
        /// 且会锁住整张表。要整表优化请用 <c>db.Ado.ExecuteSql("OPTIMIZE TABLE …")</c>，
        /// 由调用方自己承担语义。
        /// </para>
        /// </remarks>
        public string RenderRebuildIndex(string schema, string table, string indexName)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 不支持重建索引（索引 \"" + indexName + "\"）：它既没有 REINDEX 语句，"
                + "也没有 ALTER INDEX … REBUILD（真库实测两者都是 1064 语法错误）。"
                + "OPTIMIZE TABLE 不是同一件事 —— 那是整表重建（含全部索引与统计），会锁整表。"
                + "要整表优化请用 db.Ado.ExecuteSql(\"OPTIMIZE TABLE …\")；"
                + "要重建这一个索引，只能 DROP 再 CREATE（本库不代做：中间索引缺失，失败无兜底）。",
                "DDL.INDEX",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：MySQL 的索引注释只能在 <c>ALTER TABLE … ADD INDEX … COMMENT '…'</c>
        /// 里<b>建索引时</b>写进 <c>information_schema.STATISTICS.INDEX_COMMENT</c>
        /// （真库实测：这样写能进、能读回），<b>没有修改已存在索引注释的语法</b>。
        /// <para>
        /// 要改注释只有「DROP + 重新 ADD INDEX」—— 那会让索引在两步之间<b>不存在</b>
        /// （查询回退全表扫，且失败时没有兜底）。本库不代做这种降级；
        /// 建索引时就要注释的，请把 <c>COMMENT</c> 拼进 <c>db.Ado</c> 的 ADD INDEX 原句。
        /// </para>
        /// </remarks>
        public string RenderSetIndexComment(string schema, string table, string indexName, string comment)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 不支持给已有索引设注释（索引 \"" + indexName + "\"）。"
                + "索引注释只能在 ALTER TABLE … ADD INDEX … COMMENT '…' 里建索引时写入"
                + "（information_schema.STATISTICS.INDEX_COMMENT），没有修改语法。"
                + "改注释只能 DROP 再 ADD INDEX —— 中间索引缺失、失败无兜底，本库不代做。",
                "DDL.INDEX",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// MySQL 5.7+ 有 <c>ALTER TABLE … RENAME INDEX … TO …</c>：<b>索引挂在表上</b>，
        /// 所以语句里必须出现表名（与 PostgreSQL / Oracle 的 <c>ALTER INDEX</c> 不同）。
        /// <para>
        /// 它只改索引名，不动键列 / 前缀长度 / 可见性；也不接受 <c>IF EXISTS</c> ——
        /// 索引不存在时报 <c>ER_CANT_DROP_FIELD_OR_KEY</c>。
        /// </para>
        /// </remarks>
        public string RenderRenameIndex(string schema, string table, string indexName, string newName)
        {
            DdlDefinitionGuard.ValidateIndexRename(indexName, newName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " RENAME INDEX " + QuoteIdentifier(indexName)
                + " TO " + QuoteIdentifier(newName);
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// MySQL 接受 <c>ADD CONSTRAINT symbol PRIMARY KEY</c>，但<b>symbol 不兑现</b> ——
        /// 主键的索引名永远是 <c>PRIMARY</c>。这里照渲染（语法合法、与其他四家的调用形态一致），
        /// 只是不要指望它能被按名删除或按名查到。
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
        /// <remarks>
        /// <b>不接受约束名</b>：<c>DROP PRIMARY KEY</c> 删的就是「那个」主键。
        /// 传进来的名字只为保持签名一致，不做任何校验也不进 SQL（它不是标识符位置的使用者）。
        /// </remarks>
        public string RenderDropPrimaryKey(string schema, string table, string constraintName)
        {
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP PRIMARY KEY";
        }

        // ───────────────── 事后增删其他约束（D373） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// MySQL 的唯一约束<b>就是一个唯一索引</b>，所以名字会兑现 —— 事后能按名
        /// <c>DROP INDEX</c>，也能在 <c>information_schema.STATISTICS</c> 里查到。
        /// 表里已有重复值时由数据库拒绝（<c>Duplicate entry</c>），本库不预检。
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
        /// <remarks>
        /// <b>走 <c>DROP INDEX</c> 而不是 <c>DROP CONSTRAINT</c></b>：唯一约束在 MySQL 里是唯一索引，
        /// <c>DROP CONSTRAINT</c> 认唯一约束要 8.0.19+；<c>DROP INDEX</c> 全版本可用，
        /// 且它需要的名字正是加约束时给的那个（默认 <c>UQ_表_首列</c>）。
        /// </remarks>
        public string RenderDropUniqueConstraint(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "唯一约束", "constraintName");

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP INDEX " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>被引用列上必须有索引</b>，否则 MySQL 报 <c>errno 150</c>（不是「约束不存在」这种直白报文）——
        /// 这是数据库的判据，本库不预检、也不替你补索引。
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
        /// <remarks>
        /// <c>DROP FOREIGN KEY</c> 全版本可用；<c>DROP CONSTRAINT</c> 认外键要 8.0.19+。
        /// 删不掉时报的是 <c>errno 1091</c>（「不能 DROP，请检查名字」）。
        /// </remarks>
        public string RenderDropForeignKey(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "外键", "constraintName");

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP FOREIGN KEY " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>8.0.16 起才真正强制</b>：更早的版本（含 5.7）解析 CHECK 但<b>不执行</b> ——
        /// 语句成功、约束不存在，是彻底的静默忽略。本库照渲染，正确性取决于服务器版本。
        /// </remarks>
        public string RenderAddCheckConstraint(string schema, string table, string checkExpression, string constraintName)
        {
            DdlDefinitionGuard.ValidateCheckExpression(checkExpression, "checkExpression");
            string name = DdlDefinitionGuard.ResolveCheckConstraintName(table, constraintName);

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " ADD CONSTRAINT " + QuoteIdentifier(name)
                + " CHECK (" + checkExpression + ")";
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>DROP CHECK</c> 需要 8.0.16+；<c>DROP CONSTRAINT</c> 认 CHECK 要 8.0.19+。
        /// 本项目基线是 8.0，故用前者（更宽的版本覆盖）。
        /// </remarks>
        public string RenderDropCheckConstraint(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "检查约束", "constraintName");

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CHECK " + QuoteIdentifier(name);
        }

        // ───────────────── 约束改名（D375） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>MySQL 没有约束改名语法，这里必定抛出。</b><c>ALTER TABLE … RENAME INDEX &lt;旧&gt; TO &lt;新&gt;</c>
        /// 只作用于索引：主键名恒为 <c>PRIMARY</c>（改不了）、外键与 CHECK 的约束名没有修改动词。
        /// <para>
        /// <b>为什么不退化成 DROP + ADD</b>：那会有一段「约束不存在」的窗口（并发写入可能落进违规数据），
        /// 而且外键重建要重新校验全表、失败时不会自动恢复。这属于「渲染对但语义变了」，
        /// 按本库口径宁可构建期否决 —— 请用 <c>db.Ado</c> 按自己的节奏做两步。
        /// </para>
        /// </remarks>
        public string RenderRenameConstraint(string schema, string table, string constraintName, string newName)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 不支持约束改名：ALTER TABLE … RENAME INDEX 只对索引有效，"
                + "主键名恒为 PRIMARY、外键与 CHECK 的约束名没有修改语法。"
                + "需要换名字请先删后加（注意中间会有一段约束缺失的窗口），或用 db.Ado 自行控制两步。",
                "DDL.CONSTRAINT",
                Name,
                null);
        }

        // ───────────────── 改名与改注释（D369） ─────────────────

        /// <inheritdoc />
        public string RenderRenameTable(string schema, string table, string newName)
        {
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            // 用 RENAME TABLE 而不是 ALTER TABLE … RENAME：语义完全等价，但 RENAME 的新名
            //   可以带库名（库里没给就用默认库），而 ALTER 形态只收裸名。
            return "RENAME TABLE " + QualifiedTableName.Render(this, schema, table)
                + " TO " + QualifiedTableName.Render(this, schema, newName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>RENAME TABLE &lt;源库.表&gt; TO &lt;目标库.表&gt;</c>：MySQL 的 schema 就是 database，
        /// 迁 schema 即跨库改名。源 schema 为 null 时写裸表名（依赖当前默认库）。
        /// 真库实测：数据 / 索引 / 约束保留，指向它的外键自动改指新库；目标库不存在报
        /// <c>Unknown database</c>、目标表已存在报 <c>Table … already exists</c>、
        /// 源表不存在报 <c>Table … doesn't exist</c>；<b>源 = 目标时报「表已存在」</b>（与 SS / PG 的
        /// 静默成功不同）—— 相同 schema 已由构造路径在构建期拦掉。DDL 隐式提交由
        /// <c>DdlCapabilityGuard.EnsureUsable</c> 拦（MySQL 能力位 <c>DdlImplicitCommit</c>）。
        /// </remarks>
        public string RenderSetTableSchema(string schema, string table, string newSchema)
        {
            return "RENAME TABLE " + QualifiedTableName.Render(this, schema, table)
                + " TO " + QualifiedTableName.Render(this, newSchema, table);
        }

        /// <inheritdoc />
        public string RenderRenameColumn(string schema, string table, string column, string newName)
        {
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " RENAME COLUMN " + QuoteIdentifier(column) + " TO " + QuoteIdentifier(newName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 表注释可以单独改：<c>ALTER TABLE … COMMENT='…'</c> 不碰任何列定义，是安全的一条语句。
        /// 列注释不行 —— 见 <see cref="RenderSetColumnComment"/>。
        /// </remarks>
        public string RenderSetTableComment(string schema, string table, string comment)
        {
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " COMMENT = '" + EscapeLiteral(comment ?? string.Empty) + "'";
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>该方法必定抛出</b>（能力位 <c>AltersColumnComment=false</c>）：
        /// MySQL 没有 <c>ALTER TABLE … COMMENT ON COLUMN</c> 这样的独立语法，改列注释只能
        /// <c>MODIFY COLUMN</c>，而 MODIFY 要求给出<b>完整的列定义</b>。只拿「表 + 列 + 注释」
        /// 这三样东西就去 MODIFY，会把原列的类型、长度、可空性、默认值、自增属性全部丢掉 ——
        /// 这是静默毁数据，所以构建期否决，不提供"尽力而为"的实现。
        /// 调用方要改列注释，请自行写出完整列定义走原生 SQL（<c>db.Execute</c>）。
        /// </remarks>
        public string RenderSetColumnComment(string schema, string table, string column, string comment)
        {
            throw new WaahDBL.NotSupportedException(
                "MySQL 不能单独修改列注释：唯一语法 ALTER TABLE … MODIFY COLUMN 需要完整列定义，"
                + "只传注释会静默丢掉该列的类型 / 长度 / 可空性 / 默认值 / 自增属性。"
                + "需要改列注释请用原生 SQL 写出完整 MODIFY COLUMN。",
                "DDL.COMMENT",
                Name,
                null);
        }

        // ───────────────────────── 片段 ─────────────────────────

        /// <summary>
        /// 命名默认值约束（D378）：<b>只有 SQL Server 兑现这个名字</b>，其余四家一律构建期抛。
        /// <para>
        /// MySQL 的默认值是列属性（<c>SHOW CREATE TABLE</c> 里内联显示），
        /// <c>information_schema</c> 里没有具名对象 ⇒ 渲染了也无处兑现。
        /// <b>不静默丢名字</b>：丢了调用方会以为能按名删，等到删的时候才发现名字不存在。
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
                + "），但 MySQL 的默认值是列属性，没有可命名的约束对象。"
                + "去掉名字即可；要改默认值用 ALTER TABLE … ALTER COLUMN … SET DEFAULT / DROP DEFAULT。",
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

            // 列级排序规则（D385）：紧跟类型。MySQL 的排序规则名<b>不能</b>加反引号（会报语法错）。
            if (!string.IsNullOrEmpty(column.Collate))
            {
                sb.Append(" COLLATE ").Append(column.Collate);
            }

            // 生成列（D385）：MySQL 必须带类型，且 VIRTUAL / STORED 都要写出来
            //   （省略时默认 VIRTUAL，写出来才能让读者一眼看到选的是哪个）。
            if (!string.IsNullOrEmpty(column.GeneratedSql))
            {
                sb.Append(" GENERATED ALWAYS AS (").Append(column.GeneratedSql).Append(')');
                sb.Append(column.Stored ? " STORED" : " VIRTUAL");

                if (!string.IsNullOrEmpty(column.Comment))
                {
                    sb.Append(" COMMENT '").Append(EscapeLiteral(column.Comment)).Append('\'');
                }

                if (!string.IsNullOrEmpty(column.Check))
                {
                    sb.Append(" CHECK (").Append(column.Check).Append(')');
                }

                return;
            }

            sb.Append(column.IsNullable && !column.IsPrimary && !column.IsIdentity ? " NULL" : " NOT NULL");

            if (column.IsIdentity)
            {
                // 步长在 MySQL 是会话级变量（auto_increment_increment），建表语句里没有位置。
                //   静默忽略会让「步长 5」变成「步长 1」，且插入数据后才发现 → 构建期抛。
                if (column.IdentityIncrement != null && column.IdentityIncrement.Value != 1)
                {
                    throw new WaahDBL.NotSupportedException(
                        "列 \"" + column.Name + "\" 要自增步长 " + column.IdentityIncrement.Value
                        + "，但 MySQL 的步长是会话级变量（auto_increment_increment），"
                        + "建表语句里写不进去。请改用默认步长 1，或在会话里设置该变量后再建表。",
                        "DDL.IDENTITY",
                        Name,
                        null);
                }

                sb.Append(" AUTO_INCREMENT");
            }

            if (!string.IsNullOrEmpty(column.DefaultSql))
            {
                sb.Append(" DEFAULT ").Append(column.DefaultSql);
            }

            if (!string.IsNullOrEmpty(column.Comment))
            {
                sb.Append(" COMMENT '").Append(EscapeLiteral(column.Comment)).Append('\'');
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

            sb.Append(",\r\n    CONSTRAINT ").Append(QuoteIdentifier(
                string.IsNullOrEmpty(table.PrimaryKeyName) ? "PK_" + table.Name : table.PrimaryKeyName));
            sb.Append(" PRIMARY KEY (").Append(JoinColumns(keys)).Append(')');
        }

        /// <summary>
        /// 找表级 <c>AUTO_INCREMENT</c> 的起始值。<c>null</c> = 没有自增列或没指定种子（走默认 1）。
        /// <para>MySQL 只允许一个自增列，取第一个即可。</para>
        /// </summary>
        private static long? FindIdentitySeed(DdlTable table)
        {
            for (int i = 0; i < table.Columns.Count; i++)
            {
                DdlColumn column = table.Columns[i];
                if (column.IsIdentity && column.IdentitySeed != null)
                {
                    return column.IdentitySeed;
                }
            }

            return null;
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
        /// <c>AddCheckConstraint</c> 同一口径。
        /// <para>
        /// <b>版本门槛</b>：MySQL 8.0.16 起才真正强制 CHECK；更早版本解析但<b>静默忽略</b>
        /// （5.7 是彻底不认）。本库照渲染 —— 语法本身一直合法，正确性由服务端版本保证。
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
        /// 两个出口各写一份时，「SET NULL 漏掉」只会在一半路径上出现。
        /// <para>MySQL 两个子句都支持，顺序固定 <c>ON DELETE</c> 在前。</para>
        /// </summary>
        private static void AppendReferentialActions(StringBuilder sb, DdlForeignKey foreignKey)
        {
            DdlDefinitionGuard.RequireNoForeignKeyDeferral(
                foreignKey.Deferral,
                DialectName,
                "MySQL 不支持 DEFERRABLE 外键约束（语法里没有这个关键字，真库实测报 1064 语法错）。"
                + "外键只能每条语句末即时检查；如果只是想灌数时跳过检查，请改用会话级开关 "
                + "db.Ddl.DisableSessionForeignKeyChecks()（D388）—— 那是「不检查」，不是「延迟到提交」。");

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

        /// <summary>MySQL 单引号字面量：反斜杠是转义符（除非 NO_BACKSLASH_ESCAPES），两个都要转。</summary>
        private static string EscapeLiteral(string value)
        {
            if (value == null)
            {
                return string.Empty;
            }

            return value.Replace("\\", "\\\\").Replace("'", "''");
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

            if (t == typeof(bool)) return "tinyint(1)";
            if (t == typeof(Guid)) return "char(36)";
            if (t == typeof(decimal)) return "decimal(" + Precision(column) + "," + Scale(column) + ")";
            if (t == typeof(ulong)) return "decimal(20,0)";
            if (t == typeof(DateTime)) return "datetime(6)";
            if (t == typeof(DateTimeOffset)) return "datetime(6)";
            if (t == typeof(DateOnly)) return "date";
            if (t == typeof(TimeOnly)) return "time";
            if (t == typeof(TimeSpan)) return "time";
            if (t == typeof(byte[])) return column.Length > 0 ? "varbinary(" + column.Length + ")" : "longblob";
            if (t == typeof(string))
            {
                if (column.Length <= 0 || column.Length > 16383)
                {
                    return "longtext";
                }

                return "varchar(" + column.Length + ")";
            }

            if (t == typeof(int)) return "int";
            if (t == typeof(long)) return "bigint";
            if (t == typeof(short)) return "smallint";
            if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(ushort)) return "int";
            if (t == typeof(uint)) return "bigint";
            if (t == typeof(float)) return "float";
            if (t == typeof(double)) return "double";

            throw new WaahDBL.NotSupportedException(
                "列 \"" + column.Name + "\" 的 CLR 类型 " + t.FullName
                + " 没有到 MySQL 列类型的映射。请改用 DdlColumn.DbType 直接给 SQL 类型。",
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
                "MySQL 没有序列对象：它用 AUTO_INCREMENT —— 那是列属性，不能跨表共享、不能单独取值、也不能回退到指定值。没有等价的 CREATE SEQUENCE，本库不降级成自增列。需要「应用级编号」请自建一张单行表，并用事务 + SELECT … FOR UPDATE 维护。",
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
        /// <b>MySQL 的 schema 就是 database</b>：这里渲染 <c>CREATE DATABASE</c>（不是
        /// <c>CREATE SCHEMA</c> 的同义词写法）—— SQL 文本要如实说出实际建的是什么。
        /// 真库实测通过。
        /// </remarks>
        public string RenderCreateSchema(string name)
        {
            return "CREATE DATABASE " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>直接抛</b>：MySQL 的 <c>DROP SCHEMA</c> 等同 <c>DROP DATABASE</c>，
        /// <b>总是连带删掉库内全部对象</b>，没有 PostgreSQL 那种 RESTRICT / CASCADE 之分
        /// （真库实测：库里有一张表也照样成功）。本库不把「删命名空间」静默放大成「删整个库」。
        /// 确认要删库请用 <see cref="RenderDropDatabase"/>。
        /// </remarks>
        public string RenderDropSchema(string name)
        {
            throw DropSchemaNotSupported();
        }

        /// <inheritdoc />
        /// <remarks>
        /// 真库实测通过。DDL 隐式提交，事务内调用的拦截在
        /// <c>DdlCapabilityGuard.EnsureOutsideTransaction</c>（执行路径）。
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

        /// <summary>
        /// 删 schema 的唯一拒绝出口（D387）：MySQL 没有「只删命名空间」这回事。
        /// </summary>
        private WaahDBL.NotSupportedException DropSchemaNotSupported()
        {
            return new WaahDBL.NotSupportedException(
                "MySQL 的 schema 就是 database：DROP SCHEMA 等同 DROP DATABASE，"
                + "会连带删掉库内全部对象（真库实测：库里有表也照样成功），"
                + "没有 RESTRICT / CASCADE 之分。本库不把「删命名空间」放大成「删整个库」；"
                + "确认要删库请用 db.Ddl.DropDatabase(name)。",
                "DDL.SCHEMA",
                Name,
                null);
        }

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// 事务内可用，但<b>不随事务回滚撤销</b>（真库实测：事务里 SET 0 再 ROLLBACK，值仍是 0）——
        /// 必须由调用方配对恢复，否则开关会泄漏到连接池的下一个请求。
        /// </remarks>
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
        /// <remarks>真库实测：SET 0 后孤儿行可写入；SET 1 后新孤儿行被拒，<b>已写入的孤儿行不追溯校验</b>（保留）。</remarks>
        public string RenderSessionForeignKeyChecks(bool enabled)
        {
            return enabled ? "SET FOREIGN_KEY_CHECKS = 1" : "SET FOREIGN_KEY_CHECKS = 0";
        }

        /// <summary>MySQL 没有按表开关外键检查的语句（D388）。</summary>
        private WaahDBL.NotSupportedException TableForeignKeyChecksNotSupported()
        {
            return new WaahDBL.NotSupportedException(
                "MySQL 没有按表只关外键检查的语句：SET FOREIGN_KEY_CHECKS 是整个会话的设置，"
                + "ALTER TABLE … DISABLE KEYS 只对 MyISAM 的非唯一索引维护有意义、与 InnoDB 外键无关。"
                + "请改用会话级：db.Ddl.DisableSessionForeignKeyChecks() / EnableSessionForeignKeyChecks()"
                + "（SET FOREIGN_KEY_CHECKS = 0 / 1；注意它不随事务回滚撤销，务必在 finally 里恢复）。",
                "DDL.FK_CHECK",
                Name,
                null);
        }
    }
}
