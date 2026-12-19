namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>批量插入回写的自增 Id 来源</b>（<see cref="BulkConfig.ReturnIdentity"/>）。
    /// <para>
    /// ★ <b>为什么要把这个差异暴露成枚举</b>：5 家数据库拿到 Id 的机制不同，
    /// 「都是 Id」这件事掩盖了「原子性不同」这个事实。调用方如果需要在
    /// 「插入 + 拿 Id」之间看到强一致，就必须知道 MySQL 是事后推算的。
    /// </para>
    /// </summary>
    public enum IdentitySource
    {
        /// <summary>没有要求回写（<see cref="BulkConfig.ReturnIdentity"/> 为 false）。</summary>
        None = 0,

        /// <summary>
        /// <b>数据库原子返回</b>：PostgreSQL / SQLite 的 <c>RETURNING</c>、
        /// Oracle 的 <c>RETURNING … BULK COLLECT INTO</c>、SQL Server 的 <c>OUTPUT INSERTED.*</c>。
        /// 与插入同一条语句，不存在"事后查询可能混入别人的行"的问题。
        /// </summary>
        Native = 1,

        /// <summary>
        /// <b>事后推算</b>（仅 MySQL）：多行 <c>VALUES</c> 单语句内自增值连续分配，
        /// 用 <c>LAST_INSERT_ID()</c> 推第一个、逐个递增。
        /// <para>
        /// ★ 语义上仍是<b>同一条语句分配的</b>（<c>LAST_INSERT_ID()</c> 是会话级），
        /// 但与 <see cref="Native"/> 的差别在于：<b>它依赖「simple insert 单语句内无间隙」这条
        /// MySQL 文档保证</b>，而不是数据库直接返回。
        /// </para>
        /// </summary>
        AfterQuery = 2
    }
}
