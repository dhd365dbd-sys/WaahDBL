using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// Oracle 的 DDL 渲染（D364）：<c>CREATE / DROP TABLE</c>、加删改列、建删索引。
    /// <para>
    /// 表引用走 <see cref="QualifiedTableName.Render"/>，因此<b>尊重 <c>CollapseSchemaIntoTablename</c></b>：
    /// 折叠时表名是 <c>"schema_table"</c> 单标识符，与实体查询的写法一致。
    /// </para>
    /// <para>
    /// <b>Oracle 的 DDL 隐式提交</b>（<c>DdlImplicitCommit = true</c>），事务内调用由
    /// <see cref="DdlCapabilityGuard"/> 在发 SQL 前拒绝 —— Oracle 的 DDL 会把之前的事务静默提交。
    /// </para>
    /// <para>
    /// 注释走独立语句 <c>COMMENT ON TABLE / COLUMN</c>；改列用 <c>MODIFY (...)</c>，
    /// <b>不支持改列时同时改注释</b>（注释是另一条语句，由 <see cref="DdlApi"/> 在构建期拒绝）。
    /// </para>
    /// </summary>
    public sealed partial class OracleDialect : IDdlDialect
    {
        /// <inheritdoc />
        public IList<string> RenderCreateTable(DdlTable table)
        {
            return RenderCreateTableCore(table, false);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>Oracle 21c 没有 <c>CREATE TABLE IF NOT EXISTS</c></b>（23c 才加入），只能把建表语句
        /// 塞进匿名块 <c>EXECUTE IMMEDIATE</c>，捕获 <c>ORA-00955</c>（名字已被占用）后忽略，
        /// 其他错误码原样 <c>RAISE</c>。
        /// <para>
        /// <b>返回的是多行 PL/SQL 块</b>，不是单条 SQL —— 按分号切分脚本会把它切坏。
        /// </para>
        /// <para>
        /// <b>注释仍会被覆盖</b>：<c>COMMENT ON</c> 本身是覆盖语义且幂等，
        /// 表已存在时它照样执行。要「表已存在就一点都别动」，请先判存在再决定调不调。
        /// </para>
        /// <para>
        /// <b>动态 SQL 上限</b>：<c>EXECUTE IMMEDIATE</c> 收的是 <c>VARCHAR2</c>，PL/SQL 里上限
        /// <b>32767 字节</b>。超了在构建期抛，不去撞运行期的 <c>ORA-06502</c>。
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
            sb.Append("CREATE TABLE ")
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

            string create = sb.ToString();
            statements.Add(ifNotExists ? WrapIgnoreOracleError(create, 955) : create);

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
                    string index = RenderCreateIndex(table.Schema, table.Name, table.Indexes[i]);
                    statements.Add(ifNotExists ? WrapIgnoreOracleError(index, 955) : index);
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
        /// <remarks>
        /// Oracle 21c 没有 <c>DROP TABLE IF EXISTS</c>，走匿名块捕获 <c>ORA-00942</c>。
        /// <para>
        /// <b>注意</b>：<c>ORA-00942</c> 在 Oracle 里也用于「对象对你不可见」（权限不足时故意报
        /// 「表或视图不存在」），本库无法把它与「真的不存在」区分开 —— 这是 Oracle 的既有语义，
        /// 不是本库的猜测。权限问题会在后续语句上暴露出来。
        /// </para>
        /// </remarks>
        public string RenderDropTableIfExists(string schema, string table)
        {
            return WrapIgnoreOracleError(
                "DROP TABLE " + QualifiedTableName.Render(this, schema, table), 942);
        }

        /// <inheritdoc />
        public IList<string> RenderAddColumn(string schema, string table, DdlColumn column)
        {
            DdlDefinitionGuard.ValidateColumn(column, Name);
            ColumnFeatureGuard.ValidatePosition(this, column, false);

            List<string> statements = new List<string>();
            StringBuilder sb = new StringBuilder();
            string target = QualifiedTableName.Render(this, schema, table);

            sb.Append("ALTER TABLE ").Append(target).Append(" ADD (");
            AppendColumnDefinition(sb, column);
            sb.Append(')');
            statements.Add(sb.ToString());

            if (!string.IsNullOrEmpty(column.Comment))
            {
                statements.Add("COMMENT ON COLUMN " + target + "." + QuoteIdentifier(column.Name)
                    + " IS '" + EscapeLiteral(column.Comment) + "'");
            }

            return statements;
        }

        /// <inheritdoc />
        public string RenderDropColumn(string schema, string table, string column, bool cascade)
        {
            // Oracle 的连带关键字是 CASCADE CONSTRAINTS（只管约束 / 外键，不是 PG 的 CASCADE）。
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP COLUMN " + QuoteIdentifier(column)
                + (cascade ? " CASCADE CONSTRAINTS" : string.Empty);
        }

        /// <inheritdoc />
        public IList<string> RenderAlterColumn(string schema, string table, DdlColumn column)
        {
            DdlDefinitionGuard.ValidateColumn(column, Name);
            ColumnFeatureGuard.ValidateConvertUsing(this, column, false);

            if (column.IsIdentity)
            {
                throw new WaahDBL.NotSupportedException(
                    "改列不支持增删自增属性：MODIFY 只处理类型 / 可空 / 默认值。",
                    "DDL.ALTER COLUMN",
                    Name,
                    null);
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("ALTER TABLE ").Append(QualifiedTableName.Render(this, schema, table));
            sb.Append(" MODIFY (");
            AppendColumnDefinition(sb, column);
            sb.Append(')');
            return new string[] { sb.ToString() };
        }

        // ───────────────── 表结构变更（D386） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>CREATE TABLE t AS SELECT …</c>（Oracle 有 CTAS，但<b>没有 IF NOT EXISTS</b>：
        /// 真库 ORA-00922「选项缺失或无效」）。
        /// 真库实测：复制 NOT NULL，<b>不复制默认值</b>（只给 id 插入时报 t 不能为 NULL），不复制索引。
        /// 另外 <c>AS</c> 后面<b>不能直接接 WITH</b>（真库 ORA-00923），CTE 请改成子查询。
        /// </remarks>
        public string RenderCreateTableAs(string schema, string table, string selectSql, bool ifNotExists)
        {
            if (ifNotExists)
            {
                throw new WaahDBL.NotSupportedException(
                    "Oracle 没有 CREATE TABLE IF NOT EXISTS（真库 ORA-00922「选项缺失或无效」）。"
                    + "要幂等请先 db.Schema.TableExists 判断再调用 —— 两步之间没有并发保护。",
                    "DDL.CREATE TABLE AS",
                    Name,
                    null);
            }

            return "CREATE TABLE " + QualifiedTableName.Render(this, schema, table) + " AS " + selectSql;
        }

        /// <inheritdoc />
        /// <remarks>
        /// Oracle 的 <c>CREATE TABLE t AS SELECT * FROM src WHERE 1 = 0</c> 只拿得到列
        /// （带 NOT NULL，<b>不带</b>默认值 / 约束 / 索引，真库实测索引数 = 0）——
        /// 那正是 LIKE 的价值所在，所以不降级。
        /// </remarks>
        public string RenderCreateTableLike(string schema, string table, string sourceSchema, string sourceTable)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 没有 CREATE TABLE … LIKE。CTAS (SELECT * FROM 源表 WHERE 1 = 0) 只能复制列与 NOT NULL，"
                + "不复制默认值、约束、索引（真库实测索引数 = 0）。"
                + "要「只拿列结构」请用 CreateTableAs 再自己补索引；要完整结构请用 db.Ado 发原句。",
                "DDL.LIKE",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>Oracle 做不到</b>：<c>MODIFY (c GENERATED BY DEFAULT AS IDENTITY)</c> 真库报
        /// <c>ORA-30673</c>「要修改的列不是身份列」—— 补上类型再试同样如此，空表也一样。
        /// Oracle 只能在<b>建表</b>时声明标识列，或新增一列（<c>ADD 新列 GENERATED …</c>）再搬数据。
        /// </remarks>
        public string RenderAddIdentity(string schema, string table, string column, long? seed, long? increment)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 不能给已有列加标识列：真库实测 MODIFY (c GENERATED BY DEFAULT AS IDENTITY) 报 "
                + "ORA-30673「要修改的列不是身份列」（带类型再试、空表都一样）。"
                + "只能新增一列 GENERATED BY DEFAULT AS IDENTITY，把旧列数据搬过去，再删旧列 / 改名。",
                "DDL.IDENTITY",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>真库实测：<c>MODIFY (c DROP IDENTITY)</c> 在标识列上通过，去掉后插入不再自动填值。</remarks>
        public string RenderDropIdentity(string schema, string table, string column)
        {
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " MODIFY (" + QuoteIdentifier(column) + " DROP IDENTITY)";
        }

        /// <inheritdoc />
        /// <remarks>
        /// <c>SET UNUSED</c> 之后列<b>立即从可见定义消失</b>（再 INSERT 报 ORA-00904），
        /// 但数据仍占空间，直到 <c>DROP UNUSED COLUMNS</c>。单列表上会被拒绝（ORA-12983）。
        /// </remarks>
        public string RenderSetColumnUnused(string schema, string table, string column)
        {
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " SET UNUSED (" + QuoteIdentifier(column) + ")";
        }

        // ───────────────── 改 / 删默认值（D379） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// Oracle 的默认值是列属性（<c>USER_TAB_COLUMNS.DATA_DEFAULT</c>），<b>不可命名</b> ⇒ 给了名字就抛。
        /// 语法是 <c>MODIFY (列 DEFAULT 表达式)</c> —— <b>覆盖</b>旧值，不必先删。
        /// </remarks>
        public string RenderSetColumnDefault(
            string schema, string table, string column, string defaultSql, string constraintName)
        {
            ThrowIfDefaultConstraintNameGiven(constraintName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " MODIFY (" + QuoteIdentifier(column) + " DEFAULT " + defaultSql + ")";
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>Oracle 没有 <c>DROP DEFAULT</c></b>，官方的做法是 <c>MODIFY (列 DEFAULT NULL)</c> ——
        /// 「默认值是 NULL」与「没有默认值」在插入时等价（不写该列就是 NULL）。
        /// 唯一的差别在可空性：<b>NOT NULL 列上这条会立刻报 ORA-01451/ORA-02296 一类错误</b>，
        /// 因为去掉默认值后该列不能再被省略。那不是本库能替你决定的事。
        /// </remarks>
        public string RenderDropColumnDefault(
            string schema, string table, string column, string constraintName)
        {
            ThrowIfDefaultConstraintNameGiven(constraintName);
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " MODIFY (" + QuoteIdentifier(column) + " DEFAULT NULL)";
        }

        /// <summary>
        /// Oracle 的默认值是列属性（<c>DATA_DEFAULT</c>），没有可命名的约束对象 —— 给了名字就要抛。
        /// </summary>
        private void ThrowIfDefaultConstraintNameGiven(string constraintName)
        {
            if (string.IsNullOrEmpty(constraintName))
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "Oracle 的默认值是列属性（DATA_DEFAULT），没有可命名的约束对象，"
                + "SetColumnDefault / DropColumnDefault 不接受约束名（给的是 \"" + constraintName + "\"）。"
                + "去掉名字即可：改默认值用 MODIFY (列 DEFAULT 表达式)，删默认值用 MODIFY (列 DEFAULT NULL)。",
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
            // Oracle 把 DESC 索引与函数索引都登记成 INDEX_TYPE = 'FUNCTION-BASED NORMAL'，
            // 键列名变成 SYS_NC…；D390 起 RenderIndexQuery 也从 ALL_IND_EXPRESSIONS 读回这两类
            // （DESC 还原成列键 + 降序，函数索引读进 Expression）。
            sb.Append(" (").Append(IndexColumnRenderer.Join(
                this, index.Columns, IndexExpressionSyntax.Bare, false)).Append(')');

            // ONLINE 属于 index_attributes（与 TABLESPACE / COMPRESS / PARALLEL 同一层），
            // 位置在列清单之后。语义：建索引期间表上的 DML 不被阻塞（D382）。
            if (index.Online)
            {
                sb.Append(" ONLINE");
            }

            return sb.ToString();
        }

        /// <summary>
        /// 部分索引谓词与 <c>INCLUDE</c> 覆盖列：Oracle <b>两样都没有</b> → 构建期抛（D376）。
        /// <para>
        /// 近似写法都不成立：Oracle 没有 <c>WHERE</c> 筛选索引（最接近的是函数索引，
        /// 要改写查询才用得上），也没有 <c>INCLUDE</c>（覆盖列只能并进键）。
        /// 两种「近似」都会静默改变索引语义，本库不做。
        /// </para>
        /// <para>
        /// 幂等建索引复用 <see cref="RenderCreateIndex"/>，判据只有这一份。
        /// </para>
        /// </summary>
        private void ThrowIfIndexFeaturesUnsupported(DdlIndex index)
        {
            // D383：Oracle 没有可插拔方法（BITMAP 是另一条语句）、没有索引聚簇属性。
            IndexFeatureGuard.Validate(this, index, false, false);

            if (index.Filter != null)
            {
                throw new WaahDBL.NotSupportedException(
                    "Oracle 不支持部分（筛选）索引，索引 " + index.Name + " 的 Filter 无处安放。"
                    + "静默丢掉谓词会建出一个覆盖全表的索引 —— 语句成功、索引可用，但体积与写放大都变了。"
                    + "请去掉 Filter，或改用 db.Ado 发方言原句。",
                    "DDL.INDEX",
                    Name,
                    null);
            }

            if (index.IncludeColumns != null && index.IncludeColumns.Count > 0)
            {
                throw new WaahDBL.NotSupportedException(
                    "Oracle 不支持 INCLUDE 覆盖列，索引 " + index.Name + " 的 IncludeColumns 无处安放。"
                    + "把它们并进键列会改变前导列顺序与唯一性判定，那是另一条索引。"
                    + "请把覆盖列写进 Columns（并自行评估顺序），或改用 db.Ado 发方言原句。",
                    "DDL.INDEX",
                    Name,
                    null);
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// Oracle 21c 没有 <c>CREATE INDEX IF NOT EXISTS</c>，走匿名块捕获 <c>ORA-00955</c>
        /// （索引名已被占用）。
        /// </remarks>
        public string RenderCreateIndexIfNotExists(string schema, string table, DdlIndex index)
        {
            return WrapIgnoreOracleError(RenderCreateIndex(schema, table, index), 955);
        }

        /// <inheritdoc />
        public string RenderDropIndex(string schema, string table, string indexName)
        {
            return "DROP INDEX " + QualifiedIndexName(schema, indexName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// Oracle 21c 没有 <c>DROP INDEX IF EXISTS</c>（23ai 才有），走匿名块捕获
        /// <c>ORA-01418</c>（指定的索引不存在）。
        /// <para>
        /// <b>只吞 1418 这一个错误码</b>：删主键 / 唯一约束背后的索引会报 <c>ORA-02429</c>
        /// （cannot drop index used for enforcement of unique/primary key），权限不足会报
        /// <c>ORA-01031</c> —— 两者都原样抛出，不是「整块 catch 掉」。
        /// </para>
        /// </remarks>
        public string RenderDropIndexIfExists(string schema, string table, string indexName)
        {
            return WrapIgnoreOracleError(RenderDropIndex(schema, table, indexName), 1418);
        }

        /// <inheritdoc />
        /// <remarks>
        /// Oracle 的索引是 <b>schema 级</b>对象：<c>ALTER INDEX &lt;schema&gt;.&lt;索引&gt; RENAME TO …</c>，
        /// 语句里<b>不出现表名</b>。<b>折叠模式</b>下 schema 不是真实 schema（表名已并进单标识符），
        /// 此时不能拿它限定索引 —— 与 <see cref="RenderDropIndex"/> 同一判据。
        /// </remarks>
        public string RenderRenameIndex(string schema, string table, string indexName, string newName)
        {
            DdlDefinitionGuard.ValidateIndexRename(indexName, newName);
            return "ALTER INDEX " + QualifiedIndexName(schema, indexName)
                + " RENAME TO " + QuoteIdentifier(newName);
        }

        /// <summary>
        /// 索引的限定名（D383）：<b>折叠模式下不加 schema</b>。
        /// <para>
        /// 折叠模式（<c>CollapseSchemaIntoTablename</c>）里 schema 不是真实 schema ——
        /// 表名已被并成单标识符 <c>"schema_t"</c>，拿它限定索引会报 <c>ORA-00942</c>。
        /// 这里收口成一份，是因为 <c>DROP</c> / <c>ALTER … RENAME</c> / <c>ALTER … REBUILD</c>
        /// 三处判据完全相同，此前已复制过两次。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="indexName">索引名（裸名）。</param>
        /// <returns>引用符包住的限定名。</returns>
        private string QualifiedIndexName(string schema, string indexName)
        {
            return CollapseSchemaIntoTablename || string.IsNullOrEmpty(schema)
                ? QuoteIdentifier(indexName)
                : QuoteIdentifier(schema) + "." + QuoteIdentifier(indexName);
        }

        // ───────────────── 索引重建与注释（D383） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <c>ALTER INDEX &lt;索引&gt; REBUILD</c> —— <b>不带 <c>ON &lt;表&gt;</c></b>：
        /// Oracle 的索引是 schema 级对象，套用 SQL Server 的写法会报 <c>ORA-02243</c>
        /// （「ALTER INDEX 选项无效」，真库实测）。索引放在哪个表上由目录记录，不需要也不允许
        /// 在语句里重复声明。
        /// <para>
        /// <b>不发 <c>ONLINE</c></b>：在线重建要求索引所在表有 <c>ONLINE</c> 能力且会额外占空间，
        /// 那是调用方的取舍；需要时用 <c>db.Ado</c> 发原句。
        /// </para>
        /// </remarks>
        public string RenderRebuildIndex(string schema, string table, string indexName)
        {
            return "ALTER INDEX " + QualifiedIndexName(schema, indexName) + " REBUILD";
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>必定抛出</b>：Oracle <b>不支持 <c>COMMENT ON INDEX</c></b> —— 只有
        /// TABLE / COLUMN / VIEW / MATERIALIZED VIEW 等类别，索引不在其中。
        /// 真库实测报 <c>ORA-32594</c>（「COMMENT 命令的对象类别无效」）。
        /// <para>
        /// 清单原标 Oracle 支持（<c>p</c>），是<b>第四处方言格子错误</b>（前三次：
        /// <c>fk-onupdate</c> 的「五家都支持」、<c>index-if-exists</c> 的 Oracle 状态、
        /// <c>index-expression</c> 的「五家 y」）。
        /// </para>
        /// <para>
        /// 替代方案：索引用途写进表 / 列注释，或另建元数据表 —— 本库不把注释塞进别的对象里冒充。
        /// </para>
        /// </remarks>
        public string RenderSetIndexComment(string schema, string table, string indexName, string comment)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 不支持索引注释（索引 \"" + indexName + "\"）：COMMENT ON INDEX 不是合法语句，"
                + "Oracle 的注释类别只有 TABLE / COLUMN / VIEW / MATERIALIZED VIEW 等，索引不在其中"
                + "（真库实测 ORA-32594「COMMENT 命令的对象类别无效」）。"
                + "请把说明写进表 / 列注释，或另建元数据表。",
                "DDL.INDEX",
                Name,
                null);
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>引用符大小写要留意</b>：本库的列名一律经 <c>QuoteIdentifier</c>，Oracle 因此保留小写
        /// <c>"id"</c>。传进来的列名必须是<b>建表时用的那个名字</b>（同一大小写），
        /// 否则 ORA-00904 —— 与 D371 的 CHECK 表达式同一个坑。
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
        /// 主键被外键引用时删不掉（ORA-02273），要先删引用方的外键 —— 数据库事实，不预检。
        /// </remarks>
        public string RenderDropPrimaryKey(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.ResolvePrimaryKeyName(table, constraintName);

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CONSTRAINT " + QuoteIdentifier(name);
        }

        // ───────────────── 事后增删其他约束（D373） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>列名大小写同加主键</b>：本库的列名经 <c>QuoteIdentifier</c> 落成小写 <c>"col"</c>，
        /// 传进来的必须是建表时那个名字，否则 ORA-00904。
        /// 表里已有重复值时由 ORA-02299 拒绝，本库不预检。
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
        /// 该唯一列被外键引用时删不掉（ORA-02273），要先删引用方的外键 —— 不预检。
        /// </remarks>
        public string RenderDropUniqueConstraint(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "唯一约束", "constraintName");

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CONSTRAINT " + QuoteIdentifier(name);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>Oracle 不检查被引用列上是否有唯一约束/主键</b>（这点与 PG 相反，它会直接建出
        /// 指向非唯一列的非法外键，等到 DML 时才 ORA-02270）—— 由调用方保证。
        /// 已有孤儿行时是 ORA-02298，本库不预检。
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
        /// <remarks>
        /// <b>表达式里的列名不能用引用符大小写混搭</b>：建表时列是 <c>"qty"</c>，
        /// 表达式里写 <c>QTY &gt; 0</c> 是 ORA-00904（D371 实测）。要么两边都不加引号，
        /// 要么两边都用同一个大小写。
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
        public string RenderDropCheckConstraint(string schema, string table, string constraintName)
        {
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "检查约束", "constraintName");

            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " DROP CONSTRAINT " + QuoteIdentifier(name);
        }

        // ───────────────── 约束改名（D375） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// 原生 <c>ALTER TABLE … RENAME CONSTRAINT</c>（11g+）。四种约束通用。
        /// <b>旧名受引用符大小写影响</b>：本库建表一律 <c>QuoteIdentifier</c>，所以生产出来的名字是
        /// 大写（写 <c>"PK_T"</c> 实际存为 <c>PK_T</c>）；<c>db.Schema</c> 读回来的就是可用的那一份，
        /// 别自己改成小写 —— Oracle 会把大小写不同的引用名当成另一个对象，报文却是「约束不存在」。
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
            // RENAME TO 只收裸名：带 schema 的名字会被引用成单个标识符 "s.t"，Oracle 报 ORA-00933。
            return "ALTER TABLE " + QualifiedTableName.Render(this, schema, table)
                + " RENAME TO " + QuoteIdentifier(newName);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>直接抛</b>：Oracle 的 schema 就是用户（表归属跟随创建它的用户），
        /// 没有 <c>ALTER SCHEMA … TRANSFER</c> 也没有 <c>ALTER TABLE … SET SCHEMA</c>。
        /// </remarks>
        public string RenderSetTableSchema(string schema, string table, string newSchema)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 不支持把表移到另一个 schema：schema 就是用户，表归属跟随创建它的用户，"
                + "没有 ALTER SCHEMA … TRANSFER / ALTER TABLE … SET SCHEMA 语法。"
                + "需要换 schema 请在目标 schema 下重建表并搬数据（CREATE TABLE … AS SELECT 后补索引与约束，或用 Data Pump），"
                + "本库不代做整表搬迁。",
                "DDL.SCHEMA",
                Name,
                null);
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
            // COMMENT ON … IS '' 在 Oracle 里等价于清除（空串即 NULL），所以能直接清。
            return "COMMENT ON TABLE " + QualifiedTableName.Render(this, schema, table)
                + " IS '" + EscapeLiteral(comment ?? string.Empty) + "'";
        }

        /// <inheritdoc />
        public string RenderSetColumnComment(string schema, string table, string column, string comment)
        {
            return "COMMENT ON COLUMN " + QualifiedTableName.Render(this, schema, table)
                + "." + QuoteIdentifier(column)
                + " IS '" + EscapeLiteral(comment ?? string.Empty) + "'";
        }

        // ───────────────────────── 片段 ─────────────────────────

        /// <summary>
        /// 命名默认值约束（D378）：<b>只有 SQL Server 兑现这个名字</b>，其余四家一律构建期抛。
        /// <para>
        /// Oracle 的 <c>DEFAULT</c>（含 12c 的 <c>DEFAULT ON NULL</c>）是列属性，
        /// <c>ALL_CONSTRAINTS</c> 里没有这种东西 ⇒ 名字无处兑现。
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
                + "），但 Oracle 的 DEFAULT 是列属性，没有可命名的约束对象。"
                + "去掉名字即可；要改默认值用 ALTER TABLE … MODIFY (列 DEFAULT …)，"
                + "去掉默认值只能 MODIFY 成 DEFAULT NULL（Oracle 没有 DROP DEFAULT 语法）。",
                "DDL.DEFAULT",
                Name,
                null);
        }

        private void AppendColumnDefinition(StringBuilder sb, DdlColumn column)
        {
            // 列级 COLLATE 在 Oracle 上依赖 MAX_STRING_SIZE=EXTENDED（真库 ORA-43929），一律否决；
            //   生成列只有 VIRTUAL 形态（Stored = true 由 guard 抛）；行版本列不存在。
            ColumnFeatureGuard.Validate(this, column, false, false, false, true);
            ThrowIfDefaultConstraintNameUnsupported(column);

            sb.Append(QuoteIdentifier(column.Name)).Append(' ');
            sb.Append(RenderDdlType(column));

            // 生成列（D385）：Oracle 只有虚拟列，VIRTUAL 可省略，写出来更明确。
            if (!string.IsNullOrEmpty(column.GeneratedSql))
            {
                sb.Append(" GENERATED ALWAYS AS (").Append(column.GeneratedSql).Append(") VIRTUAL");

                // 虚拟列不写 NULL / NOT NULL：值由表达式算，写与不写都不改变语义。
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
                    // Oracle 12c+ 的 IDENTITY 支持序列参数。
                    sb.Append(" (START WITH ").Append(column.IdentitySeed ?? 1);
                    sb.Append(" INCREMENT BY ").Append(column.IdentityIncrement ?? 1).Append(')');
                }
            }

            if (!string.IsNullOrEmpty(column.DefaultSql))
            {
                sb.Append(" DEFAULT ").Append(column.DefaultSql);
            }

            // Oracle 的自增列本身即隐含 NOT NULL，显式再写会多一层方言风险（12c 语法拒绝过）。
            if (!column.IsIdentity)
            {
                sb.Append(column.IsNullable && !column.IsPrimary ? " NULL" : " NOT NULL");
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

            // Oracle 标识符上限 30（12.1 及更早）/ 128（12.2+）。PK_<表名> 在测试表名长度内安全。
            string pkName = string.IsNullOrEmpty(table.PrimaryKeyName) ? "PK_" + table.Name : table.PrimaryKeyName;

            // 用户给的名字可能超长：引号不豁免长度限制，Oracle 会报 ORA-00972。
            //   基线是 19c（128），12.1 及更早是 30 —— 这里按 128 判，更早的版本由数据库自己报。
            if (pkName.Length > 128)
            {
                throw new WaahDBL.NotSupportedException(
                    "主键约束名 \"" + pkName + "\" 有 " + pkName.Length + " 个字符，"
                    + "超过 Oracle 的标识符上限（19c 为 128；12.1 及更早为 30）。",
                    "DDL",
                    Name,
                    null);
            }

            sb.Append(",\r\n    CONSTRAINT ").Append(QuoteIdentifier(pkName));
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
        /// <c>AddCheckConstraint</c> 同一口径。
        /// <para>
        /// <b>表达式里的列名必须与建表时的引用形态一致</b>：本库建表一律 <c>QuoteIdentifier</c>，
        /// 列实际叫 <c>"qty"</c>，表达式里写裸 <c>qty</c> 会 ORA-00904（D371 / D375 都踩过）。
        /// 本库只做「原样拼进去」，不替调用方加引号。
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
        /// 外键的引用动作片段。<b>建表口与事后加外键共用</b>（D373 / D377）——
        /// 两个出口各写一份时，「SET NULL 漏掉」只会在一半路径上出现。
        /// <para>
        /// <b>Oracle 只有 <c>ON DELETE</c> 一族</b>：引用动作子句的语法里根本没有
        /// <c>ON UPDATE</c>（ORA-00907 级别），所以非 <c>None</c> 值在这里直接抛，不静默丢掉 ——
        /// 丢掉等于把 <c>ON UPDATE CASCADE</c> 悄悄换成 <c>NO ACTION</c>（级联更新变成报错拒绝）。
        /// </para>
        /// </summary>
        private void AppendReferentialActions(StringBuilder sb, DdlForeignKey foreignKey)
        {
            if (foreignKey.OnUpdate != DdlReferentialAction.None)
            {
                throw new WaahDBL.NotSupportedException(
                    "Oracle 的引用动作没有 ON UPDATE 子句（只支持 ON DELETE CASCADE / SET NULL）。"
                    + "级联更新只能用触发器实现，本库不代做 —— 需要时用 db.Ado 发 CREATE TRIGGER。",
                    "DDL.FOREIGN KEY",
                    Name,
                    null);
            }

            if (foreignKey.OnDelete == DdlReferentialAction.Cascade)
            {
                sb.Append(" ON DELETE CASCADE");
            }
            else if (foreignKey.OnDelete == DdlReferentialAction.SetNull)
            {
                sb.Append(" ON DELETE SET NULL");
            }

            // D389：延迟属性在引用动作之后（Oracle 语法允许，真库实测）；
            // 非法枚举值在 RenderForeignKeyDeferral 里构建期抛。
            sb.Append(DdlDefinitionGuard.RenderForeignKeyDeferral(foreignKey.Deferral));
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

        /// <summary>
        /// 把一条 Oracle DDL 包成「忽略指定错误码」的匿名块（D370）。
        /// <para>
        /// <b>只吞一个错误码</b>：<c>IF SQLCODE != -955 THEN RAISE; END IF;</c> ——
        /// 命中时才静默结束，其余错误（表不存在、权限不足、语法错）原样抛出，
        /// 不是「整块 catch 掉」。
        /// </para>
        /// <para>
        /// <b>为什么单引号要转义</b>：DDL 文本要变成 <c>EXECUTE IMMEDIATE</c> 的字符串字面量，
        /// 里面的 <c>'</c>（COMMENT 的值、DEFAULT 的字面量）必须写成 <c>''</c>，
        /// 否则字面量提前结束、整块语法错。双引号（Oracle 标识符引用符）在单引号内是普通字符，不用转。
        /// </para>
        /// </summary>
        /// <param name="sql">要执行的 DDL 原文。</param>
        /// <param name="errorCode">要忽略的 Oracle 错误码绝对值（955 / 942）。</param>
        private static string WrapIgnoreOracleError(string sql, int errorCode)
        {
            RequireWithinDynamicSqlLimit(sql);

            StringBuilder sb = new StringBuilder();
            sb.Append("BEGIN\r\n");
            sb.Append("  EXECUTE IMMEDIATE '").Append(EscapeLiteral(sql)).Append("';\r\n");
            sb.Append("EXCEPTION\r\n");
            sb.Append("  WHEN OTHERS THEN\r\n");
            sb.Append("    IF SQLCODE != -").Append(errorCode).Append(" THEN RAISE; END IF;\r\n");
            sb.Append("END;");
            return sb.ToString();
        }

        /// <summary>
        /// <c>EXECUTE IMMEDIATE</c> 收的是 PL/SQL 的 <c>VARCHAR2</c>，上限 <b>32767 字节</b>。
        /// <para>
        /// 用 UTF-8 字节数当上界：Oracle 库字符集若是 AL32UTF8 就是精确值，
        /// 若是 ZHS16GBK 则更宽松（中文 2 字节 &lt; UTF-8 的 3 字节），判定偏保守但不会漏。
        /// </para>
        /// </summary>
        private static void RequireWithinDynamicSqlLimit(string sql)
        {
            int bytes = Encoding.UTF8.GetByteCount(sql);
            if (bytes <= 32767)
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "Oracle 的幂等 DDL 走匿名块 EXECUTE IMMEDIATE，动态 SQL 上限是 32767 字节，"
                + "本次定义约 " + bytes + " 字节。请把表拆小，或先用 db.Schema.TableExists 判存在"
                + "再调用普通建表 / 建索引。",
                "DDL",
                "Oracle",
                null);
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

            if (t == typeof(bool)) return "NUMBER(1)";
            if (t == typeof(Guid)) return "VARCHAR2(36)";
            if (t == typeof(decimal)) return "NUMBER(" + Precision(column) + "," + Scale(column) + ")";
            if (t == typeof(ulong)) return "NUMBER(20,0)";
            if (t == typeof(DateTime)) return "TIMESTAMP";
            if (t == typeof(DateTimeOffset)) return "TIMESTAMP WITH TIME ZONE";
            if (t == typeof(DateOnly)) return "DATE";
            if (t == typeof(TimeOnly)) return "INTERVAL DAY TO SECOND";
            if (t == typeof(TimeSpan)) return "INTERVAL DAY TO SECOND";
            if (t == typeof(byte[])) return "BLOB";
            if (t == typeof(string))
            {
                if (column.Length <= 0 || column.Length > 4000)
                {
                    return "CLOB";
                }

                return "VARCHAR2(" + column.Length + ")";
            }

            if (t == typeof(int)) return "NUMBER(10)";
            if (t == typeof(long)) return "NUMBER(19)";
            if (t == typeof(short)) return "NUMBER(5)";
            if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(ushort)) return "NUMBER(5)";
            if (t == typeof(uint)) return "NUMBER(10)";
            if (t == typeof(float)) return "BINARY_FLOAT";
            if (t == typeof(double)) return "BINARY_DOUBLE";

            throw new WaahDBL.NotSupportedException(
                "列 \"" + column.Name + "\" 的 CLR 类型 " + t.FullName
                + " 没有到 Oracle 列类型的映射。请改用 DdlColumn.DbType 直接给 SQL 类型。",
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
        /// <b>不循环是一个词</b>：<c>NOCYCLE</c>（SS / PG 是 <c>NO CYCLE</c>）。
        /// ★ <b>缓存下限是 2</b>：<c>CACHE 1</c> 报 <c>ORA-04010</c>（真库实测），
        /// 所以给 1 在构建期就拒，而不是让调用方在运行期读一条看不懂的 ORA。
        /// </remarks>
        public string RenderCreateSequence(DdlSequence sequence)
        {
            string target = QualifiedTableName.Render(this, sequence.Schema, sequence.Name);
            if (sequence.Cache.HasValue && sequence.Cache.Value < 2)
            {
                throw new ArgumentException(
                    "Oracle 的序列缓存必须 ≥ 2：真库实测 CACHE 1 报 "
                    + "ORA-04010（CACHE 的值数必须大于 1）。本库没有暴露 NOCACHE —— "
                    + "要「不缓存」请用 db.Ado 发 ALTER SEQUENCE … NOCACHE 原句。",
                    "sequence");
            }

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

            sql += sequence.Cycle ? " CYCLE" : " NOCYCLE";
            return sql;
        }

        /// <inheritdoc />
        /// <remarks>
        /// ★ <b>重启的写法与另外两家不同</b>：<c>RESTART START WITH n</c>；
        /// 写成 <c>RESTART WITH n</c> 报 <c>ORA-00933: SQL 命令未正确结束</c>（真库实测）。
        /// </remarks>
        public IList<string> RenderAlterSequence(DdlSequenceAlter alter)
        {
            string target = QualifiedTableName.Render(this, alter.Schema, alter.Name);
            IList<string> statements = new List<string>();
            if (alter.Cache.HasValue && alter.Cache.Value < 2)
            {
                throw new ArgumentException(
                    "Oracle 的序列缓存必须 ≥ 2（CACHE 1 报 ORA-04010，真库实测）。",
                    "alter");
            }

            if (alter.RestartWith.HasValue)
            {
                statements.Add("ALTER SEQUENCE " + target + " RESTART START WITH " + alter.RestartWith.Value.ToString());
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
        /// Oracle 的取值是<b>伪列</b>（<c>.NEXTVAL</c>），必须带 <c>FROM DUAL</c>。
        /// </remarks>
        public string RenderSequenceNextValue(string schema, string sequenceName)
        {
            return "SELECT " + QualifiedTableName.Render(this, schema, sequenceName) + ".NEXTVAL FROM DUAL";
        }

        // ───────────────── 库 / schema 作用域（D387） ─────────────────

        /// <inheritdoc />
        /// <remarks>
        /// <b>直接抛</b>：Oracle 的 schema <b>就是用户名</b>，没有「建一个 schema」这回事 ——
        /// 它随 <c>CREATE USER</c> 隐式产生、随 <c>DROP USER</c> 隐式消亡，而建用户要
        /// <c>CREATE USER</c> 系统权限（不是普通业务连接该做的事）。
        /// <para>
        /// 存在一个同名语法 <c>CREATE SCHEMA AUTHORIZATION &lt;user&gt;</c>，但那<b>不建 schema</b>：
        /// 它只是让当前用户在<b>已存在</b>的 schema 里批量建视图/授权，且不能带任何对象参数跨用户。
        /// 把它映射成「创建 schema」会让调用方以为命名空间建好了 —— 宁可不提供。
        /// </para>
        /// </remarks>
        public string RenderCreateSchema(string name)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 的 schema 就是用户名：schema 随 CREATE USER 隐式产生、随 DROP USER 隐式消亡，"
                + "没有独立的 CREATE SCHEMA 对象。CREATE SCHEMA AUTHORIZATION 是另一回事 —— "
                + "它只在已存在的 schema 里批量建对象，不创建命名空间。"
                + "请由 DBA 执行 CREATE USER，或直接使用当前用户的 schema。",
                "DDL.SCHEMA",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>直接抛</b>：与 <see cref="RenderCreateSchema"/> 同源 —— 删 schema = <c>DROP USER</c>，
        /// 那是账号生命周期操作（还会连带删掉该用户下所有对象），不属于 DDL 命名空间管理。
        /// </remarks>
        public string RenderDropSchema(string name)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 的 schema 就是用户名：删除 schema 等同 DROP USER，"
                + "会连带删除该用户下全部对象，且需要 DROP USER 系统权限。"
                + "本库不把「删命名空间」放大成「删账号」。请由 DBA 执行 DROP USER。",
                "DDL.SCHEMA",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>直接抛</b>：Oracle 的 <c>CREATE DATABASE</c> 不创建「库里的一个库」，而是
        /// <b>整实例的初始化</b> —— 要求实例处于 <c>NOMOUNT</c> 状态、以 <c>SYSDBA</c> 连接，
        /// 并指定数据文件 / 日志组 / 字符集等一整套参数。普通业务连接根本执行不了，
        /// 而给一个只带名字的重载等于假装它行得通。
        /// </remarks>
        public string RenderCreateDatabase(string name)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 的 CREATE DATABASE 是整实例初始化：要求实例处于 NOMOUNT、以 SYSDBA 连接，"
                + "并给出数据文件 / 重做日志 / 字符集等整套参数 —— 不是普通连接能执行的操作。"
                + "「多库」在 Oracle 里的对应物是「多实例」或「多 schema(用户)」："
                + "请由 DBA 建库，或改用 schema 隔离。",
                "DDL.DATABASE",
                Name,
                null);
        }

        /// <inheritdoc />
        /// <remarks><b>直接抛</b>：与 <see cref="RenderCreateDatabase"/> 同源 —— 删实例不是 DDL 语句级操作。</remarks>
        public string RenderDropDatabase(string name)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 的 DROP DATABASE 作用于整个实例（需 SYSDBA、实例处于 MOUNT 状态），"
                + "不是普通连接能执行的操作。请在服务器侧由 DBA 处理。",
                "DDL.DATABASE",
                Name,
                null);
        }

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <inheritdoc />
        /// <remarks>Oracle 只有表级开关（<c>ALTER TABLE … DISABLE / ENABLE CONSTRAINT</c>），没有会话级设置。</remarks>
        public bool SessionForeignKeyChecksRequireOutsideTransaction
        {
            get { return false; }
        }

        /// <inheritdoc />
        /// <remarks>
        /// 按 <c>all_constraints</c> 里 <c>constraint_type = 'R'</c>（外键）逐条 <c>DISABLE CONSTRAINT</c>，
        /// 只动外键（不会牵连 <c>type = 'C'</c> 的 CHECK 约束）。表名按 Oracle 的保存形态匹配：
        /// 折叠模式下是 <c>"schema_table"</c> 这个标识符的名字（表在当前用户下），非折叠模式下分 owner / table 两段
        /// —— 与 <see cref="QualifiedTableName"/> 的折叠规则同源。<b>表名大小写敏感</b>（本库建表一律加引用符）。
        /// </remarks>
        public string RenderDisableTableForeignKeyChecks(string schema, string table)
        {
            return RenderOracleForeignKeyChecksBlock(schema, table, "DISABLE", "关闭");
        }

        /// <inheritdoc />
        /// <remarks>
        /// 真库实测：<c>ENABLE NOVALIDATE</c> 恢复强制但不复验已有行（新孤儿行被拒、已有孤儿行保留）；
        /// <c>ENABLE VALIDATE</c> 会校验已有行，有孤儿行时报 <c>ORA-02298</c>（约束保持未启用）。
        /// </remarks>
        public string RenderEnableTableForeignKeyChecks(string schema, string table, bool validateExisting)
        {
            return RenderOracleForeignKeyChecksBlock(
                schema, table,
                validateExisting ? "ENABLE VALIDATE" : "ENABLE NOVALIDATE",
                "开启");
        }

        /// <inheritdoc />
        /// <remarks><b>直接抛</b>：Oracle 没有会话级外键检查开关。</remarks>
        public string RenderSessionForeignKeyChecks(bool enabled)
        {
            throw new WaahDBL.NotSupportedException(
                "Oracle 没有会话级的外键检查开关：ALTER SESSION SET CONSTRAINTS = DEFERRED 只对 DEFERRABLE 约束有效"
                + "（普通外键不是延迟约束），也没有全局关闭开关。请改用表级："
                + "db.Ddl.DisableTableForeignKeyChecks(表) / EnableTableForeignKeyChecks(表)"
                + "（按 all_constraints 的 constraint_type = 'R' 逐条动外键；注意 DDL 隐式提交，事务内调用会被拦）。",
                "DDL.FK_CHECK",
                Name,
                null);
        }

        /// <summary>
        /// 外键开关的唯一拼装口（D388）：匿名块里先确认表存在（找不到时报 <c>ORA-20000</c>，
        /// 不静默成功），再按 <c>all_constraints</c> 的外键约束逐条 <c>EXECUTE IMMEDIATE</c>。
        /// </summary>
        private string RenderOracleForeignKeyChecksBlock(string schema, string table, string verb, string action)
        {
            bool collapsed = !string.IsNullOrEmpty(schema)
                && ((ISchemaCollapseDialect)this).CollapsesSchemaIntoTableName;
            string storedName = collapsed ? schema + "_" + table : table;
            string owner = (string.IsNullOrEmpty(schema) || collapsed)
                ? "USER"
                : "'" + EscapeLiteral(schema) + "'";
            string tableLit = EscapeLiteral(storedName);
            string qualifiedLit = EscapeLiteral(QualifiedTableName.Render(this, schema, table));

            StringBuilder sb = new StringBuilder();
            sb.Append("DECLARE v_n NUMBER;\r\n");
            sb.Append("BEGIN\r\n");
            sb.Append("  SELECT COUNT(*) INTO v_n FROM all_tables WHERE owner = ").Append(owner)
              .Append(" AND table_name = '").Append(tableLit).Append("';\r\n");
            sb.Append("  IF v_n = 0 THEN RAISE_APPLICATION_ERROR(-20000, '表 ").Append(tableLit)
              .Append(" 不存在：无法").Append(action).Append("外键检查。'); END IF;\r\n");
            sb.Append("  FOR r IN (SELECT constraint_name FROM all_constraints WHERE owner = ").Append(owner)
              .Append(" AND table_name = '").Append(tableLit).Append("' AND constraint_type = 'R') LOOP\r\n");
            sb.Append("    EXECUTE IMMEDIATE 'ALTER TABLE ").Append(qualifiedLit).Append(" ")
              .Append(verb).Append(" CONSTRAINT \"' || r.constraint_name || '\"';\r\n");
            sb.Append("  END LOOP;\r\n");
            sb.Append("END;");
            return sb.ToString();
        }
    }
}
