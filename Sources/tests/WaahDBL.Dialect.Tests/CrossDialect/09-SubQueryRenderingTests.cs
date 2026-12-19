using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>WithSubQuery 结果类型（投影类，无 [Table]，靠 WithSubQuery 填充成派生表）。</summary>
    public class SubQueryTotal
    {
        public string LotNo { get; set; }
        public decimal Total { get; set; }
    }

    /// <summary>
    /// WithSubQuery 跨方言金样（V21 §阶段一）。子查询作派生表是 ANSI SQL，五库形态一致，
    /// 差异只在标识符引用符（[] / "" / ``）—— 验证「派生表位借道 RenderTableSource 单点渲染」。
    /// </summary>
    public class SubQueryRenderingTests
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
            "SELECT [t].[Id], [lt].[Total] FROM [dbo].[tiny] AS [t], (SELECT [p].[lot_no] AS [LotNo], SUM([p].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [p] GROUP BY [p].[lot_no]) AS [lt] WHERE [t].[lot_no] = [lt].[LotNo]")]
        [InlineData("PostgreSql",
            "SELECT \"t\".\"Id\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" AS \"t\", (SELECT \"p\".\"lot_no\" AS \"LotNo\", SUM(\"p\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" GROUP BY \"p\".\"lot_no\") AS \"lt\" WHERE \"t\".\"lot_no\" = \"lt\".\"LotNo\"")]
        [InlineData("MySql",
            "SELECT `t`.`Id`, `lt`.`Total` FROM `dbo`.`tiny` AS `t`, (SELECT `p`.`lot_no` AS `LotNo`, SUM(`p`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `p` GROUP BY `p`.`lot_no`) AS `lt` WHERE `t`.`lot_no` = `lt`.`LotNo`")]
        [InlineData("Oracle",
            "SELECT \"t\".\"Id\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" \"t\", (SELECT \"p\".\"lot_no\" AS \"LotNo\", SUM(\"p\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" GROUP BY \"p\".\"lot_no\") \"lt\" WHERE \"t\".\"lot_no\" = \"lt\".\"LotNo\"")]
        [InlineData("Sqlite",
            "SELECT \"t\".\"Id\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" AS \"t\", (SELECT \"p\".\"lot_no\" AS \"LotNo\", SUM(\"p\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" GROUP BY \"p\".\"lot_no\") AS \"lt\" WHERE \"t\".\"lot_no\" = \"lt\".\"LotNo\"")]
        public void 逗号挂载_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<TinyProbe, SubQueryTotal>("t", "lt")
                    .WithSubQuery("lt", () => db.From<PpLotDetail>("p")
                        .GroupBy(p => new object[] { p.LotNo })
                        .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = Sql.Sum(p.Qty) }))
                    .Where((t, lt) => t.LotNo == lt.LotNo)
                    .Select((t, lt) => new { t.Id, lt.Total })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        [InlineData("SqlServer",
            "SELECT [t].[Id], [lt].[Total] FROM [dbo].[tiny] AS [t] LEFT JOIN (SELECT [p].[lot_no] AS [LotNo], SUM([p].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [p] GROUP BY [p].[lot_no]) AS [lt] ON [t].[lot_no] = [lt].[LotNo]")]
        [InlineData("PostgreSql",
            "SELECT \"t\".\"Id\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" AS \"t\" LEFT JOIN (SELECT \"p\".\"lot_no\" AS \"LotNo\", SUM(\"p\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" GROUP BY \"p\".\"lot_no\") AS \"lt\" ON \"t\".\"lot_no\" = \"lt\".\"LotNo\"")]
        [InlineData("MySql",
            "SELECT `t`.`Id`, `lt`.`Total` FROM `dbo`.`tiny` AS `t` LEFT JOIN (SELECT `p`.`lot_no` AS `LotNo`, SUM(`p`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `p` GROUP BY `p`.`lot_no`) AS `lt` ON `t`.`lot_no` = `lt`.`LotNo`")]
        [InlineData("Oracle",
            "SELECT \"t\".\"Id\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" \"t\" LEFT JOIN (SELECT \"p\".\"lot_no\" AS \"LotNo\", SUM(\"p\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" GROUP BY \"p\".\"lot_no\") \"lt\" ON \"t\".\"lot_no\" = \"lt\".\"LotNo\"")]
        [InlineData("Sqlite",
            "SELECT \"t\".\"Id\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" AS \"t\" LEFT JOIN (SELECT \"p\".\"lot_no\" AS \"LotNo\", SUM(\"p\".\"qty\") AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" GROUP BY \"p\".\"lot_no\") AS \"lt\" ON \"t\".\"lot_no\" = \"lt\".\"LotNo\"")]
        public void Join挂载_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<TinyProbe, SubQueryTotal>("t", "lt")
                    .WithSubQuery("lt", () => db.From<PpLotDetail>("p")
                        .GroupBy(p => new object[] { p.LotNo })
                        .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = Sql.Sum(p.Qty) }))
                    .LeftJoin<TinyProbe, SubQueryTotal>((t, lt) => t.LotNo == lt.LotNo)
                    .Select((t, lt) => new { t.Id, lt.Total })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }
    }
}
