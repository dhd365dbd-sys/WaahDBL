using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// OUTPUT / RETURNING 渲染测试（主计划 §5.4）。
    /// </summary>
    public class OutputTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void Insert_Output单列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty, o.Status })
                    .Values(new OrderProbe { LotNo = "L001", Qty = 100m, Status = "Pending" })
                    .Output<int>(x => x.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\", \"status\")"
                    + " OUTPUT inserted.Id VALUES (@p0, @p1, @p2)",
                    sql);
            }
        }

        [Fact]
        public void Update_Output双参_新旧对照()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Update<OrderProbe>()
                    .Set(o => o.Status, "Paid")
                    .Where(o => o.Id == 1)
                    .Output<OrderStatusSnapshot>((n, o) => new OrderStatusSnapshot
                    {
                        New = n.Status,
                        Old = o.Status
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" SET \"status\" = @p0"
                    + " OUTPUT inserted.status AS New, deleted.status AS Old"
                    + " WHERE \"Id\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void Update_Output整行通配()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Update<OrderProbe>()
                    .Set(o => o.Qty, o => o.Qty - 1m)
                    .Where(o => o.Id == 1)
                    .Output<OrderProbe>((n, o) => n)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" SET \"qty\" = \"qty\" - @p0"
                    + " OUTPUT inserted.Id AS Id, inserted.lot_no AS lot_no,"
                    + " inserted.qty AS qty, inserted.created_at AS created_at,"
                    + " inserted.status AS status"
                    + " WHERE \"Id\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void Delete_Output单列_deleted伪表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Delete<OrderProbe>()
                    .Where(o => o.Status == "Cancelled")
                    .Output<int>(x => x.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\""
                    + " OUTPUT deleted.Id"
                    + " WHERE \"status\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void Delete_Output整行通配_deleted伪表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Delete<OrderProbe>()
                    .Where(o => o.Id == 1)
                    .Output<OrderProbe>(x => x)
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\""
                    + " OUTPUT deleted.Id AS Id, deleted.lot_no AS lot_no,"
                    + " deleted.qty AS qty, deleted.created_at AS created_at,"
                    + " deleted.status AS status"
                    + " WHERE \"Id\" = @p0",
                    sql);
            }
        }

        // ═══════════════════════════════════════════════════════════════════
        // V32 新增：匿名类型投影（Bug4 —— 此前抛「只支持伪表列引用」）
        //
        // 与上面 MemberInit 形态（new Foo { A = i.A }）的区别只在**有没有显式成员名**：
        //   new { i.Id }        → NewExpression（成员名由编译器从表达式推，别名 = "Id"）
        //   new { X = i.Id }    → MemberInitExpression（别名 = "X"）
        // SQL 上两者等价（列 + AS 别名），只是别名来源不同 ⇒ 用同一套渲染断言钉住。
        // ═══════════════════════════════════════════════════════════════════

        [Fact]
        public void Insert_Output匿名类型_单参()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo })
                    .Values(new OrderProbe { LotNo = "L001" })
                    .Output<object>(i => new { i.Id, i.Status })
                    .ToRendered().Sql;

                // 别名 = 匿名类型属性名（编译器从表达式推）。属性顺序 = 书写顺序。
                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\")"
                    + " OUTPUT inserted.Id AS Id, inserted.status AS Status"
                    + " VALUES (@p0)",
                    sql);
            }
        }

        [Fact]
        public void Insert_Output匿名类型_显式成员名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // new { X = i.Id } —— 这一形态走的是 MemberInitExpression 分支，
                // 与 NewExpression 分支的别名都取「成员名」，故产物应与 MemberInit DTO 同形。
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo })
                    .Values(new OrderProbe { LotNo = "L001" })
                    .Output<object>(i => new { Key = i.Id })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\")"
                    + " OUTPUT inserted.Id AS Key"
                    + " VALUES (@p0)",
                    sql);
            }
        }

        [Fact]
        public void Update_Output匿名类型_双参新旧对照()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Update<OrderProbe>()
                    .Set(o => o.Status, "Paid")
                    .Where(o => o.Id == 1)
                    .Output<object>((n, o) => new { New = n.Status, Old = o.Status })
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" SET \"status\" = @p0"
                    + " OUTPUT inserted.status AS New, deleted.status AS Old"
                    + " WHERE \"Id\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void Delete_Output匿名类型_单参()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Delete<OrderProbe>()
                    .Where(o => o.Id == 1)
                    .Output<object>(d => new { d.Id, d.LotNo })
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\""
                    + " OUTPUT deleted.Id AS Id, deleted.lot_no AS LotNo"
                    + " WHERE \"Id\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void Insert_Output匿名类型_属性名与列名不同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 列名 lot_no ≠ 属性名 LotNo —— 别名取匿名类型的**属性名**（LotNo），
                // 列位置取**列名**（lot_no）。两者错位是最难查的那种 bug。
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.Qty })
                    .Values(new OrderProbe { Qty = 1m })
                    .Output<object>(i => new { i.LotNo, i.Qty })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"qty\")"
                    + " OUTPUT inserted.lot_no AS LotNo, inserted.qty AS Qty"
                    + " VALUES (@p0)",
                    sql);
            }
        }

        [Fact]
        public void Insert_Output匿名类型_列数与构造参数一致_不抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 正对照：匿名类型的构造参数个数**必然**等于属性个数，
                // 而 ResolveConstructor 正是按 lambda 里 new{} 的**类型**去找构造
                // （不是按 TResult）⇒ 这条路径恒能命中，不会误抛。
                // 之所以单列一条：说明「ResolveConstructor 抛」只对手写具名类型可达，
                // 匿名类型这条主路径是安全的。
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo })
                    .Values(new OrderProbe { LotNo = "L001" })
                    .Output<object>(i => new { i.Id, i.Status })
                    .ToRendered().Sql;

                Assert.Contains("OUTPUT inserted.Id AS Id", sql);
            }
        }
    }

    /// <summary>UPDATE 双参 OUTPUT 的结果 DTO。</summary>
    public class OrderStatusSnapshot
    {
        public string New { get; set; }

        public string Old { get; set; }
    }
}
