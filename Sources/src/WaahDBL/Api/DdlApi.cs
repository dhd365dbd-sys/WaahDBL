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
    /// <b>DDL 门面</b>（D364）：<c>db.Ddl.CreateTable&lt;T&gt;()</c> 等。
    /// <para>
    /// <b>两种建表来源</b>：
    /// <list type="bullet">
    /// <item><b>实体快捷</b>：<c>CreateTable&lt;T&gt;()</c> 从 <c>[Table]</c> / <c>[Column]</c> 生成
    /// （列名 / 类型 / 长度 / 精度 / 可空 / 主键 / 自增 / 唯一）；</item>
    /// <item><b>定义模型</b>：手写 <see cref="DdlTable"/>，可表达默认值、注释、索引、外键。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>门禁全部在构建期</b>：方言未实现 DDL、MySQL / Oracle 事务内调用、SQLite 改列 / 注释、
    /// 自增与默认值同列 —— 都在发 SQL 之前抛，绝不做「跳过这一段」的静默降级。
    /// </para>
    /// <para>
    /// <b>多条语句不是原子操作</b>（PostgreSQL 改列、各方言注释都会产生多条语句）：
    /// 在支持事务 DDL 的方言上，调用方可以自己 <c>BeginTransaction</c> 把它们包起来；
    /// MySQL / Oracle 做不到（DDL 隐式提交），守卫会在事务内直接拒绝。
    /// </para>
    /// </summary>
    public sealed partial class DdlApi
    {
        private readonly WaahDBLContext _context;

        internal DdlApi(WaahDBLContext context)
        {
            _context = context;
        }

        /// <summary>
        /// <b>只生成、不执行</b>的脚本门面（D370）：<c>db.Ddl.Script.CreateTable&lt;T&gt;()</c>。
        /// <para>
        /// 与直接执行的方法共用同一份校验与渲染 —— 在这里会抛的定义，在脚本门面上同样会抛；
        /// 区别只有最后一步「发不发数据库」。
        /// </para>
        /// <para>生成路径不做事务检查（生成文本不碰数据库）。</para>
        /// </summary>
        public DdlScriptApi Script
        {
            get { return _context.Script; }
        }

        // ───────────────────────── 建表 ─────────────────────────

        /// <summary>按实体元数据建表（实体快捷）。</summary>
        /// <typeparam name="T">带 <c>[Table]</c> 的实体。</typeparam>
        public void CreateTable<T>() where T : class
        {
            CreateTable(DdlTable.FromEntity<T>());
        }

        /// <summary>按定义建表（含注释与索引；索引是建表之后逐条 <c>CREATE INDEX</c>）。</summary>
        /// <param name="table">表定义。</param>
        public void CreateTable(DdlTable table)
        {
            ExecuteAll(BuildCreateTable(table));
        }

        /// <summary>按实体元数据建表（异步版）。</summary>
        public Task CreateTableAsync<T>(CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            return CreateTableAsync(DdlTable.FromEntity<T>(), cancellationToken);
        }

        /// <summary>按定义建表（异步版）。</summary>
        public async Task CreateTableAsync(DdlTable table, CancellationToken cancellationToken = default(CancellationToken))
        {
            IList<string> statements = BuildCreateTable(table);
            await ExecuteAllAsync(statements, cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 幂等建表（D370） ─────────────────────────

        /// <summary>按实体建表；表已存在时<b>不报错、不改结构</b>。</summary>
        public void CreateTableIfNotExists<T>() where T : class
        {
            ExecuteAll(BuildCreateTableIfNotExists(DdlTable.FromEntity<T>()));
        }

        /// <summary>
        /// 按定义建表；表已存在时<b>不报错、不改结构</b>。
        /// <para>
        /// <b>幂等只到「表」这一层</b>：PostgreSQL / Oracle 的 <c>COMMENT ON</c> 是覆盖语义，
        /// 重复执行会把已有注释改成本次给的值；索引则按方言能力做成幂等
        /// （MySQL 没有 <c>CREATE INDEX IF NOT EXISTS</c>，它在这里构建期抛）。
        /// </para>
        /// </summary>
        /// <param name="table">表定义。</param>
        public void CreateTableIfNotExists(DdlTable table)
        {
            ExecuteAll(BuildCreateTableIfNotExists(table));
        }

        /// <summary>按实体建表（幂等，异步版）。</summary>
        public async Task CreateTableIfNotExistsAsync<T>(CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            await CreateTableIfNotExistsAsync(DdlTable.FromEntity<T>(), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>按定义建表（幂等，异步版）。</summary>
        public async Task CreateTableIfNotExistsAsync(DdlTable table, CancellationToken cancellationToken = default(CancellationToken))
        {
            IList<string> statements = BuildCreateTableIfNotExists(table);
            await ExecuteAllAsync(statements, cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 删表 ─────────────────────────

        /// <summary>删除实体映射的表。</summary>
        public void DropTable<T>() where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP TABLE");
            ExecuteDdl(BuildDropTable(table.Schema, table.TableName));
        }

        /// <summary>删除指定表（<b>不带 IF EXISTS</b>：Oracle 21c 没有该写法）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void DropTable(string table, string schema = null)
        {
            ExecuteDdl(BuildDropTable(schema, table));
        }

        /// <summary>删除实体映射的表（异步版）。</summary>
        public async Task DropTableAsync<T>(CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP TABLE");
            await ExecuteDdlAsync(BuildDropTable(table.Schema, table.TableName), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删除指定表（异步版）。</summary>
        public async Task DropTableAsync(string table, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropTable(schema, table), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 幂等删表（D370） ─────────────────────────

        /// <summary>删除实体映射的表；表不存在时<b>不报错</b>。</summary>
        public void DropTableIfExists<T>() where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP TABLE IF EXISTS");
            ExecuteDdl(BuildDropTableIfExists(table.Schema, table.TableName));
        }

        /// <summary>
        /// 删除指定表；表不存在时<b>不报错</b>。
        /// <para>
        /// SQL Server / PostgreSQL / MySQL / SQLite 是原生 <c>DROP TABLE IF EXISTS</c>；
        /// Oracle 21c 没有该写法（23c 才有），走匿名块捕获 <c>ORA-00942</c>，
        /// 其他错误码原样抛出。Oracle 返回的是多行 PL/SQL 块，<b>不能按分号切分</b>。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void DropTableIfExists(string table, string schema = null)
        {
            ExecuteDdl(BuildDropTableIfExists(schema, table));
        }

        /// <summary>删除实体映射的表（幂等，异步版）。</summary>
        public async Task DropTableIfExistsAsync<T>(CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP TABLE IF EXISTS");
            await ExecuteDdlAsync(BuildDropTableIfExists(table.Schema, table.TableName), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删除指定表（幂等，异步版）。</summary>
        public async Task DropTableIfExistsAsync(string table, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropTableIfExists(schema, table), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 加列 ─────────────────────────

        /// <summary>给实体映射的表加一列。</summary>
        public void AddColumn<T>(DdlColumn column) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD COLUMN");
            ExecuteAll(BuildAddColumn(table.Schema, table.TableName, column));
        }

        /// <summary>给指定表加一列。</summary>
        public void AddColumn(string table, DdlColumn column, string schema = null)
        {
            ExecuteAll(BuildAddColumn(schema, table, column));
        }

        /// <summary>给实体映射的表加一列（异步版）。</summary>
        public async Task AddColumnAsync<T>(DdlColumn column, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD COLUMN");
            await ExecuteAllAsync(BuildAddColumn(table.Schema, table.TableName, column), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表加一列（异步版）。</summary>
        public async Task AddColumnAsync(string table, DdlColumn column, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteAllAsync(BuildAddColumn(schema, table, column), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 删列 ─────────────────────────

        /// <summary>删除实体表的一列。</summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="cascade">
        /// 是否连带删除依赖对象（D386）：<b>只有 PostgreSQL（CASCADE）与 Oracle（CASCADE CONSTRAINTS）兑现</b>；
        /// 其余三家给 true → 构建期抛。false 时 SQL Server / SQLite 仍可能因索引依赖而报错（引擎行为）。
        /// </param>
        public void DropColumn<T>(string column, bool cascade = false) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP COLUMN");
            ExecuteDdl(BuildDropColumn(table.Schema, table.TableName, column, cascade));
        }

        /// <summary>删除指定表的一列。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        public void DropColumn(string table, string column, string schema = null)
        {
            ExecuteDdl(BuildDropColumn(schema, table, column, false));
        }

        /// <summary>删除指定表的一列，可要求连带删除依赖对象（D386）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="cascade">是否连带删除依赖对象（PostgreSQL / Oracle）。</param>
        /// <param name="schema">schema（可空）。</param>
        public void DropColumn(string table, string column, bool cascade, string schema = null)
        {
            ExecuteDdl(BuildDropColumn(schema, table, column, cascade));
        }

        /// <summary>删除实体表的一列（异步版）。</summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task DropColumnAsync<T>(string column, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            return DropColumnAsync<T>(column, false, cancellationToken);
        }

        /// <summary>删除实体表的一列，可要求连带删除依赖对象（异步版，D386）。</summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="cascade">是否连带删除依赖对象（PostgreSQL / Oracle）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropColumnAsync<T>(string column, bool cascade, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP COLUMN");
            await ExecuteDdlAsync(BuildDropColumn(table.Schema, table.TableName, column, cascade), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删除指定表的一列（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task DropColumnAsync(string table, string column, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            return DropColumnAsync(table, column, false, schema, cancellationToken);
        }

        /// <summary>删除指定表的一列，可要求连带删除依赖对象（异步版，D386）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="cascade">是否连带删除依赖对象（PostgreSQL / Oracle）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropColumnAsync(string table, string column, bool cascade, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropColumn(schema, table, column, cascade), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 表结构变更（D386） ─────────────────────────

        /// <summary>
        /// 建表并灌数据（CTAS）。<paramref name="selectSql"/> 是<b>单条 SELECT 原文</b>。
        /// <para>
        /// 四家用 <c>CREATE TABLE … AS SELECT</c>；<b>SQL Server 走 <c>SELECT … INTO</c></b>，
        /// 本库把 SELECT 包成派生表 —— 因此 SELECT 不能以 <c>WITH</c> 开头、派生表里不能带裸
        /// <c>ORDER BY</c>、列名不能重复。
        /// </para>
        /// <para>
        /// <b>结构推断是引擎的事</b>（真库实测）：PG 不复制 NOT NULL / 默认值；MySQL 两者都复制；
        /// Oracle 复制 NOT NULL；SQL Server 复制 NOT NULL 与 IDENTITY；SQLite 两者都不复制。
        /// 索引五家都不复制。要连结构一起复制请用 <see cref="CreateTableLike"/>（只有 PG / MySQL）。
        /// </para>
        /// </summary>
        /// <param name="table">新表名（裸名）。</param>
        /// <param name="selectSql">单条 SELECT 原文（结尾分号会被去掉）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="ifNotExists">表已存在时不报错（PG / MySQL / SQLite；Oracle / SQL Server 抛）。</param>
        public void CreateTableAs(string table, string selectSql, string schema = null, bool ifNotExists = false)
        {
            ExecuteDdl(BuildCreateTableAs(schema, table, selectSql, ifNotExists));
        }

        /// <summary>建表并灌数据（异步版）。</summary>
        /// <param name="table">新表名（裸名）。</param>
        /// <param name="selectSql">单条 SELECT 原文。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="ifNotExists">表已存在时不报错。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task CreateTableAsAsync(string table, string selectSql, string schema = null, bool ifNotExists = false, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildCreateTableAs(schema, table, selectSql, ifNotExists), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 按已有表复制<b>完整结构</b>。<b>只有 PostgreSQL 与 MySQL 兑现</b>，其余三家抛。
        /// <para>
        /// 差异（真库实测）：PG 的 <c>LIKE … INCLUDING ALL</c> 复制列 / NOT NULL / 默认值 / 约束 /
        /// 索引 / 注释，但<b>索引与主键会改名</b>（<c>ix_src_v</c> → <c>t_v_idx</c>）；
        /// MySQL 的 <c>LIKE</c> 复制列 / 默认值 / 索引（<b>保留原名</b>）。<b>两家都不复制外键</b>。
        /// </para>
        /// </summary>
        /// <param name="table">新表名（裸名）。</param>
        /// <param name="sourceTable">源表名（裸名）。</param>
        /// <param name="schema">新表 schema（可空）。</param>
        /// <param name="sourceSchema">源表 schema（可空）。</param>
        public void CreateTableLike(string table, string sourceTable, string schema = null, string sourceSchema = null)
        {
            ExecuteDdl(BuildCreateTableLike(schema, table, sourceSchema, sourceTable));
        }

        /// <summary>按已有表复制完整结构（异步版）。</summary>
        /// <param name="table">新表名（裸名）。</param>
        /// <param name="sourceTable">源表名（裸名）。</param>
        /// <param name="schema">新表 schema（可空）。</param>
        /// <param name="sourceSchema">源表 schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task CreateTableLikeAsync(string table, string sourceTable, string schema = null, string sourceSchema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildCreateTableLike(schema, table, sourceSchema, sourceTable), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 给已有列<b>事后加自增</b>。<b>只有 PostgreSQL 兑现</b>（列必须已经 NOT NULL）。
        /// <para>
        /// 其余四家的准确原因：Oracle 报 <c>ORA-30673</c>（不能给已有列加标识）；
        /// MySQL 必须重述完整列定义且列须已是键；SQL Server / SQLite 没有该语法。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="seed">起始值；null = 方言默认。</param>
        /// <param name="increment">步长；null = 方言默认。</param>
        /// <param name="schema">schema（可空）。</param>
        public void AddIdentity(string table, string column, long? seed = null, long? increment = null, string schema = null)
        {
            ExecuteDdl(BuildAddIdentity(schema, table, column, seed, increment));
        }

        /// <summary>给已有列加自增（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="seed">起始值；null = 方言默认。</param>
        /// <param name="increment">步长；null = 方言默认。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task AddIdentityAsync(string table, string column, long? seed = null, long? increment = null, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildAddIdentity(schema, table, column, seed, increment), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 去掉已有列的自增属性。<b>只有 PostgreSQL 与 Oracle 兑现</b>；MySQL / SQL Server / SQLite 抛。
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        public void DropIdentity(string table, string column, string schema = null)
        {
            ExecuteDdl(BuildDropIdentity(schema, table, column));
        }

        /// <summary>去掉已有列的自增属性（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropIdentityAsync(string table, string column, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropIdentity(schema, table, column), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 把列标记为未使用（<b>Oracle 专用</b>，D386）：<c>ALTER TABLE … SET UNUSED (c)</c>。
        /// <para>
        /// 列立即从可见定义消失（再 INSERT 它报 ORA-00904），数据仍占空间直到
        /// <c>DROP UNUSED COLUMNS</c>；不能是表上最后一列（<c>ORA-12983</c>）。其余四家抛。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        public void SetColumnUnused(string table, string column, string schema = null)
        {
            ExecuteDdl(BuildSetColumnUnused(schema, table, column));
        }

        /// <summary>把列标记为未使用（异步版，Oracle 专用）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task SetColumnUnusedAsync(string table, string column, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildSetColumnUnused(schema, table, column), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 改列 ─────────────────────────

        /// <summary>
        /// 修改实体表的列定义（类型 / 可空 / 默认值）。<b>不支持改注释</b>（给注释会构建期抛）。
        /// </summary>
        public void AlterColumn<T>(DdlColumn column) where T : class
        {
            TableInfo table = GetEntityTable<T>("ALTER COLUMN");
            ExecuteAll(BuildAlterColumn(table.Schema, table.TableName, column));
        }

        /// <summary>修改指定表的列定义（类型 / 可空 / 默认值）。</summary>
        public void AlterColumn(string table, DdlColumn column, string schema = null)
        {
            ExecuteAll(BuildAlterColumn(schema, table, column));
        }

        /// <summary>修改实体表的列定义（异步版）。</summary>
        public async Task AlterColumnAsync<T>(DdlColumn column, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("ALTER COLUMN");
            await ExecuteAllAsync(BuildAlterColumn(table.Schema, table.TableName, column), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>修改指定表的列定义（异步版）。</summary>
        public async Task AlterColumnAsync(string table, DdlColumn column, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteAllAsync(BuildAlterColumn(schema, table, column), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 建索引 ─────────────────────────

        /// <summary>给实体映射的表建索引。</summary>
        public void CreateIndex<T>(DdlIndex index) where T : class
        {
            TableInfo table = GetEntityTable<T>("CREATE INDEX");
            ExecuteDdl(BuildCreateIndex(table.Schema, table.TableName, index));
        }

        /// <summary>给指定表建索引。</summary>
        public void CreateIndex(string table, DdlIndex index, string schema = null)
        {
            ExecuteDdl(BuildCreateIndex(schema, table, index));
        }

        /// <summary>给实体映射的表建索引（异步版）。</summary>
        public async Task CreateIndexAsync<T>(DdlIndex index, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("CREATE INDEX");
            await ExecuteDdlAsync(BuildCreateIndex(table.Schema, table.TableName, index), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表建索引（异步版）。</summary>
        public async Task CreateIndexAsync(string table, DdlIndex index, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildCreateIndex(schema, table, index), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────── 幂等建索引（D370） ─────────────────────

        /// <summary>给实体表建索引；索引已存在时<b>不报错、不改定义</b>。</summary>
        public void CreateIndexIfNotExists<T>(DdlIndex index) where T : class
        {
            TableInfo table = GetEntityTable<T>("CREATE INDEX IF NOT EXISTS");
            ExecuteDdl(BuildCreateIndexIfNotExists(table.Schema, table.TableName, index));
        }

        /// <summary>
        /// 给指定表建索引；索引已存在时<b>不报错、不改定义</b>。
        /// <para>
        /// <b>MySQL 构建期否决</b>：它既没有 <c>CREATE INDEX IF NOT EXISTS</c>，也没有匿名块。
        /// 请改用 <c>db.Schema.IndexExists</c> 先判再建（两步之间没有并发保护，
        /// 但 MySQL 本身也给不出原子写法）。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="index">索引定义。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void CreateIndexIfNotExists(string table, DdlIndex index, string schema = null)
        {
            ExecuteDdl(BuildCreateIndexIfNotExists(schema, table, index));
        }

        /// <summary>给实体表建索引（幂等，异步版）。</summary>
        public async Task CreateIndexIfNotExistsAsync<T>(DdlIndex index, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("CREATE INDEX IF NOT EXISTS");
            await ExecuteDdlAsync(BuildCreateIndexIfNotExists(table.Schema, table.TableName, index), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表建索引（幂等，异步版）。</summary>
        public async Task CreateIndexIfNotExistsAsync(string table, DdlIndex index, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildCreateIndexIfNotExists(schema, table, index), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 删索引 ─────────────────────────

        /// <summary>删除实体表的索引。</summary>
        public void DropIndex<T>(string indexName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP INDEX");
            ExecuteDdl(BuildDropIndex(table.Schema, table.TableName, indexName, false));
        }

        /// <summary>删除指定表的索引（表名是必需参数：SQL Server / MySQL 的语法要求它）。</summary>
        public void DropIndex(string table, string indexName, string schema = null)
        {
            ExecuteDdl(BuildDropIndex(schema, table, indexName, false));
        }

        /// <summary>删除实体表的索引（异步版）。</summary>
        public async Task DropIndexAsync<T>(string indexName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP INDEX");
            await ExecuteDdlAsync(BuildDropIndex(table.Schema, table.TableName, indexName, false), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删除指定表的索引（异步版）。</summary>
        public async Task DropIndexAsync(string table, string indexName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropIndex(schema, table, indexName, false), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 幂等删索引（D380） ─────────────────────────

        /// <summary>
        /// 删除实体表的索引（幂等：索引不存在时不报错）。
        /// <para>
        /// <b>MySQL 会抛</b>：它没有 <c>DROP INDEX IF EXISTS</c>，也没有匿名块。
        /// 请改用 <c>db.Schema.IndexExists</c> 先判再删。
        /// </para>
        /// </summary>
        /// <param name="indexName">索引名（必填）。</param>
        public void DropIndexIfExists<T>(string indexName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP INDEX IF EXISTS");
            ExecuteDdl(BuildDropIndex(table.Schema, table.TableName, indexName, true));
        }

        /// <summary>删除指定表的索引（幂等：索引不存在时不报错；MySQL 抛出）。</summary>
        /// <param name="table">表名。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="schema">schema（可空）。</param>
        public void DropIndexIfExists(string table, string indexName, string schema = null)
        {
            ExecuteDdl(BuildDropIndex(schema, table, indexName, true));
        }

        /// <summary>删除实体表的索引（幂等，异步版）。</summary>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropIndexIfExistsAsync<T>(string indexName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP INDEX IF EXISTS");
            await ExecuteDdlAsync(BuildDropIndex(table.Schema, table.TableName, indexName, true), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删除指定表的索引（幂等，异步版）。</summary>
        /// <param name="table">表名。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropIndexIfExistsAsync(string table, string indexName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropIndex(schema, table, indexName, true), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        /// <summary>
        /// 给实体映射的表事后加主键，列取实体上标了 <c>[Column(IsPrimary = true)]</c> 的那些。
        /// <para>
        /// <b>不预检前置条件</b>：五家都要求目标列已是 NOT NULL、且表上还没有主键 ——
        /// 预检要读目录与行数，且与执行之间仍有窗口，本库交给数据库报错。
        /// </para>
        /// </summary>
        /// <param name="constraintName">约束名；<c>null</c> → <c>PK_&lt;表名&gt;</c>。</param>
        public void AddPrimaryKey<T>(string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD PRIMARY KEY");
            ExecuteDdl(BuildAddPrimaryKey(
                table.Schema, table.TableName, PrimaryKeyColumnsOf(table), constraintName));
        }

        /// <summary>给指定表事后加主键。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="columns">主键列（至少一列，按给定顺序）。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>PK_&lt;表名&gt;</c>。MySQL 的 symbol 不兑现。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void AddPrimaryKey(string table, IList<string> columns, string constraintName = null, string schema = null)
        {
            ExecuteDdl(BuildAddPrimaryKey(schema, table, columns, constraintName));
        }

        /// <summary>给实体映射的表事后加主键（异步版）。</summary>
        public async Task AddPrimaryKeyAsync<T>(string constraintName = null, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD PRIMARY KEY");
            await ExecuteDdlAsync(
                BuildAddPrimaryKey(table.Schema, table.TableName, PrimaryKeyColumnsOf(table), constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表事后加主键（异步版）。</summary>
        public async Task AddPrimaryKeyAsync(string table, IList<string> columns, string constraintName = null, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildAddPrimaryKey(schema, table, columns, constraintName), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 删实体映射的表的主键。
        /// <para>
        /// <b>名字要对得上</b>：SQL Server / PostgreSQL / Oracle 按名删，<c>null</c> → <c>PK_&lt;表名&gt;</c>
        /// （本库建表的自动命名）。表不是本库建的、约束名不是这个，就会报「约束不存在」——
        /// 那种情况请显式传名字，或先用 <c>db.Schema</c> 读出来。
        /// </para>
        /// </summary>
        /// <param name="constraintName">约束名；<c>null</c> → <c>PK_&lt;表名&gt;</c>。MySQL 忽略此参数。</param>
        public void DropPrimaryKey<T>(string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP PRIMARY KEY");
            ExecuteDdl(BuildDropPrimaryKey(table.Schema, table.TableName, constraintName));
        }

        /// <summary>删指定表的主键。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>PK_&lt;表名&gt;</c>。<b>MySQL 忽略此参数</b>（语法是 <c>DROP PRIMARY KEY</c>）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void DropPrimaryKey(string table, string constraintName = null, string schema = null)
        {
            ExecuteDdl(BuildDropPrimaryKey(schema, table, constraintName));
        }

        /// <summary>删实体映射的表的主键（异步版）。</summary>
        public async Task DropPrimaryKeyAsync<T>(string constraintName = null, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP PRIMARY KEY");
            await ExecuteDdlAsync(
                BuildDropPrimaryKey(table.Schema, table.TableName, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删指定表的主键（异步版）。</summary>
        public async Task DropPrimaryKeyAsync(string table, string constraintName = null, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildDropPrimaryKey(schema, table, constraintName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────── 事后增删唯一约束（D373） ─────────────────

        /// <summary>给实体映射的表事后加唯一约束。</summary>
        /// <param name="columns">约束列（至少一列，按给定顺序）。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>UQ_&lt;表名&gt;_&lt;首列&gt;</c>。MySQL 兑现此名。</param>
        public void AddUniqueConstraint<T>(IList<string> columns, string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD UNIQUE");
            ExecuteDdl(BuildAddUniqueConstraint(table.Schema, table.TableName, columns, constraintName));
        }

        /// <summary>
        /// 给指定表事后加唯一约束。
        /// <para>
        /// <b>不预检数据</b>：表里已有重复值时由数据库拒绝（建唯一索引失败）。预检要扫全表，
        /// 且与执行之间仍有窗口 —— 本库交给数据库报错。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="columns">约束列（至少一列，按给定顺序）。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>UQ_&lt;表名&gt;_&lt;首列&gt;</c>。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void AddUniqueConstraint(string table, IList<string> columns, string constraintName = null, string schema = null)
        {
            ExecuteDdl(BuildAddUniqueConstraint(schema, table, columns, constraintName));
        }

        /// <summary>给实体映射的表事后加唯一约束（异步版）。</summary>
        public async Task AddUniqueConstraintAsync<T>(IList<string> columns, string constraintName = null, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD UNIQUE");
            await ExecuteDdlAsync(
                BuildAddUniqueConstraint(table.Schema, table.TableName, columns, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表事后加唯一约束（异步版）。</summary>
        public async Task AddUniqueConstraintAsync(string table, IList<string> columns, string constraintName = null, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildAddUniqueConstraint(schema, table, columns, constraintName), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删实体映射的表上的唯一约束（<b>必须给名字</b>）。</summary>
        /// <param name="constraintName">约束名（无默认可推断：默认名依赖列，删时无法复现）。</param>
        public void DropUniqueConstraint<T>(string constraintName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP UNIQUE");
            ExecuteDdl(BuildDropUniqueConstraint(table.Schema, table.TableName, constraintName));
        }

        /// <summary>
        /// 删指定表上的唯一约束（<b>必须给名字</b>）。
        /// <para>SQL Server / PostgreSQL / Oracle 走 <c>DROP CONSTRAINT</c>；MySQL 走 <c>DROP INDEX</c>。</para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名（默认名 <c>UQ_表_首列</c> 删时无法复现，必须显式给）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void DropUniqueConstraint(string table, string constraintName, string schema = null)
        {
            ExecuteDdl(BuildDropUniqueConstraint(schema, table, constraintName));
        }

        /// <summary>删实体映射的表上的唯一约束（异步版）。</summary>
        public async Task DropUniqueConstraintAsync<T>(string constraintName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP UNIQUE");
            await ExecuteDdlAsync(
                BuildDropUniqueConstraint(table.Schema, table.TableName, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删指定表上的唯一约束（异步版）。</summary>
        public async Task DropUniqueConstraintAsync(string table, string constraintName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildDropUniqueConstraint(schema, table, constraintName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────── 事后增删外键（D373） ─────────────────

        /// <summary>给实体映射的表事后加外键。</summary>
        /// <param name="foreignKey">外键定义（名字 / 列 / 被引用表与列 / ON DELETE）。</param>
        public void AddForeignKey<T>(DdlForeignKey foreignKey) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD FOREIGN KEY");
            ExecuteDdl(BuildAddForeignKey(table.Schema, table.TableName, foreignKey));
        }

        /// <summary>
        /// 给指定表事后加外键。
        /// <para>
        /// <b>不预检孤儿行与被引用列的唯一性</b>：已有孤儿行会被拒（ORA-02298 / PG 23503），
        /// MySQL 还要求被引用列上有索引（否则 <c>errno 150</c>）。都是数据库的判据。
        /// </para>
        /// <para>
        /// <b>被引用表的 schema 取 <see cref="DdlForeignKey.ReferencedSchema"/></b>，
        /// 与本表的 schema 无关 —— 跨 schema 外键合法。
        /// </para>
        /// </summary>
        /// <param name="table">本表表名（裸名）。</param>
        /// <param name="foreignKey">外键定义。</param>
        /// <param name="schema">本表 schema / 库名，可为 null。</param>
        public void AddForeignKey(string table, DdlForeignKey foreignKey, string schema = null)
        {
            ExecuteDdl(BuildAddForeignKey(schema, table, foreignKey));
        }

        /// <summary>给实体映射的表事后加外键（异步版）。</summary>
        public async Task AddForeignKeyAsync<T>(DdlForeignKey foreignKey, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD FOREIGN KEY");
            await ExecuteDdlAsync(BuildAddForeignKey(table.Schema, table.TableName, foreignKey), cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>给指定表事后加外键（异步版）。</summary>
        public async Task AddForeignKeyAsync(string table, DdlForeignKey foreignKey, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildAddForeignKey(schema, table, foreignKey), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删实体映射的表上的外键（<b>必须给名字</b>；删的是子表这一侧）。</summary>
        public void DropForeignKey<T>(string constraintName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP FOREIGN KEY");
            ExecuteDdl(BuildDropForeignKey(table.Schema, table.TableName, constraintName));
        }

        /// <summary>
        /// 删指定表上的外键（<b>必须给名字</b>）。
        /// <para>SQL Server / PostgreSQL / Oracle 走 <c>DROP CONSTRAINT</c>；MySQL 走 <c>DROP FOREIGN KEY</c>。</para>
        /// </summary>
        /// <param name="table">子表表名（裸名）——对父表执行会报「约束不存在」。</param>
        /// <param name="constraintName">约束名（必须显式给）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void DropForeignKey(string table, string constraintName, string schema = null)
        {
            ExecuteDdl(BuildDropForeignKey(schema, table, constraintName));
        }

        /// <summary>删实体映射的表上的外键（异步版）。</summary>
        public async Task DropForeignKeyAsync<T>(string constraintName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP FOREIGN KEY");
            await ExecuteDdlAsync(
                BuildDropForeignKey(table.Schema, table.TableName, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删指定表上的外键（异步版）。</summary>
        public async Task DropForeignKeyAsync(string table, string constraintName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildDropForeignKey(schema, table, constraintName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────── 事后增删检查约束（D373） ─────────────────

        /// <summary>给实体映射的表事后加表级检查约束。</summary>
        /// <param name="checkExpression">表达式（<b>不含外层 <c>CHECK (…)</c></b>），原样进 SQL。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>CK_&lt;表名&gt;</c>。多条 CHECK 必须显式命名。</param>
        public void AddCheckConstraint<T>(string checkExpression, string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD CHECK");
            ExecuteDdl(BuildAddCheckConstraint(table.Schema, table.TableName, checkExpression, constraintName));
        }

        /// <summary>
        /// 给指定表事后加表级检查约束。
        /// <para>
        /// <b>表达式原样进 SQL</b>：本库不解析、不改写、不加引号（与 <c>DdlColumn.Check</c> 同口径）。
        /// 列名必须与建表时一致 —— Oracle 用引用符建的表写成未引用形态会 ORA-00904。
        /// </para>
        /// <para>
        /// <b>MySQL 8.0.16 以下不强制</b>：语句成功但约束不生效（5.7 完全静默忽略）。
        /// 本库照渲染，正确性取决于服务器版本。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="checkExpression">表达式（不含外层 <c>CHECK (…)</c>）。</param>
        /// <param name="constraintName">约束名；<c>null</c> → <c>CK_&lt;表名&gt;</c>。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void AddCheckConstraint(string table, string checkExpression, string constraintName = null, string schema = null)
        {
            ExecuteDdl(BuildAddCheckConstraint(schema, table, checkExpression, constraintName));
        }

        /// <summary>给实体映射的表事后加检查约束（异步版）。</summary>
        public async Task AddCheckConstraintAsync<T>(string checkExpression, string constraintName = null, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("ADD CHECK");
            await ExecuteDdlAsync(
                BuildAddCheckConstraint(table.Schema, table.TableName, checkExpression, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表事后加检查约束（异步版）。</summary>
        public async Task AddCheckConstraintAsync(string table, string checkExpression, string constraintName = null, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildAddCheckConstraint(schema, table, checkExpression, constraintName), cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>删实体映射的表上的检查约束（<b>必须给名字</b>）。</summary>
        public void DropCheckConstraint<T>(string constraintName) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP CHECK");
            ExecuteDdl(BuildDropCheckConstraint(table.Schema, table.TableName, constraintName));
        }

        /// <summary>
        /// 删指定表上的检查约束（<b>必须给名字</b>）。
        /// <para>SQL Server / PostgreSQL / Oracle 走 <c>DROP CONSTRAINT</c>；MySQL 走 <c>DROP CHECK</c>（8.0.16+）。</para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名（必须显式给）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void DropCheckConstraint(string table, string constraintName, string schema = null)
        {
            ExecuteDdl(BuildDropCheckConstraint(schema, table, constraintName));
        }

        /// <summary>删实体映射的表上的检查约束（异步版）。</summary>
        public async Task DropCheckConstraintAsync<T>(string constraintName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP CHECK");
            await ExecuteDdlAsync(
                BuildDropCheckConstraint(table.Schema, table.TableName, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删指定表上的检查约束（异步版）。</summary>
        public async Task DropCheckConstraintAsync(string table, string constraintName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildDropCheckConstraint(schema, table, constraintName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 约束改名（D375） ─────────────────────────

        /// <summary>
        /// 给实体映射的表上的约束改名（主键 / 唯一 / 外键 / 检查）。
        /// </summary>
        /// <param name="constraintName">现有约束名（必填；可用 <c>db.Schema.ReadDefinitions</c> 读出）。</param>
        /// <param name="newName">新约束名（裸名，不能带 schema）。</param>
        public void RenameConstraint<T>(string constraintName, string newName) where T : class
        {
            TableInfo table = GetEntityTable<T>("RENAME CONSTRAINT");
            ExecuteDdl(BuildRenameConstraint(table.Schema, table.TableName, constraintName, newName));
        }

        /// <summary>给指定表上的约束改名（主键 / 唯一 / 外键 / 检查）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">现有约束名（必填）。</param>
        /// <param name="newName">新约束名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        public void RenameConstraint(string table, string constraintName, string newName, string schema = null)
        {
            ExecuteDdl(BuildRenameConstraint(schema, table, constraintName, newName));
        }

        /// <summary>给实体映射的表上的约束改名（异步版）。</summary>
        /// <param name="constraintName">现有约束名（必填）。</param>
        /// <param name="newName">新约束名（裸名）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task RenameConstraintAsync<T>(string constraintName, string newName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("RENAME CONSTRAINT");
            await ExecuteDdlAsync(
                BuildRenameConstraint(table.Schema, table.TableName, constraintName, newName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表上的约束改名（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">现有约束名（必填）。</param>
        /// <param name="newName">新约束名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task RenameConstraintAsync(string table, string constraintName, string newName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildRenameConstraint(schema, table, constraintName, newName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 索引改名（D376） ─────────────────────────

        /// <summary>
        /// 给实体映射的表上的索引改名。<b>只改名字</b>，不动键列 / 谓词 / 覆盖列。
        /// </summary>
        /// <param name="indexName">现有索引名（必填；可用 <c>db.Schema.ReadDefinitions</c> 读出）。</param>
        /// <param name="newName">新索引名（裸名，不能带 schema）。</param>
        public void RenameIndex<T>(string indexName, string newName) where T : class
        {
            TableInfo table = GetEntityTable<T>("RENAME INDEX");
            ExecuteDdl(BuildRenameIndex(table.Schema, table.TableName, indexName, newName));
        }

        /// <summary>
        /// 给指定表上的索引改名。
        /// <para>
        /// PostgreSQL / Oracle 的索引是 schema 级对象，<paramref name="table"/> 只为定位 schema；
        /// SQL Server / MySQL 的索引挂在表上，表名是语句的必要部分。同一签名两边都够用。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">现有索引名（必填）。</param>
        /// <param name="newName">新索引名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        public void RenameIndex(string table, string indexName, string newName, string schema = null)
        {
            ExecuteDdl(BuildRenameIndex(schema, table, indexName, newName));
        }

        /// <summary>给实体映射的表上的索引改名（异步版）。</summary>
        /// <param name="indexName">现有索引名（必填）。</param>
        /// <param name="newName">新索引名（裸名）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task RenameIndexAsync<T>(string indexName, string newName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("RENAME INDEX");
            await ExecuteDdlAsync(
                BuildRenameIndex(table.Schema, table.TableName, indexName, newName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表上的索引改名（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">现有索引名（必填）。</param>
        /// <param name="newName">新索引名（裸名）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task RenameIndexAsync(string table, string indexName, string newName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildRenameIndex(schema, table, indexName, newName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 改 / 删默认值（D379） ─────────────────────────

        /// <summary>
        /// 给实体表的某列设置（或改）默认值。<b>只动默认值</b>，不改类型 / 可空 / 已有数据。
        /// <para>
        /// 这条<b>不能</b>用 <see cref="AlterColumn{T}"/> 代替：SQL Server 的 <c>ALTER COLUMN</c>
        /// 根本不接受 DEFAULT（默认值挂在独立约束上），而其余三家要写全列定义才不丢属性。
        /// </para>
        /// </summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="defaultSql">默认值表达式（原样进 SQL，如 <c>0</c> / <c>'x'</c> / <c>getdate()</c>）。</param>
        /// <param name="constraintName">
        /// 默认值约束名。<b>只有 SQL Server 有这个概念</b>（未给 → <c>DF_&lt;表&gt;_&lt;列&gt;</c>）；
        /// 其余四家给了就抛 —— 它们的默认值不是可命名对象。
        /// </param>
        public void SetColumnDefault<T>(string column, string defaultSql, string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET COLUMN DEFAULT");
            ExecuteDdl(BuildSetColumnDefault(table.Schema, table.TableName, column, defaultSql, constraintName));
        }

        /// <summary>
        /// 给指定表的某列设置（或改）默认值。
        /// <para>
        /// <b>SQL Server 上「改」要分两步</b>：它一列只能有一个默认约束，已有默认值时
        /// <c>ADD CONSTRAINT</c> 会报错而不是替换 —— 先 <c>DropColumnDefault</c>。
        /// 其余三家是一条 <c>SET DEFAULT</c>，直接覆盖。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="defaultSql">默认值表达式（原样进 SQL）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        /// <param name="schema">schema（可空）。</param>
        public void SetColumnDefault(string table, string column, string defaultSql, string constraintName = null, string schema = null)
        {
            ExecuteDdl(BuildSetColumnDefault(schema, table, column, defaultSql, constraintName));
        }

        /// <summary>给实体表的某列设置（或改）默认值（异步版）。</summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="defaultSql">默认值表达式（原样进 SQL）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task SetColumnDefaultAsync<T>(string column, string defaultSql, string constraintName = null, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET COLUMN DEFAULT");
            await ExecuteDdlAsync(
                BuildSetColumnDefault(table.Schema, table.TableName, column, defaultSql, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>给指定表的某列设置（或改）默认值（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="defaultSql">默认值表达式（原样进 SQL）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task SetColumnDefaultAsync(string table, string column, string defaultSql, string constraintName = null, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildSetColumnDefault(schema, table, column, defaultSql, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 删掉实体表某列的默认值。<b>只删默认值</b>，不动类型 / 可空 / 数据。
        /// <para>
        /// SQL Server 按<b>约束名</b>删：默认名 <c>DF_&lt;表&gt;_&lt;列&gt;</c> 只覆盖「本库
        /// <c>SetColumnDefault</c> 建出来的」那些；建表 / 加列时内联写的默认值由库自动命名
        /// （<c>DF__t__c__1A2B3C</c>），要从 <c>DdlColumn.DefaultConstraintName</c> 读出来显式传。
        /// </para>
        /// </summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        public void DropColumnDefault<T>(string column, string constraintName = null) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP COLUMN DEFAULT");
            ExecuteDdl(BuildDropColumnDefault(table.Schema, table.TableName, column, constraintName));
        }

        /// <summary>删掉指定表某列的默认值。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        /// <param name="schema">schema（可空）。</param>
        public void DropColumnDefault(string table, string column, string constraintName = null, string schema = null)
        {
            ExecuteDdl(BuildDropColumnDefault(schema, table, column, constraintName));
        }

        /// <summary>删掉实体表某列的默认值（异步版）。</summary>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropColumnDefaultAsync<T>(string column, string constraintName = null, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("DROP COLUMN DEFAULT");
            await ExecuteDdlAsync(
                BuildDropColumnDefault(table.Schema, table.TableName, column, constraintName),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删掉指定表某列的默认值（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="constraintName">约束名（只有 SQL Server 用），可为 null。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropColumnDefaultAsync(string table, string column, string constraintName = null, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildDropColumnDefault(schema, table, column, constraintName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 表改名（D369） ─────────────────────────

        /// <summary>把实体映射的表改名。</summary>
        /// <param name="newName">新的表名（裸名，不能带 schema）。</param>
        public void RenameTable<T>(string newName) where T : class
        {
            TableInfo table = GetEntityTable<T>("RENAME TABLE");
            ExecuteDdl(BuildRenameTable(table.Schema, table.TableName, newName));
        }

        /// <summary>把指定表改名。</summary>
        /// <param name="table">原表名（裸名）。</param>
        /// <param name="newName">新表名（裸名，<b>不能带 schema</b> —— 改名不迁 schema）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void RenameTable(string table, string newName, string schema = null)
        {
            ExecuteDdl(BuildRenameTable(schema, table, newName));
        }

        /// <summary>把实体映射的表改名（异步版）。</summary>
        public async Task RenameTableAsync<T>(string newName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("RENAME TABLE");
            await ExecuteDdlAsync(BuildRenameTable(table.Schema, table.TableName, newName), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>把指定表改名（异步版）。</summary>
        public async Task RenameTableAsync(string table, string newName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildRenameTable(schema, table, newName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 表迁 schema（D391） ─────────────────────────

        /// <summary>
        /// 把实体映射的表移到另一个 schema。
        /// <para>
        /// <b>Oracle / SQLite 构建期抛 <c>DDL.SCHEMA</c></b>；SS / PG / MySQL 各用原生语法，
        /// 数据 / 索引 / 约束保留、指向它的外键自动改指新 schema（真库实测）。
        /// 源与目标同名在构建期被拒（统一各家的不同表现）。
        /// </para>
        /// <para>
        /// <b>源 schema 取实体 <c>[Table(Schema = …)]</c> 声明</b>；迁完之后本库不修改实体映射，
        /// 想再迁回或继续走该实体读写，需用字符串重载指明当前实际 schema（或更新模型）。
        /// </para>
        /// </summary>
        /// <param name="newSchema">目标 schema（裸名，不能带 <c>.</c>）。</param>
        public void SetTableSchema<T>(string newSchema) where T : class
        {
            TableInfo table = GetEntityTable<T>("表迁 schema");
            ExecuteDdl(BuildSetTableSchema(table.Schema, table.TableName, newSchema));
        }

        /// <summary>
        /// 把指定表移到另一个 schema。
        /// <para>
        /// <b>目标 schema 必须已存在</b>（本库不替调用方创建）；目标表已存在、源表不存在、
        /// 目标 schema 不存在都是数据库运行期报错，不静默跳过。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="newSchema">目标 schema（裸名，不能带 <c>.</c>）。</param>
        /// <param name="schema">源 schema，可为 null。</param>
        public void SetTableSchema(string table, string newSchema, string schema = null)
        {
            ExecuteDdl(BuildSetTableSchema(schema, table, newSchema));
        }

        /// <summary>把实体映射的表移到另一个 schema（异步版）。</summary>
        /// <param name="newSchema">目标 schema（裸名）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task SetTableSchemaAsync<T>(string newSchema, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("表迁 schema");
            await ExecuteDdlAsync(BuildSetTableSchema(table.Schema, table.TableName, newSchema), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>把指定表移到另一个 schema（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="newSchema">目标 schema（裸名）。</param>
        /// <param name="schema">源 schema，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task SetTableSchemaAsync(string table, string newSchema, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildSetTableSchema(schema, table, newSchema), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 列改名（D369） ─────────────────────────

        /// <summary>把实体映射的表里的一列改名。</summary>
        public void RenameColumn<T>(string column, string newName) where T : class
        {
            TableInfo table = GetEntityTable<T>("RENAME COLUMN");
            ExecuteDdl(BuildRenameColumn(table.Schema, table.TableName, column, newName));
        }

        /// <summary>把指定表的一列改名。</summary>
        public void RenameColumn(string table, string column, string newName, string schema = null)
        {
            ExecuteDdl(BuildRenameColumn(schema, table, column, newName));
        }

        /// <summary>把实体映射的表里的一列改名（异步版）。</summary>
        public async Task RenameColumnAsync<T>(string column, string newName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("RENAME COLUMN");
            await ExecuteDdlAsync(BuildRenameColumn(table.Schema, table.TableName, column, newName), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>把指定表的一列改名（异步版）。</summary>
        public async Task RenameColumnAsync(string table, string column, string newName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildRenameColumn(schema, table, column, newName), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 表注释（D369） ─────────────────────────

        /// <summary>设置（或清除）实体映射的表的注释。</summary>
        /// <param name="comment">注释文本；<c>null</c> 表示清除。</param>
        public void SetTableComment<T>(string comment) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET TABLE COMMENT");
            ExecuteDdl(BuildSetTableComment(table.Schema, table.TableName, comment));
        }

        /// <summary>设置（或清除）指定表的注释。</summary>
        public void SetTableComment(string table, string comment, string schema = null)
        {
            ExecuteDdl(BuildSetTableComment(schema, table, comment));
        }

        /// <summary>设置（或清除）实体映射的表的注释（异步版）。</summary>
        public async Task SetTableCommentAsync<T>(string comment, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET TABLE COMMENT");
            await ExecuteDdlAsync(BuildSetTableComment(table.Schema, table.TableName, comment), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>设置（或清除）指定表的注释（异步版）。</summary>
        public async Task SetTableCommentAsync(string table, string comment, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildSetTableComment(schema, table, comment), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 列注释（D369） ─────────────────────────

        /// <summary>设置（或清除）实体表某列的注释。</summary>
        public void SetColumnComment<T>(string column, string comment) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET COLUMN COMMENT");
            ExecuteDdl(BuildSetColumnComment(table.Schema, table.TableName, column, comment));
        }

        /// <summary>设置（或清除）指定表某列的注释。</summary>
        public void SetColumnComment(string table, string column, string comment, string schema = null)
        {
            ExecuteDdl(BuildSetColumnComment(schema, table, column, comment));
        }

        /// <summary>设置（或清除）实体表某列的注释（异步版）。</summary>
        public async Task SetColumnCommentAsync<T>(string column, string comment, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET COLUMN COMMENT");
            await ExecuteDdlAsync(BuildSetColumnComment(table.Schema, table.TableName, column, comment), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>设置（或清除）指定表某列的注释（异步版）。</summary>
        public async Task SetColumnCommentAsync(string table, string column, string comment, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildSetColumnComment(schema, table, column, comment), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────── 索引重建与注释（D383） ─────────────────────

        /// <summary>重建实体表上的索引（按当前定义重写索引，不改键列 / 谓词 / 覆盖列）。</summary>
        /// <param name="indexName">索引名（必填）。</param>
        public void RebuildIndex<T>(string indexName) where T : class
        {
            TableInfo table = GetEntityTable<T>("REBUILD INDEX");
            ExecuteDdl(BuildRebuildIndex(table.Schema, table.TableName, indexName));
        }

        /// <summary>
        /// 重建指定表上的索引。
        /// <para>
        /// <b>MySQL 构建期抛 <c>DDL.INDEX</c></b>：它既没有 <c>REINDEX</c>，也没有
        /// <c>ALTER INDEX … REBUILD</c>（真库实测两者都是 1064）。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        public void RebuildIndex(string table, string indexName, string schema = null)
        {
            ExecuteDdl(BuildRebuildIndex(schema, table, indexName));
        }

        /// <summary>重建实体表上的索引（异步版）。</summary>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task RebuildIndexAsync<T>(string indexName, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("REBUILD INDEX");
            await ExecuteDdlAsync(BuildRebuildIndex(table.Schema, table.TableName, indexName), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>重建指定表上的索引（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="schema">schema / 库名，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task RebuildIndexAsync(string table, string indexName, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildRebuildIndex(schema, table, indexName), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>设置（或清除）实体表上某个索引的注释。</summary>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="comment">注释文本；null / 空 = 清除。</param>
        public void SetIndexComment<T>(string indexName, string comment) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET INDEX COMMENT");
            ExecuteDdl(BuildSetIndexComment(table.Schema, table.TableName, indexName, comment));
        }

        /// <summary>
        /// 设置（或清除）指定表上某个索引的注释。
        /// <para>
        /// <b>只有 PostgreSQL 与 SQL Server 兑现</b>；Oracle（<c>ORA-32594</c>）、
        /// MySQL（只能在建索引时写 <c>COMMENT</c>）、SQLite（无注释语法）
        /// 均<b>构建期抛 <c>DDL.INDEX</c></b>。
        /// </para>
        /// <para>
        /// <b>SQL Server 必须给 schema</b>：扩展属性靠 <c>schema.table</c> 定位，
        /// 本库不猜默认 schema（给 <c>null</c> 会抛 <c>DDL.COMMENT</c>）。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="comment">注释文本；null / 空 = 清除。</param>
        /// <param name="schema">schema / 库名，可为 null（SQL Server 上必填）。</param>
        public void SetIndexComment(string table, string indexName, string comment, string schema = null)
        {
            ExecuteDdl(BuildSetIndexComment(schema, table, indexName, comment));
        }

        /// <summary>设置（或清除）实体表上某个索引的注释（异步版）。</summary>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="comment">注释文本；null / 空 = 清除。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task SetIndexCommentAsync<T>(string indexName, string comment, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableInfo table = GetEntityTable<T>("SET INDEX COMMENT");
            await ExecuteDdlAsync(BuildSetIndexComment(table.Schema, table.TableName, indexName, comment), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>设置（或清除）指定表上某个索引的注释（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="comment">注释文本；null / 空 = 清除。</param>
        /// <param name="schema">schema / 库名，可为 null（SQL Server 上必填）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task SetIndexCommentAsync(string table, string indexName, string comment, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildSetIndexComment(schema, table, indexName, comment), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────── 序列（D384） ─────────────────────

        /// <summary>
        /// 建序列（SQL Server / PostgreSQL / Oracle）。
        /// <para>
        /// <b>MySQL 与 SQLite 构建期抛 <c>DDL.SEQUENCE</c></b>：它们没有序列对象，
        /// 自增是列属性，语义不同 —— 不降级（理由见 <see cref="DdlSequence"/>）。
        /// </para>
        /// </summary>
        /// <param name="sequence">序列定义（<c>Name</c> 必填）。</param>
        public void CreateSequence(DdlSequence sequence)
        {
            ExecuteDdl(BuildCreateSequence(sequence));
        }

        /// <summary>建序列（异步版）。</summary>
        /// <param name="sequence">序列定义。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task CreateSequenceAsync(DdlSequence sequence, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildCreateSequence(sequence), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 改序列：<c>RESTART</c> / <c>INCREMENT BY</c> / <c>CACHE</c>，至少给一项。
        /// <para>
        /// 每项各发一条语句（顺序规则各家不同）；<b>Oracle 的重启是
        /// <c>RESTART START WITH</c></b>，不是 <c>RESTART WITH</c>。
        /// </para>
        /// </summary>
        /// <param name="alter">改序列定义。</param>
        public void AlterSequence(DdlSequenceAlter alter)
        {
            ExecuteAll(BuildAlterSequence(alter));
        }

        /// <summary>改序列（异步版）。</summary>
        /// <param name="alter">改序列定义。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task AlterSequenceAsync(DdlSequenceAlter alter, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteAllAsync(BuildAlterSequence(alter), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>删序列。</summary>
        /// <param name="name">序列名（必填）。</param>
        /// <param name="schema">schema，可为 null。</param>
        public void DropSequence(string name, string schema = null)
        {
            ExecuteDdl(BuildDropSequence(schema, name));
        }

        /// <summary>删序列（异步版）。</summary>
        /// <param name="name">序列名（必填）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropSequenceAsync(string name, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropSequence(schema, name), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 取序列的下一个值（<c>NEXTVAL</c> / <c>NEXT VALUE FOR</c>）。
        /// <para>
        /// <b>它会推进序列</b>（每调一次少一个号），所以按写发送、走主连接；
        /// 读回空结果（不该发生）会抛而不是返回 0 —— 返回 0 会被当成真号码写进业务表。
        /// </para>
        /// </summary>
        /// <param name="name">序列名（必填）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <returns>序列的下一个值。</returns>
        public long SequenceNextValue(string name, string schema = null)
        {
            string sql = BuildSequenceNextValue(schema, name);
            object raw = _context.ExecuteDdlScalar(sql);

            if (raw == null || raw is DBNull)
            {
                throw new InvalidOperationException(
                    "取序列 \"" + name + "\" 的下一个值没有返回任何行（语句：" + sql + "）。");
            }

            return Convert.ToInt64(raw);
        }

        /// <summary>取序列的下一个值（异步版）。</summary>
        /// <param name="name">序列名（必填）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>序列的下一个值。</returns>
        public async Task<long> SequenceNextValueAsync(string name, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            string sql = BuildSequenceNextValue(schema, name);
            object raw = await _context.ExecuteDdlScalarAsync(sql, cancellationToken).ConfigureAwait(false);

            if (raw == null || raw is DBNull)
            {
                throw new InvalidOperationException(
                    "取序列 \"" + name + "\" 的下一个值没有返回任何行（语句：" + sql + "）。");
            }

            return Convert.ToInt64(raw);
        }

        // ───────────────── 库 / schema 作用域（D387） ─────────────────

        /// <summary>
        /// 建 schema。SQL Server <c>CREATE SCHEMA</c> / PostgreSQL <c>CREATE SCHEMA</c>；
        /// MySQL 建的是**库**（它没有独立的 schema 层）。
        /// <para>
        /// <b>Oracle / SQLite 构建期抛 <c>DDL.SCHEMA</c></b>：前者 schema 就是用户名（随 <c>CREATE USER</c> 生灭），
        /// 后者 schema 只是连接上的附件别名 —— 两者都没有「建命名空间」这条语句。
        /// </para>
        /// <para>
        /// <b>事务</b>：SQL Server / PostgreSQL 的 <c>CREATE SCHEMA</c> 可在事务内执行（真库实测，可回滚）；
        /// MySQL 的 DDL 会隐式提交 ⇒ 仍在事务内时按 <c>DdlImplicitCommit</c> 拒绝。
        /// </para>
        /// </summary>
        /// <param name="name">schema 名（裸名，不能带 <c>.</c>）。</param>
        public void CreateSchema(string name)
        {
            ExecuteDdl(BuildCreateSchema(name));
        }

        /// <summary>建 schema（异步版）。</summary>
        /// <param name="name">schema 名（裸名）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task CreateSchemaAsync(string name, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildCreateSchema(name), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 删 schema。<b>只删空 schema</b> —— SQL Server / PostgreSQL 都不会替你把里面的对象一起删掉
        /// （真库实测：SS 报「because it is being referenced by object」、PG 报 <c>2BP01</c>）。
        /// <para>
        /// <b>MySQL 构建期抛 <c>DDL.SCHEMA</c></b>：它的 <c>DROP SCHEMA</c> 等同 <c>DROP DATABASE</c>，
        /// 会连带删掉库内全部对象且不报错（真库实测：库里有表也照样成功）。确认要删库请用
        /// <see cref="DropDatabase"/> —— 本库不把「删命名空间」静默放大成「删整个库」。
        /// </para>
        /// </summary>
        /// <param name="name">schema 名（裸名）。</param>
        public void DropSchema(string name)
        {
            ExecuteDdl(BuildDropSchema(name));
        }

        /// <summary>删 schema（异步版）。</summary>
        /// <param name="name">schema 名（裸名）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropSchemaAsync(string name, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropSchema(name), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 建数据库。SQL Server <c>CREATE DATABASE</c> / PostgreSQL <c>CREATE DATABASE</c> /
        /// MySQL <c>CREATE DATABASE</c>。
        /// <para>
        /// <b>不能在事务内执行</b>（真库实测：SS 报「not allowed within multi-statement transaction」、
        /// PG 报 <c>25001</c>）—— 本库不替你提交或回滚事务。
        /// </para>
        /// <para>
        /// <b>Oracle / SQLite 构建期抛 <c>DDL.DATABASE</c></b>：Oracle 的 <c>CREATE DATABASE</c> 是整实例初始化
        /// （SYSDBA + <c>NOMOUNT</c> + 一整套数据文件参数），SQLite 的「库」就是连接串里的一个文件 ——
        /// 两者都没有「建一个库对象」的语句。
        /// </para>
        /// </summary>
        /// <param name="name">数据库名（裸名，不能带 <c>.</c>）。</param>
        public void CreateDatabase(string name)
        {
            ExecuteDdl(BuildCreateDatabase(name));
        }

        /// <summary>建数据库（异步版）。</summary>
        /// <param name="name">数据库名（裸名）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task CreateDatabaseAsync(string name, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildCreateDatabase(name), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 删数据库。<b>连带删掉库内全部对象</b>，且三家都不问「里面还有没有东西」。
        /// <para>
        /// <b>不能在事务内执行</b>（同 <see cref="CreateDatabase"/>）。
        /// <b>Oracle / SQLite 构建期抛 <c>DDL.DATABASE</c></b>。
        /// </para>
        /// </summary>
        /// <param name="name">数据库名（裸名）。</param>
        public void DropDatabase(string name)
        {
            ExecuteDdl(BuildDropDatabase(name));
        }

        /// <summary>删数据库（异步版）。</summary>
        /// <param name="name">数据库名（裸名）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DropDatabaseAsync(string name, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDropDatabase(name), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <summary>
        /// <b>表级</b>临时关闭外键检查：只关「定义在 <paramref name="table"/> 上的外键约束」（子表一侧）。
        /// <para>
        /// 只有 SQL Server 与 Oracle 兑现（两家都按目录逐条拼，而不是 <c>NOCHECK CONSTRAINT ALL</c> ——
        /// 那会连带关掉 CHECK 约束）；PostgreSQL / MySQL / SQLite 没有按表开关的语句 ⇒ 构建期抛
        /// <c>DDL.FK_CHECK</c>，请改用 <see cref="DisableSessionForeignKeyChecks"/>。
        /// </para>
        /// <para>
        /// <b>必须成对恢复</b>（见 <see cref="EnableTableForeignKeyChecks"/>）。SQL Server 的事务内调用可用
        /// 且随回滚撤销；Oracle 的 DDL 隐式提交 ⇒ 事务内被拦（D364 的既有判据）。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema，可为 null。</param>
        public void DisableTableForeignKeyChecks(string table, string schema = null)
        {
            ExecuteDdl(BuildDisableTableForeignKeyChecks(schema, table));
        }

        /// <summary>表级关闭外键检查（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DisableTableForeignKeyChecksAsync(
            string table, string schema = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildDisableTableForeignKeyChecks(schema, table), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// <b>表级</b>恢复外键检查（与 <see cref="DisableTableForeignKeyChecks"/> 成对）。
        /// <para>
        /// <paramref name="validateExisting"/> = false（默认）时<b>不复验表里已有行</b>
        /// （SQL Server <c>WITH NOCHECK CHECK CONSTRAINT</c> / Oracle <c>ENABLE NOVALIDATE CONSTRAINT</c>）——
        /// 与 PostgreSQL / MySQL / SQLite 的会话开关「不追溯校验」同口径。
        /// 传 true 则连已有行一起校验：表里有孤儿行时数据库拒绝
        /// （SQL Server 外键冲突 / Oracle <c>ORA-02298</c>），约束保持未启用状态。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <param name="validateExisting">是否复验表里已有行。</param>
        public void EnableTableForeignKeyChecks(string table, string schema = null, bool validateExisting = false)
        {
            ExecuteDdl(BuildEnableTableForeignKeyChecks(schema, table, validateExisting));
        }

        /// <summary>表级恢复外键检查（异步版）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema，可为 null。</param>
        /// <param name="validateExisting">是否复验表里已有行。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task EnableTableForeignKeyChecksAsync(
            string table, string schema = null, bool validateExisting = false,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(
                BuildEnableTableForeignKeyChecks(schema, table, validateExisting), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// <b>会话级</b>临时关闭外键检查（PostgreSQL / MySQL / SQLite；SQL Server / Oracle 抛 <c>DDL.FK_CHECK</c>）。
        /// <para>
        /// PostgreSQL <c>SET session_replication_role = replica</c>（<b>需超级用户</b>或 PG15+ 参数授权）、
        /// MySQL <c>SET FOREIGN_KEY_CHECKS = 0</c>、SQLite <c>PRAGMA foreign_keys = OFF</c>。
        /// </para>
        /// <para>
        /// <b>连接池会复用会话</b>：必须与 <see cref="EnableSessionForeignKeyChecks"/> 成对使用并在
        /// <c>finally</c> 里恢复，否则关闭状态会泄漏给下一个借到该连接的请求。
        /// MySQL 的设置<b>不随事务回滚撤销</b>（真库实测）；SQLite 的 PRAGMA 在事务内是静默空操作
        /// ⇒ 事务内调用在构建期被拦（<see cref="InvalidOperationException"/>）。
        /// </para>
        /// </summary>
        public void DisableSessionForeignKeyChecks()
        {
            ExecuteDdl(BuildSessionForeignKeyChecks(false));
        }

        /// <summary>会话级关闭外键检查（异步版）。</summary>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task DisableSessionForeignKeyChecksAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildSessionForeignKeyChecks(false), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// <b>会话级</b>恢复外键检查（与 <see cref="DisableSessionForeignKeyChecks"/> 成对）。
        /// 三家都<b>不追溯校验</b>已有行：关着检查期间写进去的孤儿行会保留，但之后的新写入会被拒。
        /// </summary>
        public void EnableSessionForeignKeyChecks()
        {
            ExecuteDdl(BuildSessionForeignKeyChecks(true));
        }

        /// <summary>会话级恢复外键检查（异步版）。</summary>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task EnableSessionForeignKeyChecksAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            await ExecuteDdlAsync(BuildSessionForeignKeyChecks(true), cancellationToken).ConfigureAwait(false);
        }

        // ───────────────────────── 门禁 + 渲染 ─────────────────────────

        private IDdlDialect ResolveDialect(string operation)
        {
            _context.ThrowIfDisposed();
            return DdlCapabilityGuard.EnsureUsable(
                _context.Dialect, _context.GetOpenTransaction() != null, operation);
        }

        private IList<string> BuildCreateTable(DdlTable table)
        {
            return DdlStatementBuilder.CreateTable(ResolveDialect("建表"), _context.Dialect, table, false);
        }

        private IList<string> BuildCreateTableIfNotExists(DdlTable table)
        {
            return DdlStatementBuilder.CreateTable(ResolveDialect("建表"), _context.Dialect, table, true);
        }

        private string BuildDropTable(string schema, string table)
        {
            return DdlStatementBuilder.DropTable(ResolveDialect("删表"), schema, table, false);
        }

        private string BuildDropTableIfExists(string schema, string table)
        {
            return DdlStatementBuilder.DropTable(ResolveDialect("删表"), schema, table, true);
        }

        private IList<string> BuildAddColumn(string schema, string table, DdlColumn column)
        {
            return DdlStatementBuilder.AddColumn(
                ResolveDialect("加列"), _context.Dialect, schema, table, column);
        }

        private string BuildDropColumn(string schema, string table, string column)
        {
            return DdlStatementBuilder.DropColumn(ResolveDialect("删列"), schema, table, column, false);
        }

        private string BuildDropColumn(string schema, string table, string column, bool cascade)
        {
            return DdlStatementBuilder.DropColumn(ResolveDialect("删列"), schema, table, column, cascade);
        }

        private string BuildCreateTableAs(string schema, string table, string selectSql, bool ifNotExists)
        {
            return DdlStatementBuilder.CreateTableAs(ResolveDialect("建表并灌数据"), schema, table, selectSql, ifNotExists);
        }

        private string BuildCreateTableLike(string schema, string table, string sourceSchema, string sourceTable)
        {
            return DdlStatementBuilder.CreateTableLike(ResolveDialect("复制表结构"), schema, table, sourceSchema, sourceTable);
        }

        private string BuildAddIdentity(string schema, string table, string column, long? seed, long? increment)
        {
            return DdlStatementBuilder.AddIdentity(ResolveDialect("加自增"), schema, table, column, seed, increment);
        }

        private string BuildDropIdentity(string schema, string table, string column)
        {
            return DdlStatementBuilder.DropIdentity(ResolveDialect("删自增"), schema, table, column);
        }

        private string BuildSetColumnUnused(string schema, string table, string column)
        {
            return DdlStatementBuilder.SetColumnUnused(ResolveDialect("标记列未使用"), schema, table, column);
        }

        private IList<string> BuildAlterColumn(string schema, string table, DdlColumn column)
        {
            return DdlStatementBuilder.AlterColumn(
                ResolveDialect("改列"), _context.Dialect, schema, table, column);
        }

        private string BuildCreateIndex(string schema, string table, DdlIndex index)
        {
            return DdlStatementBuilder.CreateIndex(
                ResolveDialect("建索引"), _context.Dialect, schema, table, index, false);
        }

        private string BuildCreateIndexIfNotExists(string schema, string table, DdlIndex index)
        {
            return DdlStatementBuilder.CreateIndex(
                ResolveDialect("建索引"), _context.Dialect, schema, table, index, true);
        }

        private string BuildDropIndex(string schema, string table, string indexName, bool ifExists)        {
            return DdlStatementBuilder.DropIndex(ResolveDialect("删索引"), schema, table, indexName, ifExists);
        }

        // ───────────────────── 事后增删主键的构建（D372） ─────────────────────

        private string BuildAddPrimaryKey(string schema, string table, IList<string> columns, string constraintName)
        {
            return DdlStatementBuilder.AddPrimaryKey(
                ResolveDialect("加主键"), _context.Dialect, schema, table, columns, constraintName);
        }

        private string BuildDropPrimaryKey(string schema, string table, string constraintName)
        {
            return DdlStatementBuilder.DropPrimaryKey(
                ResolveDialect("删主键"), _context.Dialect, schema, table, constraintName);
        }

        // ───────────────────── 事后增删其他约束的构建（D373） ─────────────────────

        private string BuildAddUniqueConstraint(string schema, string table, IList<string> columns, string constraintName)
        {
            return DdlStatementBuilder.AddUniqueConstraint(
                ResolveDialect("加唯一约束"), _context.Dialect, schema, table, columns, constraintName);
        }

        private string BuildDropUniqueConstraint(string schema, string table, string constraintName)
        {
            return DdlStatementBuilder.DropUniqueConstraint(
                ResolveDialect("删唯一约束"), _context.Dialect, schema, table, constraintName);
        }

        private string BuildAddForeignKey(string schema, string table, DdlForeignKey foreignKey)
        {
            return DdlStatementBuilder.AddForeignKey(
                ResolveDialect("加外键"), _context.Dialect, schema, table, foreignKey);
        }

        private string BuildDropForeignKey(string schema, string table, string constraintName)
        {
            return DdlStatementBuilder.DropForeignKey(
                ResolveDialect("删外键"), _context.Dialect, schema, table, constraintName);
        }

        private string BuildAddCheckConstraint(string schema, string table, string checkExpression, string constraintName)
        {
            return DdlStatementBuilder.AddCheckConstraint(
                ResolveDialect("加检查约束"), _context.Dialect, schema, table, checkExpression, constraintName);
        }

        private string BuildDropCheckConstraint(string schema, string table, string constraintName)
        {
            return DdlStatementBuilder.DropCheckConstraint(
                ResolveDialect("删检查约束"), _context.Dialect, schema, table, constraintName);
        }

        /// <summary>
        /// 从实体元数据取主键列：只有标了 <c>IsPrimary</c> 的列才算。
        /// </summary>
        private static IList<string> PrimaryKeyColumnsOf(TableInfo table)
        {
            return DdlTable.PrimaryKeyColumnsOf(table);
        }

        // ───────────────────── 改名 / 改注释的构建（D369） ─────────────────────

        private string BuildSetColumnDefault(string schema, string table, string column, string defaultSql, string constraintName)
        {
            return DdlStatementBuilder.SetColumnDefault(
                ResolveDialect("改默认值"), _context.Dialect, schema, table, column, defaultSql, constraintName);
        }

        private string BuildDropColumnDefault(string schema, string table, string column, string constraintName)
        {
            return DdlStatementBuilder.DropColumnDefault(
                ResolveDialect("删默认值"), _context.Dialect, schema, table, column, constraintName);
        }

        private string BuildRenameConstraint(string schema, string table, string constraintName, string newName)
        {
            return DdlStatementBuilder.RenameConstraint(
                ResolveDialect("约束改名"), schema, table, constraintName, newName);
        }

        private string BuildRenameIndex(string schema, string table, string indexName, string newName)
        {
            return DdlStatementBuilder.RenameIndex(
                ResolveDialect("索引改名"), schema, table, indexName, newName);
        }

        private string BuildRenameTable(string schema, string table, string newName)
        {
            return DdlStatementBuilder.RenameTable(
                ResolveDialect("表改名"), _context.Dialect, schema, table, newName);
        }

        private string BuildSetTableSchema(string schema, string table, string newSchema)
        {
            return DdlStatementBuilder.SetTableSchema(
                ResolveDialect("表迁 schema"), schema, table, newSchema);
        }

        private string BuildRenameColumn(string schema, string table, string column, string newName)
        {
            return DdlStatementBuilder.RenameColumn(
                ResolveDialect("列改名"), _context.Dialect, schema, table, column, newName);
        }

        private string BuildSetTableComment(string schema, string table, string comment)
        {
            return DdlStatementBuilder.SetTableComment(
                ResolveDialect("改表注释"), _context.Dialect, schema, table, comment);
        }

        private string BuildSetColumnComment(string schema, string table, string column, string comment)
        {
            return DdlStatementBuilder.SetColumnComment(
                ResolveDialect("改列注释"), _context.Dialect, schema, table, column, comment);
        }

        private string BuildRebuildIndex(string schema, string table, string indexName)
        {
            return DdlStatementBuilder.RebuildIndex(
                ResolveDialect("重建索引"), schema, table, indexName);
        }

        private string BuildSetIndexComment(string schema, string table, string indexName, string comment)
        {
            return DdlStatementBuilder.SetIndexComment(
                ResolveDialect("改索引注释"), _context.Dialect, schema, table, indexName, comment);
        }

        private string BuildCreateSequence(DdlSequence sequence)
        {
            if (sequence == null)
            {
                throw new ArgumentNullException("sequence");
            }

            return DdlStatementBuilder.CreateSequence(ResolveDialect("建序列"), sequence);
        }

        private IList<string> BuildAlterSequence(DdlSequenceAlter alter)
        {
            if (alter == null)
            {
                throw new ArgumentNullException("alter");
            }

            return DdlStatementBuilder.AlterSequence(ResolveDialect("改序列"), alter);
        }

        private string BuildDropSequence(string schema, string name)
        {
            return DdlStatementBuilder.DropSequence(ResolveDialect("删序列"), schema, name);
        }

        private string BuildSequenceNextValue(string schema, string name)
        {
            return DdlStatementBuilder.SequenceNextValue(ResolveDialect("取序列值"), schema, name);
        }

        // ───────────────── 库 / schema 作用域的构建（D387） ─────────────────

        private string BuildCreateSchema(string name)
        {
            return BuildSchemaScopeStatement("建 schema", dialect => DdlStatementBuilder.CreateSchema(dialect, name));
        }

        private string BuildDropSchema(string name)
        {
            return BuildSchemaScopeStatement("删 schema", dialect => DdlStatementBuilder.DropSchema(dialect, name));
        }

        private string BuildCreateDatabase(string name)
        {
            return BuildDatabaseScopeStatement("建库", dialect => DdlStatementBuilder.CreateDatabase(dialect, name));
        }

        private string BuildDropDatabase(string name)
        {
            return BuildDatabaseScopeStatement("删库", dialect => DdlStatementBuilder.DropDatabase(dialect, name));
        }

        // ───────────────── 外键检查开关的构建（D388） ─────────────────

        private string BuildDisableTableForeignKeyChecks(string schema, string table)
        {
            return DdlStatementBuilder.DisableTableForeignKeyChecks(
                ResolveDialect("关闭表外键检查"), schema, table);
        }

        private string BuildEnableTableForeignKeyChecks(string schema, string table, bool validateExisting)
        {
            return DdlStatementBuilder.EnableTableForeignKeyChecks(
                ResolveDialect("开启表外键检查"), schema, table, validateExisting);
        }

        /// <summary>
        /// 会话级外键检查开关的**唯一**构建路径（D388）：<b>先渲染、再判事务外</b>。
        /// 注意<b>不走 <see cref="ResolveDialect"/></b>（它会按 <c>DdlImplicitCommit</c> 拦 MySQL 事务内调用，
        /// 而 MySQL 的 <c>SET FOREIGN_KEY_CHECKS</c> 事务内可用、且不随回滚撤销 —— 真库实测）。
        /// </summary>
        private string BuildSessionForeignKeyChecks(bool enabled)
        {
            _context.ThrowIfDisposed();
            IDdlDialect dialect = DdlCapabilityGuard.EnsureRenderable(
                _context.Dialect, enabled ? "开启会话外键检查" : "关闭会话外键检查");
            return DdlStatementBuilder.SessionForeignKeyChecks(
                dialect, _context.Dialect, _context.GetOpenTransaction() != null, enabled);
        }

        /// <summary>
        /// schema 语句的**唯一**构建路径（D387）：先渲染、再判事务。
        /// </summary>
        private string BuildSchemaScopeStatement(string operation, Func<IDdlDialect, string> render)
        {
            // 不要求「事务外」：SS / PG 的 CREATE SCHEMA 可在事务内执行（真库实测，可回滚）
            return RenderServerScopeStatement(operation, render, false);
        }

        /// <summary>
        /// 数据库语句的**唯一**构建路径（D387）：先渲染、再判事务、最后加「必须在事务外」。
        /// </summary>
        private string BuildDatabaseScopeStatement(string operation, Func<IDdlDialect, string> render)
        {
            // SS / PG 的 CREATE / DROP DATABASE 语句本身就不许进事务（真库实测）
            return RenderServerScopeStatement(operation, render, true);
        }

        /// <summary>
        /// 库 / schema 语句的**唯一**拼装路径（D387）。<b>三件事的先后顺序是判据，不是风格</b>：
        /// <list type="number">
        /// <item><b>先渲染</b> —— 方言做不到（Oracle / SQLite 全拒、MySQL 删 schema 拒）时，
        /// 调用方该看到 <c>DDL.SCHEMA</c> / <c>DDL.DATABASE</c>，而不是「不能在事务内执行」——
        /// 后者会让人误以为「提交事务就好了」；</item>
        /// <item>再判 <c>DdlImplicitCommit</c>（MySQL 的 DDL 隐式提交，D364 的同一判据）；</item>
        /// <item>最后才判「必须事务外」（仅建库 / 删库）。
        /// </item>
        /// </list>
        /// </summary>
        private string RenderServerScopeStatement(string operation, Func<IDdlDialect, string> render, bool requiresOutsideTransaction)
        {
            _context.ThrowIfDisposed();
            IDdlDialect dialect = DdlCapabilityGuard.EnsureRenderable(_context.Dialect, operation);
            string sql = render(dialect);

            bool inTransaction = _context.GetOpenTransaction() != null;
            DdlCapabilityGuard.EnsureUsable(_context.Dialect, inTransaction, operation);

            if (requiresOutsideTransaction)
            {
                DdlCapabilityGuard.EnsureOutsideTransaction(_context.Dialect, inTransaction, operation);
            }

            return sql;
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

        private void ExecuteAll(IList<string> statements)
        {
            for (int i = 0; i < statements.Count; i++)
            {
                _context.ExecuteDdl(statements[i]);
            }
        }

        private async Task ExecuteAllAsync(IList<string> statements, CancellationToken cancellationToken)
        {
            for (int i = 0; i < statements.Count; i++)
            {
                await _context.ExecuteDdlAsync(statements[i], cancellationToken).ConfigureAwait(false);
            }
        }

        private void ExecuteDdl(string sql)
        {
            _context.ExecuteDdl(sql);
        }

        private Task ExecuteDdlAsync(string sql, CancellationToken cancellationToken)
        {
            return _context.ExecuteDdlAsync(sql, cancellationToken);
        }
    }
}
