using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.4 连接（聚合与分组）</b> —— 联表后的 <c>Count</c> / <c>Any</c>、
    /// <c>GROUP BY</c> + <c>HAVING</c> + 聚合、以及 <c>DISTINCT</c>。
    /// <para>
    /// <b>为什么单独成篇</b>：<b>分组与联表叠在一起</b>才是报表场景的真实形态，也最容易出
    /// 「分组键漏了从表列」这类错 —— 单表分组测不出来。这一族把「联表 → 分组 → HAVING → 投影」
    /// 整条链跑通，而不是只验其中一段。
    /// </para>
    /// <para>
    /// 聚合函数用 <c>Sql.Count()</c> / <c>Sql.Sum(…)</c> / <c>Sql.Avg(…)</c> 这批
    /// <b>表达式树标记</b>（不是终态 <c>.Sum()</c>）：它们只能出现在 <c>Select</c> / <c>Having</c>
    /// 的 lambda 里，运行期被真正调用会抛 —— 终态聚合是另一套 API，两者不要混用。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class JoinAggregateTests
    {
        private static void WithTables(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>联表后直接 <c>Count()</c>（不投影）：内连接 5 行 —— 订单 6 的悬空客户被排除。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后计数_Count(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                Assert.Equal(5L, db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Count());

                // 换成左连接：6 行（多出的正是悬空客户那一行）。
                Assert.Equal(6L, db.From<ShopOrder, Customer>("o", "c")
                    .LeftJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Count());
            });
        }

        /// <summary>联表后 <c>Any()</c>：同一条件在「有 / 无」两侧都要验，只验 true 抓不到谓词失效。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后判断存在_Any(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                Assert.True(db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Where((o, c) => c.Name == "Bob")
                    .Any());

                Assert.False(db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Where((o, c) => c.Name == "Dave")
                    .Any());
            });
        }

        /// <summary>
        /// 联表后分组聚合：按<b>从表</b>列分组，<c>HAVING COUNT(*) &gt; 1</c> 过滤单订单客户，
        /// 再投影「客户名 / 订单数 / 金额合计」。
        /// <para>
        /// <b>分组键取自从表（<c>c.Name</c>）</b>是这条用例的重点：分组键若漏掉从表列、
        /// 只按主表某列分，结果会退化成「每行一组」，行数立刻对不上。
        /// </para>
        /// <para>
        /// 期望值手算：Alice 300（100+200，2 单）、Bob 700（300+400，2 单）、
        /// Carol 50（1 单，被 HAVING 滤掉）、订单 6 的悬空客户被内连接排除。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后分组聚合_Having(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var rows = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .GroupBy((o, c) => new object[] { c.Name })
                    .Having((o, c) => Sql.Count() > 1)
                    .Select((o, c) => new { c.Name, Cnt = Sql.Count(), Total = Sql.Sum(o.Amount) })
                    .OrderBy(r => new object[] { r.Name })
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.Equal("Alice", rows[0].Name);
                Assert.Equal(2L, rows[0].Cnt);
                Assert.Equal(300.00m, rows[0].Total);
                Assert.Equal("Bob", rows[1].Name);
                Assert.Equal(2L, rows[1].Cnt);
                Assert.Equal(700.00m, rows[1].Total);
            });
        }

        /// <summary>
        /// 三表分组聚合：订单 → 客户 → 明细，按客户统计「明细行数」与「金额合计」。
        /// <para>
        /// 这里刻意<b>不用</b> <c>o.Amount</c> 求和（那会随明细行数被重复累加），
        /// 而用 <c>i.Price * i.Qty</c> 的明细合计 —— 一对多联表里「主表列求和会被放大」
        /// 是最经典的错算，用例用具体数值把它钉死。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 三表分组聚合_按客户统计明细(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var rows = db.From<ShopOrder, Customer, OrderItem>("o", "c", "i")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .InnerJoin<ShopOrder, Customer, OrderItem>((o, c, i) => o.Id == i.OrderId)
                    .GroupBy((o, c, i) => new object[] { c.Name })
                    .Select((o, c, i) => new
                    {
                        c.Name,
                        Lines = Sql.Count(),
                        Amount = Sql.Sum(i.Price * i.Qty)
                    })
                    .OrderBy(r => new object[] { r.Name })
                    .ToList();

                // Alice：20+15+30 = 65（3 条明细）；Bob：100+50+80 = 230（3 条明细）。
                Assert.Equal(2, rows.Count);
                Assert.Equal("Alice", rows[0].Name);
                Assert.Equal(3L, rows[0].Lines);
                Assert.Equal(65.00m, rows[0].Amount);
                Assert.Equal("Bob", rows[1].Name);
                Assert.Equal(3L, rows[1].Lines);
                Assert.Equal(230.00m, rows[1].Amount);

                Assert.Contains("GROUP BY", readSql(engine, db));
            });
        }

        /// <summary>联表后分组的 <c>HAVING</c> 反向验证：把阈值提到 3，两个客户都被滤掉。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后分组_Having过滤为空(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> names =
                    db.From<ShopOrder, Customer>("o", "c")
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .GroupBy((o, c) => new object[] { c.Name })
                        .Having((o, c) => Sql.Count() >= 3)
                        .Select((o, c) => new { c.Name })
                        .ToList()
                        .Select(r => r.Name)
                        .ToList();

                Assert.Empty(names);
            });
        }

        /// <summary>
        /// 联表后 <c>Distinct</c>：订单状态只有 <c>PAID</c> / <c>NEW</c> 两种值。
        /// <para>
        /// 5 张内连接订单里 PAID 3 张、NEW 2 张 —— 去重后必须是 2 行，
        /// 正好检验「DISTINCT 作用在<b>结果集</b>而不是源表」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后去重_Distinct(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> statuses = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Select((o, c) => new { o.Status })
                    .Distinct()
                    .OrderBy(r => new object[] { r.Status })
                    .ToList()
                    .Select(r => r.Status)
                    .ToList();

                Assert.Equal("NEW,PAID", string.Join(",", statuses));
            });
        }

        /// <summary>取一条「联表 + 分组」的渲染文本，供 <c>GROUP BY</c> 存在的文本断言使用。</summary>
        private static string readSql(DbEngine engine, WaahDBLContext db)
        {
            return db.From<ShopOrder, Customer, OrderItem>("o", "c", "i")
                .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                .InnerJoin<ShopOrder, Customer, OrderItem>((o, c, i) => o.Id == i.OrderId)
                .GroupBy((o, c, i) => new object[] { c.Name })
                .Select((o, c, i) => new { c.Name, Lines = Sql.Count() })
                .ToRendered().Sql;
        }
    }
}
