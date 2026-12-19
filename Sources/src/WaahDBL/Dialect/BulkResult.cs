namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量插入（<c>InsertBuilder.ExecuteBulk()</c>）的结果（V72）。
    /// <para>
    /// 除了受影响行数，还承载「实际走了哪条通道」与「是否降级、为何降级」——
    /// 使降级成为<b>可观测的显式结果</b>，而非框架偷偷决定的黑箱。
    /// </para>
    /// </summary>
    public sealed class BulkResult
    {
        /// <summary>受影响行数。</summary>
        public int AffectedRows { get; set; }

        /// <summary>实际使用的通道。</summary>
        public BulkPath PathUsed { get; set; }

        /// <summary>降级原因（未降级时为 null）。</summary>
        public string FallbackReason { get; set; }

        /// <summary>是否发生了降级 —— 由 <see cref="FallbackReason"/> 是否为 null 判定，不另设独立标志。</summary>
        public bool WasFallback
        {
            get { return FallbackReason != null; }
        }

        /// <summary>
        /// <b>自增 Id 的来源</b>（<see cref="BulkConfig.ReturnIdentity"/> 为 false 时恒为 <see cref="IdentitySource.None"/>）。
        /// <para>
        /// ★ 这个字段存在的意义：<b>让「5 家行为不同」这件事可见</b>。
        /// MySQL 的 <c>AfterQuery</c> 意味着「Id 是事后推算/查询得到的」，不是数据库原子返回的 ——
        /// 调用方据此判断要不要接受这种语义。
        /// </para>
        /// </summary>
        public IdentitySource IdentitySource { get; set; }

        /// <summary>
        /// <b>回写的自增 Id 列表</b>（<see cref="BulkConfig.ReturnIdentity"/> 为 false 时为 null）。
        /// <para>
        /// <b>逐个位置对齐</b>：<c>Identities[i]</c> 就是第 <c>i</c> 个实体的 Id，
        /// 且该实体的主键属性已被回填成同一个值。
        /// </para>
        /// <para>
        /// ★ 这里从「同组内可能任意分配」改成了「按位置对齐」（D356）—— 原先的「业务列分组」
        /// 方案在库端改写列值时会静默错配（见 <see cref="IBulkInsertIdentityDialect"/> 第 3 条）。
        /// </para>
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<long> Identities { get; set; }
    }
}
