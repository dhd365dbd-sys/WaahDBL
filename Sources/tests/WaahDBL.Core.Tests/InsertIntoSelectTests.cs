using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// INSERT INTO SELECT 测试（主计划 §5.1.3）：模式 A 列对齐 + 模式 B 显式映射。
    /// </summary>
    public class InsertIntoSelectTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 模式A_列对齐()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty, o.Status })
                    .From(
                        db.From<OrderProbe>()
                            .Where(o => o.Status == "Closed")
                            .Select(o => new { o.LotNo, o.Qty, o.Status })
                    )
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\", \"status\")"
                    + " SELECT \"lot_no\" AS \"LotNo\", \"qty\" AS \"Qty\", \"status\" AS \"Status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"status\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void 模式A_列数不匹配_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .Columns(o => new { o.LotNo, o.Qty, o.Status })  // 3 列
                        .From(
                            db.From<OrderProbe>()
                                .Select(o => new { o.LotNo, o.Qty })     // 2 列
                        )
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void 模式B_显式列映射_表达式()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty, o.Status })
                    .From(
                        (col, src) => new
                        {
                            LotNo = src.LotNo,
                            Qty = src.Qty * 2m,
                            Status = "Archived"
                        },
                        db.From<OrderProbe>("o").Where(o => o.Status == "Closed")
                    )
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\", \"status\")"
                    + " SELECT \"o\".\"lot_no\", \"o\".\"qty\" * @p0, @p1"
                    + " FROM \"dbo\".\"t_order\" AS \"o\" WHERE \"o\".\"status\" = @p2",
                    sql);
            }
        }

        [Fact]
        public void 模式B_带聚合和分组()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty })
                    .From(
                        (col, src) => new
                        {
                            LotNo = src.LotNo,
                            Qty = src.Qty
                        },
                        db.From<OrderProbe>("o").Where(o => o.Id > 0)
                    )
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\")"
                    + " SELECT \"o\".\"lot_no\", \"o\".\"qty\""
                    + " FROM \"dbo\".\"t_order\" AS \"o\" WHERE \"o\".\"Id\" > @p0",
                    sql);
            }
        }

        [Fact]
        public void 模式B_列数不匹配_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .Columns(o => new { o.LotNo, o.Qty, o.Status })  // 3 列
                        .From(
                            (col, src) => new
                            {
                                LotNo = src.LotNo,
                                Qty = src.Qty
                            },
                            db.From<OrderProbe>("o")
                        )
                        .ToRendered();
                });
            }
        }
    }
}
