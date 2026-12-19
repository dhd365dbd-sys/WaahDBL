using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 构建期门禁（V38）：**分页必须有 <c>ORDER BY</c>** —— 仅对
    /// <see cref="IPaginationOrderByDialect"/> 声明的方言生效（当前 = SQL Server）。
    /// <para>
    /// 判据：<c>dialect is IPaginationOrderByDialect &amp;&amp; (Skip.HasValue || Take.HasValue)
    /// &amp;&amp; OrderBy.Count == 0</c> ⇒ 抛。
    /// </para>
    /// <para>
    /// 为什么只在构建期拦：SQL Server 的 <c>OFFSET … FETCH</c> 是<b>语法</b>约束（不是性能或语义建议），
    /// 放过去只会得到一条一定跑不通的 SQL；而本项目铁律是「构建期否决，不静默降级」。
    /// 其余四家本不要求 <c>ORDER BY</c>，强行约束属误伤，故<b>只对 SQL Server 生效</b>。
    /// </para>
    /// <para>
    /// 调用点：各构建器的 <c>Render()</c>，紧挨既有的 <c>CteSet.RequireAllReferencesDefined(...)</c> ——
    /// 那里是所有渲染出口（<c>ToRendered</c> / <c>ToList</c> / <c>First</c> …）的唯一汇聚点，
    /// 挂在此处天然全覆盖。
    /// </para>
    /// </summary>
    internal static class PaginationOrderByGuard
    {
        /// <summary>异常上的能力标签（与「只 Skip 不 Take」共用同一 Feature）。</summary>
        private const string Feature = "分页";

        /// <summary>
        /// 校验：该方言若要求分页配 <c>ORDER BY</c>，则分页存在而排序为空时抛。
        /// </summary>
        /// <param name="node">待渲染的查询节点。</param>
        /// <param name="dialect">目标方言。</param>
        /// <param name="operation">触发本次渲染的上下文名（用于错误信息）。</param>
        internal static void Require(SelectNode node, IDialect dialect, string operation)
        {
            if (node == null || dialect == null)
            {
                return;
            }

            // ★ V85：「只 Take、不 Skip」且方言能把它落成前缀 TOP（当前 = SQL Server）⇒ 不需要 ORDER BY。
            //   理由：TOP 不依附 ORDER BY，这条 SQL 本身<strong>语法合法</strong>；继续拦等于把
            //   SQL Server 的语法限制当成正确性要求，让同一句 .Take(n) 在其余四家能跑、在这里抛。
            //   顺序不确定性依然存在（与 LIMIT n 完全等价），由文档说明，不由构建期否决买单。
            if (dialect is IPaginationTopDialect && node.Take.HasValue && !node.Skip.HasValue)
            {
                return;
            }

            RequireCore(node.Skip, node.Take, node.OrderBy, dialect, operation, false);
        }

        /// <summary>
        /// 校验集合运算 compound 结尾的分页（V84）：<c>Skip/Take</c> 挂在
        /// <see cref="SetOperationNode"/> 上，与 <see cref="SelectNode"/> 是同一套约束。
        /// <para>
        /// ★ V85：这里<b>不</b>适用「只 Take 就免 ORDER BY」的豁免 —— compound 层写不了
        /// <c>TOP</c>（<c>TOP</c> 只能跟单条 <c>SELECT</c>），SQL Server 的
        /// <c>A UNION B</c> 取前 N 行只能写成 <c>… ORDER BY … OFFSET 0 ROWS FETCH NEXT n ROWS ONLY</c>，
        /// 而它依附 <c>ORDER BY</c>。所以 <c>union.Take(10)</c> 仍要求 <c>OrderBy</c>。
        /// </para>
        /// </summary>
        /// <param name="node">待渲染的集合运算节点。</param>
        /// <param name="dialect">目标方言。</param>
        /// <param name="operation">触发本次渲染的上下文名（用于错误信息）。</param>
        internal static void Require(SetOperationNode node, IDialect dialect, string operation)
        {
            if (node == null || dialect == null)
            {
                return;
            }

            RequireCore(node.Skip, node.Take, node.OrderBy, dialect, operation, true);
        }

        private static void RequireCore(
            int? skip,
            int? take,
            IList<OrderByItem> orderBy,
            IDialect dialect,
            string operation,
            bool isCompound)
        {
            if (!(dialect is IPaginationOrderByDialect))
            {
                return;
            }

            if (!skip.HasValue && !take.HasValue)
            {
                return;
            }

            if (orderBy != null && orderBy.Count > 0)
            {
                return;
            }

            // compound 的文案必须说清「为什么单条 SELECT 能过、这里不能」——
            // 否则用户刚在 .Take(n) 上验证过可行，换成集合运算就撞上同一句提示，会以为是 bug。
            string reason = isCompound
                ? "集合运算结尾的分页只能写成 OFFSET … FETCH（TOP 只能跟单条 SELECT，写不到 compound 层），"
                  + "而该语法在 " + dialect.Name + " 上要求同时给出 ORDER BY，但这条集合运算只有 Skip/Take/Page 而没有 OrderBy。"
                : "方言 " + dialect.Name + " 的 OFFSET/FETCH 分页语法要求同时给出 ORDER BY，"
                  + "但该查询只有 Skip/Take/Page 而没有 OrderBy。";

            throw new NotSupportedException(
                operation + "：" + reason
                + "分页本身也依赖确定的顺序。请在分页之前追加 OrderBy(...)。",
                Feature,
                dialect.Name,
                null);
        }
    }
}
