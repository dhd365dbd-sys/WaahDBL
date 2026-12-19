using System;
using WaahDBL;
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
    /// <b><c>SUM(整型列)</c> 的加宽</b>（P37）—— 金样，不需要数据库。
    /// <para>
    /// <b>缺陷形态</b>：<c>Sum</c> 的签名是 <c>decimal Sum(Expression&lt;Func&lt;T, decimal&gt;&gt;)</c>，
    /// 用户看到 <c>decimal</c> 会以为安全；而 <c>Sum(x =&gt; x.Seq)</c> 靠隐式转换编译通过，
    /// SQL 里发的仍是 <c>SUM(Seq)</c> —— SQL Server 的 <c>SUM(int)</c> 返回 <b>int</b>，
    /// 超过 21 亿就 <c>Arithmetic overflow</c>。签名承诺的与库侧实际算的不是一回事。
    /// </para>
    /// <para>
    /// <b>修法</b>：与 <c>AverageOverIntegralTruncates</c> 同一手法 —— 能力位
    /// <c>SumOfIntegralOverflows</c>（仅 SQL Server 为真）为真时，在聚合参数位置补 <c>* 1.0</c>。
    /// 其余四家的 <c>SUM(int)</c> 本来返回宽类型（bigint / DECIMAL / NUMBER / integer），
    /// SQL 文本必须<b>逐字不变</b> —— 否则只是把无关方言的 SQL 弄脏。
    /// </para>
    /// <para>
    /// 本文件覆盖<b>翻译器路径</b>（<c>Sql.Sum(...)</c> 出现在 GroupBy 投影里）；
    /// <b>终端路径</b>（<c>db.From&lt;T&gt;().Sum(x =&gt; ...)</c>）由真库用例
    /// <c>32-Aggregate/04-IntegerSumTests</c> 用「两行各 15 亿」验证 —— 那条能同时证明
    /// 「不再溢出」和「其它方言不受影响」。
    /// </para>
    /// </summary>
    public class IntegerSumRenderingTests
    {
        private static IDialect CreateDialect(string name)
        {
            switch (name)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                case "Sqlite": return new SqliteDialect();
                default: throw new ArgumentException("未知方言：" + name, "name");
            }
        }

        /// <summary>渲染 <c>SELECT SUM(Seq) … GROUP BY lot_no</c> 这一句。</summary>
        private static string Render(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<UpsertProbe>("p")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { Total = Sql.Sum(x.Seq) })
                    .ToRendered()
                    .Sql;
            }
        }

        /// <summary>
        /// <b>SQL Server：整型列的 SUM 参数位补 <c>* 1.0</c></b> —— 否则 <c>SUM(int)</c> 返回 int。
        /// </summary>
        [Fact]
        public void SqlServer_整型列Sum_参数位补乘1点0()
        {
            string sql = Render("SqlServer");

            Assert.Contains("SUM([p].[Seq] * 1.0)", sql);
        }

        /// <summary>
        /// <b>其余四家的 SQL 必须逐字不变</b>：它们的 <c>SUM(int)</c> 本来就返回宽类型，
        /// 多乘一次只会让 SQL 变脏（而且会让「同一份代码在不同库上生成的 SQL」无谓地分叉）。
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 其余四家_整型列Sum文本不变(string dialectName)
        {
            string sql = Render(dialectName);

            Assert.Contains("SUM(", sql);
            Assert.DoesNotContain("1.0", sql);
        }

        /// <summary>
        /// <b>decimal 列不受影响</b>（对照组）：<c>qty</c> 是 decimal，本来就会返回小数。
        /// </summary>
        [Fact]
        public void SqlServer_decimal列Sum_不补乘()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<UpsertProbe>("p")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { Total = Sql.Sum(x.Qty) })
                    .ToRendered()
                    .Sql;

                Assert.Contains("SUM([p].[qty])", sql);
                Assert.DoesNotContain("1.0", sql);
            }
        }
    }
}
