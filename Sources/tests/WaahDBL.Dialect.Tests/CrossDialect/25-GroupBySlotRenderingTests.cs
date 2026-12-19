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
    /// V37「分组族插槽式 + 投影裸列 ∈ GROUP BY」的跨方言对照。
    /// <para>
    /// 与 14 号文件的差别：14 号测的是 <c>GROUP BY / HAVING</c> 的渲染，本文件测的是
    /// <b>V37 换容器之后的形态</b> —— 键按数组给、单列也写数组，以及两条新门禁
    /// （分组键形态、投影裸列 ∈ GROUP BY）在五方言下必须<b>一致</b>抛。
    /// 差异只允许出现在标识符引用符与参数前缀上。
    /// </para>
    /// </summary>
    public class GroupBySlotRenderingTests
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

        [Theory]
        [InlineData("SqlServer",
            "SELECT [t].[lot_no] AS [LotNo], COUNT(*) AS [Cnt] FROM [dbo].[tiny] AS [t] GROUP BY [t].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"t\".\"lot_no\" AS \"LotNo\", COUNT(*) AS \"Cnt\" FROM \"dbo\".\"tiny\" AS \"t\" GROUP BY \"t\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT `t`.`lot_no` AS `LotNo`, COUNT(*) AS `Cnt` FROM `dbo`.`tiny` AS `t` GROUP BY `t`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT \"t\".\"lot_no\" AS \"LotNo\", COUNT(*) AS \"Cnt\" FROM \"dbo\".\"tiny\" \"t\" GROUP BY \"t\".\"lot_no\"")]
        [InlineData("Sqlite",
            "SELECT \"t\".\"lot_no\" AS \"LotNo\", COUNT(*) AS \"Cnt\" FROM \"dbo\".\"tiny\" AS \"t\" GROUP BY \"t\".\"lot_no\"")]
        public void 数组形分组键_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = new WaahDBLContext(MakeOptions(dialectName)))
            {
                string sql = db.From<TinyProbe>("t")
                    .GroupBy(t => new object[] { t.LotNo })
                    .Select(t => new { t.LotNo, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 分组键不是数组字面量_五方言一致构建期抛(string dialectName)
        {
            using (WaahDBLContext db = new WaahDBLContext(MakeOptions(dialectName)))
            {
                object[] runtimeKeys = new object[0];

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<TinyProbe>("t").GroupBy(t => runtimeKeys).Select(t => new { t.LotNo });
                });

                Assert.Equal("分组键形态", ex.Feature);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 投影裸列不在分组键里_五方言一致构建期抛(string dialectName)
        {
            using (WaahDBLContext db = new WaahDBLContext(MakeOptions(dialectName)))
            {
                IGroupResult<TinyProbe> grouped = db.From<TinyProbe>("t")
                    .GroupBy(t => new object[] { t.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    grouped.Select(t => new { t.Id });
                });

                Assert.Equal("分组键与投影", ex.Feature);
            }
        }
    }
}
