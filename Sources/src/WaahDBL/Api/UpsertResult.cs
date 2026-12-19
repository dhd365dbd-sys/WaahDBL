namespace WaahDBL
{
    /// <summary>
    /// Upsert 的返回载体（V70）。
    /// <para>
    /// Upsert 的返回信息比 INSERT/UPDATE/DELETE 更丰富 —— 它同时承载「插没插、改没改、
    /// 能力有没有被降级」三类信息，故不用裸 <c>int</c>，而用本结构体。
    /// </para>
    /// <para>
    /// <b>为什么打破「DML 家族 Execute 返回 int」的一致性</b>：裸 int 在 Upsert 语境下
    /// 语义最弱 —— 五库对「Upsert 影响了多少行」的计数规则互不一致（尤其 MySQL 的
    /// <c>ON DUPLICATE KEY UPDATE</c> 怪癖：插入=1、更新到不同值=2、更新到相同值=0），
    /// 一个裸 int 既表达不了「插了几行 / 改了几行」，也表达不了「有没有降级」。
    /// </para>
    /// </summary>
    public sealed class UpsertResult
    {
        /// <summary>
        /// 受影响行数。<b>跨库计数规则不一，仅作粗略参考</b>，不得拿去做「影响 0 行即无变化」这类
        /// 精确判断（MySQL 上更新到相同值会返回 0，容易误判）。
        /// </summary>
        public int AffectedRows { get; private set; }

        /// <summary>
        /// 本次执行是否发生了「能力降级」（当前唯一来源：MySQL 上
        /// <c>.OnlyUpdateWhenChanged()</c> 按 <c>UnsupportedUpsertBehavior.Fallback</c> 退化为无条件更新）。
        /// <para>
        /// 只有显式选了 <c>Fallback</c> 策略且确实命中了不支持能力时才为 <c>true</c>。
        /// </para>
        /// </summary>
        public bool WasFallback { get; private set; }

        /// <summary>
        /// 因<b>批内重复冲突键</b>而被丢弃的行数（D137）。
        /// <para>
        /// 只有在显式选了 <c>DuplicateKeyBehavior.KeepLast</c> / <c>KeepFirst</c> 时才可能非 0
        /// （默认 <c>ThrowException</c> 遇到重复直接抛，走不到这里）。
        /// </para>
        /// <para>
        /// <b>为什么必须暴露</b>：去重是<b>静默丢行</b>——用户传 1000 条、落库 900 条，
        /// 若连个数字都没有，这类偏差在生产上几乎不可能被发现。拿到这个数就能记日志/断言
        /// 「本次导入丢弃了 100 条重复」。
        /// </para>
        /// </summary>
        public int SkippedDuplicateRows { get; private set; }

        /// <summary>
        /// 构造返回载体。
        /// </summary>
        /// <param name="affectedRows">受影响行数。</param>
        /// <param name="wasFallback">是否发生能力降级。</param>
        public UpsertResult(int affectedRows, bool wasFallback)
            : this(affectedRows, wasFallback, 0)
        {
        }

        /// <summary>构造返回载体（含去重丢弃条数）。</summary>
        /// <param name="affectedRows">受影响行数。</param>
        /// <param name="wasFallback">是否发生能力降级。</param>
        /// <param name="skippedDuplicateRows">因批内重复冲突键被丢弃的行数。</param>
        public UpsertResult(int affectedRows, bool wasFallback, int skippedDuplicateRows)
        {
            AffectedRows = affectedRows;
            WasFallback = wasFallback;
            SkippedDuplicateRows = skippedDuplicateRows;
        }
    }
}
