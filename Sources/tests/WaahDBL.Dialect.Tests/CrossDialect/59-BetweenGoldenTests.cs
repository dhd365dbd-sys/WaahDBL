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
    /// <b><c>BETWEEN</c> 的五方言逐字金样</b>（D193 补缺口）。
    /// <para>
    /// <b>为什么单独补</b>：把 <c>RenderBetween</c> 搬进 <see cref="RendererBase"/> 之后做变异
    /// （把 <c>AND</c> 改成 <c>OR</c>），真库用例 <c>范围_BETWEEN</c> 五家全红，而<b>方言金样一条都没红</b> ——
    /// 说明这条渲染路径此前只有真库覆盖（跑得慢、且要配 <c>.realdb.env</c>）。
    /// 顺手补上，让「搬进基类的代码仍被盯着」对两种测试都成立。
    /// </para>
    /// <para>
    /// 断言的是<b>闭区间</b>的两个端点都要进 SQL（<c>BETWEEN low AND high</c>），
    /// 且 <c>low</c> / <c>high</c> 是<b>两个参数</b>（不能被折叠成一个）。
    /// </para>
    /// </summary>
    public class BetweenGoldenTests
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

        /// <summary><c>Sql.Func.Between</c> 在五方言下的逐字形态（差异只在引用符与参数前缀）。</summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [Id] FROM [dbo].[f] WHERE [amt] BETWEEN @p0 AND @p1")]
        [InlineData("PostgreSql", "SELECT \"Id\" FROM \"dbo\".\"f\" WHERE \"amt\" BETWEEN @p0 AND @p1")]
        [InlineData("MySql", "SELECT `Id` FROM `dbo`.`f` WHERE `amt` BETWEEN @p0 AND @p1")]
        [InlineData("Oracle", "SELECT \"Id\" FROM \"dbo\".\"f\" WHERE \"amt\" BETWEEN :p0 AND :p1")]
        [InlineData("Sqlite", "SELECT \"Id\" FROM \"dbo\".\"f\" WHERE \"amt\" BETWEEN @p0 AND @p1")]
        public void 谓词_BETWEEN_逐字金样(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.From<FuncProbe>()
                    .Where(x => Sql.Func.Between(x.Amt, 10m, 20m))
                    .Select(x => x.Id)
                    .ToRendered();

                Assert.Equal(expected, rendered.Sql);

                // 两个端点各占一个参数：折叠成一个就说明区间语义丢了。
                Assert.Equal(2, rendered.Parameters.Count);
                Assert.Equal(10m, rendered.Parameters[0].Value);
                Assert.Equal(20m, rendered.Parameters[1].Value);
            }
        }

        /// <summary>
        /// <b>否定形态</b>：<c>!Between(…)</c> 走 <c>VisitNot</c>，产出 <c>NOT col BETWEEN lo AND hi</c>。
        /// <para>
        /// ⚠️ <b>没有括号</b>（<c>NeedsNotParentheses</c> 只认 <c>BinaryNode</c>，<c>BetweenNode</c> 不在其中）。
        /// 这是<b>合法且语义正确</b>的：SQL 里 <c>NOT</c> 的优先级低于 <c>BETWEEN</c>，
        /// <c>NOT a BETWEEN b AND c</c> 恒等价于 <c>NOT (a BETWEEN b AND c)</c>，五家一致。
        /// 这条金样把现状钉住 —— 将来若要统一加括号（纯可读性），这里会红，提醒改判而不是悄悄变。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [Id] FROM [dbo].[f] WHERE NOT [amt] BETWEEN @p0 AND @p1")]
        [InlineData("Oracle", "SELECT \"Id\" FROM \"dbo\".\"f\" WHERE NOT \"amt\" BETWEEN :p0 AND :p1")]
        public void 谓词_NOT_BETWEEN_逐字金样(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.From<FuncProbe>()
                    .Where(x => !Sql.Func.Between(x.Amt, 10m, 20m))
                    .Select(x => x.Id)
                    .ToRendered();

                Assert.Equal(expected, rendered.Sql);
                Assert.Equal(2, rendered.Parameters.Count);
            }
        }
    }
}
