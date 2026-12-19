using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// <b>「标量终态」的语句构造器</b>（V89 B1）：把一条查询收敛成「只返回一个值」的 SELECT。
    /// <para>
    /// <b>此前是什么样</b>：<c>Count()</c> / <c>Count(col)</c> / <c>Sum</c> / <c>Avg</c> /
    /// <c>Min</c> / <c>Max</c> / <c>All</c> / <c>ToScalar</c> 各自 <c>new SelectNode()</c> 再
    /// 手工复制 <c>From</c> / <c>Where</c> —— 三个 builder 里共 <b>11 处</b>这样的复制。
    /// 复制清单不全的代价已经付过：<c>GroupBy</c>/<c>HAVING</c>/<c>DISTINCT</c>/<c>WITH</c>
    /// 都被漏掉过（B0 已修 Count/Any 的语义，但复制的写法本身还在，随时会漏下一次）。
    /// </para>
    /// <para>
    /// <b>两种形态</b>：
    /// <list type="bullet">
    /// <item><see cref="BuildCount"/> —— 数「结果集有多少行」。分组/去重时包派生表，
    /// 让数据库自己数（<c>SELECT COUNT(*) FROM (…) AS __cnt</c>）；</item>
    /// <item><see cref="BuildScalar"/> —— 单值聚合（SUM/AVG/…/ToScalar/All）。
    /// 分组场景语义上不是标量，由调用方在构建期否决，这里只负责把行集定义搬全。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ★ <b>WITH 一律提升到外层</b>：CTE 定义不能写在派生表里
    /// （<c>FROM (WITH … SELECT …)</c> 五家全非法），所以这两条路径都必须先把
    /// <c>source.With</c> 搬到新语句的根部。
    /// </para>
    /// </summary>
    internal static class ScalarQueryNodes
    {
        /// <summary>派生表别名。长度 5，远低于最紧的方言上限（Oracle 30）。</summary>
        internal const string DerivedAlias = "__cnt";

        /// <summary>
        /// 构造 <c>COUNT(*)</c>：分组 / HAVING / DISTINCT 任一存在时包派生表。
        /// <para>
        /// <b>为什么必须包</b>：<c>GroupBy(a).Count()</c> 的语义是<b>组的个数</b>，
        /// 直接把 <c>COUNT(*)</c> 挂在原 FROM 上数的是<b>行数</b> —— 数字看着合理、含义完全错。
        /// </para>
        /// </summary>
        /// <param name="source">原查询节点（不会被修改）。</param>
        /// <returns>一条只含 <c>COUNT(*)</c> 的 SELECT。</returns>
        internal static SelectNode BuildCount(SelectNode source)
        {
            SelectNode countNode = new SelectNode();
            countNode.Items.Add(new SelectItem(new CountStarNode(), null));

            CopyWith(source, countNode);

            // ★ 分页必须算进来（V90）：ORDER BY / FOR UPDATE 确实不改行数，但 Skip / Take
            //   <b>就是改行数的那个东西</b>。此前把三者一起归成「结果集级操作」剥掉，于是
            //   q.Take(10).Count() 返回全表行数 —— 同一个查询对象，ToList().Count 给 10、
            //   Count() 给 20000，两个答案。
            bool hasPaging = source.Skip.HasValue || source.Take.HasValue;

            if (source.GroupBy.Count > 0 || source.Having != null || source.IsDistinct || hasPaging)
            {
                countNode.From = new FromNode(source.CloneForDerivedAggregate(hasPaging), DerivedAlias);
                return countNode;
            }

            countNode.From = source.From;
            countNode.Where = source.Where;
            return countNode;
        }

        /// <summary>
        /// 构造单值聚合语句：投影换成聚合/标量表达式，
        /// <b>行集定义全部搬过来</b>（From / Where / GroupBy / Having / With）。
        /// <para>
        /// <b>默认不搬排序与分页</b>：对聚合（SUM/AVG/…）来说它们不改变结果，
        /// 某些方言在聚合查询里还会直接报错。
        /// </para>
        /// <para>
        /// ★ <b>但 <paramref name="singleRow"/> 为 <c>true</c> 时必须搬</b> —— 那是
        /// <c>ToScalar</c> 这一路：投影是<b>普通列</b>（不是聚合），数据库会返回<b>多行</b>，
        /// 「取哪一行」完全由 ORDER BY / OFFSET 决定。此前这三样被一起剥掉，
        /// 于是 <c>q.OrderBy(x =&gt; x.Id).Skip(3).Take(5).ToScalar(x =&gt; x.Id)</c>
        /// 返回的是<b>第 1 行</b>而不是第 4 行 —— 与 <c>ToList().Skip(3).First().Id</c> 不一致。
        /// </para>
        /// </summary>
        /// <param name="source">原查询节点。</param>
        /// <param name="projection">要放进 SELECT 列表的单值表达式。</param>
        /// <param name="extraWhere">额外条件（与原 WHERE 取 AND）；null = 不加。</param>
        /// <param name="singleRow">
        /// 是否把结果收敛成<b>至多一行</b>（<c>ToScalar</c> 用）：
        /// 搬 ORDER BY / OFFSET / DISTINCT，并把 <c>Take</c> 收敛为 1。
        /// </param>
        internal static SelectNode BuildScalar(
            SelectNode source, SqlNodeBase projection, SqlNodeBase extraWhere, bool singleRow = false)
        {
            SelectNode scalarNode = new SelectNode();
            scalarNode.Items.Add(new SelectItem(projection, null));

            CopyWith(source, scalarNode);

            scalarNode.From = source.From;
            scalarNode.Where = extraWhere == null
                ? source.Where
                : (source.Where == null
                    ? extraWhere
                    : new BinaryNode(BinaryOperator.And, source.Where, extraWhere));

            scalarNode.Having = source.Having;

            for (int i = 0; i < source.GroupBy.Count; i++)
            {
                scalarNode.GroupBy.Add(source.GroupBy[i]);
            }

            if (singleRow)
            {
                // DISTINCT 影响「哪些行算候选」，OFFSET 决定从第几行开始，ORDER BY 决定顺序。
                // 三者都搬，语义才与 ToList() 那一侧逐字一致。
                scalarNode.IsDistinct = source.IsDistinct;

                for (int i = 0; i < source.OrderBy.Count; i++)
                {
                    scalarNode.OrderBy.Add(source.OrderBy[i]);
                }

                scalarNode.Skip = source.Skip;

                // Take 收敛为 1：调用方只要一行的值，多发 N-1 行纯属浪费带宽。
                //   ★ Take(0) 原样保留 —— 那是「明确要 0 行」，收敛成 1 会是另一回事。
                scalarNode.Take = source.Take.HasValue && source.Take.Value < 1 ? 0 : 1;
            }

            return scalarNode;
        }

        private static void CopyWith(SelectNode source, SelectNode target)
        {
            for (int i = 0; i < source.With.Count; i++)
            {
                target.With.Add(source.With[i]);
            }
        }
    }
}
