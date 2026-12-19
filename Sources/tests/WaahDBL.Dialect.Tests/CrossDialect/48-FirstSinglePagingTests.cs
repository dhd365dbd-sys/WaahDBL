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
    /// <c>First</c> / <c>Single</c> 族改成「只读 N 行」后，SQL 侧必须真的收窄（V85 的 TOP 前缀直接复用）。
    /// <para>
    /// <b>修前</b>：这些终态一律 <c>ToList()</c> —— SQL 里没有任何 <c>Take</c>，
    /// 数据库把全部匹配行算完并回传，只为了在内存里取 <c>[0]</c>。
    /// </para>
    /// <para>
    /// <b>修后</b>：<c>First</c> 族 = <c>Take(1)</c>、<c>Single</c> 族 = <c>Take(2)</c>
    /// （2 行足够判「0 / 1 / 多于 1」）。本文件钉住五方言的产物形态，
    /// 用 <c>RenderFirstSql</c> 这个 internal 诊断出口（这几个终态没有 <c>ToRendered()</c>）。
    /// </para>
    /// </summary>
    public class FirstSinglePagingTests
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

        public sealed class Row
        {
            public int Id { get; set; }
            public string Label { get; set; }
        }

        /// <summary>
        /// <b><c>First</c> 族 = 只取 1 行</b>：SS 出 <c>TOP (1)</c>、Oracle 出
        /// <c>FETCH FIRST 1 ROWS ONLY</c>、其余三家出 <c>LIMIT 1</c>。
        /// <para>
        /// 反向断言 <c>DoesNotContain("TOP (2)")</c> / <c>"LIMIT 2"</c> 同样重要：
        /// 若实现把 take 写死成 2，上面三条仍会通过一半。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void First族_只取1行(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                QueryBuilder<DmlOrderProbe> query = (QueryBuilder<DmlOrderProbe>)db.From<DmlOrderProbe>();
                string sql = query.RenderFirstSql(1).Sql;

                switch (dialectName)
                {
                    case "SqlServer":
                        Assert.Contains("TOP (1)", sql);
                        Assert.DoesNotContain("OFFSET", sql);
                        break;

                    case "Oracle":
                        Assert.Contains("FETCH FIRST 1 ROWS ONLY", sql);
                        break;

                    default:
                        Assert.Contains("LIMIT 1", sql);
                        Assert.DoesNotContain("LIMIT 2", sql);
                        break;
                }
            }
        }

        /// <summary><b><c>Single</c> 族 = 只取 2 行</b>（判「多于 1」所需的最小行数）。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Single族_只取2行(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                QueryBuilder<DmlOrderProbe> query = (QueryBuilder<DmlOrderProbe>)db.From<DmlOrderProbe>();
                string sql = query.RenderFirstSql(2).Sql;

                switch (dialectName)
                {
                    case "SqlServer":
                        Assert.Contains("TOP (2)", sql);
                        break;

                    case "Oracle":
                        Assert.Contains("FETCH FIRST 2 ROWS ONLY", sql);
                        break;

                    default:
                        Assert.Contains("LIMIT 2", sql);
                        break;
                }
            }
        }

        /// <summary>
        /// <b>投影链同样收窄</b>（两条链各有一套终态，漏一条就还是全量）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 投影链的First族也收窄(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                ProjectionBuilder<Row> projection = (ProjectionBuilder<Row>)db.From<DmlOrderProbe>()
                    .Select(x => new Row { Id = x.Id, Label = x.Status });

                string sql = projection.RenderFirstSql(1).Sql;

                switch (dialectName)
                {
                    case "SqlServer": Assert.Contains("TOP (1)", sql); break;
                    case "Oracle": Assert.Contains("FETCH FIRST 1 ROWS ONLY", sql); break;
                    default: Assert.Contains("LIMIT 1", sql); break;
                }
            }
        }

        /// <summary>
        /// <b>用户已经写过更小的 <c>Take</c> 时不能被放大</b>：<c>Take(0).First()</c> 必须仍是 0 行
        /// （<c>First</c> 该抛），而不是被「反正只取一行」放大成 1 行。
        /// <para>
        /// 这是 <see cref="SelectNode.CloneWithTake"/> 取 <c>min</c> 而不是直接赋值的验收点。
        /// </para>
        /// </summary>
        [Fact]
        public void 已有的Take0不会被放大成1()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<Row> projection = (ProjectionBuilder<Row>)db.From<DmlOrderProbe>()
                    .Select(x => new Row { Id = x.Id, Label = x.Status })
                    .Take(0);

                string sql = projection.RenderFirstSql(1).Sql;

                Assert.Contains("LIMIT 0", sql);
                Assert.DoesNotContain("LIMIT 1", sql);
            }
        }

        /// <summary>
        /// <b>已写的 <c>Take(3)</c> 收窄到 1</b>：<c>Take(3).First()</c> 的结果与 <c>First()</c> 相同，
        /// 但 SQL 若仍写 3 行，说明克隆没有生效。
        /// </summary>
        [Fact]
        public void 已有的Take3被收窄到1()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<Row> projection = (ProjectionBuilder<Row>)db.From<DmlOrderProbe>()
                    .Select(x => new Row { Id = x.Id, Label = x.Status })
                    .Take(3);

                string sql = projection.RenderFirstSql(1).Sql;

                Assert.Contains("LIMIT 1", sql);
                Assert.DoesNotContain("LIMIT 3", sql);
            }
        }
    }
}
