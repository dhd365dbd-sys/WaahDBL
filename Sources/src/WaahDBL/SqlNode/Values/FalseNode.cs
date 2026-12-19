namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 恒假表达式节点，渲染为 <c>1 = 0</c>（五库通用，主计划 §4.17.3 空集合 IN 的落点）。
    /// <para>
    /// 单独建模而非用 <see cref="LiteralNode"/>：这是"一个完整的布尔表达式"，
    /// 不是语法位置的字面量。空集合 <c>IN</c> 必须生成恒假而不是抛异常——
    /// 空集合是合法业务（查无可查），抛异常会把正常逻辑变成错误。
    /// </para>
    /// </summary>
    public sealed class FalseNode : SqlNodeBase
    {
    }
}
