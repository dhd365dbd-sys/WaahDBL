using System;

namespace WaahDBL
{
    /// <summary>
    /// <c>Page(pageNumber, pageSize)</c> 的偏移量换算与边界校验（V38 / D48）。
    /// <para>
    /// <b>两个</b>构建器共用同一份换算：<c>ProjectionBuilder</c>（<c>Skip</c> / <c>Take</c> / <c>Page</c> 的真实现）
    /// 与 <c>SetOperationBuilder</c>（UNION / INTERSECT / EXCEPT 之后的分页）；
    /// 另有<b>子查询 lambda</b> 里的 <c>Page(...)</c>（<c>SqlExpressionTranslator</c> 的
    /// <c>TranslateSubQueryLambda</c>）也走这里 —— 避免各写一遍导致口径漂移。
    /// </para>
    /// <para>
    /// ⚠️ 此前这里写的是「三个构建器（QueryBuilder / MultiTableQueryBuilder / SetOperationBuilder）」。
    /// V46 把 <c>Skip</c> / <c>Take</c> / <c>Page</c> 从 <c>QueryBuilder</c> 移到了
    /// <c>IProjection</c>（见 <c>IFrom.cs</c> 的记录），<c>QueryBuilder</c> 与
    /// <c>MultiTableQueryBuilder</c> 现在只剩一句"分页糖随实现一起搬到 ProjectionBuilder"的注释、
    /// 不再调用本类 —— 那段描述在 V46 之后就过时了。
    /// </para>
    /// <para>
    /// ★ 换算按 <c>long</c> 进行：<c>(pageNumber - 1) * pageSize</c> 在 <c>int</c> 上会静默溢出，
    /// 溢出后变成一个「看起来合法」的小偏移量 ⇒ 分页结果错得无声无息。故先按 long 算、再判范围。
    /// </para>
    /// </summary>
    internal static class PageRange
    {
        /// <summary>
        /// <b>分页参数的负值守卫</b>（V90）：<c>Skip</c> / <c>Take</c> 的裸入口一律走这里。
        /// <para>
        /// <b>为什么必须拦</b>：负值在五家的行为<b>完全不收敛</b> ——
        /// </para>
        /// <list type="bullet">
        /// <item>SQLite：<c>LIMIT -1</c> 是<b>合法语法，含义为「无限制」</b>（官方文档明写）；
        /// <c>OFFSET -2</c> 被当成 0。⇒ <c>Take(-1).ToList()</c> <b>静默返回全表</b>。</item>
        /// <item>PostgreSQL / MySQL：<c>LIMIT -1</c> 直接报错；
        /// SQL Server：<c>TOP (-1)</c> 语法错、<c>OFFSET -5 ROWS</c> 报错；
        /// Oracle：<c>FETCH FIRST -1 ROWS ONLY</c> 报错。</item>
        /// </list>
        /// <para>
        /// 也就是说「同一个 <c>Take(-1)</c>，四处炸、一处悄悄返回全表」——
        /// 正是本库最不能接受的那种跨库不一致。构建期拦住，五家行为统一。
        /// </para>
        /// <para>
        /// 与 <c>Page(pageNumber, pageSize)</c> 的口径一致：那里对 <c>&lt; 1</c> 就抛，
        /// 而 <c>Skip</c> / <c>Take</c> 此前是裸赋值（截图级证据：<c>.Take(-1)</c> 渲染出
        /// <c>LIMIT -1</c>）。
        /// </para>
        /// </summary>
        /// <param name="parameterName">参数名（<c>count</c>）。</param>
        /// <param name="value">传入的行数。</param>
        internal static void RequireNonNegative(string parameterName, int value)
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(
                    parameterName,
                    value,
                    "分页参数不能为负数。"
                    + "负值在各方言上的行为不收敛：SQLite 的 LIMIT -1 表示「无限制」（会静默返回全部行），"
                    + "而 PostgreSQL / MySQL 报错、SQL Server 的 TOP (-1) 语法错、Oracle 的 FETCH FIRST -1 报错 —— "
                    + "同一个调用一处返回全表、四处抛异常。本库在构建期统一否决。"
                    + "若要「取全部行」，直接去掉 Take；若要「取 0 行」，用 Take(0)。");
            }
        }

        /// <summary>
        /// 把 1-based 的页码换算成 <c>OFFSET</c> 用的行偏移量。
        /// </summary>
        /// <param name="pageNumber">页码（1-based）。小于 1 时抛。</param>
        /// <param name="pageSize">每页行数。小于 1 时抛。</param>
        /// <returns>偏移行数（第 1 页恒为 0）。</returns>
        internal static int ComputeSkip(int pageNumber, int pageSize)
        {
            if (pageNumber < 1)
            {
                throw new ArgumentOutOfRangeException(
                    "pageNumber", pageNumber, "Page 的页码是 1-based，不能小于 1。");
            }

            if (pageSize < 1)
            {
                throw new ArgumentOutOfRangeException(
                    "pageSize", pageSize, "Page 的每页行数不能小于 1。");
            }

            long skip = ((long)pageNumber - 1L) * (long)pageSize;
            if (skip > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(
                    "pageNumber", pageNumber,
                    "Page 换算出的偏移量超出 int 范围（pageNumber × pageSize 过大）。");
            }

            return (int)skip;
        }
    }
}
