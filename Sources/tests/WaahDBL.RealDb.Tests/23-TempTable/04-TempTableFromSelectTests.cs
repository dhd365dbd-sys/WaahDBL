using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// 联表结果的临时表行类型（无自增、无主键 —— 与「查询结果」的语义吻合）。
    /// <para>
    /// <c>[Table(Schema = RealDbTargets.TestSchema)]</c> 不是为了表名，而是给 MySQL 用：它的临时表必须带库名，
    /// 而库名取自实体的 <c>Schema</c>（连接串刻意不指定默认库）。
    /// </para>
    /// </summary>
    [Table("tmp_from_row", Schema = RealDbTargets.TestSchema)]
    public class OrderAmountRow
    {
        /// <summary>订单 id（来自 <c>smoke_order.id</c>）。</summary>
        [Column(Name = "id")]
        public int Id { get; set; }

        /// <summary>客户 id（联表用例的 ON 谓词两侧）。</summary>
        [Column(Name = "customer_id")]
        public int CustomerId { get; set; }

        /// <summary>订单号。</summary>
        [Column(Name = "orderno")]
        public string OrderNo { get; set; }

        /// <summary>金额。</summary>
        [Column(Name = "amount")]
        public decimal Amount { get; set; }

        /// <summary>客户名（来自右表 <c>smoke_customer.name</c>）。</summary>
        [Column(Name = "customer_name")]
        public string CustomerName { get; set; }
    }

    /// <summary>
    /// <b><c>db.TempTable&lt;T&gt;().CreateFrom(查询)</c></b>：临时表 = 一条 SELECT 的结果。
    /// <para>
    /// <b>为什么真库跑</b>：这条路径把「建表」与「INSERT INTO … SELECT」拼在一起，
    /// 五方言在身份列（SQL Server 的 <c>IDENTITY_INSERT</c>）、参数占位符、
    /// 临时表名/库名规则上各不相同；渲染层断言看不出这些，只有真跑才知道。
    /// </para>
    /// <para>
    /// <b>列对齐的两个模式</b>（与 <c>InsertBuilder.From</c> 同源）：
    /// 模式 A 投影列按位置对目标列（列数构建期校验）；
    /// 模式 B 显式映射，允许「源列多、列名不同、取表达式」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableFromSelectTests
    {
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

        /// <summary>
        /// <b>模式 A：投影与实体同构 → 整行搬进临时表</b>。
        /// <para>
        /// 关键断言是 <c>Id</c> 保持 300/400 的原值：临时表保留了自增+主键（与 <c>Create()</c> 一致），
        /// SQL Server 上这条路径必须被 <c>SET IDENTITY_INSERT</c> 包裹 —— 不包裹会报
        /// "Cannot insert explicit value for identity column"（实测），
        /// 而其余四库会静默改成 1/2，数据「能进去但全是错的」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_模式A_同构整行(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_from_a")
                    .CreateFrom(db.From<ShopOrder>("o")
                        .Where(o => o.Amount >= 300m)
                        .Select(o => new ShopOrder
                        {
                            Id = o.Id,
                            CustomerId = o.CustomerId,
                            OrderNo = o.OrderNo,
                            Amount = o.Amount,
                            Status = o.Status
                        })))
                {
                    List<ShopOrder> rows = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id, o.OrderNo, o.Amount, o.Status })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList()
                        .Select(r => new ShopOrder { Id = r.Id, OrderNo = r.OrderNo, Amount = r.Amount, Status = r.Status })
                        .ToList();

                    Assert.Equal(2, rows.Count);
                    Assert.Equal("ORD-003,ORD-004", string.Join(",", rows.Select(r => r.OrderNo)));
                    Assert.Equal(new[] { 300m, 400m }, rows.Select(r => r.Amount).ToArray());

                    // ★ 主键值也必须是源表的原值（3、4），不能是数据库重新生成的 1、2 ——
                    //   「行数对、订单号对，但 Id 全错」是灌数路径最隐蔽的失败形态。
                    Assert.Equal("3,4", string.Join(",", rows.Select(r => r.Id)));
                    Assert.True(rows[0].Id > 0, "Id 必须是原值（>0），不能是数据库重新生成的序号。");
                    Assert.Equal(2, rows.Select(r => r.Id).Distinct().Count());
                }
            });
        }

        /// <summary>
        /// <b>模式 A + 带参数</b>：源查询的 WHERE 里有参数。
        /// <para>
        /// 这正是「不能用数据库原生 CTAS」的原因：Oracle 的 <c>CREATE … AS SELECT</c> 不允许绑定变量
        /// （<c>ORA-01027</c>，实测连 <c>EXECUTE IMMEDIATE … USING</c> 都拒），
        /// 而走「建空表 + INSERT … SELECT」五方言都能参数化。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_模式A_带参数(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                decimal threshold = 150m;

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_from_p")
                    .CreateFrom(db.From<ShopOrder>("o")
                        .Where(o => o.Amount > threshold)
                        .Select(o => new ShopOrder
                        {
                            Id = o.Id,
                            CustomerId = o.CustomerId,
                            OrderNo = o.OrderNo,
                            Amount = o.Amount,
                            Status = o.Status
                        })))
                {
                    Assert.Equal(3L, db.From<ShopOrder>(hot).Count());

                    List<string> nos = db.From<ShopOrder>(hot)
                        .Select(o => new { o.OrderNo, o.Amount })
                        .OrderBy(o => new object[] { o.Amount })
                        .ToList()
                        .Select(r => r.OrderNo)
                        .ToList();

                    Assert.Equal("ORD-002,ORD-003,ORD-004", string.Join(",", nos));

                    // ★ 金额也必须跟着对上（阈值 150）：只验订单号抓不到「Where 条件生效但值取错列」。
                    List<decimal> amounts = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Amount })
                        .OrderBy(o => new object[] { o.Amount })
                        .ToList()
                        .Select(r => r.Amount)
                        .ToList();

                    Assert.Equal(new[] { 200m, 300m, 400m }, amounts.ToArray());
                }
            });
        }

        /// <summary>
        /// <b>建表时就能声明索引</b>（灌数之前建，Oracle 的 <c>ORA-14452</c> 因此不会触发）。
        /// <para>
        /// 若改用数据库原生 CTAS，Oracle 上这条用例必红 —— 表建完即有数据，再建索引就报
        /// <c>ORA-14452</c>（实测）。这是「两步式」相对原生 CTAS 的第二个硬收益。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_带索引(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_from_ix")
                    .Index("ix_from_amount", x => x.Amount)
                    .CreateFrom(db.From<ShopOrder>("o")
                        .Select(o => new ShopOrder
                        {
                            Id = o.Id,
                            CustomerId = o.CustomerId,
                            OrderNo = o.OrderNo,
                            Amount = o.Amount,
                            Status = o.Status
                        })))
                {
                    Assert.Equal(6L, db.From<ShopOrder>(hot).Count());

                    // ★ 灌完的 6 行值要与源表逐行一致（只数行数抓不到列错位）。
                    List<string> all = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id, o.OrderNo, o.Amount })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList()
                        .Select(r => r.OrderNo)
                        .ToList();

                    Assert.Equal("ORD-001,ORD-002,ORD-003,ORD-004,ORD-005,ORD-006", string.Join(",", all));

                    Assert.Equal(3L, db.From<ShopOrder>(hot).Where(o => o.Amount >= 200m).Count());
                }
            });
        }

        /// <summary>
        /// <b>源查询无结果 → 空表（不是失败）</b>：表照样建出来，随后能继续写入。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_空结果(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_from_empty")
                    .CreateFrom(db.From<ShopOrder>("o")
                        .Where(o => o.Amount > 100000m)
                        .Select(o => new ShopOrder
                        {
                            Id = o.Id,
                            CustomerId = o.CustomerId,
                            OrderNo = o.OrderNo,
                            Amount = o.Amount,
                            Status = o.Status
                        })))
                {
                    Assert.Equal(0L, db.From<ShopOrder>(hot).Count());

                    // 空表仍是可写的普通表位。
                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 9001, CustomerId = 1, OrderNo = "MANUAL-1", Amount = 1m, Status = "NEW" }
                    }).Execute();

                    // ★ 写入后验值（不只是数 1 行），确认 Id 没被数据库重排、列没错位。
                    Assert.Equal(1L, db.From<ShopOrder>(hot).Count());
                    ShopOrder row = db.From<ShopOrder>(hot).First();
                    Assert.Equal(9001, row.Id);
                    Assert.Equal("MANUAL-1", row.OrderNo);
                    Assert.Equal(1m, row.Amount);
                    Assert.Equal("NEW", row.Status);
                }
            });
        }

        /// <summary>
        /// <b>模式 B：显式列映射</b> —— 只搬部分列，其余列为 NULL。
        /// <para>
        /// 源查询不投影（直接 <c>db.From&lt;T&gt;()</c>），由 lambda 挑列；
        /// 这样「源比目标多列 / 列名不同 / 列是表达式」都能落地。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_模式B_显式映射(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_from_b")
                    .CreateFrom(
                        db.From<ShopOrder>("o").Where(o => o.Status == "PAID"),
                        (h, o) => new { h.Id, h.OrderNo, h.Amount }))
                {
                    Assert.Equal(3L, db.From<ShopOrder>(hot).Count());

                    // 未映射的列应为 NULL（临时表 DDL 不带 NOT NULL 约束）。
                    Assert.Equal(3L, db.From<ShopOrder>(hot).Where(o => o.Status == null).Count());

                    // ★ 钉住「哪三行 + 值对不对」：种子里的 PAID 是 Id 1、3、4。
                    //   只数 count 抓不到「映射错列」（例如 OrderNo 被灌进了 Amount）。
                    var mapped = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id, o.OrderNo, o.Amount })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList();

                    Assert.Equal("1:ORD-001,3:ORD-003,4:ORD-004",
                        string.Join(",", mapped.Select(r => r.Id + ":" + r.OrderNo)));
                    Assert.Equal(new[] { 100m, 300m, 400m }, mapped.Select(r => r.Amount).ToArray());
                }
            });
        }

        /// <summary>
        /// <b>源是两表 JOIN 的投影</b>（临时表从联表结果生）。
        /// <para>
        /// 覆盖「多表链的 <c>Select</c> 产物」也能当灌数源：多表链与单表链的渲染器路径不同，
        /// 若 <c>From(IProjection)</c> 只认单表节点，这里会直接抛。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_联表结果(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<OrderAmountRow> hot = db.TempTable<OrderAmountRow>("hot_from_join")
                    .CreateFrom(db.From<ShopOrder, Customer>(db["o"], db["c"])
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .Where((o, c) => o.Amount >= 200m)
                        .Select((o, c) => new OrderAmountRow
                        {
                            Id = o.Id,
                            CustomerId = o.CustomerId,
                            OrderNo = o.OrderNo,
                            Amount = o.Amount,
                            CustomerName = c.Name
                        })))
                {
                    List<OrderAmountRow> rows = db.From<OrderAmountRow>(hot)
                        .Select(r => new { r.OrderNo, r.CustomerName, r.Amount })
                        .OrderBy(r => new object[] { r.Amount })
                        .ToList()
                        .Select(r => new OrderAmountRow { OrderNo = r.OrderNo, CustomerName = r.CustomerName, Amount = r.Amount })
                        .ToList();

                    Assert.Equal(3, rows.Count);
                    Assert.Equal("Alice,Bob,Bob", string.Join(",", rows.Select(r => r.CustomerName)));
                    Assert.Equal(new[] { 200m, 300m, 400m }, rows.Select(r => r.Amount).ToArray());
                }
            });
        }

        /// <summary>
        /// <b>灌数失败时不留残表</b>：投影列数与目标列数不符 → 构建期抛，且半成品已被清掉。
        /// <para>
        /// 为什么必须验「不留残表」：Oracle 的 GTT 是 <b>schema 里的持久对象</b>，
        /// 建了不删就一直躺在 <c>user_tables</c> 里；SQL Server 的 <c>#t</c> 虽然是会话级，
        /// 但同名再建会报已存在。两种残留都会让下一次运行莫名其妙地失败。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_灌数失败_不留残表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
                {
                    db.TempTable<ShopOrder>("hot_from_fail")
                        .CreateFrom(db.From<ShopOrder>("o")
                            .Select(o => new { o.Id, o.Amount }));
                });

                // 错误必须指向出路（模式 B），而不是只说「列数不匹配」。
                Assert.Contains("模式 B", ex.Message);

                // 同名再建必须成功 —— 说明上一次的半成品已经清掉（否则五方言都会报「已存在」）。
                using (TempTable<ShopOrder> again = db.TempTable<ShopOrder>("hot_from_fail").Create())
                {
                    Assert.Equal(0L, db.From<ShopOrder>(again).Count());
                }
            });
        }

        /// <summary>
        /// <b>整实体投影 <c>o =&gt; o</c> 作为源</b>：不逐列写投影，等价于「整行搬过来」。
        /// <para>
        /// 这是最省事的写法，也是最容易踩坑的写法：整实体投影会展开成「实体元数据顺序」的列，
        /// 与目标 DDL 的列序天然一致；若换成逐列投影，顺序就由用户书写顺序决定了 ——
        /// 两种都能过，但只有前者不需要用户操心列序。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_整实体投影(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_from_whole")
                    .CreateFrom(db.From<ShopOrder>("o")
                        .Where(o => o.Status == "NEW")
                        .Select(o => o)))
                {
                    Assert.Equal(3L, db.From<ShopOrder>(hot).Count());
                    Assert.Equal(3L, db.From<ShopOrder>(hot).Where(o => o.Status == "NEW").Count());

                    List<string> nos = db.From<ShopOrder>(hot)
                        .Select(o => new { o.OrderNo })
                        .OrderBy(o => new object[] { o.OrderNo })
                        .ToList()
                        .Select(r => r.OrderNo)
                        .ToList();

                    Assert.Equal("ORD-002,ORD-005,ORD-006", string.Join(",", nos));
                }
            });
        }

        /// <summary>
        /// <b>源是 CTE 查询</b>：先算 CTE，再把结果落进临时表。
        /// <para>
        /// 这条路径藏着最隐蔽的一类失败：CTE 定义挂在<b>表位</b>上（<c>ctes["名","别名"]</c>），
        /// 而 INSERT 语句有自己的一层 <c>WITH</c> 区 —— 若灌数时不把定义区「上提」到 INSERT 上，
        /// SQL 会渲染成<b>引用了不存在的 cte 名</b>，五库全部报错；若上提但不清理，
        /// 又会变成「CTE 定义两遍」。所以这里必须真跑。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_源是CTE(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                CteSet<ShopOrder> ctes = db.Ctes<ShopOrder>("big_order");
                // CTE 的列名由锚点投影定下，必须显式给全列（整实体投影会带出 `o2_Id` 这种表别名前缀，
                // 与行类型的成员名对不上 —— 那是 CTE 自己的构建期校验，与本用例无关）。
                ctes["big_order"].Body = db.From<ShopOrder>("o2")
                    .Where(o => o.Amount >= 300m)
                    .Select(o => new ShopOrder
                    {
                        Id = o.Id,
                        CustomerId = o.CustomerId,
                        OrderNo = o.OrderNo,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_from_cte")
                    .CreateFrom(db.From<ShopOrder>(ctes["big_order", "b"])
                        .Select(o => o)))
                {
                    List<string> nos = db.From<ShopOrder>(hot)
                        .Select(o => new { o.OrderNo })
                        .OrderBy(o => new object[] { o.OrderNo })
                        .ToList()
                        .Select(r => r.OrderNo)
                        .ToList();

                    Assert.Equal("ORD-003,ORD-004", string.Join(",", nos));
                }
            });
        }

        /// <summary>
        /// <b>建出来的临时表能直接联表</b>：证明它就是普通表位，不是只读快照的花架子。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 从查询建表_结果可再联表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<OrderAmountRow> hot = db.TempTable<OrderAmountRow>("hot_from_j2")
                    .CreateFrom(db.From<ShopOrder>("o")
                        .Where(o => o.Amount >= 300m)
                        .Select(o => new OrderAmountRow
                        {
                            Id = o.Id,
                            CustomerId = o.CustomerId,
                            OrderNo = o.OrderNo,
                            Amount = o.Amount,
                            CustomerName = null
                        })))
                {
                    var rows = db.From<OrderAmountRow, Customer>(hot.As("x"), db["c"])
                        .InnerJoin<OrderAmountRow, Customer>((x, c) => x.CustomerId == c.Id)
                        .Select((x, c) => new { x.OrderNo, CustomerName = c.Name })
                        .ToList();

                    // 订单 3 属 Bob（id=2）、订单 4 属 Bob；临时表里只有金额 >= 300 的两单。
                    Assert.Equal(2, rows.Count);
                    Assert.All(rows, r => Assert.Equal("Bob", r.CustomerName));
                }
            });
        }
    }
}
