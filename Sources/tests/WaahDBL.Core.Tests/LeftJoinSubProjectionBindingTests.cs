using System;
using System.Collections.Generic;
using System.Data;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>LeftJoinSub 链的 DTO 投影必须按名绑定，不能按位置</b>（B13 / D309）。
    /// <para>
    /// <b>缺陷</b>：<c>SubQueryJoinBuilder.Select</c> 调的是 <c>TranslateProjection(lambda)</c>
    /// 1 参重载 —— 它内部把绑定表算出来后<b>扔进 <c>ignored</c></b>；随后
    /// <c>new ProjectionBuilder&lt;TResult&gt;(context, node, writable)</c> 也不传 bindings。
    /// 于是物化走 <c>_bindings == null</c> 的老路径：<b>第 i 列喂第 i 个属性</b>。
    /// </para>
    /// <para>
    /// 而单表链 / 多表链 / 集合运算链都传了绑定表（按名绑定）⇒
    /// <b>同一份 DTO 写法，换条链结果就不同</b>。
    /// </para>
    /// <para>
    /// 两种失效形态（都静默）：① 属性数 &gt; 列数 ⇒ 多出的保持 default；
    /// ② <b>属性序 ≠ 列序 ⇒ 同类型时值被互换且完全不报错</b>（本条用例测的就是它）。
    /// </para>
    /// </summary>
    public class LeftJoinSubProjectionBindingTests
    {
        /// <summary>两个 <c>int</c> 属性 —— 错位时不会抛任何异常，只会静默互换。</summary>
        private sealed class PairDto
        {
            public int First { get; set; }

            public int Second { get; set; }
        }

        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>结果集两列：第 0 列 = 11（rt.Id），第 1 列 = 22（rt.OrderId）。</summary>
        private static FakeConnection ConnectionWithTwoInts()
        {
            DataTable table = new DataTable();
            table.Columns.Add("c0", typeof(int));
            table.Columns.Add("c1", typeof(int));
            table.Rows.Add(11, 22);

            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = table;
            return connection;
        }

        /// <summary>
        /// <b>属性序与投影列序相反 ⇒ 必须按名绑定，值不能被互换</b>。
        /// <para>
        /// 投影写的是 <c>{ Second = rt.Id, First = rt.OrderId }</c> ⇒ 列序是 <c>[Id, OrderId]</c>；
        /// DTO 的属性序是 <c>[First, Second]</c>。
        /// </para>
        /// <list type="bullet">
        /// <item><b>按位置（修前）</b>：<c>First = 列0 = 11</c>、<c>Second = 列1 = 22</c> —— 两个值<b>互换了</b>，
        /// 且因为都是 <c>int</c>，<b>没有任何异常</b>；</item>
        /// <item><b>按名（修后）</b>：<c>First = OrderId = 22</c>、<c>Second = Id = 11</c>。</item>
        /// </list>
        /// </summary>
        [Fact]
        public void 具名DTO_属性序与列序相反_按名绑定不错位()
        {
            FakeConnection connection = ConnectionWithTwoInts();

            using (WaahDBLContext db = CreateContext(connection))
            {
                var sub = db.From<RefundProbe>()
                    .Select(r => new { r.OrderId, r.Id });

                List<PairDto> rows = db.From<OrderProbe>()
                    .LeftJoinSub(sub, "rt", (o, rt) => o.Id == rt.OrderId)
                    // ★ 故意把 Second 写在前面、First 写在后面 ⇒ 投影列序 [rt.Id, rt.OrderId]
                    .Select((o, rt) => new PairDto { Second = rt.Id, First = rt.OrderId })
                    .ToList();

                Assert.Single(rows);

                // 按名绑定：First ← OrderId（22），Second ← Id（11）。
                Assert.Equal(22, rows[0].First);
                Assert.Equal(11, rows[0].Second);
            }
        }

        /// <summary>
        /// <b>对照：同样的「属性序 ≠ 列序」写在单表链上是正确的</b>。
        /// <para>
        /// 这条不是重复测单表链，而是给出<b>判据</b>：同一份 DTO 写法在两条链上必须同结果 ——
        /// 修前的差异正是「换条链就错」。
        /// </para>
        /// </summary>
        [Fact]
        public void 对照_同一写法在单表链上本来就正确()
        {
            FakeConnection connection = ConnectionWithTwoInts();

            using (WaahDBLContext db = CreateContext(connection))
            {
                // 单表链：投影列序 [Qty 转 int? 不行] —— 用 Id 与另一个 int 列。
                // OrderProbe 只有 Id 是 int；用 RefundProbe 的 Id / OrderId 两个 int 即可等价表达。
                List<PairDto> rows = db.From<RefundProbe>()
                    .Select(r => new PairDto { Second = r.Id, First = r.OrderId })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(22, rows[0].First);
                Assert.Equal(11, rows[0].Second);
            }
        }

        /// <summary>
        /// <b><c>OrderBy&lt;表&gt;()</c> 在这条链上现在可用</b>（B13 顺带修）。
        /// <para>
        /// 此前 <c>SubQueryJoinBuilder</c> 构造 <c>ProjectionBuilder</c> 时没传 <c>sources</c>，
        /// 于是本链的 <c>OrderBy&lt;TTable&gt;()</c> 必抛「本链没有源表信息」——
        /// 而这条链**是有源表的**（左表 T + 子查询 TSub）。
        /// </para>
        /// </summary>
        [Fact]
        public void OrderBy表_本链有源表_可用()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                var sub = db.From<RefundProbe>()
                    .Select(r => new { r.OrderId, r.Id });

                string sql = db.From<OrderProbe>()
                    .LeftJoinSub(sub, "rt", (o, rt) => o.Id == rt.OrderId)
                    .Select((o, rt) => new PairDto { First = rt.OrderId, Second = rt.Id })
                    // 签名是 Expression<Func<TTable, object[]>>（多列排序），不是单列。
                    .OrderBy<OrderProbe>(o => new object[] { o.Id })
                    .ToRendered().Sql;

                Assert.Contains("ORDER BY", sql);
            }
        }
    }
}
