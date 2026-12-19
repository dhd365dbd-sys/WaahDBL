namespace WaahDBL.Dialect
{
    /// <summary>
    /// TRUNCATE 的自增重置意图（三值，<b>无静默默认</b> —— 见 V11 §2.3）。
    /// <para>
    /// 默认是 <see cref="DialectDefault"/>（各库原生行为），不替用户做主；
    /// 要「必须重置」或「必须保留」须显式指定，做不到时由
    /// <see cref="TruncateCapabilityGuard"/> 在构建期抛 <c>NotSupportedException</c>。
    /// </para>
    /// </summary>
    public enum IdentityReset
    {
        /// <summary>
        /// 各库原生默认：SQL Server / MySQL 重置自增，PostgreSQL / Oracle 保留自增。
        /// </summary>
        DialectDefault,

        /// <summary>
        /// 必须重置自增序列。该库做不到（Oracle）→ 构建期抛 <c>NotSupportedException</c>。
        /// </summary>
        Restart,

        /// <summary>
        /// 必须保留自增序列。该库做不到（SQL Server / MySQL）→ 构建期抛 <c>NotSupportedException</c>。
        /// </summary>
        Preserve,
    }
}
