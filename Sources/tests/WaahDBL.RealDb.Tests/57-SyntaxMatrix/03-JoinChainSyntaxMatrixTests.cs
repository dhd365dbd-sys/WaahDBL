using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SyntaxMatrix
{
    /// <summary>「客户 + 聚合」行（LEFT JOIN 下合计可为 NULL，故用 <c>decimal?</c>）。</summary>
    public class MatrixJoinAgg
    {
        public int CustomerId { get; set; }

        public string Name { get; set; }

        public long Cnt { get; set; }

        public decimal? Total { get; set; }
    }

    /// <summary>
    /// <b>语法组合矩阵（JOIN 链侧）</b>：补 <see cref="SelectSyntaxMatrixTests"/> 里「连接」与
    /// 「分组 / 派生表 / CTE / 窗口族」之间的空白组合。
    /// <para>
    /// 01 文件已验证各连接形态单独可跑、分组单独可跑；本文件只做「叠在同一条语句里」的用例，
    /// 每个语法件都要在结果里留下可区分的痕迹（行数、NULL、合计值），否则一个渲染错会被另一个掩盖。
    /// 种子同前：4 客户 / 6 订单 / 6 明细，订单 5、6 无明细，订单 6 指向不存在的客户 99。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class JoinChainSyntaxMatrixTests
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

        // ───────────────────── LEFT JOIN + 分组 ─────────────────────

        /// <summary>
        /// <b>LEFT JOIN 后分组计数/求和 + HAVING</b>：Dave 没有订单，LEFT 必须保留一行
        /// （计数 1、合计 NULL），而 INNER 会直接丢掉他 —— 这正是用 LEFT 而非 INNER 的证据。
        /// <para>
        /// 每客户：1 → 2 单 / 300；2 → 2 单 / 700；3 → 1 单 / 50；4 → 1 行 / NULL。
        /// <c>HAVING COUNT(*) &lt;= 1</c> ⇒ 只剩客户 3、4；按 id 升序断言合计
        /// （Dave 的 NULL 合计若被驱动隐式转成 0，这里会红）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 左连接_分组计数求和_Having过滤(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                List<MatrixJoinAgg> rows = db.From<Customer, ShopOrder>("c", "o")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .GroupBy((c, o) => new object[] { c.Id, c.Name })
                    .Having((c, o) => Sql.Count() <= 1)
                    .Select((c, o) => new MatrixJoinAgg
                    {
                        CustomerId = c.Id,
                        Name = c.Name,
                        Cnt = Sql.Count(),
                        Total = Sql.Sum(o.Amount)
                    })
                    .OrderBy(r => new object[] { r.CustomerId })
                    .ToList();

                Assert.Equal(2, rows.Count);

                Assert.Equal(3, rows[0].CustomerId);
                Assert.Equal("Carol", rows[0].Name);
                Assert.Equal(1L, rows[0].Cnt);
                Assert.Equal(50m, rows[0].Total);

                // LEFT JOIN 的「空侧」：分组键来自客户（保留侧），合计来自订单（可空侧）。
                Assert.Equal(4, rows[1].CustomerId);
                Assert.Equal(1L, rows[1].Cnt);
                Assert.Null(rows[1].Total);
            });
        }

        // ───────────────────── RIGHT / FULL JOIN + 谓词 ─────────────────────

        /// <summary>
        /// <b>RIGHT JOIN + IN 列表 + 比较谓词</b>：右表（客户）全部保留，
        /// WHERE 作用在保留侧与匹配行上 ⇒ 只留北京/广州客户的金额 &gt; 20 的订单。
        /// <para>
        /// 期望 3 行：Alice 的订单 1、2；Carol 的订单 5。右连接保留 Dave（订单 NULL 被
        /// <c>Amount &gt; 20</c> 的 UNKNOWN 滤掉）与 Bob（城市不在列表）—— 两者都不出现，
        /// 但理由不同，合起来钉住 RIGHT 与 IN/比较的组合语义。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 右连接_叠In列表与比较谓词(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                string[] cities = new string[] { "Beijing", "Guangzhou" };

                if (!db.Dialect.Capabilities.SupportsRightJoin)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<ShopOrder, Customer>("o", "c")
                            .RightJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                            .ToRendered());
                    return;
                }

                var rows = db.From<ShopOrder, Customer>("o", "c")
                    .RightJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Where((o, c) => cities.Contains(c.City) && o.Amount > 20m)
                    // 可空侧（o）只经 Coalesce 投影，不把 NULL 装进非空 int。
                    .Select((o, c) => new { c.Id, Oid = Sql.Func.Coalesce(o.Id, 0) })
                    .OrderBy(r => new object[] { r.Id, r.Oid })
                    .ToList();

                Assert.Equal("1:1,1:2,3:5",
                    string.Join(",", rows.Select(r => r.Id + ":" + r.Oid)));
            });
        }

        /// <summary>
        /// <b>FULL JOIN + WHERE（Between + NotNull）</b>：全连接两侧都不完整的行（Dave / 订单 6）
        /// 必须被谓词滤掉，且 <c>o.Amount BETWEEN</c> 的 UNKNOWN 不能误放行 NULL 金额的行。
        /// <para>期望 4 行：金额 100/200/300/400 的订单，客户 id 依次 1,1,2,2。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 全连接_叠Between与NotNull(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsFullJoin)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<Customer, ShopOrder>("c", "o")
                            .FullJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                            .ToRendered());
                    return;
                }

                List<int> ids = db.From<Customer, ShopOrder>("c", "o")
                    .FullJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Where((c, o) => o.Amount.Between(100m, 400m) && c.City != null)
                    .Select((c, o) => new MatrixIdRow { Id = c.Id })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal("1,1,2,2", string.Join(",", ids));
            });
        }

        // ───────────────────── CROSS JOIN + CTE ─────────────────────

        /// <summary>
        /// <b>CTE 作交叉连接的一方 + 外层 WHERE + IN 列表</b>：
        /// CTE 先筛出 PAID 订单（3 行），与 4 位客户做笛卡尔积 = 12；再在外层过滤
        /// <c>c.Id &lt;= 2</c> 且 <c>p.Amount &gt;= 100</c> ⇒ 2 × 3 = 6。
        /// <para>
        /// CROSS JOIN 的谓词按已登记决策被忽略，所以过滤只能出现在外层 Where ——
        /// 这条用例正好证明「忽略的是连接谓词，不是之后的 Where」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 交叉连接_Cte来源_叠In列表与外层Where(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                string[] paid = new string[] { "PAID" };

                CteSet<MatrixOrderRow> ctes = db.Ctes<MatrixOrderRow>("paid");
                ctes["paid"].Body = db.From<ShopOrder>("o")
                    .Where(o => paid.Contains(o.Status))
                    .Select(o => new MatrixOrderRow
                    {
                        Id = o.Id,
                        CustomerId = o.CustomerId,
                        OrderNo = o.OrderNo,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                long count = db.From<Customer, MatrixOrderRow>(TableSlot.Physical("c"), ctes["paid", "p"])
                    .CrossJoin<Customer, MatrixOrderRow>((c, p) => true)
                    .Where((c, p) => c.Id <= 2 && p.Amount >= 100m)
                    .Count();

                Assert.Equal(6L, count);
            });
        }

        // ───────────────────── 派生表 + IN 子查询 ─────────────────────

        /// <summary>
        /// <b>派生表（WithSubQuery）外层叠 IN 子查询与 Between</b>：
        /// 内层按客户聚合合计，外层要求合计 ∈ [60,750] 且该客户有 PAID 订单。
        /// <para>
        /// 合计：1 → 300、2 → 700、3 → 50、99 → 25；有 PAID 订单的客户 = 1、2
        /// ⇒ 结果 2 行，按合计降序 700(客户2)、300(客户1)。客户 3 被 IN 子查询挡掉，
        /// 客户 99 同时被区间与 IN 挡掉 —— 两个谓词各咬掉不同的行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 派生表_叠In子查询与Between与WhereIf(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                Expression<Func<IProjection<MatrixCustTotal>>> source = () => db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { o.CustomerId })
                    .Select(o => new MatrixCustTotal
                    {
                        CustomerId = o.CustomerId,
                        Total = Sql.Sum(o.Amount)
                    });

                List<MatrixCustTotal> rows = db.From<MatrixCustTotal>("t")
                    .WithSubQuery("t", source)
                    .WhereIf(true, t => t.CustomerId != 99)
                    .Where(t => t.Total.Between(60m, 750m)
                        && t.CustomerId.In(db.From<ShopOrder>("x")
                            .Where(x => x.Status == "PAID")
                            .Select(x => x.CustomerId)))
                    .Select(t => new MatrixCustTotal { CustomerId = t.CustomerId, Total = t.Total })
                    .OrderBy(t => new object[] { t.Total.Desc() })
                    .ToList();

                Assert.Equal("2:700,1:300",
                    string.Join(",", rows.Select(r => r.CustomerId + ":" + r.Total.ToString("0"))));
            });
        }

        // ───────────────────── ROLLUP + HAVING ─────────────────────

        /// <summary>
        /// <b>ROLLUP 的小计/总计行与 HAVING 同句</b>：HAVING 对总计行同样生效
        /// （总计 1075 也参与过滤），且小计行分组键为 NULL。
        /// <para>
        /// 各状态合计：NEW 275、PAID 800；总计 1075。
        /// <c>HAVING SUM(amount) &gt; 300</c> ⇒ PAID 与总计两行；NEW 被滤掉。
        /// 不支持 ROLLUP 的方言（SQLite）走构建期否决分支。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Rollup_叠Having_总计行同样参与过滤(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsRollup)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<ShopOrder>("o")
                            .GroupBy(o => new object[] { Sql.Rollup(o.Status) })
                            .Select(o => new { T = Sql.Sum(o.Amount) })
                            .ToRendered());
                    return;
                }

                var rows = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { Sql.Rollup(o.Status) })
                    .Having(o => Sql.Sum(o.Amount) > 300m)
                    .Select(o => new { o.Status, T = Sql.Sum(o.Amount), Cnt = Sql.Count() })
                    .OrderBy(o => new object[] { o.T })
                    .ToList();

                Assert.Equal(2, rows.Count);

                Assert.Equal("PAID", rows[0].Status);
                Assert.Equal(800m, rows[0].T);
                Assert.Equal(3L, rows[0].Cnt);

                // 总计行：ROLLUP 把分组键置 NULL。
                Assert.Null(rows[1].Status);
                Assert.Equal(1075m, rows[1].T);
                Assert.Equal(6L, rows[1].Cnt);
            });
        }

        // ───────────────────── INNER JOIN + OR / Between ─────────────────────

        /// <summary>
        /// <b>INNER JOIN + OR 嵌 Between + 二次 Where</b>：或条件的两支分别咬掉不同的行。
        /// <para>
        /// <c>c.City = 'Beijing' OR o.Amount BETWEEN 50 AND 300</c>：
        /// Alice 的两单全部命中（城市分支）；Bob 只有 300 命中（区间分支，400 在外）；
        /// Carol 的 50 命中（区间含端点）；Dave 无订单、订单 6 无客户 ⇒ INNER 自然排除。
        /// 期望 4 行，按订单号升序 <c>ORD-001,2,3,5</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 内连接_叠Or与Between_加二次Where(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                List<string> orderNos = db.From<Customer, ShopOrder>("c", "o")
                    .InnerJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Where((c, o) => c.City == "Beijing" || o.Amount.Between(50m, 300m))
                    .Where((c, o) => c.Name != null)
                    .Select((c, o) => new { o.OrderNo })
                    .OrderBy(r => new object[] { r.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-001,ORD-002,ORD-003,ORD-005", string.Join(",", orderNos));
            });
        }

        // ───────────────────── LeftJoinSub + 分组聚合 ─────────────────────

        /// <summary>
        /// <b>LeftJoinSub + 可空侧 Between + 排序</b>：子查询先筛金额 ≥ 50，外层左连接后
        /// 再用 <c>rt.Amount BETWEEN 60 AND 350</c> 过滤。
        /// <para>
        /// 子查询行：1 → 100/200、2 → 300/400、3 → 50。左连接后客户 4 的 <c>rt.Amount</c> 为 NULL，
        /// 与 BETWEEN 比较得 UNKNOWN ⇒ 被滤掉（不能当 0 放行）；客户 3 的 50 低于下界。
        /// 期望 3 行，按金额降序 <c>Bob:300,Alice:200,Alice:100</c>。
        /// </para>
        /// <para>
        /// <b>GroupBy 为什么不在本链上</b>：<see cref="IFromWithSubQuery{T,TSub}"/> 只暴露
        /// <c>Where</c> / <c>Select</c>，分组必须换成多表链（见上面的 LEFT JOIN 用例）——
        /// 这是接口边界，不是本用例漏写。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 左连接子查询_叠可空侧Between与排序(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var sub = db.From<ShopOrder>("o2")
                    .Where(o2 => o2.Amount >= 50m)
                    .Select(o2 => new { o2.CustomerId, o2.Amount });

                var rows = db.From<Customer>("c")
                    .LeftJoinSub(sub, "rt", (c, rt) => c.Id == rt.CustomerId)
                    .Where((c, rt) => rt.Amount.Between(60m, 350m))
                    .Select((c, rt) => new { c.Name, rt.Amount })
                    .OrderBy(r => new object[] { r.Amount.Desc() })
                    .ToList();

                Assert.Equal("Bob:300,Alice:200,Alice:100", string.Join(",",
                    rows.Select(r => r.Name + ":" + r.Amount.ToString("0"))));
            });
        }

        // ───────────────────── 左连接 + OR / LIKE ─────────────────────

        /// <summary>
        /// <b>LEFT JOIN + OR（StartsWith / EndsWith）</b>：或条件的两支分别命中保留侧与可空侧。
        /// <para>
        /// <c>c.Name LIKE 'A%' OR o.OrderNo LIKE '%05'</c> ⇒ Alice 的两单（名字分支）与
        /// Carol 的 ORD-005（订单号分支）。Dave 的订单号是 NULL，LIKE 得 UNKNOWN；
        /// 名字分支也不成立 ⇒ 不出现。期望 3 行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 左连接_叠Or与Like(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<Customer, ShopOrder>("c", "o")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Where((c, o) => c.Name.StartsWith("A") || o.OrderNo.EndsWith("05"))
                    .Select((c, o) => new { c.Name, o.OrderNo })
                    .OrderBy(r => new object[] { r.Name, r.OrderNo })
                    .ToList();

                Assert.Equal("Alice:ORD-001,Alice:ORD-002,Carol:ORD-005", string.Join(",",
                    rows.Select(r => r.Name + ":" + r.OrderNo)));
            });
        }

        /// <summary>
        /// <b>LEFT JOIN + Between + NotNull</b>：区间只留 60–250，Dave 的空侧与城市为 NULL 的行都被排除。
        /// <para>
        /// 订单 1(100)、2(200) 命中；3(300)、4(400) 超上限；5(50) 低于下限。
        /// 期望 2 行，按金额降序 <c>Alice:200,Alice:100</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 左连接_叠Between与NotNull(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<Customer, ShopOrder>("c", "o")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Where((c, o) => o.Amount.Between(60m, 250m) && c.City != null)
                    .Select((c, o) => new { c.Name, o.Amount })
                    .OrderBy(r => new object[] { r.Amount.Desc() })
                    .ToList();

                Assert.Equal("Alice:200,Alice:100", string.Join(",",
                    rows.Select(r => r.Name + ":" + r.Amount.ToString("0"))));
            });
        }

        // ───────────────────── CTE + INNER JOIN + 分组 ─────────────────────

        /// <summary>
        /// <b>CTE 作表位 + INNER JOIN + GroupBy/Having/WhereIf</b>：
        /// CTE 先筛金额 ≥ 50 的订单，再与客户内连接、按客户分组，
        /// <c>HAVING SUM(amount) &gt; 300</c> 只留 Bob。
        /// <para>
        /// 每客户：1 → 2 单 / 300、2 → 2 单 / 700、3 → 1 单 / 50。
        /// 300 不满足「严格大于」⇒ 只有客户 2；订单 6(25) 与 Dave 都被 CTE / 内连接排除。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Cte来源_内连接分组_Having与WhereIf(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                CteSet<MatrixOrderRow> ctes = db.Ctes<MatrixOrderRow>("big");
                ctes["big"].Body = db.From<ShopOrder>("o")
                    .Where(o => o.Amount >= 50m)
                    .Select(o => new MatrixOrderRow
                    {
                        Id = o.Id,
                        CustomerId = o.CustomerId,
                        OrderNo = o.OrderNo,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                List<MatrixJoinAgg> rows = db.From<Customer, MatrixOrderRow>(
                        TableSlot.Physical("c"), ctes["big", "b"])
                    .InnerJoin<Customer, MatrixOrderRow>((c, b) => c.Id == b.CustomerId)
                    .WhereIf(true, (c, b) => b.Amount >= 50m)
                    .GroupBy((c, b) => new object[] { c.Id, c.Name })
                    .Having((c, b) => Sql.Sum(b.Amount) > 300m)
                    .Select((c, b) => new MatrixJoinAgg
                    {
                        CustomerId = c.Id,
                        Name = c.Name,
                        Cnt = Sql.Count(),
                        Total = Sql.Sum(b.Amount)
                    })
                    .OrderBy(r => new object[] { r.CustomerId })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(2, rows[0].CustomerId);
                Assert.Equal("Bob", rows[0].Name);
                Assert.Equal(2L, rows[0].Cnt);
                Assert.Equal(700m, rows[0].Total);
            });
        }
    }
}
