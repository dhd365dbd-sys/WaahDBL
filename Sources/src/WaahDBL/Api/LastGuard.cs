using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// <c>Last</c> / <c>LastOrDefault</c> 族的<b>构建期门禁</b>（两条链共用一处）。
    /// <para>
    /// 为什么这两个终态需要门禁，而 <c>First</c> 族不需要：<c>First</c> 在任何查询上都有定义
    /// （「数据库先回哪一行」虽然不确定，但那正是调用方要的语义）；<c>Last</c> 的语义则<b>依赖排序</b>，
    /// 且实现上要靠「反转 ORDER BY」（见 <see cref="SelectNode.CloneForLast"/>）。
    /// 反转这件事有两种情形会给出<b>错误答案而不是报错</b>，所以必须在构建期否决。
    /// </para>
    /// <para>
    /// ★ 按项目铁律「构建期否决、绝不静默降级」：下面两种情形都<b>抛</b>，不猜一个「差不多」的 SQL。
    /// 报文里必须带替代方案 —— 用户看到的不是「不支持」，而是「怎么改才对」。
    /// </para>
    /// </summary>
    internal static class LastGuard
    {
        private const string Feature = "Last 族";

        /// <summary>
        /// 校验「该查询能否安全地执行 <c>Last</c>」。
        /// </summary>
        /// <param name="node">待执行的 SELECT 节点（builder 的原始节点，不是克隆）。</param>
        /// <param name="dialectName">当前方言名（进异常便于断言是哪条防线触发）。</param>
        internal static void Require(SelectNode node, string dialectName)
        {
            if (node.OrderBy.Count == 0)
            {
                throw new NotSupportedException(
                    "Last() 需要查询自带 ORDER BY：SQL 的结果集本身没有行序 ——「最后一行」"
                    + "只有在排好序之后才有定义。不加 ORDER BY 时数据库返回的行序由执行计划决定，"
                    + "同一条查询今天回第 1 行、换个索引或改了统计信息就可能回第 6 行，"
                    + "Last() 于是静默给出不同的数据（本库不做这种没有语义依据的猜测）。"
                    + "请在 Select(...) 之后接 OrderBy(r => new object[] { r.某列 })（按结果列）"
                    + "或 OrderBy<表>(x => new object[] { x.某列 })（按源表列），再调 Last；"
                    + "若你要的其实是「某列最大/最小的那一行」，写 OrderBy(r => new object[] { r.某列.Desc() }).First() 更直接。",
                    Feature,
                    dialectName,
                    null);
            }

            if (node.Skip.HasValue || node.Take.HasValue)
            {
                throw new NotSupportedException(
                    "Last() 不能用在已经 Skip/Take 的查询上：它的实现是「反转 ORDER BY 再取第一行」，"
                    + "而反转后取到的第一行永远是【整个结果集】的最后一行，不是限行区间内的最后一行"
                    + "（Take(10).Last() 要的是第 10 行，反转后拿到的却是全集最后一行；"
                    + "Skip(2).Last() 在原结果不足 3 行时本该返回空，反转后却会返回一行）。"
                    + "这两种语义没有等价的单条 SQL 改写，所以本库在构建期否决，而不是给你一个看似能跑的错误答案。"
                    + "需要正确结果请改写为 ToList().Last()（内存取尾，代价是把区间拉回内存），"
                    + "或把区间做成派生表后用 ROW_NUMBER() 窗口显式过滤。",
                    Feature,
                    dialectName,
                    null);
            }
        }
    }
}
