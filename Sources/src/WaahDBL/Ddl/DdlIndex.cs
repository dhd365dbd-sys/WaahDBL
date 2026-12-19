using System.Collections.Generic;

namespace WaahDBL.Ddl
{
    /// <summary>
    /// 建索引定义（D364，D368 起支持方向）。索引一律单独发 <c>CREATE INDEX</c>，不内联进建表语句。
    /// <para>
    /// <b>方向在列上表达</b>：<c>Columns</c> 收 <see cref="DdlIndexColumn"/>，
    /// <c>Descending = false</c> 渲染时不写 <c>ASC</c>（五家默认升序），
    /// <c>true</c> 渲染 <c>DESC</c>。这是 D368 的破坏性变更：
    /// 此前 <c>Columns</c> 是 <c>IList&lt;string&gt;</c>，写不出方向，
    /// 而读侧 <see cref="TableIndexColumnDefinition.Descending"/> 读得到、比对却不比 ——
    /// 用户看到 <c>IsSame == true</c> 会以为方向也对上了。
    /// </para>
    /// </summary>
    public sealed class DdlIndex
    {
        /// <summary>索引名（裸名）。必填 —— 删索引时用它定位。</summary>
        public string Name { get; set; }

        /// <summary>参与索引的列（按顺序，含升 / 降序）。</summary>
        public IList<DdlIndexColumn> Columns { get; set; }

        /// <summary>唯一索引。</summary>
        public bool IsUnique { get; set; }

        /// <summary>
        /// 部分（筛选）索引的谓词，<b>原样 SQL</b>，渲染为 <c>WHERE &lt;原文&gt;</c>。
        /// <c>null</c> / 空 = 不限行，索引覆盖全表。
        /// <para>
        /// <b>只有三家有</b>：SQL Server（筛选索引）、PostgreSQL、SQLite。
        /// MySQL 与 Oracle 没有等价语法，它们的渲染器<b>直接抛</b> ——
        /// 静默丢掉谓词会建出一个「覆盖全表」的索引：语句成功、索引也可用，
        /// 但体积与写放大都变了，而且没有任何提示。
        /// </para>
        /// <para>
        /// <b>谓词里的列名必须与建表时一致</b>（与 <see cref="DdlColumn.Check"/> 同一口径）：
        /// Oracle 不涉及，但 PG 的引用标识符区分大小写，写 <c>status</c> 而列是 <c>"Status"</c>
        /// 会报「列不存在」。
        /// </para>
        /// <para>
        /// <b>SQL Server 的前置条件</b>：筛选索引要求会话 <c>QUOTED_IDENTIFIER ON</c>（默认是开的），
        /// 且谓词里不能引用计算列 / 跨表列。本库照渲染，不预检。
        /// </para>
        /// </summary>
        public string Filter { get; set; }

        /// <summary>
        /// 非键的覆盖列（<c>INCLUDE (…)</c>）。这些列不进 B 树的键，只挂在叶级，
        /// 用于让查询「只读索引」而不回表。
        /// <para>
        /// <b>只有两家有</b>：SQL Server、PostgreSQL（11+）。其余三家没有 <c>INCLUDE</c> 关键字，
        /// 渲染器<b>直接抛</b> —— 把它们并进键列会改变键的顺序语义（前导列、唯一性判定都变），
        /// 那是另一条索引，不是同一件事的降级写法。
        /// </para>
        /// <para>
        /// <b>顺序有意义</b>：目录里的 <c>INCLUDE</c> 列顺序与查询能否命中无关，但与
        /// <c>sys.index_columns</c> / <c>pg_index.indkey</c> 的读回结果一致 —— 本库按给定顺序渲染。
        /// </para>
        /// </summary>
        public IList<string> IncludeColumns { get; set; }

