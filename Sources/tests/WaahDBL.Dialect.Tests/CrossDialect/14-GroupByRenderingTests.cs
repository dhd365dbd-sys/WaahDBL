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
    /// GROUP BY / HAVING 跨方言金样（V19 §3）。
    /// <para>
    /// GROUP BY / HAVING 是 ANSI SQL，五库形态一致，差异集中在标识符引用符（[] / "" / ``）与
    /// 参数前缀（@ / :）两处 —— 与窗口函数一样，验证 D38「差异被数据位吃掉、渲染器无方言分支」。
    /// </para>
    /// </summary>
    public class GroupByRenderingTests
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
                default: throw new System.ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        [Theory]
        [InlineData("SqlServer",
            "SELECT COUNT(*) AS [Cnt], SUM([o].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT COUNT(*) AS \"Cnt\", SUM(\"o\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT COUNT(*) AS `Cnt`, SUM(`o`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT COUNT(*) AS \"Cnt\", SUM(\"o\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("Sqlite",
            "SELECT COUNT(*) AS \"Cnt\", SUM(\"o\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        public void 分组聚合_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        Cnt = Sql.Count(),
                        Total = Sql.Sum(x.Qty)
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[lot_no] AS [LotNo], SUM([o].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no] HAVING SUM([o].[qty]) > @p0")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", SUM(\"o\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\" HAVING SUM(\"o\".\"qty\") > @p0")]
        [InlineData("MySql",
            "SELECT `o`.`lot_no` AS `LotNo`, SUM(`o`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no` HAVING SUM(`o`.`qty`) > @p0")]
        [InlineData("Oracle",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", SUM(\"o\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\" HAVING SUM(\"o\".\"qty\") > :p0")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", SUM(\"o\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\" HAVING SUM(\"o\".\"qty\") > @p0")]
        public void 分组加Having_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => Sql.Sum(x.Qty) > 100m)
                    .Select(x => new
                    {
                        x.LotNo,
                        Total = Sql.Sum(x.Qty)
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        [InlineData("SqlServer",
            "SELECT COUNT(CASE WHEN [o].[qty] > @p0 THEN @p1 END) AS [BigCnt] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT COUNT(CASE WHEN \"o\".\"qty\" > @p0 THEN @p1 END) AS \"BigCnt\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT COUNT(CASE WHEN `o`.`qty` > @p0 THEN @p1 END) AS `BigCnt` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT COUNT(CASE WHEN \"o\".\"qty\" > :p0 THEN :p1 END) AS \"BigCnt\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("Sqlite",
            "SELECT COUNT(CASE WHEN \"o\".\"qty\" > @p0 THEN @p1 END) AS \"BigCnt\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        public void 嵌套CountCase_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        BigCnt = Sql.Count(
                            Sql.CaseWhen(x.Qty > 100m, 1)
                                .End())
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }
    }
}
