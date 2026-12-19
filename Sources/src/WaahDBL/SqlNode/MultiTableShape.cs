namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 多表 FROM 的形态（用户拍板规则：「要么全 JOIN，要么全逗号，不混用」）。
    /// <para>
    /// <b>为什么升到 Core</b>：这条规则是<b>方言无关的语义约束</b>——它只问两个事实
    /// 「From 声明了几张表」与「其中几张真的接进了 FROM」，与哪家 SQL 无关。
    /// 但它的后果（抛异常 / 决定渲染骨架）发生在各家渲染器里，
    /// 因此判定必须<b>单点存在</b>：五家渲染器 × SELECT/DML 两条路径共用同一个
    /// <see cref="MultiTableShapeClassifier.Classify"/>。
    /// </para>
    /// <para>
    /// 此前它是五份逐字复制的私有实现，且<b>只被 SELECT 调用</b>。复制体之间无从互相校验，
    /// 于是出现过「SELECT 侧早就用异常堵住的坑（声明了却没接入的表会被静默丢弃），
    /// DML 侧原样敞着」——同一个 bug 有五条独立生产线。
    /// </para>
    /// </summary>
    public enum MultiTableShape
    {
        /// <summary>单表 / 子查询源 / CTE 源 —— 不做任何形态判定。</summary>
        Single,

        /// <summary>JOIN 形态：调用了 JOIN，表池里的表全部接入 FROM。</summary>
        JoinForm,

        /// <summary>逗号形态：一个 JOIN 都没调，表池里的表以逗号连接。</summary>
        CommaForm
    }
}
