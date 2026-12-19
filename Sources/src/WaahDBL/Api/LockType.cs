namespace WaahDBL
{
    /// <summary>
    /// 锁类型（主计划 §4.15；定义全文见 V50B-LockType-Definition §2）。
    /// <para>
    /// 语义化枚举，<b>不做 SQL Server 提示直译</b> —— 直译（UpdLock / TabLockX / RowLock…）只有
    /// SQL Server 可用，换库全炸（D1 已否决）。值名 = 语义，任何方言关键字都藏进渲染器。
    /// </para>
    /// <para>
    /// 语义基准 = PostgreSQL，各库以「等效或更紧」的方向对齐；<b>不支持的方言不渲染</b>
    /// （不是抛 —— 按 V50B §4 二态表，省略方向恒为「锁得更紧或不变」）。
    /// </para>
    /// <para>
    /// 等待策略不是独立轴，而是值名的一部分：<c>FOR UPDATE SKIP LOCKED</c> 是一个意图，不是两个。
    /// </para>
    /// </summary>
    public enum LockType
    {
        /// <summary>默认：不下发任何锁。</summary>
        None = 0,

        /// <summary>
        /// 免锁读（<b>读提示，不是锁</b>；仅 SQL Server 精确）。
        /// SQL Server <c>WITH (NOLOCK)</c>；PG/MySQL/Oracle 退化 MVCC 快照读 ⇒ 不渲染。
        /// </summary>
        NoLock = 1,

        /// <summary>
        /// 排他行锁，等不到则一直等。
        /// SQL Server <c>WITH (UPDLOCK, ROWLOCK)</c>；PG/MySQL/Oracle <c>FOR UPDATE</c>；SQLite 不渲染。
        /// </summary>
        ForUpdate = 2,

        /// <summary>
        /// 排他行锁，等不到立即失败 —— 对应 SQL 的 <c>NOWAIT</c>。
        /// SQL Server <c>WITH (UPDLOCK, ROWLOCK, NOWAIT)</c>；
        /// PG/MySQL/Oracle <c>FOR UPDATE [OF 别名] NOWAIT</c>；SQLite 不渲染。
        /// </summary>
        ForUpdateNoWait = 3,

        /// <summary>
        /// 排他行锁，跳过已被锁定的行 —— 对应 <c>SKIP LOCKED</c>（SQL Server 用 <c>READPAST</c>）。队列取任务用。
        /// SQL Server <c>WITH (UPDLOCK, ROWLOCK, READPAST)</c>；
        /// PG/MySQL/Oracle <c>FOR UPDATE [OF 别名] SKIP LOCKED</c>；SQLite 不渲染。
        /// </summary>
        ForUpdateSkipLocked = 4
    }
}
