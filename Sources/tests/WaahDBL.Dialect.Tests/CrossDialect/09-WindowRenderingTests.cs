using System;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>窗口函数跨方言测试实体。</summary>
    [Table("t_sale", Schema = "dbo")]
    public class WinSale
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "customer_id")]
        public int CustomerId { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 6)]
        public decimal Amount { get; set; }

        [Column(Name = "created_at")]
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>
    /// 子查询数据源测试用投影类（<b>无 <c>[Table]</c></b> ⇒ 靠 <c>WithSubQuery</c> 填充成派生表）。
    /// <para>
    /// 属性集合与内层 <c>Select</c> 产出的列**逐个对齐**，用来逐字复现用户给的验收 SQL
    /// （<c>SELECT "s"."Id", "s"."customer_id" AS "CustomerId", "s"."amount" AS "Amount",
    /// ROW_NUMBER() … AS "Rn"</c>）。
    /// </para>
    /// </summary>
    public class WinSaleRank
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public decimal Amount { get; set; }
        public long Rn { get; set; }
    }

    /// <summary>
    /// 窗口函数跨方言金样（主计划 §4.8.2）：窗口函数是 ANSI SQL，五库语法一致，
    /// 差异仅集中在标识符引用符与参数前缀两处。
    /// </summary>
    public class WindowRenderingTests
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

        [Theory]
        [InlineData("SqlServer",
            "SELECT ROW_NUMBER() OVER (PARTITION BY [s].[customer_id] ORDER BY [s].[amount] DESC) AS [Rn] FROM [dbo].[t_sale] AS [s]")]
        [InlineData("PostgreSql",
            "SELECT ROW_NUMBER() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\" DESC) AS \"Rn\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        [InlineData("MySql",
            "SELECT ROW_NUMBER() OVER (PARTITION BY `s`.`customer_id` ORDER BY `s`.`amount` DESC) AS `Rn` FROM `dbo`.`t_sale` AS `s`")]
        [InlineData("Oracle",
            "SELECT ROW_NUMBER() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\" DESC) AS \"Rn\" FROM \"dbo\".\"t_sale\" \"s\"")]
        [InlineData("Sqlite",
            "SELECT ROW_NUMBER() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\" DESC) AS \"Rn\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        public void RowNumber_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<WinSale>("s")
                    .Select(x => new
                    {
                        Rn = Sql.Window.RowNumber(x.CustomerId, x.Amount.Desc())
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        [InlineData("SqlServer",
            "SELECT SUM([s].[amount]) OVER (PARTITION BY [s].[customer_id] ORDER BY [s].[created_at] ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS [Cum] FROM [dbo].[t_sale] AS [s]")]
        [InlineData("PostgreSql",
            "SELECT SUM(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS \"Cum\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        [InlineData("MySql",
            "SELECT SUM(`s`.`amount`) OVER (PARTITION BY `s`.`customer_id` ORDER BY `s`.`created_at` ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS `Cum` FROM `dbo`.`t_sale` AS `s`")]
        [InlineData("Oracle",
            "SELECT SUM(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS \"Cum\" FROM \"dbo\".\"t_sale\" \"s\"")]
        [InlineData("Sqlite",
            "SELECT SUM(\"s\".\"amount\") OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS \"Cum\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        public void 累计求和带frame_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<WinSale>("s")
                    .Select(x => new
                    {
                        Cum = Sql.Window.Sum(
                                x.Amount,
                                x.CustomerId,
                                x.CreatedAt,
                                Sql.Frame.UnboundedPreceding.To(Sql.Frame.CurrentRow))
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        [InlineData("SqlServer", "@")]
        [InlineData("PostgreSql", "@")]
        [InlineData("MySql", "@")]
        [InlineData("Oracle", ":")]
        [InlineData("Sqlite", "@")]
        public void Lag偏移默认值参数化_五方言参数前缀对照(string dialectName, string expectedPrefix)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<WinSale>("s")
                    .Select(x => new
                    {
                        Prev = Sql.Window.Lag(x.Amount, 1, 0m, x.CustomerId, x.CreatedAt)
                    })
                    .ToRendered().Sql;

                // LAG(col, @p0, @p1) OVER (...)，offset 与 default 参数化，参数前缀因方言而异。
                Assert.Contains("LAG(", sql);
                Assert.Contains(expectedPrefix + "p0", sql);
                Assert.Contains(expectedPrefix + "p1", sql);
            }
        }

        /// <summary>
        /// 子查询作数据源（V49 取代 <c>TopN()</c>）：渲染器把内层 SELECT 包成
        /// <c>FROM (SELECT …) 别名</c>，外层按窗口列过滤。
        /// <para>
        /// 外层的派生表位同样受本方言的表别名规则约束 —— <b>Oracle 不带 AS</b>（ORA-00933）。
        /// 这是「每组前 N 条」的标准写法（窗口函数在 WHERE 阶段尚不可见，
        /// 只能先投影、再包一层派生表过滤）。
        /// </para>
        /// </summary>
        [Fact]
        public void Oracle_子查询作数据源_派生表别名无AS()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<WinSaleRank>("t")
                    .WithSubQuery("t", () => db.From<WinSale>("s")
                        .Select(x => new WinSaleRank
                        {
                            Id = x.Id,
                            Rn = Sql.Window.RowNumber(x.CustomerId, x.CreatedAt.Desc())
                        }))
                    .Where(t => t.Rn <= 3)
                    .ToRendered().Sql;

                Assert.Contains("FROM (SELECT ", sql);
                Assert.Contains(") \"t\"", sql);
                Assert.DoesNotContain(") AS \"t\"", sql);
            }
        }

        /// <summary>
        /// ★★ V49 **五方言逐字金样**：子查询作数据源 + 按窗口列过滤（「每组前 3 条」）的完整 SQL。
        /// <para>
        /// 这条就是<b>可直接照抄的示例</b>（用户验收 SQL 的等价形态）：
        /// </para>
        /// <code>
        /// SELECT ... FROM (SELECT ...,
        ///     ROW_NUMBER() OVER (PARTITION BY [s].[customer_id] ORDER BY [s].[created_at] DESC) AS [Rn]
        ///     FROM [dbo].[t_sale] AS [s]) AS [t] WHERE [t].[Rn] &lt;= 3
        /// </code>
        /// <para>
        /// 方言差异只有两处：**标识符引用符**（SS `[]` / 其余 `""` / MySQL 反引号）与
        /// **派生表别名是否带 `AS`**（Oracle 不带，`ORA-00933`）。★ 用户给的示例里派生表别名是
        /// <c>"_topn"</c>（沿袭已退役 <c>TopN()</c> 的内部别名），这里用普通别名 <c>"t"</c> ——
        /// **别名由调用方自己传**，两者等价。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [t].[Id], [t].[CustomerId], [t].[Amount], [t].[Rn] FROM (SELECT [s].[Id],"
            + " [s].[customer_id] AS [CustomerId], [s].[amount] AS [Amount],"
            + " ROW_NUMBER() OVER (PARTITION BY [s].[customer_id] ORDER BY [s].[created_at] DESC) AS [Rn]"
            + " FROM [dbo].[t_sale] AS [s]) AS [t] WHERE [t].[Rn] <= @p0")]
        [InlineData("PostgreSql",
            "SELECT \"t\".\"Id\", \"t\".\"CustomerId\", \"t\".\"Amount\", \"t\".\"Rn\" FROM (SELECT \"s\".\"Id\","
            + " \"s\".\"customer_id\" AS \"CustomerId\", \"s\".\"amount\" AS \"Amount\","
            + " ROW_NUMBER() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" DESC) AS \"Rn\""
            + " FROM \"dbo\".\"t_sale\" AS \"s\") AS \"t\" WHERE \"t\".\"Rn\" <= @p0")]
        [InlineData("MySql",
            "SELECT `t`.`Id`, `t`.`CustomerId`, `t`.`Amount`, `t`.`Rn` FROM (SELECT `s`.`Id`,"
            + " `s`.`customer_id` AS `CustomerId`, `s`.`amount` AS `Amount`,"
            + " ROW_NUMBER() OVER (PARTITION BY `s`.`customer_id` ORDER BY `s`.`created_at` DESC) AS `Rn`"
            + " FROM `dbo`.`t_sale` AS `s`) AS `t` WHERE `t`.`Rn` <= @p0")]
        [InlineData("Oracle",
            "SELECT \"t\".\"Id\", \"t\".\"CustomerId\", \"t\".\"Amount\", \"t\".\"Rn\" FROM (SELECT \"s\".\"Id\","
            + " \"s\".\"customer_id\" AS \"CustomerId\", \"s\".\"amount\" AS \"Amount\","
            + " ROW_NUMBER() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" DESC) AS \"Rn\""
            + " FROM \"dbo\".\"t_sale\" \"s\") \"t\" WHERE \"t\".\"Rn\" <= :p0")]
        [InlineData("Sqlite",
            "SELECT \"t\".\"Id\", \"t\".\"CustomerId\", \"t\".\"Amount\", \"t\".\"Rn\" FROM (SELECT \"s\".\"Id\","
            + " \"s\".\"customer_id\" AS \"CustomerId\", \"s\".\"amount\" AS \"Amount\","
            + " ROW_NUMBER() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" DESC) AS \"Rn\""
            + " FROM \"dbo\".\"t_sale\" AS \"s\") AS \"t\" WHERE \"t\".\"Rn\" <= @p0")]
        public void 子查询作数据源_每组前3条_五方言逐字金样(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<WinSaleRank>("t")
                    .WithSubQuery("t", () => db.From<WinSale>("s")
                        .Select(x => new WinSaleRank
                        {
                            Id = x.Id,
                            CustomerId = x.CustomerId,
                            Amount = x.Amount,
                            Rn = Sql.Window.RowNumber(x.CustomerId, x.CreatedAt.Desc())
                        }))
                    .Where(t => t.Rn <= 3)
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }
    }
}
