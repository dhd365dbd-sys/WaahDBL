using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// DML 渲染测试（主计划 §5.1/5.2/5.3）：INSERT / UPDATE / DELETE。
    /// </summary>
    public class DmlTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void Insert_单行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty, o.Status })
                    .Values(new OrderProbe { LotNo = "L001", Qty = 100m, Status = "Pending" })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\", \"status\")"
                    + " VALUES (@p0, @p1, @p2)",
                    sql);
            }
        }

        [Fact]
        public void Update_常量Set加Where()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Update<OrderProbe>()
                    .Set(o => o.Status, "Paid")
                    .Where(o => o.Id == 1)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" SET \"status\" = @p0 WHERE \"Id\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void Update_自引用表达式Set()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Update<OrderProbe>()
                    .Set(o => o.Qty, o => o.Qty - 10m)
                    .Set(o => o.Status, "Paid")
                    .Where(o => o.Id == 1)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" SET \"qty\" = \"qty\" - @p0, \"status\" = @p1"
                    + " WHERE \"Id\" = @p2",
                    sql);
            }
        }

        [Fact]
        public void Delete_单表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Delete<OrderProbe>()
                    .Where(o => o.Status == "Cancelled")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\" WHERE \"status\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void Update_同一列Set两次_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Update<OrderProbe>()
                        .Set(o => o.Status, "A")
                        .Set(o => o.Status, "B")
                        .ToRendered();
                });
            }
        }
    }
}
