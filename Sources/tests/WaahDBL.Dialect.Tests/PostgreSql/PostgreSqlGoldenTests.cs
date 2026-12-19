using WaahDBL.Providers.PostgreSql;
using Xunit;

namespace WaahDBL.Dialect.Tests.PostgreSql
{
    /// <summary>
    /// PostgreSQL SQL 生成金样：builder 链 → <c>ToRendered()</c> → 逐字符断言。
    /// <para>
    /// 本库特征：ANSI 双引号标识符（大小写敏感）、<c>@</c> 参数前缀、
    /// <c>LIMIT … OFFSET</c> 分页。
    /// </para>
    /// </summary>
    public class PostgreSqlGoldenTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            return new WaahDBLContext(options);
        }

        // ───────────────────────── 基础查询 ─────────────────────────

        [Fact]
        public void 全表查询_无别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\"",
                    db.From<TinyProbe>().ToRendered().Sql);
            }
        }

        [Fact]
        public void 全表查询_带别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"t\".\"Id\", \"t\".\"lot_no\" FROM \"dbo\".\"tiny\" AS \"t\"",
                    db.From<TinyProbe>("t").ToRendered().Sql);
            }
        }

        [Fact]
        public void 单条件_常量参数化()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<TinyProbe>().Where(x => x.LotNo == "L001").ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" = @p0",
                    sql);
                Assert.DoesNotContain("L001", sql);
            }
        }

        [Fact]
        public void 多条件_参数编号连续()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\""
                    + " WHERE \"lot_no\" = @p0 AND \"Id\" > @p1",
                    db.From<TinyProbe>()
                        .Where(x => x.LotNo == "L001")
                        .Where(x => x.Id > 5)
                        .ToRendered().Sql);
            }
        }

        [Fact]
        public void 空值判断_渲染为IS_NULL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" IS NULL",
                    db.From<TinyProbe>().Where(x => x.LotNo == null).ToRendered().Sql);
            }
        }

        [Fact]
        public void 排序_单列升序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\"",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).ToRendered().Sql);
            }
        }

        [Fact]
        public void 排序_降序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" DESC",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id.Desc() }).ToRendered().Sql);
            }
        }

        // ───────────────────────── 分页（本库特有形态）─────────────────────────

        [Fact]
        public void 取前N行_走LIMIT()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" LIMIT 5",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).Take(5).ToRendered().Sql);
            }
        }

        [Fact]
        public void 跳行取行_走LIMIT_OFFSET()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" LIMIT 10 OFFSET 20",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).Skip(20).Take(10).ToRendered().Sql);
            }
        }

        // ───────────────────────── 投影 ─────────────────────────

        [Fact]
        public void 投影两列_带别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"Sn\" FROM \"dbo\".\"tiny\"",
                    db.From<TinyProbe>().Select(x => new { x.Id, Sn = x.LotNo }).ToRendered().Sql);
            }
        }

        [Fact]
        public void 投影_标量函数列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT (date_trunc('month', \"created_at\") + INTERVAL '1 month' - INTERVAL '1 day') AS \"MonthEnd\""
                    + " FROM \"dbo\".\"f\"",
                    db.From<FuncProbe>().Select(x => new { MonthEnd = Sql.Func.EoMonth(x.CreatedAt) }).ToRendered().Sql);
            }
        }

        // ───────────────────────── 标识符引用 ─────────────────────────

        [Fact]
        public void 标识符含双引号_翻倍转义()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ B19：`db.From<T>(别名)` 现在校验「必须是单个标识符」，含引号的别名进不来了。
                //   转义本来就是 QuoteIdentifier 的契约，直接测它 —— 断言点不变，只是不再借
                //   别名入口（那本来也不是这个测试要证明的东西）。
                Assert.Equal("\"we\"\"ird\"", db.Dialect.QuoteIdentifier("we\"ird"));
            }
        }
    }
}