        /// <summary>
        /// 在线建索引：建的时候<b>不阻塞表上的 DML</b>（D382）。
        /// <para>
        /// <b>四家的写法完全不同</b>，同一个语义四种语法：
        /// SQL Server <c>WITH (ONLINE = ON)</c>、PostgreSQL
        /// <c>CREATE INDEX CONCURRENTLY</c>、MySQL <c>ALGORITHM=INPLACE LOCK=NONE</c>、
        /// Oracle <c>ONLINE</c>。SQLite 没有这个概念（单写者本地库）⇒ 渲染器<b>直接抛</b>，
        /// 去掉本属性即可。
        /// </para>
        /// <para>
        /// <b>PostgreSQL 有两个专属坑，本库无法替你规避</b>：
        /// ① <c>CONCURRENTLY</c> <b>不能在事务块内执行</b>（报 <c>25001</c>）——
        /// <c>db.Ddl.CreateIndex</c> 自己不包事务，但你若在 <c>BeginTransaction</c> 之后调用就会失败；
        /// ② 并发建索引失败（唯一性冲突、被取消）会留下一个 <b>INVALID 索引</b>：
        /// 它<b>存在</b>（占名字、占磁盘）但<b>不可用</b>，查询不会走它，也不会报错。
        /// 本库只发一条语句、不做事后校验，要确认请自己查：
        /// <c>SELECT c.relname FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE NOT i.indisvalid</c>，
        /// 发现后 <c>DROP INDEX</c> 重建。
        /// </para>
        /// <para>
        /// <b>SQL Server 的版次限制本库不判</b>：<c>ONLINE = ON</c> 只有企业版 / 开发者版支持，
        /// 标准版会报错。本库照渲染（静默降级成「离线建」才是更坏的行为：调用方以为没锁表）。
        /// </para>
        /// <para>
        /// <b>建表语句内联的索引忽略本属性</b>（MySQL 幂等建表的 <c>KEY</c> 子句）：
        /// 那条语句里的索引随新表一起出生，不存在需要让路的并发 DML。
        /// MySQL 那个出口若<b>显式</b>给了 <see cref="Online"/> 会抛 —— 内联 <c>KEY</c> 接受不了
        /// <c>ALGORITHM</c> / <c>LOCK</c>，静默丢掉等于让调用方以为这次建表是「在线」的。
        /// </para>
        /// </summary>
        public bool Online { get; set; }

        /// <summary>
        /// 索引访问方法（<c>USING &lt;method&gt;</c>），<c>null</c> / 空 = 用方言默认方法（D383）。
        /// <para>
        /// <b>只有 PostgreSQL 有</b>：<c>btree</c>（默认）/ <c>hash</c> / <c>gin</c> / <c>gist</c> /
        /// <c>brin</c> / <c>spgist</c>，以及扩展带来的方法（<c>hnsw</c>、<c>ivfflat</c>）。
        /// 其余四家渲染器<b>直接抛</b>：
        /// </para>
        /// <list type="bullet">
        /// <item><b>MySQL</b> 接受 <c>CREATE INDEX … USING HASH</c> 语法，但 InnoDB
        /// <b>静默忽略</b>（只支持 BTREE）—— 真库实测语句成功、索引建出，方法却不是 HASH。
        /// 静默忽略就是「建出的索引与预期不同」，所以拦在构建期；</item>
        /// <item><b>Oracle</b> 的 <c>BITMAP</c> 是另一条语句（<c>CREATE BITMAP INDEX</c>）、
        /// <c>IOT</c> 是表类型，都不是「同一个 CREATE INDEX 的方法参数」；</item>
        /// <item><b>SQL Server</b> 只有聚簇 / 非聚簇（<see cref="Clustered"/>），没有可插拔方法；</item>
        /// <item><b>SQLite</b> 只有 B 树。</item>
        /// </list>
        /// <para>
        /// <b>不做方法名白名单</b>：扩展能注册新方法，白名单会把合法用法挡在外面。
        /// 只校验形态（标识符），拼不出注入。
        /// </para>
        /// </summary>
        public string Method { get; set; }

        /// <summary>
        /// 聚簇 / 非聚簇索引（D383）。<c>null</c> = 不写，用方言默认；<c>true</c> = <c>CLUSTERED</c>；
        /// <c>false</c> = <c>NONCLUSTERED</c>（显式写出）。
        /// <para>
        /// <b>只有 SQL Server 有</b>，其余四家渲染器<b>直接抛</b> —— 它们没有「同一个索引可以是聚簇
        /// 或非聚簇」这个概念：
        /// </para>
        /// <list type="bullet">
        /// <item><b>MySQL</b>：主键即聚簇索引，聚簇性由「是不是主键」决定，不能单独声明；</item>
        /// <item><b>PostgreSQL</b>：<c>CLUSTER</c> 是<b>一次性重排表的维护命令</b>，不是索引属性 ——
        /// 建完就失效，后续插入不保证聚簇。把它当「聚簇索引」渲染是概念错位；</item>
        /// <item><b>Oracle</b>：聚簇是<b>表</b>的组织方式（<c>IOT</c> / cluster），不是索引属性；</item>
        /// <item><b>SQLite</b>：所有索引都是 B 树，表按 rowid 组织。</item>
        /// </list>
        /// <para>
        /// <b>一张表最多一个聚簇索引</b>，且它决定行的物理顺序 —— 已经有时再建会报错。
        /// 那是目录状态，本库不预检。
        /// </para>
        /// </summary>
        public bool? Clustered { get; set; }

        /// <summary>构造空定义（<see cref="Columns"/> / <see cref="IncludeColumns"/> 已初始化）。</summary>
        public DdlIndex()
        {
            Columns = new List<DdlIndexColumn>();
            IncludeColumns = new List<string>();
        }
    }
}
