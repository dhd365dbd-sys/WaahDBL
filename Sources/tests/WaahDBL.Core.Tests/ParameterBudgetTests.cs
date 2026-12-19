using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>参数个数预算</b>（V81c）：<c>IN</c> 列表上限 与 语句参数总数上限 是<b>两个不同约束</b>，
    /// 分别守在两处：单个列表在<b>翻译期</b>（<see cref="ParameterCountBudget.InListLimit"/>），
    /// 整条语句在<b>执行前</b>（<c>WaahDBLContext.CreateCommand</c>）。
    /// <para>
    /// <b>为什么必须分开守</b>：单个列表超限能立刻说清「这个 IN 太大」；
    /// 而「两个各 2000 元素的 IN」在 SQL Server 上是 4000 个参数 —— 每个列表都没超，
    /// 整条语句却超了。后者只有等整条 SQL 拼完（参数全收集完）才判得出来。
    /// </para>
    /// <para>
    /// 用可配预算的替身方言驱动：<see cref="TestDialect"/> 是 sealed 且不实现
    /// <see cref="IStatementParameterLimitDialect"/>（等于「不限」），所以这里包一层。
    /// </para>
    /// </summary>
    public class ParameterBudgetTests
    {
        /// <summary>可配两个上限的替身方言（其余全部委托 TestDialect）。</summary>
        private sealed class BudgetDialect
            : IDialect, IQueryRendererProvider, IStatementParameterLimitDialect
        {
            private readonly TestDialect _inner = new TestDialect();
            private readonly int _inList;

            public BudgetDialect(int inListLimit, int statementLimit, bool perList = false)
            {
                _inList = inListLimit;
                MaxStatementParameterCount = statementLimit;

                // D192：替身的能力对象是**实例级**（TestDialect 的注释已说明），可以就地改。
                _inner.Capabilities.InListLimitIsPerList = perList;
            }

            public int MaxStatementParameterCount { get; private set; }

            public string Name { get { return _inner.Name; } }
            public DialectCapabilities Capabilities { get { return _inner.Capabilities; } }
            public string ParameterPrefix { get { return _inner.ParameterPrefix; } }
            public int MaxInParameterCount { get { return _inList; } }
            public string QuoteIdentifier(string name) { return _inner.QuoteIdentifier(name); }
            public string SelectPagination(int take) { return _inner.SelectPagination(take); }
            public string SelectPagination(int skip, int take) { return _inner.SelectPagination(skip, take); }
            public string LikeEscapeClause(char escapeChar) { return _inner.LikeEscapeClause(escapeChar); }
            public IQueryRenderer CreateRenderer() { return _inner.CreateRenderer(); }
        }

        private static WaahDBLContext CreateContext(FakeConnection connection, BudgetDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static List<int> Range(int count)
        {
            List<int> values = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                values.Add(i);
            }

            return values;
        }

        // ───────────────────── IN 列表上限 = min(两者) ─────────────────────

        /// <summary>
        /// <b>语句上限更小时，IN 上限必须跟着降</b>：声明 5000/100 ⇒ 实际 100。
        /// <para>
        /// 今天五家里只有 SQL Server 触发 min（声明 2100 / 语句 2098 ⇒ 取 2098；Oracle 1000/65535、
        /// SQLite 32766/32766、MySQL·PG 32767/65535），但「恰好相等」不是可依赖的性质 —— 将来某家声明
        /// 30000 而语句上限 20000，按 30000 放行就会在执行时炸。
        /// </para>
        /// </summary>
        [Fact]
        public void IN上限_取两者较小值()
        {
            Assert.Equal(100, ParameterCountBudget.InListLimit(new BudgetDialect(5000, 100)));
            Assert.Equal(100, ParameterCountBudget.InListLimit(new BudgetDialect(100, 5000)));
            Assert.Equal(2100, ParameterCountBudget.InListLimit(new BudgetDialect(2100, 2100)));

            // 0 = 不限制：谁不限就听另一个的
            Assert.Equal(5000, ParameterCountBudget.InListLimit(new BudgetDialect(0, 5000)));
            Assert.Equal(5000, ParameterCountBudget.InListLimit(new BudgetDialect(5000, 0)));
            Assert.Equal(0, ParameterCountBudget.InListLimit(new BudgetDialect(0, 0)));
        }

        /// <summary>
        /// <b>端到端：守卫真的用 min 的那个值</b>（不是只看方言声明的 IN 上限）。
        /// <para>
        /// 声明 IN=5000、语句=100，传 101 个元素 ⇒ 必须在翻译期抛，且文案里的数字是 100。
        /// 若守卫只用 5000，这条会绿 —— 那才是 bug。
        /// </para>
        /// </summary>
        [Fact]
        public void IN列表超语句上限_翻译期抛且文案用较小值()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection, new BudgetDialect(5000, 100)))
            {
                List<int> ids = Range(101);

                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>().Where(o => ids.Contains(o.Id)).ToRendered();
                    });

                Assert.Equal("IN", error.Feature);
                Assert.Contains("101", error.Message);
                Assert.Contains("100", error.Message);
            }
        }

        // ───────────────────── 整语句参数总数 ─────────────────────

        /// <summary>
        /// <b>整条语句参数总数超限 ⇒ 执行前抛</b>（不是等驱动报 <c>too many parameters</c>）。
        /// <para>
        /// 构造：语句上限 2，查询带 3 个参数（<c>Id &gt; 1 &amp;&amp; Id &lt; 5 &amp;&amp; LotNo != "x"</c>）。
        /// 单个 IN 守卫完全看不到这件事 —— 这里根本没有 IN。
        /// </para>
        /// </summary>
        [Fact]
        public void 语句参数总数超限_执行前抛()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 0;

            using (WaahDBLContext db = CreateContext(connection, new BudgetDialect(2100, 2)))
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => o.Id > 1 && o.Id < 5 && o.LotNo != "x")
                            .Count();
                    });

                Assert.Equal("参数个数", error.Feature);
                Assert.Contains("3", error.Message);            // 实际参数数
                Assert.Contains("上限 2", error.Message);        // 方言上限
            }
        }

        /// <summary>
        /// <b>两个 IN 叠加</b>：每个列表都在自己的上限内，加起来超语句上限 —— 这条专门钉
        /// 「为什么必须有语句级守卫」（单列表守卫看不见累加）。
        /// </summary>
        [Fact]
        public void 两个IN叠加_每个都没超但总数超了()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 0;

            // IN 上限 10（每个列表都合法）、语句上限 15（两个 10 叠加 = 20 > 15）
            using (WaahDBLContext db = CreateContext(connection, new BudgetDialect(10, 15)))
            {
                List<int> first = Range(10);
                List<int> second = Range(10);

                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => first.Contains(o.Id) || second.Contains(o.Id))
                            .Count();
                    });

                Assert.Equal("参数个数", error.Feature);
                Assert.Contains("20", error.Message);
            }
        }

        // ───────────────────── IN 上限的「种类」（D192）─────────────────────

        /// <summary>
        /// <b>单条语句能装多少 IN 元素，取决于是哪种上限</b>：
        /// per-list 的方言（Oracle）拆段后只受语句参数总数约束；其余方言就是 IN 上限本身。
        /// </summary>
        [Fact]
        public void InListCapacity_按上限种类取不同值()
        {
            // Oracle 形态：单列表 1000、语句 65535 ⇒ 拆段后能装 65535 个
            Assert.Equal(65535, ParameterCountBudget.InListCapacity(new BudgetDialect(1000, 65535, true)));

            // SQL Server 形态：拆段没用 ⇒ 能装的就是 2098
            Assert.Equal(2098, ParameterCountBudget.InListCapacity(new BudgetDialect(2100, 2098, false)));

            // 声明为 0（不限）时不判
            Assert.Equal(0, ParameterCountBudget.InListCapacity(new BudgetDialect(0, 0, true)));
        }

        /// <summary>
        /// <b>per-list 方言超限自动拆段</b>：12 个元素、每列表 5 个 ⇒ 三段
        /// （<c>5 + 5 + 2</c>），用 <c>OR</c> 连接，参数个数仍是 12。
        /// <para>
        /// 参数个数不变是关键：证明「拆段没有变成多条语句、没有变成多批查询」。
        /// </para>
        /// </summary>
        [Fact]
        public void 每列表上限的方言_超限自动拆段()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection, new BudgetDialect(5, 100, true)))
            {
                List<int> ids = Range(12);
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(o => ids.Contains(o.Id))
                    .Select(o => o.Id)
                    .ToRendered();

                Assert.Equal(12, rendered.Parameters.Count);
                Assert.Equal(3, CountOf(rendered.Sql, " IN ("));
                Assert.Equal(2, CountOf(rendered.Sql, " OR "));
                Assert.DoesNotContain("NOT IN", rendered.Sql);
            }
        }

        /// <summary>
        /// <b>拆段不减少参数总数</b>：6 个元素、每列表 5、语句上限也只有 5
        /// ⇒ 拆成 <c>5+1</c> 也装不下，仍要在构建期否决（报文说明「拆段救不了总数」）。
        /// </summary>
        [Fact]
        public void 每列表上限的方言_拆段也救不了语句总数()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection, new BudgetDialect(5, 5, true)))
            {
                List<int> ids = Range(6);

                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>().Where(o => ids.Contains(o.Id)).Select(o => o.Id).ToRendered();
                    });

                Assert.Equal("IN", error.Feature);
                Assert.Contains("6", error.Message);
                Assert.Contains("5", error.Message);
                Assert.Contains("单条语句能承载", error.Message);
            }
        }

        /// <summary>
        /// <b>存储过程的参数也要走同一道预算守卫</b>（P44）。
        /// <para>
        /// <b>缺陷形态</b>：<c>ProcBuilder.BuildCommand</c> 建命令时给 <c>CreateCommand</c> 传的是
        /// <c>null</c> 参数（存储过程的参数是<b>建完命令才挂上</b>的），于是守卫看到的个数恒为 0 ——
        /// 参数超限时<b>永不触发</b>，用户拿到的仍是驱动那句 <c>too many parameters</c>。
        /// </para>
        /// <para>
        /// 判据：<c>Execute()</c> 之前抛，且<b>一条命令都没发出去</b>。
        /// </para>
        /// </summary>
        [Fact]
        public void 存储过程参数超限_构建期否决_且一条命令都不发()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection, new BudgetDialect(2100, 2)))
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.Ado.Proc("usp_x").In("@a", 1).In("@b", 2).In("@c", 3).Execute();
                    });

                Assert.Equal("参数个数", error.Feature);
                Assert.Contains("3", error.Message);
                Assert.Contains("2", error.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>子串出现次数（数 <c>IN (</c> / <c>OR</c> 用）。</summary>
        private static int CountOf(string text, string needle)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }

            return count;
        }

        /// <summary>
        /// <b>方言不实现 <see cref="IStatementParameterLimitDialect"/> ⇒ 不判</b>
        /// （第三方 provider 不受影响，行为与改动前一致）。
        /// </summary>
        [Fact]
        public void 方言不声明语句上限_不判()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 0;

            using (WaahDBLContext db = CreateContext(connection, new BudgetDialect(2100, 0)))
            {
                // 5 个参数，语句上限声明为 0（不限）⇒ 正常执行
                Assert.Equal(0L, db.From<OrderProbe>()
                    .Where(o => o.Id > 1 && o.Id < 5 && o.LotNo != "x" && o.Qty > 0m && o.Qty < 9m)
                    .Count());
            }
        }
    }
}
