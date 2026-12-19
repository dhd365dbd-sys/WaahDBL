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
    /// <b>多表 JOIN + 子查询</b>（D275）。
    /// <para>
    /// <b>为什么单独建这个文件</b>：`01-Select` 里有 JOIN（`02-FromJoinTests` / `10-JoinAggregateTests`），
    /// `15-DmlSubquery` 里有子查询（但都在 DML 侧），两条线<b>从来没有交叉过</b>。
    /// 而这个组合恰好是最容易出渲染问题的地方：
    /// 多表时列必须带表别名限定，子查询又要引入它自己的别名 —— 两者混在一起容易出现
    /// 「子查询引用了外层别名」「别名层级错位」这类<b>不报错但语义错</b>的问题。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class JoinSubqueryTests
    {
        /// <summary><b>JOIN + IN 子查询：结果与"只查子查询"的基准一致。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void JOIN加IN子查询_结果与基准一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    // 基准：有明细的订单 Id（子查询单独跑一遍）。
                    List<int> expected = db.From<OrderItem>("i")
                        .Select(i => new OrderItem { OrderId = i.OrderId })
                        .ToList()
                        .Select(x => x.OrderId)
                        .Distinct()
                        .OrderBy(x => x)
                        .ToList();

                    Assert.NotEmpty(expected);

                    var query = db.From<ShopOrder, Customer>("o", "c")
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .Where((o, c) => o.Id.In(db.From<OrderItem>("i2").Select(i => i.OrderId)))
                        .Select((o, c) => new { o.Id, c.Name });

                    // ★ 渲染层面只断言「子查询自成一层」——引号形态因方言而异
                    //   （SQL Server 方括号 / MySQL 反引号 / 其余双引号），不在这里比。
                    //   列限定是否正确由「结果与基准一致」保证。
                    string sql = query.ToRendered().Sql;
                    Assert.Contains("IN (SELECT", sql);

                    List<int> actual = query.ToList().Select(x => x.Id).OrderBy(x => x).ToList();

                    Assert.Equal(expected, actual);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>JOIN + 标量子查询：金额高于全表均值的订单。</b>
        /// <para>
        /// 标量子查询（<c>SELECT AVG(...)</c>）出现在 <c>WHERE</c> 的比较右侧 ——
        /// 这是「表达式里嵌一个完整 SELECT」的场景，与 <c>IN</c>（集合）走的不是同一条渲染路径。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void JOIN加标量子查询_结果与基准一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    // 基准：先取全表均值，再用内存过滤。
                    List<decimal> amounts = db.From<ShopOrder>("x")
                        .Select(x => new ShopOrder { Amount = x.Amount })
                        .ToList()
                        .Select(x => x.Amount)
                        .ToList();

                    decimal average = amounts.Average();

                    List<int> expected = db.From<ShopOrder>("y")
                        .Select(y => new ShopOrder { Id = y.Id, Amount = y.Amount })
                        .ToList()
                        .Where(x => x.Amount > average)
                        .Select(x => x.Id)
                        .OrderBy(x => x)
                        .ToList();

                    Assert.NotEmpty(expected);

                    var query = db.From<ShopOrder, Customer>("o", "c")
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .Where((o, c) => o.Amount > db.From<ShopOrder>("a").Average(a => a.Amount))
                        .Select((o, c) => new { o.Id });

                    string sql = query.ToRendered().Sql;
                    Assert.Contains("AVG", sql, StringComparison.OrdinalIgnoreCase);

                    List<int> actual = query.ToList().Select(x => x.Id).OrderBy(x => x).ToList();

                    Assert.Equal(expected, actual);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }
    }
}
