using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Ddl;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL
{
    /// <summary>
    /// <b>DDL 脚本门面</b>（D370）：<c>db.Ddl.Script.CreateTable&lt;T&gt;()</c> ——
    /// 只<b>生成</b> SQL 文本，<b>绝不执行</b>。
    /// <para>
    /// <b>与 <see cref="DdlApi"/> 的分工</b>：两者共用同一份校验与渲染
    /// （<c>DdlStatementBuilder</c>），区别只有最后一步 ——
    /// <see cref="DdlApi"/> 把语句发给数据库，本门面把它们交回给调用方。
    /// 因此<b>构建期否决完全一致</b>：在 <see cref="DdlApi"/> 上会抛的定义，这里同样会抛。
    /// </para>
    /// <para>
    /// <b>与事务无关</b>：生成文本不碰数据库，所以事务内调用不会被
    /// <c>DdlImplicitCommit</c> 拦下。但把这些语句<b>执行</b>到 MySQL / Oracle 的事务里仍然不行 ——
    /// 门禁在执行路径上，不在这里。
    /// </para>
    /// <para>
    /// <b>不维护执行顺序之外的东西</b>：返回的列表已按执行顺序排好（建表 → 注释 → 索引；
    /// 改列拆成「类型 / 可空 / 默认值」多条）。它不判断依赖、不排序外键、不做事务包装 ——
    /// 那是迁移工具的事，本库只负责「同一份定义，渲染成正确的方言文本」。
    /// </para>
    /// <para>
    /// <b>返回类型统一是列表</b>：单条语句也返回单元素列表，调用方可以无脑
    /// <c>foreach</c> 拼接，不必先判断「这条操作是一条还是多条」。
    /// </para>
    /// </summary>
    public sealed class DdlScriptApi
    {
        private readonly WaahDBLContext _context;

        internal DdlScriptApi(WaahDBLContext context)
        {
            _context = context;
        }

        // ───────────────────────── 建表 ─────────────────────────

        /// <summary>生成实体建表语句（实体快捷）。</summary>
        /// <typeparam name="T">带 <c>[Table]</c> 的实体。</typeparam>
        public IList<string> CreateTable<T>() where T : class
        {
            return CreateTable(DdlTable.FromEntity<T>());
        }

        /// <summary>生成建表语句（表定义 + 注释 + 索引）。</summary>
        /// <param name="table">表定义。</param>
        public IList<string> CreateTable(DdlTable table)
        {
            return DdlStatementBuilder.CreateTable(ResolveDialect("建表"), _context.Dialect, table, false);
        }

        /// <summary>生成幂等建表语句（表已存在时不报错）。</summary>
        public IList<string> CreateTableIfNotExists<T>() where T : class
        {
            return CreateTableIfNotExists(DdlTable.FromEntity<T>());
        }

        /// <summary>生成幂等建表语句（表已存在时不报错）。</summary>
        /// <param name="table">表定义。</param>
        public IList<string> CreateTableIfNotExists(DdlTable table)
        {
            return DdlStatementBuilder.CreateTable(ResolveDialect("建表"), _context.Dialect, table, true);
        }

        // ───────────────────────── 删表 ─────────────────────────

        /// <summary>生成删除实体表的语句。</summary>
        public IList<string> DropTable<T>() where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP TABLE");
            return Single(DdlStatementBuilder.DropTable(
                ResolveDialect("删表"), table.Schema, table.TableName, false));
        }

        /// <summary>生成删表语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropTable(string table, string schema = null)
        {
            return Single(DdlStatementBuilder.DropTable(ResolveDialect("删表"), schema, table, false));
        }

        /// <summary>生成幂等删表语句（表不存在时不报错）。</summary>
        public IList<string> DropTableIfExists<T>() where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP TABLE IF EXISTS");
            return Single(DdlStatementBuilder.DropTable(
                ResolveDialect("删表"), table.Schema, table.TableName, true));
        }

        /// <summary>生成幂等删表语句（表不存在时不报错）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropTableIfExists(string table, string schema = null)
        {
            return Single(DdlStatementBuilder.DropTable(ResolveDialect("删表"), schema, table, true));
        }

        // ───────────────────────── 列 ─────────────────────────

        /// <summary>生成给实体表加列的语句（含列注释）。</summary>
        public IList<string> AddColumn<T>(DdlColumn column) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD COLUMN");
            return AddColumn(table.TableName, column, table.Schema);
        }

        /// <summary>生成加列语句（含列注释）。</summary>
        public IList<string> AddColumn(string table, DdlColumn column, string schema = null)
        {
            return DdlStatementBuilder.AddColumn(
                ResolveDialect("加列"), _context.Dialect, schema, table, column);
        }

        /// <summary>生成删列语句。</summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="cascade">是否连带删除依赖对象（只有 PostgreSQL / Oracle 兑现，D386）。</param>
        public IList<string> DropColumn<T>(string column, bool cascade = false) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP COLUMN");
            return DropColumn(table.TableName, column, cascade, table.Schema);
        }

        /// <summary>生成删列语句。</summary>
        public IList<string> DropColumn(string table, string column, string schema = null)
        {
            return Single(DdlStatementBuilder.DropColumn(
                ResolveDialect("删列"), schema, table, column, false));
        }

        /// <summary>生成删列语句（可要求连带删除依赖对象，D386）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="cascade">是否连带删除依赖对象（PostgreSQL / Oracle）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropColumn(string table, string column, bool cascade, string schema = null)
        {
            return Single(DdlStatementBuilder.DropColumn(
                ResolveDialect("删列"), schema, table, column, cascade));
        }

        /// <summary>生成改列语句（类型 / 可空 / 默认值，可能拆成多条）。</summary>
        public IList<string> AlterColumn<T>(DdlColumn column) where T : class
        {
            TableInfo table = GetEntityTable<T>("ALTER COLUMN");
            return AlterColumn(table.TableName, column, table.Schema);
        }

        /// <summary>生成改列语句（类型 / 可空 / 默认值，可能拆成多条）。</summary>
        public IList<string> AlterColumn(string table, DdlColumn column, string schema = null)
        {
            return DdlStatementBuilder.AlterColumn(
                ResolveDialect("改列"), _context.Dialect, schema, table, column);
        }

        // ───────────────────────── 索引 ─────────────────────────

        /// <summary>生成给实体表建索引的语句。</summary>
        public IList<string> CreateIndex<T>(DdlIndex index) where T : class
        {
            TableInfo table = GetEntityTable<T>("CREATE INDEX");
            return CreateIndex(table.TableName, index, table.Schema);
        }

        /// <summary>生成建索引语句。</summary>
        public IList<string> CreateIndex(string table, DdlIndex index, string schema = null)
        {
            return Single(DdlStatementBuilder.CreateIndex(
                ResolveDialect("建索引"), _context.Dialect, schema, table, index, false));
        }

        /// <summary>生成幂等建索引语句（索引已存在时不报错）。</summary>
        public IList<string> CreateIndexIfNotExists<T>(DdlIndex index) where T : class
        {
            TableInfo table = GetEntityTable<T>("CREATE INDEX IF NOT EXISTS");
            return CreateIndexIfNotExists(table.TableName, index, table.Schema);
        }

        /// <summary>生成幂等建索引语句（索引已存在时不报错）。</summary>
        public IList<string> CreateIndexIfNotExists(string table, DdlIndex index, string schema = null)
        {
            return Single(DdlStatementBuilder.CreateIndex(
                ResolveDialect("建索引"), _context.Dialect, schema, table, index, true));
        }

        /// <summary>生成删索引语句。</summary>
        public IList<string> DropIndex<T>(string indexName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP INDEX");
            return DropIndex(table.TableName, indexName, table.Schema);
        }

        /// <summary>生成删索引语句。</summary>
        public IList<string> DropIndex(string table, string indexName, string schema = null)
        {
            return Single(DdlStatementBuilder.DropIndex(
                ResolveDialect("删索引"), schema, table, indexName, false));
        }

        /// <summary>生成幂等删索引语句（索引不存在时不报错；MySQL 抛出）。</summary>
        public IList<string> DropIndexIfExists<T>(string indexName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP INDEX IF EXISTS");
            return DropIndexIfExists(table.TableName, indexName, table.Schema);
        }

        /// <summary>生成幂等删索引语句（索引不存在时不报错；MySQL 抛出）。</summary>
        public IList<string> DropIndexIfExists(string table, string indexName, string schema = null)
        {
            return Single(DdlStatementBuilder.DropIndex(
                ResolveDialect("删索引"), schema, table, indexName, true));
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        /// <summary>生成给实体表事后加主键的语句（列取实体上标 IsPrimary 的那些）。</summary>
        /// <param name="constraintName">约束名；<c>null</c> → <c>PK_&lt;表名&gt;</c>。</param>
        public IList<string> AddPrimaryKey<T>(string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD PRIMARY KEY");
            return AddPrimaryKey(
                table.TableName, DdlTable.PrimaryKeyColumnsOf(table), constraintName, table.Schema);
        }

        /// <summary>生成事后加主键的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="columns">主键列（至少一列，按给定顺序）。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>PK_&lt;表名&gt;</c>。MySQL 的 symbol 不兑现。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> AddPrimaryKey(string table, IList<string> columns, string constraintName = null, string schema = null)
        {
            return Single(DdlStatementBuilder.AddPrimaryKey(
                ResolveDialect("加主键"), _context.Dialect, schema, table, columns, constraintName));
        }

        /// <summary>生成删实体表主键的语句。</summary>
        /// <param name="constraintName">约束名；<c>null</c> → <c>PK_&lt;表名&gt;</c>。MySQL 忽略此参数。</param>
        public IList<string> DropPrimaryKey<T>(string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP PRIMARY KEY");
            return DropPrimaryKey(table.TableName, constraintName, table.Schema);
        }

        /// <summary>生成删主键的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>PK_&lt;表名&gt;</c>。<b>MySQL 忽略此参数</b>。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropPrimaryKey(string table, string constraintName = null, string schema = null)
        {
            return Single(DdlStatementBuilder.DropPrimaryKey(
                ResolveDialect("删主键"), _context.Dialect, schema, table, constraintName));
        }

        // ───────────────── 事后增删其他约束（D373） ─────────────────

        /// <summary>生成给实体表事后加唯一约束的语句。</summary>
        public IList<string> AddUniqueConstraint<T>(IList<string> columns, string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD UNIQUE");
            return AddUniqueConstraint(table.TableName, columns, constraintName, table.Schema);
        }

        /// <summary>生成事后加唯一约束的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="columns">约束列（至少一列）。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>UQ_&lt;表名&gt;_&lt;首列&gt;</c>。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> AddUniqueConstraint(string table, IList<string> columns, string constraintName = null, string schema = null)
        {
            return Single(DdlStatementBuilder.AddUniqueConstraint(
                ResolveDialect("加唯一约束"), _context.Dialect, schema, table, columns, constraintName));
        }

        /// <summary>生成删实体表唯一约束的语句。</summary>
        public IList<string> DropUniqueConstraint<T>(string constraintName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP UNIQUE");
            return DropUniqueConstraint(table.TableName, constraintName, table.Schema);
        }

        /// <summary>生成删唯一约束的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名（必须显式给）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropUniqueConstraint(string table, string constraintName, string schema = null)
        {
            return Single(DdlStatementBuilder.DropUniqueConstraint(
                ResolveDialect("删唯一约束"), _context.Dialect, schema, table, constraintName));
        }

        /// <summary>生成给实体表事后加外键的语句。</summary>
        public IList<string> AddForeignKey<T>(DdlForeignKey foreignKey) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD FOREIGN KEY");
            return AddForeignKey(table.TableName, foreignKey, table.Schema);
        }

        /// <summary>生成事后加外键的语句。</summary>
        /// <param name="table">本表表名（裸名）。</param>
        /// <param name="foreignKey">外键定义。</param>
        /// <param name="schema">本表 schema / 库名，可为 null。</param>
        public IList<string> AddForeignKey(string table, DdlForeignKey foreignKey, string schema = null)
        {
            return Single(DdlStatementBuilder.AddForeignKey(
                ResolveDialect("加外键"), _context.Dialect, schema, table, foreignKey));
        }

        /// <summary>生成删实体表外键的语句。</summary>
        public IList<string> DropForeignKey<T>(string constraintName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP FOREIGN KEY");
            return DropForeignKey(table.TableName, constraintName, table.Schema);
        }

        /// <summary>生成删外键的语句。</summary>
        /// <param name="table">子表表名（裸名）。</param>
        /// <param name="constraintName">约束名（必须显式给）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropForeignKey(string table, string constraintName, string schema = null)
        {
            return Single(DdlStatementBuilder.DropForeignKey(
                ResolveDialect("删外键"), _context.Dialect, schema, table, constraintName));
        }

        /// <summary>生成给实体表事后加检查约束的语句。</summary>
        public IList<string> AddCheckConstraint<T>(string checkExpression, string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD CHECK");
            return AddCheckConstraint(table.TableName, checkExpression, constraintName, table.Schema);
        }

        /// <summary>生成事后加检查约束的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="checkExpression">表达式（不含外层 <c>CHECK (…)</c>），原样进 SQL。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>CK_&lt;表名&gt;</c>。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> AddCheckConstraint(string table, string checkExpression, string constraintName = null, string schema = null)
        {
            return Single(DdlStatementBuilder.AddCheckConstraint(
                ResolveDialect("加检查约束"), _context.Dialect, schema, table, checkExpression, constraintName));
        }

        /// <summary>生成删实体表检查约束的语句。</summary>
        public IList<string> DropCheckConstraint<T>(string constraintName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP CHECK");
            return DropCheckConstraint(table.TableName, constraintName, table.Schema);
        }

        /// <summary>生成删检查约束的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名（必须显式给）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropCheckConstraint(string table, string constraintName, string schema = null)
        {
            return Single(DdlStatementBuilder.DropCheckConstraint(
                ResolveDialect("删检查约束"), _context.Dialect, schema, table, constraintName));
        }

        // ───────────────────────── 约束改名（D375） ─────────────────────────

        /// <summary>生成给实体表约束改名的语句。</summary>
        /// <param name="constraintName">现有约束名（必填）。</param>
        /// <param name="newName">新约束名（裸名）。</param>
        public IList<string> RenameConstraint<T>(string constraintName, string newName) where T : class
        {
            TableInfo table = GetEntityTable<T>("约束改名");
            return RenameConstraint(table.TableName, constraintName, newName, table.Schema);
        }

        /// <summary>生成约束改名语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">现有约束名（必填）。</param>
        /// <param name="newName">新约束名（裸名，不能带 schema）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> RenameConstraint(string table, string constraintName, string newName, string schema = null)
        {
            return Single(DdlStatementBuilder.RenameConstraint(
                ResolveDialect("约束改名"), schema, table, constraintName, newName));
        }

        // ───────────────────────── 索引改名（D376） ─────────────────────────

        /// <summary>生成给实体表索引改名的语句。</summary>
        /// <param name="indexName">现有索引名（必填）。</param>
        /// <param name="newName">新索引名（裸名）。</param>
        public IList<string> RenameIndex<T>(string indexName, string newName) where T : class
        {
            TableInfo table = GetEntityTable<T>("索引改名");
            return RenameIndex(table.TableName, indexName, newName, table.Schema);
        }

        /// <summary>生成索引改名语句。</summary>
        /// <param name="table">表名（裸名）。PostgreSQL / Oracle 只为定位 schema。</param>
        /// <param name="indexName">现有索引名（必填）。</param>
        /// <param name="newName">新索引名（裸名，不能带 schema）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> RenameIndex(string table, string indexName, string newName, string schema = null)
        {
            return Single(DdlStatementBuilder.RenameIndex(
                ResolveDialect("索引改名"), schema, table, indexName, newName));
        }

        // ───────────────────────── 改 / 删默认值（D379） ─────────────────────────

        /// <summary>生成给实体表某列设置（或改）默认值的语句。</summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="defaultSql">默认值表达式（原样进 SQL）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        public IList<string> SetColumnDefault<T>(string column, string defaultSql, string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET COLUMN DEFAULT");
            return SetColumnDefault(table.TableName, column, defaultSql, constraintName, table.Schema);
        }

        /// <summary>生成设置（或改）列默认值的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="defaultSql">默认值表达式（原样进 SQL）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> SetColumnDefault(string table, string column, string defaultSql, string constraintName = null, string schema = null)
        {
            return Single(DdlStatementBuilder.SetColumnDefault(
                ResolveDialect("改默认值"), _context.Dialect, schema, table, column, defaultSql, constraintName));
        }

        /// <summary>生成删掉实体表某列默认值的语句。</summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        public IList<string> DropColumnDefault<T>(string column, string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP COLUMN DEFAULT");
            return DropColumnDefault(table.TableName, column, constraintName, table.Schema);
        }

        /// <summary>生成删掉列默认值的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropColumnDefault(string table, string column, string constraintName = null, string schema = null)
        {
            return Single(DdlStatementBuilder.DropColumnDefault(
                ResolveDialect("删默认值"), _context.Dialect, schema, table, column, constraintName));
        }

        // ───────────────────────── 表结构变更（D386） ─────────────────────────

        /// <summary>生成 CTAS 语句（建表并灌数据）。</summary>
        /// <param name="table">新表名（裸名）。</param>
        /// <param name="selectSql">单条 SELECT 原文。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        /// <param name="ifNotExists">表已存在时不报错（PG / MySQL / SQLite）。</param>
        public IList<string> CreateTableAs(string table, string selectSql, string schema = null, bool ifNotExists = false)
        {
            return Single(DdlStatementBuilder.CreateTableAs(
                ResolveDialect("建表并灌数据"), schema, table, selectSql, ifNotExists));
        }

        /// <summary>生成「按已有表复制完整结构」语句（只有 PostgreSQL / MySQL 兑现）。</summary>
        /// <param name="table">新表名（裸名）。</param>
        /// <param name="sourceTable">源表名（裸名）。</param>
        /// <param name="schema">新表 schema，可为 null。</param>
        /// <param name="sourceSchema">源表 schema，可为 null。</param>
        public IList<string> CreateTableLike(string table, string sourceTable, string schema = null, string sourceSchema = null)
        {
            return Single(DdlStatementBuilder.CreateTableLike(
                ResolveDialect("复制表结构"), schema, table, sourceSchema, sourceTable));
        }

        /// <summary>生成「给已有列加自增」语句（只有 PostgreSQL 兑现）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="seed">起始值；null = 方言默认。</param>
        /// <param name="increment">步长；null = 方言默认。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> AddIdentity(string table, string column, long? seed = null, long? increment = null, string schema = null)
        {
            return Single(DdlStatementBuilder.AddIdentity(
                ResolveDialect("加自增"), schema, table, column, seed, increment));
        }

        /// <summary>生成「去掉已有列的自增属性」语句（PostgreSQL / Oracle）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> DropIdentity(string table, string column, string schema = null)
        {
            return Single(DdlStatementBuilder.DropIdentity(
                ResolveDialect("删自增"), schema, table, column));
        }

        /// <summary>生成「把列标记为未使用」语句（Oracle 专用）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> SetColumnUnused(string table, string column, string schema = null)
        {
            return Single(DdlStatementBuilder.SetColumnUnused(
                ResolveDialect("标记列未使用"), schema, table, column));
        }

        // ───────────────────────── 改名 / 注释（D369） ─────────────────────────

        /// <summary>生成表改名语句。</summary>
        public IList<string> RenameTable<T>(string newName) where T : class
        {
            TableInfo table = GetEntityTable<T>("表改名");
            return RenameTable(table.TableName, newName, table.Schema);
        }

        /// <summary>生成表改名语句。</summary>
        public IList<string> RenameTable(string table, string newName, string schema = null)
        {
            return Single(DdlStatementBuilder.RenameTable(
                ResolveDialect("表改名"), _context.Dialect, schema, table, newName));
        }

        // ───────────────── 表迁 schema（D391） ─────────────────

        /// <summary>
        /// 生成把实体映射的表移到另一个 schema 的语句。
        /// <para>
        /// 源 schema 取实体 <c>[Table(Schema = …)]</c> 声明；迁完之后本库不修改实体映射，
        /// 想再迁回或继续走该实体读写，需用字符串重载指明当前实际 schema。
        /// </para>
        /// </summary>
        /// <param name="newSchema">目标 schema（裸名，不能带 <c>.</c>）。</param>
        public IList<string> SetTableSchema<T>(string newSchema) where T : class
        {
            TableInfo table = GetEntityTable<T>("表迁 schema");
            return SetTableSchema(table.TableName, newSchema, table.Schema);
        }

        /// <summary>
        /// 生成把表移到另一个 schema 的语句。<b>Oracle / SQLite 构建期抛 <c>DDL.SCHEMA</c></b>：
        /// 前者 schema 就是用户、后者只是连接上的附件别名，都没有搬表语法。
        /// <para>
        /// 只生成文本、不碰数据库；MySQL 的 DDL 隐式提交由执行侧的事务门禁负责，脚本侧不拦。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="newSchema">目标 schema（裸名）。</param>
        /// <param name="schema">源 schema，可为 null。</param>
        public IList<string> SetTableSchema(string table, string newSchema, string schema = null)
        {
            return Single(DdlStatementBuilder.SetTableSchema(
                ResolveDialect("表迁 schema"), schema, table, newSchema));
        }

        /// <summary>生成列改名语句。</summary>
        public IList<string> RenameColumn<T>(string column, string newName) where T : class
        {
            TableInfo table = GetEntityTable<T>("列改名");
            return RenameColumn(table.TableName, column, newName, table.Schema);
        }

        /// <summary>生成列改名语句。</summary>
        public IList<string> RenameColumn(string table, string column, string newName, string schema = null)
        {
            return Single(DdlStatementBuilder.RenameColumn(
                ResolveDialect("列改名"), _context.Dialect, schema, table, column, newName));
        }

        /// <summary>生成设置（或清除）表注释的语句。</summary>
        public IList<string> SetTableComment<T>(string comment) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET TABLE COMMENT");
            return SetTableComment(table.TableName, comment, table.Schema);
        }

        /// <summary>生成设置（或清除）表注释的语句。</summary>
        public IList<string> SetTableComment(string table, string comment, string schema = null)
        {
            return Single(DdlStatementBuilder.SetTableComment(
                ResolveDialect("改表注释"), _context.Dialect, schema, table, comment));
        }

        /// <summary>生成设置（或清除）列注释的语句。</summary>
        public IList<string> SetColumnComment<T>(string column, string comment) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET COLUMN COMMENT");
            return SetColumnComment(table.TableName, column, comment, table.Schema);
        }

        /// <summary>生成设置（或清除）列注释的语句。</summary>
        public IList<string> SetColumnComment(string table, string column, string comment, string schema = null)
        {
            return Single(DdlStatementBuilder.SetColumnComment(
                ResolveDialect("改列注释"), _context.Dialect, schema, table, column, comment));
        }

        // ───────────────────── 索引重建与注释（D383） ─────────────────────

        /// <summary>生成重建索引的语句（不做事务检查：生成文本不碰数据库）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public IList<string> RebuildIndex(string table, string indexName, string schema = null)
        {
            return Single(DdlStatementBuilder.RebuildIndex(
                ResolveDialect("重建索引"), schema, table, indexName));
        }

        /// <summary>生成重建实体表索引的语句。</summary>
        /// <param name="indexName">索引名（必填）。</param>
        public IList<string> RebuildIndex<T>(string indexName) where T : class
        {
            TableInfo table = GetEntityTable<T>("REBUILD INDEX");
            return RebuildIndex(table.TableName, indexName, table.Schema);
        }

        /// <summary>生成设置（或清除）索引注释的语句。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="comment">注释文本；null / 空 = 清除。</param>
        /// <param name="schema">schema / 库名，可为 null（SQL Server 上必填）。</param>
        public IList<string> SetIndexComment(string table, string indexName, string comment, string schema = null)
        {
            return Single(DdlStatementBuilder.SetIndexComment(
                ResolveDialect("改索引注释"), _context.Dialect, schema, table, indexName, comment));
        }

        /// <summary>生成设置（或清除）实体表索引注释的语句。</summary>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="comment">注释文本；null / 空 = 清除。</param>
        public IList<string> SetIndexComment<T>(string indexName, string comment) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET INDEX COMMENT");
            return SetIndexComment(table.TableName, indexName, comment, table.Schema);
        }

        // ───────────────────────── 共用 ─────────────────────────

        /// <summary>
        /// 生成建序列的语句（D384）。<b>MySQL / SQLite 构建期抛 <c>DDL.SEQUENCE</c></b>
        /// （没有序列对象，不降级成自增列）。
        /// </summary>
        /// <param name="sequence">序列定义。</param>
        /// <returns>一条建序列语句。</returns>
        public IList<string> CreateSequence(DdlSequence sequence)
        {
            return Single(DdlStatementBuilder.CreateSequence(ResolveDialect("建序列"), sequence));
        }

        /// <summary>生成改序列的语句（1–3 条，每项一条）。</summary>
        /// <param name="alter">改序列定义（至少一项）。</param>
        /// <returns>按执行顺序排好的语句列表。</returns>
        public IList<string> AlterSequence(DdlSequenceAlter alter)
        {
            return DdlStatementBuilder.AlterSequence(ResolveDialect("改序列"), alter);
        }

        /// <summary>生成删序列的语句。</summary>
        /// <param name="name">序列名（必填）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <returns>一条删序列语句。</returns>
        public IList<string> DropSequence(string name, string schema = null)
        {
            return Single(DdlStatementBuilder.DropSequence(ResolveDialect("删序列"), schema, name));
        }

        /// <summary>
        /// 生成取序列值的查询。<b>它能被排版进脚本，但自己不会把值带回来</b> ——
        /// 要拿值用 <c>db.Ddl.SequenceNextValue</c>。
        /// </summary>
        /// <param name="name">序列名（必填）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <returns>一条取值查询。</returns>
        public IList<string> SequenceNextValue(string name, string schema = null)
        {
            return Single(DdlStatementBuilder.SequenceNextValue(ResolveDialect("取序列值"), schema, name));
        }

        // ───────────────── 库 / schema 作用域（D387） ─────────────────

        /// <summary>
        /// 生成建 schema 语句。<b>MySQL 生成的是 <c>CREATE DATABASE</c></b>（它没有独立 schema 层）；
        /// <b>Oracle / SQLite 构建期抛 <c>DDL.SCHEMA</c></b>（前者 schema = 用户名，后者 schema = 附件别名）。
        /// </summary>
        /// <param name="name">schema 名（裸名，不能带 <c>.</c>）。</param>
        public IList<string> CreateSchema(string name)
        {
            return Single(DdlStatementBuilder.CreateSchema(ResolveDialect("建 schema"), name));
        }

        /// <summary>
        /// 生成删 schema 语句。<b>MySQL 构建期抛 <c>DDL.SCHEMA</c></b> ——
        /// 它的 <c>DROP SCHEMA</c> 等同 <c>DROP DATABASE</c>，会连带删掉库内全部对象。
        /// 要删库请用 <see cref="DropDatabase"/>。
        /// </summary>
        /// <param name="name">schema 名（裸名）。</param>
        public IList<string> DropSchema(string name)
        {
            return Single(DdlStatementBuilder.DropSchema(ResolveDialect("删 schema"), name));
        }

        /// <summary>
        /// 生成建库语句。SQL Server / PostgreSQL / MySQL 兑现；
        /// <b>Oracle / SQLite 构建期抛 <c>DDL.DATABASE</c></b>。
        /// <para>
        /// <b>生成的文本不能在事务内执行</b>（SS / PG 的语句本身就不许进事务）——
        /// 脚本门面只管生成，所以这里不拦；执行前请自行确认不在事务中。
        /// </para>
        /// </summary>
        /// <param name="name">数据库名（裸名，不能带 <c>.</c>）。</param>
        public IList<string> CreateDatabase(string name)
        {
            return Single(DdlStatementBuilder.CreateDatabase(ResolveDialect("建库"), name));
        }

        /// <summary>生成删库语句（<b>连带删掉库内全部对象</b>；Oracle / SQLite 构建期抛 <c>DDL.DATABASE</c>）。</summary>
        /// <param name="name">数据库名（裸名）。</param>
        public IList<string> DropDatabase(string name)
        {
            return Single(DdlStatementBuilder.DropDatabase(ResolveDialect("删库"), name));
        }

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <summary>
        /// 生成<b>表级</b>关闭外键检查语句（只关该表上的外键约束；SQL Server / Oracle 兑现，
        /// PostgreSQL / MySQL / SQLite 抛 <c>DDL.FK_CHECK</c>）。
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema，可为 null。</param>
        public IList<string> DisableTableForeignKeyChecks(string table, string schema = null)
        {
            return Single(DdlStatementBuilder.DisableTableForeignKeyChecks(
                ResolveDialect("关闭表外键检查"), schema, table));
        }

        /// <summary>
        /// 生成<b>表级</b>恢复外键检查语句；<paramref name="validateExisting"/> = false 时不复验已有行。
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <param name="validateExisting">是否复验表里已有行。</param>
        public IList<string> EnableTableForeignKeyChecks(
            string table, string schema = null, bool validateExisting = false)
        {
            return Single(DdlStatementBuilder.EnableTableForeignKeyChecks(
                ResolveDialect("开启表外键检查"), schema, table, validateExisting));
        }

        /// <summary>
        /// 生成<b>会话级</b>关闭外键检查语句（PostgreSQL / MySQL / SQLite；其余抛 <c>DDL.FK_CHECK</c>）。
        /// <para>
        /// 生成路径<b>不做事务检查</b>（D370）：文本不碰数据库，SQLite「事务内 PRAGMA 是空操作」的拦截
        /// 只在执行门面做 —— 调用方把语句拼进脚本后在事务内执行，由数据库语义负责。
        /// </para>
        /// </summary>
        public IList<string> DisableSessionForeignKeyChecks()
        {
            return Single(DdlStatementBuilder.SessionForeignKeyChecks(
                ResolveDialect("关闭会话外键检查"), _context.Dialect, false, false));
        }

        /// <summary>生成<b>会话级</b>恢复外键检查语句。</summary>
        public IList<string> EnableSessionForeignKeyChecks()
        {
            return Single(DdlStatementBuilder.SessionForeignKeyChecks(
                ResolveDialect("开启会话外键检查"), _context.Dialect, false, true));
        }

        /// <summary>
        /// 生成路径的方言解析：<b>不做事务检查</b> —— 生成文本不碰数据库（见类型注释）。
        /// </summary>
        private IDdlDialect ResolveDialect(string operation)
        {
            _context.ThrowIfDisposed();
            return DdlCapabilityGuard.EnsureRenderable(_context.Dialect, operation);
        }

        private TableInfo GetEntityTable<T>(string operation) where T : class
        {
            _context.ThrowIfDisposed();
            TableInfo table = MetadataCache.Get<T>();
            if (table.ReadOnly)
            {
                throw new WaahDBL.NotSupportedException(
                    "实体 " + table.EntityType.Name + " 映射的是只读视图 \"" + table.FullName
                    + "\"（[Table(ReadOnly = true)]），不能作为 " + operation + " 的目标。"
                    + "DDL 改的是存储对象本身；请改用真实表实体，或通过 db.Ado 明确操作。",
                    "DDL",
                    _context.Dialect.Name,
                    null);
            }

            return table;
        }

        private static IList<string> Single(string sql)
        {
            return new string[] { sql };
        }
    }
}
