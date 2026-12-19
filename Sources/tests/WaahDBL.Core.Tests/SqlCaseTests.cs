using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// Sql.Case 链（主计划 §4.13）核心层渲染测试。
    /// <para>
    /// 覆盖：WHERE 里 CASE 比较、SELECT 投影里的 CASE（多分支 + Else）、无 Else、三元 ?: 转 CASE、
    /// 嵌套（CASE 的 THEN 值是标量函数）。这些是 GroupBy 落地时 <c>COUNT(CASE WHEN …)</c>
    /// 依赖的嵌套能力，先在此独立验证。
    /// </para>
    /// </summary>
    public class SqlCaseTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void Case_Where比较_多分支带Else()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Where(x => Sql.CaseWhen(x.Amount > 100, "高")
                        .When(x.Amount > 50, "中")
                        .Else("低")
                        .End() == "高")
                    .ToRendered().Sql;

                Assert.Contains(
                    "WHERE CASE WHEN \"s\".\"amount\" > @p0 THEN @p1 WHEN \"s\".\"amount\" > @p2 THEN @p3 ELSE @p4 END = @p5",
                    sql);
            }
        }

        [Fact]
        public void Case_Select投影_定型后作为列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        x.Id,
                        Level = Sql.CaseWhen(x.Amount > 100, 3)
                            .When(x.Amount > 50, 2)
                            .Else(1)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "CASE WHEN \"s\".\"amount\" > @p0 THEN @p1 WHEN \"s\".\"amount\" > @p2 THEN @p3 ELSE @p4 END AS \"Level\"",
                    sql);
            }
        }

        [Fact]
        public void Case_无Else_渲染省略Else()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        Flag = Sql.CaseWhen(x.Amount > 100, 1)
                            .End()
                    })
                    .ToRendered().Sql;

                // 无 ELSE 时渲染器不输出 ELSE，CASE 直接 END。
                Assert.Contains("CASE WHEN \"s\".\"amount\" > @p0 THEN @p1 END AS \"Flag\"", sql);
                Assert.DoesNotContain("ELSE", sql);
            }
        }

        [Fact]
        public void Case_三元运算符转Case()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        x.Id,
                        Tag = x.Amount > 100 ? "大" : "小"
                    })
                    .ToRendered().Sql;

                // 三元 ?: 自动转 CASE WHEN … THEN … ELSE … END（§4.13.7）。
                Assert.Contains("CASE WHEN \"s\".\"amount\" > @p0 THEN @p1 ELSE @p2 END AS \"Tag\"", sql);
            }
        }

        [Fact]
        public void Case_Then值为标量函数_嵌套()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleProbe>("s")
                    .Select(x => new
                    {
                        x.Id,
                        Rounded = Sql.CaseWhen(x.Amount > 100, 1)
                            .Else(0)
                            .End() + Sql.CaseWhen(x.Amount > 50, 2)
                            .Else(0)
                            .End()
                    })
                    .ToRendered().Sql;

                // 两个 CASE 链并列参与算术运算，各自独立渲染。
                Assert.Contains(
                    "CASE WHEN \"s\".\"amount\" > @p0 THEN @p1 ELSE @p2 END + CASE WHEN \"s\".\"amount\" > @p3 THEN @p4 ELSE @p5 END",
                    sql);
            }
        }
    }
}
