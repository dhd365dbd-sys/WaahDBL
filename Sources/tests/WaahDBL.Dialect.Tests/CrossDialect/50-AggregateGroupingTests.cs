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
    /// <c>Count()</c> / <c>Any()</c> 在<b>分组 / HAVING / DISTINCT</b> 查询上的语义（V89 B0）。
    /// <para>
    /// <b>修的是什么</b>：这些终态此前一律「只复制 From/Where」——
    /// <c>GroupBy(a).Count()</c> 返回<b>行数</b>而不是<b>组数</b>；
    /// <c>GroupBy(a).Having(…).Any()</c> 把 HAVING 丢掉，永远返回 <c>true</c>；
    /// <c>Distinct().Count()</c> 丢掉 DISTINCT，返回总行数。
    /// 三种都是「数字看着合理、含义完全错」，且 SQL 能跑、不报错。
    /// </para>
    /// <para>
    /// <b>修法</b>：结果集不是简单 <c>FROM+WHERE</c> 时，把原查询包成派生表
    /// （<c>SELECT COUNT(*) FROM (&lt;原查询&gt;) AS __cnt</c>），由数据库自己数派生表的行数；
    /// <c>Any()</c> 则把 <c>GROUP BY / HAVING</c> 带进 <c>EXISTS</c> 子查询。
    /// </para>
    /// </summary>
    public class AggregateGroupingTests
    {
        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();

            switch (dialectName)
            {
                case "SqlServer": options.Dialect = new SqlServerDialect(); break;
                case "PostgreSql": options.Dialect = new PostgreSqlDialect(); break;
                case "MySql": options.Dialect = new MySqlDialect(); break;
                case "Oracle": options.Dialect = new OracleDialect(); break;
                case "Sqlite": options.Dialect = new SqliteDialect(); break;
                default:
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 分组查���（<b>真实用户路径</b>）：<c>GroupBy(…)</c> 只返回 <c>IGroupResult</c>，
        /// 必须 <c>Select</c> 之后才能进终态 —— 所以分组上的 <c>Count()</c> / <c>Any()</c>
        /// 实际都落在<b>投影链</b>上，而不是 <c>QueryBuilder</c>。
        /// </summary>
        private static ProjectionBuilder<TinyProbe> Grouped(WaahDBLContext db)
        {
            return (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                .GroupBy<TinyProbe>(x => new object[] { x.LotNo })
                .Select(x => new TinyProbe { LotNo = x.LotNo });
        }

        /// <summary>
        /// <b>分组查询的 <c>Count()</c> 必须包派生表</b>（五方言）。
        /// <para>
        /// 反向断言 <c>DoesNotContain("COUNT(*) FROM ... WHERE")</c> 不好写（表名带引号差异），
        /// 改用两条正向断言：必须出现 <c>COUNT(*) FROM (SELECT</c>，且内层必须带 <c>GROUP BY</c>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 分组Count_包派生表(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = Grouped(db).RenderCountSql().Sql;

                Assert.Contains("COUNT(*) FROM (SELECT", sql);
                Assert.Contains("GROUP BY", sql);
                Assert.Contains("__cnt", sql);
            }
        }

        /// <summary>
        /// <b>HAVING 也必须进派生表</b>：否则过滤后的组数会被算成未过滤的组数。
        /// </summary>
        [Fact]
        public void HAVING的Count_也进派生表()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .GroupBy<TinyProbe>(x => new object[] { x.LotNo })
                    .Having(x => Sql.Count() > 1)
                    .Select(x => new TinyProbe { LotNo = x.LotNo });

                string sql = projection.RenderCountSql().Sql;

                Assert.Contains("COUNT(*) FROM (SELECT", sql);
                Assert.Contains("HAVING", sql);
            }
        }

        /// <summary>
        /// <b>无分组时零漂移</b>：仍是一条 <c>SELECT COUNT(*) FROM 表 WHERE …</c>，
        /// 不得因为本次修复而多包一层派生表（那会让执行计划多一次物化）。
        /// </summary>
        [Fact]
        public void 无分组的Count_不包派生表()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                QueryBuilder<TinyProbe> builder = (QueryBuilder<TinyProbe>)db.From<TinyProbe>("t");
                builder.Where(x => x.Id > 1);

                string sql = builder.RenderCountSql().Sql;

                Assert.Equal(
                    "SELECT COUNT(*) FROM \"dbo\".\"tiny\" AS \"t\" WHERE \"t\".\"Id\" > @p0",
                    sql);
            }
        }

        /// <summary>
        /// <b>投影链的 <c>Distinct().Count()</c> 必须把 DISTINCT 保留在派生表里</b>。
        /// <para>
        /// 旧写法只复制 From/Where ⇒ 返回总行数。这里同时断言派生表内层真的写了
        /// <c>SELECT DISTINCT</c> —— 只断言外层 <c>COUNT(*)</c> 是抓不到这个回退的。
        /// </para>
        /// </summary>
        [Fact]
        public void 投影链Distinct的Count_包派生表并保留DISTINCT()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .Select(x => x)
                    .Distinct();

                string sql = projection.RenderCountSql().Sql;

                Assert.Contains("COUNT(*) FROM (SELECT DISTINCT", sql);
                Assert.Contains("__cnt", sql);
            }
        }

        /// <summary>
        /// <b><c>Any()</c> 必须把 <c>GROUP BY / HAVING</c> 带进 EXISTS 子查询</b>：
        /// 语义是「有没有至少一个组」，而不是「表里有没有行」。
        /// </summary>
        [Fact]
        public void Any带分组_保留GROUP和HAVING()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .GroupBy<TinyProbe>(x => new object[] { x.LotNo })
                    .Having(x => Sql.Count() > 1)
                    .Select(x => new TinyProbe { LotNo = x.LotNo });

                string sql = projection.RenderAnySql().Sql;

                Assert.Contains("EXISTS", sql);
                Assert.Contains("GROUP BY", sql);
                Assert.Contains("HAVING", sql);
            }
        }

        /// <summary>
        /// <b>分组查询上的单值聚合一律构建期否决</b>（<c>Sum</c> / <c>Average</c> / <c>Min</c> /
        /// <c>Max</c> / <c>All</c> / <c>ToScalar</c> / <c>Count(column)</c>）。
        /// <para>
        /// 它们无法用「包一层派生表」补救：分组后每组各有一个值，标量 API 表达不了。
        /// 此前这里静默返回全局值，现在必须报错并指路 <c>Select(...).ToList()</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 分组上的标量聚合_构建期否决()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                NotSupportedException sum = Assert.Throws<NotSupportedException>(
                    delegate { Grouped(db).Sum(x => 1m); });
                Assert.Contains("投影", sum.Message);

                NotSupportedException all = Assert.Throws<NotSupportedException>(
                    delegate { Grouped(db).All(x => x.LotNo != null); });
                Assert.Contains("投影", all.Message);
            }
        }

    }
}
