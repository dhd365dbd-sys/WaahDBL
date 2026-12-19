namespace WaahDBL.Dialect
{
    /// <summary>
    /// 「单条语句的绑定参数上限」方言钩子 —— 用于<b>多行 INSERT 的分块</b>。
    /// <para>
    /// <b>为什么不能复用 <see cref="IDialect.MaxInParameterCount"/></b>：那个值是
    /// <b>IN 列表元素上限</b>（Oracle 的 <c>IN</c> 最多 1000 个表达式，<c>ORA-01795</c>），
    /// 与「整条语句共能带多少个绑定参数」是<b>两个不同的约束</b>：
    /// </para>
    /// <list type="bullet">
    /// <item>Oracle：<c>IN</c> 列表 ≤ <b>1000</b>，但语句绑定参数可达 <b>65535</b>；</item>
    /// <item>SQLite：旧版变量上限 999，3.32.0+ 默认 <b>32766</b>；</item>
    /// <item>SQL Server：语句参数 ≤ <b>2100</b>（真正的整语句硬限）；</item>
    /// <item>MySQL / PostgreSQL：协议层约 <b>65535</b>。</item>
    /// </list>
    /// <para>
    /// 混用会造成两种错误：拿 1000（Oracle 的 IN 上限）去切多行 INSERT，会<b>过度切块</b>
    /// （性能损失，虽不报错）；拿 3000 之类拍脑袋的值切，在 SQL Server 上根本拦不住
    /// （实测 1000 行 × 4 列 = 4000 参数直接抛 <c>too many parameters</c>）。
    /// </para>
    /// <para>
    /// <b>不实现本接口 = 不限制</b>（沿用「转型取用」惯例，见 <see cref="IIdentifierDialect"/>），
    /// 因此这是向后兼容的增量，第三方 provider 不实现也能编译通过。
    /// </para>
    /// </summary>
    public interface IStatementParameterLimitDialect
    {
        /// <summary>
        /// 单条语句可承载的绑定参数总数上限；<b>0 = 无上限</b>（调用方不做按参数的切块）。
        /// </summary>
        int MaxStatementParameterCount { get; }
    }
}
