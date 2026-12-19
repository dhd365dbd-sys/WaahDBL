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
    /// <c>Sql.Window.PercentRank</c> / <c>CumeDist</c> 的五方言金样（<b>D231</b>）。
    /// <para>
    /// 这组用例的由来：这两个函数<b>真库零覆盖、方言零覆盖</b>（只有 Core 的渲染断言，
    /// 而且用的是测试替身方言）。补真库用例时 Oracle 直接抛
    /// <c>OverflowException: Arithmetic operation resulted in an overflow</c>，
    /// 堆栈落在 <c>Oracle.ManagedDataAccess.Types.DecimalConv.GetDecimal</c> ——
    /// 根因是它们在 Oracle 里返回 <b>NUMBER（38 位精度）</b>，而 ODP.NET 把 NUMBER 读成
    /// .NET <c>decimal</c> 时<b>只要精度超过 28 位就抛</b>，且这是<b>读取阶段</b>的事，
    /// 与目标 CLR 类型无关（真库实测：`SELECT 1/7 FROM dual` 按 decimal 或 double 读都溢出）。
    /// </para>
    /// <para>
    /// 修法：Oracle 渲染时给这两个函数包一层 <c>CAST(… AS BINARY_DOUBLE)</c>。
    /// 用 <c>BINARY_DOUBLE</c> 而不是 <c>NUMBER(p,s)</c>，因为这两个 API 的 C# 返回类型就是
    /// <c>double</c>，类型对齐；CAST 成定点数则要替用户决定精度与舍入。
    /// </para>
    /// <para>
    /// ★ 本文件钉的就是「<b>只有 Oracle 有这层 CAST</b>」：其余四家一个字符都不该多出来
    /// （多包一层 CAST 会改变执行计划，且没有任何必要）。
    /// </para>
    /// </summary>
    public class WindowDistributionRenderingTests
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

        private static string RenderPercentRank(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<TinyProbe>("t")
                    .Select(x => new
                    {
                        Pct = Sql.Window.PercentRank(x.Id, x.Id)
                    })
                    .ToRendered().Sql;
            }
        }

        private static string RenderCumeDist(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<TinyProbe>("t")
                    .Select(x => new
                    {
                        Cd = Sql.Window.CumeDist(x.Id, x.Id)
                    })
                    .ToRendered().Sql;
            }
        }

        [Fact]
        public void PercentRank_Oracle必须CAST成BINARY_DOUBLE()
        {
            string sql = RenderPercentRank("Oracle");

            Assert.Contains("CAST(PERCENT_RANK() OVER (", sql);
            Assert.Contains(") AS BINARY_DOUBLE)", sql);
        }

        [Fact]
        public void CumeDist_Oracle必须CAST成BINARY_DOUBLE()
        {
            string sql = RenderCumeDist("Oracle");

            Assert.Contains("CAST(CUME_DIST() OVER (", sql);
            Assert.Contains(") AS BINARY_DOUBLE)", sql);
        }

        /// <summary>其余四家<b>不该</b>有这层 CAST —— 它们没有 38 位精度的问题。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void 其余四家_不加CAST(string dialectName)
        {
            string pct = RenderPercentRank(dialectName);
            string cd = RenderCumeDist(dialectName);

            Assert.DoesNotContain("CAST(", pct);
            Assert.DoesNotContain("BINARY_DOUBLE", pct);
            Assert.DoesNotContain("CAST(", cd);
            Assert.DoesNotContain("BINARY_DOUBLE", cd);

            // 但函数本身必须还在（避免「什么都没渲染」式的假绿）
            Assert.Contains("PERCENT_RANK() OVER (", pct);
            Assert.Contains("CUME_DIST() OVER (", cd);
        }

        /// <summary>
        /// 整数型窗口函数<b>不该</b>被 CAST —— 它们返回整数，精度不超 28 位。
        /// 这条防止「一刀切给所有窗口函数包 CAST」的过度修复。
        /// </summary>
        [Fact]
        public void Oracle的整数窗口函数_不加CAST()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect("Oracle");

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<TinyProbe>("t")
                    .Select(x => new
                    {
                        Rn = Sql.Window.RowNumber(x.Id, x.Id),
                        Rk = Sql.Window.Rank(x.Id, x.Id),
                        Dr = Sql.Window.DenseRank(x.Id, x.Id)
                    })
                    .ToRendered().Sql;

                Assert.DoesNotContain("CAST(", sql);
                Assert.DoesNotContain("BINARY_DOUBLE", sql);
                Assert.Contains("ROW_NUMBER() OVER (", sql);
            }
        }
    }
}
