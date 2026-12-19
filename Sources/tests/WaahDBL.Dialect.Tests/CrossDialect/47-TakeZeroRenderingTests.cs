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
    /// <b><c>Take(0)</c> 的分页渲染：五家都必须产出合法 SQL</b>（B33 / D323）。
    /// <para>
    /// <b>缺陷</b>：T-SQL 的 <c>FETCH NEXT 0 ROWS ONLY</c> 是<b>非法</b>的
    /// （实测报「The number of rows provided for a FETCH clause must be greater then zero」），
    /// 而本库明确承诺 <c>Take(0)</c> 是合法请求。
    /// </para>
    /// <para>
    /// <b>形状是 P-01</b>：集合运算路径（<c>RenderSetOperation</c>）早就有 <c>emptyByTake</c>
    /// 规避（改写成 <c>SELECT TOP 0 * FROM (…) AS [sq]</c>），连报错原文都抄在注释里；
    /// 而<b>单表 SELECT</b> 的 <c>RenderPagination(SelectNode)</c> 没有同一条判断 ——
    /// <c>Skip(10).Take(0)</c> 直接渲染出 <c>OFFSET 10 ROWS FETCH NEXT 0 ROWS ONLY</c>。
    /// </para>
    /// <para>
    /// <b>为什么只有 SQL Server 会炸</b>：其余四家用 <c>LIMIT 0</c> / Oracle 的 <c>FETCH … 0</c>
    /// 都合法（Oracle 允许 0）。所以「四家回归全绿、切到 SS 就炸」—— 正是必须用真方言离线钉住的原因。
    /// </para>
    /// </summary>
    public class TakeZeroRenderingTests
    {
        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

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

        /// <summary>
        /// <b>SQL Server：<c>Skip(n) + Take(0)</c> 绝不能渲染出 <c>FETCH NEXT 0 ROWS ONLY</c></b>。
        /// <para>
        /// 修前这条会红：渲染成 <c>… ORDER BY [a].[Id] OFFSET 10 ROWS FETCH NEXT 0 ROWS ONLY</c>，
        /// 真库执行报语法错。修后走 <c>SELECT TOP 0 * FROM (…) AS [sq]</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void SqlServer_Skip加Take0_不得渲染FETCH_NEXT_0()
        {
            using (WaahDBLContext db = CreateContext("SqlServer"))
            {
                string sql = db.From<TinyProbe>("a")
                    .Select(x => x)
                    .OrderBy(x => new object[] { x.Id })
                    .Skip(10)
                    .Take(0)
                    .ToRendered().Sql;

                Assert.DoesNotContain("FETCH NEXT 0", sql);

                // 语义等价：用 TOP 0 表达「取 0 行」（与集合运算路径同一个改写）。
                Assert.Contains("TOP (0)", sql);

                // 不能顺手把 Skip 丢掉 —— 「跳过 10 行再取 0 行」仍然必须是空集，
                // 而不是「取第 1 行」。TOP 0 已经保证空集，这里只锁定形态。
                Assert.Contains("ORDER BY", sql);
            }
        }

        /// <summary>
        /// <b>对照：其余四家的 <c>Take(0)</c> 本来就合法</b>，渲染形态不应被这次修复改动。
        /// <para>
        /// 这条防「为了修 SS 把四家一起改了」—— 它们的 <c>LIMIT 0</c> / <c>FETCH … 0</c> 都对。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void 其余三家_Skip加Take0_渲染LIMIT_0(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.From<TinyProbe>("a")
                    .Select(x => x)
                    .OrderBy(x => new object[] { x.Id })
                    .Skip(10)
                    .Take(0)
                    .ToRendered().Sql;

                Assert.Contains("LIMIT 0", sql);
            }
        }

        /// <summary>
        /// <b>Oracle 的 <c>FETCH NEXT 0</c> 合法</b>（它允许 0），所以保持 OFFSET/FETCH 形态。
        /// </summary>
        [Fact]
        public void Oracle_Skip加Take0_保持OFFSET_FETCH()
        {
            using (WaahDBLContext db = CreateContext("Oracle"))
            {
                string sql = db.From<TinyProbe>("a")
                    .Select(x => x)
                    .OrderBy(x => new object[] { x.Id })
                    .Skip(10)
                    .Take(0)
                    .ToRendered().Sql;

                Assert.Contains("FETCH NEXT 0 ROWS ONLY", sql);
            }
        }

        /// <summary>
        /// <b>不带 Skip 的 <c>Take(0)</c> 早已正确</b>（走 <c>SELECT TOP (0)</c>），
        /// 这条是边界对照 —— 证明缺陷只在「Skip + Take(0)」组合上。
        /// </summary>
        [Fact]
        public void SqlServer_仅Take0_仍走TOP()
        {
            using (WaahDBLContext db = CreateContext("SqlServer"))
            {
                string sql = db.From<TinyProbe>("a")
                    .Select(x => x)
                    .Take(0)
                    .ToRendered().Sql;

                Assert.Contains("TOP (0)", sql);
                Assert.DoesNotContain("FETCH NEXT 0", sql);
            }
        }
    }
}
