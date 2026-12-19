using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.3 连接（基础）</b> —— <c>INNER JOIN</c> / <c>LEFT JOIN</c>、三表联查，
    /// 以及联表之后的 <c>WHERE</c> · <c>ORDER BY</c> · 分页 · 投影。
    /// <para>
    /// <b>与 <see cref="FromJoinTests"/> 的分工</b>：那一篇用业务金额数据（销售订单/明细/产品）
    /// 验「行乘出来后<b>算得对不对</b>」；本文件与 `10-`/`11-` 用固定的客户/订单/明细三表，
    /// 系统覆盖连接<b>形态</b>（INNER/LEFT/三表/变体/子查询）。两者互补，不重复。
    /// </para>
    /// <para>
    /// <b>本库的连接写法（三条硬约定）</b>：
    /// <list type="bullet">
    /// <item>数据源 = <c>db.From&lt;主表&gt;("别名")</c>，别名是 <c>From</c> 的<b>位置参数</b>，不存在「不给别名」的重载；</item>
    /// <item>连接 = <c>.InnerJoin&lt;左表, 右表&gt;((l, r) =&gt; …)</c> —— <b>两个泛型实参是必须的</b>：
    ///   ON 谓词要能同时引用两侧，只给一个就分不清 <c>l</c> / <c>r</c>；</item>
    /// <item><b>排序与分页属于结果集</b>（V46）：一律写在 <c>Select(…)</c> <b>之后</b>，
    ///   且排序键取投影成员而不是源表列。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>种子里的三个「洞」是断言的主力</b>（详见 <see cref="RealDbJoinScratch"/>）：
    /// 客户 4 无订单、订单 6 指向不存在的客户、订单 5/6 无明细。没有它们，
    /// 「LEFT 误写成 INNER」与「JOIN 写成逗号交叉积」都能蒙混过关 —— 那两条正是联表最常见的翻车方式。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class JoinBasicsTests
    {
        /// <summary>每条用例统一的生命周期：重建三张表 → 执行 → 无论成败都删表。</summary>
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

        private static string Join(IEnumerable<int> values)
        {
            return string.Join(",", values);
        }

        /// <summary>
        /// <b>内连接</b>：两表 ON 等值，只保留两侧都命中的行。
        /// <para>
        /// 与下一条「左连接保留无匹配的左侧行」是<b>一对</b>：这条证明 INNER 只取交集，
        /// 那条证明 LEFT 不会退化成 INNER —— 单独看任何一条都测不出「LEFT 被写成 INNER」。
        /// </para>
        /// <para>
        /// <b>断 5 行而不是 6 行</b>是这条用例的核心：订单 6 指向客户 99（不存在），
        /// 内连接必须把它丢掉。若把 INNER 误写成 LEFT，这里会变 6；若把 ON 写成恒真（交叉积），会变 24。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两表内连接_InnerJoin(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var query = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Select((o, c) => new { o.Id, o.OrderNo, CustomerName = c.Name });

                // ★ 只在同一条链上物化<b>一次</b>：`OrderBy` 是<b>追加</b>语义（可连调拼多列），
                //   在同一实例上重复调用会渲染成 `ORDER BY id, id` —— SQL Server 直接报
                //   「A column has been specified more than once in the order by list」，
                //   而 PG / MySQL / Oracle 会容忍。跨方言行为不一致，故此处刻意只调一次。
                var rows = query.OrderBy(r => new object[] { r.Id }).ToList();

                List<int> ids = rows.Select(r => r.Id).ToList();

                Assert.Equal("1,2,3,4,5", Join(ids));

                // 客户名确实从右表取到（而不是把左表的列错当成右表）。
                Assert.Equal("ORD-001", rows[0].OrderNo);
                Assert.Equal("Alice", rows[0].CustomerName);

                // ON 谓词两侧都带别名 —— 这是「联表」而非「逗号交叉积」的文本证据。
                string sql = query.ToRendered().Sql;
                Assert.Contains(RealDbTargets.Quote(engine, "o") + "." + RealDbTargets.Quote(engine, "customerid"), sql);
                Assert.Contains(RealDbTargets.Quote(engine, "c") + "." + RealDbTargets.Quote(engine, "id"), sql);
            });
        }

        /// <summary>
        /// <b>左连接</b>：<b>客户 4（Dave）没有订单，左连接必须保留它</b>
        /// —— 这是 LEFT 与 INNER 唯一确定性的行为差异，也是唯一无法被「行数凑巧相等」骗过的断言。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两表左连接_保留无匹配的左侧行(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var query = db.From<Customer, ShopOrder>("c", "o")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Select((c, o) => new { c.Id, c.Name, o.OrderNo });

                var rows = query.OrderBy(r => new object[] { r.Id }).ToList();

                // 4 个客户 + 各自的订单：Alice 2、Bob 2、Carol 1、Dave 0 ⇒ 5 条订单行 + 1 条空行 = 6。
                Assert.Equal(6, rows.Count);

                // Dave 那行：客户列有值、订单列全 NULL。反过来（客户列为 NULL）就说明左右写反了。
                Assert.Equal(1, rows.Count(r => r.OrderNo == null));
                Assert.Equal("Dave", rows.Single(r => r.OrderNo == null).Name);

                Assert.Contains("LEFT JOIN", query.ToRendered().Sql);
            });
        }

        /// <summary>
        /// 同一条链接改 <c>InnerJoin</c>：<b>行数必须少 1</b>（Dave 被丢掉）。
        /// <para>
        /// 与上一条配对使用：单看一条，无法区分「LEFT 生效」与「数据恰好都有匹配」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两表左连接_内连接对照(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                long leftRows = db.From<Customer, ShopOrder>("c", "o")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Count();

                long innerRows = db.From<Customer, ShopOrder>("c", "o")
                    .InnerJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Count();

                Assert.Equal(6L, leftRows);
                Assert.Equal(5L, innerRows);
                Assert.Equal(1L, leftRows - innerRows);
            });
        }

        /// <summary>
        /// <b>三表左连接</b>：客户 → 订单 → 明细，两级 LEFT 各自保留自己的空侧。
        /// <para>
        /// 三表内连接只留下「有明细且有客户」的 6 行（订单 1 两条、2/3 各一条、4 两条），
        /// 订单 5（无明细）与订单 6（无客户）双双消失。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 三表内连接(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> cells = db.From<ShopOrder, Customer, OrderItem>("o", "c", "i")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .InnerJoin<ShopOrder, Customer, OrderItem>((o, c, i) => o.Id == i.OrderId)
                    .Select((o, c, i) => new { o.OrderNo, CustomerName = c.Name, i.ProductName, i.Qty })
                    .OrderBy(r => new object[] { r.OrderNo, r.ProductName })
                    .ToList()
                    .Select(r => r.OrderNo + "/" + r.CustomerName + "/" + r.ProductName + "x" + r.Qty)
                    .ToList();

                Assert.Equal(
                    "ORD-001/Alice/Applex2,"
                    + "ORD-001/Alice/Bananax1,"
                    + "ORD-002/Alice/Applex3,"
                    + "ORD-003/Bob/Cherryx2,"
                    + "ORD-004/Bob/Cherryx1,"
                    + "ORD-004/Bob/Durianx1",
                    string.Join(",", cells));
            });
        }

        /// <summary>
        /// 三表<b>左</b>连接：订单 5（无明细）与订单 6（无客户无明细）都要保留下来，
        /// 于是行数从 6 涨到 8，且其中 2 行的明细列为 NULL、1 行的客户列为 NULL。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 三表左连接_保留无明细与无客户的行(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var rows = db.From<ShopOrder, Customer, OrderItem>("o", "c", "i")
                    .LeftJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .LeftJoin<ShopOrder, Customer, OrderItem>((o, c, i) => o.Id == i.OrderId)
                    .Select((o, c, i) => new { o.OrderNo, CustomerName = c.Name, i.ProductName })
                    .ToList();

                Assert.Equal(8, rows.Count);
                Assert.Equal(2, rows.Count(r => r.ProductName == null));   // 订单 5、6 无明细
                Assert.Equal(1, rows.Count(r => r.CustomerName == null));  // 订单 6 无客户
                Assert.Contains(rows, r => r.OrderNo == "ORD-006" && r.CustomerName == null);
            });
        }

        /// <summary>联表后过滤：谓词只引用<b>主表</b>（<c>.Where(o =&gt; …)</c>）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后过滤_只用主表列(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<int> ids = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Where((o, c) => o.Amount > 100m)
                    .Select((o, c) => new { o.Id })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                // 200 / 300 / 400 三张订单（金额 100 的 ORD-001 刚好不满足 >100）。
                Assert.Equal("2,3,4", Join(ids));
            });
        }

        /// <summary>联表后过滤：谓词引用<b>从表</b>（<c>.Where((o,i) =&gt; i.xx == 1)</c>）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后过滤_用从表列(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> orderNos = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Where((o, c) => c.City == "Beijing")
                    .Select((o, c) => new { o.OrderNo })
                    .OrderBy(r => new object[] { r.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                // 只有 Alice 在北京，她的两张订单。
                Assert.Equal("ORD-001,ORD-002", string.Join(",", orderNos));
            });
        }

        /// <summary>
        /// <b>连接条件多谓词</b>：<c>LeftJoin</c> 的 ON 里可以写多个条件（用 <c>&amp;&amp;</c> 串）——
        /// ON 里可以写多个谓词，而不是只能一个等值。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 连接条件多谓词(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var query = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id && c.City == "Beijing")
                    .Select((o, c) => new { o.OrderNo });

                List<string> orderNos = query
                    .OrderBy(r => new object[] { r.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-001,ORD-002", string.Join(",", orderNos));
                Assert.Contains(" AND ", query.ToRendered().Sql);
            });
        }

        /// <summary>联表后排序取前 N：按金额倒序取前 3（排序键取投影成员，<c>Desc()</c> 标方向）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后排序取前N(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<int> ids = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Select((o, c) => new { o.Id, o.Amount })
                    .OrderBy(r => new object[] { r.Amount.Desc() })
                    .Take(3)
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                // 400 / 300 / 200 对应订单 4、3、2。
                Assert.Equal("4,3,2", Join(ids));
            });
        }

        /// <summary>联表后分页：<c>Page(k,n)</c> 的 <c>Skip + Take</c> 形态。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表后分页(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<int> ids = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Select((o, c) => new { o.Id })
                    .OrderBy(r => new object[] { r.Id })
                    .Skip(1)
                    .Take(2)
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                Assert.Equal("2,3", Join(ids));
            });
        }

        /// <summary>
        /// <b>投影到具名类型</b>：<c>.Select((o,i) =&gt; new 类名 { … })</c> ——「没有投影就没有结果集」。
        /// <para>投影到<b>具名类型</b>（而非匿名对象）是 DTO 场景的常规写法，必须能物化。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 投影到具名类型(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<OrderCustomerView> rows = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Select((o, c) => new OrderCustomerView
                    {
                        OrderId = o.Id,
                        OrderNo = o.OrderNo,
                        CustomerName = c.Name
                    })
                    .OrderBy(r => new object[] { r.OrderId })
                    .ToList();

                Assert.Equal(5, rows.Count);
                Assert.Equal(1, rows[0].OrderId);
                Assert.Equal("ORD-001", rows[0].OrderNo);
                Assert.Equal("Alice", rows[0].CustomerName);
            });
        }

        /// <summary>
        /// <b>投影含跨表计算列</b>：写几列查几列，不多查。
        /// 投影 <c>price * qty</c>，并断言未把两表整列拖回来（列裁剪）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 投影含跨表计算列(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var query = db.From<ShopOrder, OrderItem>("o", "i")
                    .InnerJoin<ShopOrder, OrderItem>((o, i) => o.Id == i.OrderId)
                    .Select((o, i) => new { o.OrderNo, i.ProductName, LineTotal = i.Price * i.Qty });

                List<decimal> totals = query
                    .OrderBy(r => new object[] { r.OrderNo, r.ProductName })
                    .ToList()
                    .Select(r => r.LineTotal)
                    .ToList();

                // 20 / 15 / 30 / 100 / 50 / 80
                Assert.Equal(new decimal[] { 20m, 15m, 30m, 100m, 50m, 80m }, totals);

                // 列裁剪：只选了 4 个表达式，没有 select *。
                string sql = query.ToRendered().Sql;
                Assert.DoesNotContain(RealDbTargets.Quote(engine, "amount"), sql);
                Assert.DoesNotContain(RealDbTargets.Quote(engine, "city"), sql);
            });
        }

        /// <summary>
        /// <b>表别名</b>：别名是 <c>From</c> 的<b>位置参数</c>；
        /// 这里断言别名真的出现在两侧限定列上（而不是只改了个名字、列仍不限定）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表别名生效(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                string sql = db.From<ShopOrder, Customer>("ord", "cust")
                    .InnerJoin<ShopOrder, Customer>((ord, cust) => ord.CustomerId == cust.Id)
                    .Where((ord, cust) => ord.Status == "PAID")
                    .Select((ord, cust) => new { ord.Id, cust.Name })
                    .ToRendered().Sql;

                Assert.Contains(RealDbTargets.Quote(engine, "ord") + "." + RealDbTargets.Quote(engine, "customerid"), sql);
                Assert.Contains(RealDbTargets.Quote(engine, "cust") + "." + RealDbTargets.Quote(engine, "name"), sql);
            });
        }
    }
}
