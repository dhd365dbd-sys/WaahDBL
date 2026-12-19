using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SyntaxMatrix
{
    /// <summary>
    /// <b>语法组合矩阵（聚合 / 集合运算侧）</b>：分组结果再叠 CASE、GroupingSets 再叠 HAVING、
    /// 集合运算两侧各自带 CASE / IN 列表。
    /// <para>
    /// 这些组合的共同点：<b>每个语法件的正确性都体现在值上</b>（标签、被 HAVING 滤掉的行、
    /// 集合差的结果），行数或 SQL 文本相同并不能证明叠对了。
    /// 种子同前：订单 1(100,PAID) 2(200,NEW) 3(300,PAID) 4(400,PAID) 5(50,NEW) 6(25,NEW)。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class AggregationSetSyntaxMatrixTests
    {
        private static void WithOrders(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>GROUP BY + CASE 包住聚合</b>：标签由聚合值决定，而非行值。
        /// <para>
        /// 各状态合计：NEW 275、PAID 800；以 500 为界 ⇒ <c>NEW:SMALL</c>、<c>PAID:BIG</c>。
        /// 若 CASE 被错误地按行值求值，标签会因行而异、分组后结果不确定，断言会红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组_叠Case标签_按聚合值判定(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { o.Status })
                    .Select(o => new
                    {
                        o.Status,
                        Label = Sql.CaseWhen(Sql.Sum(o.Amount) > 500m, "BIG").Else("SMALL").End(),
                        T = Sql.Sum(o.Amount)
                    })
                    .OrderBy(o => new object[] { o.Status })
                    .ToList();

                Assert.Equal("NEW:SMALL:275,PAID:BIG:800", string.Join(",",
                    rows.Select(r => r.Status + ":" + r.Label + ":" + r.T.ToString("0"))));
            });
        }

        /// <summary>
        /// <b>GROUPING SETS 与 HAVING 同句</b>：HAVING 对小计/总计行同样生效。
        /// <para>
        /// 分组集 <c>((status), ())</c> ⇒ NEW 275、PAID 800、总计 1075。
        /// <c>HAVING SUM(amount) &gt; 300</c> ⇒ PAID 与总计；总计行的状态列为 NULL。
        /// 不支持分组集的方言走构建期否决分支。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void GroupingSets_叠Having_总计行参与过滤(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsGroupingSets)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<ShopOrder>("o")
                            .GroupBy(o => new object[] { Sql.GroupingSet(o.Status), Sql.GroupingSet() })
                            .Select(o => new { T = Sql.Sum(o.Amount) })
                            .ToRendered());
                    return;
                }

                var rows = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { Sql.GroupingSet(o.Status), Sql.GroupingSet() })
                    .Having(o => Sql.Sum(o.Amount) > 300m)
                    .Select(o => new { o.Status, T = Sql.Sum(o.Amount) })
                    .OrderBy(o => new object[] { o.T })
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.Equal("PAID", rows[0].Status);
                Assert.Equal(800m, rows[0].T);
                Assert.Null(rows[1].Status);
                Assert.Equal(1075m, rows[1].T);
            });
        }

        /// <summary>
        /// <b>UNION 两侧各自带 CASE</b>：去重按整行比较，标签参与相等性。
        /// <para>
        /// PAID 侧：1→LOW、3/4→HIGH；NEW 侧：2→HIGH（200 含边界）、5/6→LOW。
        /// UNION 后 6 行（id 本来就不同，去重不改行数），按 id 升序逐行核对标签。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合_Union叠Case_整行去重(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                IProjection<MatrixOrderRow> paid = db.From<ShopOrder>("p")
                    .Where(p => p.Status == "PAID")
                    .Select(p => new MatrixOrderRow
                    {
                        Id = p.Id,
                        CustomerId = p.CustomerId,
                        OrderNo = p.OrderNo,
                        Amount = p.Amount,
                        Status = Sql.CaseWhen(p.Amount >= 300m, "HIGH").Else("LOW").End()
                    });

                IProjection<MatrixOrderRow> fresh = db.From<ShopOrder>("n")
                    .Where(n => n.Status == "NEW")
                    .Select(n => new MatrixOrderRow
                    {
                        Id = n.Id,
                        CustomerId = n.CustomerId,
                        OrderNo = n.OrderNo,
                        Amount = n.Amount,
                        Status = Sql.CaseWhen(n.Amount >= 200m, "HIGH").Else("LOW").End()
                    });

                List<MatrixOrderRow> rows = paid.Union(fresh)
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal("1:LOW,2:HIGH,3:HIGH,4:HIGH,5:LOW,6:LOW", string.Join(",",
                    rows.Select(r => r.Id + ":" + r.Status)));
            });
        }

        /// <summary>
        /// <b>EXCEPT 左侧带 IN 列表</b>：从「PAID 或 NEW 的订单」里减掉「金额 ≥ 200 的订单」。
        /// <para>
        /// 全集 1..6，减去 2(200)、3(300)、4(400) ⇒ 1、5、6。集合差按行比较，
        /// 只用 id 投影时等价于 NOT IN —— 但走的是集合运算的翻译路径。
        /// 方言不支持 EXCEPT 时按能力位跳过（与 <c>01</c> 文件同型）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合_Except叠In列表(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                string[] wanted = new string[] { "PAID", "NEW" };

                IProjection<MatrixIdRow> all = db.From<ShopOrder>("o")
                    .Where(o => wanted.Contains(o.Status))
                    .Select(o => new MatrixIdRow { Id = o.Id });

                IProjection<MatrixIdRow> big = db.From<ShopOrder>("b")
                    .Where(b => b.Amount >= 200m)
                    .Select(b => new MatrixIdRow { Id = b.Id });

                if (!db.Dialect.Capabilities.SupportsExcept)
                {
                    return;
                }

                List<int> rows = all.Except(big)
                    .OrderBy(x => new object[] { x.Id })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal("1,5,6", string.Join(",", rows));
            });
        }

        // ───────────────────── 分组结果做集合运算 ─────────────────────

        /// <summary>
        /// <b>两侧各自 GROUP BY 后再 UNION</b>：报表里「按状态分组的客户小计」合并成一张表。
        /// <para>
        /// PAID 小计：客户 1 → 100、客户 2 → 700；NEW 小计：客户 1 → 200、3 → 50、99 → 25。
        /// UNION 后 5 行（同一客户因状态不同而各占一行，不是重复行）；
        /// 按 (客户, 小计) 升序核对值 —— 若 UNION 被错误地做成「先并后聚合」，
        /// 客户 1 会只剩一行 300，断言立刻红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合_分组小计的Union(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                IProjection<MatrixCustTotal> paid = db.From<ShopOrder>("p")
                    .Where(p => p.Status == "PAID")
                    .GroupBy(p => new object[] { p.CustomerId })
                    .Select(p => new MatrixCustTotal
                    {
                        CustomerId = p.CustomerId,
                        Total = Sql.Sum(p.Amount)
                    });

                IProjection<MatrixCustTotal> fresh = db.From<ShopOrder>("n")
                    .Where(n => n.Status == "NEW")
                    .GroupBy(n => new object[] { n.CustomerId })
                    .Select(n => new MatrixCustTotal
                    {
                        CustomerId = n.CustomerId,
                        Total = Sql.Sum(n.Amount)
                    });

                List<MatrixCustTotal> rows = paid.Union(fresh)
                    .OrderBy(x => new object[] { x.CustomerId, x.Total })
                    .ToList();

                Assert.Equal("1:100,1:200,2:700,3:50,99:25", string.Join(",",
                    rows.Select(r => r.CustomerId + ":" + r.Total.ToString("0"))));
            });
        }

        // ───────────────────── LEFT JOIN + 条件聚合 ─────────────────────

        /// <summary>
        /// <b>LEFT JOIN + CountIf / SumIf / Count 同句</b>：按客户「条件计数 + 条件求和 + 总行数」。
        /// <para>
        /// Alice 2 单里 1 单 PAID（100）；Bob 2 单全 PAID（700）；Carol 只有 NEW（0/0/1）；
        /// Dave 无订单（0/0/1 —— LEFT JOIN 的空行仍计 1 行）。
        /// 条件聚合的假分支必须是 <c>0</c> 而不是 NULL 泄漏：用 <c>Coalesce</c> 收口。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 左连接_条件聚合与总行数(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<Customer, ShopOrder>("c", "o")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .GroupBy((c, o) => new object[] { c.Id, c.Name })
                    .Select((c, o) => new
                    {
                        c.Name,
                        PaidCnt = Sql.CountIf(o.Status == "PAID"),
                        PaidSum = Sql.Func.Coalesce(Sql.SumIf(o.Amount, o.Status == "PAID"), 0m),
                        AllCnt = Sql.Count()
                    })
                    .OrderBy(r => new object[] { r.Name })
                    .ToList();

                Assert.Equal("Alice:1:100:2,Bob:2:700:2,Carol:0:0:1,Dave:0:0:1", string.Join(",",
                    rows.Select(r => r.Name + ":" + r.PaidCnt + ":"
                        + r.PaidSum.ToString("0") + ":" + r.AllCnt)));
            });
        }
    }
}
