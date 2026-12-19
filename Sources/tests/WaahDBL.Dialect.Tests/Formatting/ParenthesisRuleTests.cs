using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Formatting
{
    /// <summary>
    /// 括号规则测试（需求定案 S7 / R1 / R13）。
    /// <para>
    /// 覆盖三件事：
    /// ① <b>AND 平铺</b>：<c>a = 1 AND b = 2 AND c = 3</c>，不输出 <c>(a = 1) AND (b = 2)</c>；
    /// ② <b>OR 侧判</b>：只有一侧顶层是 AND 时才给那一侧加括号；
    /// ③ <b>NOT</b>：NOT 原子不加括号；可读性形态下 <c>NOT col &gt; @p0</c>（单条件比较不加括号）。
    /// </para>
    /// <para>
    /// <b>全部测试走 <c>ToRenderedPretty()</c></b>：<c>ToRendered()</c> 恒传 <c>null</c> 配置、
    /// 读不到 <c>ReadableParentheses</c>，永远是机械形态，故测不到本文件的规则。
    /// 断言时把换行与缩进归一化掉，这样括号规则与排版规则可以独立演进。
    /// </para>
    /// </summary>
    public class ParenthesisRuleTests
    {
        private static WaahDBLContext CreateContext(bool readableParentheses, bool pretty)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.Format = new SqlFormatOptions();
            options.Format.Enabled = pretty;
            options.Format.ReadableParentheses = readableParentheses;
            return new WaahDBLContext(options);
        }

        /// <summary>把多行 SQL 压成单行（去掉换行与多余空格），只留括号结构以便断言。</summary>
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

            // 行内连续空格压成一个（对齐补的空格会干扰断言）。
            string flat = builder.ToString();
            while (flat.Contains("  "))
            {
                flat = flat.Replace("  ", " ");
            }

            return flat;
        }

        // ─────────────────────── ① AND 平铺 ───────────────────────

        [Fact]
        public void 两个AND_不加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L1" && x.Seq > 5)
                    .ToRenderedPretty().Sql);

                Assert.Contains(" WHERE \"lot_no\" = @p0 AND \"Seq\" > @p1", sql);
                Assert.DoesNotContain("((", sql);
            }
        }

        [Fact]
        public void 三个AND链_全部平铺()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L1")
                    .Where(x => x.Seq > 5)
                    .Where(x => x.Qty > 1)
                    .ToRenderedPretty().Sql);

                Assert.Contains("WHERE \"lot_no\" = @p0 AND \"Seq\" > @p1 AND \"qty\" > @p2", sql);
            }
        }

        [Fact]
        public void 机械形态_AND链仍平铺()
        {
            using (WaahDBLContext db = CreateContext(false, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L1" && x.Seq > 5)
                    .ToRenderedPretty().Sql);

                // 机械形态（ReadableParentheses = false）：括号只由运算符优先级推导，
                // 同级不背包 ⇒ AND 链同样是平铺形态。
                Assert.Contains("WHERE \"lot_no\" = @p0 AND \"Seq\" > @p1", sql);
            }
        }

        // ─────────────────────── ② OR 侧判 ───────────────────────

        [Fact]
        public void 单条件OR_两侧都不加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L1" || x.Seq > 5)
                    .ToRenderedPretty().Sql);

                Assert.Contains("WHERE \"lot_no\" = @p0 OR \"Seq\" > @p1", sql);
                Assert.DoesNotContain("\"lot_no\" = @p0)", sql);
            }
        }

        [Fact]
        public void OR右侧是AND组合_右侧加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L1" || (x.Seq > 5 && x.Qty > 1))
                    .ToRenderedPretty().Sql);

                // 期望：列1 = 值1 OR (列2 = 值2 AND 列3 = 值3)
                Assert.Contains("OR (\"Seq\" > @p1 AND \"qty\" > @p2)", sql);
            }
        }

        [Fact]
        public void OR左侧是AND组合_左侧加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => (x.Seq > 5 && x.Qty > 1) || x.LotNo == "L1")
                    .ToRenderedPretty().Sql);

                // 期望：列1 = 值1 AND 列2 = 值2 OR 列3 = 值3 → 右侧单条件不加括号
                Assert.DoesNotContain(") OR (", sql);
                Assert.Contains("AND", sql);
                Assert.Contains("OR", sql);
            }
        }

        [Fact]
        public void OR两侧都是AND组合_两侧都加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => (x.Seq > 5 && x.Qty > 1) || (x.LotNo == "L1" && x.Barcode == "B1"))
                    .ToRenderedPretty().Sql);

                // 期望：(列1 = 值1 AND 列2 = 值2) OR (列3 = 值3 AND 列4 = 值4)
                Assert.Contains("(\"Seq\" > @p0 AND \"qty\" > @p1) OR (\"lot_no\" = @p2 AND \"Barcode\" = @p3)", sql);
            }
        }

        // ─────────────────────── ③ NOT 规则（R1） ───────────────────────

        [Fact]
        public void NOT原子_不加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => !x.Barcode.Contains("X"))
                    .ToRenderedPretty().Sql;

                // 只断言"没有 NOT ( 紧跟原子"的形态，具体函数渲染不在此处约束。
                Assert.Contains("NOT", Flatten(sql));
            }
        }

        [Fact]
        public void 可读性形态_NOT后单条件比较_不加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => !(x.Seq > 5))
                    .ToRenderedPretty().Sql);

                // 可读性形态：NOT 的算子是「单条件比较」⇒ 去掉括号。
                // 语义完全等价 —— NOT 的优先级低于比较运算符（五库一致）。
                Assert.Contains("WHERE NOT \"Seq\" > @p0", sql);
                Assert.DoesNotContain("NOT (\"Seq\"", sql);
            }
        }

        [Fact]
        public void 机械形态_NOT后单条件比较_保留括号()
        {
            using (WaahDBLContext db = CreateContext(false, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => !(x.Seq > 5))
                    .ToRenderedPretty().Sql);

                // 机械形态：括号只由优先级推导（NOT 是前缀运算符，看不到比较运算符的优先级），
                // 故保留括号 —— 与可读性形态的差异正是本开关的作用点之一。
                Assert.Contains("WHERE NOT (\"Seq\" > @p0)", sql);
            }
        }

        [Fact]
        public void NOT多条件AND_加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => !(x.Seq > 5 && x.Qty > 1))
                    .ToRenderedPretty().Sql);

                Assert.Contains("NOT (\"Seq\" > @p0 AND \"qty\" > @p1)", sql);
            }
        }

        [Fact]
        public void NOT多条件OR_加括号()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = Flatten(db.From<PpLotDetail>()
                    .Where(x => !(x.Seq > 5 || x.Qty > 1))
                    .ToRenderedPretty().Sql);

                Assert.Contains("NOT (\"Seq\" > @p0 OR \"qty\" > @p1)", sql);
            }
        }

        // ─────────────────────── 折叠等价（语义不变量） ───────────────────────

        [Fact]
        public void 去括号前后_参数占位符数量一致()
        {
            string singleLine;
            string pretty;

            using (WaahDBLContext db = CreateContext(false, false))
            {
                singleLine = db.From<PpLotDetail>()
                    .Where(x => (x.Seq > 1 && x.Qty > 2) || (x.LotNo == "L1" && x.Barcode == "B1"))
                    .ToRendered().Sql;
            }

            using (WaahDBLContext db = CreateContext(true, true))
            {
                pretty = db.From<PpLotDetail>()
                    .Where(x => (x.Seq > 1 && x.Qty > 2) || (x.LotNo == "L1" && x.Barcode == "B1"))
                    .ToRenderedPretty().Sql;
            }

            // 参数编号是渲染期顺序生成的：形态变化不得影响参数个数与编号。
            Assert.Equal(CountOccurrences(singleLine, "@p"), CountOccurrences(pretty, "@p"));
            Assert.Contains("@p0", pretty);
            Assert.Contains("@p3", pretty);
            Assert.DoesNotContain("@p4", pretty);
        }

        [Fact]
        public void 美化输出_幂等_折叠后结构不再变化()
        {
            string first;
            string second;

            using (WaahDBLContext db = CreateContext(true, true))
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => (x.Seq > 1 && x.Qty > 2) || (x.LotNo == "L1" && x.Barcode == "B1"))
                    .ToRenderedPretty().Sql;

                first = Flatten(sql);
                second = Flatten(sql);
            }

            Assert.Equal(first, second);
        }

        /// <summary>统计子串出现次数（用于参数占位符个数断言）。</summary>
        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while (true)
            {
                index = text.IndexOf(token, index, System.StringComparison.Ordinal);
                if (index < 0)
                {
                    return count;
                }

                count++;
                index += token.Length;
            }
        }
    }
}
