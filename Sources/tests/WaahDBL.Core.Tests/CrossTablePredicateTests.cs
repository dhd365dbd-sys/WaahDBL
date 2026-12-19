using System;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>多表 DML 的跨表关联校验要认 IN 子查询形态</b>（B26 / D313）。
    /// <para>
    /// <b>缺陷</b>：<c>HasCrossTablePredicate</c> 只处理 <c>BinaryNode</c>，且
    /// <c>IsCrossTableComparison</c> 要求比较两侧<b>直接都是</b>带别名的 <c>ColumnNode</c>。
    /// 于是 <c>o.Id IN (SELECT r.OrderId FROM t_refund)</c> 这种标准关联写法被判成「无关联」，
    /// 构建期抛「未与任何其他表建立关联」。
    /// </para>
    /// <para>
    /// <b>安全边界（本条用例的一半价值）</b>：判据放宽后<b>不能</b>把
    /// <c>o.Id == 1</c> 这种「单个表的过滤」也当成关联 ——
    /// 那等于把笛卡尔积更新放过去，而这个守卫存在的唯一理由就是拦它。
    /// </para>
    /// </summary>
    public class CrossTablePredicateTests
    {
        private static WaahDBLContext CreateContext()
        {
            TestDialect dialect = new TestDialect();
            dialect.Capabilities.SupportsMultiTableUpdate = true;
            dialect.Capabilities.SupportsMultiTableDelete = true;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>IN 子查询（单表、无别名）算跨表关联 ⇒ 放行</b>，且渲染出的 SQL 里确实有 IN。
        /// <para>
        /// ★ 用 <c>db.From&lt;RefundProbe&gt;()</c>（<b>不带别名</b>）—— 这正是原实现漏掉的那一形态：
        /// 子查询列没有别名，按「别名是否非目标表」判永远判不出。
        /// </para>
        /// </summary>
        [Fact]
        public void 多表UPDATE_IN子查询算关联_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .Where<OrderProbe>(o => o.Id.In(db.From<RefundProbe>((string)null).Select(r => r.OrderId)))
                    .ToRendered().Sql;

                Assert.Contains("UPDATE", sql);
                Assert.Contains("IN (SELECT", sql);
            }
        }

        /// <summary>
        /// <b>反面：只有单个表的过滤 ⇒ 仍然拒绝</b>。
        /// <para>
        /// 修前这条本来就抛（守卫很严），修后必须<b>继续抛</b> —— 否则就是把笛卡尔积放过去了。
        /// 这条用例是「放宽」与「漏判」之间的那道线。
        /// </para>
        /// </summary>
        [Fact]
        public void 多表UPDATE_只有单表过滤_仍然拒绝()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe, CustomerProbe>("o", "c")
                            .Update<OrderProbe>()
                            .Set(o => o.Status, "x")
                            .Where<OrderProbe>(o => o.Id == 1)
                            .AllowAllRows()
                            .ToRendered();
                    });

                Assert.Contains("未与任何其他表建立关联", ex.Message);
            }
        }

        /// <summary>
        /// <b>多表 DELETE 的 IN 子查询同样放行</b>。
        /// <para>
        /// ★ 这条是 P-01 的护栏：DELETE 侧此前是**另一份**独立实现，B26 只修 UPDATE 侧的话它会继续误拒。
        /// 收口到 <c>CrossTablePredicateGuard</c> 之后两边走同一判据。
        /// </para>
        /// </summary>
        [Fact]
        public void 多表DELETE_IN子查询算关联_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .Delete<OrderProbe>()
                    .Where<OrderProbe>(o => o.Id.In(db.From<RefundProbe>((string)null).Select(r => r.OrderId)))
                    .ToRendered().Sql;

                Assert.Contains("DELETE", sql);
                Assert.Contains("IN (SELECT", sql);
            }
        }

        /// <summary>
        /// <b>DELETE 侧同样保持「单表过滤仍然拒绝」</b>（与 UPDATE 侧对称，防收口后一侧松一侧紧）。
        /// </summary>
        [Fact]
        public void 多表DELETE_只有单表过滤_仍然拒绝()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe, CustomerProbe>("o", "c")
                            .Delete<OrderProbe>()
                            .Where<OrderProbe>(o => o.Id == 1)
                            .AllowAllRows()
                            .ToRendered();
                    });

                Assert.Contains("未与任何其他表建立关联", ex.Message);
            }
        }
    }
}
