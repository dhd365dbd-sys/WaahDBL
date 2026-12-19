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
    /// V64：取模（C# 的 <c>%</c> 运算符）跨方言验收 —— 收口 D52「Oracle 取模静默生成非法 SQL」。
    /// <para>
    /// <b>问题</b>：<c>a % b</c> 在四家（SS / PG / MySQL / SQLite）都合法且与 C# 语义一致，
    /// 唯独 <b>Oracle 没有 <c>%</c> 运算符</b> —— 原渲染器却对五家统一输出 <c>%</c>，
    /// 于是在 Oracle 上静默生成非法 SQL（<c>ORA-00911</c>）。
    /// </para>
    /// <para>
    /// <b>修法（B 档：严格等价 C#）</b>：<see cref="OracleRenderer"/> 把 <c>a % b</c> 展开为
    /// <c>a - b*TRUNC(a / b)</c>。
    /// <b>为什么不是更简洁的 <c>MOD(a, b)</c></b>：Oracle 的 <c>MOD(n1,n2)</c> 官方定义是
    /// <c>n1 - n2*FLOOR(n1/n2)</c>（朝 −∞ 取整、<b>符号随除数</b>），
    /// 而 C# 的 <c>%</c> 等价于 <c>a - b*TRUNC(a/b)</c>（朝 0 取整、<b>符号随被除数</b>）。
    /// 二者只在负数上分岔：<c>MOD(-15,4)=1</c> 而 <c>-15%4=-3</c>。
    /// 若图省事写 <c>MOD</c>，等于把「Oracle 报语法错、当场可见」退化成「负数静默算错」——
    /// 违反不静默降级。
    /// </para>
    /// <para>
    /// ★ <b>展开式顶层是减法，所以括号与结合性是本文件真正的考点</b>：
    /// 减法左结合 ⇒ <c>a % b</c> 作为 <c>+</c> / <c>-</c> 的<b>右</b>操作数时必须加括号
    /// （否则 <c>x + a - b</c> 会被解析成 <c>(x + a) - b</c>）；
    /// 作为 <c>*</c> 的操作数时也须加括号（乘法级高于加法级）。
    /// 见 <see cref="Oracle_作加法右操作数_必须加括号"/>、
    /// <see cref="Oracle_作减法右操作数_必须加括号"/>、<see cref="Oracle_与乘同级_必须加括号"/>。
    /// </para>
    /// <para>
    /// ★ <b>与 <c>Sql.Func.Mod</c> 的分工</b>：<c>Sql.Func.Mod</c> 是「数据库原生取模函数」的映射，
    /// Oracle 上仍出 <c>MOD(a, b)</c>（<c>FLOOR</c> 语义），<b>本轮未改动</b> ——
    /// 见 <see cref="原生取模函数_五方言保持原样"/> 与 <see cref="Oracle_原生Mod作谓词_仍出MOD"/>。
    /// 要 C# 语义就用 <c>%</c> 运算符，要库原生函数就用 <c>Sql.Func.Mod</c>。
    /// </para>
    /// <para>
    /// <b>金样来源</b>：全部由真渲染器探针 <c>.probe/probe_modulo/</c> 产出后逐字抄录
    /// （见 <c>out_modulo.txt</c>）。四家那几格同时也是「零漂移」的证据。
    /// </para>
    /// </summary>
    public class ModuloRenderingTests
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

        private static string Render(string dialectName, Func<WaahDBLContext, string> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db);
            }
        }

        private static string RenderOracle(Func<WaahDBLContext, string> build)
        {
            return Render("Oracle", build);
        }

        private static int CountOf(string text, string token)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }
            return count;
        }

        // ───────── A 基本形态：五方言直译 ─────────

        [Theory]
        [InlineData("SqlServer", "[o].[qty] % @p0 AS [M]")]
        [InlineData("PostgreSql", "\"o\".\"qty\" % @p0 AS \"M\"")]
        [InlineData("MySql", "`o`.`qty` % @p0 AS `M`")]
        [InlineData("Oracle", "\"o\".\"qty\" - :p0 * TRUNC(\"o\".\"qty\" / :p0) AS \"M\"")]
        [InlineData("Sqlite", "\"o\".\"qty\" % @p0 AS \"M\"")]
        public void 取模_五方言直译(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty % 3 })
                .ToRendered().Sql);

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "[o].[Seq] % @p0 AS [M]")]
        [InlineData("PostgreSql", "\"o\".\"Seq\" % @p0 AS \"M\"")]
        [InlineData("MySql", "`o`.`Seq` % @p0 AS `M`")]
        [InlineData("Oracle", "\"o\".\"Seq\" - :p0 * TRUNC(\"o\".\"Seq\" / :p0) AS \"M\"")]
        [InlineData("Sqlite", "\"o\".\"Seq\" % @p0 AS \"M\"")]
        public void 取模_int列_五方言直译(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Seq % 2 })
                .ToRendered().Sql);

            Assert.Contains(expected, sql);
        }

        // ───────── B Oracle 展开式：括号与结合性（本文件的真正考点）─────────

        [Fact]
        public void Oracle_列模列_不加多余括号()
        {
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty % x.Qty })
                .ToRendered().Sql);

            Assert.Contains("\"o\".\"qty\" - \"o\".\"qty\" * TRUNC(\"o\".\"qty\" / \"o\".\"qty\") AS \"M\"", sql);
        }

        [Fact]
        public void Oracle_左子表达式_必须加括号()
        {
            // C#：(Qty + 1m) % 3m ⇒ 展开式左侧是加法，它在 `left / right` 的除数位必须显形
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = (x.Qty + 1m) % 3m })
                .ToRendered().Sql);

            Assert.Contains("(\"o\".\"qty\" + :p0) - :p1 * TRUNC((\"o\".\"qty\" + :p0) / :p1) AS \"M\"", sql);
        }

        [Fact]
        public void Oracle_右子表达式_必须加括号()
        {
            // C#：Qty % (Qty + 1m) ⇒ 右操作数是加法，既是减法的乘数项、又是除法的除数，必须加括号
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty % (x.Qty + 1m) })
                .ToRendered().Sql);

            Assert.Contains("\"o\".\"qty\" - (\"o\".\"qty\" + :p0) * TRUNC(\"o\".\"qty\" / (\"o\".\"qty\" + :p0)) AS \"M\"", sql);
        }

        [Fact]
        public void Oracle_嵌套取模_外层必须加括号()
        {
            // C#：Qty % 3m % 2m ⇒ 左结合，等于 (Qty % 3m) % 2m；外层展开式的左操作数是内层展开式
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty % 3m % 2m })
                .ToRendered().Sql);

            Assert.Contains(
                "(\"o\".\"qty\" - :p0 * TRUNC(\"o\".\"qty\" / :p0)) - :p1 * TRUNC((\"o\".\"qty\" - :p0 * TRUNC(\"o\".\"qty\" / :p0)) / :p1) AS \"M\"",
                sql);
        }

        [Fact]
        public void Oracle_与乘同级_必须加括号()
        {
            // ★ C#：Qty % 3m * 2m == (Qty % 3m) * 2m（% 与 * 同级、左结合）
            //   展开式顶层是减法（加法级），低于乘法级 ⇒ 必须加括号，
            //   否则 `qty - p0*TRUNC(...) * p1` 会被解析成 `-(p0*TRUNC(...)*p1)`，语义翻转。
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty % 3m * 2m })
                .ToRendered().Sql);

            Assert.Contains("(\"o\".\"qty\" - :p0 * TRUNC(\"o\".\"qty\" / :p0)) * :p1 AS \"M\"", sql);
        }

        [Fact]
        public void Oracle_作加法右操作数_必须加括号()
        {
            // ★ C#：Qty + Qty % 3m == Qty + (Qty % 3m)
            //   减法左结合 ⇒ 右侧的加法级子树若不加括号会变成 (qty + qty) - ...
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty + x.Qty % 3m })
                .ToRendered().Sql);

            Assert.Contains("\"o\".\"qty\" + (\"o\".\"qty\" - :p0 * TRUNC(\"o\".\"qty\" / :p0)) AS \"M\"", sql);
        }

        [Fact]
        public void Oracle_作减法右操作数_必须加括号()
        {
            // ★ C#：Qty - Qty % 3m == Qty - (Qty % 3m)
            //   不加括号会退化成 `qty - qty - p0*TRUNC(...)`，语义错。
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty - x.Qty % 3m })
                .ToRendered().Sql);

            Assert.Contains("\"o\".\"qty\" - (\"o\".\"qty\" - :p0 * TRUNC(\"o\".\"qty\" / :p0)) AS \"M\"", sql);
        }

        [Fact]
        public void Oracle_作比较左操作数_不加多余括号()
        {
            // 比较运算符优先级最低 ⇒ 展开式作其左操作数时不该加多余括号
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Where(x => x.Seq % 2 == 0)
                .Select(x => new { x.Seq })
                .ToRendered().Sql);

            Assert.Contains("WHERE \"o\".\"Seq\" - :p0 * TRUNC(\"o\".\"Seq\" / :p0) = :p1", sql);
        }

        // ───────── C 四家回归：不得漂移 ─────────

        [Theory]
        [InlineData("SqlServer", "WHERE [o].[Seq] % @p0 = @p1")]
        [InlineData("PostgreSql", "WHERE \"o\".\"Seq\" % @p0 = @p1")]
        [InlineData("MySql", "WHERE `o`.`Seq` % @p0 = @p1")]
        [InlineData("Sqlite", "WHERE \"o\".\"Seq\" % @p0 = @p1")]
        public void 取模谓词_四家保持原样(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<PpLotDetail>("o")
                .Where(x => x.Seq % 2 == 0)
                .Select(x => new { x.Seq })
                .ToRendered().Sql);

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "([o].[qty] + @p0) % @p1")]
        [InlineData("PostgreSql", "(\"o\".\"qty\" + @p0) % @p1")]
        [InlineData("MySql", "(`o`.`qty` + @p0) % @p1")]
        [InlineData("Sqlite", "(\"o\".\"qty\" + @p0) % @p1")]
        public void 取模_子表达式_四家保持原样(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<PpLotDetail>("o")
                .Select(x => new { M = (x.Qty + 1m) % 3m })
                .ToRendered().Sql);

            Assert.Contains(expected, sql);
        }

        // ───────── D 与 Sql.Func.Mod 的分工：本轮不动原生函数 ─────────

        [Theory]
        [InlineData("SqlServer", "([o].[qty] % @p0)")]
        [InlineData("PostgreSql", "MOD(\"o\".\"qty\", @p0)")]
        [InlineData("MySql", "MOD(`o`.`qty`, @p0)")]
        [InlineData("Oracle", "MOD(\"o\".\"qty\", :p0)")]
        [InlineData("Sqlite", "(\"o\".\"qty\" % @p0)")]
        public void 原生取模函数_五方言保持原样(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<PpLotDetail>("o")
                .Select(x => new { M = Sql.Func.Mod(x.Qty, 3m) })
                .ToRendered().Sql);

            Assert.Contains(expected, sql);
        }

        [Fact]
        public void Oracle_原生Mod作谓词_仍出MOD()
        {
            // ★ 运算符与原生函数在 Oracle 上给出**不同**的 SQL：
            //   `%` ⇒ a - b*TRUNC(a/b)（C# 语义）；`Sql.Func.Mod` ⇒ MOD(a, b)（库原生 FLOOR 语义）。
            //   这本就是「语言运算符」与「数据库函数映射」的分工，不是缺陷。
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Where(x => Sql.Func.Mod(x.Qty, 3m) == 0m)
                .Select(x => new { x.Qty })
                .ToRendered().Sql);

            Assert.Contains("WHERE MOD(\"o\".\"qty\", :p0) = :p1", sql);
        }

        // ───────── E 展开式不重复分配参数 ─────────

        [Fact]
        public void Oracle_展开式_同一占位符出现两次但参数只分配一次()
        {
            // 展开式里 `:p0` 被引用了两次（`left - …` 与 `TRUNC(left / …)`），
            // 但渲染时只取一次子片段 ⇒ 参数列表里只有一条。
            // 若实现改成"两侧各渲染一次"，这里就会冒出 :p1。
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty % 3 })
                .ToRendered().Sql);

            Assert.Equal(2, CountOf(sql, ":p0"));
            Assert.DoesNotContain(":p1", sql);
        }

        // ───────── F 相邻运算符不受影响 ─────────

        [Fact]
        public void Oracle_除法_不受取模收口影响()
        {
            string sql = RenderOracle(db => db.From<PpLotDetail>("o")
                .Select(x => new { M = x.Qty / 3m })
                .ToRendered().Sql);

            Assert.Contains("\"o\".\"qty\" / :p0 AS \"M\"", sql);
        }
    }
}
