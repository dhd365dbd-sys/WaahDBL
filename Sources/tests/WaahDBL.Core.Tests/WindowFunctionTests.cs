using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>窗口函数测试实体：带分组列（客户）与金额列，覆盖 PARTITION BY / ORDER BY / frame。</summary>
    [Table("t_sale", Schema = "dbo")]
    public class SaleProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "customer_id")]
        public int CustomerId { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 6)]
        public decimal Amount { get; set; }

        [Column(Name = "created_at")]
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>
    /// 窗口函数渲染测试（主计划 §4.8）。用最小测试方言驱动 <c>ToRendered()</c>，
    /// 断言 15 个窗口函数 + OVER 子句（PARTITION BY / ORDER BY / ROWS frame）的 SQL 结构。
    /// <para>
    /// 约定：外层投影 lambda 参数用 <c>x</c>，窗口函数内部 lambda（partitionBy/orderBy/col）用 <c>w</c>——
    /// C# 不允许嵌套 lambda 用同名参数（CS0136），故两者必须不同名。
    /// </para>
    /// </summary>
    public class WindowFunctionTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ───────── ① 编号类 ─────────

        [Fact]
        public void RowNumber_分区加降序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        x.Id,
                        Rn = Sql.Window.RowNumber(
                                x.CustomerId,
                                x.Amount.Desc())
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"s\".\"Id\", ROW_NUMBER() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\" DESC) AS \"Rn\""
                    + " FROM \"dbo\".\"t_sale\" AS \"s\"",
                    sql);
            }
        }

        [Fact]
        public void Rank_只排序无分区()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        x.Id,
                        R = Sql.Window.Rank(null, x.Amount.Desc())
                    })
                    .ToRendered().Sql;

                Assert.Contains("RANK() OVER (ORDER BY \"s\".\"amount\" DESC) AS \"R\"", sql);
                Assert.DoesNotContain("PARTITION BY", sql);
            }
        }

        [Fact]
        public void DenseRank_分区加排序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Dr = Sql.Window.DenseRank(x.CustomerId, x.Amount)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "DENSE_RANK() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\")",
                    sql);
            }
        }

        [Fact]
        public void Ntile_带桶数()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Quart = Sql.Window.Ntile(4, x.CustomerId, x.Amount)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "NTILE(4) OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\")",
                    sql);
            }
        }

        // ───────── ② 聚合窗口类 ─────────

        [Fact]
        public void Sum_累计求和_frame到当前行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        CumSum = Sql.Window.Sum(
                                x.Amount,
                                x.CustomerId,
                                x.CreatedAt,
                                Sql.Frame.UnboundedPreceding.To(Sql.Frame.CurrentRow))
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "SUM(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)",
                    sql);
            }
        }

        [Fact]
        public void Avg_移动平均_前两行到当前()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Mov = Sql.Window.Avg(
                                x.Amount,
                                x.CustomerId,
                                x.CreatedAt,
                                Sql.Frame.Preceding(2).To(Sql.Frame.CurrentRow))
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "AVG(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" ROWS BETWEEN 2 PRECEDING AND CURRENT ROW)",
                    sql);
            }
        }

        [Fact]
        public void Sum_全局Over_无分区无排序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Total = Sql.Window.Sum(x.Amount)
                    })
                    .ToRendered().Sql;

                Assert.Contains("SUM(\"s\".\"amount\") OVER ()", sql);
            }
        }

        [Fact]
        public void Count_分组计数_无列参数()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        G = Sql.Window.Count(x.CustomerId, null)
                    })
                    .ToRendered().Sql;

                Assert.Contains("COUNT(*) OVER (PARTITION BY \"s\".\"customer_id\")", sql);
            }
        }

        [Fact]
        public void Min_分组最小值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        M = Sql.Window.Min(x.Amount, x.CustomerId, null)
                    })
                    .ToRendered().Sql;

                Assert.Contains("MIN(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\")", sql);
            }
        }

        [Fact]
        public void Max_分组最大值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        M = Sql.Window.Max(x.Amount, x.CustomerId, null)
                    })
                    .ToRendered().Sql;

                Assert.Contains("MAX(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\")", sql);
            }
        }

        // ───────── ③ 偏移类 ─────────

        [Fact]
        public void Lag_取上一行_带默认值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Prev = Sql.Window.Lag(
                                x.Amount, 1, 0m,
                                x.CustomerId,
                                x.CreatedAt)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "LAG(\"s\".\"amount\", @p0, @p1) OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\")",
                    sql);
            }
        }

        [Fact]
        public void Lead_取下一行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Next = Sql.Window.Lead(
                                x.Amount, 1, 0m,
                                x.CustomerId,
                                x.CreatedAt)
                    })
                    .ToRendered().Sql;

                Assert.Contains("LEAD(\"s\".\"amount\", @p0, @p1) OVER (", sql);
            }
        }

        [Fact]
        public void FirstValue_组内第一()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        First = Sql.Window.FirstValue(
                                x.Amount,
                                x.CustomerId,
                                x.CreatedAt)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "FIRST_VALUE(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\")",
                    sql);
            }
        }

        [Fact]
        public void LastValue_组内最后_全范围frame()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Last = Sql.Window.LastValue(
                                x.Amount,
                                x.CustomerId,
                                x.CreatedAt,
                                Sql.Frame.UnboundedPreceding.To(Sql.Frame.UnboundedFollowing))
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "LAST_VALUE(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING)",
                    sql);
            }
        }

        [Fact]
        public void NthValue_取组内第N个()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Second = Sql.Window.NthValue(
                                x.Amount, 2,
                                x.CustomerId,
                                x.CreatedAt)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "NTH_VALUE(\"s\".\"amount\", 2) OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\")",
                    sql);
            }
        }

        // ───────── ④ 分布类 ─────────

        [Fact]
        public void PercentRank_百分比排名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Pct = Sql.Window.PercentRank(x.CustomerId, x.Amount)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "PERCENT_RANK() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\")",
                    sql);
            }
        }

        [Fact]
        public void CumeDist_累积分布()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Cd = Sql.Window.CumeDist(x.CustomerId, x.Amount)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "CUME_DIST() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\")",
                    sql);
            }
        }

        // ───────── 窗口函数参与运算 ─────────

        [Fact]
        public void 窗口函数_参与算术运算()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Diff = x.Amount - Sql.Window.Lag(
                                x.Amount, 1, 0m,
                                x.CustomerId,
                                x.CreatedAt)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "\"s\".\"amount\" - LAG(\"s\".\"amount\", @p0, @p1) OVER (",
                    sql);
            }
        }

        // ───────── 多列分区 / 排序 ─────────

        [Fact]
        public void 多列分区_匿名类型()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Rn = Sql.Window.RowNumber(
                                new { x.CustomerId, x.Id },
                                x.Amount)
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "PARTITION BY \"s\".\"customer_id\", \"s\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 多列排序_匿名类型_混合方向()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Rn = Sql.Window.RowNumber(
                                x.CustomerId,
                                new { A = x.Amount.Desc(), B = x.CreatedAt })
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "ORDER BY \"s\".\"amount\" DESC, \"s\".\"created_at\"",
                    sql);
            }
        }
    }
}
