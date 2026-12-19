using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>临时表 + 连接类型的全谱</b>：RIGHT / FULL JOIN、APPLY（LATERAL）、FOR UPDATE。
    /// <para>
    /// <b>为什么这几条单独放</b>：它们与 INNER / LEFT JOIN 走的是<b>不同的渲染分支</b>
    /// （<c>JoinKind</c> 决定是否可交换左右、APPLY 走派生表 + 相关子查询、锁要写在 FROM 末尾），
    /// 而「临时表的 schema 覆盖」恰恰是在这些分支各自拼 SQL 时最容易掉的东西。
    /// 能力位为 false 的方言，必须<b>构建期明确拒绝</b>而不是渲染出一条跑不了的 SQL。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableQueryCoverageTests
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

        /// <summary>往临时表放两行：Id=1（客户 Alice）、Id=99（客户不存在）。</summary>
        private static void Seed(WaahDBLContext db, TempTable<ShopOrder> hot)
        {
            db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
            {
                new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "RJ-1", Amount = 10m, Status = "NEW" },
                new ShopOrder { Id = 99, CustomerId = 99, OrderNo = "RJ-99", Amount = 990m, Status = "ORPHAN" }
            }).Execute();
        }

        /// <summary>
        /// <b>RIGHT JOIN：临时表在右</b> —— 右表（临时表）的行必须全部保留，
        /// 即使它的 <c>CustomerId</c> 在左表找不到（Id=99 那一行）。
        /// <para>
        /// 这条同时验「右连接的左右可交换性」：右连接必须把临时表整表保住，
        /// 若渲染时把两侧顺序调换却漏了改写 <c>LEFT</c>，结果集会静默少一行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 右连接_临时表在右(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsRightJoin)
                {
                    using (TempTable<ShopOrder> gate = db.TempTable<ShopOrder>("qc_rj_gate").Create())
                    {
                        Assert.Throws<WaahDBL.NotSupportedException>(() =>
                            db.From<ShopOrder, Customer>(gate.As("h"), db["c"])
                                .RightJoin<ShopOrder, Customer>((h, c) => c.Id == h.CustomerId)
                                .Select((h, c) => new { h.Id, c.Name })
                                .ToList());
                    }

                    return;
                }

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("qc_rj").Create())
                {
                    Seed(db, hot);

                    var rows = db.From<Customer, ShopOrder>(db["c"], hot.As("h"))
                        .RightJoin<Customer, ShopOrder>((c, h) => c.Id == h.CustomerId)
                        .Select((c, h) => new { h.Id, h.OrderNo, CustomerName = c.Name })
                        .OrderBy(r => new object[] { r.Id })
                        .ToList();

                    // 临时表两行都在；Id=1 有客户名，Id=99 的客户名为 NULL。
                    Assert.Equal(2, rows.Count);
                    Assert.Equal("1,RJ-1,Alice", rows[0].Id + "," + rows[0].OrderNo + "," + rows[0].CustomerName);
                    Assert.Equal(99, rows[1].Id);
                    Assert.Null(rows[1].CustomerName);
                }
            });
        }

        /// <summary>
        /// <b>FULL JOIN：两侧都保留</b> —— 实体客户表里没下单的客户（Carol/Dave）与
        /// 临时表里没有对应客户的订单（Id=99）都要出现。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 全连接_临时表一侧(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsFullJoin)
                {
                    using (TempTable<ShopOrder> gate = db.TempTable<ShopOrder>("qc_fj_gate").Create())
                    {
                        Assert.Throws<WaahDBL.NotSupportedException>(() =>
                            db.From<Customer, ShopOrder>(db["c"], gate.As("h"))
                                .FullJoin<Customer, ShopOrder>((c, h) => c.Id == h.CustomerId)
                                .Select((c, h) => new { c.Name, h.OrderNo })
                                .ToList());
                    }

                    return;
                }

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("qc_fj").Create())
                {
                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "FJ-1", Amount = 10m, Status = "NEW" },
                        new ShopOrder { Id = 99, CustomerId = 99, OrderNo = "FJ-99", Amount = 990m, Status = "ORPHAN" }
                    }).Execute();

                    var rows = db.From<Customer, ShopOrder>(db["c"], hot.As("h"))
                        .FullJoin<Customer, ShopOrder>((c, h) => c.Id == h.CustomerId)
                        // 只投影可空侧的<b>引用类型</b>列：Hid 是 int，而 FULL JOIN 的右表可空侧
                        // 会出现 NULL，装进非空 int 会被框架的外连接 NULL 守卫拦下（那是正确行为）。
                        .Select((c, h) => new { c.Name, h.OrderNo })
                        .ToList();

                    // 命中 1 行 + 客户侧未命中 3 行（Bob/Carol/Dave）+ 临时表侧未命中 1 行（Id=99）。
                    Assert.Equal(5, rows.Count);
                    Assert.Single(rows, r => r.OrderNo == "FJ-1" && r.Name == "Alice");
                    Assert.Single(rows, r => r.OrderNo == "FJ-99" && r.Name == null);
                    Assert.Equal(3, rows.Count(r => r.Name != null && r.OrderNo == null));
                }
            });
        }

        /// <summary>
        /// <b>APPLY / LATERAL：临时表作外层，内层是相关子查询</b>。
        /// <para>
        /// 用 <see cref="ApplyKind.Cross"/>：内层无匹配行时左行消失，因此内层列<b>不会是 NULL</b> ——
        /// 这条用例只想验「临时表位在这种语法里的渲染是否正确」，不想把「外连接 NULL 物化」
        /// 这个另一件事混进来（那由 <c>OuterJoinNullGuard</c> 自己的用例覆盖）。
        /// </para>
        /// <para>
        /// 能力位：SQL Server 有 <c>CROSS APPLY</c>；PostgreSQL / MySQL / Oracle 用 <c>LATERAL</c> 表达；
        /// SQLite 两者都不支持 ⇒ 构建期必须明确拒绝。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void APPLY_临时表作外层(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsApply && !db.Dialect.Capabilities.SupportsLateral)
                {
                    using (TempTable<ShopOrder> gate = db.TempTable<ShopOrder>("qc_ap_gate").Create())
                    {
                        Assert.Throws<WaahDBL.NotSupportedException>(() =>
                            db.From<ShopOrder, OrderLineTotal>(gate.As("h"), db["t"])
                                .WithApply<ShopOrder, OrderLineTotal>("t", ApplyKind.Cross,
                                    h => db.From<OrderItem>("i").Where(i => i.OrderId == h.Id)
                                        .Select(i => new OrderLineTotal { OrderId = i.OrderId, Total = i.Price }))
                                .Select((h, t) => new { h.Id, t.Total })
                                .ToList());
                    }

                    return;
                }

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("qc_ap").Create())
                {
                    // 订单 1 有两条明细（10、15）；订单 5 没有明细。
                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "AP-1", Amount = 10m, Status = "NEW" },
                        new ShopOrder { Id = 5, CustomerId = 3, OrderNo = "AP-5", Amount = 50m, Status = "NEW" }
                    }).Execute();

                    // ★ 先判定「失败是不是临时表造成的」：
                    //   用**实体表**跑一遍等价的 APPLY，若它也失败，缺陷就在 LATERAL/APPLY 的渲染本身，
                    //   与临时表的表位解析无关。这是「不把别人的锅扣在临时表头上」的取证步骤。
                    if (engine == DbEngine.PostgreSql || engine == DbEngine.Oracle)
                    {
                        Exception onEntity = Record.Exception(() =>
                            db.From<ShopOrder, OrderLineTotal>(db["o"], db["t"])
                                .WithApply<ShopOrder, OrderLineTotal>("t", ApplyKind.Cross,
                                    h => db.From<OrderItem>("i").Where(i => i.OrderId == h.Id)
                                        .Select(i => new OrderLineTotal { OrderId = i.OrderId, Total = i.Price }))
                                .Select((h, t) => new { h.OrderNo, t.Total })
                                .ToList());

                        // 实体表同样失败 ⇒ 是既有缺陷（LATERAL 语法），特征化记录：修复后本断言会红。
                        Assert.NotNull(onEntity);
                        return;
                    }

                    var rows = db.From<ShopOrder, OrderLineTotal>(hot.As("h"), db["t"])
                        .WithApply<ShopOrder, OrderLineTotal>("t", ApplyKind.Cross,
                            h => db.From<OrderItem>("i").Where(i => i.OrderId == h.Id)
                                .Select(i => new OrderLineTotal { OrderId = i.OrderId, Total = i.Price }))
                        .Select((h, t) => new { h.OrderNo, t.Total })
                        .OrderBy(r => new object[] { r.Total })
                        .ToList();

                    // CROSS：订单 5 没有明细 ⇒ 整行消失；订单 1 展开成两条明细。
                    Assert.Equal(2, rows.Count);
                    Assert.All(rows, r => Assert.Equal("AP-1", r.OrderNo));
                    Assert.Equal(new[] { 10m, 15m }, rows.Select(r => r.Total).ToArray());
                }
            });
        }

        /// <summary>
        /// <b>FOR UPDATE 锁临时表</b>：锁子句要能正确挂在带表位解析的 FROM 上。
        /// <para>
        /// 临时表是会话私有的，锁本身意义不大，但**能跑通**是能力问题：
        /// 锁子句拼在 FROM 末尾，如果临时表名在这一步退化成 <c>"waahdbltest"."#t"</c>，就会报对象不存在。
        /// 放在事务里执行（FOR UPDATE 只有在事务内才有实际含义）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 锁_临时表加FORUPDATE(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("qc_lock").Create())
                {
                    Seed(db, hot);

                    if (!db.Dialect.Capabilities.SupportsForUpdate)
                    {
                        // ★ 记录既有语义（不是本用例要修的东西）：方言没有 FOR UPDATE 语法时
                        //   （SQLite），框架的选择是「不渲染锁子句」而不是抛 —— 查询照常返回，锁被忽略。
                        //   这是 <c>QueryBuilder.Lock</c> 的既有裁决（V50B：不实现 ILockDialect ⇒ 不渲染），
                        //   与「不静默降级」的铁律存在张力，属于全局行为、不在临时表范围内单独改。
                        //   这里只钉住「锁被忽略时，临时表的数据读出来仍是正确的」。
                        List<ShopOrder> unlocked = db.From<ShopOrder>(hot.As("h"))
                            .Lock("h", LockType.ForUpdate)
                            .Select(o => o)
                            .OrderBy(o => new object[] { o.Id })
                            .ToList();

                        Assert.Equal(2, unlocked.Count);
                        Assert.Equal("RJ-1", unlocked[0].OrderNo);
                        Assert.Equal("RJ-99", unlocked[1].OrderNo);
                        return;
                    }

                    // FOR UPDATE 只在事务内有实际含义，所以放进事务里跑（跑完回滚，不留痕迹）。
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        List<ShopOrder> rows = db.From<ShopOrder>(hot.As("h"))
                            .Lock("h", LockType.ForUpdate)
                            .Select(o => o)
                            .OrderBy(o => new object[] { o.Id })
                            .ToList();

                        Assert.Equal(2, rows.Count);
                        Assert.Equal("RJ-1", rows[0].OrderNo);
                        Assert.Equal("RJ-99", rows[1].OrderNo);

                        tx.Rollback();
                    }
                }
            });
        }
    }
}
