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
    /// V38（P32-D）「分页糖 <c>Page</c>」与「动态条件 <c>WhereIf</c>」的五方言渲染对照，
    /// 外加 <b>分页语法门禁</b>（<c>PaginationOrderByGuard</c>）的方言差异。
    /// <para>
    /// 三块：
    /// <list type="number">
    /// <item><c>Page(2, n)</c> 走 skip+take —— 五家形态各不相同（<c>OFFSET…FETCH</c> vs <c>LIMIT…OFFSET</c>）；</item>
    /// <item><c>Page(1, n)</c> 退化成 take-only —— ★ 关键在 <b>PG/MySQL/SQLite/Oracle 不会多出 OFFSET 0</b>，
    /// SQL Server 出前缀式 <c>TOP (n)</c>（V85）；</item>
    /// <item>★ 门禁（V85 后按「能不能用 TOP」分档）：<b>只 Take 不 Skip</b> ⇒ SQL Server 出 <c>TOP</c>、放行；
    /// <b>带 Skip</b> ⇒ 只能 <c>OFFSET…FETCH</c>，缺 <c>ORDER BY</c> 仍构建期抛；其余四家本不要求 ⇒ 照常渲染。</item>
    /// </list>
    /// </para>
    /// </summary>
    public class PageRenderingTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer":
                    return new SqlServerDialect();
                case "PostgreSql":
                    return new PostgreSqlDialect();
                case "MySql":
                    return new MySqlDialect();
                case "Oracle":
                    return new OracleDialect();
                case "Sqlite":
                    return new SqliteDialect();
                default:
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        // ★ V46：返回类型放宽到 ITerminal（链可收在 IFrom 或 IProjection，两者都是 ITerminal）。
        private static string Render(string dialectName, Func<IFrom<TinyProbe>, ITerminal<TinyProbe>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<TinyProbe>()).ToRendered().Sql;
            }
        }

        [Theory]
        // 差异点：SQL Server / Oracle 用 OFFSET…FETCH，其余三家用 LIMIT…OFFSET
        [InlineData("SqlServer",
            "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id] OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" LIMIT 10 OFFSET 10")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id` LIMIT 10 OFFSET 10")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" LIMIT 10 OFFSET 10")]
        public void 分页第二页_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id })
                .Page(2, 10));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // ★ 第一页 = 纯 take-only：PG/MySQL/SQLite 出 LIMIT n、Oracle 出 FETCH FIRST n ROWS ONLY，
        //   都不会出现多余的 OFFSET 0（这正是「pageNumber == 1 不设 Skip」买到的东西）。
        // ★ V85：SQL Server 改出前缀式 TOP (n)（T-SQL 没有后缀式 TOP，且 TOP 不依附 ORDER BY）；
        //   这里是「带 ORDER BY」的形态，TOP 与 ORDER BY 同时出现，各在各的位置。
        [InlineData("SqlServer",
            "SELECT TOP (10) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id]")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" LIMIT 10")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id` LIMIT 10")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" FETCH FIRST 10 ROWS ONLY")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" LIMIT 10")]
        public void 分页第一页_退化成取前N行_四家不留多余OFFSET0(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id })
                .Page(1, 10));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // 动态条件为 false 时整条谓词不追加 ⇒ 与「完全不写 Where」逐字节相同（五家一致）。
        [InlineData("SqlServer", "SELECT [Id], [lot_no] FROM [dbo].[tiny]")]
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\"")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` FROM `dbo`.`tiny`")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\"")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\"")]
        public void 动态条件为false_与完全不写WHERE逐字节相同(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .WhereIf(false, x => x.LotNo == "L1"));

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// ★ V85：<b>只取 N 行、不带 Skip</b> 时 SQL Server 不再被门禁拦下 ——
        /// 它走前缀式 <c>SELECT TOP (n)</c>，而 <c>TOP</c> <b>不依附</b> <c>ORDER BY</c>
        /// （实测 <c>SELECT TOP (2) …</c> 无排序直接合法）。于是同一句 <c>.Take(5)</c>
        /// 在五家全部可渲染，接受面一致。
        /// <para>
        /// 这条用例在 V85 之前断言的是 <c>Assert.Throws&lt;NotSupportedException&gt;</c> ——
        /// 锁的是「语法限制」而非「语义正确性」，现在把限制本身消掉了。
        /// </para>
        /// </summary>
        [Fact]
        public void SQLServer只取N行_无ORDER_BY走前缀TOP()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<TinyProbe>().Select(x => x).Take(5).ToRendered().Sql;

                // TOP 落在 SELECT 之后、投影列表之前；不带 Skip 时尾部不再补 OFFSET…FETCH
                // （T-SQL 不允许 TOP 与 OFFSET/FETCH 共存于同一条 SELECT）。
                Assert.Equal("SELECT TOP (5) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny]", sql);
                Assert.DoesNotContain("OFFSET", sql);
            }
        }

        /// <summary>
        /// ★ V85：<b>带 Skip</b> 时门禁照旧 —— <c>TOP</c> 表达不了「跳过 N 行」，
        /// 只能回到 <c>OFFSET n ROWS FETCH NEXT m ROWS ONLY</c>，而它依附 <c>ORDER BY</c>。
        /// 所以「Skip + Take 无 OrderBy」在 SQL Server 上仍是构建期否决。
        /// </summary>
        [Fact]
        public void SQLServer跳过N行缺ORDER_BY_仍构建期抛()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<TinyProbe>().Select(x => x).Skip(10).Take(5).ToRendered();
                });

                Assert.Equal("分页", ex.Feature);
                Assert.Contains("ORDER BY", ex.Message);
            }
        }

        [Theory]
        // 阴性对照：其余四家本不要求 ORDER BY（那是逻辑稳定性问题，不是语法问题）⇒ 照常渲染。
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" LIMIT 5")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` LIMIT 5")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" FETCH FIRST 5 ROWS ONLY")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" LIMIT 5")]
        public void 其余四家分页缺ORDER_BY_照常渲染(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain.Select(x => x).Take(5));

            Assert.Equal(expected, sql);
        }
    }
}
