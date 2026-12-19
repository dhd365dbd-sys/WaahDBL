using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.CteSelect
{
    /// <summary>
    /// 普通 CTE 的行类型（投影别名 = 属性名）。
    /// <para>
    /// <b>★ 不要加 [Column(Name = …)]</b>：CTE 的列名来自投影别名（属性名），
    /// 若这里映射成物理列名（如 <c>amount</c>），消费端会去找 <c>"x"."amount"</c>
    /// 而 CTE 实际列叫 <c>"Amount"</c> —— PG/Oracle 报列不存在。
    /// 这也是「CTE 行类型不能直接复用物理实体」的原因。
    /// </para>
    /// </summary>
    public class OrderCteRow
    {
        public int Id { get; set; }

        public decimal Amount { get; set; }

        public string Status { get; set; }
    }

    /// <summary>
    /// <b>SELECT 侧 CTE 的真库验证</b>（递归 / 普通 / 多体）。
    /// <para>
    /// <b>为什么必须补</b>：CTE 的 SQL 形态在渲染层被钉得很死
    ///（<c>10-CteRenderingTests</c> 7 条 + Core 的 <c>CteTests</c>/<c>CteRecursiveShapeTests</c> 27 条），
    /// 但<b>一条真库用例都没有</b> —— 递归 CTE 从未在任何一个真实数据库上执行过。
    /// 典型的「渲染对 ≠ 真跑过」盲区：<c>RECURSIVE</c> 关键字位置、自引用解析、
    /// <c>UNION ALL</c> 边界、Oracle 的 <c>CONNECT BY</c> 替代形态，都只有连库才会暴露。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CteSelectTests
    {
        private static void WithTree(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTreeScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbTreeScratch.Drop(engine, db);
                }
            }
        }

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

        /// <summary>
        /// <b>递归 CTE 真跑（五库）</b>：从根节点 1 展开整棵 BOM 树。
        /// <para>
        /// 种子是一棵 4 层 7 节点的树：
        /// <code>
        /// 1 root
        /// ├── 2 A ── 4 A1 ── 7 A1a
        /// │      └─ 5 A2
        /// └── 3 B ── 6 B1
        /// </code>
        /// 断言 <b>Level 序列 = 1,2,2,3,3,3,4</b> —— 只断行数（7）不够：
        /// 「一层 JOIN 冒充递归」也可能凑出 7 行，但层级分布会不对。
        /// </para>
        /// <para>
        /// 覆盖的方言差异：PG / MySQL / SQLite 需 <c>WITH RECURSIVE</c>，
        /// SQL Server / Oracle 不带该关键字（Oracle 走递归 WITH 而非 <c>CONNECT BY</c>）。
        /// 若渲染猜错，五库里必有一家语法报错。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 递归CTE_BOM树_五库真跑(DbEngine engine)
        {
            WithTree(engine, db =>
            {
                CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>("bom");

                // 锚点：父为 NULL 的根节点。
                ctes["bom"].Body = db.From<BomTable>("b")
                    .Where<BomTable>(b => b.ParentId == null)
                    .Select<BomTable, BomCteRow>(b => new BomCteRow
                    {
                        Id = b.Id,
                        Level = 1
                    });

                // 递归成员：自引用 CTE JOIN 子节点（c.parent_id = t.id）。
                ctes["bom"].UnionAll(
                    db.From<BomTable, BomCteRow>(db["c"], ctes["bom", "t"])
                        .InnerJoin<BomTable, BomCteRow>((c, t) => c.ParentId == t.Id)
                        .Select<BomTable, BomCteRow, BomCteRow>((c, t) => new BomCteRow
                        {
                            Id = c.Id,
                            Level = t.Level + 1
                        }));

                List<BomCteRow> rows = db.From<BomCteRow>(ctes["bom", "x"])
                    .Select<BomCteRow, BomCteRow>(r => new BomCteRow
                    {
                        Id = r.Id,
                        Level = r.Level
                    })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList();

                Assert.Equal(7, rows.Count);
                Assert.Equal("1,2,3,4,5,6,7", string.Join(",", rows.Select(r => r.Id)));
                Assert.Equal("1,2,2,3,3,3,4", string.Join(",", rows.Select(r => r.Level)));

                // 最深节点证明「逐层展开」而非「一层 JOIN 冒充」。
                BomCteRow deepest = rows.Single(r => r.Id == 7);
                Assert.Equal(4, deepest.Level);
            });
        }

        /// <summary>
        /// <b>递归 CTE 从中间节点起算</b>：从 4（A1）出发应得 4 → 7 两行。
        /// <para>
        /// 与上一条的区别：锚点不是根，验证「锚点条件换成 ParentId == 4」时递归仍从该点向下展开。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 递归CTE_从中间节点起算(DbEngine engine)
        {
            WithTree(engine, db =>
            {
                CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>("sub");

                ctes["sub"].Body = db.From<BomTable>("b")
                    .Where<BomTable>(b => b.Id == 4)
                    .Select<BomTable, BomCteRow>(b => new BomCteRow
                    {
                        Id = b.Id,
                        Level = 1
                    });

                ctes["sub"].UnionAll(
                    db.From<BomTable, BomCteRow>(db["c"], ctes["sub", "t"])
                        .InnerJoin<BomTable, BomCteRow>((c, t) => c.ParentId == t.Id)
                        .Select<BomTable, BomCteRow, BomCteRow>((c, t) => new BomCteRow
                        {
                            Id = c.Id,
                            Level = t.Level + 1
                        }));

                List<BomCteRow> rows = db.From<BomCteRow>(ctes["sub", "x"])
                    .Select<BomCteRow, BomCteRow>(r => new BomCteRow { Id = r.Id, Level = r.Level })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList();

                Assert.Equal("4,7", string.Join(",", rows.Select(r => r.Id)));
                Assert.Equal("1,2", string.Join(",", rows.Select(r => r.Level)));
            });
        }

        /// <summary>
        /// <b>普通 CTE（非递归）真跑</b>：CTE 过滤出大额订单，外层按 CTE 再查。
        /// <para>五库都应支持；Oracle 的形态不同（同样能跑，但渲染路径见 DmlStatementWith 覆盖）。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 普通CTE_单定义_五库真跑(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                CteSet<OrderCteRow> ctes = db.Ctes<OrderCteRow>("big");

                ctes["big"].Body = db.From<ShopOrder>("o")
                    .Where<ShopOrder>(o => o.Amount > 150m)
                    .Select<ShopOrder, OrderCteRow>(o => new OrderCteRow
                    {
                        Id = o.Id,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                List<decimal> amounts = db.From<OrderCteRow>(ctes["big", "b"])
                    .Select<OrderCteRow, OrderCteRow>(x => new OrderCteRow
                    {
                        Id = x.Id,
                        Amount = x.Amount,
                        Status = x.Status
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList()
                    .Select(x => x.Amount)
                    .ToList();

                // 金额 100/200/300/400/50/25 ⇒ > 150 的是 200/300/400。
                Assert.Equal("200,300,400", string.Join(",", amounts.Select(a => a.ToString("0.##", CultureInfo.InvariantCulture))));
            });
        }

        /// <summary>
        /// <b>一个 CTE、多个体 UNION ALL</b> 真跑：大额（≥300）∪ 小额（&lt;60）。
        /// <para>
        /// 这条验证「多体按书写顺序堆叠」不只是文本形态 —— 真的两段都查出来了、且不重复不丢。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 普通CTE_多体UnionAll_五库真跑(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                CteSet<OrderCteRow> ctes = db.Ctes<OrderCteRow>("mixed");

                ctes["mixed"].Body = db.From<ShopOrder>("o")
                    .Where<ShopOrder>(o => o.Amount >= 300m)
                    .Select<ShopOrder, OrderCteRow>(o => new OrderCteRow
                    {
                        Id = o.Id,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                ctes["mixed"].UnionAll(
                    db.From<ShopOrder>("o2")
                        .Where<ShopOrder>(o => o.Amount < 60m)
                        .Select<ShopOrder, OrderCteRow>(o => new OrderCteRow
                        {
                            Id = o.Id,
                            Amount = o.Amount,
                            Status = o.Status
                        }));

                List<decimal> amounts = db.From<OrderCteRow>(ctes["mixed", "m"])
                    .Select<OrderCteRow, OrderCteRow>(x => new OrderCteRow
                    {
                        Id = x.Id,
                        Amount = x.Amount,
                        Status = x.Status
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList()
                    .Select(x => x.Amount)
                    .ToList();

                // ≥300：300(订单3)、400(订单4)；<60：50(订单5)、25(订单6)。
                Assert.Equal("300,400,50,25", string.Join(",", amounts.Select(a => a.ToString("0.##", CultureInfo.InvariantCulture))));
            });
        }
    }
}
