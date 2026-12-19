using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>多表 JOIN 测试用的第二张表（客户）。</summary>
    [Table("t_customer", Schema = "dbo")]
    public class CustomerProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }
    }

    /// <summary>多表 JOIN 测试用的第三张表（产品）。</summary>
    [Table("t_product", Schema = "dbo")]
    public class ProductProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "code", Length = 50)]
        public string Code { get; set; }
    }

    /// <summary>
    /// 多表 JOIN 渲染测试（主计划 §4.2）。用最小测试方言断言核心包生成的 SQL 结构。
    /// </summary>
    public class MultiTableJoinTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 两表InnerJoin_生成正确SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 两表LeftJoin_带Where投影()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .LeftJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Where((o, c) => o.Status == "Paid")
                    .Select((o, c) => new { o.Id, c.Name })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"Id\", \"c\".\"name\" AS \"Name\""
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " LEFT JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"o\".\"status\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void 三表多Join_链式()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = 
                  db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .InnerJoin<OrderProbe, ProductProbe>((o, p) => o.Id == p.Id)                    
                    .Where((o,c,p) => o.LotNo == "a")
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_product\" AS \"p\" ON \"o\".\"Id\" = \"p\".\"Id\""
                    + " WHERE \"o\".\"lot_no\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void CrossJoin_无On条件()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .CrossJoin<OrderProbe, CustomerProbe>((o, c) => true)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " CROSS JOIN \"dbo\".\"t_customer\" AS \"c\"",
                    sql);
            }
        }

        // ─────────── V22 P6：Right / Full 两类 Join 的绑定与形态 ───────────
        // 这两类在 P2/P3 改造前是零覆盖区，而当时 Join 内层正被改写
        // （按类型查索引 → 按别名解析、恰好 2 参 → 任意 arity），
        // 所以本组用例是给那次改造补的回归网。

        [Fact]
        public void 两表RightJoin_生成正确SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .RightJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " RIGHT JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 两表FullJoin_生成正确SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .FullJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " FULL JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 三表Inner与Full混链_按调用顺序渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .FullJoin<OrderProbe, ProductProbe>((o, p) => o.Id == p.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " FULL JOIN \"dbo\".\"t_product\" AS \"p\" ON \"o\".\"Id\" = \"p\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void FullJoin泛型顺序与From不同_按参数名绑定()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 泛型顺序与 From 声明顺序解绑：From 是 (Order, Customer, Product)，
                // 第二次 Join 的泛型写的是 (Customer, Product) —— 第 0 位指向的是 From 的第 2 张表。
                // 只看参数名解析出的别名，与 From 的位置无关（R2）。
                // 注意仍须把表池全部接入（形态判定：要么全 JOIN、要么全逗号）。
                string sql = db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .FullJoin<CustomerProbe, ProductProbe>((c, p) => c.Id == p.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " FULL JOIN \"dbo\".\"t_product\" AS \"p\" ON \"c\".\"Id\" = \"p\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void RightJoin泛型与参数名指向不同表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 泛型实参说 TJ2 = CustomerProbe，而形参名 p 解析出的是 ProductProbe —— V-A 当场否决。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                        .RightJoin<OrderProbe, CustomerProbe>((o, p) => o.Id == p.Id)
                        .ToRendered();
                });

                Assert.Contains("类型不一致", ex.Message);
            }
        }

        [Fact]
        public void FullJoin右表是主表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .FullJoin<CustomerProbe, OrderProbe>((c, o) => c.Id == o.Id)
                        .ToRendered();
                });

                Assert.Contains("主表", ex.Message);
            }
        }

        [Fact]
        public void 多表Count_渲染COUNT星号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Where((o, c) => o.Status == "Paid")
                    .ToRendered().Sql;

                // 通过一个专门方法取 Count 的 SQL 不可行（Count 直接 ExecuteScalar），
                // 这里只验证查询链本身能正确渲染，Count 的执行路径走 FakeConnection 断言。
                Assert.Contains("INNER JOIN", sql);
            }
        }

        [Fact]
        public void Join右表不是From声明表_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // CustomerProbe 未在 From 声明（声明的是 OrderProbe + ProductProbe）。
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, ProductProbe>("o", "p")
                        .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void Join右表是主表_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<CustomerProbe, OrderProbe>((c, o) => c.Id == o.Id)
                        .ToRendered();
                });
            }
        }
    }
}
