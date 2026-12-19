using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>多表 UPDATE / DELETE 的「连接类型」门禁</b>（P49 静态扫描发现的零覆盖守卫）。
    /// <para>
    /// <b>为什么补这一组</b>：<c>MultiTableDmlJoinGuard</c> 有三条不同的拒绝路径
    /// （第 1 跳非 INNER / 后续跳非 INNER 且未授权 / ON 引用了目标表），各自带<b>独立文案与独立开关</b>，
    /// 但全仓库<b>零测试引用</b> —— 也就是说：这三条文案、两个开关名、以及「第 1 跳归一化成 INNER」
    /// 这个行为，此前<b>没有任何证据</b>。这种"守卫写了但没人测"的状态，靠人读代码是看不出来的，
    /// 由 <c>Tools/guard-audit/sweep.py</c> 扫出来。
    /// </para>
    /// <para>
    /// 判据只依赖 Core 替身 <see cref="TestDialect"/>：它不是 <c>IMultiTableDmlJoinTreeDialect</c>
    /// ⇒ 走「目标表不能进 FROM/USING」那条分支（与 PG / Oracle / SQLite 同形）。
    /// </para>
    /// </summary>
    public class MultiTableDmlJoinGuardTests
    {
        private static WaahDBLContext CreateContext(Action<WaahDBLOptions> configure)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true);

            if (configure != null)
            {
                configure(options);
            }

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>第 1 跳非 INNER ⇒ 构建期抛</b>，且报文要指出「第 1 跳」与两条出路。
        /// <para>
        /// 语义：目标表不能出现在 <c>FROM</c> / <c>USING</c> 列表里 ⇒ 这一跳只能由 WHERE 表达 ⇒
        /// 必然是 INNER。写 <c>LeftJoin</c> 不会「保留目标表所有行」，只会被悄悄当成 INNER。
        /// </para>
        /// </summary>
        [Fact]
        public void 第1跳是LeftJoin_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(null))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .LeftJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .Update<OrderProbe>()
                        .Set(o => o.Status, "x")
                        .AllowAllRows();
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                Assert.Contains("第 1 跳", ex.Message);
                Assert.Contains("CoerceFirstHopJoinToInnerInMultiTableDml", ex.Message);
                Assert.Contains("InnerJoin", ex.Message);
            }
        }

        /// <summary>
        /// <b>授权后放行，并且真的归一化成 INNER</b>（不是「放行但照样渲染 LEFT」）。
        /// <para>
        /// 这是这条守卫里唯一「会改 AST」的行为：第二趟把第 1 跳换成 INNER 副本节点，
        /// 渲染器随即走「ON 平移进 WHERE」老路。若哪天有人把归一化删了，本用例的 SQL 断言会立刻红
        /// （<c>LEFT JOIN</c> 会重新出现）。
        /// </para>
        /// </summary>
        [Fact]
        public void 授权后_第1跳归一化为Inner_渲染里不再有LEFT()
        {
            using (WaahDBLContext db = CreateContext(delegate(WaahDBLOptions options)
            {
                options.CoerceFirstHopJoinToInnerInMultiTableDml = true;
            }))
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .LeftJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.Contains("UPDATE", sql);
                Assert.DoesNotContain("LEFT", sql);
            }
        }

        /// <summary>
        /// <b>后续跳非 INNER 且未授权 ⇒ 抛</b>（<c>AllowNonInnerJoinInMultiTableDml</c> 是那个开关）。
        /// <para>
        /// 与第 1 跳的区别：这一跳的 ON 本来就能写进 WHERE，平移对 INNER 等价、对 LEFT 则是语义改写
        /// （本该保留的行被过滤掉，SQL 仍跑得通、结果集悄悄变）。所以默认拒绝。
        /// </para>
        /// </summary>
        [Fact]
        public void 后续跳是LeftJoin_未授权_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(null))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe, MulJoinProbe>("o", "c", "m")
                        .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .LeftJoin<CustomerProbe, MulJoinProbe>((c, m) => c.Id == m.Id)
                        .Update<OrderProbe>()
                        .Set(o => o.Status, "x")
                        .AllowAllRows();
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                Assert.Contains("AllowNonInnerJoinInMultiTableDml", ex.Message);
            }
        }

        /// <summary>
        /// <b>后续跳的 ON 引用了目标表 ⇒ 即使授权也拦</b>（第三种拒绝路径，报文不同）。
        /// <para>
        /// <b>为什么这条直接调守卫、而不走链式 API</b>：要让第 2 跳的 ON 引用目标表别名，
        /// 需要 lambda 同时拿到「第 2 跳右表」与「目标表」——链式 API 的 join lambda 只给相邻两张表的形参，
        /// C# 层写不出这种表达式。而守卫的判据是<b>节点 + 一个 bool 列表</b>（<c>joinOnReferencesTarget</c>），
        /// 直接构造节点反而<b>更精确</b>：它把「ON 引用了目标表」这件事显式摆出来，
        /// 不依赖翻译器是否恰好把它算对。
        /// </para>
        /// </summary>
        [Fact]
        public void 后续跳的ON引用目标表_即使授权也抛()
        {
            IDialect dialect = new TestDialect(true);

            List<JoinNode> joins = new List<JoinNode>
            {
                new JoinNode(JoinType.Inner, new FromNode(null, "t_customer", "c"), null),
                new JoinNode(JoinType.Left, new FromNode(null, "t_mul_join", "m"), null)
            };

            // 第 2 跳（下标 1）的 ON 引用了目标表 ⇒ 目标表不在 FROM/USING 列表里，写不出来。
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                MultiTableDmlJoinGuard.EnsureJoinTypesSupported(
                    dialect, joins, new List<bool> { false, true },
                    true,     // allowNonInner：已授权后续跳
                    false,    // coerceFirstHopToInner：不涉及
                    "UPDATE");
            });

            Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
            Assert.Contains("引用了目标表", ex.Message);
        }

        /// <summary>
        /// <b>全 INNER 链一律放行</b>（守卫生效的边界）：门禁只针对「非 INNER 语义改写」，
        /// 全 INNER 的 ON 平移进 WHERE 是等价的。这条防的是「守卫写成了一刀切」。
        /// </summary>
        [Fact]
        public void 全Inner链_放行()
        {
            using (WaahDBLContext db = CreateContext(null))
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.Contains("UPDATE", sql);
            }
        }
    }

    /// <summary>三表链用的第三张探测表（前两张复用 <see cref="OrderProbe"/> / <see cref="CustomerProbe"/>）。</summary>
    [Table("mul_join_probe")]
    public class MulJoinProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "tag", Length = 20)]
        public string Tag { get; set; }
    }
}
