using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.UpdateDeleteBulkL3
{
    /// <summary>
    /// <b>批量 Update/Delete 的 L3（临时表 + 单次 JOIN/MERGE）真库冒烟测试（V75）</b>。
    /// <para>
    /// 收敛验证内部自适应通道的「海量」那一档：行数达到 <see cref="UpdateBuilder{T}.BulkThreshold"/>
    /// （这里用小阈值 2 强行触发，不必真的灌 10w 行）时，框架从 L2 分块合并 SQL 切换为
    /// L3 临时表 + 单次 JOIN/MERGE。断言只验证<b>结果正确性</b>（命中行数、值落位、不误伤），
    /// 不窥探「走了哪条通道」——通道是内部实现细节，对外只承诺「结果对」。
    /// </para>
    /// <para>
    /// 核心命题：
    /// ① 海量阈值切换后，批量 Update/Delete 结果与 L2 一致（值落位、只命中传入行）；
    /// ② L3 在无活动事务时整批原子（自开事务，要么全成、要么全滚）；
    /// ③ Oracle（隐式提交 DDL 方言）在<b>有活动事务</b>时回退 L2 —— 但结果仍正确。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BasicTests
    {
        /// <summary>插入 N 行，返回带主键的实体（id 由数据库回填）。</summary>
        private static List<Scratch> SeedRows(WaahDBLContext db, int count, decimal baseQty)
        {
            List<Scratch> seeded = new List<Scratch>(count);
            for (int i = 0; i < count; i++)
            {
                seeded.Add(new Scratch
                {
                    Name = "l3" + i,
                    Qty = baseQty + i,
                    Flag = i % 2 == 0,
                    Created = new DateTime(2026, 1, 2, 3, 4, 5)
                });
            }

            db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(seeded)
                .Execute();

            // 反查回填主键，保证后续按主键定位用的 id 正确。
            return seeded
                .Select(r => DmlRoundTrip.FindByName(db, r.Name))
                .Where(r => r != null)
                .ToList();
        }

        /// <summary>该引擎的方言是否实现 L3 钩子（SQLite 不实现，恒走 L2）。</summary>
        private static bool SupportsL3(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                return db.Dialect is IUpdateDeleteBulkDialect;
            }
        }

        /// <summary>
        /// 海量阈值触发 L3 的批量 Update：小阈值 + 5 行，值取各自行对象，全部命中且不误伤。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 海量阈值_批量更新_值落位且不误伤(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 6, 10m);

                    // 更新前 5 行，第 6 行（l3 5）作为非目标行保持不变。
                    List<Scratch> target = rows.Take(5).ToList();
                    for (int i = 0; i < target.Count; i++)
                    {
                        target[i].Qty = 1000m + i;
                    }

                    int updated = db.Update<Scratch>()
                        .Set(x => x.Qty)
                        .BulkThreshold(2)   // 5 行 ≥ 阈值，触发 L3（SQLite 无 L3 则回退 L2，结果一致）。
                        .Values(target)
                        .Execute();

                    Assert.Equal(5, updated);

                    for (int i = 0; i < 5; i++)
                    {
                        Assert.Equal(1000m + i, DmlRoundTrip.FindByName(db, "l3" + i).Qty);
                    }

                    // 第 6 行原值不变。
                    Assert.Equal(15m, DmlRoundTrip.FindByName(db, "l35").Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 海量阈值触发 L3 的批量 Delete：小阈值 + 5 行，只删传入行，非目标行保留。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 海量阈值_批量删除_只删传入行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 6, 10m);

                    List<Scratch> target = rows.Take(5).ToList();

                    int deleted = db.Delete<Scratch>()
                        .BulkThreshold(2)   // 5 行 ≥ 阈值，触发 L3。
                        .Values(target)
                        .Execute();

                    Assert.Equal(5, deleted);

                    for (int i = 0; i < 5; i++)
                    {
                        Assert.Null(DmlRoundTrip.FindByName(db, "l3" + i));
                    }

                    // 第 6 行仍在。
                    Assert.NotNull(DmlRoundTrip.FindByName(db, "l35"));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// L3 无活动事务时的整批原子性：批量更新后再回滚（用活动事务包住），数据全部还原。
        /// <para>
        /// 本用例验证的是「L3 参与外层事务」——调用方开事务，L3 的「建表 → 灌数 → JOIN/MERGE → 删表」
        /// 全程挂在该事务上，回滚后临时表操作与落目标一并撤销。
        /// </para>
        /// <para>
        /// ★ Oracle 例外：其建临时表 DDL 隐式提交，框架在「有活动事务」时<b>自动回退 L2</b>
        /// （这是设计契约，见 <see cref="IUpdateDeleteBulkDialect.StagingDdlImplicitCommit"/>）。
        /// 回退后仍走「分块合并 SQL」，回滚语义一致 —— 本用例对两种通道都应通过。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 海量阈值_活动事务内_回滚全部还原(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 6, 10m);

                    List<Scratch> target = rows.Take(5).ToList();
                    for (int i = 0; i < target.Count; i++)
                    {
                        target[i].Qty = 2000m + i;
                    }

                    using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        int updated = db.Update<Scratch>()
                            .Set(x => x.Qty)
                            .BulkThreshold(2)
                            .Values(target)
                            .Execute();

                        Assert.Equal(5, updated);
                        tx.Rollback();
                    }

                    // 回滚后全部还原到种子值。
                    for (int i = 0; i < 6; i++)
                    {
                        Assert.Equal(10m + i, DmlRoundTrip.FindByName(db, "l3" + i).Qty);
                    }
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// ForceTempTable 恒走 L3：方言不支持（SQLite）时抛错，不静默回退。
        /// <para>
        /// 这是「通道选择契约」的唯一一处可观察行为：显式强制 L3 时，无 L3 能力的方言必须
        /// 报错而非悄悄退回 L2。四家支持 L3 的库应正常返回结果。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ForceTempTable_支持L3的库_正常落地(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 3, 10m);
                    rows[0].Qty = 777m;
                    rows[1].Qty = 888m;
                    rows[2].Qty = 999m;

                    if (SupportsL3(engine))
                    {
                        int updated = db.Update<Scratch>()
                            .Set(x => x.Qty)
                            .BulkStrategy(DmlBulkStrategy.ForceTempTable)
                            .Values(rows)
                            .Execute();

                        Assert.Equal(3, updated);
                        Assert.Equal(777m, DmlRoundTrip.FindByName(db, "l30").Qty);
                        Assert.Equal(888m, DmlRoundTrip.FindByName(db, "l31").Qty);
                        Assert.Equal(999m, DmlRoundTrip.FindByName(db, "l32").Qty);
                    }
                    else
                    {
                        // SQLite 无 L3 通道：ForceTempTable 必须抛 NotSupportedException，而非静默回退。
                        Assert.Throws<NotSupportedException>(delegate
                        {
                            db.Update<Scratch>()
                                .Set(x => x.Qty)
                                .BulkStrategy(DmlBulkStrategy.ForceTempTable)
                                .Values(rows)
                                .Execute();
                        });
                    }
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
