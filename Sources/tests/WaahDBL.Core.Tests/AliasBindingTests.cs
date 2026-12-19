using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// P2 内层绑定改造的兑现测试（Join 从「按类型查索引」切到「按别名解析」）。
    /// <para>
    /// ① <b>自连接</b>：同类型两张表、不同别名 —— 旧机制下 <c>IndexOf(Type)</c> 永远命中第一个，
    /// 右表必然被判成主表而抛异常，所以自连接根本不可表达；现在靠别名区分。
    /// </para>
    /// <para>
    /// ② <b>V-A 校验</b>：泛型实参（按位置给类型）与 lambda 参数名（给别名）指向不同表时，
    /// 构建期当场抛，不再静默生成指向另一张表的错列。
    /// </para>
    /// </summary>
    public class AliasBindingTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 自连接_同类型两别名_生成正确SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, OrderProbe>("parent", "child")
                    .InnerJoin<OrderProbe, OrderProbe>((parent, child) => parent.Id == child.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"parent\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"child\""
                    + " ON \"parent\".\"Id\" = \"child\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 自连接_两别名在Where与Select里各归各的()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, OrderProbe>("a", "b")
                    .InnerJoin<OrderProbe, OrderProbe>((a, b) => a.Id == b.Id)
                    .Where((a, b) => a.LotNo == b.LotNo)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"a\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"b\" ON \"a\".\"Id\" = \"b\".\"Id\""
                    + " WHERE \"a\".\"lot_no\" = \"b\".\"lot_no\"",
                    sql);
            }
        }

        [Fact]
        public void Join泛型与参数名指向不同表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 泛型写 (CustomerProbe, OrderProbe)，参数名却写 (o, c) ——
                // 别名 o 声明的是 OrderProbe、c 声明的是 CustomerProbe，恰好反了。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<CustomerProbe, OrderProbe>((o, c) => o.Id == c.Id)
                        .ToRendered();
                });

                Assert.Contains("类型不一致", ex.Message);
            }
        }

        [Fact]
        public void 局部投影泛型与参数名指向不同表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 泛型说 CustomerProbe，参数名 o 却是 OrderProbe 的别名 ——
                // 旧机制会静默生成 "o"."Id"（OrderProbe 的列），正是要消灭的错列。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .Select<CustomerProbe, int>(o => o.Id)
                        .ToRendered();
                });

                Assert.Contains("泛型实参", ex.Message);
            }
        }

        [Fact]
        public void Join参数名不是任何别名_构建期抛并提示正确别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<CustomerProbe, OrderProbe>((c, x) => c.Id == x.Id)
                        .ToRendered();
                });

                Assert.Contains("别名", ex.Message);
            }
        }

        [Fact]
        public void 泛型顺序可与From不同_按参数名绑定_V22_R2()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // From 声明顺序是 (Order, Customer, Product)，这里的泛型顺序写成 (Customer, Order) —— 合法。
                // 第 i 个泛型实参只需与第 i 个参数名解析出的表一致，不需要跟 From 的顺序挂钩。
                string sql = db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .InnerJoin<OrderProbe, ProductProbe>((o, p) => o.Id == p.Id)
                    .Select<CustomerProbe, OrderProbe, int>((c, o) => c.Id)
                    //.Select((o,c, p) => c.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"c\".\"Id\" FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_product\" AS \"p\" ON \"o\".\"Id\" = \"p\".\"Id\"",
                    sql);
            }
        }
    }
}
