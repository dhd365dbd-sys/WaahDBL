using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// TRUNCATE 的运行期能力门禁（V11 §2.4，与 <see cref="DmlCapabilityGuard"/> 同构的「纯判断」）。
    /// <para>
    /// 唯一入口 <see cref="Resolve(IDialect, IdentityReset, bool)"/> 做三件事，产出
    /// <c>restartIdentity</c> 布尔供方言渲染：
    /// </para>
    /// <list type="number">
    /// <item><b>能力位</b>：<c>SupportsTruncate = false</c>（SQLite）→ 抛 <c>NotSupportedException</c>，
    /// 消息说明 <c>DELETE FROM</c> 不等价、出路是 <c>db.Delete&lt;T&gt;()</c>。</item>
    /// <item><b>自增意图裁决</b>：把 <see cref="IdentityReset"/> 意图对照方言能力矩阵，
    /// 做不到 → 抛 <c>NotSupportedException</c>；做得到 → 折成 <c>restartIdentity</c>。</item>
    /// <item><b>事务隐式提交陷阱</b>：MySQL / Oracle 的 TRUNCATE 是 DDL，会隐式提交调用方
    /// 整个事务 → 检测到活动事务时抛 <c>InvalidOperationException</c>。</item>
    /// </list>
    /// </summary>
    internal static class TruncateCapabilityGuard
    {
        /// <summary>
        /// 各方言自增矩阵（V11 §2.3，翻译成守卫判定），全部收口到能力位：
        /// <para>
        /// <c>DialectDefault</c>：SQL Server / MySQL = 重置，PG / Oracle = 保留（各库原生行为）。
        /// <c>Restart</c>：PG / SQL Server / MySQL ✓（<c>TruncateRestartIdentity = true</c>），
        /// Oracle ✗；<c>Preserve</c>：PG / Oracle ✓（<c>TruncatePreserveIdentity = true</c>），
        /// SQL Server / MySQL ✗。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言（只读 <c>Capabilities</c>，<b>不再匹配方言名字符串</b>）。</param>
        /// <param name="reset">用户的自增重置意图。</param>
        /// <param name="inTransaction">是否处于活动事务（MyOrm 自有 <c>BeginTransaction</c> 追踪）。</param>
        /// <returns>裁决后的 <c>restartIdentity</c>（是否渲染「重置自增」子句）。</returns>
        /// <exception cref="NotSupportedException">
        /// 能力位为 false，或「意图」在「方言」上做不到。
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// <c>TruncateImplicitCommit = true</c> 的方言（MySQL / Oracle）且处于活动事务。
        /// </exception>
        internal static bool Resolve(IDialect dialect, IdentityReset reset, bool inTransaction)
        {
            DialectCapabilities caps = dialect.Capabilities;

            if (!caps.SupportsTruncate)
            {
                throw new NotSupportedException(
                    "方言 " + dialect.Name + " 不支持 TRUNCATE"
                    + "（能力位 SupportsTruncate = false；该方言没有 TRUNCATE 语句，"
                    + "且 DELETE FROM 无 WHERE 不等价 —— 不重置自增、语义不同，不能静默顶替）。"
                    + "正确出路是 db.Delete<T>()（本就该用 DELETE 清数据）。",
                    "TRUNCATE",
                    dialect.Name,
                    null);
            }

            // 事务隐式提交陷阱：能力位 TruncateImplicitCommit = true 的方言（MySQL / Oracle）
            // 的 TRUNCATE 是 DDL，会提交整个事务。
            if (inTransaction && caps.TruncateImplicitCommit)
            {
                throw new InvalidOperationException(
                    "方言 " + dialect.Name + " 的 TRUNCATE 是 DDL，会隐式提交当前事务，"
                    + "不能在事务内调用。请先 Commit/Rollback 事务，或改用 db.Delete<T>()。");
            }

            return ResolveIdentity(reset, caps, dialect.Name);
        }

        /// <summary>
        /// 自增意图 → <c>restartIdentity</c> 的裁决，全部基于能力位。
        /// </summary>
        private static bool ResolveIdentity(IdentityReset reset, DialectCapabilities caps, string dialectName)
        {
            switch (reset)
            {
                case IdentityReset.DialectDefault:
                    // 各库原生默认：只有 PG 需要「显式 RESTART IDENTITY」才重置，
                    // 其余库默认行为已是既定事实，无需子句。
                    return false;

                case IdentityReset.Restart:
                    // 能力位 TruncateRestartIdentity = false（Oracle）无法重置自增。
                    if (!caps.TruncateRestartIdentity)
                    {
                        throw new NotSupportedException(
                            "方言 " + dialectName + " 的 TRUNCATE 无法重置自增序列"
                            + "（能力位 TruncateRestartIdentity = false）。"
                            + "需要重置请手动重置序列（如 ALTER SEQUENCE）或改用 DROP + 重建表。",
                            "TRUNCATE",
                            dialectName,
                            null);
                    }
                    return true;

                case IdentityReset.Preserve:
                    // 能力位 TruncatePreserveIdentity = false（SQL Server / MySQL）无法保留。
                    if (!caps.TruncatePreserveIdentity)
                    {
                        throw new NotSupportedException(
                            "方言 " + dialectName + " 的 TRUNCATE 原生就会重置自增，"
                            + "无法保留自增序列（能力位 TruncatePreserveIdentity = false）。"
                            + "需要保留请改用 db.Delete<T>()。",
                            "TRUNCATE",
                            dialectName,
                            null);
                    }
                    return false;

                default:
                    return false;
            }
        }
    }
}
