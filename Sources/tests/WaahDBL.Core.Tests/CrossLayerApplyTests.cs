using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>跨层 Apply 测试用的退款明细实体（含 order_id / customer_id / lot_no / amount）。</summary>
    [Table("t_refund_detail", Schema = "dbo")]
    public class RefundDetailProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "customer_id")]
        public int CustomerId { get; set; }

        [Column(Name = "lot_no", Length = 50)]
        public string LotNo { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 6)]
        public decimal Amount { get; set; }
    }

    /// <summary>跨层 Apply 测试用的物料订单实体（有 order_id / lot_no / qty，用于内层子查询按批次汇总）。</summary>
    [Table("t_material_order", Schema = "dbo")]
    public class MaterialOrderProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "lot_no", Length = 50)]
        public string LotNo { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }
    }

    /// <summary>跨层 Apply 测试用的审计实体（退款审计，用于 L6 嵌套 Apply）。</summary>
    [Table("t_audit", Schema = "dbo")]
    public class AuditProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "refund_id")]
        public int RefundId { get; set; }

        [Column(Name = "audit_at")]
        public DateTime AuditAt { get; set; }
    }

    /// <summary>
    /// 跨层相关 Apply 渲染测试（V21 §阶段三）：L2 内层 Join、L5 内层嵌 WithSubQuery + 跨层引用、L6 嵌套 Apply。
    /// </summary>
    public class CrossLayerApplyTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void L2_内层Join_渲染派生表与Join()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, RefundDetailProbe>("o", "r")
                    .WithApply<OrderProbe, RefundDetailProbe>("r", ApplyKind.Cross,
                        o => db.From<RefundDetailProbe, CustomerProbe>("r0", "c")
                            .InnerJoin<RefundDetailProbe, CustomerProbe>((r0, c) => r0.CustomerId == c.Id)
                            .Where((r0, c) => r0.OrderId == o.Id)
                            .Select<RefundDetailProbe, RefundDetailProbe>(r0 => new RefundDetailProbe { OrderId = r0.OrderId, Amount = r0.Amount }))
                    .Select((o, r) => new { o.Id, r.Amount })
                    .ToRendered().Sql;

                Assert.Contains("CROSS APPLY (SELECT", sql);
                Assert.Contains("INNER JOIN \"dbo\".\"t_customer\" AS \"c\"", sql);
                Assert.Contains("ON \"r0\".\"customer_id\" = \"c\".\"Id\"", sql);
                Assert.Contains("WHERE \"r0\".\"order_id\" = \"o\".\"Id\"", sql);
            }
        }

        [Fact]
        public void L5_内层嵌WithSubQuery_跨层引用最外层()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, RefundDetailProbe>("o", "r")
                    .WithApply<OrderProbe, RefundDetailProbe>("r", ApplyKind.Cross,
                        o => db.From<RefundDetailProbe, LotTotal>("r0", "lt")
                            .WithSubQuery("lt", () => db.From<MaterialOrderProbe>("m")
                                .Where(m => m.OrderId == o.Id)
                                .GroupBy(m => new object[] { m.LotNo })
                                .Select(m => new LotTotal { LotNo = m.LotNo, Total = Sql.Sum(m.Qty) }))
                            .InnerJoin<RefundDetailProbe, LotTotal>((r0, lt) => r0.LotNo == lt.LotNo)
                            .Where((r0, lt) => r0.OrderId == o.Id)
                            .Select<RefundDetailProbe, RefundDetailProbe>(r0 => new RefundDetailProbe { OrderId = r0.OrderId, Amount = r0.Amount }))
                    .Select((o, r) => new { o.Id, r.Amount })
                    .ToRendered().Sql;

                Assert.Contains("CROSS APPLY (SELECT", sql);
                Assert.Contains("INNER JOIN (SELECT", sql);
                // 跨层相关：最内层 m 引用最外层 o。
                Assert.Contains("WHERE \"m\".\"order_id\" = \"o\".\"Id\"", sql);
                // Apply 内层自身的 Where 也引用最外层 o。
                Assert.Contains("\"r0\".\"order_id\" = \"o\".\"Id\"", sql);
                Assert.Contains("GROUP BY \"m\".\"lot_no\"", sql);
            }
        }

        [Fact]
        public void L4_四层嵌套Apply_最内层跨三层引用最外层()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, RefundDetailProbe>("o", "r")
                    .WithApply<OrderProbe, RefundDetailProbe>("r", ApplyKind.Cross,
                        o => db.From<RefundDetailProbe, AuditProbe>("r0", "a")
                            .WithApply<RefundDetailProbe, AuditProbe>("a", ApplyKind.Cross,
                                r0 => db.From<AuditProbe, RefundDetailProbe>("a0", "r1")
                                    .WithApply<AuditProbe, RefundDetailProbe>("r1", ApplyKind.Cross,
                                        a0 => db.From<RefundDetailProbe>("r2")
                                            .Where(x => x.OrderId == o.Id)
                                            .Select(x => new RefundDetailProbe { OrderId = x.OrderId, Amount = x.Amount }))
                                    .Where((a0, r1) => a0.RefundId == r0.Id)
                                    .Select<AuditProbe, AuditProbe>(a0 => new AuditProbe { RefundId = a0.RefundId, AuditAt = a0.AuditAt }))
                            .Where((r0, a) => r0.OrderId == o.Id)
                            .Select<RefundDetailProbe, RefundDetailProbe>(r0 => new RefundDetailProbe { OrderId = r0.OrderId, Amount = r0.Amount }))
                    .Select((o, r) => new { o.Id, r.Amount })
                    .ToRendered().Sql;

                // 四层嵌套 APPLY 全部展开。
                Assert.Contains("CROSS APPLY (SELECT", sql);
                // 最内层 r2 跨三层引用最外层 o。
                Assert.Contains("\"r2\".\"order_id\" = \"o\".\"Id\"", sql);
                // 层3 内层 a0 引用层2 的 r0。
                Assert.Contains("\"a0\".\"refund_id\" = \"r0\".\"Id\"", sql);
            }
        }

        [Fact]
        public void Depth6_六层嵌套_最内层跨五层引用最外层()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, RefundDetailProbe>("o", "l1")
                    .WithApply<OrderProbe, RefundDetailProbe>("l1", ApplyKind.Cross,
                        o => db.From<RefundDetailProbe, RefundDetailProbe>("p2", "l2")
                            .WithApply<RefundDetailProbe, RefundDetailProbe>("l2", ApplyKind.Cross,
                                p2 => db.From<RefundDetailProbe, RefundDetailProbe>("p3", "l3")
                                    .WithApply<RefundDetailProbe, RefundDetailProbe>("l3", ApplyKind.Cross,
                                        p3 => db.From<RefundDetailProbe, RefundDetailProbe>("p4", "l4")
                                            .WithApply<RefundDetailProbe, RefundDetailProbe>("l4", ApplyKind.Cross,
                                                p4 => db.From<RefundDetailProbe, RefundDetailProbe>("p5", "l5")
                                                    .WithApply<RefundDetailProbe, RefundDetailProbe>("l5", ApplyKind.Cross,
                                                        p5 => db.From<RefundDetailProbe>("p6")
                                                            .Where(x => x.OrderId == o.Id)
                                                            .Select(x => new RefundDetailProbe { OrderId = x.OrderId, Amount = x.Amount }))
                                                    .Where((p5, l5) => p5.OrderId == o.Id)
                                                    .Select<RefundDetailProbe, RefundDetailProbe>(p5 => new RefundDetailProbe { OrderId = p5.OrderId, Amount = p5.Amount }))
                                            .Where((p4, l4) => p4.OrderId == o.Id)
                                            .Select<RefundDetailProbe, RefundDetailProbe>(p4 => new RefundDetailProbe { OrderId = p4.OrderId, Amount = p4.Amount }))
                                    .Where((p3, l3) => p3.OrderId == o.Id)
                                    .Select<RefundDetailProbe, RefundDetailProbe>(p3 => new RefundDetailProbe { OrderId = p3.OrderId, Amount = p3.Amount }))
                            .Where((p2, l2) => p2.OrderId == o.Id)
                            .Select<RefundDetailProbe, RefundDetailProbe>(p2 => new RefundDetailProbe { OrderId = p2.OrderId, Amount = p2.Amount }))
                    .Select((o, l1) => new { o.Id, l1.Amount })
                    .ToRendered().Sql;

                // 5 个 WithApply → 5 个 CROSS APPLY（六层 SELECT 嵌套）。
                Assert.Equal(5, CountOf(sql, "CROSS APPLY"));
                // 最内层 p6 跨五层引用最外层 o；每一层内层也都引用 o。
                Assert.Contains("\"p6\".\"order_id\" = \"o\".\"Id\"", sql);
                Assert.Contains("\"p2\".\"order_id\" = \"o\".\"Id\"", sql);
                // 派生表别名逐层闭合。
                Assert.Contains(") AS \"l5\"", sql);
                Assert.Contains(") AS \"l1\"", sql);
            }
        }

        private static int CountOf(string text, string token)
        {
            int count = 0;
            int at = text.IndexOf(token, StringComparison.Ordinal);
            while (at >= 0)
            {
                count++;
                at = text.IndexOf(token, at + token.Length, StringComparison.Ordinal);
            }
            return count;
        }

        [Fact]
        public void L6_嵌套Apply_内层引用中层表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, RefundDetailProbe>("o", "r")
                    .WithApply<OrderProbe, RefundDetailProbe>("r", ApplyKind.Cross,
                        o => db.From<RefundDetailProbe, AuditProbe>("r0", "a")
                            .WithApply<RefundDetailProbe, AuditProbe>("a", ApplyKind.Cross,
                                r0 => db.From<AuditProbe>("a0")
                                    .Where(x => x.RefundId == r0.Id)
                                    .Select(x => new AuditProbe { RefundId = x.RefundId, AuditAt = x.AuditAt })
                                    .OrderBy<AuditProbe>(x => new object[] { x.AuditAt.Desc() })
                                    .Take(1))
                            .Where((r0, a) => r0.OrderId == o.Id)
                            .Select<RefundDetailProbe, RefundDetailProbe>(r0 => new RefundDetailProbe { OrderId = r0.OrderId, Amount = r0.Amount }))
                    .Select((o, r) => new { o.Id, r.Amount })
                    .ToRendered().Sql;

                Assert.Contains("CROSS APPLY (SELECT", sql);
                // 内层嵌套 Apply：a0 引用中层 r0。
                Assert.Contains("\"a0\".\"refund_id\" = \"r0\".\"Id\"", sql);
                // 中层 Apply 内层 Where 引用最外层 o。
                Assert.Contains("\"r0\".\"order_id\" = \"o\".\"Id\"", sql);
            }
        }
    }
}
