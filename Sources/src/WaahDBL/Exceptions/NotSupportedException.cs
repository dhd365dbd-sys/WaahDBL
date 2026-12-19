using System;

// 命名空间有意落在 WaahDBL 根（而非 WaahDBL.Exceptions）：
// ① 用户 catch 时书写最短；② 在 WaahDBL 命名空间内的代码里，
// 裸写 NotSupportedException 会优先解析到本类型（比 System 近），
// 这正是"构建期否决统一出口"想要的效果。
namespace WaahDBL
{
    /// <summary>
    /// 构建期否决的统一出口。
    /// <para>
    /// 触发条件（主计划 §3.3）：假装等价的能力降级一律走本异常——
    /// silent fallback 只允许"真正的等价降级"（同语义不同写法），
    /// 语义不同的一律在这里显式失败，并给出替代路径。
    /// </para>
    /// <para>
    /// 继承自 <see cref="System.NotSupportedException"/>，所以习惯 catch BCL 类型的
    /// 既有代码也能捕获到。
    /// </para>
    /// </summary>
    public sealed class NotSupportedException : System.NotSupportedException
    {
        /// <summary>被否决的能力/特性名（如 "Upsert" / "横向 APPLY" / "NoLock 挂写目标"）。</summary>
        public string Feature { get; private set; }

        /// <summary>否决发生时的方言名（构建期未知方言时为 null）。</summary>
        public string DialectName { get; private set; }

        /// <summary>
        /// 构造异常。
        /// </summary>
        /// <param name="message">含"为什么不行 + 替代方案"的完整说明。</param>
        public NotSupportedException(string message)
            : this(message, null, null, null)
        {
        }

        /// <summary>
        /// 构造异常。
        /// </summary>
        /// <param name="message">含"为什么不行 + 替代方案"的完整说明。</param>
        /// <param name="innerException">内层异常。</param>
        public NotSupportedException(string message, Exception innerException)
            : this(message, null, null, innerException)
        {
        }

        /// <summary>
        /// 构造异常（带能力名与方言名，便于测试精确断言是哪一条防线触发的）。
        /// </summary>
        /// <param name="message">含"为什么不行 + 替代方案"的完整说明。</param>
        /// <param name="feature">被否决的能力名。</param>
        /// <param name="dialectName">方言名，可为 null。</param>
        /// <param name="innerException">内层异常，可为 null。</param>
        public NotSupportedException(string message, string feature, string dialectName, Exception innerException)
            : base(message, innerException)
        {
            Feature = feature;
            DialectName = dialectName;
        }
    }
}
