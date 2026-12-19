namespace WaahDBL.SqlNode
{
    /// <summary>
    /// <c>COUNT(*)</c> 投影节点。
    /// <para>
    /// 单独建一个节点而不是在 <c>SelectNode</c> 上挂 <c>IsCountOnly</c> 标志：
    /// "统计"是投影的一种内容，属于 Values 族的职责；若挂在语句节点上，
    /// 后续 SUM/AVG/MIN/MAX 落地时会各自再挂一个标志，语句节点会被标志淹没。
    /// </para>
    /// </summary>
    public sealed class CountStarNode : SqlNodeBase
    {
    }
}
