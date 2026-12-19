namespace WaahDBL
{
    /// <summary>
    /// 手写 SQL 反射映射的<b>覆盖策略</b>（D199）：<c>Ado.SqlQuery&lt;T&gt;</c> /
    /// <c>Ado.SqlQueryAsync&lt;T&gt;</c> / <c>ProcBuilder.Query&lt;T&gt;</c>。
    /// <para>
    /// 手写 SQL 没有元数据可依，「列 ↔ 可写属性」是否对齐只能由调用方表态；
    /// 这个枚举就是把表态做成显式参数，而不是让库去猜。
    /// </para>
    /// </summary>
    public enum SqlMappingMode
    {
        /// <summary>
        /// <b>严格（默认）</b>：结果集列与可写属性必须<b>双向覆盖</b>。
        /// 多列（结果集有、实体没有）⇒ 抛；少列（实体有、结果集没给）⇒ 抛。
        /// <para>
        /// 为什么默认严格：少列会让属性静默保持 <c>default(0 / null / 0001-01-01)</c>，
        /// 一个「看起来正常」的对象把错值带进业务 —— 正是本库禁止的静默降级。
        /// </para>
        /// </summary>
        Strict = 0,

        /// <summary>
        /// <b>部分映射（显式选择）</b>：只填能对上的列；结果集没给的属性保持 <c>default</c>，
        /// 多出来的列<b>忽略</b>。
        /// <para>
        /// 适用于「查询只取几列、类上还有别的属性」的 DTO / 视图场景。
        /// ⚠️ 它<b>不做</b>「缺列告警」：选了它就要自己保证用到的属性确实被 SELECT 覆盖。
        /// NULL 写进非空值类型属性仍然抛（那是数据错，不是覆盖问题）。
        /// </para>
        /// </summary>
        Partial = 1
    }
}
