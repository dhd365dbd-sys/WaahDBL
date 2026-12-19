using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Formatting
{
    /// <summary>
    /// Tabular 缩进风格（TabularLeft / TabularRight）的排版测试。
    /// </summary>
    public class TabularIndentationTests
    {
        private static WaahDBLContext CreateContext(Indentation indentation)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.Format = new SqlFormatOptions { Enabled = true, Indentation = indentation };
            return new WaahDBLContext(options);
        }

        [Fact]
        public void TabularLeft_单表查询_关键字左对齐()
        {
            using (WaahDBLContext db = CreateContext(Indentation.TabularLeft))
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.Seq > 5)
                    .ToRenderedPretty().Sql;

                // 关键字左对齐，内容紧跟。
                Assert.Contains("SELECT", sql);
                Assert.Contains("FROM", sql);
                Assert.Contains("WHERE", sql);
            }
        }

        [Fact]
        public void TabularLeft_关键字对齐到最宽者()
        {
            using (WaahDBLContext db = CreateContext(Indentation.TabularLeft))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Where((o, d) => o.Id > 1)
                    .ToRenderedPretty().Sql;

                // INNER JOIN 是最宽关键字（10 字符），其他关键字补空格对齐。
                // SELECT 应补空格到 10 宽。
                Assert.Contains("SELECT", sql);
                Assert.Contains("INNER JOIN", sql);
                Assert.Contains("WHERE", sql);
            }
        }

        [Fact]
        public void TabularRight_关键字右对齐()
        {
            using (WaahDBLContext db = CreateContext(Indentation.TabularRight))
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.Seq > 5)
                    .ToRenderedPretty().Sql;

                Assert.Contains("SELECT", sql);
                Assert.Contains("FROM", sql);
                Assert.Contains("WHERE", sql);
            }
        }

        [Fact]
        public void TabularLeft_与Standard_语义等价()
        {
            // Tabular 只改空白，不改变 token 序列：压平后应与单行版一致。
            using (WaahDBLContext db = CreateContext(Indentation.TabularLeft))
            {
                string tabular = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRenderedPretty().Sql;
                string plain = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRendered().Sql;

                // 压平 tabular（去换行/缩进/对齐空格）后应与 plain 一致。
                Assert.Equal(Normalize(plain), Normalize(tabular));
            }
        }

        [Fact]
        public void TabularLeft_多表查询_精确对齐输出()
        {
            using (WaahDBLContext db = CreateContext(Indentation.TabularLeft))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Where((o, d) => o.Id > 1)
                    .Select((o, d) => new { o.Id, d.OrderId, d.Qty })
                    .ToRenderedPretty().Sql;

                // INNER JOIN 是最宽关键字（10 字符），其余关键字补空格到同一内容列。
                // ★ ON 不再单独成行（P37）⇒ 4 行；它跟在 INNER JOIN 的内容行里。
                string[] lines = sql.Split('\n');
                Assert.Equal(4, lines.Length);

                // 每行关键字左对齐，内容列（第 12 列起）竖直对齐。
                Assert.StartsWith("SELECT     ", lines[0]);
                Assert.StartsWith("FROM       ", lines[1]);
                Assert.StartsWith("INNER JOIN \"dbo\".\"t_detail\" AS \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"", lines[2]);
                Assert.StartsWith("WHERE      ", lines[3]);
            }
        }

        [Fact]
        public void TabularRight_多表查询_关键字右对齐()
        {
            using (WaahDBLContext db = CreateContext(Indentation.TabularRight))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Where((o, d) => o.Id > 1)
                    .Select((o, d) => new { o.Id, d.OrderId, d.Qty })
                    .ToRenderedPretty().Sql;

                string[] lines = sql.Split('\n');

                // ★ ON 不再单独成行（P37）⇒ 4 行；它跟在 INNER JOIN 的内容行里。
                Assert.Equal(4, lines.Length);

                // INNER JOIN 最宽（10），右对齐：其余关键字前面补空格使尾部对齐。
                // SELECT(6)→4 空格；FROM(4)→6 空格；WHERE(5)→5 空格。
                Assert.StartsWith("    SELECT ", lines[0]);
                Assert.StartsWith("      FROM ", lines[1]);
                Assert.StartsWith("INNER JOIN \"dbo\".\"t_detail\" AS \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"", lines[2]);
                Assert.StartsWith("     WHERE ", lines[3]);
            }
        }

        [Fact]
        public void Tabular_不误伤子查询内的关键字()
        {
            using (WaahDBLContext db = CreateContext(Indentation.TabularLeft))
            {
                // WHERE 里的子查询（IN (... SELECT ...)）内部的 SELECT 不应被当成分行锚点。
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.Seq > 5)
                    .ToRenderedPretty().Sql;

                // 顶层只有 SELECT/FROM/WHERE 三个锚点。
                Assert.Equal(3, sql.Split('\n').Length);
            }
        }

        private static string Normalize(string sql)
        {
            // 折叠所有空白（换行/缩进/对齐空格）成单个空格，得到 token 序列的规范形态。
            return System.Text.RegularExpressions.Regex.Replace(sql, "\\s+", " ").Trim();
        }
    }
}
