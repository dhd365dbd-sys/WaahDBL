namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 一个 <b>锁目标</b>：表别名 + 该表上的一个<b>真实列名</b>（V52 批次 A3）。
    /// <para>
    /// 为什么别名字符串不够：五方言对「锁哪张表」的写法分两派 ——
    /// <list type="bullet">
    /// <item><b>PG / MySQL</b>：<c>FOR UPDATE OF 表别名</c>，只要别名。</item>
    /// <item><b>Oracle</b>：<c>FOR UPDATE OF 列</c> —— 官方原文「the columns in the OF clause
    /// <i>only indicate which table or view rows are locked</i>. The specific columns that you specify
    /// are not significant. However, you must specify an actual column name」，示例即
    /// <c>FOR UPDATE OF e.salary</c>（<c>e</c> 是别名）⇒ 需要「别名 + 该表任意一个真实列」。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>列名必须在构建期解析</b>：节点树（<c>SqlNode</c>）刻意与元数据解耦 ——
    /// <c>FromNode</c> 只有 <c>Schema/TableName/Alias/CteName</c>，没有实体类型；
    /// 渲染期手里只有一个别名字符串，解不出列。而构建器手里
    /// （<c>MultiTableQueryBuilder._aliases</c> / <c>_tables</c> 同下标）本来就有 <c>TableInfo</c>。
    /// </para>
    /// <para>
    /// 不用元组是因为项目锁定 C# 6.0（<c>LangVersion=6.0</c>），元组是 C# 7.0 特性。
    /// </para>
    /// </summary>
    public struct LockTarget
    {
        /// <summary>表别名。</summary>
        public string Alias;

        /// <summary>
        /// 该表上的一个真实列名（Oracle 的 <c>OF</c> 用；PG/MySQL 忽略）。
        /// null/空 = 解析不出 —— 单表链下与「裸 <c>FOR UPDATE</c>」等价（唯一表），
        /// 多表链下由构建期拦截（否则 Oracle 会静默锁全部表）。
        /// </summary>
        public string Column;

        /// <summary>
        /// 构造一个锁目标。
        /// </summary>
        /// <param name="alias">表别名。</param>
        /// <param name="column">该表上的一个真实列名，可为 null。</param>
        public LockTarget(string alias, string column)
        {
            Alias = alias;
            Column = column;
        }
    }
}
