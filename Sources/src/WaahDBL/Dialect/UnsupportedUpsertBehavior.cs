namespace WaahDBL.Dialect
{
    /// <summary>
    /// Upsert 遇到「本方言不支持的能力」时的处置策略（V70）。
    /// <para>
    /// 现状唯一触发点是 <c>.OnlyUpdateWhenChanged()</c>：MySQL 无法在 SQL 层表达
    /// 「新值 ≠ 旧值才写」（它的 <c>ON DUPLICATE KEY UPDATE</c> 没有 <c>WHERE</c> 过滤），
    /// 只能靠应用层判 <c>ExecuteNonQuery</c> 返回值（0=未变/1=插入/2=更新）近似。
    /// </para>
    /// <para>
    /// <b>为什么默认是 <see cref="ThrowException"/> 而不是降级</b>：项目铁律「构建期否决、
    /// 不静默降级」—— 语义不同的降级（跳过无变化 → 无条件更新）必须是<b>显式 opt-in</b>，
    /// 否则调用方会在不知情的情况下多写一批本不该写的行（MySQL 上 MVCC 版本 + 日志开销白付）。
    /// </para>
    /// <para>
    /// <b>降级回执</b>：选 <see cref="Fallback"/> 时，<c>UpsertResult.WasFallback</c> 会被置
    /// <c>true</c>，让「能力被降级」从「静默埋雷」变成「可被代码消费的事实」——
    /// 日志可能没人看，返回值却一定被代码读。
    /// </para>
    /// </summary>
    public enum UnsupportedUpsertBehavior
    {
        /// <summary>
        /// 直接抛 <c>NotSupportedException</c>（默认，对齐「不静默降级」铁律）。
        /// </summary>
        ThrowException,

        /// <summary>
        /// 降级执行（如 MySQL 上把「跳过无变化」退化成「无条件更新」），
        /// 并在 <c>UpsertResult.WasFallback</c> 里标记 <c>true</c>。
        /// </summary>
        Fallback,
    }
}
