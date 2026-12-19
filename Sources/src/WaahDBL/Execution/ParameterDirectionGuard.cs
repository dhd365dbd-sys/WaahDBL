using System.Data;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>参数方向的能力门禁</b>：把「这个方向在本方言上有没有意义」在<b>绑参阶段</b>判掉。
    /// <para>
    /// <b>为什么必须有</b>（V80 实测）：<c>ParameterDirection.ReturnValue</c> 在 MySQL / PostgreSQL /
    /// Oracle / SQLite 上<b>不报错</b>，驱动<b>接受</b>这个方向、执行也成功，只是参数值<b>永远是 null</b>。
    /// 调用方看到的是「执行成功 + 空值」，会一路查到自己的 SQL 上 —— 这是最难查的一类问题。
    /// 库的立场是「构建期否决、绝不静默降级」，所以在这里直接拒绝，并给出替代路径。
    /// </para>
    /// <para>
    /// ⚠️ <b>只拦 <c>ReturnValue</c></b>：<c>Output</c> / <c>InputOutput</c> <b>不</b>在这里判 ——
    /// 各驱动的支持面比能力矩阵更细（MySQL 的 <c>SupportsProcOutParameter = false</c> 说的是
    /// <b>本库 <c>ProcBuilder</c> 的单命令形态</b>装不下它，而驱动本身是支持的，
    /// 走 <c>Ado</c> + <see cref="ParameterSpec"/> 拿得到值）。错杀会砍掉一条真实可用的能力；
    /// 而 SQLite 的 <c>Output</c> 由 provider 自己拒绝（消息明确）。
    /// </para>
    /// </summary>
    internal static class ParameterDirectionGuard
    {
        /// <summary>
        /// 方向不受支持 ⇒ 抛 <see cref="NotSupportedException"/>（<c>Feature = "参数方向"</c>）。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="direction">要绑的参数方向。</param>
        internal static void EnsureSupported(IDialect dialect, ParameterDirection direction)
        {
            if (direction != ParameterDirection.ReturnValue)
            {
                return;     // 其余方向交给驱动（见类注释：不在这里错杀）
            }

            if (dialect.Capabilities.SupportsReturnValueParameter)
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 不支持 ParameterDirection.ReturnValue（存储过程的 RETURN 值）。"
                + "这不是「本框架还没实现」：它的驱动会<b>接受</b>这个方向、执行也<b>不报错</b>，"
                + "但参数值永远是 null —— 与其让你拿到「成功 + 空值」再去排查 SQL，不如在这里直接说清。"
                + "可行替代：① 把要返回的东西做成 OUT / INOUT 参数（ParameterSpec.Output / InputOutput，"
                + "MySQL / PG / Oracle 都支持）；② 用一条 SELECT 返回结果集（Procedure 里直接 SELECT，"
                + "或函数 SELECT * FROM fn()）；③ 只有 SQL Server 的过程有 RETURN 值这回事。",
                "参数方向",
                dialect.Name,
                null);
        }
    }
}
