using System;
using WaahDBL.Dialect;

// 命名空间落在 WaahDBL 根（与 NotSupportedException 同约定）：
// 用户 catch 时书写最短，且内部裸写不会与 BCL 冲突。
namespace WaahDBL
{
    /// <summary>
    /// 批量插入原生通道失败、且<b>不可安全降级</b>时抛出（V72）。
    /// <para>
    /// 触发条件：<see cref="BulkStrategy.ForceBulkCopy"/> 下通道任何失败，或
    /// <see cref="BulkStrategy.Auto"/> 下通道在<b>执行期</b>（已开始写入、可能已有部分数据）失败。
    /// 这两种情况降级回多行 VALUES 会造成重复插入（脏数据），故必须显式失败而非降级。
    /// </para>
    /// </summary>
    public sealed class WaahDBLBulkException : Exception
    {
        /// <summary>失败发生的阶段（握手 / 执行）。</summary>
        public BulkPhase Phase { get; private set; }

        /// <summary>失败时所在的方言名。</summary>
        public string DialectName { get; private set; }

        /// <summary>
        /// 构造异常。
        /// </summary>
        /// <param name="message">说明。</param>
        /// <param name="phase">失败阶段。</param>
        /// <param name="dialectName">方言名。</param>
        /// <param name="innerException">内层异常。</param>
        public WaahDBLBulkException(string message, BulkPhase phase, string dialectName, Exception innerException)
            : base(message, innerException)
        {
            Phase = phase;
            DialectName = dialectName;
        }
    }
}
