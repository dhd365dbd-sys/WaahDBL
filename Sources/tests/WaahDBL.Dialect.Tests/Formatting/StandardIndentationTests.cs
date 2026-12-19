using WaahDBL.Dialect;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Formatting
{
    /// <summary>
    /// Standard 缩进风格（子句关键字独占行、内容缩进）的排版测试。
    /// <para>
    /// V68 方案 B：Standard 与 Tabular 统一走 <c>SqlReformatter</c> 重排版，
    /// 本类锁定 Standard 的精确输出形态（关键字独占行 + 内容缩进 + 大小写 + 续行）。
    /// </para>
    /// </summary>
    public class StandardIndentationTests
    {
        private static WaahDBLContext CreateContext(Indentation indentation = Indentation.Standard)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.Format = new SqlFormatOptions { Enabled = true, Indentation = indentation };
            return new WaahDBLContext(options);
        }

        [Fact]
        public void Standard_多表JOIN_子句关键字独占行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Where((o, d) => o.Id > 1)
                    .Select((o, d) => new { o.Id, d.OrderId, d.Qty })
                    .ToRenderedPretty().Sql;

                string[] lines = sql.Split('\n');

                // SELECT / FROM / INNER JOIN / WHERE 各自独占行，共 8 行（4 关键字 + 4 内容）。
                // ★ <b>ON 不单独成行</b>（P37）：它属于 INNER JOIN，不是与 FROM 平级的子句 ——
                //   单独拎到行首会让读者以为它们同级。它现在跟在 JOIN 的内容行里。
                Assert.Equal(8, lines.Length);
                Assert.Equal("SELECT", lines[0]);
                Assert.Equal("    \"o\".\"Id\", \"d\".\"order_id\" AS \"OrderId\", \"d\".\"qty\" AS \"Qty\"", lines[1]);
                Assert.Equal("FROM", lines[2]);
                Assert.Equal("    \"dbo\".\"t_order\" AS \"o\"", lines[3]);
                Assert.Equal("INNER JOIN", lines[4]);
                Assert.Equal("    \"dbo\".\"t_detail\" AS \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"", lines[5]);
                Assert.Equal("WHERE", lines[6]);
                Assert.Equal("    \"o\".\"Id\" > @p0", lines[7]);
            }
        }

        /// <summary>
        /// <b><c>SELECT DISTINCT</c> 必须原子化</b>（P37）：<c>DISTINCT</c> 属于 <c>SELECT</c>，
        /// 不是与它平级的子句。之前它在锚点清单里，于是被拆成 <c>SELECT</c> / <c>DISTINCT</c> 两行。
        /// </summary>
        [Fact]
        public void Standard_SELECT_DISTINCT_原子化不拆()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<TinyProbe>()
                    .Select(x => new { x.LotNo })
                    .Distinct()
                    .ToRenderedPretty().Sql;

                string[] lines = sql.Split('\n');

                Assert.Equal("SELECT DISTINCT", lines[0]);
                Assert.DoesNotContain("DISTINCT", lines[1]);
            }
        }

        /// <summary>
        /// <b><c>NULLS FIRST</c> 属于排序键、不属于 <c>ORDER BY</c> 这个子句</b>（P37）。
        /// <para>
        /// 它曾在锚点清单里 ⇒ 被拎到下一行行首，看起来和 <c>ORDER BY</c> 平级、
        /// 与它修饰的那个键分家。现在它留在这条键所在的内容行里。
        /// </para>
        /// <para>用 PostgreSQL 是因为只有它（及 Oracle/SQLite）把 <c>NULLS FIRST</c> 原生写进 SQL。</para>
        /// </summary>
        [Fact]
        public void Standard_NULLS_FIRST_与被排序键同一行()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.Format = new SqlFormatOptions { Enabled = true, Indentation = Indentation.Standard };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<TinyProbe>("t")
                    .Select(x => x)
                    .OrderBy<TinyProbe>(x => new object[] { x.LotNo.Asc(NullPosition.First) })
                    .ToRenderedPretty().Sql;

                string[] lines = sql.Split('\n');

                int orderBy = System.Array.IndexOf(lines, "ORDER BY");
                Assert.True(orderBy >= 0, "应有一行只写 ORDER BY，实际输出：" + sql);

                // ★ 键与 NULLS FIRST 同在一行；它不该自己占一行。
                Assert.Contains("NULLS FIRST", lines[orderBy + 1]);
                Assert.DoesNotContain("NULLS FIRST", lines);
            }
        }

        [Fact]
        public void Standard_复合关键字INNER_JOIN_原子化不拆()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRenderedPretty().Sql;

                // INNER JOIN 作为原子关键字独占一行，不拆成 INNER + JOIN 两行。
                Assert.Contains("\nINNER JOIN\n", sql);
                Assert.DoesNotContain("\nINNER\n", sql);
            }
        }

        [Fact]
        public void Standard_与Tabular_语义等价()
        {
            // Standard 只改空白，不改变 token 序列：压平后应与单行版一致。
            using (WaahDBLContext db = CreateContext())
            {
                string standard = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRenderedPretty().Sql;
                string plain = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRendered().Sql;

                Assert.Equal(Normalize(plain), Normalize(standard));
            }
        }

        [Fact]
        public void Standard_KeywordCase_Lower_关键字转小写且独占行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Options.Format.KeywordCase = KeywordCase.Lower;

                string sql = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRenderedPretty().Sql;

                // 关键字转小写，且仍独占行。
                Assert.StartsWith("select\n", sql);
                Assert.Contains("\nfrom\n", sql);
                Assert.Contains("\nwhere\n", sql);
                Assert.DoesNotContain("SELECT", sql);
            }
        }

        private static string Normalize(string sql)
        {
            return System.Text.RegularExpressions.Regex.Replace(sql, "\\s+", " ").Trim();
        }
    }
}
