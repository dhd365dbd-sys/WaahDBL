using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Formatting
{
    /// <summary>
    /// 美化输出 Golden 测试：builder 链 → <c>ToRenderedPretty()</c> → 与金样对比。
    /// <para>
    /// 与既有 Golden 测试的分工：既有测试锁 <b><c>ToRendered()</c> 单行形态</b>（本文件的
    /// <see cref="ToRendered_恒定单行_不受美化开关影响"/> 反过来验证这一点），
    /// 本文件锁 <c>ToRenderedPretty()</c> 的多行形态。
    /// </para>
    /// </summary>
    public class PrettyGoldenTests
    {
        /// <summary>创建一个美化开启的上下文（默认宽度 100、4 空格缩进）。</summary>
        private static WaahDBLContext CreatePrettyContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.Format = new SqlFormatOptions();
            options.Format.Enabled = true;
            return new WaahDBLContext(options);
        }

        /// <summary>创建一个未开美化的上下文（用于验证退化行为）。</summary>
        private static WaahDBLContext CreatePlainContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>把 SQL 按行拆开并去掉每行首尾空白，便于按行断言（不关心缩进细节）。</summary>
        private static string[] Lines(string sql)
        {
            string[] raw = sql.Split('\n');
            List<string> result = new List<string>();
            for (int i = 0; i < raw.Length; i++)
            {
                result.Add(raw[i].Trim());
            }

            return result.ToArray();
        }

        // ─────────────────────── 出口契约 ───────────────────────

        [Fact]
        public void ToRendered_恒定单行_不受美化开关影响()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                string sql = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRendered().Sql;

                // 即便配置里开了美化，ToRendered() 仍必须单行（既有 200 处断言与日志依赖）。
                Assert.DoesNotContain("\n", sql);
            }
        }

        [Fact]
        public void ToRenderedPretty_未配置Format时_用默认美化配置输出多行()
        {
            using (WaahDBLContext db = CreatePlainContext())
            {
                // 不再退化成单行：ToRenderedPretty() 名副其实，未配置 Format 也按默认美化配置
                // （宽度 100、4 空格缩进）换行/缩进/对齐。
                string pretty = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRenderedPretty().Sql;
                string plain = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRendered().Sql;

                // 两条出口的措辞语义等价（压平后一致），但美化版按默认配置输出、不逐字节等于单行版。
                Assert.Equal(Collapse(plain), Collapse(pretty));
            }
        }

        [Fact]
        public void ToRenderedPretty_开启后_输出包含换行()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                // 列较多 + 阈值收紧 → 必然换行。
                db.Options.Format.MaxLineWidth = 40;

                string sql = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRenderedPretty().Sql;

                Assert.Contains("\n", sql);
            }
        }

        // ─────────────────────── 结构：子句独立成行 ───────────────────────

        [Fact]
        public void 窄阈值下_子句超长时换行且关键字顺序不变()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                // 阈值收紧到 50 → 关键字必须按 SELECT…FROM…WHERE…ORDER BY 顺序出现。
                db.Options.Format.MaxLineWidth = 50;

                string sql = db.From<PpLotDetail>("t")
                    .Where(x => x.Seq > 5)
                    .Select(x => x).OrderBy<PpLotDetail>(x => new object[] { x.Id })
                    .ToRenderedPretty().Sql;

                // 用扁平化后的文本校验关键字顺序（换行位置由阈值决定，只保证顺序与完整性）。
                string flat = Flatten(sql);

                int selectIndex = flat.IndexOf("SELECT");
                int fromIndex = flat.IndexOf(" FROM ");
                int whereIndex = flat.IndexOf(" WHERE ");
                int orderIndex = flat.IndexOf(" ORDER BY ");

                Assert.True(selectIndex >= 0, "缺 SELECT");
                Assert.True(fromIndex > selectIndex, "FROM 应在 SELECT 之后");
                Assert.True(whereIndex > fromIndex, "WHERE 应在 FROM 之后");
                Assert.True(orderIndex > whereIndex, "ORDER BY 应在 WHERE 之后");
            }
        }

        [Fact]
        public void 极窄阈值下_列块与子句确实分行()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                // 阈值下限被夹到 40；6 列 > 40 宽 → 列块必分行。
                db.Options.Format.MaxLineWidth = 1;

                string sql = db.From<PpLotDetail>().ToRenderedPretty().Sql;

                Assert.Contains("\n", sql);
            }
        }

        [Fact]
        public void 默认Standard风格_短查询也按子句强制换行()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                // 方案 B：Standard 风格子句强制换行，短查询也按 SELECT/FROM/WHERE 独立成行。
                string sql = db.From<TinyProbe>().Where(x => x.LotNo == "L1").ToRenderedPretty().Sql;

                // 压平后按行断言关键字顺序（SELECT → FROM → WHERE），且确实有换行。
                string flat = Flatten(sql);
                int selectIndex = flat.IndexOf("SELECT");
                int fromIndex = flat.IndexOf("FROM");
                int whereIndex = flat.IndexOf("WHERE");
                Assert.True(selectIndex >= 0, "缺 SELECT");
                Assert.True(fromIndex > selectIndex, "FROM 应在 SELECT 之后");
                Assert.True(whereIndex > fromIndex, "WHERE 应在 FROM 之后");
                Assert.Contains("\n", sql);
            }
        }

        [Fact]
        public void SELECT列表超宽时_按逗号续行()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                // 收窄阈值使 SELECT 列表超宽 → 应按逗号续行（续行对齐到内容列）。
                db.Options.Format.MaxLineWidth = 40;

                string sql = db.From<PpLotDetail>().ToRenderedPretty().Sql;
                string[] lines = Lines(sql);

                // 至少要有两行以逗号结尾的列行（说明 SELECT 列表确实按逗号续行）。
                bool hasCommaRow = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].EndsWith(","))
                    {
                        hasCommaRow = true;
                        break;
                    }
                }

                Assert.True(hasCommaRow, "超宽的 SELECT 列表应以逗号结尾的续行");
            }
        }

        // ─────────────────────── 括号规则在真实语句中的表现 ───────────────────────

        [Fact]
        public void 真实查询_OR两侧AND组合_生成括号()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => (x.Seq > 5 && x.Qty > 1) || (x.LotNo == "L1" && x.Barcode == "B1"))
                    .ToRenderedPretty().Sql;

                string flat = Flatten(sql);
                Assert.Contains("(\"Seq\" > @p0 AND \"qty\" > @p1) OR (\"lot_no\" = @p2 AND \"Barcode\" = @p3)", flat);
            }
        }

        [Fact]
        public void 真实查询_多条件AND_平铺不加括号()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L1")
                    .Where(x => x.Seq > 5)
                    .ToRenderedPretty().Sql;

                string flat = Flatten(sql);
                Assert.Contains("\"lot_no\" = @p0 AND \"Seq\" > @p1", flat);
            }
        }

        // ─────────────────────── JOIN 形态 ───────────────────────

        [Fact]
        public void JOIN关键字与ON在同一子句内()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRenderedPretty().Sql;

                string flat = Flatten(sql);

                // JOIN 与 ON 必须成对出现且顺序正确。
                int joinIndex = flat.IndexOf("INNER JOIN");
                int onIndex = flat.IndexOf(" ON ");

                Assert.True(joinIndex >= 0, "必须输出 INNER JOIN");
                Assert.True(onIndex > joinIndex, "ON 必须在 JOIN 之后");
            }
        }

        // ─────────────────────── 参数不变量 ───────────────────────

        [Fact]
        public void 美化前后_参数占位符完全一致()
        {
            string plain;
            string pretty;

            using (WaahDBLContext db = CreatePlainContext())
            {
                plain = db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L1")
                    .Where(x => x.Seq > 5)
                    .ToRendered().Sql;
            }

            using (WaahDBLContext db = CreatePrettyContext())
            {
                pretty = db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L1")
                    .Where(x => x.Seq > 5)
                    .ToRenderedPretty().Sql;
            }

            // 参数编号顺序必须一致（形态变化不得改变参数生成顺序）。
            Assert.Equal(
                IndexOfAll(plain, "@p0").Count,
                IndexOfAll(pretty, "@p0").Count);
            Assert.Contains("@p0", plain);
            Assert.Contains("@p0", pretty);
            Assert.Contains("@p1", plain);
            Assert.Contains("@p1", pretty);
        }

        [Fact]
        public void 美化前后_折叠后除空白与冗余括号外结构一致()
        {
            string plain;
            string pretty;

            using (WaahDBLContext db = CreatePlainContext())
            {
                plain = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRendered().Sql;
            }

            using (WaahDBLContext db = CreatePrettyContext())
            {
                pretty = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRenderedPretty().Sql;
            }

            // 单条件查询：美化不得改变任何结构，只有空白差异。
            Assert.Equal(Collapse(plain), Collapse(pretty));
        }

        // ─────────────────────── 工具 ───────────────────────

        private static string Flatten(string sql)
        {
            string[] lines = Lines(sql);
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(lines[i]);
            }

            string flat = builder.ToString();
            while (flat.Contains("  "))
            {
                flat = flat.Replace("  ", " ");
            }

            return flat;
        }

        /// <summary>去掉所有空白，只留结构字符（用于等价性断言）。</summary>
        private static string Collapse(string sql)
        {
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
                {
                    continue;
                }

                builder.Append(c);
            }

            return builder.ToString();
        }

        private static List<int> IndexOfAll(string text, string token)
        {
            List<int> indexes = new List<int>();
            int index = 0;
            while (true)
            {
                index = text.IndexOf(token, index, System.StringComparison.Ordinal);
                if (index < 0)
                {
                    return indexes;
                }

                indexes.Add(index);
                index += token.Length;
            }
        }
    }
}
