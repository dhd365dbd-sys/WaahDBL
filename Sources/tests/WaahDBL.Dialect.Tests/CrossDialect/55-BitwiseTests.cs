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
    /// <summary>位运算探针实体。</summary>
    [Table("b", Schema = "dbo")]
    public class BitwiseProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>位标志列。</summary>
        [Column(Name = "flags")]
        public int Flags { get; set; }
    }

    /// <summary>
    /// <b>按位与 / 按位或</b>（D189）。
    /// <para>
    /// 修复前 <c>x.Flags &amp; 2</c> 直接抛「不支持的表达式形态：<b>And</b>」——
    /// 用户写的是 <c>&amp;</c>，报文说 <c>And</c>，对不上号。
    /// </para>
    /// <para>
    /// 五家写法：SQL Server / PostgreSQL / MySQL / SQLite 直接用 <c>&amp;</c> / <c>|</c>；
    /// <b>Oracle 两者都没有</b>（写出来是 ORA-00911），分别用
    /// <c>BITAND(a, b)</c> 与恒等式 <c>a + b - BITAND(a, b)</c> 表达。
    /// </para>
    /// </summary>
    public class BitwiseRenderingTests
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

        private static string Render(string dialectName, Func<IFrom<BitwiseProbe>, ITerminal<int>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<BitwiseProbe>()).ToRendered().Sql;
            }
        }

        /// <summary>
        /// <c>(x.Flags &amp; 2) == 2</c>：左操作数必须背包 ——
        /// SQL 的 <c>&amp;</c> 优先级高于 <c>=</c>，而 C# 里 <c>&amp;</c> 低于 <c>==</c>，
        /// 不抱起来就靠「恰好对」撑着，换个表达式形态就错。
        /// </summary>
        /// <summary>
        /// <b>Oracle 按位或的右操作数必须背包</b>（D185 / P37）。
        /// <para>
        /// <c>a | b</c> 在 Oracle 上展开成 <c>a + b - BITAND(a, b)</c>。
        /// 右操作数 <c>b</c> 出现在 <c>+</c> 的<b>右侧</b> —— 按 D185「右操作数按结合性抬一级」，
        /// 它与 <c>Additive</c> 同级时也必须包起来。
        /// </para>
        /// <para>
        /// <b>不包也"恰好"对</b>（<c>L + (b ± c) ≡ L + b ± c</c>），所以这条不是回归测试，
        /// 而是把「靠算术巧合」换成「靠规则」——将来 Additive 级扩新算符时不会静默错。
        /// </para>
        /// </summary>
        [Fact]
        public void 按位或_右操作数是减法_必须背包()
        {
            string sql = Render("Oracle",
                x => x.Where(o => (o.Flags | (o.Id - 1)) == 0).Select(o => o.Id));

            // 展开式里 R 是 (Id - 1)（Additive 级）→ 必须出现 "+ ("
            Assert.Contains("+ (", sql);
            Assert.Contains("BITAND(", sql);
        }

        [Fact]
        public void 按位或_右操作数是加法_同样背包()
        {
            string sql = Render("Oracle",
                x => x.Where(o => (o.Flags | (o.Id + 1)) == 0).Select(o => o.Id));

            Assert.Contains("+ (", sql);
        }

        [Theory]
        [InlineData("SqlServer", "SELECT [Id] FROM [dbo].[b] WHERE ([flags] & @p0) = @p1")]
        [InlineData("PostgreSql", "SELECT \"Id\" FROM \"dbo\".\"b\" WHERE (\"flags\" & @p0) = @p1")]
        [InlineData("MySql", "SELECT `Id` FROM `dbo`.`b` WHERE CAST(`flags` & @p0 AS SIGNED) = @p1")]
        [InlineData("Sqlite", "SELECT \"Id\" FROM \"dbo\".\"b\" WHERE (\"flags\" & @p0) = @p1")]
        [InlineData("Oracle", "SELECT \"Id\" FROM \"dbo\".\"b\" WHERE BITAND(\"flags\", :p0) = :p1")]
        public void 按位与_谓词(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Where(o => (o.Flags & 2) == 2).Select(o => o.Id));

            Assert.Equal(expected, actual);
        }

        /// <summary><c>x.Flags | 1</c> 的投影形态（Oracle 走 <c>a + b - BITAND(a, b)</c>）。</summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [flags] | @p0 FROM [dbo].[b]")]
        [InlineData("PostgreSql", "SELECT \"flags\" | @p0 FROM \"dbo\".\"b\"")]
        [InlineData("MySql", "SELECT CAST(`flags` | @p0 AS SIGNED) FROM `dbo`.`b`")]
        [InlineData("Sqlite", "SELECT \"flags\" | @p0 FROM \"dbo\".\"b\"")]
        [InlineData("Oracle", "SELECT \"flags\" + :p0 - BITAND(\"flags\", :p0) FROM \"dbo\".\"b\"")]
        public void 按位或_投影(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Select(o => o.Flags | 1));

            Assert.Equal(expected, actual);
        }

        /// <summary>
        /// <c>a &amp; (b | c)</c>：<c>|</c> 低于 <c>&amp;</c>，右操作数必须背包 ——
        /// 否则会渲染成 <c>a &amp; b | c</c>，被库解析成 <c>(a &amp; b) | c</c>（静默错值）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "SELECT [flags] & ([flags] | @p0) FROM [dbo].[b]")]
        [InlineData("PostgreSql", "SELECT \"flags\" & (\"flags\" | @p0) FROM \"dbo\".\"b\"")]
        [InlineData("MySql", "SELECT CAST(`flags` & CAST(`flags` | @p0 AS SIGNED) AS SIGNED) FROM `dbo`.`b`")]
        [InlineData("Sqlite", "SELECT \"flags\" & (\"flags\" | @p0) FROM \"dbo\".\"b\"")]
        // ★ P37：右操作数按 D185 抬一级 → Oracle 的 BITAND 第二个参数多一层括号。
        //   这不是多余 —— 同一个 R 还要参与展开式的 "L + R"，那里它位于 + 的右侧，必须背包；
        //   一个变量两处用，只能取交集（函数参数位置多一层无害）。
        [InlineData("Oracle", "SELECT BITAND(\"flags\", (\"flags\" + :p0 - BITAND(\"flags\", :p0))) FROM \"dbo\".\"b\"")]
        public void 按位与的右操作数是按位或_加括号(string dialectName, string expected)
        {
            string actual = Render(dialectName, x => x.Select(o => o.Flags & (o.Flags | 1)));

            Assert.Equal(expected, actual);
        }

        /// <summary>布尔 <c>&amp;</c> / <c>|</c> 仍走逻辑 And/Or（不是按位）。</summary>
        [Fact]
        public void 布尔与或_仍走逻辑()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<BoolProbe>()
                    .Where(x => (x.A & x.B) == true)
                    .Select(x => x.Id)
                    .ToRendered().Sql;

                // bool & bool 在谓词位翻成 `a = @p0 AND b = @p1` 形态（谓词化），不含 `&`。
                Assert.DoesNotContain("&", sql);
                Assert.Contains("AND", sql);
            }
        }

        /// <summary>布尔探针实体。</summary>
        [Table("bb", Schema = "dbo")]
        public class BoolProbe
        {
            /// <summary>主键。</summary>
            [Column(IsPrimary = true)]
            public int Id { get; set; }

            /// <summary>布尔列 A。</summary>
            [Column(Name = "a")]
            public bool A { get; set; }

            /// <summary>布尔列 B。</summary>
            [Column(Name = "b")]
            public bool B { get; set; }
        }
    }
}
