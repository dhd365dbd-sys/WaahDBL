namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量 Update / Delete（<c>.Values(IEnumerable&lt;T&gt;)</c> 实体直传）的<b>内部通道选择策略</b>（V75）。
    /// <para>
    /// 与批量插入的 <see cref="BulkStrategy"/> 分属两条轴：那个管「原生 bulk 通道 vs 多行 VALUES」，
    /// 这个管「集合式合并 SQL（L2）vs 临时表 + 单次 JOIN/MERGE（L3）」的<b>自动切换</b>。
    /// 两者的共同点是——都在<b>数据量</b>这一维上做文章，且都由框架内部裁决、不要求用户手写分支。
    /// </para>
    /// <list type="bullet">
    /// <item><see cref="Auto"/>（默认）：按行数阈值自动切换 —— 小批量走 L2（分块合并 SQL，
    /// 零临时表开销），海量走 L3（临时表 + 单次 JOIN/MERGE）。方言无 L3 通道时回退 L2。</item>
    /// <item><see cref="ForceChunked"/>：永不走 L3，恒用 L2 分块合并 SQL。</item>
    /// <item><see cref="ForceTempTable"/>：越过阈值判断，只要方言支持 L3 就直接走 L3；
    /// 方言不支持则抛（不静默回退）。</item>
    /// </list>
    /// </summary>
    public enum DmlBulkStrategy
    {
        /// <summary>按阈值自动切换 L2 ↔ L3（默认）。方言无 L3 通道时静默回退 L2。</summary>
        Auto = 0,

        /// <summary>恒走 L2 分块合并 SQL，永不尝试临时表通道。</summary>
        ForceChunked = 1,

        /// <summary>恒走 L3 临时表通道；方言不支持则抛 <c>NotSupportedException</c>（不静默回退）。</summary>
        ForceTempTable = 2,

        /// <summary>
        /// 恒走 L3，且<b>用驱动级批量通道灌 staging 表</b>（而非参数化多行 INSERT）。
        /// <para>
        /// 收益：MySQL 上从「多行 INSERT」升级为 <c>LOAD DATA LOCAL INFILE</c>，吞吐显著提升
        ///（PG / Oracle / SS 本来就是驱动通道，此策略与 <see cref="ForceTempTable"/> 等价）。
        /// </para>
        /// <para>
        /// <b>代价（务必知晓）</b>：MySQL 的 LOAD DATA 会<b>隐式提交</b>当前事务，
        /// 因此该策略下的 L3 <b>不具备整体原子性</b> —— 中途失败可能留下已灌入的 staging 表，
        /// 但目标表只在最后那条 JOIN/MERGE 里改，故目标表本身仍是原子的。
        /// 若当前已有外层事务，核心层会<b>回退</b>到 L2（多行 SQL）以保住外层原子性，
        /// 即「要原子就别要 LOAD DATA」。
        /// </para>
        /// </summary>
        ForceTempTableLoadData = 3
    }
}
