using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 条件聚合（D204）：<c>Sql.SumIf / CountIf / AvgIf / MinIf / MaxIf</c>。
    /// <para>
    /// 语义对应 SQL 标准的 <c>agg(x) FILTER (WHERE c)</c>，但本库<b>不输出 FILTER</b> ——
    /// 真库实测只有 PostgreSQL / SQLite 有这个语法，MySQL / SQL Server / Oracle 直接语法错；
    /// 而 <c>agg(CASE WHEN c THEN x END)</c> 在五家逐项等价（含空集语义）。
    /// 所以这里钉的是：<b>五方言产出形态完全同构</b>，且不含方言分叉。
    /// </para>
    /// </summary>
    public class ConditionalAggregateTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                case "Sqlite": return new SqliteDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static WaahDBLContext Ctx(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        private static string Render(string dialectName, Func<WaahDBLContext, string> body)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                return body(db);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 五种条件聚合_按CASE桥接_且不含FILTER(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        S = Sql.SumIf(x.Qty, x.Barcode == "A"),
                        C = Sql.CountIf(x.Barcode == "B"),
                        A = Sql.AvgIf(x.Qty, x.Seq > 0),
                        Mn = Sql.MinIf(x.Qty, x.Seq > 0),
                        Mx = Sql.MaxIf(x.Qty, x.Seq > 0),
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains("SUM(CASE WHEN", sql);
            Assert.Contains("COUNT(CASE WHEN", sql);
            Assert.Contains("AVG(CASE WHEN", sql);
            Assert.Contains("MIN(CASE WHEN", sql);
            Assert.Contains("MAX(CASE WHEN", sql);

            // COUNT(*) 的改写必须是 THEN 1（不是 THEN *）
            Assert.Contains("THEN 1 END", sql);

            // 绝不输出 FILTER —— 三家根本没有这个语法
            Assert.DoesNotContain("FILTER", sql);
        }

        [Fact]
        public void 条件聚合_CASE省略ELSE()
        {
            string sql = Render("SqlServer", delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, S = Sql.SumIf(x.Qty, x.Seq > 0) })
                    .ToRendered().Sql;
            });

            // 省略 ELSE 才是「不参与」：不满足的行贡献 NULL，聚合忽略 NULL。
            // 写成 ELSE 0 会让 COUNT 变成 COUNT(*)、AVG 把不合格行算成 0。
            Assert.Contains("END)", sql);
            Assert.DoesNotContain("ELSE", sql);
        }

        [Fact]
        public void 条件聚合与普通聚合可共存于同一投影()
        {
            string sql = Render("PostgreSql", delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        All = Sql.Sum(x.Qty),
                        OkOnly = Sql.SumIf(x.Qty, x.Seq > 0),
                    })
                    .ToRendered().Sql;
            });

            // 普通聚合不受影响（不带 CASE）
            Assert.Contains("SUM(", sql);
            Assert.Contains("SUM(CASE WHEN", sql);
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("Oracle")]
        public void 条件聚合不允许出现在WHERE里(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                // 聚合在 WHERE 里没有意义（SQL 也不允许），位置校验必须拦住。
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .Where(x => Sql.SumIf(x.Qty, x.Seq > 0) > 10m)
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void 条件聚合里嵌套聚合_构建期否决()
        {
            using (WaahDBLContext db = Ctx("SqlServer"))
            {
                // SQL 不允许无子查询的嵌套聚合：SUM(x) FILTER (WHERE x > AVG(x)) 本身就不合法。
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .GroupBy(x => new object[] { x.LotNo })
                        .Select(x => new { x.LotNo, V = Sql.SumIf(x.Qty, x.Qty > Sql.Avg(x.Qty)) })
                        .ToRendered();
                });
            }
        }
    }
}
