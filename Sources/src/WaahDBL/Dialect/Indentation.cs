namespace WaahDBL.Dialect
{
    /// <summary>
    /// 缩进（对齐）风格：决定子句关键字是否独占一行、以及关键字与内容如何对齐。
    /// <para>
    /// 与 <see cref="IndentStyle"/>（用空格还是制表符）是<b>两个正交维度</b>：
    /// 本枚举管「对齐策略」，<see cref="IndentStyle"/> 管「缩进字符」。
    /// </para>
    /// </summary>
    public enum Indentation
    {
        /// <summary>
        /// 关键字<b>独占一行</b>，内容缩进到下一行（阶梯式缩进）。
        /// <para>这是最传统的 SQL 美化形态，也是本库既有 golden 测试锁定的形态。</para>
        /// </summary>
        Standard,

        /// <summary>
        /// 关键字<b>左对齐、不独占行</b>：同一层级的关键字竖直左对齐并补空格到
        /// 「同层级最宽关键字」的宽度，内容紧跟关键字、起始列竖直对齐。
        /// <para>对应 Free SQL Formatter 的 <c>Tabular, Left</c>。</para>
        /// </summary>
        TabularLeft,

        /// <summary>
        /// 关键字<b>右对齐、不独占行</b>：同一层级的关键字竖直右对齐到
        /// 「同层级最宽关键字」的宽度，内容紧跟、起始列竖直对齐。
        /// <para>对应 Free SQL Formatter 的 <c>Tabular, Right</c>。</para>
        /// </summary>
        TabularRight
    }
}
