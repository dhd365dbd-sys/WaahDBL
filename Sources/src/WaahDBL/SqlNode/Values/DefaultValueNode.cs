namespace WaahDBL.SqlNode
{
    /// <summary>
    /// SQL <c>DEFAULT</c> 关键字节点（<b>不是字面量</b>，也不是参数）。
    /// <para>
    /// 它只在两个位置合法：<c>UPDATE … SET col = DEFAULT</c> 与
    /// <c>INSERT … (cols) VALUES (DEFAULT, …)</c>。两者的共同点是「值由<b>列的 DEFAULT 约束</b>决定」，
    /// 而这不是任何 CLR 值能表达的 —— 显式传 <c>null</c> 或 <c>0</c> 与 DEFAULT 是两回事
    /// （真库实测：显式传值会让 DEFAULT 约束<b>永远不生效</b>）。
    /// </para>
    /// <para>
    /// <b>为什么不暴露构造入口</b>：<c>DEFAULT</c> 是<b>上下文关键字</b>，在 WHERE / 投影 / 函数参数里
    /// 一律非法。让它可以被随意 new 出来等于把「渲染出非法 SQL」的可能性交给用户；
    /// 因此构造器是 internal，只有 <c>UpdateBuilder.SetDefault</c> 与 <c>InsertBuilder.DefaultValues</c>
    /// 会产出它（单例即可，它没有状态）。
    /// </para>
    /// </summary>
    public sealed class DefaultValueNode : SqlNodeBase
    {
        /// <summary>唯一实例（无状态）。</summary>
        internal static readonly DefaultValueNode Instance = new DefaultValueNode();

        private DefaultValueNode()
        {
        }
    }
}
