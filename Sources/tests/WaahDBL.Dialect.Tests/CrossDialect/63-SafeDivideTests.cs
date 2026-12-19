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
    /// 除零（A9 / O4，D203）：<c>Sql.Func.SafeDivide</c> 与「除数为常量 0」的构建期否决。
    /// <para>
    /// 真库取证（2026-11-09）确认五家分裂：SQL Server 抛 <c>Divide by zero</c>、
    /// PostgreSQL 抛 <c>22012</c>、Oracle 抛 <c>ORA-01476</c>，而 <b>MySQL / SQLite 返回 NULL</b>。
    /// 后者的 NULL 落到非空成员上时报的是「NULL 装不进 decimal」，指不到根因。
    /// </para>
    /// <para>
    /// 两条对策分别锚在这里：<c>a / NULLIF(b, 0)</c> 在五家**都返回 NULL**（统一形态），
    /// 以及「除数就是 0 字面量」这种确定性错误在构建期直接拦下。
    /// </para>
    /// </summary>
    public class SafeDivideTests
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

        // ───────────────────── SafeDivide：五家都渲染成 NULLIF ─────────────────────

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void SafeDivide_渲染成除法加NULLIF(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, x.Seq) })
                    .ToRendered().Sql;
            });

            Assert.Contains("NULLIF(", sql);

            // 除数被 NULLIF 包住：`qty / NULLIF(Seq, @p0)` —— 不能出现裸的 `qty / Seq`。
            Assert.Contains("/ NULLIF(", sql);
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void SafeDivide带兜底_渲染成COALESCE(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, x.Seq, -1m) })
                    .ToRendered().Sql;
            });

            Assert.Contains("COALESCE(", sql);
            Assert.Contains("NULLIF(", sql);
        }

        [Fact]
        public void SafeDivide_整数整除仍按D186截断()
        {
            // MySQL / Oracle 的 `/` 是精确除，int/int 必须包 TRUNC / TRUNCATE。
            string mysql = Render("MySql", delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .Select(x => new { V = Sql.Func.SafeDivide(x.Seq, x.Seq) })
                    .ToRendered().Sql;
            });

            Assert.Contains("TRUNCATE(", mysql);

            string oracle = Render("Oracle", delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .Select(x => new { V = Sql.Func.SafeDivide(x.Seq, x.Seq) })
                    .ToRendered().Sql;
            });

            Assert.Contains("TRUNC(", oracle);

            string sqlServer = Render("SqlServer", delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .Select(x => new { V = Sql.Func.SafeDivide(x.Seq, x.Seq) })
                    .ToRendered().Sql;
            });

            Assert.DoesNotContain("TRUNC", sqlServer);   // SS 的 int/int 本来就截断
        }

        // ─────────────── 常量 0 除数：确定性错误，构建期否决 ───────────────

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 除数为字面量0_构建期否决(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>().Select(x => new { V = x.Qty / 0m }).ToRendered();
                });

                Assert.Contains("除数是 0", ex.Message);
                Assert.Contains("SafeDivide", ex.Message);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 除数为闭包变量0_同样否决(string dialectName)
        {
            decimal zero = 0m;

            using (WaahDBLContext db = Ctx(dialectName))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>().Select(x => new { V = x.Qty / zero }).ToRendered();
                });
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 除数为列_不拦(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                // 列的值要到执行期才知道 —— 这里不能预设，只能放行（要安全请用 SafeDivide）。
                string sql = db.From<PpLotDetail>().Select(x => new { V = x.Qty / x.Seq }).ToRendered().Sql;
                Assert.Contains("/", sql);
            }
        }

        [Fact]
        public void 除数为非零常量_不拦()
        {
            using (WaahDBLContext db = Ctx("SqlServer"))
            {
                decimal divisor = 2m;
                db.From<PpLotDetail>().Select(x => new { V = x.Qty / divisor }).ToRendered();
            }
        }
    }
}
