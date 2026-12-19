namespace WaahDBL.Dialect
{
    /// <summary>
    /// TRUNCATE 的方言翻译钩子（与 <see cref="IOutputDialect"/> 同构的独立小接口，D49 模式）。
    /// <para>
    /// 只有 <c>SupportsTruncate = true</c> 的方言实现本接口；SQLite 不实现（能力位 false，
    /// 由 <see cref="TruncateCapabilityGuard"/> 在更前面拦下，根本走不到渲染）。
    /// </para>
    /// </summary>
    public interface ITruncateDialect
    {
        /// <summary>
        /// 渲染 TRUNCATE 语句文本（不含分号）。
        /// <para>
        /// <paramref name="restartIdentity"/> 是「重置自增意图」在<b>本方言</b>上的裁决结果，
        /// 已由 <see cref="TruncateCapabilityGuard"/> 先算出 —— 方言只负责拼 SQL，
        /// 不再自己判断「本库能不能 reset」，把「能不能」收敛到守卫一处。
        /// </para>
        /// </summary>
        /// <param name="schema">表 schema，可为 null（折叠开关由上层统一处理，此处按需拼）。</param>
        /// <param name="table">表名。</param>
        /// <param name="restartIdentity">
        /// 是否渲染「重置自增」子句（PostgreSQL 的 <c>RESTART IDENTITY</c>）。
        /// 其余方言忽略本值（它们的 TRUNCATE 自增行为是固定的、不可附加子句）。
        /// </param>
        /// <returns>完整 TRUNCATE 语句文本（如 <c>TRUNCATE TABLE [dbo].[tiny]</c>）。</returns>
        string RenderTruncate(string schema, string table, bool restartIdentity);
    }
}
