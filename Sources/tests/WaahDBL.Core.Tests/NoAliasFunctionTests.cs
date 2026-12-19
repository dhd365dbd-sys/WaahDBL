using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 单表无别名（<c>From&lt;T&gt;()</c> 不传别名，主计划 §4.0「推荐」写法）下，
    /// 函数参数里的列引用一律渲染为<b>裸列</b>（不带表前缀，FROM 也不生成 AS）。
    /// <para>
    /// 与 <see cref="GroupByTests"/> 第 ⑦ 节、<see cref="CoreQueryRenderingTests"/> 的函数用例互为补集：
    /// 本类专门锁定「函数 × 无别名」这条正交组合——别名只影响列引用是否带前缀，
    /// 与函数怎么包、包几层无关。
    /// </para>
    /// </summary>
    public class NoAliasFunctionTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ───────── ① 标量函数（Sql.Func.*）─────────

        [Fact]
        public void 无别名_标量函数_投影列裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => new
                    {
                        x.Id,
                        UpperLot = Sql.Func.Upper(x.LotNo),
                        LenLot = Sql.Func.Length(x.LotNo)
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", UPPER(\"lot_no\") AS \"UpperLot\", LENGTH(\"lot_no\") AS \"LenLot\""
                    + " FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 无别名_标量函数_Where条件裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(x => Sql.Func.Upper(x.LotNo) == "L001")
                    .ToRendered().Sql;

                Assert.Contains("WHERE UPPER(\"lot_no\") = @p0", sql);
            }
        }

        [Fact]
        public void 无别名_标量函数_GroupBy项裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { Sql.Func.Upper(x.LotNo) })
                    .Select(x => new
                    {
                        UpperLot = Sql.Func.Upper(x.LotNo),
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY UPPER(\"lot_no\")", sql);
                Assert.Contains("UPPER(\"lot_no\") AS \"UpperLot\"", sql);
            }
        }

        [Fact]
        public void 无别名_标量函数_Having条件裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => Sql.Func.Length(x.LotNo) > 3)
                    .Select(x => new
                    {
                        x.LotNo,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("HAVING LENGTH(\"lot_no\") > @p0", sql);
            }
        }

        [Fact]
        public void 无别名_标量函数_OrderBy项裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(x => new object[] { Sql.Func.Upper(x.LotNo) })
                    .ToRendered().Sql;

                Assert.Contains("ORDER BY UPPER(\"lot_no\")", sql);
            }
        }

        // ───────── ② 聚合函数（Sql.*）─────────

        [Fact]
        public void 无别名_多聚合函数_投影裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        AvgQty = Sql.Avg(x.Qty),
                        MinQty = Sql.Min(x.Qty),
                        MaxQty = Sql.Max(x.Qty)
                    })
                    .ToRendered().Sql;

                Assert.Contains("AVG(\"qty\") AS \"AvgQty\"", sql);
                Assert.Contains("MIN(\"qty\") AS \"MinQty\"", sql);
                Assert.Contains("MAX(\"qty\") AS \"MaxQty\"", sql);
                Assert.Contains("GROUP BY \"lot_no\"", sql);
            }
        }

        [Fact]
        public void 无别名_CountDistinct_投影裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        DistinctStatus = Sql.CountDistinct(x.Status)
                    })
                    .ToRendered().Sql;

                Assert.Contains("COUNT(DISTINCT \"status\") AS \"DistinctStatus\"", sql);
                Assert.Contains("GROUP BY \"lot_no\"", sql);
            }
        }

        [Fact]
        public void 无别名_嵌套CountCase_投影裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        OkCnt = Sql.Count(
                            Sql.CaseWhen(x.Status == "OK", 1)
                                .End())
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "COUNT(CASE WHEN \"status\" = @p0 THEN @p1 END) AS \"OkCnt\"",
                    sql);
                Assert.Contains("GROUP BY \"lot_no\"", sql);
            }
        }

        // ───────── ③ 窗口函数（Sql.Window.*）─────────

        [Fact]
        public void 无别名_窗口聚合_投影裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>()
                    .Select(x => new
                    {
                        x.Id,
                        Running = Sql.Window.Sum(x.Amount)
                    })
                    .ToRendered().Sql;

                Assert.Contains("SUM(\"amount\") OVER () AS \"Running\"", sql);
            }
        }

        [Fact]
        public void 无别名_窗口RowNumber_分区列裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>()
                    .Select(x => new
                    {
                        x.Id,
                        Rn = Sql.Window.RowNumber(x.CustomerId, x.Amount.Desc())
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "ROW_NUMBER() OVER (PARTITION BY \"customer_id\" ORDER BY \"amount\" DESC) AS \"Rn\"",
                    sql);
            }
        }
    }
}
