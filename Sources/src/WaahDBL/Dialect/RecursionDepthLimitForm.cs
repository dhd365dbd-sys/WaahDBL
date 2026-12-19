namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>递归 CTE 深度上限的形态</b>（D235）—— 「能不能在 SQL 里调」是三值事实，不是一个 bool。
    /// <para>
    /// 五家真库实测（2026-11-11，<c>.probe/recursion-limits.txt</c>）：
    /// <list type="bullet">
    /// <item><b>SQL Server</b>：默认上限 <b>100</b>，超出抛
    ///   <c>The maximum recursion 100 has been exhausted</c>；可用<b>语句级</b>选项
    ///   <c>OPTION (MAXRECURSION n)</c> 调整（<c>0</c> = 无上限，允许范围 <b>0–32767</b>，
    ///   超范围报 <c>The value … exceeds the allowed maximum of 32767</c>）⇒ <see cref="StatementHint"/>。</item>
    /// <item><b>MySQL</b>：默认上限 <b>1000</b>，超出抛
    ///   <c>Recursive query aborted after 1001 iterations. Try increasing @@cte_max_recursion_depth</c>。
    ///   但那个变量是<b>会话级</b>的（<c>SET SESSION</c>），<b>不存在</b>语句级写法
    ///   ⇒ <see cref="SessionOnly"/>：本库<b>无法</b>用 SQL 表达，只能构建期否决并指路。</item>
    /// <item><b>PostgreSQL / Oracle / SQLite</b>：<b>无上限</b>（实测 1200 层直接通过）
    ///   ⇒ <see cref="None"/>：请求本来就已经满足，无需表达任何东西。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ★ <b>为什么必须是枚举而不是两个 bool</b>：需要区分的正是「有上限且可调」「有上限但不可调」
    /// 「根本没有上限」这三种处置 —— 两个 bool 能表达 4 种组合，其中一种（都没有 = 有上限但既不可调
    /// 也不可设）没有意义，会诱导出「这个组合到底该抛还是该放行」的二次判断。
    /// 与 <see cref="InsertDefaultValuesForm"/> 同一个理由。
    /// </para>
    /// <para>
    /// ★ <b>默认值取 <see cref="None"/></b>（fail-open，与 <c>InsertDefaultValuesForm</c> 的 fail-closed 相反）：
    /// 新增方言忘配时最坏结果是「<c>WithMaxRecursion</c> 被当成无操作」，而 <see cref="None"/> 的语义是
    /// 「本方言无上限」—— 这与真实情况（新方言多半也没上限）一致，不会渲染出错误 SQL。
    /// 反之若默认成 <see cref="StatementHint"/>，就会给不支持该语法的方言渲染出
    /// <c>OPTION (MAXRECURSION n)</c>，那才是真错。
    /// </para>
    /// </summary>
    public enum RecursionDepthLimitForm
    {
        /// <summary>
        /// <b>无上限</b> —— PostgreSQL / Oracle / SQLite（实测 1200 层直接通过）。
        /// <c>WithMaxRecursion</c> 在本形态下是<b>无操作</b>：请求本就已经满足，不渲染任何东西。
        /// </summary>
        None = 0,

        /// <summary>
        /// <b>语句级可调</b> —— <b>仅 SQL Server</b>：<c>OPTION (MAXRECURSION n)</c>。
        /// <c>WithMaxRecursion</c> 会把它渲染到<b>最外层语句</b>尾部。
        /// </summary>
        StatementHint = 1,

        /// <summary>
        /// <b>只有会话级设置</b> —— <b>仅 MySQL</b>：<c>@@cte_max_recursion_depth</c>（默认 1000）。
        /// 没有语句级写法 ⇒ <c>WithMaxRecursion</c> 会<b>构建期否决</b>，并指路
        /// <c>SET SESSION cte_max_recursion_depth = n</c>（绝不静默忽略：忽略了用户以为已生效，
        /// 实际仍会在 1001 层炸）。
        /// </summary>
        SessionOnly = 2,
    }
}
