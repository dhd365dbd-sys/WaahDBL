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
    /// <summary>
    /// 整数语义探针实体：两列整数 + 一列小数 + 一列字符串。
    /// </summary>
    [Table("n", Schema = "dbo")]
    public class IntegerProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>整数列（被除数）。</summary>
        [Column(Name = "a")]
        public int A { get; set; }

        /// <summary>整数列（除数）。</summary>
        [Column(Name = "b")]
        public int B { get; set; }

        /// <summary>小数列（(int) 截断与小数除法的载体）。</summary>
        [Column(Name = "amt")]
        public decimal Amt { get; set; }

        /// <summary>字符串列（Oracle 空串判定的载体）。</summary>
        [Column(Name = "s")]
        public string S { get; set; }
    }

    /// <summary>
    /// <b>整数语义的跨方言契约</b>（D186）：整数除法、<c>(int)</c> 截断、Oracle 空串。
    /// <para>
    /// 三件事的共同点：<b>C# 的表达有明确语义，而 SQL 在部分方言上给出别的答案</b>，
    /// 且偏差是<b>静默</b>的（值错 / 查不到行），不会有任何异常提示。
    /// </para>
    /// <para>
    /// 真库实测（2026-11-09）：
    /// <list type="bullet">
    /// <item><c>7 / 2</c>（int/int）：SS / PG / SQLite = 3；MySQL / Oracle = 3.5（精确除法）；
    /// Oracle 上 <c>10 / 3</c> 读回时驱动还会抛 <c>InvalidCastException</c>。</item>
    /// <item><c>(int)1.5m</c>：五家都渲染成裸列，读回被 <c>Convert.ChangeType</c> 按银行家舍入成 2（应 1）；
    /// 而 PG / Oracle 的 <c>CAST(1.5 AS int)</c> 本身也是 2，只有 SS / SQLite 的 CAST 才截断。</item>
    /// <item>Oracle 的 <c>''</c> 就是 <c>NULL</c>：<c>S == ""</c> 与 <c>S != ""</c> 都返回 0 行。</item>
    /// </list>
    /// </para>
    /// </summary>
    public class IntegerSemanticsTests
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
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static string Q(string dialectName, string identifier)
        {
            switch (dialectName)
            {
                case "SqlServer":
                    return "[" + identifier + "]";
                case "MySql":
                    return "`" + identifier + "`";
                default:
                    return "\"" + identifier + "\"";
            }
        }

        private static string From(string dialectName)
        {
            return " FROM " + Q(dialectName, "dbo") + "." + Q(dialectName, "n");
        }

        private static string Render(
            string dialectName,
            Func<IFrom<IntegerProbe>, ITerminal<int>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<IntegerProbe>()).ToRendered().Sql;
            }
        }

        private static string RenderDecimal(
            string dialectName,
            Func<IFrom<IntegerProbe>, ITerminal<decimal>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<IntegerProbe>()).ToRendered().Sql;
            }
        }

        // ───────────────────────── 整数除法 ─────────────────────────

        /// <summary>
        /// <c>a / b</c>（两侧都是 int）：SS / PG / SQLite 原生截断，文本不变；
        /// MySQL / Oracle 是精确除法 ⇒ 补一层截断。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [a] / [b] FROM [dbo].[n]")]
        [InlineData("PostgreSql", "SELECT \"a\" / \"b\" FROM \"dbo\".\"n\"")]
        [InlineData("Sqlite", "SELECT \"a\" / \"b\" FROM \"dbo\".\"n\"")]
        [InlineData("MySql", "SELECT TRUNCATE(`a` / `b`, 0) FROM `dbo`.`n`")]
        [InlineData("Oracle", "SELECT TRUNC(\"a\" / \"b\") FROM \"dbo\".\"n\"")]
        public void 整数除法_只有精确除法的方言补截断(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A / o.B));

            Assert.Equal(expected, actual);
        }

        /// <summary>整数除法在谓词里的同一形态。</summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [Id] FROM [dbo].[n] WHERE [a] / [b] = @p0")]
        [InlineData("PostgreSql", "SELECT \"Id\" FROM \"dbo\".\"n\" WHERE \"a\" / \"b\" = @p0")]
        [InlineData("Sqlite", "SELECT \"Id\" FROM \"dbo\".\"n\" WHERE \"a\" / \"b\" = @p0")]
        [InlineData("MySql", "SELECT `Id` FROM `dbo`.`n` WHERE TRUNCATE(`a` / `b`, 0) = @p0")]
        [InlineData("Oracle", "SELECT \"Id\" FROM \"dbo\".\"n\" WHERE TRUNC(\"a\" / \"b\") = :p0")]
        public void 整数除法_谓词形态(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Where(o => o.A / o.B == 3).Select(o => o.Id));

            Assert.Equal(expected, actual);
        }

        /// <summary>
        /// <b>对照</b>：<c>amt / 2</c> 是小数除法（C# 里 decimal / int 不截断），
        /// <b>任何方言都不许补截断</b> —— 否则 1.5 会变成 1。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [amt] / @p0 FROM [dbo].[n]")]
        [InlineData("PostgreSql", "SELECT \"amt\" / @p0 FROM \"dbo\".\"n\"")]
        [InlineData("Sqlite", "SELECT \"amt\" / @p0 FROM \"dbo\".\"n\"")]
        [InlineData("MySql", "SELECT `amt` / @p0 FROM `dbo`.`n`")]
        [InlineData("Oracle", "SELECT \"amt\" / :p0 FROM \"dbo\".\"n\"")]
        public void 小数除法_不补截断(string dialectName, string expected)
        {
            string actual = RenderDecimal(dialectName, x => x.Select(o => o.Amt / 2));

            Assert.Equal(expected, actual);
        }

        // ───────────────────────── (int) / (long) 截断 ─────────────────────────

        /// <summary>
        /// <c>(int)amt</c>：C# 向零截断。不能靠 <c>CAST</c>（PG / Oracle 的 CAST 是四舍五入），
        /// 故每家用各自的截断写法。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "SELECT ROUND([amt], 0, 1) FROM [dbo].[n]")]
        [InlineData("PostgreSql", "SELECT TRUNC(\"amt\") FROM \"dbo\".\"n\"")]
        [InlineData("Sqlite", "SELECT CAST(\"amt\" AS INTEGER) FROM \"dbo\".\"n\"")]
        [InlineData("MySql", "SELECT TRUNCATE(`amt`, 0) FROM `dbo`.`n`")]
        [InlineData("Oracle", "SELECT TRUNC(\"amt\") FROM \"dbo\".\"n\"")]
        public void 显式转换_小数到整数_向零截断(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Select(o => (int)o.Amt));

            Assert.Equal(expected, actual);
        }

        /// <summary><c>(long)</c> 走同一条截断路径（目标类型不改变「向零」这一语义）。</summary>
        [Theory]
        [InlineData("SqlServer", "SELECT ROUND([amt], 0, 1) FROM [dbo].[n]")]
        [InlineData("PostgreSql", "SELECT TRUNC(\"amt\") FROM \"dbo\".\"n\"")]
        [InlineData("Sqlite", "SELECT CAST(\"amt\" AS INTEGER) FROM \"dbo\".\"n\"")]
        [InlineData("MySql", "SELECT TRUNCATE(`amt`, 0) FROM `dbo`.`n`")]
        [InlineData("Oracle", "SELECT TRUNC(\"amt\") FROM \"dbo\".\"n\"")]
        public void 显式转换_小数到长整数_向零截断(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Select(o => (int)(long)o.Amt));

            Assert.Equal(expected, actual);
        }

        /// <summary>
        /// <b>对照</b>：<c>(long)intCol</c> 的源本来就是整数 ⇒ 仍然透明消解（不加任何函数）。
        /// 加了只是噪音，而且会让「列本来就是整型」这个事实看不出来。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [a] FROM [dbo].[n]")]
        [InlineData("PostgreSql", "SELECT \"a\" FROM \"dbo\".\"n\"")]
        [InlineData("Sqlite", "SELECT \"a\" FROM \"dbo\".\"n\"")]
        [InlineData("MySql", "SELECT `a` FROM `dbo`.`n`")]
        [InlineData("Oracle", "SELECT \"a\" FROM \"dbo\".\"n\"")]
        public void 显式转换_整数到整数_保持透明(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Select(o => (int)(long)o.A));

            Assert.Equal(expected, actual);
        }

        /// <summary><c>(decimal)intCol</c> 是小范围放宽 ⇒ 同样透明消解。</summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [a] FROM [dbo].[n]")]
        [InlineData("PostgreSql", "SELECT \"a\" FROM \"dbo\".\"n\"")]
        [InlineData("Sqlite", "SELECT \"a\" FROM \"dbo\".\"n\"")]
        [InlineData("MySql", "SELECT `a` FROM `dbo`.`n`")]
        [InlineData("Oracle", "SELECT \"a\" FROM \"dbo\".\"n\"")]
        public void 显式转换_整数到小数_保持透明(string dialectName, string expected)
        {
            string actual = RenderDecimal(dialectName, x => x.Select(o => (decimal)o.A));

            Assert.Equal(expected, actual);
        }

        // ───────────────────────── Oracle 空串 ─────────────────────────

        /// <summary>
        /// Oracle 没有空字符串 ⇒ <c>== ""</c> 在构建期否决（真库里它恒不匹配）。
        /// </summary>
        [Fact]
        public void Oracle_与空串相等_构建期否决()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(
                    delegate { db.From<IntegerProbe>().Where(x => x.S == "").Select(x => x.Id).ToRendered(); });

                Assert.Contains("空字符串", error.Message);
                Assert.Contains("== null", error.Message);
            }
        }

        /// <summary><c>!= ""</c> 更隐蔽（本该命中全部非空行，实际 0 行）⇒ 同样否决。</summary>
        [Fact]
        public void Oracle_与空串不等_构建期否决()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(
                    delegate { db.From<IntegerProbe>().Where(x => x.S != "").Select(x => x.Id).ToRendered(); });

                Assert.Contains("空字符串", error.Message);
            }
        }

        /// <summary>空串来自闭包变量也一样（构建期可求出的都拦）。</summary>
        [Fact]
        public void Oracle_闭包里的空串_同样否决()
        {
            string empty = "";

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<NotSupportedException>(
                    delegate { db.From<IntegerProbe>().Where(x => x.S == empty).Select(x => x.Id).ToRendered(); });
            }
        }

        /// <summary>判空不受影响：<c>== null</c> 仍改写成 <c>IS NULL</c>。</summary>
        [Fact]
        public void Oracle_判空不受影响()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<IntegerProbe>().Where(x => x.S == null).Select(x => x.Id).ToRendered().Sql;

                Assert.Equal("SELECT \"Id\" FROM \"dbo\".\"n\" WHERE \"s\" IS NULL", sql);
            }
        }

        /// <summary>
        /// <b>另四家不受影响</b>：它们真的能存空串，<c>== ""</c> 是正常查询。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [Id] FROM [dbo].[n] WHERE [s] = @p0")]
        [InlineData("PostgreSql", "SELECT \"Id\" FROM \"dbo\".\"n\" WHERE \"s\" = @p0")]
        [InlineData("Sqlite", "SELECT \"Id\" FROM \"dbo\".\"n\" WHERE \"s\" = @p0")]
        [InlineData("MySql", "SELECT `Id` FROM `dbo`.`n` WHERE `s` = @p0")]
        public void 支持空串的方言_照常渲染(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Where(o => o.S == "").Select(o => o.Id));

            Assert.Equal(expected, actual);
        }

        /// <summary>
        /// <b>安全阀</b>：空串来自方法调用时<b>不在这里求值</b>（D169 同口径，避免
        /// <c>ToRendered()</c> 偷偷执行一次用户代码）。它仍会被<b>更早的通用规则</b>拦下 ——
        /// 值位出现不受支持的方法调用直接否决，因此也不存在「绕过空串门禁」的静默通道。
        /// </summary>
        [Fact]
        public void Oracle_方法调用返回的空串_被通用规则拦下()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(
                    delegate { db.From<IntegerProbe>().Where(x => x.S == Empty()).Select(x => x.Id).ToRendered(); });

                // 拦它的是「不支持的方法调用」（比空串门禁更早），不是空串门禁本身。
                Assert.Contains("不支持的方法调用", error.Message);
            }
        }

        private static string Empty()
        {
            return string.Empty;
        }
    }
}
