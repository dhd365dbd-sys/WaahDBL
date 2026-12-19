using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// WithApply（V21 §阶段二）渲染测试：多表占位 + 一层相关/非相关横向连接。
    /// </summary>
    public class WithApplyTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 一层相关_Cross_渲染CROSS_APPLY()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, RefundProbe>("o", "r")
                    .WithApply<OrderProbe, RefundProbe>("r", ApplyKind.Cross,
                        o => db.From<RefundProbe>("r0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new RefundProbe { OrderId = x.OrderId, Amount = x.Amount })
                            .OrderBy<RefundProbe>(x => new object[] { x.Amount.Desc() })
                            .Take(1))
                    .Select((o, r) => new { o.Id, r.Amount })
                    .ToRendered().Sql;

                Assert.Contains("CROSS APPLY (SELECT", sql);
                Assert.Contains("WHERE \"r0\".\"order_id\" = \"o\".\"Id\"", sql);
                Assert.Contains("ORDER BY \"r0\".\"amount\" DESC", sql);
            }
        }

        [Fact]
        public void 一层相关_Outer_渲染OUTER_APPLY()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, RefundProbe>("o", "r")
                    .WithApply<OrderProbe, RefundProbe>("r", ApplyKind.Outer,
                        o => db.From<RefundProbe>("r0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new RefundProbe { OrderId = x.OrderId, Amount = x.Amount })
                            .Take(1))
                    .Select((o, r) => new { o.Id, r.Amount })
                    .ToRendered().Sql;

                Assert.Contains("OUTER APPLY (SELECT", sql);
                Assert.Contains("WHERE \"r0\".\"order_id\" = \"o\".\"Id\"", sql);
            }
        }

        [Fact]
        public void 非相关重载_渲染CROSS_APPLY()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, RefundProbe>("o", "r")
                    .WithApply<RefundProbe>("r", ApplyKind.Cross,
                        () => db.From<RefundProbe>("r0")
                            .Where(x => x.Amount > 100m)
                            .Select(x => new RefundProbe { OrderId = x.OrderId, Amount = x.Amount }))
                    .Select((o, r) => new { o.Id, r.Amount })
                    .ToRendered().Sql;

                Assert.Contains("CROSS APPLY (SELECT", sql);
                Assert.Contains("\"r0\".\"amount\" > @p0", sql);
            }
        }

        [Fact]
        public void 类型错配_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // From 占位是 RefundProbe，但 WithApply 显式声明结果类型 LotTotal → 运行时抛（占位类型 ≠ 结果类型）。
                Assert.Throws<WaahDBL.NotSupportedException>(() =>
                    db.From<OrderProbe, RefundProbe>("o", "r")
                        .WithApply<OrderProbe, LotTotal>("r", ApplyKind.Cross,
                            o => db.From<RefundProbe>("r0")
                                .Select(x => new LotTotal { LotNo = "x", Total = x.Amount }))
                        .Select((o, r) => new { o.Id }));
            }
        }
    }
}
