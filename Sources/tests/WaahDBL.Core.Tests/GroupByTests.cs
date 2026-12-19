using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// GROUP BY / HAVING 渲染与校验测试（V19 §3）。
    /// <para>
    /// 覆盖：单表分组（标量 key / 匿名对象多列 key）、HAVING 三态（有 / 无 / HavingIf false 不追加）、
    /// 嵌套 <c>COUNT(CASE …)</c>、聚合参与 ORDER BY、校验抛异常（WHERE 聚合 / HAVING 窗口函数 /
    /// 聚合嵌套聚合）、以及 window-wrapping-aggregate 豁免（<c>Sql.Window.Sum(Sql.Count())</c> 合法）。
    /// </para>
    /// </summary>
    public class GroupByTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ───────── ① 单表分组 ─────────

        [Fact]
        public void GroupBy_标量key_渲染GROUP_BY()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        Total = Sql.Sum(x.Qty)
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"lot_no\" AS \"LotNo\", SUM(\"o\".\"qty\") AS \"Total\""
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " GROUP BY \"o\".\"lot_no\"",
                    sql);
            }
        }

        [Fact]
        public void GroupBy_匿名对象多列key_渲染多个GROUP_BY列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo, x.Status })
                    .Select(x => new
                    {
                        x.LotNo,
                        x.Status,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"lot_no\" AS \"LotNo\", \"o\".\"status\" AS \"Status\", COUNT(*) AS \"Cnt\""
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " GROUP BY \"o\".\"lot_no\", \"o\".\"status\"",
                    sql);
            }
        }

        [Fact]
        public void GroupBy_多聚合函数_渲染多条聚合()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.Status })
                    .Select(x => new
                    {
                        x.Status,
                        Cnt = Sql.Count(),
                        SumQty = Sql.Sum(x.Qty),
                        AvgQty = Sql.Avg(x.Qty),
                        MinQty = Sql.Min(x.Qty),
                        MaxQty = Sql.Max(x.Qty)
                    })
                    .ToRendered().Sql;

                Assert.Contains("COUNT(*) AS \"Cnt\"", sql);
                Assert.Contains("SUM(\"o\".\"qty\") AS \"SumQty\"", sql);
                Assert.Contains("AVG(\"o\".\"qty\") AS \"AvgQty\"", sql);
                Assert.Contains("MIN(\"o\".\"qty\") AS \"MinQty\"", sql);
                Assert.Contains("MAX(\"o\".\"qty\") AS \"MaxQty\"", sql);
                Assert.Contains("GROUP BY \"o\".\"status\"", sql);
            }
        }

        [Fact]
        public void GroupBy_CountDistinct_渲染COUNT_DISTINCT()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        DistinctStatus = Sql.CountDistinct(x.Status)
                    })
                    .ToRendered().Sql;

                Assert.Contains("COUNT(DISTINCT \"o\".\"status\") AS \"DistinctStatus\"", sql);
                Assert.Contains("GROUP BY \"o\".\"lot_no\"", sql);
            }
        }

        // ───────── ② HAVING 三态 ─────────

        [Fact]
        public void Having_有聚合条件_渲染HAVING()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => Sql.Count() > 1)
                    .Select(x => new
                    {
                        x.LotNo,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"lot_no\" AS \"LotNo\", COUNT(*) AS \"Cnt\""
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " GROUP BY \"o\".\"lot_no\""
                    + " HAVING COUNT(*) > @p0",
                    sql);
            }
        }

        [Fact]
        public void Having_多次调用_按AND叠加()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => Sql.Count() > 1)
                    .Having(x => Sql.Sum(x.Qty) > 100m)
                    .Select(x => new
                    {
                        x.LotNo,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("HAVING COUNT(*) > @p0 AND SUM(\"o\".\"qty\") > @p1", sql);
            }
        }

        [Fact]
        public void HavingIf_条件为false_不追加()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .HavingIf(false, x => Sql.Count() > 1)
                    .Select(x => new
                    {
                        x.LotNo,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.DoesNotContain("HAVING", sql);
            }
        }

        [Fact]
        public void HavingIf_条件为true_正常追加()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .HavingIf(true, x => Sql.Count() > 1)
                    .Select(x => new
                    {
                        x.LotNo,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("HAVING COUNT(*) > @p0", sql);
            }
        }

        [Fact]
        public void Having_无Having_不渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.DoesNotContain("HAVING", sql);
            }
        }

        // ───────── ③ 嵌套 COUNT(CASE) ─────────

        [Fact]
        public void GroupBy_嵌套CountCase_渲染COUNT_CASE_WHEN()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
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
                    "COUNT(CASE WHEN \"o\".\"status\" = @p0 THEN @p1 END) AS \"OkCnt\"",
                    sql);
                Assert.Contains("GROUP BY \"o\".\"lot_no\"", sql);
            }
        }

        // ───────── ④ 聚合参与 ORDER BY ─────────

        [Fact]
        public void GroupBy_聚合参与OrderBy_渲染ORDER_BY聚合()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        Total = Sql.Sum(x.Qty)
                    })
                    .OrderBy<OrderProbe>(x => new object[] { Sql.Sum(x.Qty).Desc() })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY \"o\".\"lot_no\"", sql);
                Assert.Contains("ORDER BY SUM(\"o\".\"qty\") DESC", sql);
            }
        }

        // ───────── ⑤ 校验抛异常 ─────────

        [Fact]
        public void Where里写聚合_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Where(x => Sql.Count() > 1)
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void Having里写窗口函数_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SaleProbe>("s")
                        .GroupBy(x => new object[] { x.CustomerId })
                        .Having(x => Sql.Window.RowNumber(x.CustomerId, x.Amount) > 1)
                        .Select(x => new { x.CustomerId, Cnt = Sql.Count() })
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void Where里写窗口函数_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SaleProbe>("s")
                        .Where(x => Sql.Window.RowNumber(x.CustomerId, x.Amount) > 1)
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void 聚合嵌套聚合_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { x.LotNo })
                        .Select(x => new
                        {
                            x.LotNo,
                            Bad = Sql.Sum(Sql.Count())
                        })
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void 窗口函数包裹聚合_合法不抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // Sql.Window.Sum(Sql.Count()) 是 WindowNode 包 AggregateNode ——
                // 分组查询里取「总行数」的唯一正确写法，必须豁免。
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        Cnt = Sql.Count(),
                        Pct = Sql.Window.Sum(Sql.Count())
                    })
                    .ToRendered().Sql;

                Assert.Contains("COUNT(*) AS \"Cnt\"", sql);
                Assert.Contains("SUM(COUNT(*)) OVER () AS \"Pct\"", sql);
            }
        }

        // ───────── ⑥ 多表分组 ─────────

        [Fact]
        public void 两表Join分组_渲染GROUP_BY()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .GroupBy((o, c) => new object[] { c.Name })
                    .Select((o, c) => new
                    {
                        c.Name,
                        Cnt = Sql.Count(),
                        Total = Sql.Sum(o.Qty)
                    })
                    .ToRendered().Sql;

                Assert.Contains("INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\"", sql);
                Assert.Contains("COUNT(*) AS \"Cnt\"", sql);
                Assert.Contains("SUM(\"o\".\"qty\") AS \"Total\"", sql);
                Assert.Contains("GROUP BY \"c\".\"name\"", sql);
            }
        }

        [Fact]
        public void 两表Join分组_多列key_渲染多个GROUP_BY列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .GroupBy((o, c) => new object[] { c.Name, o.Status })
                    .Select((o, c) => new
                    {
                        c.Name,
                        o.Status,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY \"c\".\"name\", \"o\".\"status\"", sql);
                Assert.Contains("COUNT(*) AS \"Cnt\"", sql);
            }
        }

        [Fact]
        public void 两表Join分组_Having_渲染HAVING()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .GroupBy((o, c) => new object[] { c.Name })
                    .Having((o, c) => Sql.Sum(o.Qty) > 100m)
                    .Select((o, c) => new
                    {
                        c.Name,
                        Total = Sql.Sum(o.Qty)
                    })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY \"c\".\"name\"", sql);
                Assert.Contains("HAVING SUM(\"o\".\"qty\") > @p0", sql);
            }
        }

        // ───────── ⑦ 单表无别名（裸列，主计划 §4.0）─────────
        // 单表 From<T>() 不传别名是「推荐」写法：FROM 不生成 AS 子句，
        // SELECT / GROUP BY / HAVING / ORDER BY 里的列引用一律裸列（不带表前缀）。

        [Fact]
        public void 无别名_标量GroupBy_渲染裸列GROUP_BY()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        Total = Sql.Sum(x.Qty)
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"lot_no\" AS \"LotNo\", SUM(\"qty\") AS \"Total\""
                    + " FROM \"dbo\".\"t_order\""
                    + " GROUP BY \"lot_no\"",
                    sql);
            }
        }

        [Fact]
        public void 无别名_匿名对象多列GroupBy_渲染裸列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { x.LotNo, x.Status })
                    .Select(x => new
                    {
                        x.LotNo,
                        x.Status,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"lot_no\" AS \"LotNo\", \"status\" AS \"Status\", COUNT(*) AS \"Cnt\""
                    + " FROM \"dbo\".\"t_order\""
                    + " GROUP BY \"lot_no\", \"status\"",
                    sql);
            }
        }

        [Fact]
        public void 无别名_Having_渲染裸列HAVING()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => Sql.Count() > 1)
                    .Select(x => new
                    {
                        x.LotNo,
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"lot_no\" AS \"LotNo\", COUNT(*) AS \"Cnt\""
                    + " FROM \"dbo\".\"t_order\""
                    + " GROUP BY \"lot_no\""
                    + " HAVING COUNT(*) > @p0",
                    sql);
            }
        }

        [Fact]
        public void 无别名_聚合参与OrderBy_渲染裸列ORDER_BY()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        Total = Sql.Sum(x.Qty)
                    })
                    .OrderBy<OrderProbe>(x => new object[] { Sql.Sum(x.Qty).Desc() })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"lot_no\" AS \"LotNo\", SUM(\"qty\") AS \"Total\""
                    + " FROM \"dbo\".\"t_order\""
                    + " GROUP BY \"lot_no\""
                    + " ORDER BY SUM(\"qty\") DESC",
                    sql);
            }
        }
    }
}
