using System.Collections.Generic;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// V63：<see cref="SqlNodeInspector.WalkCteReferences"/> 对 <see cref="StringAggNode"/> 的处理。
    /// <para>
    /// <b>为什么需要这个文件</b>：<c>SqlNodeInspector</c> 的注释里写着一条铁律 ——
    /// 「<b>新增节点类型时必须同步补分支</b>」，理由是它的分派<b>没有兜底</b>：
    /// 未列出的类型一律<b>静默什么都不做</b>。于是漏一个分支不会报错，只会让「树里引用了哪个 CTE」
    /// 少算一处 ⇒ 依赖它的两处判据各自静默出错：
    /// <list type="bullet">
    /// <item><c>CteBody.IsRecursive</c> —— 漏一处就漏掉 <c>RECURSIVE</c> 关键字（静默错 SQL）；</item>
    /// <item><c>CteSet</c> 的声明顺序校验 —— 漏一处就放过「引用未声明 CTE」。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ★ 本文件是 V63 收口时<b>补的覆盖缺口</b>：负向验证发现，摘掉 <c>StringAggNode</c> 分支
    /// 时整套 Dialect 用例<b>无一变红</b> —— 因为此前没有任何用例把 StringAgg 放进 CTE 场景。
    /// 「摘了也不红」不等于「分支不重要」，而等于「没人看着它」（负向验证规矩 16 的原话）。
    /// </para>
    /// <para>
    /// <b>为什么直接构造 <see cref="SqlNodeBase"/> 而不是走查询链</b>：本文件要验的是
    /// <b>遍历本身</b>，不是翻译器产出什么形状。用「参数位 / 排序位各挂一个带 CTE 名的
    /// <see cref="FromNode"/>」把遍历路径压到最小：不依赖 CTE 构建 API、不依赖任何方言，
    /// 且摘掉分支后必然翻面（未知类型 ⇒ 静默不做 ⇒ <c>ReferencesCte</c> 返回 false）。
    /// </para>
    /// </summary>
    public class StringAggNodeInspectionTests
    {
        /// <summary>
        /// <b>参数位</b>里的 CTE 引用必须被扫出；同时用「另一个名字」做阴性对照，
        /// 证明返回 <c>true</c> 不是因为判据恒真。
        /// </summary>
        [Fact]
        public void 字符串聚合_参数位里的CTE引用_能被扫出()
        {
            StringAggNode agg = new StringAggNode(new FromNode("cte_arg", "a"), ",", null);

            Assert.True(SqlNodeInspector.ReferencesCte(agg, "cte_arg"));
            Assert.False(SqlNodeInspector.ReferencesCte(agg, "cte_other"));
        }

        /// <summary>
        /// <b>排序位</b>（<c>WITHIN GROUP (ORDER BY …)</c> 的内容）里的 CTE 引用同样必须被扫出。
        /// <para>
        /// 这一格与上一格是<b>两个独立的子节点</b>：只补 <c>Argument</c> 不补 <c>SortKeys</c>
        /// 的分支会在这里翻面 —— 正是「参数位与排序位都可能引用 CTE」这句话的可执行形态。
        /// </para>
        /// </summary>
        [Fact]
        public void 字符串聚合_排序键里的CTE引用_能被扫出()
        {
            IList<OrderByItem> sortKeys = new List<OrderByItem>();
            sortKeys.Add(new OrderByItem(new FromNode("cte_sort", "s"), false));

            StringAggNode agg = new StringAggNode(new FromNode("cte_arg", "a"), ",", sortKeys);

            Assert.True(SqlNodeInspector.ReferencesCte(agg, "cte_sort"));
            Assert.False(SqlNodeInspector.ReferencesCte(agg, "cte_arg_missing"));
        }

        /// <summary>
        /// <c>CollectCteReferences</c> 的<b>顺序与去重</b>：参数位在前、排序键在后（与遍历代码同序），
        /// 且同一名字只出现一次。
        /// <para>
        /// 顺序不是小事：<c>CteSet</c> 拿这份列表做「引用必须先声明」的校验，
        /// 顺序错了会把合法声明顺序判成非法。
        /// </para>
        /// </summary>
        [Fact]
        public void 字符串聚合_收集CTE引用_参数位在前排序键在后且去重()
        {
            IList<OrderByItem> sortKeys = new List<OrderByItem>();
            sortKeys.Add(new OrderByItem(new FromNode("cte_b", "b"), false));
            sortKeys.Add(new OrderByItem(new FromNode("cte_a", "a"), false));

            StringAggNode agg = new StringAggNode(new FromNode("cte_a", "a1"), ",", sortKeys);

            IList<string> names = new List<string>();
            SqlNodeInspector.CollectCteReferences(agg, names);

            Assert.Equal(2, names.Count);
            Assert.Equal("cte_a", names[0]);
            Assert.Equal("cte_b", names[1]);
        }

        /// <summary>
        /// 排序位为空（<c>null</c> 与空列表等价）时<b>不得抛</b>：<see cref="StringAggNode"/>
        /// 的构造函数已把 <c>null</c> 归一化为空列表，遍历代码直接 <c>for</c> 它。
        /// <para>
        /// 这一格钉的是「无排序形态最常见的 StringAgg 也必须能过 inspector」——
        /// 若哪天有人把归一化删了，这里会以 <c>NullReferenceException</c> 翻面，
        /// 而不是在某个 CTE 查询上偶发。
        /// </para>
        /// </summary>
        [Fact]
        public void 字符串聚合_无排序_遍历不抛()
        {
            StringAggNode agg = new StringAggNode(new FromNode("cte_only", "o"), ",", null);

            Assert.Empty(agg.SortKeys);

            IList<string> names = new List<string>();
            SqlNodeInspector.CollectCteReferences(agg, names);

            Assert.Single(names);
            Assert.Equal("cte_only", names[0]);
        }
    }
}
