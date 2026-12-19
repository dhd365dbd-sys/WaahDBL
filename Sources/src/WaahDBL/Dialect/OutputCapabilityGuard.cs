using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// OUTPUT / RETURNING 的方言能力门禁（V32）。
    /// <para>
    /// <b>为什么需要它</b>：V32 之前「MySQL / Oracle 不支持 OUTPUT」这件事只在
    /// <b>渲染期</b>才拦（五个渲染器的 <c>RenderOutputClause</c> 里
    /// <c>_dialect as IOutputDialect == null</c> ⇒ 抛）。用户要一路写到 <c>ToRendered()</c>
    /// 才知道方言不行 —— 违反铁律「<b>构建期否决，不静默降级</b>」。
    /// 本守卫把否决点前移到「拿到 lambda 的那一刻」（<c>.Output(&lt;lambda&gt;)</c>）。
    /// </para>
    /// <para>
    /// <b>为什么判据是「接口实现」而不是能力位</b>：<see cref="DialectCapabilities.SupportsOutput"/>
    /// 与 <see cref="DialectCapabilities.SupportsReturning"/> 是<b>互斥语义</b>
    /// （D56：前者 = SQL Server 的 <c>OUTPUT</c> 专有形态；后者 = ANSI 的 <c>RETURNING</c> 子句）。
    /// 所以 PG 是 <c>(Output=false, Returning=true)</c>、SQLite 同 —— <b>单个位都判不出「这家支不支持」</b>，
    /// 必须看两个位的析取。而 <see cref="IOutputDialect"/> 的实现与否恰好就是这个析取
    /// （SS / PG / SQLite 实现，MySQL / Oracle 不实现），且它同时携带着「怎么渲染」的能力
    /// ⇒ 用它更贴合「位管能不能、renderer 管怎么写」的分工。
    /// </para>
    /// <para>
    /// ⚠️ <b>两个位仍然被读</b>：本守卫会校验「接口实现」与「位」是否自洽，
    /// 一旦某家 provider 改了渲染实现却忘了改能力位（或反之），<b>当场抛内部错误</b>
    /// 而不是让矩阵悄悄漂移 —— 这是 <c>01-CapabilityMatrixTests</c> 的运行时补充。
    /// </para>
    /// <para>
    /// 渲染期那道 <c>as IOutputDialect == null</c> 的抛 <b>保留</b>，作最后一道防线：
    /// 用户可 <c>new MySqlDialect().Capabilities.SupportsOutput = true;</c> 改静态单例绕过本守卫。
    /// </para>
    /// </summary>
    internal static class OutputCapabilityGuard
    {
        /// <summary>
        /// 校验当前方言能否承载 OUTPUT / RETURNING 子句。
        /// </summary>
        /// <param name="dialect">当前方言（取 <c>Capabilities</c> 与 <c>Name</c>）。</param>
        /// <param name="operation">操作名（<c>INSERT</c> / <c>UPDATE</c> / <c>DELETE</c>），用于错误消息。</param>
        /// <exception cref="NotSupportedException">
        /// 当前方言未实现 <see cref="IOutputDialect"/>（即 MySQL / Oracle）。
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// 能力位与接口实现不一致（provider 漂移），或方言名为空。
        /// </exception>
        internal static void EnsureOutputSupported(IDialect dialect, string operation)
        {
            if (dialect == null)
            {
                throw new ArgumentNullException("dialect");
            }

            bool implements = dialect is IOutputDialect;
            DialectCapabilities caps = dialect.Capabilities;

            // ── 自洽性校验：接口实现 ⟺ 两个位的析取 ──
            // 不放在「抛或不抛」的判据里（判据只用 implements），但必须查 ——
            // 否则某家改了实现却忘改位，能力矩阵会静默漂移。
            bool bitsSaySupported = caps.SupportsOutput || caps.SupportsReturning;
            if (implements != bitsSaySupported)
            {
                throw new InvalidOperationException(
                    "方言 " + dialect.Name + " 的 OUTPUT 能力自相矛盾："
                    + (implements
                        ? "它实现了 IOutputDialect（能渲染 OUTPUT/RETURNING），"
                          + "但能力位说不行（SupportsOutput = " + caps.SupportsOutput
                          + "、SupportsReturning = " + caps.SupportsReturning + "）。"
                        : "它没有实现 IOutputDialect（渲染不出 OUTPUT/RETURNING），"
                          + "但能力位说行（SupportsOutput = " + caps.SupportsOutput
                          + "、SupportsReturning = " + caps.SupportsReturning + "）。")
                    + "能力矩阵必须等于「实际能调到的 API」，请修正 provider 的能力表或渲染实现。");
            }

            if (implements)
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 不支持 " + operation + " 的 OUTPUT/RETURNING 子句。"
                + "五方言现状：SQL Server 走 OUTPUT、PostgreSQL / SQLite 走 RETURNING，"
                + "MySQL 与 Oracle 两家都没有这个语法"
                + "（Oracle 的 RETURNING INTO 只能把值取进 PL/SQL 变量，"
                + "不是本库要求的「返回结果集」形态；MySQL 自 8.0 起仍不支持 DML 的 RETURNING）。"
                + "三条出路：① 改用 SQL Server / PostgreSQL / SQLite；"
                + "② 只要拿到自增主键时，用「插入后再按业务键回查」两步走；"
                + "③ 需要行集时，把 " + operation + " 拆成「先 SELECT 出目标行、再执行 DML」。",
                "OUTPUT",
                dialect.Name,
                null);
        }
    }
}
