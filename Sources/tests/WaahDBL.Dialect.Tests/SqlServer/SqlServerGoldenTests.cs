using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.SqlServer
{
    /// <summary>
    /// SQL Server SQL 生成金样：builder 链 → <c>ToRendered()</c> → 逐字符断言。
    /// <para>
    /// 与 <c>CrossDialect\CrossDialectGoldenTests</c> 的分工：那里是"五库并排对照"，
    /// 这里是"SQL Server 自己的完整金样集"——同一组查询，本库一份完整记录。
    /// 好处是改动 SQL Server 方言后，只需看这一个文件就知道影响面。
    /// </para>
    /// <para>
    /// 本库特征：方括号标识符、<c>@</c> 参数前缀、<c>OFFSET…FETCH</c> 分页。
    /// </para>
    /// </summary>
    public class SqlServerGoldenTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();
            return new WaahDBLContext(options);
        }

        // ───────────────────────── 基础查询 ─────────────────────────

        [Fact]
        public void 全表查询_无别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT [Id], [lot_no] FROM [dbo].[tiny]",
                    db.From<TinyProbe>().ToRendered().Sql);
            }
        }

        [Fact]
        public void 全表查询_带别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT [t].[Id], [t].[lot_no] FROM [dbo].[tiny] AS [t]",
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
                    "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE [lot_no] = @p0",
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
                    "SELECT [Id], [lot_no] FROM [dbo].[tiny]"
                    + " WHERE [lot_no] = @p0 AND [Id] > @p1",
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
                    "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE [lot_no] IS NULL",
                    db.From<TinyProbe>().Where(x => x.LotNo == null).ToRendered().Sql);
            }
        }

        [Fact]
        public void 排序_单列升序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id]",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).ToRendered().Sql);
            }
        }

        [Fact]
        public void 排序_降序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id] DESC",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id.Desc() }).ToRendered().Sql);
            }
        }

        // ───────────────────────── 分页（本库特有形态）─────────────────────────

        [Fact]
        public void 取前N行_走前缀TOP()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ⭐ V85：只取 N 行且不带 Skip ⇒ 前缀式 SELECT TOP (n)，它不依附 ORDER BY。
                //   带 Skip 时才回到 OFFSET … FETCH（见下一条用例）。
                Assert.Equal(
                    "SELECT TOP (5) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id]",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).Take(5).ToRendered().Sql);
            }
        }

        /// <summary>
        /// <b>DISTINCT 与 TOP 的词序</b>：T-SQL 是
        /// <c>SELECT [ALL|DISTINCT] [TOP (n)] select_list</c> —— <c>DISTINCT</c> 在 <c>TOP</c> <b>之前</b>。
        /// <para>
        /// 写反（<c>SELECT TOP (5) DISTINCT …</c>）是语法错，而这种组合只在
        /// 「既去重又只取 N 行」时出现，普通用例照不到。真库侧已确认
        /// <c>SELECT DISTINCT TOP (2) …</c> 在 AdventureWorks 上可用。
        /// </para>
        /// </summary>
        [Fact]
        public void 去重加取前N行_词序为DISTINCT在TOP之前()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<TinyProbe>().Select(x => x.LotNo).Distinct().Take(3).ToRendered().Sql;

                Assert.Equal("SELECT DISTINCT TOP (3) [lot_no] FROM [dbo].[tiny]", sql);
            }
        }

        [Fact]
        public void 跳行取行_走OFFSET_FETCH()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id]"
                    + " OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY",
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
                    "SELECT [Id], [lot_no] AS [Sn] FROM [dbo].[tiny]",
                    db.From<TinyProbe>().Select(x => new { x.Id, Sn = x.LotNo }).ToRendered().Sql);
            }
        }

        [Fact]
        public void 投影_标量函数列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // Sql.Func.EoMonth 是已在 Core.Tests 中确认存在的 API（ColumnAliasOmitTests 用过）。
                Assert.Equal(
                    "SELECT EOMONTH([created_at]) AS [MonthEnd] FROM [dbo].[f]",
                    db.From<FuncProbe>().Select(x => new { MonthEnd = Sql.Func.EoMonth(x.CreatedAt) }).ToRendered().Sql);
            }
        }

        // ───────────────────────── 标识符引用 ─────────────────────────

        [Fact]
        public void 标识符含右方括号_翻倍转义()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 表别名含 ] 时必须翻倍，否则 SQL 结构被破坏。
                // ★ B19：别名入口校验「单个标识符」⇒ 直接测 QuoteIdentifier（转义是它的契约）。
                Assert.Equal("[we]]ird]", db.Dialect.QuoteIdentifier("we]ird"));
            }
        }
    }
}
