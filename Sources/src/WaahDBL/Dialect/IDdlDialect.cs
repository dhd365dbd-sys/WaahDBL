using System.Collections.Generic;
using WaahDBL.Ddl;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 可选 DDL 能力接口（D364）：建表 / 删表 / 加删改列 / 建删索引 / 改名改注释，
    /// <b>事后增删约束</b>（主键 D372、唯一 / 外键 / 检查 D373），以及<b>约束改名</b>（D375）。
    /// <para>
    /// 与 <see cref="ITruncateDialect"/> 同一形态：核心只定义「要产出哪些语句」，
    /// SQL 文本完全由 provider 决定。<b>所有方法返回按执行顺序排好的语句列表</b>，
    /// 因为同一操作在不同方言上可能是多条语句（PostgreSQL 的改列要拆 TYPE + SET/DROP NOT NULL，
    /// SQL Server / PostgreSQL / Oracle 的注释是独立语句）。
    /// </para>
    /// <para>
    /// <b>守卫分工</b>：方言实现只管「定义 → SQL」；事务陷阱与能力位由
    /// <c>DdlCapabilityGuard</c> 在渲染前拦（MySQL / Oracle 的事务内 DDL、SQLite 的改列 / 注释）。
    /// 方言可以在渲染器里再做结构校验（如 SQLite 的自增只能单列整数主键），
    /// 那也是构建期抛，绝不发出半条错误 SQL。
    /// </para>
    /// </summary>
    public interface IDdlDialect
    {
        /// <summary>
        /// 建表。返回建表语句 + 注释语句（方言不支持内联注释时）+ 索引语句，按顺序执行。
        /// </summary>
        /// <param name="table">表定义。</param>
        /// <returns>待执行语句（至少一条）。</returns>
        IList<string> RenderCreateTable(DdlTable table);

        /// <summary>
        /// 幂等建表（D370）：表已存在时<b>不报错、不改结构</b>。
        /// <para>
        /// <b>语义边界</b>：只有「表」这一层是幂等的。要不要连注释 / 索引一起幂等由方言决定 ——
        /// 索引必须幂等（否则第二次执行会撞名字），注释按方言能力处理（PostgreSQL / Oracle 的
        /// <c>COMMENT ON</c> 本身是覆盖语义，重复执行会改写已有注释）。
        /// </para>
        /// <para>
        /// 做不到幂等的方言（第三方 provider）应<b>抛出</b>而不是退化成普通建表。
        /// </para>
        /// </summary>
        /// <param name="table">表定义。</param>
        /// <returns>待执行语句（至少一条）。</returns>
        IList<string> RenderCreateTableIfNotExists(DdlTable table);

        /// <summary>删表（<c>DROP TABLE</c>，不带 IF EXISTS —— Oracle 21c 不支持）。</summary>
        string RenderDropTable(string schema, string table);

        /// <summary>
        /// 幂等删表（D370）：表不存在时<b>不报错</b>。
        /// <para>
        /// SQL Server / PostgreSQL / MySQL / SQLite 是原生 <c>DROP TABLE IF EXISTS</c>；
        /// Oracle 21c 没有该写法（23c 才有），走匿名块 <c>EXECUTE IMMEDIATE + SQLCODE = -942</c>，
        /// 其他错误码原样抛出 —— 不是静默忽略。
        /// </para>
        /// <para>
        /// Oracle 返回的是<b>多行 PL/SQL 块</b>，按分号切分脚本会切坏它。
        /// </para>
        /// </summary>
        string RenderDropTableIfExists(string schema, string table);

        /// <summary>
        /// 加列。返回加列语句 + 列注释语句（若给了注释）。
        /// <para>
        /// 加列位置（<see cref="DdlColumn.First"/> / <see cref="DdlColumn.AfterColumn"/>，D386）
        /// <b>只有 MySQL 兑现</b>；其余四家由
        /// <see cref="ColumnFeatureGuard.ValidatePosition"/> 构建期抛。
        /// </para>
        /// </summary>
        IList<string> RenderAddColumn(string schema, string table, DdlColumn column);

        /// <summary>
        /// 删列（D386 增加 <paramref name="cascade"/>）。
        /// <para>
        /// <b>先看清 <paramref name="cascade"/> = false 时各家到底做什么</b>（真库实测）：
        /// PostgreSQL / MySQL / Oracle 的普通 <c>DROP COLUMN</c> <b>已经会连带删掉</b>该列参与的索引；
        /// 而 SQL Server / SQLite <b>直接报错</b>（SS 错误 5074「The index '…' is dependent on column '…'」、
        /// SQLite「error in index … after drop column」）—— 同一句"不级联"在五家不是同一个意思。
        /// </para>
        /// <para>
        /// <paramref name="cascade"/> = true 只对<b>外键 / 依赖对象</b>有意义：
        /// PostgreSQL 追加 <c>CASCADE</c>、Oracle 追加 <c>CASCADE CONSTRAINTS</c>；
        /// <b>SQL Server / MySQL / SQLite 没有这个语法 → 直接抛</b>
        /// （MySQL 就算普通删列会连带删索引，也没有任何办法连带删外键）。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="cascade">是否连带删除依赖对象（PostgreSQL / Oracle 兑现）。</param>
        string RenderDropColumn(string schema, string table, string column, bool cascade);

        /// <summary>
        /// 改列（类型 / 可空 / 默认值）。<b>不支持改列注释</b>：
        /// <see cref="DdlColumn.Comment"/> 非空 → 构建期抛。方言做不到改列（SQLite）→ 守卫先抛。
        /// <para>
        /// 转换表达式（<see cref="DdlColumn.ConvertUsing"/>，D386）<b>只有 PostgreSQL 的
        /// <c>USING</c> 兑现</b>；其余四家由
        /// <see cref="ColumnFeatureGuard.ValidateConvertUsing"/> 构建期抛。
        /// </para>
        /// </summary>
        IList<string> RenderAlterColumn(string schema, string table, DdlColumn column);

        // ───────────────── 表结构变更（D386） ─────────────────

        /// <summary>
        /// 建表并灌数据（CTAS，D386）。<paramref name="selectSql"/> 是<b>单条 SELECT 原文</b>
        /// （由 <c>DdlDefinitionGuard.ValidateSelectSql</c> 去尾分号 / 拒空 / 拒多语句）。
        /// <para>
        /// <b>四家用 <c>CREATE TABLE … AS SELECT</c></b>（PG / MySQL / Oracle / SQLite），
        /// <b>SQL Server 只有 <c>SELECT … INTO</c></b> —— 它是"先有结果集再建表"，
        /// 所以本库把 SELECT 包成派生表：<c>SELECT * INTO t FROM (&lt;select&gt;) AS [__waahdbl_ctas]</c>。
        /// 代价（真库实测）：SELECT 不能以 <c>WITH</c> 开头、派生表里不能带 <c>ORDER BY</c>
        /// （要用 <c>TOP</c> 限量）、列名不能重复。
        /// </para>
        /// <para>
        /// <b>结构推断的差异是引擎的事，不是本库能抹平的</b>（真库实测）：
        /// PostgreSQL 的 CTAS <b>不复制</b> NOT NULL 与默认值；MySQL 两者都复制；
        /// Oracle 复制 NOT NULL、不复制默认值；SQL Server 复制 NOT NULL <b>和 IDENTITY</b>、
        /// 不复制默认值；SQLite 两者都不复制。<b>索引五家都不复制</b>。
        /// 要"连结构一起复制"请用 <see cref="RenderCreateTableLike"/>（只有 PG / MySQL 兑现）。
        /// </para>
        /// <para>
        /// <b>幂等 <paramref name="ifNotExists"/></b>：PG / MySQL / SQLite 原生支持；
        /// Oracle 没有该写法（真库 ORA-00922）、SQL Server 的 <c>SELECT … INTO</c> 也没有 → 抛。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">新表名（裸名）。</param>
        /// <param name="selectSql">单条 SELECT 原文。</param>
        /// <param name="ifNotExists">表已存在时不报错（PG / MySQL / SQLite）。</param>
        string RenderCreateTableAs(string schema, string table, string selectSql, bool ifNotExists);

        /// <summary>
        /// 按已有表复制<b>完整结构</b>（D386）。<b>只有 PostgreSQL 与 MySQL 兑现</b>，
        /// 其余三家<b>直接抛</b>（结构复制做不完整 = 给一个看起来像、用起来不一样的表）。
        /// <para>
        /// PostgreSQL：<c>CREATE TABLE t (LIKE src INCLUDING ALL)</c> —— 复制列 / NOT NULL /
        /// 默认值 / 约束 / 索引 / 注释 / 生成列 / 标识列。<b>索引会改名</b>（真库实测：
        /// <c>ix_src_v</c> → <c>t_v_idx</c>、主键 → <c>t_pkey</c>），因为 PG 的索引名是 schema 级唯一。
        /// </para>
        /// <para>
        /// MySQL：<c>CREATE TABLE t LIKE src</c> —— 复制列 / 索引（<b>保留原名</b>）/ AUTO_INCREMENT 属性。
        /// </para>
        /// <para>
        /// <b>两家都不复制外键</b>（真库实测），这是它们共同的一处不完整，文档里写明。
        /// Oracle 的 <c>CTAS WHERE 1=0</c>、SQL Server 的 <c>SELECT … INTO</c> 只拿得到列
        /// （Oracle/SS 还带 NOT NULL、SS 还带 IDENTITY，SQLite 连 NOT NULL 都不带），
        /// 拿不到索引与默认值 —— 那正是 LIKE 的全部价值，所以不降级，请改用
        /// <see cref="RenderCreateTableAs"/> 并自己补索引。
        /// </para>
        /// </summary>
        /// <param name="schema">新表 schema（可空）。</param>
        /// <param name="table">新表名（裸名）。</param>
        /// <param name="sourceSchema">源表 schema（可空）。</param>
        /// <param name="sourceTable">源表名（裸名）。</param>
        string RenderCreateTableLike(string schema, string table, string sourceSchema, string sourceTable);

        /// <summary>
        /// 给已有列<b>事后加自增</b>（D386）。<b>只有 PostgreSQL 兑现</b>。
        /// <para>
        /// PostgreSQL：<c>ALTER COLUMN c ADD GENERATED BY DEFAULT AS IDENTITY [(START WITH … INCREMENT BY …)]</c>。
        /// <b>前置条件是列已经 NOT NULL</b>（真库 55000「在添加标识之前，必须声明…为 NOT NULL」）。
        /// </para>
        /// <para>
        /// 其余四家的准确理由：<b>Oracle 做不到</b>（<c>MODIFY (c GENERATED …)</c> 真库报
        /// <c>ORA-30673</c>「要修改的列不是身份列」，三种写法都试过 —— 只能新建一列再搬数据）；
        /// <b>MySQL 要求列先是一个键</b>（真库「there can be only one auto column and it must be
        /// defined as a key」，没键时直接失败），而且 <c>MODIFY</c> 必须<b>重述完整列定义</b>
        /// （类型 / 可空 / 默认值），本库不猜这些，重述错了就是静默改列；
        /// <b>SQL Server</b> 没有 <c>ALTER COLUMN … IDENTITY</c>（语法错）；<b>SQLite</b> 要重建表。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="seed">起始值；null = 方言默认。</param>
        /// <param name="increment">步长；null = 方言默认。</param>
        string RenderAddIdentity(string schema, string table, string column, long? seed, long? increment);

        /// <summary>
        /// 去掉已有列的<b>自增属性</b>（D386）。<b>只有 PostgreSQL 与 Oracle 兑现</b>。
        /// <para>
        /// PostgreSQL：<c>ALTER COLUMN c DROP IDENTITY</c>；
        /// Oracle：<c>MODIFY (c DROP IDENTITY)</c>（真库实测通过）。
        /// </para>
        /// <para>
        /// <b>MySQL 抛</b>：<c>MODIFY</c> 必须重述完整列定义（<c>MODIFY c INT NOT NULL</c> 会
        /// <b>顺带改掉</b>可空性与默认值），本库不猜；<b>SQL Server 抛</b>（没有该语法，
        /// 只能重建表）；<b>SQLite 抛</b>（12 步重建流程）。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        string RenderDropIdentity(string schema, string table, string column);

        /// <summary>
        /// 把列标记为<b>未使用</b>（Oracle 专用，D386）：<c>ALTER TABLE t SET UNUSED (c)</c>。
        /// <para>
        /// 真库实测：语句成功后该列<b>立即从可见定义里消失</b>（再 INSERT 它报
        /// <c>ORA-00904: "c": 标识符无效</c>），但数据仍占空间，直到
        /// <c>ALTER TABLE … DROP UNUSED COLUMNS</c>。这是"先让业务看不见、稍后再清空间"的运维手段。
        /// </para>
        /// <para>
        /// <b>不能是表上最后一列</b>（真库 ORA-12983「无法删除表的全部列」）——
        /// 单列表上调用会被引擎拒绝。其余四家<b>直接抛</b>：它们只有 DROP COLUMN，没有中间态。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        string RenderSetColumnUnused(string schema, string table, string column);

        /// <summary>建索引。</summary>
        string RenderCreateIndex(string schema, string table, DdlIndex index);

        /// <summary>
        /// 幂等建索引（D370）：索引已存在时<b>不报错、不改定义</b>。
        /// <para>
        /// PostgreSQL（9.5+）/ SQLite 原生；SQL Server 走 <c>sys.indexes</c> 条件块；
        /// Oracle 走匿名块捕获 <c>ORA-00955</c>。<b>MySQL 没有等价语法</b>
        /// （既没有 <c>CREATE INDEX IF NOT EXISTS</c>，也没有匿名块），
        /// 它在这里<b>必定抛出</b> —— 调用方应改用 <c>db.Schema.IndexExists</c> 先判，
        /// 两步之间没有并发保护，但 MySQL 本身也提供不了原子写法。
        /// </para>
        /// </summary>
        string RenderCreateIndexIfNotExists(string schema, string table, DdlIndex index);

        /// <summary>删索引（需要表名：SQL Server / MySQL 的语法里表名是必填的）。</summary>
        string RenderDropIndex(string schema, string table, string indexName);

        /// <summary>
        /// 幂等删索引（D380）：索引不存在时<b>不报错</b>，存在则删掉。
        /// <para>
        /// PostgreSQL（9.2+）/ SQLite 原生 <c>DROP INDEX IF EXISTS</c>；
        /// SQL Server 没有该写法，走 <c>sys.indexes</c> 条件块（判据与 <see cref="RenderCreateIndexIfNotExists"/>
        /// 一致：<c>name</c> + <c>object_id</c>，只看名字会在跨表重名时误判）；
        /// Oracle 21c 没有该写法，走匿名块捕获 <c>ORA-01418</c>（索引不存在）。
        /// </para>
        /// <para>
        /// <b>MySQL 必定抛出</b>：它既没有 <c>DROP INDEX IF EXISTS</c>，也没有匿名块；
        /// 调用方应改用 <c>db.Schema.IndexExists</c> 先判再删（两步之间没有并发保护，
        /// 但 MySQL 本身也给不出原子写法）。
        /// </para>
        /// <para>
        /// 只吞「不存在」这一个错误码：<b>删主键 / 唯一约束背后的索引</b>会被数据库拒绝
        /// （ORA-02429 / MySQL ER_CANT_DROP_FIELD_OR_KEY 等），那些错误原样抛出。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。SQL Server / MySQL 用它定位；PostgreSQL / Oracle / SQLite 忽略。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有幂等删索引语法（MySQL）。</exception>
        string RenderDropIndexIfExists(string schema, string table, string indexName);

        /// <summary>
        /// 给已有索引改名（D376）。<b>只改名字，不改键列 / 谓词 / 覆盖列</b>。
        /// <para>
        /// 四家写法各不相同，且<b>索引与表的归属关系不一致</b>：PostgreSQL / Oracle 的索引是
        /// schema 级对象（<c>ALTER INDEX &lt;schema&gt;.&lt;索引&gt; RENAME TO</c>，语句里<b>不出现表名</b>），
        /// 而 SQL Server / MySQL 的索引挂在表上（<c>sp_rename</c> 要三段、
        /// <c>ALTER TABLE … RENAME INDEX</c> 要表名）。这就是签名里同时有 <c>table</c> 的原因。
        /// </para>
        /// <para>
        /// <b>SQLite 没有这个语法</b>（索引名只在建表 / 建索引文本里），它的实现<b>直接抛</b>。
        /// 不提供「删了重建」的降级：重建期间索引缺失，且失败时没有回滚兜底。
        /// </para>
        /// <para>
        /// <b>不预检重名</b>：新名字与表上已有索引撞名 ⇒ 数据库报错。那是目录状态，不猜。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。SQL Server / MySQL 用它定位；PostgreSQL / Oracle 忽略。</param>
        /// <param name="indexName">现有索引名（必填）。</param>
        /// <param name="newName">新索引名（裸名，不能带 schema）。</param>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有索引改名语法（SQLite）。</exception>
        string RenderRenameIndex(string schema, string table, string indexName, string newName);

        // ───────────────── 事后增删主键（D372） ─────────────────

        /// <summary>
        /// 事后加主键（<c>ALTER TABLE … ADD CONSTRAINT … PRIMARY KEY (…)</c>）。
        /// <para>
        /// <b>不预检前置条件</b>：五家都要求目标列<b>已是 NOT NULL</b>，且表上不能已有主键。
        /// 预检要读列定义 + 目录，且与执行之间仍有窗口 —— 本库交给数据库报错，不猜。
        /// </para>
        /// <para>
        /// <b>约束名</b>：SQL Server / PostgreSQL / Oracle 用它，<c>null</c> / 空 → 默认
        /// <c>PK_&lt;表名&gt;</c>（与 <see cref="RenderCreateTable"/> 自动命名一致）。
        /// <b>MySQL 的 symbol 是装饰</b>：MySQL 的主键名永远是 <c>PRIMARY</c>，这个名字不会兑现。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="columns">主键列（至少一列，按给定顺序）。</param>
        /// <param name="constraintName">约束名，可为 null。</param>
        string RenderAddPrimaryKey(string schema, string table, IList<string> columns, string constraintName);

        /// <summary>
        /// 事后删主键。
        /// <para>
        /// SQL Server / PostgreSQL / Oracle 按<b>约束名</b>删（<c>DROP CONSTRAINT</c>），
        /// <c>null</c> / 空 → 默认 <c>PK_&lt;表名&gt;</c>；表不是本库建的、名字对不上时
        /// 数据库会报「约束不存在」—— 那种情况请显式传名字（或用 <c>db.Schema</c> 读）。
        /// </para>
        /// <para>
        /// <b>MySQL 忽略约束名</b>：它的语法是 <c>ALTER TABLE … DROP PRIMARY KEY</c>，
        /// 删的就是「那个」主键。传了名字也不会报错，但名字没有任何作用（不要以为它会按名找）。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名，可为 null（MySQL 忽略）。</param>
        string RenderDropPrimaryKey(string schema, string table, string constraintName);

        // ───────────────── 事后增删其他约束（D373） ─────────────────

        /// <summary>
        /// 事后加唯一约束（<c>ALTER TABLE … ADD CONSTRAINT … UNIQUE (…)</c>）。
        /// <para>
        /// <b>不预检数据</b>：表里已有重复值时这条语句会被数据库拒绝
        /// （SQL Server 建唯一索引失败 / MySQL <c>Duplicate entry</c> / PG 23505 / ORA-02299）。
        /// 预检要读全表且与执行之间仍有窗口，本库交给数据库报错，不猜。
        /// </para>
        /// <para>
        /// <b>约束名</b>：<c>null</c> / 空 → 默认 <c>UQ_&lt;表名&gt;_&lt;首列&gt;</c>
        /// （与建表口同一口径）。<b>MySQL 兑现这个名字</b> —— 它的唯一约束就是一个唯一索引，
        /// 事后能 <c>DROP INDEX &lt;这个名字&gt;</c>。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="columns">约束列（至少一列，按给定顺序）。</param>
        /// <param name="constraintName">约束名，可为 null。</param>
        string RenderAddUniqueConstraint(string schema, string table, IList<string> columns, string constraintName);

        /// <summary>
        /// 事后删唯一约束。
        /// <para>
        /// SQL Server / PostgreSQL / Oracle 走 <c>DROP CONSTRAINT &lt;名字&gt;</c>；
        /// <b>MySQL 走 <c>DROP INDEX &lt;名字&gt;</c></b> —— 它的唯一约束就是唯一索引，
        /// 只给名字、不给列（列在索引定义里）。不接受 <c>DROP CONSTRAINT</c> 的旧版本也能用。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名（必填，无默认可推断）。</param>
        string RenderDropUniqueConstraint(string schema, string table, string constraintName);

        /// <summary>
        /// 事后加外键（<c>ALTER TABLE … ADD CONSTRAINT … FOREIGN KEY (…) REFERENCES …</c>）。
        /// <para>
        /// <b>不预检数据与索引</b>：已有孤儿行会被拒（ORA-02298 / PG 23503 等）；
        /// MySQL 要求被引用列上有索引，没有会报 <c>errno 150</c>。都是数据库的判据，本库不猜。
        /// </para>
        /// <para>
        /// <b>约束名</b>：取 <see cref="DdlForeignKey.Name"/>，<c>null</c> / 空 → 默认
        /// <c>FK_&lt;表名&gt;_&lt;首列&gt;</c>（与建表口同一口径）。
        /// <b>MySQL / Oracle 都兑现这个名字</b>（删除时要按它）。
        /// </para>
        /// <para>
        /// <b>被引用表的 schema</b> 用 <see cref="DdlForeignKey.ReferencedSchema"/>，
        /// 与「本表所属 schema」无关 —— 跨 schema 外键是合法的。
        /// </para>
        /// </summary>
        /// <param name="schema">本表 schema（可空）。</param>
        /// <param name="table">本表表名（裸名）。</param>
        /// <param name="foreignKey">外键定义（列 / 被引用表与列 / ON DELETE / 名字）。</param>
        string RenderAddForeignKey(string schema, string table, DdlForeignKey foreignKey);

        /// <summary>
        /// 事后删外键。
        /// <para>
        /// SQL Server / PostgreSQL / Oracle 走 <c>DROP CONSTRAINT &lt;名字&gt;</c>；
        /// <b>MySQL 走 <c>DROP FOREIGN KEY &lt;名字&gt;</c></b>（<c>DROP CONSTRAINT</c>
        /// 只在 8.0.19+ 认外键，<c>DROP FOREIGN KEY</c> 全版本可用）。
        /// </para>
        /// <para>
        /// <b>只动本表上的那条</b>：外键的方向是「子表 → 父表」，删的是子表这边的约束；
        /// 对父表执行会报「约束不存在」。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名（必填，无默认可推断）。</param>
        string RenderDropForeignKey(string schema, string table, string constraintName);

        /// <summary>
        /// 事后加表级检查约束（<c>ALTER TABLE … ADD CONSTRAINT … CHECK (…)</c>）。
        /// <para>
        /// <b>表达式原样进 SQL</b>（不含外层 <c>CHECK (…)</c>），与 <see cref="DdlColumn.Check"/>
        /// 同一口径。列名必须与建表时一致：Oracle 的引用符建表（<c>"qty"</c>）在表达式里
        /// 写成 <c>qty</c> 会 ORA-00904（D371 的坑）。
        /// </para>
        /// <para>
        /// <b>MySQL 的版本门槛</b>：8.0.16 起才真正强制 CHECK；更早的版本<b>解析但不执行</b>
        /// （5.7 是彻底静默忽略）。本库照渲染，正确性由调用方的服务器版本保证 ——
        /// 这里没有「不支持就抛」的余地，因为语法本身一直合法。
        /// </para>
        /// <para>
        /// <b>约束名</b>：<c>null</c> / 空 → 默认 <c>CK_&lt;表名&gt;</c>。
        /// 一张表要加多条 CHECK 时必须显式命名，否则第二条撞名。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="checkExpression">检查表达式（不含外层 <c>CHECK (…)</c>）。</param>
        /// <param name="constraintName">约束名，可为 null。</param>
        string RenderAddCheckConstraint(string schema, string table, string checkExpression, string constraintName);

        /// <summary>
        /// 事后删检查约束。
        /// <para>
        /// SQL Server / PostgreSQL / Oracle 走 <c>DROP CONSTRAINT &lt;名字&gt;</c>；
        /// <b>MySQL 走 <c>DROP CHECK &lt;名字&gt;</c></b>（8.0.16+；<c>DROP CONSTRAINT</c>
        /// 要 8.0.19+ 才认 CHECK）。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">约束名（必填，无默认可推断）。</param>
        string RenderDropCheckConstraint(string schema, string table, string constraintName);

        // ───────────────── 约束改名（D375） ─────────────────

        /// <summary>
        /// 给已有约束改名（主键 / 唯一 / 外键 / 检查）。
        /// <para>
        /// <b>只改名字，不改定义</b>：约束覆盖的列、引用目标、检查表达式都保持原样。
        /// SQL Server / PostgreSQL / Oracle 能做；<b>MySQL 与 SQLite 没有这个语法</b>，
        /// 它们的实现<b>直接抛</b>（与 D370 的 <c>CreateIndexIfNotExists</c> 在 MySQL 上同一形态）。
        /// 不提供「删了重建」的近似写法：重建会短暂失去约束保护，且失败时没有回滚兜底。
        /// </para>
        /// <para>
        /// <b>不预检依赖</b>：SQL Server 的 <c>sp_rename</c> 官方文档明确说会给依赖对象留下失效引用
        /// （视图 / 存储过程 / 触发器里的旧名）。本库照渲染，但不在文档里假装安全 —— 改名前的依赖清点
        /// 是调用方的事。
        /// </para>
        /// <para>
        /// <b>不预检重名</b>：新名字与表上已有约束撞名 ⇒ 数据库报错。那是目录状态，不猜。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">现有约束名（必填，无默认可推断）。</param>
        /// <param name="newName">新约束名（裸名，不能带 schema）。</param>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有约束改名语法（MySQL / SQLite）。</exception>
        string RenderRenameConstraint(string schema, string table, string constraintName, string newName);

        // ───────────────── 改 / 删默认值（D379） ─────────────────

        /// <summary>
        /// 事后设置（或改）列的默认值（D379）。
        /// <para>
        /// <b>为什么单独开一个方法</b>：<see cref="RenderAlterColumn"/> 只接收一个完整的
        /// <see cref="DdlColumn"/>（类型 + 可空 + 默认值），改默认值不必也知道类型与可空 ——
        /// 而 SQL Server 的 <c>ALTER COLUMN</c> <b>根本不接受 DEFAULT</b>（默认值挂在独立约束上），
        /// 所以它走 <c>ADD CONSTRAINT … DEFAULT … FOR …</c>，与其余三家不是同一条语句。
        /// </para>
        /// <para>
        /// <b>一条列只能有一个默认值</b>：SQL Server 在列已有默认值时这条会报「已存在」，
        /// 它会拒绝而不是替换。要「改」请先用 <see cref="RenderDropColumnDefault"/> 删掉旧的
        /// （旧名可读 <c>DdlColumn.DefaultConstraintName</c>）。「先查再删」是本库刻意不做的：
        /// 那是目录状态，查完到执行之间还有窗口。
        /// </para>
        /// <para>
        /// <b>约束名只有 SQL Server 兑现</b>：它必须有名字（<c>ADD CONSTRAINT</c> 的语法要求），
        /// <c>null</c> / 空 → 默认 <c>DF_&lt;表&gt;_&lt;列&gt;</c>。其余四家的默认值是列属性，
        /// <b>给了名字就抛</b>（<c>DDL.DEFAULT</c>）—— 静默丢掉等于让调用方以为建出了一个能按名删的对象。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="defaultSql">默认值表达式（原样进 SQL，如 <c>0</c> / <c>'x'</c> / <c>getdate()</c>）。</param>
        /// <param name="constraintName">默认值约束名（只有 SQL Server 用），可为 null。</param>
        string RenderSetColumnDefault(
            string schema, string table, string column, string defaultSql, string constraintName);

        /// <summary>
        /// 事后删除列的默认值（D379）。<b>只删默认值，不动类型 / 可空 / 数据</b>。
        /// <para>
        /// 四家写法：SQL Server <c>DROP CONSTRAINT</c>（按名字）、
        /// PostgreSQL / MySQL <c>ALTER COLUMN … DROP DEFAULT</c>、
        /// Oracle <c>MODIFY (列 DEFAULT NULL)</c>（<b>它没有 DROP DEFAULT 语法</b>）。
        /// </para>
        /// <para>
        /// 默认名与 <see cref="RenderSetColumnDefault"/> 同一口径（<c>DF_&lt;表&gt;_&lt;列&gt;</c>）；
        /// 表不是本库建的、名字对不上时数据库会报「约束不存在」—— 那种情况请显式传名字。
        /// </para>
        /// <para>
        /// <b>删完之后「省略该列」的行为不统一</b>（真库实测）：PostgreSQL / SQL Server / Oracle 上
        /// 可空列回到「省略即 <c>NULL</c>」；<b>MySQL 则变成「不许省略」</b>（未写值的 INSERT 报 1364）——
        /// 它把「没有默认值」实现成「必须显式给值」。要让 MySQL 的可空列回到「省略即 NULL」，
        /// 需要的是 <c>SET DEFAULT NULL</c>（那不是「删」，且在 NOT NULL 列上非法），本库不替你做这个替换。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="constraintName">默认值约束名（只有 SQL Server 用），可为 null。</param>
        string RenderDropColumnDefault(string schema, string table, string column, string constraintName);

        // ───────────────── 改名与改注释（D369） ─────────────────

        /// <summary>
        /// 表改名。五方言都是一条语句。
        /// <para>
        /// <b>不会连带改依赖</b>：视图 / 触发器 / 存储过程里的旧名引用、以及主键 / 索引 / 约束的<b>名字</b>
        /// 都不跟着变（SQL Server 官方文档明确要求手工处理）。本库不静默刷新 ——
        /// 那会动到用户的库对象，属于「猜用户意图」。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">旧表名（裸名）。</param>
        /// <param name="newName">新表名（裸名，不是限定名）。</param>
        string RenderRenameTable(string schema, string table, string newName);

        /// <summary>
        /// 把表移到另一个 schema（D391）。三家写法完全不同：
        /// SQL Server <c>ALTER SCHEMA &lt;目标&gt; TRANSFER &lt;源.表&gt;</c>、
        /// PostgreSQL <c>ALTER TABLE &lt;源.表&gt; SET SCHEMA &lt;目标&gt;</c>、
        /// MySQL <c>RENAME TABLE &lt;源库.表&gt; TO &lt;目标库.表&gt;</c>（它的 schema 就是 database）。
        /// <para>
        /// <b>Oracle / SQLite 直接抛 <c>DDL.SCHEMA</c></b>：Oracle 的 schema 就是用户（表归属随创建用户，
        /// 没有改归属的语句）；SQLite 的 schema 只是连接上的附件别名（没有跨附件库搬表的语句）。
        /// </para>
        /// <para>
        /// <b>随表走的东西</b>（真库实测）：数据、主键 / 唯一 / 外键 / CHECK 约束、索引都保留，
        /// 指向它的外键仍有效且引用自动指向新 schema（SS / PG / MySQL 三家一致）。
        /// 但索引与约束的<b>名字本身不改</b>（那是改名 / 改约束的职责）。
        /// </para>
        /// <para>
        /// <b>目标 schema 不存在 / 目标表已存在 / 源表不存在</b>都是数据库运行期报错：
        /// SS 报「schema 不存在 / 对象已存在 / 找不到对象」，PG <c>3F000</c> / <c>42P07</c> / <c>42P01</c>，
        /// MySQL <c>Unknown database</c> / <c>Table … already exists</c> / <c>Table … doesn't exist</c>。
        /// 本库<b>不</b>替调用方建目标 schema、不覆盖目标表、不静默跳过。
        /// </para>
        /// </summary>
        /// <param name="schema">源 schema（可空；MySQL 上 null 表示当前数据库）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="newSchema">目标 schema（裸名）。</param>
        string RenderSetTableSchema(string schema, string table, string newSchema);

        /// <summary>
        /// 列改名。五方言都是一条语句。
        /// <para>
        /// SQLite 需要 3.25+（<c>ALTER TABLE … RENAME COLUMN</c>），本项目基线 3.41 实测通过。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">旧列名（裸名）。</param>
        /// <param name="newName">新列名（裸名）。</param>
        string RenderRenameColumn(string schema, string table, string column, string newName);

        /// <summary>
        /// 设置表注释。<c>null</c> / 空串 = 清除注释（四家的语法都支持）。
        /// <para>
        /// SQL Server 走扩展属性：<b>属性已存在要用 <c>sp_updateextendedproperty</c>，不存在要用 add</b> ——
        /// 这两条语句的失败行为不对称（update 在属性不存在时报错），所以实现里必须先判断再发，
        /// 或在一条 T-SQL 里做 IF EXISTS。实现细节见各方言。
        /// </para>
        /// </summary>
        string RenderSetTableComment(string schema, string table, string comment);

        /// <summary>
        /// 设置列注释。<c>null</c> / 空串 = 清除注释。
        /// <para>
        /// <b>MySQL 在构建期否决</b>（能力位 <c>AltersColumnComment</c> = false）：它改列注释只能走
        /// <c>MODIFY COLUMN</c>，而 <c>MODIFY</c> 必须重写完整列定义 —— 只给注释会把类型 / 可空 /
        /// 默认值 / 自增一起丢掉，且不报错。这是静默改坏表结构，本库宁可不做。
        /// </para>
        /// </summary>
        string RenderSetColumnComment(string schema, string table, string column, string comment);

        /// <summary>
        /// 重建索引（D383）：按当前定义重写索引的物理结构，<b>不改键列 / 谓词 / 覆盖列</b>。
        /// <para>
        /// 四家的写法与<b>定位方式</b>都不同：
        /// SQL Server <c>ALTER INDEX &lt;索引&gt; ON &lt;表&gt; REBUILD</c>（要表名）；
        /// PostgreSQL <c>REINDEX INDEX &lt;schema&gt;.&lt;索引&gt;</c>（索引是 schema 级对象，
        /// 且<b>必须全限定</b> —— 只给裸名会按 <c>search_path</c> 找，找不到就报「关系不存在」，
        /// 真库实测）；Oracle <c>ALTER INDEX &lt;索引&gt; REBUILD</c>（<b>不带 <c>ON</c></b>，带了是
        /// <c>ORA-02243</c>）；SQLite <c>REINDEX &lt;索引&gt;</c>（<b>没有 <c>INDEX</c> 关键字</b>，
        /// 写成 <c>REINDEX INDEX x</c> 是语法错误）。
        /// </para>
        /// <para>
        /// <b>MySQL 必定抛出</b>：它既没有 <c>REINDEX</c>，也没有 <c>ALTER INDEX … REBUILD</c>
        /// （真库实测两者都是 1064）。<c>OPTIMIZE TABLE</c> 不是同一件事 —— 它重建的是整表
        /// （含统计信息与碎片整理），不是「按定义重写这个索引」，本库不代为降级。
        /// </para>
        /// <para>
        /// <b>PostgreSQL 额外限制</b>：<c>REINDEX INDEX</c> 会锁表（要并发请用
        /// <c>REINDEX INDEX CONCURRENTLY</c>，本库不发）。重建期间索引短暂不可用。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。SQL Server 用它定位；其余方言忽略（PostgreSQL 用 schema）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有重建索引语法（MySQL）。</exception>
        string RenderRebuildIndex(string schema, string table, string indexName);

        /// <summary>
        /// 设置索引注释（D383）。<c>null</c> / 空串 = 清除注释。
        /// <para>
        /// <b>只有两家会兑现</b>：
        /// </para>
        /// <list type="bullet">
        /// <item><b>PostgreSQL</b> <c>COMMENT ON INDEX &lt;schema&gt;.&lt;索引&gt; IS '…'</c>
        /// —— 与 <see cref="RenderRebuildIndex"/> 同一坑：<b>必须全限定</b>，
        /// 裸名报「关系不存在」（真库实测）。清空写 <c>IS NULL</c>；</item>
        /// <item><b>SQL Server</b> 走扩展属性（<c>class = 7</c>，<c>minor_id</c> = <c>index_id</c>），
        /// 与表 / 列注释同一套「先判存在再 update / add」结构。</item>
        /// </list>
        /// <para>
        /// <b>其余三家直接抛</b>：
        /// </para>
        /// <list type="bullet">
        /// <item><b>Oracle</b>：<c>COMMENT ON INDEX</c> 不存在，报 <c>ORA-32594</c>
        /// （「COMMENT 命令的对象类别无效」，真库实测）—— 清单原标它支持，是第四处方言格子错误；</item>
        /// <item><b>MySQL</b>：索引注释只能在 <c>ALTER TABLE … ADD INDEX … COMMENT '…'</c> 里
        /// <b>建索引时</b>写进 <c>information_schema.STATISTICS.INDEX_COMMENT</c>，
        /// <b>没有修改已存在索引注释的语法</b>。要改只能删了重建 —— 那会丢索引期间的可用性，
        /// 本库不代做；</item>
        /// <item><b>SQLite</b>：没有注释语法（与 <see cref="RenderSetTableComment"/> 同一事实）。</item>
        /// </list>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。SQL Server 用它定位；PostgreSQL / SQLite 忽略。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="comment">注释文本；<c>null</c> / 空 = 清除。</param>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有索引注释（Oracle / MySQL / SQLite）。</exception>
        string RenderSetIndexComment(string schema, string table, string indexName, string comment);

        /// <summary>
        /// 建序列（D384）。<b>只有三家有序列</b>：SQL Server / PostgreSQL / Oracle。
        /// <para>
        /// <b>MySQL 与 SQLite 直接抛</b>：它们没有序列对象（MySQL 是 <c>AUTO_INCREMENT</c>、
        /// SQLite 是 <c>AUTOINCREMENT</c>，都是<b>列属性</b>）。没有等价的
        /// <c>CREATE SEQUENCE</c> —— 不降级成自增列，因为那是另一个对象：
        /// 不能跨表共享、不能单独取值、也不能回退。
        /// </para>
        /// <para>
        /// 三家拼写差异（都在真库跑过）：
        /// </para>
        /// <list type="bullet">
        /// <item>SQL Server：<c>CREATE SEQUENCE [s].[n] START WITH 5 INCREMENT BY 2
        /// MINVALUE 1 MAXVALUE 1000 CACHE 3 NO CYCLE</c>（<c>NO CACHE</c> 两个词）；</item>
        /// <item>PostgreSQL：同上，但<b>没有 <c>NO CACHE</c></b>（写成 <c>NO CACHE</c> 报 42601）；</item>
        /// <item>Oracle：<c>… CACHE 3 NOCYCLE</c>（<b>一个词</b>），且
        /// <c>CACHE 1</c> 报 <c>ORA-04010</c>（「CACHE 的值数必须大于 1」）。</item>
        /// </list>
        /// </summary>
        /// <param name="sequence">序列定义。</param>
        /// <returns>一条建序列语句。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有序列对象（MySQL / SQLite）。</exception>
        string RenderCreateSequence(DdlSequence sequence);

        /// <summary>
        /// 改序列（D384）：<c>RESTART</c> / <c>INCREMENT BY</c> / <c>CACHE</c>，
        /// <b>每项一条语句</b>（顺序规则各家不同，合并写等于把「顺序」押在方言上）。
        /// <para>
        /// <b>Oracle 的重启写法是 <c>RESTART START WITH n</c></b>，写成 <c>RESTART WITH n</c>
        /// 报 <c>ORA-00933: SQL 命令未正确结束</c>（真库实测）；SQL Server 与 PostgreSQL 都是
        /// <c>RESTART WITH n</c>。
        /// </para>
        /// </summary>
        /// <param name="alter">改序列定义（至少一项）。</param>
        /// <returns>按执行顺序排好的语句列表（1–3 条）。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有序列对象（MySQL / SQLite）。</exception>
        IList<string> RenderAlterSequence(DdlSequenceAlter alter);

        /// <summary>删序列（D384）：<c>DROP SEQUENCE &lt;schema&gt;.&lt;名&gt;</c>，三家同一句法。</summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="sequenceName">序列名（必填）。</param>
        /// <returns>一条删序列语句。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有序列对象（MySQL / SQLite）。</exception>
        string RenderDropSequence(string schema, string sequenceName);

        /// <summary>
        /// 取序列的下一个值（D384）—— 返回的是<b>一条查询</b>，由核心层执行并读回一格。
        /// <para>
        /// <b>它改状态</b>（<c>NEXTVAL</c> 会推进序列），所以核心层按
        /// <c>SqlStatementKind.Ddl</c> 发出去（按写处理、走主连接），不按只读查询路由。
        /// </para>
        /// <list type="bullet">
        /// <item>SQL Server：<c>SELECT NEXT VALUE FOR [s].[n]</c>；</item>
        /// <item>PostgreSQL：<c>SELECT nextval('"s"."n"')</c> —— <b>要求字符串形态</b>
        /// （<c>regclass</c>），不是标识符；所以标识符要先引用再拼进<b>单引号字面量</b>，
        /// 且必须全限定：裸名在 schema 不在 <c>search_path</c> 时报 42P01；</item>
        /// <item>Oracle：<c>SELECT "s"."n".NEXTVAL FROM DUAL</c>。</item>
        /// </list>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="sequenceName">序列名（必填）。</param>
        /// <returns>一条取值查询。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有序列对象（MySQL / SQLite）。</exception>
        string RenderSequenceNextValue(string schema, string sequenceName);

        // ───────────────── 库 / schema 作用域（D387） ─────────────────

        /// <summary>
        /// 建 schema（D387）：<c>CREATE SCHEMA &lt;name&gt;</c>。
        /// <para>
        /// <b>五家不是同一个东西</b>（真库实测 / 官方语义）：
        /// </para>
        /// <list type="bullet">
        /// <item><b>SQL Server / PostgreSQL</b>：真正的命名空间。<b>允许在事务内执行</b>
        /// （DDL 受事务保护，真库实测可回滚）；</item>
        /// <item><b>MySQL</b>：schema 就是 database —— 渲染成 <c>CREATE DATABASE</c>，
        /// 语义与 <see cref="RenderCreateDatabase"/> 完全相同；</item>
        /// <item><b>Oracle</b>：schema = 用户名，没有「建 schema」这回事
        /// （<c>CREATE SCHEMA AUTHORIZATION</c> 只是给当前用户批量建对象）⇒ 抛 <c>DDL.SCHEMA</c>；</item>
        /// <item><b>SQLite</b>：没有 schema 层（<c>ATTACH</c> 只是别名）⇒ 抛 <c>DDL.SCHEMA</c>。</item>
        /// </list>
        /// </summary>
        /// <param name="name">schema 名（裸名，不能带 <c>.</c>）。</param>
        /// <returns>一条建 schema 语句。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">Oracle / SQLite 没有 schema 对象。</exception>
        string RenderCreateSchema(string name);

        /// <summary>
        /// 删 schema（D387）：<c>DROP SCHEMA &lt;name&gt;</c>。
        /// <para>
        /// <b>「删 schema」的破坏范围五家不同</b>：
        /// </para>
        /// <list type="bullet">
        /// <item><b>SQL Server</b>：schema 里还有对象时<b>报错</b>（真库实测：
        /// <c>Cannot drop schema … because it is being referenced by object …</c>），必须先手工删对象；</item>
        /// <item><b>PostgreSQL</b>：默认 <c>RESTRICT</c>，非空报 <c>2BP01</c>；要连带删用
        /// <c>CASCADE</c> —— 本库<b>不提供</b> cascade 参数（那是另一件事，见 D387）；</item>
        /// <item><b>MySQL</b>：<c>DROP SCHEMA</c> 等同 <c>DROP DATABASE</c>，<b>总是连带删掉库内全部对象</b>
        /// （真库实测：库里有表也照样成功）⇒ <b>直接抛 <c>DDL.SCHEMA</c></b>，
        /// 不把「删命名空间」放大成「删整个库」；确认要删库请用 <see cref="RenderDropDatabase"/>；</item>
        /// <item><b>Oracle / SQLite</b>：没有 schema 对象 ⇒ 抛 <c>DDL.SCHEMA</c>。</item>
        /// </list>
        /// <para>
        /// <b>不预检「是否为空 / 是否存在」</b>：那是目录状态，查完到执行之间还有窗口；
        /// 由数据库报错，本库不猜。
        /// </para>
        /// </summary>
        /// <param name="name">schema 名（裸名，不能带 <c>.</c>）。</param>
        /// <returns>一条删 schema 语句。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">Oracle / SQLite 没有 schema 对象；MySQL 拒绝放大成删库。</exception>
        string RenderDropSchema(string name);

        /// <summary>
        /// 建数据库（D387）：<c>CREATE DATABASE &lt;name&gt;</c>。
        /// <para>
        /// <b>SQL Server / PostgreSQL / MySQL 三家兑现（真库实测）</b>；两边都有硬限制：
        /// </para>
        /// <list type="bullet">
        /// <item><b>SQL Server</b>：不能在多语句事务内执行
        /// （<c>CREATE DATABASE statement not allowed within multi-statement transaction</c>，
        /// 真库实测）；它必须是批处理里的第一条 / 唯一一条语句 —— 本库每次只发一条命令；</item>
        /// <item><b>PostgreSQL</b>：不能在事务块内执行（真库 <c>25001</c>）；</item>
        /// <item><b>MySQL</b>：DDL 隐式提交，事务内调用会静默结束事务。</item>
        /// </list>
        /// <para>
        /// 所以执行路径统一要求<b>先结束事务</b>（由 <c>DdlCapabilityGuard.EnsureOutsideTransaction</c> 拦），
        /// 与「DDL 隐式提交」那条能力位是两件事：这里即使 SQL Server / PostgreSQL 可回滚 DDL，
        /// 这两种语句本身也不许进事务。
        /// </para>
        /// <para>
        /// <b>Oracle 与 SQLite 直接抛 <c>DDL.DATABASE</c></b>：Oracle 的 <c>CREATE DATABASE</c>
        /// 要 SYSDBA 且实例处于 NOMOUNT，不是普通连接能做的事；SQLite 的「数据库」就是文件，
        /// 由连接串决定（新建文件 / 换连接串），没有 SQL 语句。
        /// </para>
        /// </summary>
        /// <param name="name">库名（裸名，不能带 <c>.</c>）。</param>
        /// <returns>一条建库语句。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">Oracle / SQLite 没有该作用域。</exception>
        string RenderCreateDatabase(string name);

        /// <summary>
        /// 删数据库（D387）：<c>DROP DATABASE &lt;name&gt;</c>。
        /// <para>
        /// <b>SQL Server / PostgreSQL / MySQL 三家兑现（真库实测）</b>，且都<b>不能在事务内执行</b>
        /// （PostgreSQL <c>25001</c>、SQL Server 同样拒绝；MySQL 隐式提交）——
        /// 执行路径统一要求先结束事务。
        /// </para>
        /// <para>
        /// <b>不预检「是否存在 / 是否当前库 / 是否还有人连着」</b>：那是目录与连接状态，
        /// 由数据库报错（例如 PostgreSQL 不能删当前库、SQL Server 有活动连接时删除失败）。
        /// 也不提供 <c>IF EXISTS</c>：本库只有「普通删」这一个出口，幂等形态等有明确需求再做。
        /// </para>
        /// <para>
        /// <b>Oracle / SQLite 抛 <c>DDL.DATABASE</c></b>（理由同 <see cref="RenderCreateDatabase"/>）。
        /// </para>
        /// </summary>
        /// <param name="name">库名（裸名，不能带 <c>.</c>）。</param>
        /// <returns>一条删库语句。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">Oracle / SQLite 没有该作用域。</exception>
        string RenderDropDatabase(string name);

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <summary>
        /// <b>会话级</b>外键检查开关是否要求「事务外」（D388）。
        /// <para>
        /// 只有 SQLite 为 <c>true</c>：<c>PRAGMA foreign_keys</c> 在事务内<b>静默空操作</b>
        /// （真库实测：事务内写 <c>OFF</c> 后值仍是 1、孤儿行照样被拒），必须由执行路径构建期拦。
        /// PostgreSQL / MySQL 的会话开关事务内可用（PG 的设置随事务回滚撤销；MySQL 的设置<b>不</b>随回滚撤销）。
        /// </para>
        /// </summary>
        bool SessionForeignKeyChecksRequireOutsideTransaction { get; }

        /// <summary>
        /// <b>表级</b>关闭外键检查（D388）：只关「定义在这张表上的外键约束」（子表一侧）。
        /// <para>
        /// <b>只有 SQL Server 与 Oracle 兑现</b>：两家都不存在「只关外键」的静态 ALL 写法 ——
        /// SQL Server 的 <c>NOCHECK CONSTRAINT ALL</c> 会连带关掉 CHECK 约束、Oracle 则要逐条按名写，
        /// 所以渲染器各自按目录逐条拼（SQL Server 是 T-SQL 批、Oracle 是匿名块）。
        /// PostgreSQL / MySQL / SQLite 没有按表开关外键的语句 ⇒ 抛 <c>DDL.FK_CHECK</c>，
        /// 请改用 <see cref="RenderSessionForeignKeyChecks"/>。
        /// </para>
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <returns>一条语句（SQL Server 是 T-SQL 批，Oracle 是 PL/SQL 匿名块）。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有表级开关（PostgreSQL / MySQL / SQLite）。</exception>
        string RenderDisableTableForeignKeyChecks(string schema, string table);

        /// <summary>
        /// <b>表级</b>恢复外键检查（D388）。<paramref name="validateExisting"/> = false 时
        /// <b>不复验已有行</b>（与 PostgreSQL / MySQL / SQLite 的会话开关「不追溯校验」同口径）：
        /// SQL Server <c>WITH NOCHECK CHECK CONSTRAINT</c>、Oracle <c>ENABLE NOVALIDATE CONSTRAINT</c>。
        /// 为 true 时连已有孤儿行一起校验，有违规行则数据库拒绝（SQL Server 冲突错误 / Oracle <c>ORA-02298</c>）。
        /// 只有 SQL Server 与 Oracle 兑现。
        /// </summary>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="validateExisting">是否复验表里已有行。</param>
        /// <returns>一条语句。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有表级开关（PostgreSQL / MySQL / SQLite）。</exception>
        string RenderEnableTableForeignKeyChecks(string schema, string table, bool validateExisting);

        /// <summary>
        /// <b>会话级</b>外键检查开关（D388）；<paramref name="enabled"/> = false 为关、true 为开。
        /// <para>
        /// <b>只有 PostgreSQL / MySQL / SQLite 兑现</b>（SQL Server / Oracle 没有会话级开关 ⇒ 抛 <c>DDL.FK_CHECK</c>）：
        /// </para>
        /// <list type="bullet">
        /// <item><b>PostgreSQL</b> <c>SET session_replication_role = replica</c> / <c>origin</c>
        /// （<b>需超级用户</b>，或 PG15+ <c>GRANT SET ON PARAMETER session_replication_role</c>；真库实测）；
        /// 事务内设置随回滚撤销；</item>
        /// <item><b>MySQL</b> <c>SET FOREIGN_KEY_CHECKS = 0</c> / <c>1</c>（会话级；
        /// 真库实测：<b>不随事务回滚撤销</b>）；</item>
        /// <item><b>SQLite</b> <c>PRAGMA foreign_keys = OFF</c> / <c>ON</c>（连接级；
        /// 事务内是静默空操作，见 <see cref="SessionForeignKeyChecksRequireOutsideTransaction"/>）。</item>
        /// </list>
        /// <para>
        /// <b>连接池会复用会话</b>：调用方必须成对调用并在 <c>finally</c> 里恢复，否则开关会泄漏给下一个借到该连接的请求。
        /// 三家都<b>不追溯校验</b>已有行。
        /// </para>
        /// </summary>
        /// <param name="enabled">true = 恢复外键检查；false = 临时关闭。</param>
        /// <returns>一条会话设置语句。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言没有会话级开关（SQL Server / Oracle）。</exception>
        string RenderSessionForeignKeyChecks(bool enabled);
    }
}
