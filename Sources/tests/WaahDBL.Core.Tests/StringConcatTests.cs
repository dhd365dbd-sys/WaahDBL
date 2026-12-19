using System;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>C# 的 <c>+</c> 被正确分流</b>：字符串拼接 → <c>CONCAT</c>，数值加法 → <c>+</c>。
    /// <para>
    /// <b>为什么这是一条 P0 用例</b>：表达式树里 <c>x.Name + "-" + x.Name</c>（拼接）与
    /// <c>x.Qty + 1</c>（加法）<b>同为 <c>ExpressionType.Add</c> 节点</b>，直译成 SQL 的
    /// <c>+</c> 只有 SQL Server 恰好也当拼接 —— 另四家两死两伤：
    /// PostgreSQL 报 <c>42883: operator does not exist: text + unknown</c>、
    /// Oracle 报 <c>ORA-01722</c>，而 <b>MySQL / SQLite 静默按数值加法算出 0</b>
    /// （不报错、结果是错的）。那是全库唯一一处会静默产出<b>错误结果</b>的翻译路径。
    /// </para>
    /// <para>
    /// 这一层钉的是<b>翻译形态</b>（SQL 文本 + 常量是否仍参数化）；
    /// 「五家真库都返回正确字符串」由 <c>WaahDBL.RealDb.Tests/06-Functions</c> 覆盖，
    /// 「五方言渲染差异」由 <c>WaahDBL.Dialect.Tests</c> 覆盖。
    /// </para>
    /// </summary>
    public class StringConcatTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────────────────── 拼接 → CONCAT ───────────────────────────

        /// <summary>
        /// <b>列 + 列</b>：最简单的拼接形态，必须译成 <c>CONCAT(a, b)</c> 而不是 <c>a + b</c>。
        /// </summary>
        [Fact]
        public void 拼接_列加列_译成CONCAT()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Where(c => c.Name + c.Name != null)
                    .ToRendered().Sql;

                Assert.Contains("CONCAT(\"c\".\"name\", \"c\".\"name\")", sql);
                Assert.DoesNotContain("\"c\".\"name\" + ", sql);
            }
        }

        /// <summary>
        /// <b>列 + 常量 + 列</b>：左结合 ⇒ 两层嵌套（Oracle 的 <c>CONCAT</c> 只收两个实参，
        /// 嵌套是那里唯一的合法形态）；常量仍<b>参数化</b>（账本 P10），不入内联字面量。
        /// </summary>
        [Fact]
        public void 拼接_列常量列_两层嵌套且常量参数化()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<MaterialProbe>("c")
                    .Select(c => new { K = c.Name + "-" + c.Name })
                    .ToRendered();

                Assert.Equal(
                    "SELECT CONCAT(CONCAT(\"c\".\"name\", @p0), \"c\".\"name\") AS \"K\" FROM \"dbo\".\"t_material\" AS \"c\"",
                    rendered.Sql);

                // 常量进了参数，而不是拼进 SQL 文本
                Assert.Single(rendered.Parameters);
                Assert.Equal("-", rendered.Parameters[0].Value);
            }
        }

        /// <summary>
        /// <b>字符串 + 数字</b>：C# 里走的是 <c>String.Concat(object, object)</c>（数字装箱后 ToString），
        /// 语义仍是拼接 ⇒ 也必须译成 <c>CONCAT</c>。
        /// <para>
        /// 这条防的是「只按 <c>String.Concat(string, string)</c> 一个重载判断」的窄实现 ——
        /// 那样 <c>col + 数字</c> 会漏回 <c>+</c>，在 MySQL 上又变成静默算 0。
        /// </para>
        /// </summary>
        [Fact]
        public void 拼接_字符串加数字_也译成CONCAT()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Select(c => new { K = c.Name + c.Id })
                    .ToRendered().Sql;

                Assert.Contains("CONCAT(\"c\".\"name\", \"c\".\"Id\")", sql);
            }
        }

        /// <summary>
        /// <b>比较里的拼接</b>：<c>WHERE CONCAT(a, b) = @p</c> —— 拼接出现在谓词的值位，
        /// 不能因为「谓词位」被翻成 <c>col = @p0</c> 之类的东西。
        /// </summary>
        [Fact]
        public void 拼接_在Where里_两侧都是值位()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Where(c => c.Name + "-x" == "abc-x")
                    .ToRendered().Sql;

                // 只钉谓词片段：默认投影的列清单与本条无关（换了会误伤）。
                Assert.Contains("WHERE CONCAT(\"c\".\"name\", @p0) = @p1", sql);
                Assert.DoesNotContain("\"c\".\"name\" + ", sql);
            }
        }

        /// <summary>
        /// <b>与 <c>Sql.Func.Concat</c> 产出完全相同的 SQL</b> —— 这就是「库自带的正确写法」
        /// 与「C# 运算符」在翻译期被收口到同一处的证明。
        /// </summary>
        [Fact]
        public void 拼接_与SqlFuncConcat产出相同SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string viaOperator = db.From<MaterialProbe>("c")
                    .Select(c => new { K = c.Name + "-" + c.Name })
                    .ToRendered().Sql;

                string viaFunction = db.From<MaterialProbe>("c")
                    .Select(c => new { K = Sql.Func.Concat(Sql.Func.Concat(c.Name, "-"), c.Name) })
                    .ToRendered().Sql;

                Assert.Equal(viaFunction, viaOperator);
            }
        }

        // ─────────────────────────── 数值加法：保持 + ───────────────────────────

        /// <summary>
        /// <b>数值列加法必须保持 <c>+</c></b>：把 <c>Qty + Qty</c> 误翻成 <c>CONCAT</c> 会改成字符串拼接，
        /// 结果是 <c>"1.52.5"</c> 这种东西 —— 比原来的 bug 更离谱。这条是「分流」的反向守卫。
        /// </summary>
        [Fact]
        public void 数值加法_仍出加号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Select(c => new { S = c.Qty + c.Qty })
                    .ToRendered().Sql;

                Assert.Contains("\"c\".\"qty\" + \"c\".\"qty\"", sql);
                Assert.DoesNotContain("CONCAT", sql);
            }
        }

        /// <summary>
        /// <b>整数 + 常量</b>：把 <c>Id + 1</c> 误当拼接是同一类错误（<c>int</c> 加法的结果类型是
        /// <c>int</c>，不是 <c>string</c>）。这条同时钉住「常量仍参数化」。
        /// </summary>
        [Fact]
        public void 整数加法常量_仍出加号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<MaterialProbe>("c")
                    .Select(c => new { Next = c.Id + 1 })
                    .ToRendered();

                Assert.Contains("\"c\".\"Id\" + @p0", rendered.Sql);
                Assert.Equal(1, rendered.Parameters[0].Value);
            }
        }

        /// <summary>
        /// <b>可空数值列</b>（<c>int?</c>）：运算符结果是 <c>int?</c>，仍是加法。
        /// 顺带覆盖「<c>int? + int</c> 会被编译成带 <c>Convert</c> 的加法」这条形态。
        /// </summary>
        [Fact]
        public void 可空数值加法_仍出加号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Where(c => c.ParentId + 1 > 2)
                    .ToRendered().Sql;

                Assert.Contains("\"c\".\"parent_id\" + @p0 > @p1", sql);
            }
        }

        /// <summary>
        /// <b>同一表达式里两种 <c>+</c> 并存</b>：<c>Name + "-" + Qty</c> 里只有前两段是拼接、
        /// <c>Qty</c> 参与的是同一次拼接（被 ToString），而旁边独立的 <c>Qty + Qty</c> 是加法。
        /// 一条 SQL 里同时出现 <c>CONCAT</c> 与 <c>+</c> 才是正确产物。
        /// </summary>
        [Fact]
        public void 同一语句_拼接与加法各归各位()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Select(c => new { K = c.Name + "|" + c.Name, S = c.Qty + c.Qty })
                    .ToRendered().Sql;

                Assert.Contains("CONCAT(CONCAT(\"c\".\"name\", @p0), \"c\".\"name\")", sql);
                Assert.Contains("\"c\".\"qty\" + \"c\".\"qty\"", sql);
            }
        }
    }
}
