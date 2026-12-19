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
    /// 结合性探针实体：三列整数，专门用来观察「右操作数的括号」。
    /// </summary>
    [Table("g", Schema = "dbo")]
    public class GroupingProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被减数 / 被除数 / 左操作数。</summary>
        [Column(Name = "a")]
        public int A { get; set; }

        /// <summary>中间操作数。</summary>
        [Column(Name = "b")]
        public int B { get; set; }

        /// <summary>右操作数。</summary>
        [Column(Name = "c")]
        public int C { get; set; }
    }

    /// <summary>
    /// <b>二元运算的结合性括号</b>（D185）。
    /// <para>
    /// <b>背景</b>：括号判定原本只有 <c>子优先级 &lt; 父优先级</c>，同级右操作数永不背包 ——
    /// <c>a - (b + c)</c> 会渲染成 <c>a - b + c</c>。五库真库探针（2026-11-09）实测
    /// <c>7 - (2 + 3)</c> 全部返回 <b>8</b>（应为 2），<c>WHERE a - (b + c) = 2</c> 返回 <b>0 行</b>：
    /// 这是<b>静默算错结果</b>，不是排版问题。
    /// </para>
    /// <para>
    /// <b>断言口径</b>：五方言逐字符金样。差异只在标识符引用符，故用 <see cref="Q"/> 拼期望值，
    /// 保证「五家只差引用符」这条承诺本身也被测到。
    /// </para>
    /// <para>
    /// ⚠️ <b>本文件只测括号</b>：<c>a * (b / c)</c> 这类写法在整数上还有「MySQL/Oracle 的
    /// <c>/</c> 是精确除法」（⚠️5 待拍项）—— 括号对了，值仍可能与 C# 不同。
    /// 那条分叉不在本文件断言范围内，故只出现在 <c>机械形态</c> 的金样里。
    /// </para>
    /// </summary>
    public class BinaryGroupingTests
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

        /// <summary>按方言引用一个标识符。<c>[x]</c> / <c>`x`</c> / <c>"x"</c>（Oracle 同为双引号）。</summary>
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

        /// <summary>整条 SQL：<c>SELECT &lt;body&gt; FROM "dbo"."g"</c>。</summary>
        private static string Sql(string dialectName, string body)
        {
            return "SELECT " + body + " FROM "
                + Q(dialectName, "dbo") + "." + Q(dialectName, "g");
        }

        /// <summary>
        /// 整数除法的写法（D186）：MySQL / Oracle 的 <c>/</c> 是精确除法，要补一层截断；
        /// 其余三家原生截断，文本不变。
        /// </summary>
        private static string Div(string dialectName, string left, string right)
        {
            switch (dialectName)
            {
                case "MySql":
                    return "TRUNCATE(" + left + " / " + right + ", 0)";
                case "Oracle":
                    return "TRUNC(" + left + " / " + right + ")";
                default:
                    return left + " / " + right;
            }
        }

        /// <summary>第一个参数的占位符：Oracle 是 <c>:p0</c>，其余四家是 <c>@p0</c>。</summary>
        private static string P(string dialectName)
        {
            return dialectName == "Oracle" ? ":p0" : "@p0";
        }

        /// <summary>渲染一条投影（<c>ToRendered()</c> = 机械形态：括号只由优先级推导）。</summary>
        private static string Render(
            string dialectName,
            Func<IFrom<GroupingProbe>, ITerminal<int>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<GroupingProbe>()).ToRendered().Sql;
            }
        }

        /// <summary>渲染一条投影（可读性形态：<c>ReadableParentheses = true</c>）。</summary>
        private static string RenderReadable(
            string dialectName,
            Func<IFrom<GroupingProbe>, ITerminal<int>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            options.Format = new SqlFormatOptions();
            options.Format.ReadableParentheses = true;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return Flatten(build(db.From<GroupingProbe>()).ToRenderedPretty().Sql);
            }
        }

        /// <summary>把多行 SQL 压成单行（去换行、压空格），只留括号结构用于断言。</summary>
        private static string Flatten(string sql)
        {
            string[] lines = sql.Split('\n');
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(line);
            }

            string flat = builder.ToString();
            while (flat.Contains("  "))
            {
                flat = flat.Replace("  ", " ");
            }

            return flat;
        }

        // ───────────────────── 必须背包（原本静默算错） ─────────────────────

        /// <summary><c>a - (b + c)</c>：同级右侧，减法不可结合 ⇒ 必须保留括号。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 减法_右嵌套加法_加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A - (o.B + o.C)));
            string expected = Sql(dialectName, Q(dialectName, "a") + " - ("
                + Q(dialectName, "b") + " + " + Q(dialectName, "c") + ")");

            Assert.Equal(expected, actual);
        }

        /// <summary><c>a - (b - c)</c>：减法自身也不可结合。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 减法_右嵌套减法_加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A - (o.B - o.C)));
            string expected = Sql(dialectName, Q(dialectName, "a") + " - ("
                + Q(dialectName, "b") + " - " + Q(dialectName, "c") + ")");

            Assert.Equal(expected, actual);
        }

        /// <summary><c>a / (b * c)</c>：除法不可结合，同级右侧必须背包。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 除法_右嵌套乘法_加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A / (o.B * o.C)));
            string expected = Sql(dialectName, Div(
                dialectName,
                Q(dialectName, "a"),
                "(" + Q(dialectName, "b") + " * " + Q(dialectName, "c") + ")"));

            Assert.Equal(expected, actual);
        }

        /// <summary><c>a / (b / c)</c>：右嵌套除法。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 除法_右嵌套除法_加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A / (o.B / o.C)));

            // 嵌套除法：每一个「整型相除」节点都要各自截断，于是在 MySQL / Oracle 上是
            // TRUNCATE(a / TRUNCATE(b / c, 0), 0) 这种嵌套形态；另三家仍是 a / (b / c)。
            string a = Q(dialectName, "a");
            string b = Q(dialectName, "b");
            string c = Q(dialectName, "c");
            string body;
            if (dialectName == "MySql")
            {
                body = "TRUNCATE(" + a + " / TRUNCATE(" + b + " / " + c + ", 0), 0)";
            }
            else if (dialectName == "Oracle")
            {
                body = "TRUNC(" + a + " / TRUNC(" + b + " / " + c + "))";
            }
            else
            {
                body = a + " / (" + b + " / " + c + ")";
            }

            string expected = Sql(dialectName, body);

            Assert.Equal(expected, actual);
        }

        /// <summary>
        /// <c>a * (b / c)</c>：实数上等价，但整数除法是截断的
        /// （<c>2 * (7 / 2)</c> = 6，而 <c>2 * 7 / 2</c> = 7）⇒ 仍背包。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 乘法_右嵌套除法_加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A * (o.B / o.C)));

            // 乘法的右操作数是除法：截断只包在除法那一层。
            // 另三家没有包装，函数调用以外的复合右操作数要按 D185 加括号（a * (b / c)）。
            string a = Q(dialectName, "a");
            string b = Q(dialectName, "b");
            string c = Q(dialectName, "c");
            string right;
            if (dialectName == "MySql")
            {
                right = "TRUNCATE(" + b + " / " + c + ", 0)";
            }
            else if (dialectName == "Oracle")
            {
                right = "TRUNC(" + b + " / " + c + ")";
            }
            else
            {
                right = "(" + b + " / " + c + ")";
            }

            string expected = Sql(dialectName, a + " * " + right);

            Assert.Equal(expected, actual);
        }

        /// <summary><c>a % (b + c)</c>：取模不可结合（Oracle 会展开成 <c>a - b*TRUNC(a/b)</c>）。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 取模_右嵌套加法_加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A % (o.B + o.C)));

            // Oracle 没有 % 运算符，展开成 `a - b * TRUNC(a / b)`（D119）——
            // 展开式里右操作数出现在乘法位与除数位，各自按更高一级背包。
            string expected;
            if (dialectName == "Oracle")
            {
                string group = "(" + Q(dialectName, "b") + " + " + Q(dialectName, "c") + ")";
                expected = Sql(dialectName, Q(dialectName, "a") + " - " + group
                    + " * TRUNC(" + Q(dialectName, "a") + " / " + group + ")");
            }
            else
            {
                expected = Sql(dialectName, Q(dialectName, "a") + " % ("
                    + Q(dialectName, "b") + " + " + Q(dialectName, "c") + ")");
            }

            Assert.Equal(expected, actual);
        }

        /// <summary>谓词里的同一形态：<c>WHERE a - (b + c) &gt; 0</c>。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 谓词_减法右嵌套加法_加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Where(o => o.A - (o.B + o.C) > 0).Select(o => o.Id));
            string expected = "SELECT " + Q(dialectName, "Id") + " FROM "
                + Q(dialectName, "dbo") + "." + Q(dialectName, "g") + " WHERE "
                + Q(dialectName, "a") + " - (" + Q(dialectName, "b") + " + "
                + Q(dialectName, "c") + ") > " + P(dialectName);

            Assert.Equal(expected, actual);
        }

        // ───────────────────── 不应背包（不许凭空加噪音） ─────────────────────

        /// <summary><c>a + (b - c)</c>：加法可结合，去括号逐字等价 ⇒ 不加。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 加法_右嵌套减法_不加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A + (o.B - o.C)));
            string expected = Sql(dialectName, Q(dialectName, "a") + " + "
                + Q(dialectName, "b") + " - " + Q(dialectName, "c"));

            Assert.Equal(expected, actual);
        }

        /// <summary><c>a + (b + c)</c>：加法可结合 ⇒ 平铺。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 加法_右嵌套加法_不加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A + (o.B + o.C)));
            string expected = Sql(dialectName, Q(dialectName, "a") + " + "
                + Q(dialectName, "b") + " + " + Q(dialectName, "c"));

            Assert.Equal(expected, actual);
        }

        /// <summary><c>a - b * c</c>：乘除优先级更高，天然先算 ⇒ 不加。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 减法_右嵌套乘法_不加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => o.A - o.B * o.C));
            string expected = Sql(dialectName, Q(dialectName, "a") + " - "
                + Q(dialectName, "b") + " * " + Q(dialectName, "c"));

            Assert.Equal(expected, actual);
        }

        /// <summary><c>(a - b) - c</c>：左结合，左侧同级恒安全 ⇒ 不加。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 减法_左嵌套减法_不加括号(string dialectName)
        {
            string actual = Render(dialectName, x => x.Select(o => (o.A - o.B) - o.C));
            string expected = Sql(dialectName, Q(dialectName, "a") + " - "
                + Q(dialectName, "b") + " - " + Q(dialectName, "c"));

            Assert.Equal(expected, actual);
        }

        // ───────────────────── 可读性形态（第二条渲染路径） ─────────────────────

        /// <summary>
        /// 可读性形态走的是另一条渲染路径（<c>RenderBinaryMinimal</c>）——
        /// 它同样按优先级判背包，故必须单独断言，否则改一条路径漏另一条。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 可读性形态_减法右嵌套加法_加括号(string dialectName)
        {
            string actual = RenderReadable(dialectName, x => x.Select(o => o.A - (o.B + o.C)));
            string expected = Sql(dialectName, Q(dialectName, "a") + " - ("
                + Q(dialectName, "b") + " + " + Q(dialectName, "c") + ")");

            Assert.Equal(expected, actual);
        }

        /// <summary>可读性形态下加法仍平铺（不许因为修结合性而加噪音）。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 可读性形态_加法右嵌套减法_不加括号(string dialectName)
        {
            string actual = RenderReadable(dialectName, x => x.Select(o => o.A + (o.B - o.C)));
            string expected = Sql(dialectName, Q(dialectName, "a") + " + "
                + Q(dialectName, "b") + " - " + Q(dialectName, "c"));

            Assert.Equal(expected, actual);
        }
    }
}
