using System;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>CASE 双形态测试用的缺陷行实体（刻意带一个布尔列，用于守卫的阴性对照）。</summary>
    [Table("t_defect", Schema = "dbo")]
    public class DefectProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "sn", Length = 50)]
        public string Sn { get; set; }

        [Column(Name = "has_defect")]
        public bool HasDefect { get; set; }

        [Column(Name = "code", Length = 50)]
        public string Code { get; set; }
    }

    /// <summary>
    /// V39：<c>CASE</c> 双形态（简单式 / 搜索式）+ 两道混用守卫 + 条件位子查询守卫 + <c>Sql.Func.Like</c>。
    /// <para>
    /// 本文件覆盖「翻译器 / 节点 / 渲染」这一层（走 <see cref="TestQueryRenderer"/>，断言 SQL 字符串）；
    /// 五方言对照在 <c>Dialect.Tests/CrossDialect/27-CaseDualFormRenderingTests.cs</c>，
    /// 真库执行在 <c>Integration.Tests/SqliteSmokeTests.cs</c>。
    /// </para>
    /// </summary>
    public class CaseDualFormTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────────────── ① 简单式：操作数落在 CASE 与首个 WHEN 之间 ───────────────────────

        [Fact]
        public void 简单式_操作数落在CASE与首个WHEN之间()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        Level = Sql.Case(x.Status).When("OK", 3).When("NG", 2).Else(1).End()
                    })
                    .ToRendered().Sql;

                // 操作数紧跟在 CASE 后面，然后才是 WHEN —— 这正是简单式与搜索式的唯一形态差异。
                Assert.Contains(
                    "CASE \"o\".\"status\" WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS \"Level\"",
                    sql);
            }
        }

        [Fact]
        public void 简单式_无Else_渲染省略Else()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        Flag = Sql.Case(x.Status).When("OK", 1).End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE \"o\".\"status\" WHEN @p0 THEN @p1 END AS \"Flag\"", sql);
                Assert.DoesNotContain("ELSE", sql);
            }
        }

        [Fact]
        public void 简单式_用在Where比较里_渲染正确()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 简单式同样可作 WHERE 里的比较左值（与搜索式一致，定型后就是普通标量）。
                string sql = db.From<OrderProbe>("o")
                    .Where(x => Sql.Case(x.Status).When("OK", 1).End() == 1)
                    .ToRendered().Sql;

                Assert.Contains(
                    "WHERE CASE \"o\".\"status\" WHEN @p0 THEN @p1 END = @p2",
                    sql);
            }
        }

        // ─────────────────────── ② 搜索式：与退役入口同形 ───────────────────────

        [Fact]
        public void 搜索式_多分支带Else_无操作数()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        Level = Sql.CaseWhen(x.Qty > 100m, 3)
                            .When(x.Qty > 50m, 2)
                            .Else(1)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "CASE WHEN \"o\".\"qty\" > @p0 THEN @p1 WHEN \"o\".\"qty\" > @p2 THEN @p3 ELSE @p4 END AS \"Level\"",
                    sql);
            }
        }

        [Fact]
        public void 两形态对同一语义_渲染不同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var simple = db.From<OrderProbe>("o")
                    .Select(x => new { V = Sql.Case(x.Status).When("OK", 1).End() });
                var searched = db.From<OrderProbe>("o")
                    .Select(x => new { V = Sql.CaseWhen(x.Status == "OK", 1).End() });

                Assert.NotEqual(simple.ToRendered().Sql, searched.ToRendered().Sql);
                Assert.Contains("CASE \"o\".\"status\" WHEN", simple.ToRendered().Sql);
                Assert.Contains("CASE WHEN \"o\".\"status\"", searched.ToRendered().Sql);
            }
        }

        // ─────────────────────── ③ 混用守卫（V39 §2.3 手段②）───────────────────────

        [Fact]
        public void 混用守卫_条件混进简单式_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 编译期挡不住的两个漏网口之一：显式 (object) ⇒ T = object，bool 条件可装箱塞进 When。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Select(x => new
                        {
                            V = Sql.Case((object)x.Status).When(x.Status == "OK", 1).Else(0).End()
                        })
                        .ToRendered();
                });

                Assert.Equal("CASE", ex.Feature);
                Assert.Contains("搜索式", ex.Message);
            }
        }

        [Fact]
        public void 混用守卫_操作数本身是条件_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 另一个漏网口：操作数自己就是条件（T = bool），语义会被误读成搜索式。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Select(x => new
                        {
                            V = Sql.Case(x.Qty > 100m).When(true, 1).Else(0).End()
                        })
                        .ToRendered();
                });

                Assert.Equal("CASE", ex.Feature);
                Assert.Contains("操作数", ex.Message);
            }
        }

        [Fact]
        public void 简单式_布尔列作操作数_不被守卫误伤()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 阴性对照：布尔列是**值**不是条件，必须放行（否则守卫过宽会误伤合法用法）。
                bool yes = true;
                string sql = db.From<DefectProbe>("d")
                    .Select(x => new
                    {
                        Mark = Sql.Case(x.HasDefect).When(yes, "Y").Else("N").End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE \"d\".\"has_defect\" WHEN @p0 THEN @p1 ELSE @p2 END AS \"Mark\"", sql);
            }
        }

        // ─────────────────────── ④ THEN / ELSE 值位的标量子查询（V39 §3）───────────────────────

        [Fact]
        public void 值位子查询_嵌在THEN位_可翻译()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        Latest = Sql.CaseWhen(
                                x.Qty > 100m,
                                db.From<RefundProbe>("r")
                                    .Where(r => r.Amount > 5m)
                                    .Select(r => r.Amount)
                                    .OrderBy<RefundProbe>(r => new object[] { r.Amount.Desc() })
                                    .Take(1))
                            .Else(0m)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE WHEN \"o\".\"qty\" > @p0 THEN (SELECT", sql);
                Assert.Contains("\"r\".\"amount\"", sql);
                Assert.Contains("LIMIT 1", sql);
                // 参数按出现顺序编号：@p0 = 外层条件、@p1 = 子查询条件、@p2 = ELSE 值。
                Assert.Contains("ELSE @p2 END AS \"Latest\"", sql);
            }
        }

        // ──────────────── ④' 条件位子查询（V40：整条放行 —— 五方言本就合法）────────────────

        // V40 反转说明：V39 曾用「条件位子树出现任何子查询即抛」的守卫拦住这里，依据写作
        // 「Oracle 红线」。V39a 调研证伪 —— 该依据实出自 Oracle **TimesTen**（同域名、另一款产品）；
        // Oracle Database 的 Conditions 章把 exists_condition 列为 condition 的一等形态，
        // SQL Server 官方 CASE 文档的 Examples E 本身就是 `CASE WHEN EXISTS (…)`。
        // 摘守卫探针（.probe/probe_case_exists/out_guard_off.txt）实测：以下四种形态五方言全部渲染合法 SQL。
        // 唯一真正不可移植的「裸标量子查询直接当条件」在 C# 里构造不出来（CaseWhen 首参是 bool），
        // 门槛已由编译期 CS1503 承担。

        [Fact]
        public void 条件位子查询_Any_渲染为EXISTS()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        V = Sql.CaseWhen(
                                db.From<RefundProbe>("r").Where(r => r.OrderId == x.Id).Any(),
                                "有退款")
                            .Else("无退款")
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE WHEN EXISTS (SELECT 1 FROM", sql);
                // ★ 相关子查询必须引用外层**表别名** o，而不是 lambda 形参名 x（P40 别名修复的回归点）。
                Assert.Contains("\"r\".\"order_id\" = \"o\".\"Id\"", sql);
                Assert.Contains("THEN @p0 ELSE @p1 END AS \"V\"", sql);
                Assert.DoesNotContain("\"x\".", sql);
            }
        }

        [Fact]
        public void 条件位子查询_取反Any_渲染为NOT_EXISTS()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        V = Sql.CaseWhen(
                                !db.From<RefundProbe>("r").Where(r => r.OrderId == x.Id).Any(),
                                "无退款")
                            .Else("有退款")
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE WHEN NOT EXISTS (SELECT 1 FROM", sql);
                Assert.Contains("\"r\".\"order_id\" = \"o\".\"Id\"", sql);
            }
        }

        [Fact]
        public void 条件位子查询_列In子查询_渲染为IN()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        V = Sql.CaseWhen(
                                x.Id.In(db.From<RefundProbe>("r").Where(r => r.Amount > 5m).Select(r => r.OrderId)),
                                "命中")
                            .Else("未命中")
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE WHEN \"o\".\"Id\" IN (SELECT", sql);
            }
        }

        [Fact]
        public void 条件位子查询_Count大于零_渲染为标量子查询比较()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        V = Sql.CaseWhen(
                                db.From<RefundProbe>("r").Where(r => r.OrderId == x.Id).Count() > 0,
                                1)
                            .Else(0)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE WHEN (SELECT COUNT(*)", sql);
                Assert.Contains("\"r\".\"order_id\" = \"o\".\"Id\"", sql);
            }
        }

        // ─────────────────────── ⑤ Sql.Func.Like：裸 LIKE（V39 §4）───────────────────────

        [Fact]
        public void 裸LIKE_模式原样参数化_不转义不加ESCAPE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string pattern = "%A_C%";
                RenderedSql rendered = db.From<OrderProbe>("o")
                    .Where(x => Sql.Func.Like(x.LotNo, pattern))
                    .ToRendered();

                Assert.Contains("\"o\".\"lot_no\" LIKE @p0", rendered.Sql);
                Assert.DoesNotContain("ESCAPE", rendered.Sql);
                Assert.Equal("%A_C%", rendered.Parameters[0].Value as string);
            }
        }

        [Fact]
        public void Contains_与裸LIKE分工_转义并补ESCAPE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string pattern = "%A_C%";
                RenderedSql rendered = db.From<OrderProbe>("o")
                    .Where(x => x.LotNo.Contains(pattern))
                    .ToRendered();

                // 同一 pattern：Contains 走转义路径（% _ 前置 \ 并补 ESCAPE 子句），裸 LIKE 不转义。
                Assert.Contains("ESCAPE", rendered.Sql);
                Assert.Equal("%\\%A\\_C\\%%", rendered.Parameters[0].Value as string);
            }
        }
    }
}
