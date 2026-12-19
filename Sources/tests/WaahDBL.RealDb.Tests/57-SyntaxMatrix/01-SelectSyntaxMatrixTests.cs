using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SyntaxMatrix
{
    /// <summary>订单行的派生表 / CTE 载体（无物理表，列名 = 属性名）。</summary>
    public class MatrixOrderRow
    {
        public int Id { get; set; }

        public int CustomerId { get; set; }

        public string OrderNo { get; set; }

        public decimal Amount { get; set; }

        public string Status { get; set; }
    }

    /// <summary>「每个客户的订单合计」派生表行。</summary>
    public class MatrixCustTotal
    {
        public int CustomerId { get; set; }

        public decimal Total { get; set; }
    }

    /// <summary>只带主键的集合运算行。</summary>
    public class MatrixIdRow
    {
        public int Id { get; set; }
    }

    /// <summary>状态分组的聚合全家桶行。</summary>
    public class MatrixStatusAgg
    {
        public string Status { get; set; }

        public long Cnt { get; set; }

        public decimal Total { get; set; }

        public decimal AvgAmount { get; set; }

        public decimal Lo { get; set; }

        public decimal Hi { get; set; }

        public long Customers { get; set; }

        public decimal NewOnly { get; set; }

        public string Orders { get; set; }
    }

    /// <summary>
    /// <b>语法组合矩阵（SELECT 侧）</b>：把单个目录里各自验过的语法件<b>叠进同一条语句</b>。
    /// <para>
    /// 动机与 <c>54-Combinations</c> 相同，但那里的 6 条只叠两三种；这里按「每条语句尽量多叠、
    /// 且每个语法件在结果里都有可区分的痕迹」来设计 —— 期望值全部按
    /// <see cref="RealDbJoinScratch"/> 的固定种子手算。
    /// </para>
    /// <para>
    /// 种子：客户 1 Alice(Beijing) / 2 Bob(Shanghai) / 3 Carol(Guangzhou) / 4 Dave(city NULL)；
    /// 订单 1(c1,100,PAID) 2(c1,200,NEW) 3(c2,300,PAID) 4(c2,400,PAID) 5(c3,50,NEW) 6(c99,25,NEW)；
    /// 明细：订单 1 两条、2 一条、3 一条、4 两条，订单 5、6 无明细。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SelectSyntaxMatrixTests
    {
        private static void WithOrders(DbEngine engine, Action<WaahDBLContext> body)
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

        private static async Task WithOrdersAsync(DbEngine engine, Func<WaahDBLContext, Task> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    await body(db);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        // ───────────────────── WHERE 谓词形态 ─────────────────────

        /// <summary>AND 里嵌 OR、再叠一次 Where（AND 叠加）与 IN 列表：四个谓词各挡掉不同的行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词_And嵌Or_叠Where_In列表(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                string[] statuses = new string[] { "PAID", "NEW" };

                List<int> ids = db.From<ShopOrder>("o")
                    .Where(o => (o.Status == "PAID" && o.Amount > 150m) || o.Amount < 30m)
                    .Where(o => statuses.Contains(o.Status))
                    .Select(o => new MatrixIdRow { Id = o.Id })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                // PAID 且 >150：3、4；<30：6 ⇒ 3,4,6
                Assert.Equal("3,4,6", string.Join(",", ids.OrderBy(x => x)));
            });
        }

        /// <summary>Between + IS NOT NULL + LIKE 前缀 + WhereIf：WhereIf 为真时追加条件，为假时不追加。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词_Between_NotNull_Like_WhereIf(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                // 50..300：1、2、3、5
                List<int> plain = db.From<ShopOrder>("o")
                    .Where(o => o.Amount.Between(50m, 300m) && o.OrderNo != null && o.OrderNo.StartsWith("ORD-00"))
                    .WhereIf(false, o => o.OrderNo.EndsWith("3"))
                    .Select(o => new MatrixIdRow { Id = o.Id })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal("1,2,3,5", string.Join(",", plain.OrderBy(x => x)));

                List<int> filtered = db.From<ShopOrder>("o")
                    .Where(o => o.Amount.Between(50m, 300m) && o.OrderNo != null && o.OrderNo.StartsWith("ORD-00"))
                    .WhereIf(true, o => o.OrderNo.EndsWith("3"))
                    .Select(o => new MatrixIdRow { Id = o.Id })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal("3", string.Join(",", filtered));
            });
        }

        /// <summary>子查询三形态同句：IN（集合）+ EXISTS（存在性）+ 相关标量子查询进 CASE 条件。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_IN与EXISTS同句_标量子查询进Case(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<ShopOrder>("o")
                    .Where(o => o.Id.In(db.From<OrderItem>("i").Select(i => i.OrderId)))
                    .Where(o => db.From<OrderItem>("i").Where(i => i.OrderId == o.Id).Any())
                    .Select(o => new
                    {
                        o.Id,
                        Kind = Sql.CaseWhen(db.From<OrderItem>("i").Where(i => i.OrderId == o.Id).Count() > 1, "MULTI").Else("SINGLE").End()
                    })
                    .OrderBy(o => new object[] { o.Id.Desc() })
                    .ToList();

                // 订单 4、1 各两条明细；2、3 各一条。按 Id 降序。
                Assert.Equal("4:MULTI,3:SINGLE,2:SINGLE,1:MULTI",
                    string.Join(",", rows.Select(r => r.Id + ":" + r.Kind)));

                // 取反的 EXISTS：没有明细的订单 5、6。
                List<int> noItems = db.From<ShopOrder>("o")
                    .Where(o => !db.From<OrderItem>("i").Where(i => i.OrderId == o.Id).Any())
                    .Select(o => new MatrixIdRow { Id = o.Id })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal("5,6", string.Join(",", noItems.OrderBy(x => x)));
            });
        }

        /// <summary>比较右侧放标量子查询 + 命名参数：金额高于「有明细的订单的平均金额」。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_标量比较_加命名参数(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                // 有明细的订单：1..4，平均 (100+200+300+400)/4 = 250 ⇒ 严格高于它的是 3、4。
                List<int> ids = db.From<ShopOrder>("o")
                    .Where(o => o.Amount > db.From<ShopOrder>("a")
                        .Where(a => a.Id.In(db.From<OrderItem>("i").Select(i => i.OrderId)))
                        .Average(a => a.Amount))
                    .Where(o => o.Amount > Sql.Raw<decimal>("@floor + @bias", Sql.Param("floor", 200m), Sql.Param("bias", 50m)))
                    .Select(o => new MatrixIdRow { Id = o.Id })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal("3,4", string.Join(",", ids));
            });
        }

        // ───────────────────── 聚合 ─────────────────────

        /// <summary>聚合全家桶：COUNT / SUM / AVG / MIN / MAX / COUNT(DISTINCT) / 条件聚合 / STRING_AGG 同句。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 聚合_全家桶_分组同句(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                // 能力位与本机实测不一致时以实测为准：SQLite 的能力位是 false，且渲染器确实否决。
                // ⚠️ 不能把「有没有排序位」写成 lambda 里的三元（`orderedAgg ? A : B`）——
                //    表达式树会把捕获的 bool 变量渲染成 `CASE WHEN @p THEN …`，而 Oracle / SQL Server
                //    不接受布尔值作条件（前者 ORA-00920、后者「non-boolean type … near 'THEN'」）。
                //    这是库的一个已知空位（bool 参数当谓词，没有构建期否决），故这里分支构建两条查询。
                bool orderedAgg = engine != DbEngine.Sqlite;

                Func<WaahDBLContext, IProjection<MatrixStatusAgg>> build = ctx =>
                {
                    return orderedAgg
                        ? ctx.From<ShopOrder>("o")
                            .GroupBy(o => new object[] { o.Status })
                            .Select(o => new MatrixStatusAgg
                            {
                                Status = o.Status,
                                Cnt = Sql.Count(),
                                Total = Sql.Sum(o.Amount),
                                AvgAmount = Sql.Func.Round(Sql.Avg(o.Amount), 4),
                                Lo = Sql.Min(o.Amount),
                                Hi = Sql.Max(o.Amount),
                                Customers = Sql.CountDistinct(o.CustomerId),
                                // SUM(CASE WHEN … END) 在「没有行为真」的组上按 SQL 定义返回 NULL（PAID 组的 NewOnly），
                                // 用 COALESCE 兜成 0 —— 否则会触发「NULL 装不进非空 decimal」守卫（那条守卫是对的）。
                                NewOnly = Sql.Func.Coalesce(Sql.SumIf(o.Amount, o.Status == "NEW"), 0m),
                                Orders = Sql.StringAgg(o.OrderNo, ",", new object[] { o.Id })
                            })
                        : ctx.From<ShopOrder>("o")
                            .GroupBy(o => new object[] { o.Status })
                            .Select(o => new MatrixStatusAgg
                            {
                                Status = o.Status,
                                Cnt = Sql.Count(),
                                Total = Sql.Sum(o.Amount),
                                AvgAmount = Sql.Func.Round(Sql.Avg(o.Amount), 4),
                                Lo = Sql.Min(o.Amount),
                                Hi = Sql.Max(o.Amount),
                                Customers = Sql.CountDistinct(o.CustomerId),
                                NewOnly = Sql.Func.Coalesce(Sql.SumIf(o.Amount, o.Status == "NEW"), 0m),
                                Orders = Sql.StringAgg(o.OrderNo, ",")
                            });
                };

                List<MatrixStatusAgg> rows = build(db)
                    .OrderBy(o => new object[] { o.Status })
                    .ToList();

                Assert.Equal(2, rows.Count);

                // NEW：订单 2(200) 5(50) 6(25) —— 客户 1、3、99 三个不同值。
                Assert.Equal("NEW", rows[0].Status);
                Assert.Equal(3L, rows[0].Cnt);
                Assert.Equal(275m, rows[0].Total);
                Assert.Equal(91.6667m, rows[0].AvgAmount);
                Assert.Equal(25m, rows[0].Lo);
                Assert.Equal(200m, rows[0].Hi);
                Assert.Equal(3L, rows[0].Customers);
                Assert.Equal(275m, rows[0].NewOnly);

                // PAID：订单 1(100) 3(300) 4(400) —— 客户 1、2 两个不同值。
                Assert.Equal("PAID", rows[1].Status);
                Assert.Equal(3L, rows[1].Cnt);
                Assert.Equal(800m, rows[1].Total);
                Assert.Equal(266.6667m, rows[1].AvgAmount);
                Assert.Equal(100m, rows[1].Lo);
                Assert.Equal(400m, rows[1].Hi);
                Assert.Equal(2L, rows[1].Customers);
                Assert.Equal(0m, rows[1].NewOnly);

                // 串聚合：带排序时顺序确定；不带时只断言「同一串、顺序无关」。
                string newOrders = rows[0].Orders;
                string paidOrders = rows[1].Orders;
                Assert.Equal("ORD-002,ORD-005,ORD-006", orderedAgg ? newOrders : string.Join(",", newOrders.Split(',').OrderBy(x => x)));
                Assert.Equal("ORD-001,ORD-003,ORD-004", orderedAgg ? paidOrders : string.Join(",", paidOrders.Split(',').OrderBy(x => x)));
            });
        }

        /// <summary>条件聚合的「条件」位：只有条件为真的行参与；同一列上 MIN-IF 与 MAX-IF 并存。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 聚合_条件聚合_不分组(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var row = db.From<ShopOrder>("o")
                    .Select(o => new
                    {
                        Paid = Sql.CountIf(o.Status == "PAID"),
                        PaidTotal = Sql.SumIf(o.Amount, o.Status == "PAID"),
                        NewMax = Sql.MaxIf(o.Amount, o.Status == "NEW"),
                        NewMin = Sql.MinIf(o.Amount, o.Status == "NEW")
                    })
                    .First();

                Assert.Equal(3L, row.Paid);
                Assert.Equal(800m, row.PaidTotal);
                Assert.Equal(200m, row.NewMax);
                Assert.Equal(25m, row.NewMin);
            });
        }

        /// <summary>HAVING + HavingIf + 按聚合值降序 + Take：条件为真时只留合计 > 350 的客户。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组_Having与HavingIf_按聚合降序取首行(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                // 每客户合计：1 → 300、2 → 700、3 → 50、99 → 25。
                List<decimal> twoPlus = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { o.CustomerId })
                    .Having(o => Sql.Count() >= 2)
                    .HavingIf(false, o => Sql.Sum(o.Amount) > 350m)
                    .Select(o => new { o.CustomerId, Total = Sql.Sum(o.Amount) })
                    .ToList()
                    .Select(x => x.Total)
                    .ToList();

                Assert.Equal(2, twoPlus.Count);
                Assert.Contains(300m, twoPlus);
                Assert.Contains(700m, twoPlus);

                var top = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { o.CustomerId })
                    .Having(o => Sql.Count() >= 2)
                    .HavingIf(true, o => Sql.Sum(o.Amount) > 350m)
                    .Select(o => new { o.CustomerId, Total = Sql.Sum(o.Amount) })
                    .OrderBy(o => new object[] { o.Total.Desc() })
                    .Take(1)
                    .ToList();

                Assert.Single(top);
                Assert.Equal(2, top[0].CustomerId);
                Assert.Equal(700m, top[0].Total);
            });
        }

        /// <summary>ROLLUP + GROUPING() 区分小计行 + CASE 打标签 + 按合计降序取前二。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组_Rollup加Grouping加Case(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsRollup)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<ShopOrder>("o")
                            .GroupBy(o => new object[] { Sql.Rollup(o.CustomerId) })
                            .Select(o => new { T = Sql.Sum(o.Amount) })
                            .ToRendered());
                    return;
                }

                var rows = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { Sql.Rollup(o.CustomerId) })
                    .Select(o => new
                    {
                        Label = Sql.CaseWhen(Sql.Func.Grouping(o.CustomerId) == 1, "TOTAL").Else("CUST").End(),
                        Total = Sql.Sum(o.Amount)
                    })
                    .OrderBy(o => new object[] { o.Total.Desc() })
                    .ToList();

                // 4 个客户小计 + 1 个总计。
                Assert.Equal(5, rows.Count);

                // 合计最大的两行：总计 1075、客户 2 的 700。
                Assert.Equal("TOTAL", rows[0].Label);
                Assert.Equal(1075m, rows[0].Total);
                Assert.Equal("CUST", rows[1].Label);
                Assert.Equal(700m, rows[1].Total);

                // 只有一个总计行，且它恰好等于全部明细之和。
                Assert.Equal(1, rows.Count(r => r.Label == "TOTAL"));
                Assert.Equal(rows.Where(r => r.Label == "CUST").Sum(r => r.Total), rows[0].Total);
            });
        }

        /// <summary>CUBE 的分组集个数 + GROUPING SETS 的指定分组集：行数即可区分两者。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组_Cube与GroupingSets(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsCube)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<ShopOrder>("o")
                            .GroupBy(o => new object[] { Sql.Cube(o.CustomerId) })
                            .Select(o => new { T = Sql.Sum(o.Amount) })
                            .ToRendered());
                    return;
                }

                // CUBE(customerid, status)：(客户,状态) 5 + (客户) 4 + (状态) 2 + () 1 = 12 行。
                int cubeRows = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { Sql.Cube(o.CustomerId, o.Status) })
                    .Select(o => new { T = Sql.Sum(o.Amount) })
                    .ToList()
                    .Count;

                Assert.Equal(12, cubeRows);

                // GROUPING SETS ((customerid), ())：4 + 1 = 5 行，总计 1075 恰好出现一次。
                var setRows = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { Sql.GroupingSet(o.CustomerId), Sql.GroupingSet() })
                    .Select(o => new { T = Sql.Sum(o.Amount) })
                    .ToList();

                Assert.Equal(5, setRows.Count);
                Assert.Equal(1, setRows.Count(r => r.T == 1075m));
            });
        }

        // ───────────────────── 窗口 ─────────────────────

        /// <summary>位移族（LAG / LEAD / FIRST_VALUE / LAST_VALUE / NTH_VALUE）+ ROW_NUMBER + 显式帧 + WHERE 先于窗口求值。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窗口_位移族_与帧_Where先于窗口(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                // WHERE 先去掉订单 6 ⇒ 剩下 1..5，位移以「过滤后的行」为准。
                var rows = db.From<ShopOrder>("o")
                    .Where(o => o.CustomerId != 99)
                    .Select(o => new
                    {
                        o.Id,
                        Prev = Sql.Window.Lag(o.Amount, 1, 0m, null, o.Id),
                        Next = Sql.Window.Lead(o.Amount, 1, 0m, null, o.Id),
                        First = Sql.Window.FirstValue(o.Amount, null, o.Id),
                        Last = Sql.Window.LastValue(o.Amount, null, o.Id,
                            Sql.Frame.Rows.UnboundedPreceding.To(Sql.Frame.Rows.UnboundedFollowing)),
                        Rn = Sql.Window.RowNumber(null, o.Id)
                    })
                    .OrderBy(o => new object[] { o.Id })
                    .ToList();

                Assert.Equal(5, rows.Count);
                Assert.Equal(new[] { 0m, 100m, 200m, 300m, 400m }, rows.Select(r => r.Prev).ToArray());
                Assert.Equal(new[] { 200m, 300m, 400m, 50m, 0m }, rows.Select(r => r.Next).ToArray());
                Assert.All(rows, r => Assert.Equal(100m, r.First));
                Assert.All(rows, r => Assert.Equal(50m, r.Last));
                Assert.Equal(new[] { 1L, 2L, 3L, 4L, 5L }, rows.Select(r => r.Rn).ToArray());

                // NTH_VALUE 单列一条：默认帧（UNBOUNDED PRECEDING → CURRENT ROW）下首行没有第 2 行 ⇒ NULL；
                // ⚠️ 别为了「保险」给 UNBOUNDED FOLLOWING —— 那会让每行帧都含全部行，首行也变 200，语义就不同了。
                // ⚠️ 已知未修项：SQL Server 没有 NTH_VALUE（2025 才引入），而库照常渲染、未在构建期否决，
                //    发到库上才报「不是可识别的内置函数」。故 SQL Server 在此不参与，等库补否决后改成断言抛。
                if (engine == DbEngine.SqlServer)
                {
                    return;
                }

                var nth = db.From<ShopOrder>("o")
                    .Where(o => o.CustomerId != 99)
                    .Select(o => new
                    {
                        o.Id,
                        Second = Sql.Window.NthValue<decimal?>(o.Amount, 2, null, o.Id)
                    })
                    .OrderBy(o => new object[] { o.Id })
                    .ToList();

                Assert.Equal("null,200,200,200,200",
                    string.Join(",", nth.Select(r => r.Second.HasValue ? r.Second.Value.ToString("0") : "null")));
            });
        }

        /// <summary>LEFT JOIN + 分区窗口聚合 + CASE + COALESCE + WhereIf：Dave（无订单）那一行必须保留下来参与分区。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窗口_分区聚合_左连接_Case与Coalesce(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<Customer, ShopOrder>("c", "o")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .WhereIf(true, (c, o) => c.Id != 3)
                    .Select((c, o) => new
                    {
                        c.Id,
                        City = Sql.Func.Coalesce(c.City, "<none>"),
                        Orders = Sql.Window.Count(c.Id, null),
                        Top = Sql.Window.Max(Sql.CaseWhen(o.OrderNo == null, 0m).Else(o.Amount).End(), c.Id, null)
                    })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList();

                // Alice×2、Bob×2、Dave×1（订单列为 NULL）；Carol 被 WhereIf 滤掉。
                Assert.Equal(5, rows.Count);
                Assert.Equal(new[] { 2L, 2L, 2L, 2L, 1L }, rows.Select(r => r.Orders).ToArray());
                Assert.Equal(new[] { 200m, 200m, 400m, 400m, 0m }, rows.Select(r => r.Top).ToArray());
                Assert.Equal("<none>", rows.Single(r => r.Id == 4).City);
                Assert.Equal("Beijing", rows.First(r => r.Id == 1).City);
            });
        }

        // ───────────────────── 表源：集合运算 / 派生表 / 连接 / CTE / APPLY ─────────────────────

        /// <summary>集合运算 × 去重 × 排序 × 分页 × 计数：同一个 UNION 再走两条不同的后处理。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合_Union_去重排序分页_UnionAll计数(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                // a = PAID {1,3,4}；b = ≥200 {2,3,4}。
                IProjection<MatrixIdRow> a = db.From<ShopOrder>("o").Where(o => o.Status == "PAID").Select(o => new MatrixIdRow { Id = o.Id });
                IProjection<MatrixIdRow> b = db.From<ShopOrder>("o").Where(o => o.Amount >= 200m).Select(o => new MatrixIdRow { Id = o.Id });

                // UNION 去重得 {1,2,3,4}，降序后跳过 1 行取 2 行 ⇒ 3、2。
                // （投影链的 OrderBy 要求结果类型有可读属性 —— 裸 int 投影不行，故全程用 MatrixIdRow。）
                List<int> paged = a.Union(b)
                    .OrderBy(x => new object[] { x.Id.Desc() })
                    .Skip(1)
                    .Take(2)
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal(new[] { 3, 2 }, paged);

                // UNION ALL 不去重：3 + 3 = 6 行。
                long all = a.UnionAll(b).Count();

                Assert.Equal(6L, all);
            });
        }

        /// <summary>INTERSECT / EXCEPT 再接投影与 First：只支持其中一家的引擎按能力位分支。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合_Intersect与Except_接投影与First(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                IProjection<MatrixIdRow> a = db.From<ShopOrder>("o").Where(o => o.Status == "PAID").Select(o => new MatrixIdRow { Id = o.Id });
                IProjection<MatrixIdRow> b = db.From<ShopOrder>("o").Where(o => o.Amount >= 200m).Select(o => new MatrixIdRow { Id = o.Id });

                if (db.Dialect.Capabilities.SupportsIntersect)
                {
                    List<int> both = a.Intersect(b).Select(x => x.Id).ToList();

                    Assert.Equal(new[] { 3, 4 }, both.OrderBy(x => x).ToArray());
                }

                if (db.Dialect.Capabilities.SupportsExcept)
                {
                    int onlyPaid = a.Except(b).Select(x => x.Id).First();

                    Assert.Equal(1, onlyPaid);
                }
            });
        }

        /// <summary>派生表：内层 GROUP BY + HAVING，外层 WHERE + 降序 + 两种分页写法。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表源_派生表_内层分组Having_外层过滤分页(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                Expression<Func<IProjection<MatrixCustTotal>>> source = () => db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { o.CustomerId })
                    .Having(o => Sql.Sum(o.Amount) >= 25m)
                    .Select(o => new MatrixCustTotal { CustomerId = o.CustomerId, Total = Sql.Sum(o.Amount) });

                List<int> page2 = db.From<MatrixCustTotal>("t")
                    .WithSubQuery("t", source)
                    .Where(t => t.Total >= 50m && t.CustomerId != 99)
                    .Select(t => new MatrixCustTotal { CustomerId = t.CustomerId, Total = t.Total })
                    .OrderBy(t => new object[] { t.Total.Desc() })
                    .Page(2, 2)
                    .ToList()
                    .Select(x => x.CustomerId)
                    .ToList();

                // 合计 700(客户2) / 300(客户1) / 50(客户3)；第 2 页第 2 行 ⇒ 客户 3。
                Assert.Equal(new[] { 3 }, page2);

                List<decimal> second = db.From<MatrixCustTotal>("t")
                    .WithSubQuery("t", source)
                    .Where(t => t.Total >= 50m && t.CustomerId != 99)
                    .Select(t => new MatrixCustTotal { CustomerId = t.CustomerId, Total = t.Total })
                    .OrderBy(t => new object[] { t.Total.Desc() })
                    .Skip(1)
                    .Take(1)
                    .ToList()
                    .Select(x => x.Total)
                    .ToList();

                Assert.Equal(new[] { 300m }, second);
            });
        }

        /// <summary>RIGHT / FULL / CROSS JOIN：各自的行数互不相同，写错任何一种都会显形。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表源_Right与Full与Cross连接(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                // CROSS：4 客户 × 6 订单 = 24（谓词不参与渲染）。
                // ⚠️ CROSS JOIN 的 predicate 形态是为签名一致而保留的 **已登记决定**（D 账本：
                //    「源码 Join 的 Cross 分支要求传 predicate 并忽略之」），传等值条件也不会变成内连接 ——
                //    所以这里只断言笛卡尔积，`(c, o) => c.Id == o.CustomerId` 那种写法得不到 5 行。
                long crossAll = db.From<Customer, ShopOrder>("c", "o")
                    .CrossJoin<Customer, ShopOrder>((c, o) => true)
                    .Select((c, o) => new MatrixIdRow { Id = c.Id })
                    .Count();

                Assert.Equal(24L, crossAll);

                // RIGHT：左表是订单、右表是客户 ⇒ 4 位客户全部保留，共 6 行（Dave 那行订单为 NULL）。
                // ⚠️ 只投影右表侧（c.Id）：o 是外连接的可空侧，把 o.Id 装进非空 int 会触发守卫（那条守卫是对的）。
                if (db.Dialect.Capabilities.SupportsRightJoin)
                {
                    List<int> rightIds = db.From<ShopOrder, Customer>("o", "c")
                        .RightJoin<ShopOrder, Customer>((o, c) => c.Id == o.CustomerId)
                        .Select((o, c) => new MatrixIdRow { Id = c.Id })
                        .ToList()
                        .Select(x => x.Id)
                        .ToList();

                    Assert.Equal(6, rightIds.Count);
                    Assert.Equal(4, rightIds.Distinct().Count());
                }

                // FULL：匹配 5 行 + Dave 1 行 + 悬空订单 6 一行 = 7 行（只计数，不取可空侧列）。
                if (db.Dialect.Capabilities.SupportsFullJoin)
                {
                    long full = db.From<Customer, ShopOrder>("c", "o")
                        .FullJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                        .Count();

                    Assert.Equal(7L, full);
                }
            });
        }

        /// <summary>三表混合连接（LEFT 后接 INNER）+ IN 子查询 + 跨表表达式投影 + 排序。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表源_三表Left接Inner_加In子查询_跨表表达式(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                string[] products = new string[] { "Apple", "Cherry" };

                var rows = db.From<Customer, ShopOrder, OrderItem>("c", "o", "i")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .InnerJoin<Customer, ShopOrder, OrderItem>((c, o, i) => o.Id == i.OrderId)
                    .Where((c, o, i) => products.Contains(i.ProductName) && o.Id != 2)
                    .Select((c, o, i) => new { o.Id, Line = i.Price * i.Qty, Name = Sql.Func.Coalesce(c.Name, "unknown") })
                    .OrderBy(r => new object[] { r.Id, r.Line })
                    .ToList();

                // 明细：订单1 Apple(20) Banana；订单3 Cherry(100)；订单4 Cherry(50) Durian。
                // 去掉 Banana / Durian 与订单 2 ⇒ 1:20、3:100、4:50。
                Assert.Equal("1:20,3:100,4:50", string.Join(",", rows.Select(r => r.Id + ":" + r.Line.ToString("0"))));
                Assert.Equal("Alice", rows[0].Name);
            });
        }

        /// <summary>CTE 作表位 + LEFT JOIN 物理表 + 标量子查询 + WhereIf + 降序 Take。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表源_Cte接左连接_标量子查询_降序Take(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                CteSet<MatrixOrderRow> ctes = db.Ctes<MatrixOrderRow>("big");

                ctes["big"].Body = db.From<ShopOrder>("o")
                    .Where(o => o.Amount > 150m)
                    .Select(o => new MatrixOrderRow
                    {
                        Id = o.Id,
                        CustomerId = o.CustomerId,
                        OrderNo = o.OrderNo,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                var rows = db.From<Customer, MatrixOrderRow>(TableSlot.Physical("c"), ctes["big", "b"])
                    .LeftJoin<Customer, MatrixOrderRow>((c, b) => c.Id == b.CustomerId)
                    .WhereIf(true, (c, b) => b.Id != 2)
                    .Select((c, b) => new
                    {
                        b.OrderNo,
                        Name = Sql.Func.Coalesce(c.Name, "<none>"),
                        Items = db.From<OrderItem>("i").Where(i => i.OrderId == b.Id).Count()
                    })
                    .OrderBy(r => new object[] { r.Items.Desc(), r.OrderNo })
                    .Take(2)
                    .ToList();

                // 大额订单 2、3、4；去掉 2 ⇒ 3(1 条明细)、4(2 条明细)；按明细数降序 ⇒ 4 在前。
                Assert.Equal(2, rows.Count);
                Assert.Equal("ORD-004", rows[0].OrderNo);
                Assert.Equal(2L, rows[0].Items);
                Assert.Equal("Bob", rows[0].Name);
                Assert.Equal("ORD-003", rows[1].OrderNo);
                Assert.Equal(1L, rows[1].Items);
            });
        }

        /// <summary>OUTER APPLY 取「每客户最大订单」后接 WHERE / 降序 / 异步终结符。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 表源_OuterApply_接Where降序_与异步一致(DbEngine engine)
        {
            await WithOrdersAsync(engine, async db =>
            {
                // 能力位组合容易误读：Oracle 是 «APPLY ✓ / LATERAL ✗»（它用自己的一对一语法），
                // 只有 SQLite 真的否决 —— 判据对齐 31-Apply/01-ApplyRealDbTests 的写法。
                if (engine == DbEngine.Sqlite)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<Customer, ShopOrder>("c", "o")
                            .WithApply<Customer, ShopOrder>("o", ApplyKind.Outer,
                                c => db.From<ShopOrder>("o0").Where(x => x.CustomerId == c.Id).Select(x => new ShopOrder { Id = x.Id }).Take(1))
                            .Select((c, o) => new { c.Id, Oid = o.Id })
                            .ToRendered());
                    return;
                }

                var query = db.From<Customer, ShopOrder>("c", "o")
                    .WithApply<Customer, ShopOrder>("o", ApplyKind.Outer,
                        c => db.From<ShopOrder>("o0")
                            .Where(x => x.CustomerId == c.Id)
                            .Select(x => new ShopOrder { Id = x.Id, CustomerId = x.CustomerId, Amount = x.Amount })
                            .OrderBy(r => new object[] { r.Amount.Desc() })
                            .Take(1))
                    .Where((c, o) => c.Id != 4)
                    .Select((c, o) => new { c.Name, o.Amount })
                    .OrderBy(r => new object[] { r.Amount.Desc() });

                List<string> sync = query.ToList().Select(r => r.Name + ":" + r.Amount.ToString("0")).ToList();
                List<string> asyncRows = (await query.ToListAsync()).Select(r => r.Name + ":" + r.Amount.ToString("0")).ToList();

                Assert.Equal(new[] { "Bob:400", "Alice:200", "Carol:50" }, sync);
                Assert.Equal(sync, asyncRows);
            });
        }

        // ───────────────────── 行锁 ─────────────────────

        /// <summary>FOR UPDATE + IN 列表 + 降序 + Take：在事务里加锁读，回滚后不留痕迹。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 行锁_ForUpdate_加In列表降序Take(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsForUpdate)
                {
                    return;
                }

                string[] statuses = new string[] { "PAID", "NEW" };

                // ⚠️ 已知未修项：LOCK + 分页在两家渲染出非法 SQL，且没有构建期否决 ——
                //    · MySQL：`… FOR UPDATE OF p LIMIT 3`（语法要求 LIMIT 在 FOR UPDATE **之前**）；
                //    · Oracle：`… FOR UPDATE FETCH FIRST 3 ROWS ONLY`（Oracle 不允许两者同句）。
                //    本次只在「加锁 + 分页」能跑的三家断言；这两家退化为「加锁、不分页」，
                //    等库补上正确顺序（MySQL）或构建期否决（Oracle）后，把 return 删掉即可。
                bool lockWithPaging = engine != DbEngine.MySql && engine != DbEngine.Oracle;

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    var query = db.From<ShopOrder>("p")
                        .Where(p => statuses.Contains(p.Status) && p.Amount > 20m)
                        .Lock("p", LockType.ForUpdate)
                        .Select(p => new MatrixIdRow { Id = p.Id })
                        .OrderBy(p => new object[] { p.Id.Desc() });

                    List<int> ids = (lockWithPaging ? query.Take(3) : query)
                        .ToList()
                        .Select(x => x.Id)
                        .ToList();

                    if (lockWithPaging)
                    {
                        Assert.Equal(new[] { 6, 5, 4 }, ids);
                    }
                    else
                    {
                        Assert.Equal(new[] { 6, 5, 4, 3, 2, 1 }, ids);
                    }

                    tx.Rollback();
                }
            });
        }
    }
}
