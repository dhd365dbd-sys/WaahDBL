namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量插入（<c>InsertBuilder.ExecuteBulk()</c>）的通道选择策略（V72）。
    /// <para>
    /// 三方言的驱动专有批量通道（SQL Server 的 SqlBulkCopy、PostgreSQL 的 COPY、Oracle 的数组绑定）
    /// 并非五库齐备，且个别通道带有运维前提（如 MySQL 的 MySqlBulkCopy 依赖服务端
    /// <c>local_infile=ON</c>）。本枚举决定「原生通道不可用 / 失败」时框架怎么处置：
    /// </para>
    /// <list type="bullet">
    /// <item><see cref="ForceBulkCopy"/>（默认）：只用原生通道，失败即抛 —— 绝不静默降级。</item>
    /// <item><see cref="ForceMultiRow"/>：只用多行 VALUES，永不碰原生通道。</item>
    /// <item><see cref="Auto"/>：优先原生通道，仅在「零数据写入前的启动期失败」才安全降级，
    /// 降级结果经 <see cref="BulkResult.WasFallback"/> 可观测。</item>
    /// </list>
    /// </summary>
    public enum BulkStrategy
    {
        /// <summary>只用原生批量通道，失败即抛（默认，不静默降级）。</summary>
        ForceBulkCopy = 0,

        /// <summary>只用多行 VALUES，永不尝试原生通道。</summary>
        ForceMultiRow = 1,

        /// <summary>优先原生通道，零数据写入前的启动期失败才降级回多行 VALUES。</summary>
        Auto = 2
    }
}
