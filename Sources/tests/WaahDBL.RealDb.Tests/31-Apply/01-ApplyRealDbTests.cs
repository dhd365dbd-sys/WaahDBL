using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Apply
{
    /// <summary>
    /// <b>横向连接（APPLY / LATERAL）的真库执行验收</b>（V89 B0 新增）。
    /// <para>
    /// 为什么必须补这一条：审计发现 <c>OracleRenderer.RenderApply</c> 是从
    /// <c>PostgreSqlRenderer</c> 逐字复制的，输出 <c>INNER JOIN LATERAL</c> ——
    /// 而 Oracle 12c+ 只有 <c>CROSS APPLY</c> / <c>OUTER APPLY</c>，<b>没有 LATERAL 关键字</b>。
    /// 这个错误此前只被<b>方言金样</b>覆盖（金样断言的正是错的写法），真库一次都没跑过，
    /// 所以「渲染对 ≠ 真跑过」这句话在这里是字面意义上的教训。
    /// </para>
    /// <para>
    /// 数据用三张 <c>smoke_</c> 表：客户 4 位，订单 6 张（Alice 2、Bob 2、Carol 1、Dave 0）。
    /// OUTER APPLY 的期望因此是「每位客户一行、Dave 的订单列为 NULL」——
    /// 这同时验证了「左表保留」与「右表为 NULL 时的物化」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ApplyRealDbTests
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

        /// <summary>
        /// <b>OUTER APPLY 四库真跑</b>：每位客户取金额最大的那一张订单。
        /// <para>
        /// 期望：Alice → ORD-002（200）、Bob → ORD-004（400）、Carol → ORD-005（50）、Dave → null。
        /// 若方言写成了 <c>LEFT JOIN LATERAL</c>（Oracle 的旧实现），这里会在执行期报语法错，
        /// 而不是像金样那样「断言通过但库不认」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void OuterApply_每客户取最大订单_真库执行(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 无 APPLY 也无 LATERAL ⇒ 构建期否决，见本文件末尾那条用例。
                return;
            }

            WithTables(engine, db =>
            {
                List<CustomerOrderRow> rows = db.From<Customer, ShopOrder>("c", "o")
                    .WithApply<Customer, ShopOrder>("o", ApplyKind.Outer,
                        c => db.From<ShopOrder>("o0")
                            .Where(x => x.CustomerId == c.Id)
                            .Select(x => new ShopOrder
                            {
                                Id = x.Id,
                                CustomerId = x.CustomerId,
                                OrderNo = x.OrderNo,
                                Amount = x.Amount,
                                Status = x.Status
                            })
                            .OrderBy(r => new object[] { r.Amount.Desc() })
                            .Take(1))
                    .Select((c, o) => new CustomerOrderRow { Name = c.Name, OrderNo = o.OrderNo })
                    .ToList();

                Assert.Equal(4, rows.Count);

                Dictionary<string, string> byName = rows.ToDictionary(x => x.Name, x => x.OrderNo);
                Assert.Equal("ORD-002", byName["Alice"]);
                Assert.Equal("ORD-004", byName["Bob"]);
                Assert.Equal("ORD-005", byName["Carol"]);
                Assert.Null(byName["Dave"]);
            });
        }

        /// <summary>
        /// <b>CROSS APPLY 四库真跑</b>：没有订单的客户（Dave）被丢掉，只剩 3 行。
        /// <para>
        /// 与 OUTER 版对照存在：只测 OUTER 时，把 CROSS 写成 OUTER（或反之）不会被发现。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CrossApply_无订单客户被丢掉_真库执行(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                return;
            }

            WithTables(engine, db =>
            {
                List<CustomerOrderRow> rows = db.From<Customer, ShopOrder>("c", "o")
                    .WithApply<Customer, ShopOrder>("o", ApplyKind.Cross,
                        c => db.From<ShopOrder>("o0")
                            .Where(x => x.CustomerId == c.Id)
                            .Select(x => new ShopOrder
                            {
                                Id = x.Id,
                                CustomerId = x.CustomerId,
                                OrderNo = x.OrderNo,
                                Amount = x.Amount,
                                Status = x.Status
                            })
                            .OrderBy(r => new object[] { r.Amount.Desc() })
                            .Take(1))
                    .Select((c, o) => new CustomerOrderRow { Name = c.Name, OrderNo = o.OrderNo })
                    .ToList();

                Assert.Equal(3, rows.Count);
                Assert.DoesNotContain(rows, x => x.Name == "Dave");
            });
        }

        /// <summary>SQLite：申请向连接必须在<b>构建期</b>抛（能力位双 false）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void Sqlite_Apply_构建期否决()
        {
            WithTables(DbEngine.Sqlite, db =>
            {
                Assert.Throws<WaahDBL.NotSupportedException>(() =>
                    db.From<Customer, ShopOrder>("c", "o")
                        .WithApply<Customer, ShopOrder>("o", ApplyKind.Cross,
                            c => db.From<ShopOrder>("o0")
                                .Where(x => x.CustomerId == c.Id)
                                .Select(x => new ShopOrder { Id = x.Id, OrderNo = x.OrderNo })
                                .Take(1))
                        .Select((c, o) => new CustomerOrderRow { Name = c.Name, OrderNo = o.OrderNo })
                        .ToRendered());
            });
        }

        /// <summary>投影目标（具名类型，避免匿名类型在 xUnit 断言里的可读性问题）。</summary>
        public sealed class CustomerOrderRow
        {
            public string Name { get; set; }
            public string OrderNo { get; set; }
        }
    }
}
