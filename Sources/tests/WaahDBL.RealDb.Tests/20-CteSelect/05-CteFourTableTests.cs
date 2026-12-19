using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.CteSelect
{
    /// <summary>CTE 行类型：订单（来自 smoke_order）。</summary>
    public class FourOrderRow
    {
        public int Id { get; set; }

        public int CustomerId { get; set; }

        public decimal Amount { get; set; }
    }

    /// <summary>CTE 行类型：明细（来自 smoke_orderitem）。</summary>
    public class FourItemRow
    {
        /// <summary>可空 —— 外连接（LEFT/FULL）下明细可能不存在，这一列会是 NULL。</summary>
        public int? OrderId { get; set; }

        public decimal Price { get; set; }
    }

    /// <summary>
    /// <b>4 表查询：两个 CTE + 两张真实表</b>（D278）。
    /// <para>
    /// <b>为什么单独测 4 表</b>：2 表时列限定错一个还能靠「另一张表没这列」蒙混；
    /// 4 表时<b>每一列都必须带正确的别名前缀</b>，任何一个 JOIN 接错位置都会让行数或值偏掉。
    /// 而且这里 CTE 与物理表<b>交错</b>（表 / CTE / 表 / CTE），最接近真实报表查询的形状。
    /// </para>
    /// <para>
    /// 种子数据（`RealDbJoinScratch`）：4 个客户、6 张订单（其中 1 张指向不存在的客户）、
    /// 6 条明细（订单 5、6 没有明细）。推导得出 <b>4 表内连接后应为 6 行</b>
    /// —— 订单 5（无明细）与订单 6（客户不存在）都被过滤掉。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CteFourTableTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_两CTE两真表_内连接(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow>("orders", "items");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    // 表位交错：真表 / CTE / 真表 / CTE。
                    var query = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .Select((c, oc, o, it) => new { c.Name, o.OrderNo, it.Price });

                    string sql = query.ToRendered().Sql;

                    // 四层表源都要出现（SQL Server 方括号 / 其余引号，只断言名字出现次数足够）。
                    Assert.Contains("WITH", sql);
                    Assert.Contains("INNER JOIN", sql);

                    var rows = query.ToList();

                    // 6 条明细全部挂在订单 1–4 上，且这四张订单都有客户。
                    Assert.Equal(6, rows.Count);

                    // 客户名只能是 Alice / Bob（Carol 的订单 5 没有明细）。
                    List<string> names = rows.Select(x => x.Name).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                    Assert.Equal(new[] { "Alice", "Bob" }, names);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }


        /// <summary>
        /// <b>4 表：1 个 CTE + 3 张真实表</b>（CTE 在最右）。
        /// <para>
        /// 与上一条互补 —— 那条 CTE 占两席、真表占两席；这条只有一席是 CTE。
        /// 报表查询最常见的形状就是「三张事实表 + 一个预聚合的 CTE」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_一CTE三真表(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow> ctes = db.Ctes<FourOrderRow>("bigOrders");

                    // CTE：金额 >= 200 的订单。
                    ctes["bigOrders"].Body = db.From<ShopOrder>("o")
                        .Where(x => x.Amount >= 200m)
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    List<string> names = db.From<Customer, ShopOrder, OrderItem, FourOrderRow>(
                            TableSlot.Physical("c"),
                            TableSlot.Physical("o"),
                            TableSlot.Physical("i"),
                            ctes["bigOrders", "b"])
                        .InnerJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                        .InnerJoin<Customer, ShopOrder, OrderItem>((c, o, i) => i.OrderId == o.Id)
                        .InnerJoin<Customer, ShopOrder, OrderItem, FourOrderRow>((c, o, i, b) => b.Id == o.Id)
                        .Select((c, o, i, b) => new { c.Name })
                        .ToList()
                        .Select(x => x.Name)
                        .ToList();

                    // 金额 >= 200 的订单：2(200, Alice, 1 条明细) / 3(300, Bob, 1) / 4(400, Bob, 2)。
                    Assert.Equal(4, names.Count);
                    Assert.Contains("Alice", names);
                    Assert.Contains("Bob", names);
                    Assert.DoesNotContain("Carol", names);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary><b>4 表 + WHERE 过滤（CTE 的列参与谓词）。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_带WHERE过滤(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow>("orders", "items");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    var rows = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .Where((c, oc, o, it) => c.Name == "Alice")
                        .Select((c, oc, o, it) => new { c.Name, o.OrderNo, it.Price })
                        .ToList();

                    // Alice 的订单 1（2 条）+ 订单 2（1 条）= 3 行。
                    Assert.Equal(3, rows.Count);
                    Assert.All(rows, x => Assert.Equal("Alice", x.Name));

                    // 谓词作用在真实表列上，CTE 列也跟着被过滤（订单 2 的明细只该出现一次）。
                    Assert.Equal(2, rows.Select(x => x.OrderNo).Distinct().Count());
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>4 表 + 最后一层 LEFT JOIN：没有明细的订单也要留下。</b>
        /// <para>
        /// 期望 <b>7 行</b>：有明细的 6 条 + 订单 5（Carol，无明细，右侧全 NULL）。
        /// 这条同时验证「CTE 在右表位置时 LEFT JOIN 的 NULL 能正确物化到可空属性」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_最后一层LEFT_JOIN(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow>("orders", "items");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    var rows = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id)
                        .LeftJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .Select((c, oc, o, it) => new { o.OrderNo, it.OrderId })
                        .ToList();

                    // 6 条明细 + 订单 5（无明细）。
                    Assert.Equal(7, rows.Count);

                    // 恰好 1 行的 OrderId 是 NULL（订单 5）。
                    Assert.Equal(1, rows.Count(x => x.OrderId == null));

                    // 订单 5 一定在（Carol 的唯一订单）。
                    Assert.Contains(rows, x => x.OrderNo == "ORD-005");
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>4 表 + 最后一层 RIGHT JOIN：以明细为准。</b>
        /// <para>
        /// 期望 <b>6 行</b>（6 条明细全部能匹配到订单）。与 LEFT 的 7 行对照，
        /// 正好说明「外连接的方向改变的是保留哪一侧」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_最后一层RIGHT_JOIN(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow>("orders", "items");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    var rows = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id)
                        .RightJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .Select((c, oc, o, it) => new { o.OrderNo, it.OrderId })
                        .ToList();

                    Assert.Equal(6, rows.Count);
                    Assert.All(rows, x => Assert.NotNull(x.OrderId));
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>4 表 + FULL JOIN：两侧独有的行都保留。</b>
        /// <para>
        /// 期望 <b>7 行</b>：匹配的 6 条 + 订单 5（左侧独有）。
        /// <b>MySQL 没有 FULL OUTER JOIN</b>（能力位 <c>SupportsFullJoin = false</c>），
        /// 该方言上应为构建期否决 —— 这里显式断言这个分歧，避免把「MySQL 抛」误当成 bug。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_FULL_JOIN(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow>("orders", "items");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    var build = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id);

                    if (engine == DbEngine.MySql)
                    {
                        // MySQL 无 FULL OUTER JOIN ⇒ 构建期否决（不是运行时语法错）。
                        Assert.ThrowsAny<Exception>(delegate
                        {
                            build.FullJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                                .Select((c, oc, o, it) => new { o.OrderNo })
                                .ToRendered();
                        });

                        return;
                    }

                    var rows = build
                        .FullJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .Select((c, oc, o, it) => new { o.OrderNo, it.OrderId })
                        .ToList();

                    Assert.Equal(7, rows.Count);
                    Assert.Equal(1, rows.Count(x => x.OrderId == null));
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>4 表 + GROUP BY + HAVING + 分页</b>（分页糖 <c>Skip/Take</c>）。
        /// <para>
        /// 这是渲染器最容易出方言分歧的组合：分组（<c>GROUP BY</c>）、组后过滤（<c>HAVING</c>）、
        /// 结果排序（<c>ORDER BY</c>）、截断（SQL Server 走 <c>OFFSET … FETCH</c>、
        /// Oracle 12c+ 走 <c>FETCH FIRST</c>、其余走 <c>LIMIT</c>）四层叠在一起。
        /// </para>
        /// <para>
        /// 期望：Alice 与 Bob 各 3 条明细（Carol 的订单无明细、Dave 无订单），
        /// <c>HAVING COUNT(*) &gt;= 2</c> 保留两组，按名字升序后取第一条 ⇒ <b>Alice</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_分组HAVING分页(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow>("orders", "items");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    var query = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .GroupBy<Customer>(c => new object[] { c.Name })
                        .Having<Customer>(c => Sql.Count() >= 2)
                        .Select((c, oc, o, it) => new { c.Name, N = Sql.Count() })
                        .OrderBy(r => new object[] { r.Name })
                        .Skip(0)
                        .Take(1);

                    string sql = query.ToRendered().Sql;
                    Assert.Contains("GROUP BY", sql);
                    Assert.Contains("HAVING", sql);

                    var rows = query.ToList();

                    Assert.Single(rows);
                    Assert.Equal("Alice", rows[0].Name);
                    Assert.Equal(3L, rows[0].N);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>4 表 + 无分组的分页（ORDER BY + Skip/Take）。</b>
        /// <para>
        /// 不分组时也要正确渲染分页 —— SQL Server 的 <c>OFFSET/FETCH</c> 强制要求
        /// <c>ORDER BY</c>，缺了会直接语法报错；而 MySQL/PG/SQLite 允许省略。
        /// 所以这里必须带排序，才能让五家同时成立。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_无分组分页(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow>("orders", "items");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    var baseQuery = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .Select((c, oc, o, it) => new { o.OrderNo, it.Price })
                        .OrderBy(r => new object[] { r.OrderNo });

                    // 全量 6 行；分两页，每页 2 行。
                    Assert.Equal(6, baseQuery.ToList().Count);

                    var page1 = baseQuery.Skip(0).Take(2).ToList();
                    var page2 = baseQuery.Skip(2).Take(2).ToList();

                    Assert.Equal(2, page1.Count);
                    Assert.Equal(2, page2.Count);

                    // 两页不重叠。
                    Assert.Empty(page1.Select(x => x.OrderNo).Intersect(page2.Select(x => x.OrderNo)));
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>CTE 内部带分页（<c>ORDER BY … LIMIT</c> 落在 CTE 里）。</b>
        /// <para>
        /// CTE 里的分页要渲染成三种形态：SQL Server 的 <c>TOP (n)</c>、Oracle <c>FETCH FIRST</c>、
        /// 其余 <c>LIMIT</c>。放进 <c>WITH … AS (…)</c> 的括号内时，若 <c>ORDER BY</c> 被漏掉，
        /// SQL Server 会直接报「除非同时指定 TOP、OFFSET 或 FOR XML，否则 ORDER BY 子句在视图、
        /// 内联函数、派生表…中是无效的」——而其余四家静默接受。
        /// 所以这条用例<b>必须带 ORDER BY</b>，才能五家同时成立。
        /// </para>
        /// <para>
        /// 断言：CTE 只保留金额最小的 2 张订单（ORD-006 25 / ORD-005 50），
        /// 再与客户内连接时 —— ORD-006 的客户 99 不存在，只剩 ORD-005 一行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CTE内部带分页(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow> ctes = db.Ctes<FourOrderRow>("top2");

                    ctes["top2"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount })
                        .OrderBy(x => new object[] { x.Amount })
                        .Take(2);

                    var query = db.From<FourOrderRow, Customer>(
                            ctes["top2", "t"],
                            TableSlot.Physical("c"))
                        .InnerJoin<FourOrderRow, Customer>((t, c) => t.CustomerId == c.Id)
                        .Select((t, c) => new { c.Name, t.Amount })
                        .OrderBy(r => new object[] { r.Amount });

                    string sql = query.ToRendered().Sql;
                    Assert.Contains("WITH", sql);
                    // 分页形态随方言而异，这里只断言「有截断」这一事实。
                    Assert.True(
                        sql.IndexOf("LIMIT", StringComparison.OrdinalIgnoreCase) >= 0
                        || sql.IndexOf("TOP", StringComparison.OrdinalIgnoreCase) >= 0
                        || sql.IndexOf("FETCH FIRST", StringComparison.OrdinalIgnoreCase) >= 0
                        || sql.IndexOf("ROWNUM", StringComparison.OrdinalIgnoreCase) >= 0,
                        "分页没有渲染出任何截断子句：" + sql);

                    var rows = query.ToList();

                    // 最小的两张是 ORD-006(25) 与 ORD-005(50)；前者客户不存在，内连接后只剩一张。
                    Assert.Single(rows);
                    Assert.Equal("Carol", rows[0].Name);
                    Assert.Equal(50.00m, rows[0].Amount);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>4 表 + DISTINCT + 分页。</b>
        /// <para>
        /// <c>DISTINCT</c> 与分页同时出现时，<c>ORDER BY</c> 的列<b>必须在 SELECT 列表里</b>
        /// （SQL Server 与 PG 都会因此报错，Oracle 更严）。所以投影里带上排序用的列，
        /// 再在内存里只取名字 —— 这是使用这份 API 时必须知道的约束。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四表_DISTINCT加分组分页(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow>("orders", "items");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    var query = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .Select((c, oc, o, it) => new { c.Name })
                        .Distinct()
                        .OrderBy(r => new object[] { r.Name })
                        .Skip(0)
                        .Take(10);

                    string sql = query.ToRendered().Sql;
                    Assert.Contains("DISTINCT", sql);

                    var rows = query.ToList();

                    // 去重后只剩有明细的客户：Alice、Bob。
                    Assert.Equal(2, rows.Count);
                    Assert.Equal(new[] { "Alice", "Bob" }, rows.Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal).ToList());
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>窗口函数 + CTE + 4 表</b>：CTE 里算 <c>ROW_NUMBER() OVER (PARTITION BY 客户 ORDER BY 订单号)</c>，
        /// 外层按 <c>Rn = 1</c> 取每个客户的第一张订单。
        /// <para>
        /// <b>为什么必须靠 CTE</b>：窗口函数的别名不能在<b>同一层</b>的 <c>WHERE</c> 里引用
        /// （SQL 的逻辑求值顺序是 WHERE → SELECT，窗口在 SELECT 阶段才算）。
        /// <b>会直接报错</b>（<c>Unknown column</c> / <c>Invalid column name</c>），不是静默给错结果。
        /// 而且在本库的 API 上连写都写不出来 —— <c>IProjection</c> 只有
        /// <c>Distinct / OrderBy / Skip / Take / Page</c>，<b>没有 <c>Where</c></b>。
        /// 想"按窗口结果过滤"就得包一层 —— CTE 是最自然的包法，这条用例把这个模式钉下来。
        /// </para>
        /// <para>
        /// 期望：Alice 的第一张是 ORD-001、Bob 的第一张是 ORD-003（各一行）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窗口函数加CTE加四表(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    CteSet<FourOrderRow, FourItemRow, RankedRow> ctes =
                        db.Ctes<FourOrderRow, FourItemRow, RankedRow>("orders", "items", "ranked");

                    ctes["orders"].Body = db.From<ShopOrder>("o")
                        .Select(x => new FourOrderRow { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount });

                    ctes["items"].Body = db.From<OrderItem>("i")
                        .Select(x => new FourItemRow { OrderId = x.OrderId, Price = x.Price });

                    // 4 表 + 窗口：每个客户内部按订单号排名。
                    ctes["ranked"].Body = db.From<Customer, FourOrderRow, ShopOrder, FourItemRow>(
                            TableSlot.Physical("c"),
                            ctes["orders", "oc"],
                            TableSlot.Physical("o"),
                            ctes["items", "it"])
                        .InnerJoin<Customer, FourOrderRow>((c, oc) => c.Id == oc.CustomerId)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder>((c, oc, o) => o.Id == oc.Id)
                        .InnerJoin<Customer, FourOrderRow, ShopOrder, FourItemRow>((c, oc, o, it) => it.OrderId == o.Id)
                        .Select((c, oc, o, it) => new RankedRow
                        {
                            Name = c.Name,
                            OrderNo = o.OrderNo,
                            Rn = Sql.Window.RowNumber(c.Name, o.OrderNo),
                        });

                    string cteSql = db.From<RankedRow>(ctes["ranked", "x"]).Select(x => x).ToRendered().Sql;
                    Assert.Contains("ROW_NUMBER", cteSql);
                    Assert.Contains("OVER", cteSql);

                    var rows = db.From<RankedRow>(ctes["ranked", "r"])
                        .Where(x => x.Rn == 1L)
                        .Select(x => new { x.Name, x.OrderNo })
                        .OrderBy(x => new object[] { x.Name })
                        .ToList();

                    Assert.Equal(2, rows.Count);
                    Assert.Equal("Alice", rows[0].Name);
                    Assert.Equal("ORD-001", rows[0].OrderNo);
                    Assert.Equal("Bob", rows[1].Name);
                    Assert.Equal("ORD-003", rows[1].OrderNo);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>窗口别名<b>可以</b>用于 <c>ORDER BY</c>（与 <c>WHERE</c> 形成对照）。</b>
        /// <para>
        /// <c>ORDER BY</c> 在 <c>SELECT</c> <b>之后</b>求值，所以能引用窗口别名 —— 这条和
        /// 「<c>WHERE</c> 不能引用」一起，构成窗口别名的完整边界。
        /// 渲染上要确认的是：本库输出的是 <c>ORDER BY &lt;别名&gt;</c>（而不是把整个
        /// <c>ROW_NUMBER() OVER (…)</c> 重复贴进 ORDER BY —— 那样也能跑，但会重复计算且易出错）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窗口别名可用于ORDER_BY(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    var query = db.From<ShopOrder>("o")
                        .Select(x => new
                        {
                            x.CustomerId,
                            x.OrderNo,
                            Rn = Sql.Window.RowNumber(x.CustomerId, x.OrderNo),
                        })
                        .OrderBy(r => new object[] { r.CustomerId, r.Rn });

                    string sql = query.ToRendered().Sql;
                    Assert.Contains("ORDER BY", sql);
                    // 排序键是别名本身，不要把整个 OVER (...) 再贴一遍。
                    Assert.Equal(1, CountOccurrences(sql, "OVER ("));

                    var rows = query.ToList();

                    // 6 张订单，按客户分区；客户 1 与 2 各有 2 张，其余各 1 张。
                    Assert.Equal(6, rows.Count);

                    List<long> c1 = rows.Where(x => x.CustomerId == 1).Select(x => x.Rn).ToList();
                    Assert.Equal(new long[] { 1, 2 }, c1.ToArray());

                    List<long> c2 = rows.Where(x => x.CustomerId == 2).Select(x => x.Rn).ToList();
                    Assert.Equal(new long[] { 1, 2 }, c2.ToArray());
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        private static int CountOccurrences(string text, string needle)
        {
            int count = 0;
            int at = 0;
            while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
            {
                count++;
                at += needle.Length;
            }

            return count;
        }
    }
}

/// <summary>窗口结果行（CTE 行类型）。</summary>
public class RankedRow
{
    public string Name { get; set; }

    public string OrderNo { get; set; }

    public long Rn { get; set; }
}
