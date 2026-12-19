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
    /// 值级语义差异的<b>渲染形态</b>（D208）——配套的真库值断言在
    /// <c>06-Functions/10-ValueEdgeCasesTests</c>。
    /// <para>
    /// 这里钉的是「修复手段必须<b>只</b>落在声明的方言上」：
    /// </para>
    /// <list type="bullet">
    /// <item>SQL Server 的 <c>LEN</c> 不数尾随空格 ⇒ 渲染成 <c>(LEN(x + '|') - 1)</c>；
    /// 其余四家保持 <c>LENGTH(x)</c> / <c>CHAR_LENGTH(x)</c>，一个字符都不许多。</item>
    /// <item>SQL Server 的 <c>AVG(int)</c> 返回 int ⇒ 整型实参补 <c>* 1.0</c>；
    /// decimal 实参**不许**补（补了会让 SQL 变脏，且掩盖真实意图）。</item>
    /// </list>
    /// <para>
    /// 两条都遵守同一条纪律：<b>只在能力位/方言自身声明的差异上动手，不搞全局改写</b>。
    /// </para>
    /// </summary>
    public class ValueEdgeRenderingTests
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

        private static WaahDBLContext Ctx(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        private static string Render(string dialectName, Func<WaahDBLContext, string> body)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                return body(db);
            }
        }

        // ───────────────────── ② Length：只有 SQL Server 加哨兵 ─────────────────────

        [Fact]
        public void SqlServer_Length_用哨兵保住尾随空格()
        {
            string sql = Render("SqlServer", delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>().Select(x => new { L = x.LotNo.Length }).ToRendered().Sql;
            });

            Assert.Contains("LEN(", sql);
            Assert.Contains("+ '|') - 1", sql);
        }

        [Theory]
        [InlineData("PostgreSql", "LENGTH(")]
        [InlineData("MySql", "CHAR_LENGTH(")]
        [InlineData("Oracle", "LENGTH(")]
        [InlineData("Sqlite", "LENGTH(")]
        public void 其余四家_Length_不加哨兵(string dialectName, string expected)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>().Select(x => new { L = x.LotNo.Length }).ToRendered().Sql;
            });

            Assert.Contains(expected, sql);

            // 哨兵是 SQL Server 专属补丁：漏到别家就说明「按方言名分支」写错了位置。
            Assert.DoesNotContain("'|'", sql);
        }

        [Fact]
        public void SqlServer_Length在算术里_整体带括号()
        {
            // 修复把单个函数替换成「减法表达式」，若不加括号，`2 * Length(x)` 会变成
            // `2 * LEN(x + '|') - 1` —— 优先级一变结果就错。这条钉住括号。
            string sql = Render("SqlServer", delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .Select(x => new { V = 2 * x.LotNo.Length })
                    .ToRendered().Sql;
            });

            Assert.Contains("(LEN(", sql);
            Assert.Contains("+ '|') - 1)", sql);
        }

        // ───────────────────── ① AVG：只有整型实参才提升 ─────────────────────

        [Fact]
        public void SqlServer_整数列Avg补乘1点0()
        {
            string sql = Render("SqlServer", delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, A = Sql.Avg(x.Seq), F = Sql.AvgIf(x.Seq, x.Seq > 0) })
                    .ToRendered().Sql;
            });

            Assert.Contains("* 1.0", sql);
        }

        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 其余四家_整数列Avg不补乘(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, A = Sql.Avg(x.Seq) })
                    .ToRendered().Sql;
            });

            Assert.DoesNotContain("* 1.0", sql);
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void decimal列的Avg_五家都不补乘(string dialectName)
        {
            // decimal 列在五家本来就返回小数；补 `* 1.0` 只会让 SQL 变脏，
            // 也说明「整型判定」退化成了「只要是数值族就补」。
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<PpLotDetail>()
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, A = Sql.Avg(x.Qty) })
                    .ToRendered().Sql;
            });

            Assert.DoesNotContain("* 1.0", sql);
        }
    }
}
