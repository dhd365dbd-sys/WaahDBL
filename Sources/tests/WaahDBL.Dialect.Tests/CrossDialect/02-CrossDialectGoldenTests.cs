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
    /// 跨方言对照测试：**同一条 builder 链**在五方言下的输出并排断言。
    /// <para>
    /// 这是"一次编写、五库执行"这句承诺最直接的证据形态——
    /// 差异全部集中在标识符引用、参数前缀、分页模板三处，其余部分逐字符相同。
    /// 这正好验证 D38（数据驱动）的成立：差异被数据位吃掉了，渲染器里没有任何方言分支。
    /// </para>
    /// </summary>
    /// <remarks>
    /// 与 <c>SqliteCapabilityTests</c> 同属 <c>DialectRegistry</c> 集合。
    /// 两者都会 <c>Clear()</c> 进程级<b>全局注册表</b>，而 xUnit 默认<b>按类并行</b> ⇒
    /// 对方的 <c>Clear()</c> 会插进本类「注册 → 解析」的窗口，使 <c>TryResolve</c> 偶发返回
    /// <c>false</c>（P36 实测到一次假红）。放进同一集合即被串行化，根治。
    /// </remarks>
    [Collection("DialectRegistry")]
    public class CrossDialectGoldenTests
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
                    throw new System.ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        // ★ V46：返回类型放宽到 ITerminal —— 链可能收在 IFrom（无 Select）或 IProjection（有 Select），
        //   而 IFrom<T> : ITerminal<T> 且 IProjection<T> : ITerminal<T>，两者都能隐式转成它。
        private static string Render(string dialectName, System.Func<IFrom<TinyProbe>, ITerminal<TinyProbe>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<TinyProbe>()).ToRendered().Sql;
            }
        }

        [Theory]
        // 差异点：标识符引用符（[] / "" / ``）+ 参数前缀（@ / :）+ 只取 N 行的形态
        // （V85：SQL Server 的 take-only 是前缀 TOP (n)，其余四家是后缀 LIMIT / FETCH FIRST）
        [InlineData("SqlServer",
            "SELECT TOP (5) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE [lot_no] = @p0 ORDER BY [Id]")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" = @p0 ORDER BY \"Id\" LIMIT 5")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE `lot_no` = @p0 ORDER BY `Id` LIMIT 5")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" = :p0 ORDER BY \"Id\" FETCH FIRST 5 ROWS ONLY")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" = @p0 ORDER BY \"Id\" LIMIT 5")]
        public void 条件加排序加取前N行_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => x.LotNo == "L1")
                .Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id })
                .Take(5));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // 差异点：SQL Server / Oracle 用 OFFSET…FETCH，其余三家用 LIMIT…OFFSET
        [InlineData("SqlServer",
            "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id] OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" LIMIT 10 OFFSET 20")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id` LIMIT 10 OFFSET 20")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" LIMIT 10 OFFSET 20")]
        public void 分页跳行加取行_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id })
                .Skip(20)
                .Take(10));

            Assert.Equal(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "we]ird", "[we]]ird]")]
        [InlineData("PostgreSql", "we\"ird", "\"we\"\"ird\"")]
        [InlineData("MySql", "we`ird", "`we``ird`")]
        [InlineData("Oracle", "we\"ird", "\"we\"\"ird\"")]
        [InlineData("Sqlite", "we\"ird", "\"we\"\"ird\"")]
        public void 标识符内部含引用符时_按各家规则翻倍转义(string dialectName, string rawName, string expected)
        {
            // 标识符里含引用符时，各家都得靠"翻倍"转义。
            // 漏了这一步 = 注入面或语法错误，故逐方言钉死。
            Assert.Equal(expected, CreateDialect(dialectName).QuoteIdentifier(rawName));
        }

        [Theory]
        [InlineData("SqlServer", "@p0")]
        [InlineData("PostgreSql", "@p0")]
        [InlineData("MySql", "@p0")]
        [InlineData("Oracle", ":p0")]
        [InlineData("Sqlite", "@p0")]
        public void 参数前缀_五方言对照(string dialectName, string expected)
        {
            Assert.Equal(expected, CreateDialect(dialectName).ParameterPrefix + "p0");
        }

        [Fact]
        public void 所有方言注册后_可按名解析()
        {
            DialectRegistry.Clear();
            try
            {
                SqlServerDialect.Register();
                PostgreSqlDialect.Register();
                MySqlDialect.Register();
                OracleDialect.Register();
                SqliteDialect.Register();

                string[] names = { "SqlServer", "PostgreSql", "MySql", "Oracle", "Sqlite" };

                for (int i = 0; i < names.Length; i++)
                {
                    IDialect resolved;
                    Assert.True(DialectRegistry.TryResolve(names[i], out resolved));
                    Assert.Equal(names[i], resolved.Name);
                }
            }
            finally
            {
                DialectRegistry.Clear();
            }
        }
    }
}
