using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.4 WHERE</b> —— 谓词层：比较、模式、集合、范围、空值。
    /// <para>
    /// 这一族的共同点：它们都只决定「哪些行留下」，不改变行的形状。
    /// 所以断言的是<b>留下的行的主键序列</b>，不是行数 —— 行数对了但行错了（比如
    /// <c>BETWEEN</c> 边界写成开区间）是这一层最常见的错法，只断行数抓不到。
    /// </para>
    /// <para>
    /// <b>黄金值</b>全部来自 <see cref="RealDbBusinessScratch"/> 的自建种子表，可手工推导：
    /// 数据换了就会红 —— 这是有意的：真库用例的价值就在于它绑定了一份<b>确定的数据</b>。
    /// 自建而不是读外部示例库，是因为外部库的行数与分布随版本变化，而断言本意是验 ORM。
    /// </para>
    /// <summary>多表 WithSubQuery 用例的投影 DTO（无 [Table] ⇒ 靠 WithSubQuery 填充成派生表）。</summary>
    public class OrderSubtotal
    {
        public int SalesOrderId { get; set; }
        public decimal Total { get; set; }
    }

    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class WhereTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 等值比较_排序_Take(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Person>()
                    .Where(p => p.LastName == "Adams")
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId })
                    .Take(5);

                Assert.Equal(
                    "2,7",
                    ResultWriter.Ids(query.ToList().Select(x => x.BusinessEntityId)));

                // 等值比较在方言间逐字相同：col = @p0；唯一例外是 Oracle 的冒号前缀（:p0）。
                // 若哪天变成字面量内联，这里会红。
                string paramRef = engine == DbEngine.Oracle ? ":p0" : "@p0";
                Assert.Contains(RealDbTargets.Quote(engine, "lastname") + " = " + paramRef, query.ToRendered().Sql);
            }
        }

        /// <summary>§1.4 模式匹配：<c>Contains</c> 译成两侧通配的 <c>LIKE</c>。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 模式匹配_Contains(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Person>()
                    .Where(p => p.FirstName.Contains("Rob"))
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId })
                    .Take(5);

                Assert.Equal(
                    "3,4,12",
                    ResultWriter.Ids(query.ToList().Select(x => x.BusinessEntityId)));
            }
        }

        /// <summary>§1.4 集合成员：<c>IN</c> 列表（含一个不存在的 id，验「不在表里也不报错」）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合成员_IN列表(DbEngine engine)
        {
            int[] ids = new int[] { 1, 2, 3, 999999 };

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Person>()
                    .Where(p => Enumerable.Contains(ids, p.BusinessEntityId))
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId });

                Assert.Equal(
                    "1,2,3",
                    ResultWriter.Ids(query.ToList().Select(x => x.BusinessEntityId)));
            }
        }

        /// <summary>
        /// §1.4 集合成员（V81b）：<b><c>List&lt;T&gt;.Contains</c> / <c>HashSet&lt;T&gt;.Contains</c> 与数组同一条路</b>。
        /// <para>
        /// 修前 `list.Contains(p.Id)` 直接抛 <c>NotSupportedException: 不支持的方法调用 Contains()</c> ——
        /// 因为翻译层只认<b>静态扩展方法</b> <c>Enumerable.Contains</c>，而 <c>List&lt;T&gt;.Contains</c>
        /// 是<b>实例方法</b>（DeclaringType = List&lt;T&gt;）。<c>List&lt;T&gt;</c> 是最常用的集合类型，
        /// 这条在真库上必须真的筛出正确行，而不是只证明「没抛异常」。
        /// </para>
        /// <para>
        /// 三种集合都给同一批 id，<b>结果必须一致</b>：数组走扩展方法、List/HashSet 走实例方法，
        /// 若哪天有人给实例方法单独加一条渲染分支，三者就会漂移。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合成员_List与HashSet的Contains(DbEngine engine)
        {
            int[] array = new int[] { 1, 2, 3, 999999 };
            List<int> list = new List<int> { 1, 2, 3, 999999 };
            HashSet<int> set = new HashSet<int> { 1, 2, 3, 999999 };

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                string viaArray = ResultWriter.Ids(db.From<Person>()
                    .Where(p => array.Contains(p.BusinessEntityId))
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId })
                    .ToList()
                    .Select(x => x.BusinessEntityId));

                string viaList = ResultWriter.Ids(db.From<Person>()
                    .Where(p => list.Contains(p.BusinessEntityId))
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId })
                    .ToList()
                    .Select(x => x.BusinessEntityId));

                string viaSet = ResultWriter.Ids(db.From<Person>()
                    .Where(p => set.Contains(p.BusinessEntityId))
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId })
                    .ToList()
                    .Select(x => x.BusinessEntityId));

                Assert.Equal("1,2,3", viaList);
                Assert.Equal(viaArray, viaList);
                Assert.Equal(viaSet, viaList);

                // 空集合 → 1 = 0：真库上要返回 0 行（不是报错、更不是全表）
                List<int> empty = new List<int>();
                Assert.Equal(0L, db.From<Person>().Where(p => empty.Contains(p.BusinessEntityId)).Count());
            }
        }

        /// <summary>
        /// §1.4 集合成员：<b>超过单个 IN 列表上限时，行为取决于上限的「种类」</b>（D192）。
        /// <para>
        /// <b>per-list 方言（Oracle）</b>：限的是「一个列表能写几个表达式」（1000，<c>ORA-01795</c>），
        /// 而整条语句的参数可以到 65535 ⇒ 翻译期<b>自动拆段</b>（<c>IN (…) OR IN (…)</c>），
        /// 仍是同一条 SQL、一次往返、参数个数不变。这里断言 <c>limit+1</c> 个元素
        /// <b>既能渲染也能执行</b>，且结果与「全集都在范围里」一致。
        /// </para>
        /// <para>
        /// <b>语句总数方言（SQL Server / SQLite / MySQL / PG）</b>：拆了完全无效
        /// （真库实测：2099 个拆成 1049+1050 仍然 <c>too many parameters</c>）
        /// ⇒ 保持<b>构建期抛</b>（<c>Feature = "IN"</c>），并且是<b>本库的异常而不是驱动的</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合成员_超过IN上限时按种类分行为(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                int limit = InListLimit(db);

                // 上限极高（将来若有方言声明 4 万+）时不造那么多元素。
                // 今天五家分别是 1000 / 2098 / 999 / 32767 / 32767。
                if (limit <= 0 || limit > 40000)
                {
                    return;
                }

                List<int> ids = new List<int>(limit + 1);
                for (int i = 0; i <= limit; i++)
                {
                    ids.Add(i);
                }

                // ⚠️ 翻译发生在 Where(...) 调用时（不是 ToRendered 时），所以否决也要整句包进委托。
                if (db.Dialect.Capabilities.InListLimitIsPerList)
                {
                    var query = db.From<Person>().Where(p => ids.Contains(p.BusinessEntityId));
                    RenderedSql rendered = query.ToRendered();

                    // 参数个数 == 元素个数：没有变成多批查询，只是多段 IN。
                    Assert.Equal(limit + 1, rendered.Parameters.Count);
                    Assert.Equal(2, CountOf(rendered.Sql, " IN ("));

                    // 种子主键 1..12 全落在 0..limit 里。
                    Assert.Equal(12L, query.Count());
                    return;
                }

                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<Person>().Where(p => ids.Contains(p.BusinessEntityId)).ToRendered();
                    });

                Assert.Equal("IN", error.Feature);
                Assert.Contains(limit.ToString(), error.Message);
            }
        }

        /// <summary>
        /// §1.4 集合成员：<b>5,000 个元素时各家的真实分界</b>（V81c 政策值 32767 的直接证据）。
        /// <para>
        /// MySQL / PG 的政策上限 32767 ⇒ 5,000 个元素<b>直接跑</b>；
        /// <b>Oracle 拆成 5 段</b>（每段 1,000，参数总数仍 5,000）⇒ 也跑得通；
        /// SQL Server（2098）/ SQLite（999）在<b>构建期</b>就抛，不是等驱动报
        /// <c>too many parameters</c>。
        /// </para>
        /// <para>
        /// ⚠️ 这条不是「测 5000 这个数字」：它验的是**政策值真的生效**（否则改成 32767 只是改了个注释）、
        /// 「per-list 方言真的靠拆段吃下 5000 个」，以及「语句总数方言的拒绝发生在构建期」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合成员_五千元素时按上限种类分行为(DbEngine engine)
        {
            List<int> ids = new List<int>(5000);
            for (int i = 1; i <= 5000; i++)
            {
                ids.Add(i);
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                if (db.Dialect.Capabilities.InListLimitIsPerList)
                {
                    // Oracle：1000×5 段，参数 5000 个，结果与真库一致
                    var chunked = db.From<Person>().Where(p => ids.Contains(p.BusinessEntityId));
                    RenderedSql rendered = chunked.ToRendered();
                    Assert.Equal(5, CountOf(rendered.Sql, " IN ("));
                    Assert.Equal(5000, rendered.Parameters.Count);
                    Assert.Equal(12L, chunked.Count());
                    return;
                }

                if (InListLimit(db) >= 5000)
                {
                    // MySQL / PG：政策上限 32767 ⇒ 放行，且结果与真库一致
                    Assert.Equal(12L,
                        db.From<Person>().Where(p => ids.Contains(p.BusinessEntityId)).Count());
                    return;
                }

                // SQL Server（2098）/ SQLite（999）：构建期就拒绝
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<Person>().Where(p => ids.Contains(p.BusinessEntityId)).ToRendered();
                    });

                Assert.Equal("IN", error.Feature);
            }
        }

        /// <summary>
        /// <b>拆出来的每一段都真的参与过滤</b>（D192）。
        /// <para>
        /// 构造：1501 个元素 = 前 1500 个都<b>不命中</b>（5000–6499），<b>最后 1 个恰好命中</b>（主键 1）。
        /// 于是：
        /// <list type="bullet">
        /// <item>「只取第一段」的 bug ⇒ 0 行（本用例期望 <b>1 行</b>）；</item>
        /// <item>「尾段丢失」的 bug ⇒ 同样 0 行；</item>
        /// <item><c>NOT IN</c> 拆段后是 <c>NOT (… OR …)</c>：命中项被排除 ⇒ <b>11 行</b>。</item>
        /// </list>
        /// 参数个数也钉住（1501）：拆段没有变成多批查询。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合成员_拆段的每一段都真的生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                // ★ 这里**写死 Oracle**，不看能力位：能力位本身是被测对象的一部分 ——
                //   若按能力位分支，把 Oracle 的声明改成 false 时这条会顺着走「否决」分支而不报错，
                //   等于用被测物证明被测物（变异实测踩到过）。
                if (engine != DbEngine.Oracle)
                {
                    return;
                }

                List<int> ids = new List<int>(1501);
                for (int i = 5000; i < 6500; i++)
                {
                    ids.Add(i);
                }

                ids.Add(1);   // 命中项在**最后一段**

                var hit = db.From<Person>().Where(p => ids.Contains(p.BusinessEntityId));
                Assert.Equal(1501, hit.ToRendered().Parameters.Count);
                Assert.Equal(2, CountOf(hit.ToRendered().Sql, " IN ("));
                Assert.Equal(1L, hit.Count());

                // NOT IN 拆段后是 NOT (… OR …) —— 命中项被排除，12 - 1 = 11。
                Assert.Equal(11L,
                    db.From<Person>().Where(p => !ids.Contains(p.BusinessEntityId)).Count());
            }
        }

        /// <summary>子串出现次数（数拆段后的 <c>IN (</c>）。</summary>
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
        /// <b>「恰好贴着上限」的参数必须真的执行得动</b>（D191）。
        /// <para>
        /// 上限值偏大是<b>最坏</b>的组合：构建期全部放行，执行时才被驱动打回
        /// <c>too many parameters</c>。SQL Server 就是被写成 2100 的那个 ——
        /// 真库实测 <c>2098</c> 通过、<c>2099</c> 与 <c>2100</c> 都被拒
        /// （驱动走 <c>sp_executesql</c>，它自占 2 个参数）。把方言值改成 2098 之前，
        /// 这条用例在 SQL Server 上必红；改完五家都绿。
        /// </para>
        /// <para>
        /// 只跑「上限 ≤ 5000」的方言：MySQL / PG 的政策值 32767 也能跑，但为了一条边界用例
        /// 造三万个参数不值得（那两家的协议上限本来就不是瓶颈）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合成员_贴着上限时能真的执行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                int limit = InListLimit(db);
                if (limit <= 0 || limit > 5000)
                {
                    return;
                }

                List<int> ids = new List<int>(limit);
                for (int i = 0; i < limit; i++)
                {
                    ids.Add(i);
                }

                var query = db.From<Person>().Where(p => ids.Contains(p.BusinessEntityId));

                // 先把「参数个数真的等于上限」钉住，否则下面的执行成功可能只是参数变少了。
                Assert.Equal(limit, query.ToRendered().Parameters.Count);

                // 种子 12 行，主键 1..12 全落在 0..limit-1 里。
                Assert.Equal(12L, query.Count());
            }
        }

        /// <summary>
        /// 本方言的 <c>IN</c> 列表上限 = <c>min(方言声明的 IN 上限, 语句参数上限)</c>。
        /// <para>
        /// 内部帮助类 <c>ParameterCountBudget</c> 对本测试程序集不可见，这里按同一规则算一遍；
        /// 那个实现本身由 Core 的 <c>ParameterBudgetTests</c> 直接钉住。
        /// </para>
        /// </summary>
        private static int InListLimit(WaahDBLContext db)
        {
            int limit = db.Dialect.MaxInParameterCount;
            IStatementParameterLimitDialect statementLimit = db.Dialect as IStatementParameterLimitDialect;
            if (statementLimit != null
                && statementLimit.MaxStatementParameterCount > 0
                && (limit <= 0 || statementLimit.MaxStatementParameterCount < limit))
            {
                limit = statementLimit.MaxStatementParameterCount;
            }

            return limit;
        }

        /// <summary>§1.4 范围：<c>BETWEEN</c> 是闭区间，两个端点都要算进去。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 范围_BETWEEN(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var filtered = db.From<Product>().Where(p => Sql.Func.Between(p.ListPrice, 10m, 20m));
                var sample = db.From<Product>()
                    .Where(p => Sql.Func.Between(p.ListPrice, 10m, 20m))
                    .Select(p => p)
                    .OrderBy<Product>(p => new object[] { p.ProductId })
                    .Take(5);

                Assert.Equal(2L, filtered.Count());
                Assert.Equal(
                    "320,321",
                    ResultWriter.Ids(sample.ToList().Select(x => x.ProductId)));
            }
        }

        /// <summary>
        /// §1.4 空值：<c>IS NULL</c> / <c>IS NOT NULL</c>。
        /// <para>
        /// 断言的第三条是<b>互补性</b>：两者之和必须等于总行数。只断言各自的行数，
        /// 抓不到「谓词漏了一部分行」（比如 NULL 判断被译成 <c>col = NULL</c> 恒假）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 空值_IS_NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var isNull = db.From<Person>().Where(p => p.Title == null);
                var notNull = db.From<Person>().Where(p => p.Title != null);

                long nullCount = isNull.Count();
                long notNullCount = notNull.Count();

                Assert.Equal(10L, nullCount);
                Assert.Equal(2L, notNullCount);
                Assert.Equal(12L, nullCount + notNullCount);
            }
        }

        // ─────────────────────────── 多表 WHERE（§1.4 扩展） ───────────────────────────
        // 下面这组把 WHERE 套件从「单表」扩到「多表」：跨表等值（逗号形态）、跨表 OR 组合、
        // 以及 WithSubQuery 派生表。断言全部走「渲染形态」（ToRendered），不依赖黄金行数据，
        // 故不调用 ToList() —— 真库没配时这些用例会随 RealDbTheory 跳过，配了则验渲染正确性。

        /// <summary>§1.4 多表：跨表等值条件落在 WHERE（逗号形态，未调 JOIN）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多表_跨表等值_WHERE_逗号形态(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                string sql = db.From<SalesOrderHeader, SalesOrderDetail>("h", "d")
                    .Where((h, d) => h.SalesOrderId == d.SalesOrderId && h.SalesOrderId == 43659)
                    .Select((h, d) => new { h.SalesOrderId, d.SalesOrderDetailId })
                    .ToRendered().Sql;

                Func<string, string> q = col => RealDbTargets.Quote(engine, col);
                // 逗号形态：两张表并列，不得出现 INNER JOIN。
                Assert.DoesNotContain("INNER JOIN", sql);
                // 跨表等值条件落在 WHERE：两张表的别名都参与。
                Assert.Contains(q("h") + "." + q("salesorderid"), sql);
                Assert.Contains(q("d") + "." + q("salesorderid"), sql);
            }
        }

        /// <summary>§1.4 多表：跨表条件用 OR 组合，仍构成关联（穿透 Or 节点找到跨表引用）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多表_跨表OR_WHERE_仍关联(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                string sql = db.From<SalesOrderHeader, SalesOrderDetail>("h", "d")
                    .Where((h, d) => h.SalesOrderId == d.SalesOrderId || h.SalesOrderId == d.SalesOrderId)
                    .ToRendered().Sql;

                Func<string, string> q = col => RealDbTargets.Quote(engine, col);
                Assert.Contains(q("h") + "." + q("salesorderid") + " = " + q("d") + "." + q("salesorderid"), sql);
            }
        }

        /// <summary>
        /// §1.4 多表 + WithSubQuery：投影 DTO 占位被聚合子查询填充成派生表，再跨表过滤。
        /// <para>
        /// 直接回应「多表查询没有 WithSubQuery 例子」—— 实际上是有的，只是此前只在
        /// Core.Tests 渲染套件（WithSubQueryTests / SubQuerySourceTests）里，本文件没覆盖。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多表_WithSubQuery_逗号挂载_渲染派生表(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                string sql = db.From<SalesOrderHeader, OrderSubtotal>("h", "s")
                    .WithSubQuery("s", () => 
                        db.From<SalesOrderDetail>("d")
                        .GroupBy(d => new object[] { d.SalesOrderId })
                        .Select(d => new OrderSubtotal
                        {
                            SalesOrderId = d.SalesOrderId,
                            Total = Sql.Sum(d.LineTotal)
                        }))
                    .Where((h, s) => h.SalesOrderId == s.SalesOrderId && h.SalesOrderId == 43659)
                    .Select((h, s) => new { h.SalesOrderId, s.Total })
                    .ToRendered().Sql;

                Func<string, string> q = col => RealDbTargets.Quote(engine, col);
                // 逗号形态：主表在前，派生表作为第二张表源 ", (SELECT ...) AS s"。
                Assert.Contains(", (SELECT", sql);
                // 派生表别名：Oracle 的<b>表别名不写 AS</b>（`…) "s"`），其余四家写 `) AS 别名`。
                string aliasClause = engine == DbEngine.Oracle
                    ? ") " + q("s")
                    : ") AS " + q("s");
                Assert.Contains(aliasClause, sql);
                // 跨表关联：物理表用小写列名，投影类占位用属性名原样（SalesOrderId）。
                Assert.Contains(q("h") + "." + q("salesorderid") + " = " + q("s") + "." + q("SalesOrderId"), sql);
            }
        }
    
        /// <summary>
        /// <b>SQLite 的 1500 元素 <c>IN</c> 必须真的跑出正确行</b>（D216）。
        /// <para>
        /// 此前 <c>MaxInParameterCount = 999</c> 会让它在<b>构建期</b>被拒 —— 而数据库本身完全吃得下：
        /// 真库实测（3.41.2）1000 / 1500 / 5000 / 32766 个参数全部成功，32767 才
        /// <c>too many SQL variables</c>。
        /// </para>
        /// <para>
        /// 只钉 SQLite：其余四家的上限更高已是既有事实，这条回归的意义是「SQLite 不再误拒」。
        /// 断言的是<b>筛出来的行</b>而不是「没抛异常」—— 大 IN 若被渲染成空列表或错位，
        /// 不抛异常但结果会错。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void Sqlite_一千五百个元素的IN_筛出正确行()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                RealDbBusinessScratch.Seed(DbEngine.Sqlite, db);

                // 前三个是种子表里真实存在的 id，其余是几乎不可能命中的填充值 ——
                // 既凑够 1500 个参数，又能验证「命中集合」没有被截断或错位。
                int[] ids = new int[1500];
                ids[0] = 1;
                ids[1] = 2;
                ids[2] = 3;
                for (int i = 3; i < ids.Length; i++)
                {
                    ids[i] = 100000 + i;
                }

                string actual = ResultWriter.Ids(db.From<Person>()
                    .Where(p => ids.Contains(p.BusinessEntityId))
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId })
                    .ToList()
                    .Select(x => x.BusinessEntityId));

                Assert.Equal("1,2,3", actual);
            }
        }
    }
}
