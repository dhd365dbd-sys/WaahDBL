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
    /// V36 定版「数组形排序 + γ 闸门」的跨方言对照。
    /// <para>
    /// 23 号文件测的是 NULL 排位的写法差异；这里测的是<b>形态本身</b>：
    /// 一个数组 = 多个键（顺序即书写顺序）、连调即拼接，以及排序键必须落在结果集里。
    /// 三件事在五方言下必须完全一致（差异只允许出现在标识符引用符与分页模板上）。
    /// </para>
    /// </summary>
    public class OrderByArrayRenderingTests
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

        private static WaahDBLOptions MakeOptions(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return options;
        }

        private static string Render(string dialectName, Func<IFrom<TinyProbe>, ITerminal<TinyProbe>> build)
        {
            using (WaahDBLContext db = new WaahDBLContext(MakeOptions(dialectName)))
            {
                return build(db.From<TinyProbe>("t")).ToRendered().Sql;
            }
        }

        [Theory]
        // 差异点：只有标识符引用符。键的顺序与方向五家逐字符相同。
        [InlineData("SqlServer", "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [t].[Id], [t].[lot_no] DESC")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\", \"t\".\"lot_no\" DESC NULLS LAST")]
        [InlineData("MySql", "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `t`.`Id`, `t`.`lot_no` DESC")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"t\".\"Id\", \"t\".\"lot_no\" DESC NULLS LAST")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\", \"t\".\"lot_no\" DESC")]
        public void 一个数组两个键_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.Id, t.LotNo.Desc() }));

            Assert.Equal(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [t].[lot_no], [t].[Id]")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"lot_no\" NULLS FIRST, \"t\".\"Id\"")]
        [InlineData("MySql", "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `t`.`lot_no`, `t`.`Id`")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"t\".\"lot_no\" NULLS FIRST, \"t\".\"Id\"")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"lot_no\", \"t\".\"Id\"")]
        public void 连调两次OrderBy_拼成三个键_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.LotNo })
                .OrderBy<TinyProbe>(t => new object[] { t.Id }));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // ★ 键级幂等去重：同一 builder 重复调用 OrderBy 同一列，只保留一个键。
        //   否则 SQL Server 会报 "A column has been specified more than once in the order by list"，
        //   而 PG / MySQL / Oracle 容忍——同一段代码换库才炸。去重后五家输出逐字符一致。
        [InlineData("SqlServer", "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [t].[Id]")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\"")]
        [InlineData("MySql", "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `t`.`Id`")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"t\".\"Id\"")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\"")]
        public void 连调两次同一列_键级去重只留一个键_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.Id })
                .OrderBy<TinyProbe>(t => new object[] { t.Id }));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // ★ 同一数组字面量内重复元素同样去重（幂等：ORDER BY a, a ≡ ORDER BY a）。
        [InlineData("SqlServer", "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [t].[Id], [t].[lot_no]")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\", \"t\".\"lot_no\" NULLS FIRST")]
        [InlineData("MySql", "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `t`.`Id`, `t`.`lot_no`")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"t\".\"Id\", \"t\".\"lot_no\" NULLS FIRST")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\", \"t\".\"lot_no\"")]
        public void 数组内重复键_同样去重_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.Id, t.LotNo, t.Id }));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // ★ 方向不同不算重复：同一列 ASC 与 DESC 是语义不同的键，不去重。
        [InlineData("SqlServer", "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [t].[Id], [t].[Id] DESC")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\", \"t\".\"Id\" DESC")]
        [InlineData("MySql", "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `t`.`Id`, `t`.`Id` DESC")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"t\".\"Id\", \"t\".\"Id\" DESC")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\", \"t\".\"Id\" DESC")]
        public void 同列异向_不去重_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.Id })
                .OrderBy<TinyProbe>(t => new object[] { t.Id.Desc() }));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // 投影后排序：ORDER BY 引用结果列名（不带表限定）—— 五家都允许这种写法。
        // ⚠️ 别名与列名相同时投影不写 AS（P31 既有行为）⇒ `t.Id` 的输出列名就是 "Id"，
        //    `ORDER BY "Id"` 照样解析到它；改写名的列（lot_no → LotNo）则显式带 AS。
        [InlineData("SqlServer", "SELECT [t].[Id], [t].[lot_no] AS [LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [LotNo], [Id] DESC")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\", \"t\".\"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"LotNo\" NULLS FIRST, \"Id\" DESC")]
        [InlineData("MySql", "SELECT `t`.`Id`, `t`.`lot_no` AS `LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `LotNo`, `Id` DESC")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\", \"t\".\"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"LotNo\" NULLS FIRST, \"Id\" DESC")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\", \"t\".\"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"LotNo\", \"Id\" DESC")]
        public void 投影后排序_引用结果列别名_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = new WaahDBLContext(MakeOptions(dialectName)))
            {
                string sql = db.From<TinyProbe>("t")
                    .Select(t => new { t.Id, t.LotNo })
                    .OrderBy(r => new object[] { r.LotNo, r.Id.Desc() })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        // ★ V46：`排序键不在投影列表里_五方言一致构建期抛` 已删除 —— 它断言的是
        //   OrderKeyProjectionGuard（Feature「排序键与投影」），而该门禁援引的四条数据库错误
        //   全是 DISTINCT 专属（SQL Server 145 / Oracle ORA-01791 / PG 与 MySQL 3065），
        //   在「表链 OrderBy 退役、排序统一到投影链」之后判据过宽 ⇒ 已整体退役。
    }
}
