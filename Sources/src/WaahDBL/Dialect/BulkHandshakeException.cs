using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量插入原生通道的<b>启动期</b>（握手 / 权限检查，零数据写入前）失败信号（V72，内部类型）。
    /// <para>
    /// 各 provider 的 <see cref="IBulkInsertDialect.BulkInsert"/> 实现，若在真正开始写入数据
    /// <b>之前</b>就发现通道不可用（如 MySQL 的 <c>local_infile=OFF</c>、缺少必要权限），
    /// 应把底层异常包装成本类型抛出。核心层的 <c>ExecuteBulk</c> 据此识别「零数据写入前的失败」，
    /// 在 <see cref="BulkStrategy.Auto"/> 下安全降级回多行 VALUES。
    /// </para>
    /// <para>
    /// 反之，<b>已经开始写入后</b>的任何失败一律不得包装成本类型 —— 那意味着可能已有部分
    /// 数据落库，降级会重复插入。这类失败直接抛底层异常，核心层会按「执行期失败」抛
    /// <see cref="WaahDBLBulkException"/> 而非降级。
    /// </para>
    /// </summary>
    public sealed class BulkHandshakeException : Exception
    {
        /// <summary>构造握手失败异常。</summary>
        /// <param name="message">原因说明。</param>
        /// <param name="innerException">底层异常。</param>
        public BulkHandshakeException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
