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
    /// <c>Sql.Func.Substring</c> 的<b>下标语义</b>（D211）：1 起算，且越界下标构建期否决。
    /// <para>
    /// 为什么「越界」值得一条专门的用例：真库实测它<b>不是差一位</b>，而是<b>五家给出不同字符串</b> ——
    /// <c>start = 0</c> 时 MySQL <c>''</c>、Oracle <c>'ABC'</c>、SQLite / PG <c>'AB'</c>；
    /// 负数时三家 <c>'F'</c>、PG <c>'A'</c>；<c>length = 0</c> 时 Oracle <c>NULL</c>、其余 <c>''</c>。
    /// 这种差异没有任何「正确写法」可翻，只能在构建期拦下来。
    /// </para>
    /// </summary>
    public class SubstringIndexTests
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

        // ───────────────── 合法下标：五家照常渲染 ─────────────────

        [Theory]
        [InlineData("SqlServer", "SUBSTRING(")]
        [InlineData("PostgreSql", "SUBSTRING(")]
        [InlineData("MySql", "SUBSTRING(")]
        [InlineData("Oracle", "SUBSTR(")]
        [InlineData("Sqlite", "SUBSTR(")]
        public void 合法下标_五方言照常渲染(string dialectName, string expected)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                string sql = db.From<PpLotDetail>()
                    .Select(x => new { V = Sql.Func.Substring(x.LotNo, 1, 3) })
                    .ToRendered().Sql;

                Assert.Contains(expected, sql);

                // 起点/长度以参数形式落地（值位置一律参数化，见 D178）。
                Assert.Contains("@p", sql.Replace(":p", "@p"));
            }
        }

        // ───────────────── 越界下标：构建期否决 ─────────────────

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 起点为0_构建期否决(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .Select(x => new { V = Sql.Func.Substring(x.LotNo, 0, 3) })
                        .ToRendered();
                });

                Assert.Contains("1 起算", error.Message);
                Assert.Contains("startOneBased", error.Message);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("Oracle")]
        public void 起点为负数_构建期否决(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .Select(x => new { V = Sql.Func.Substring(x.LotNo, -1, 3) })
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void 起点为闭包变量0_同样否决()
        {
            // 与 D186 / D202 / D203 同一口径：常量、闭包变量、只读字段都算「构建期可求出」。
            int start = 0;

            using (WaahDBLContext db = Ctx("SqlServer"))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .Select(x => new { V = Sql.Func.Substring(x.LotNo, start, 3) })
                        .ToRendered();
                });
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("MySql")]
        public void 长度为0_构建期否决(string dialectName)
        {
            // length = 0 的坑：Oracle 给 NULL，其余给 ''。要空串请直接写 ""。
            using (WaahDBLContext db = Ctx(dialectName))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .Select(x => new { V = Sql.Func.Substring(x.LotNo, 1, 0) })
                        .ToRendered();
                });

                Assert.Contains("长度", error.Message);
            }
        }

        // ───────────────── 无法在构建期得知的起点：放行 ─────────────────

        [Fact]
        public void 起点来自列_构建期无从得知_放行()
        {
            // 这条钉的是「守卫的边界」：只拦能求出的值，不能顺手把动态用法也堵死。
            // （运行期真出现 0 时，差异仍在 —— 文档里写明由调用方承担。）
            using (WaahDBLContext db = Ctx("SqlServer"))
            {
                string sql = db.From<PpLotDetail>()
                    .Select(x => new { V = Sql.Func.Substring(x.LotNo, x.Seq, 3) })
                    .ToRendered().Sql;

                Assert.Contains("SUBSTRING(", sql);
            }
        }
    }
}
