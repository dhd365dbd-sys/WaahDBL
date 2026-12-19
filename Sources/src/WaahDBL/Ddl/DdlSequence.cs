namespace WaahDBL.Ddl
{
    /// <summary>
    /// 建序列定义（D384）。
    /// <para>
    /// <b>只有三家有序列</b>：SQL Server（2012+）、PostgreSQL、Oracle。
    /// MySQL 与 SQLite 没有序列对象（MySQL 用 <c>AUTO_INCREMENT</c>、SQLite 用 <c>AUTOINCREMENT</c>，
    /// 语义不同且绑定在列上），它们的渲染器<b>直接抛</b> —— 不降级成「自增列」：
    /// 那会把一个可跨表共享、可单独取值 / 回退的对象换成列属性，读回的值也不一样。
    /// </para>
    /// <para>
    /// <b>属性都可空</b>：<c>null</c> = 不写该子句，由服务器用默认值（三家默认都是
    /// 「从 1 起、步长 1、最小值 1、最大值随精度、无循环、缓存 1 或 20」）。
    /// 本库不替调用方补齐默认 —— 那会把方言默认值固化进 SQL，换方言时行为跟着变。
    /// </para>
    /// </summary>
    public sealed class DdlSequence
    {
        /// <summary>schema（可空，<c>null</c> = 不写前缀，用连接的默认 schema）。</summary>
        public string Schema { get; set; }

        /// <summary>序列名（裸名）。必填 —— 取值 / 修改 / 删除都靠它定位。</summary>
        public string Name { get; set; }

        /// <summary>起始值（<c>START WITH</c>）。<c>null</c> = 用服务器默认。</summary>
        public long? StartWith { get; set; }

        /// <summary>
        /// 步长（<c>INCREMENT BY</c>）。<c>null</c> = 用服务器默认（1）。
        /// <b>不能为 0</b>：三家都拒（第 0 步长不是「不递增」而是「非法定义」）。
        /// </summary>
        public long? IncrementBy { get; set; }

        /// <summary>最小值（<c>MINVALUE</c>）。<c>null</c> = 用服务器默认。</summary>
        public long? MinValue { get; set; }

        /// <summary>最大值（<c>MAXVALUE</c>）。<c>null</c> = 用服务器默认。</summary>
        public long? MaxValue { get; set; }

        /// <summary>
        /// 循环（<c>CYCLE</c>）。<c>false</c> 渲染 <c>NO CYCLE</c>（Oracle 是 <c>NOCYCLE</c>）。
        /// <para>
        /// <b>显式写出来</b>而不是省略：省略依赖各家默认值，而 Oracle 的 <c>NOCYCLE</c> 与
        /// SS / PG 的 <c>NO CYCLE</c> 是同一语义的两种拼写，写出来才能一眼比对。
        /// </para>
        /// </summary>
        public bool Cycle { get; set; }

        /// <summary>
        /// 缓存块数（<c>CACHE n</c>）。<c>null</c> = 不写该子句。
        /// <para>
        /// <b>必须 ≥ 1；Oracle 必须 ≥ 2</b>（真库实测 <c>CACHE 1</c> 报
        /// <c>ORA-04010: CACHE 的值数必须大于 1</c>）。SQL Server 与 PostgreSQL 的
        /// <c>CACHE 1</c> 都接受（<c>CACHE 0</c> 三家全拒）。
        /// </para>
        /// <para>
        /// <b>缓存与「号码不连续」是同一件事</b>：缓存值随实例崩溃 / 重启丢失，
        /// 序列号码就会出现空洞。这不是缺陷 —— Oracle 的默认 <c>CACHE 20</c> 本身就如此。
        /// </para>
        /// </summary>
        public int? Cache { get; set; }
    }

    /// <summary>
    /// 改序列定义（D384）：<c>RESTART</c> / <c>INCREMENT BY</c> / <c>CACHE</c> 三项，至少给一项。
    /// <para>
    /// <b>三项各自一条语句</b>，不合并成一条 <c>ALTER SEQUENCE … A B C</c>：
    /// 三家的子句顺序规则不同（Oracle 的 <c>RESTART</c> 与其它子句的先后、
    /// SQL Server 的 <c>RESTART</c> 必须在前），合并写等于把「顺序」这一维押在方言上，
    /// 而顺序错的报文只是 <c>ORA-00933</c> / 1064，指不出哪个词放错了位置。
    /// </para>
    /// <para>
    /// <b>Oracle 的重启写法与另外两家不同</b>：<c>RESTART START WITH n</c>；
    /// 写成 <c>RESTART WITH n</c> 报 <c>ORA-00933: SQL 命令未正确结束</c>（真库实测）。
    /// </para>
    /// </summary>
    public sealed class DdlSequenceAlter
    {
        /// <summary>schema（可空）。</summary>
        public string Schema { get; set; }

        /// <summary>序列名（裸名）。必填。</summary>
        public string Name { get; set; }

        /// <summary>重置到指定值（下一次取值就是它）。<c>null</c> = 不改。</summary>
        public long? RestartWith { get; set; }

        /// <summary>改步长。<c>null</c> = 不改；<b>不能为 0</b>。</summary>
        public long? IncrementBy { get; set; }

        /// <summary>改缓存块数。<c>null</c> = 不改；Oracle 必须 ≥ 2（同 <see cref="DdlSequence.Cache"/>）。</summary>
        public int? Cache { get; set; }
    }
}
