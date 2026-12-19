using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>WithSubQuery 测试用的投影类（无 [Table]，靠 WithSubQuery 填充成派生表）。</summary>
    public class LotTotal
    {
        public string LotNo { get; set; }
        public decimal Total { get; set; }
    }

    /// <summary>WithSubQuery 测试用的物料批次实体（有 LotNo，用于按批次汇总）。</summary>
    [Table("t_material_lot", Schema = "dbo")]
    public class MaterialLotProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "lot_no", Length = 50)]
        public string LotNo { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }
    }

    /// <summary>
    /// WithSubQuery（V21 §阶段一）渲染测试：非相关子查询作派生表，逗号 / Join 两种挂载。
    /// </summary>
    public class WithSubQueryTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 逗号挂载_渲染From表_逗号_派生表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, LotTotal>("o", "lt")
                    .WithSubQuery("lt", () => db.From<MaterialLotProbe>("m")
                        .GroupBy(m => new object[] { m.LotNo })
                        .Select(m => new LotTotal { LotNo = m.LotNo, Total = Sql.Sum(m.Qty) }))
                    .Where((o, lt) => o.LotNo == lt.LotNo)
                    .Select((o, lt) => new { o.Id, lt.Total })
                    .ToRendered().Sql;

                Assert.Contains("FROM \"dbo\".\"t_order\" AS \"o\", (SELECT", sql);
                Assert.Contains(") AS \"lt\"", sql);
                Assert.Contains("WHERE \"o\".\"lot_no\" = \"lt\".\"LotNo\"", sql);
            }
        }

        [Fact]
        public void Join挂载_渲染LeftJoin_派生表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, LotTotal>("o", "lt")
                    .WithSubQuery("lt", () => db.From<MaterialLotProbe>("m")
                        .GroupBy(m => new object[] { m.LotNo })
                        .Select(m => new LotTotal { LotNo = m.LotNo, Total = Sql.Sum(m.Qty) }))
                    .LeftJoin<OrderProbe, LotTotal>((o, lt) => o.LotNo == lt.LotNo)
                    .Select((o, lt) => new { o.Id, lt.Total })
                    .ToRendered().Sql;

                Assert.Contains("LEFT JOIN (SELECT", sql);
                Assert.Contains(") AS \"lt\" ON", sql);
                Assert.Contains("\"o\".\"lot_no\" = \"lt\".\"LotNo\"", sql);
            }
        }

        [Fact]
        public void 类型错配_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(() =>
                    db.From<OrderProbe, LotTotal>("o", "lt")
                        .WithSubQuery<RefundProbe>("lt", () => db.From<RefundProbe>("r")
                            .Select(r => new RefundProbe { OrderId = r.OrderId, Amount = r.Amount }))
                        .Select((o, lt) => new { o.Id }));
            }
        }

        [Fact]
        public void 占位是物理表_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // RefundProbe 有 [Table]，是物理表，不能用 WithSubQuery 替换。
                Assert.Throws<WaahDBL.NotSupportedException>(() =>
                    db.From<OrderProbe, RefundProbe>("o", "r")
                        .WithSubQuery<RefundProbe>("r", () => db.From<RefundProbe>("r0")
                            .Select(x => new RefundProbe { OrderId = x.OrderId, Amount = x.Amount }))
                        .Select((o, r) => new { o.Id }));
            }
        }

        [Fact]
        public void 别名不存在_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(() =>
                    db.From<OrderProbe, LotTotal>("o", "lt")
                        .WithSubQuery<LotTotal>("xx", () => db.From<MaterialLotProbe>("m")
                            .Select(m => new LotTotal { LotNo = m.LotNo, Total = Sql.Sum(m.Qty) }))
                        .Select((o, lt) => new { o.Id }));
            }
        }

        /// <summary>
        /// V49 守卫：多表链里声明了<b>投影类占位</b>（<c>LotTotal</c> 无 <c>[Table]</c>）
        /// 却没绑定子查询 ⇒ <b>构建期抛</b>。
        /// <para>
        /// 这是<b>补既有洞</b>：此前会静默渲染 <c>FROM …, "LotTotal" AS "lt"</c> ——
        /// 一个不存在的表名，到数据库才报错。
        /// </para>
        /// </summary>
        [Fact]
        public void 投影类占位_未绑定子查询_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe, LotTotal>("o", "lt")
                        .Where((o, lt) => o.LotNo == lt.LotNo)
                        .Select((o, lt) => new { o.Id, lt.Total })
                        .ToRendered();
                });

                Assert.Equal("子查询数据源", ex.Feature);
                Assert.Contains("WithSubQuery", ex.Message);
            }
        }
    }
}
