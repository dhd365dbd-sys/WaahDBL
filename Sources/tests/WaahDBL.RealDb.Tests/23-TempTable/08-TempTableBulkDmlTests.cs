using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>批量 DML 的 L3 通道（临时表 staging）作用在临时表上</b>。
    /// <para>
    /// <b>为什么单独验</b>：<c>Update(…).Values(批量)</c> 有两条完全不同的执行路径 ——
    /// L2「分块多行 VALUES」走常规渲染（表位信息一路带着），
    /// L3「建 staging 临时表 → 灌数 → 单条 UPDATE … FROM staging」走
    /// <c>DmlBulkExecutor</c>，那条路径**只拿到实体元数据**。
    /// 表位一旦在那里丢掉，写目标就会退化成实体表 —— 用户以为在改临时表，
    /// 实际改的是<b>生产表</b>。这是所有可能出错的方向里最严重的一个。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableBulkDmlTests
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

        private static List<ShopOrder> Rows(params int[] ids)
        {
            List<ShopOrder> rows = new List<ShopOrder>();
            for (int i = 0; i < ids.Length; i++)
            {
                rows.Add(new ShopOrder
                {
                    Id = ids[i],
                    CustomerId = 1,
                    OrderNo = "BD-" + ids[i],
                    Amount = ids[i] * 10m,
                    Status = "NEW"
                });
            }

            return rows;
        }

        /// <summary>
        /// <b>批量 UPDATE 到临时表（强制 L3 通道）</b>。
        /// <para>
        /// 断言三件事：① 临时表里的行被改了；② 返回行数正确；③
        /// <b>实体表一行都没动</b> —— 第三条是重点，缺了它，「改错表」这个 bug 照样全绿。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量UPDATE_临时表为写目标(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("bd_upd").Create())
                {
                    db.InsertInto<ShopOrder>(hot).Values(Rows(1, 2, 3)).Execute();

                    List<ShopOrder> updates = new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "BD-1", Amount = 111m, Status = "CHG" },
                        new ShopOrder { Id = 2, CustomerId = 1, OrderNo = "BD-2", Amount = 222m, Status = "CHG" }
                    };

                    // 批量更新的写法：先 .Set(列) 声明「要更新哪些列」（值从实体逐行取），再 .Values(实体集合)。
                    Func<UpdateBuilder<ShopOrder>> builder = delegate
                    {
                        return db.Update<ShopOrder>(hot).Set(o => o.Status).Set(o => o.Amount);
                    };

                    if (!(db.Dialect is IUpdateDeleteBulkDialect))
                    {
                        // SQLite：没有 L3 通道 ⇒ 强制走它必须明确拒绝，而不是悄悄降级。
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { builder().Values(updates).BulkStrategy(DmlBulkStrategy.ForceTempTable).Execute(); });
                        return;
                    }

                    int affected = builder().Values(updates).BulkStrategy(DmlBulkStrategy.ForceTempTable).Execute();
                    Assert.Equal(2, affected);

                    // ★ 逐行验值：只验「有几行是 CHG」抓不到「两行的值被互换/写错列」。
                    //   第三行（Id=3）没在批量里，必须原样。
                    var changed = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id, o.Amount, o.Status })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList();

                    Assert.Equal("1,2,3", string.Join(",", changed.Select(r => r.Id)));
                    Assert.Equal(new[] { 111m, 222m, 30m }, changed.Select(r => r.Amount).ToArray());
                    Assert.Equal("CHG,CHG,NEW", string.Join(",", changed.Select(r => r.Status)));

                    // ★ 没在批量里的第三行必须原样（NEW / 30）。
                    ShopOrder third = db.From<ShopOrder>(hot).Where(o => o.Id == 3).First();
                    Assert.Equal("NEW", third.Status);
                    Assert.Equal(30m, third.Amount);

                    // ★ 实体表必须原封不动（种子里的 status 只有 PAID/NEW）。
                    Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.Status == "CHG").Count());
                    Assert.Equal(6L, db.From<ShopOrder>().Count());
                }
            });
        }

        /// <summary>
        /// <b>批量 DELETE 到临时表（强制 L3 通道）</b>：同样要验「没删到实体表」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量DELETE_临时表为写目标(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("bd_del").Create())
                {
                    db.InsertInto<ShopOrder>(hot).Values(Rows(1, 2, 3)).Execute();

                    List<ShopOrder> doomed = new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "BD-1", Amount = 10m, Status = "NEW" },
                        new ShopOrder { Id = 3, CustomerId = 1, OrderNo = "BD-3", Amount = 30m, Status = "NEW" }
                    };

                    DeleteBuilder<ShopOrder> delete = db.Delete<ShopOrder>(hot);
                    if (!(db.Dialect is IUpdateDeleteBulkDialect))
                    {
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { delete.Values(doomed).BulkStrategy(DmlBulkStrategy.ForceTempTable).Execute(); });
                        return;
                    }

                    int affected = delete.Values(doomed).BulkStrategy(DmlBulkStrategy.ForceTempTable).Execute();
                    Assert.Equal(2, affected);

                    // ★ 钉住「剩下的是哪一行」+ 值没被改坏。
                    ShopOrder survivor = db.From<ShopOrder>(hot).First();
                    Assert.Equal(2, survivor.Id);
                    Assert.Equal("BD-2", survivor.OrderNo);
                    Assert.Equal(20m, survivor.Amount);
                    Assert.Equal(1L, db.From<ShopOrder>(hot).Count());

                    // ★ 实体表必须还是 6 行（id=1、id=3 在种子里都存在，删错了立刻能看出来）。
                    Assert.Equal(6L, db.From<ShopOrder>().Count());
                }
            });
        }

        /// <summary>
        /// <b>异步批量灌数</b>（<c>ExecuteBulkAsync</c>）到临时表。
        /// <para>
        /// 同步版已覆盖；异步版走的是同一段核心逻辑但换了执行器 —— 之前 G4 就踩过
        /// 「假异步（<c>Task.FromResult</c>）」的坑，所以这条不是重复测试。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async System.Threading.Tasks.Task 批量灌数_异步(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("bd_async").Create())
            {
                List<ShopOrder> rows = new List<ShopOrder>();
                for (int i = 1; i <= 300; i++)
                {
                    rows.Add(new ShopOrder
                    {
                        Id = i,
                        CustomerId = 1,
                        OrderNo = "BA-" + i.ToString("D4"),
                        Amount = i,
                        Status = "NEW"
                    });
                }

                BulkResult result = await db.InsertInto<ShopOrder>(hot)
                    .Values(rows)
                    .ExecuteBulkAsync(new BulkConfig { Strategy = BulkStrategy.Auto });

                Assert.True(result.AffectedRows > 0);
                Assert.Equal(300L, db.From<ShopOrder>(hot).Count());
                Assert.Equal(1, (int)db.From<ShopOrder>(hot).Min(o => o.Id));
                Assert.Equal(300, (int)db.From<ShopOrder>(hot).Max(o => o.Id));
            }
        }
    }
}
