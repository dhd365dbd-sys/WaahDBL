namespace WaahDBL.Dialect
{
    /// <summary>
    /// 集合运算（<c>UNION</c> / <c>UNION ALL</c> / <c>INTERSECT</c> / <c>EXCEPT</c>）
    /// 操作数的<b>分组模型</b> —— 决定「嵌套的集合运算在什么位置必须加括号」。
    /// <para>
    /// <b>为什么需要它（V44）</b>：集合运算在 SQL 里是<b>扁平 n 元链</b>，分组由
    /// 优先级 + 结合性隐式决定；而本库的 <c>SetOperationNode</c> 是<b>二叉树</b>。
    /// 渲染器因此必须做「二叉树 → 扁平链」的反向翻译，翻译中要不要补括号，
    /// <b>取决于目标方言的语法事实</b>，不是渲染器能猜的。
    /// </para>
    /// <para>
    /// 五家实测/原文（详见 <c>MyOrm-V41 §12.8</c>）落成三档，每档的判据见
    /// <see cref="SetOperationParenthesisRules"/>。
    /// </para>
    /// </summary>
    public enum SetOperationGroupingModel
    {
        /// <summary>
        /// <c>INTERSECT</c> 比 <c>UNION</c> / <c>UNION ALL</c> / <c>EXCEPT</c>
        /// 绑得更紧；同级算子一律从左到右；允许用括号括起操作数。
        /// <para>
        /// <b>SQL Server</b>「括号 &gt; INTERSECT &gt; EXCEPT 与 UNION 从左到右」·
        /// <b>PostgreSQL</b>「UNION and EXCEPT associate left-to-right, but INTERSECT binds
        /// more tightly than those two operators」· <b>MySQL</b>「INTERSECT is evaluated
        /// before UNION or EXCEPT」。
        /// </para>
        /// <para>这是 SQL 标准的形态。</para>
        /// </summary>
        IntersectTighter,

        /// <summary>
        /// 所有集合算子<b>同级</b>、从左到右；允许括号化操作数，
        /// 但<b>凡嵌套涉及 <c>INTERSECT</c> 一律加括号</b>。
        /// <para>
        /// <b>Oracle</b>：「All set operators have equal precedence … Oracle Database
        /// evaluates them from the left to right unless parentheses explicitly specify
        /// another order.」—— 但官方同一页预告「To comply with emerging SQL standards,
        /// <b>a future release of Oracle will give the INTERSECT operator greater
        /// precedence</b> than the other set operators. Therefore, <b>you should use
        /// parentheses</b> to specify order of evaluation in queries that use the
        /// INTERSECT operator with other set operators.」
        /// </para>
        /// <para>
        /// ⇒ 在 Oracle 上凡 <c>INTERSECT</c> 与别的算子混用都显式加括号，
        /// 生成的 SQL 在「今天（全同级）」和「将来（∩ 更紧）」两种语义下<b>都正确</b>。
        /// </para>
        /// </summary>
        FlatIntersectConservative,

        /// <summary>
        /// 所有集合算子<b>同级</b>、从左到右，且<b>不允许</b>用括号括起操作数。
        /// <para>
        /// <b>SQLite</b>：文法里没有 <c>( query_expression )</c> 这一档 ——
        /// 原文「the components of a compound SELECT must be <b>simple SELECT
        /// statements</b>」；3 个及以上成员的分组是「they group from left to right …
        /// (A op B op C) is processed as ((A op B) op C)」。
        /// </para>
        /// <para>
        /// ⇒ 本档方言上「必须靠括号才能表达」的形态<b>无法用 SQL 表达</b>，
        /// 由 <see cref="WaahDBL.Expressions.SetOperationParenthesisGuard"/> 在<b>构建期</b>抛，
        /// 而不是产出一条跑不通的 SQL（铁律：构建期否决，不静默降级）。
        /// </para>
        /// </summary>
        FlatNoParentheses
    }

    /// <summary>
    /// 标记接口：该方言声明自己的<b>集合运算操作数分组模型</b>（V44，D49 拆分的独立小接口）。
    /// <para>
    /// ★ 用「独立小接口 + 属性」而不是新增 <c>DialectCapabilities</c> 布尔位 —— 与
    /// <see cref="IOutputDialect"/> / <see cref="IPaginationOrderByDialect"/> 同一模式：
    /// 这里要表达的是一个<b>三值模型</b>而非"能不能"的开关，塞进 bool 位会丢信息。
    /// </para>
    /// <para>
    /// 用途：<see cref="SetOperationParenthesisRules"/> 判据在<b>渲染期</b>
    /// 决定补不补括号；<see cref="WaahDBL.Expressions.SetOperationParenthesisGuard"/> 在
    /// <b>构建期</b>拦住 <see cref="SetOperationGroupingModel.FlatNoParentheses"/> 方言上
    /// 「必须加括号」的形态。
    /// </para>
    /// </summary>
    public interface ISetOperationGroupingDialect
    {
        /// <summary>本方言的集合运算操作数分组模型。</summary>
        SetOperationGroupingModel SetOperationGrouping { get; }
    }
}
