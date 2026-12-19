using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// P3 兑现测试：V22 R1「表集合算子 arity 1..N 完整族」。
    /// <para>
    /// 规则：<c>IFrom&lt;T1..Tn&gt;</c> 上的 5 类 JOIN / Where / GroupBy / Select
    /// （以及 <c>IGroupResult</c> 上的 Having / HavingIf / …）
    /// 都提供 <b>arity = 1..n 的显式泛型形态</b>，另保留一个不带方法级泛型的
    /// 「全 tuple 自然形态」（等价 arity = n，供隐式 lambda 使用）。
    /// </para>
    /// <para>
    /// ★ <b>OrderBy 是这一族的例外（V36 定版）</b>：只有<b>数组形</b>一种形态 ——
    /// <c>OrderBy&lt;参与排序的表…&gt;(x =&gt; new object[]{ x.A, x.B.Desc() })</c>。
    /// 既没有 <c>OrderByDescending</c>（方向由元素上的 <c>.Desc()</c> 标记给），
    /// 也没有自然形态（自然形态表达不了"这些列各属哪张表"）。
    /// </para>
    /// <para>
    /// 泛型实参按<b>位置</b>给类型，lambda 形参名给别名；两者必须指向同一张表（V-A）。
    /// JOIN 的<b>最后一个</b>泛型实参 = 本次接入的表。
    /// </para>
    /// </summary>
    public class TableSetOverloadFamilyTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ───────────────── ① Where：只声明 1 张表（8 表链上至少 8 个重载的第 1 个） ─────────────────

        [Fact]
        public void Where局部一表_三表链上只声明Product()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .InnerJoin<OrderProbe, ProductProbe>((o, p) => o.Id == p.Id)
                    .Where<ProductProbe>(p => p.Code == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_product\" AS \"p\" ON \"o\".\"Id\" = \"p\".\"Id\""
                    + " WHERE \"p\".\"code\" = @p0",
                    sql);
            }
        }

        // ───────────────── ② Where：顺序自由（泛型顺序 ≠ From 声明顺序） ─────────────────

        [Fact]
        public void Where局部两表_泛型顺序与From相反()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // From 声明顺序是 (Order, Customer)，这里泛型写成 (Customer, Order) —— 合法。
                // 「顺序自由」的准确口径：不按 From 声明顺序，按你自己写的形参顺序；
                // 第 i 个泛型实参只需与第 i 个参数名解析出的表一致。
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Where<CustomerProbe, OrderProbe>((c, o) => c.Id == o.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"c\".\"Id\" = \"o\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void Where局部一表_显式泛型写成另一张表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 泛型说 CustomerProbe，参数名 p 却是 ProductProbe 的别名 —— V-A 当场抛。
                // （参数 p 的静态类型由泛型实参决定，所以这里用 CustomerProbe 的列名保证能编译；
                //   真正被拒绝的是「参数名 → 别名 → 表」这一侧与泛型实参对不上。）
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                        .Where<CustomerProbe>(p => p.Name == "x")
                        .ToRendered();
                });

                Assert.Contains("泛型实参", ex.Message);
            }
        }

        // ───────────────── ③ JOIN：arity 3（ON 引用三张表） ─────────────────

        [Fact]
        public void Join三参_ON引用三张表_最后一个是接入表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 第一次 JOIN 接入 c；第二次 JOIN 的 ON 同时引用 o、c、p，接入的是最后一个 p。
                string sql = db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .InnerJoin<OrderProbe, CustomerProbe, ProductProbe>((o, c, p) => o.Id == c.Id && c.Id == p.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_product\" AS \"p\""
                    + " ON \"o\".\"Id\" = \"c\".\"Id\" AND \"c\".\"Id\" = \"p\".\"Id\"",
                    sql);
            }
        }

        // ───────────────── ④ JOIN：arity 1 是合法签名位，构建期抛 ─────────────────

        [Fact]
        public void Join一参_构建期抛并说明至少需要两张表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<OrderProbe>(o => o.Id == 1)
                        .ToRendered();
                });

                Assert.Contains("至少需要 2 张表", ex.Message);
            }
        }

        // ───────────────── ⑤ OrderBy：多表链上的局部形态（V46 起写在 Select 之后） ─────────────────

        [Fact]
        public void OrderBy局部一表_多表链上只按Product排序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .InnerJoin<OrderProbe, ProductProbe>((o, p) => o.Id == p.Id)
                    .Select((o, c, p) => new { o.Id, p.Code })
                    .OrderBy<ProductProbe>(p => new object[] { p.Code })
                    .ToRendered().Sql;

                // ★ V46 重录：多表链不再有「无投影的 SELECT *」+ OrderBy 组合 —— 排序统一在 Select 之后，
                //   故这里显式投影出参与断言的两列，SQL 尾部（只按 Product 表排序）保持不变。
                Assert.Equal(
                    "SELECT \"o\".\"Id\", \"p\".\"code\" AS \"Code\" FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_product\" AS \"p\" ON \"o\".\"Id\" = \"p\".\"Id\""
                    + " ORDER BY \"p\".\"code\"",
                    sql);
            }
        }

        // ───────────────── ⑥ IGroupResult：Having 的显式族（旧版恒只有 <TJ1>） ─────────────────

        [Fact]
        public void Having显式两表_分组链上可声明两张表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .GroupBy<OrderProbe>(o => new object[] { o.LotNo })
                    .Having<OrderProbe, CustomerProbe>((o, c) => Sql.Count() > 1)
                    .Select<OrderProbe, OrderProbe>(o => new OrderProbe { LotNo = o.LotNo })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY \"o\".\"lot_no\"", sql);
                Assert.Contains("HAVING COUNT(*) > @p0", sql);

                // 聚合条件来自 HAVING，参数只收集了一次（@p1 不该出现）。
                Assert.DoesNotContain("@p1", sql);
            }
        }

        // ───────────────── ⑦ DML：Where 的 arity 1（旧版只有 2/3/4/5） ─────────────────

        [Fact]
        public void 多表Update_Where只声明一张表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe>(o => o.Status == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"o\" SET \"o\".\"status\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"o\".\"status\" = @p1",
                    sql);
            }
        }

        // ───────────────── ⑧ 单表链：显式形态与自然形态等价（R3 覆盖 n = 1） ─────────────────

        [Fact]
        public void 单表链_显式泛型形态与自然形态等价()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string natural = db.From<OrderProbe>("o")
                    .Where(o => o.Id > 0)
                    .ToRendered().Sql;

                string explicitForm = db.From<OrderProbe>("o")
                    .Where<OrderProbe>(o => o.Id > 0)
                    .ToRendered().Sql;

                // 两种写法必须逐字等价（单表链上 TJ1 只能是 T，显式形态不改变任何渲染）。
                Assert.Equal(natural, explicitForm);
                Assert.Contains("WHERE \"o\".\"Id\" > @p0", natural);
            }
        }

        [Fact]
        public void 单表链_显式泛型写成别的表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 单表链的表集合只有一个元素 —— 写别的表就是超纲，构建期抛。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Where<CustomerProbe>(o => o.Id > 0)
                        .ToRendered();
                });

                Assert.Contains("单表链的表集合只有一个元素", ex.Message);
            }
        }

        [Fact]
        public void 单表链_排序与投影的显式形态()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ V46：两条显式形态现在**前后相接**（投影在前、排序在后）——
                //   排序统一到投影链，不再有「Select 之前的 OrderBy」可以与之共存。
                string sql = db.From<OrderProbe>("o")
                    .Select<OrderProbe, int>(o => o.Id)
                    .OrderBy<OrderProbe>(o => new object[] { o.Id })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"Id\" FROM \"dbo\".\"t_order\" AS \"o\" ORDER BY \"o\".\"Id\"",
                    sql);
            }
        }
    }
}
