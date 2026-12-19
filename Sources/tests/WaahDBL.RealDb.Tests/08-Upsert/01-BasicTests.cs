using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b>§5.8 UPSERT 冒烟测试</b> —— 在真库上验证「插入或更新」语义。
    /// <para>
    /// 自建 <c>waahdbltest.smoke_upsert</c> 表（复合主键 lot_no + seq），灌 10 万行种子后执行 Upsert，
    /// 验证「已存在键被更新、新键被插入、复合主键正确推断冲突键」。用完删表，绝不碰业务表。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertTests
    {
        /// <summary>
        /// §5.8 核心：灌 10 万行 → 更新 100 个已存在键 + 插入 100 个新键 → 验证行数与值。
        /// <para>
        /// 更新键 = <c>LOT-000001..LOT-000100</c>（seq=1，qty 从 10 改为 99）；
        /// 插入键 = 同 lot_no 但 seq=2（全新行，qty=20）。
        /// 断言：总行数 = 100100；被更新键 qty=99；新键存在且 qty=20。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 核心_更新已存在键并插入新键(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    RealDbUpsertScratch.Seed(engine, db);

                    long seeded = db.From<UpsertScratch>().Count();
                    Assert.Equal(RealDbUpsertScratch.RowCount, seeded);

                    // 100 个已存在键：更新 qty = 99。
                    List<UpsertScratch> updates = new List<UpsertScratch>();
                    for (int i = 1; i <= 100; i++)
                    {
                        updates.Add(new UpsertScratch
                        {
                            LotNo = "LOT-" + i.ToString("D6"),
                            Seq = 1,
                            Qty = 99m,
                            Remark = "updated"
                        });
                    }

                    // 100 个新键：seq=2，全新行。
                    List<UpsertScratch> inserts = new List<UpsertScratch>();
                    for (int i = 1; i <= 100; i++)
                    {
                        inserts.Add(new UpsertScratch
                        {
                            LotNo = "LOT-" + i.ToString("D6"),
                            Seq = 2,
                            Qty = 20m,
                            Remark = "inserted"
                        });
                    }

                    // 一次 Upsert 混合「更新 + 插入」。
                    UpsertResult result = db.Upsert<UpsertScratch>()
                        .Values(updates.Concat(inserts))
                        .Execute();

                    Assert.True(result.AffectedRows > 0, "Upsert 应影响行");

                    // 总行数 = 10 万 + 100 新插入。
                    long total = db.From<UpsertScratch>().Count();
                    Assert.Equal(RealDbUpsertScratch.RowCount + 100, total);

                    // 被更新的键：qty 应为 99。
                    decimal updatedQty = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-000001" && x.Seq == 1)
                        .Select(x => x.Qty)
                        .First();
                    Assert.Equal(99m, updatedQty);

                    // 新插入的键：seq=2 应存在且 qty=20。
                    decimal insertedQty = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-000001" && x.Seq == 2)
                        .Select(x => x.Qty)
                        .First();
                    Assert.Equal(20m, insertedQty);

                    // 未被触碰的键：qty 仍为 10。
                    decimal untouchedQty = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-050000" && x.Seq == 1)
                        .Select(x => x.Qty)
                        .First();
                    Assert.Equal(10m, untouchedQty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// §5.8 显式 On 复合键：显式声明复合冲突键 = 自动推断主键，产生相同语义。
        /// <para>
        /// <c>smoke_upsert</c> 表的唯一约束只有复合主键 (lot_no, seq)，故显式 <c>.On(p =&gt; new { p.LotNo, p.Seq })</c>
        /// 与省略（自动推断主键）等价：同一 (lot_no, seq) 判冲突并更新，不同 seq 判为新行插入。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 显式On复合键_与推断主键等价(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    db.InsertInto<UpsertScratch>()
                        .Columns(x => new { x.LotNo, x.Seq, x.Qty, x.Remark })
                        .Values(new UpsertScratch { LotNo = "LOT-X", Seq = 1, Qty = 10m, Remark = "first" })
                        .Execute();

                    // 显式 On 复合键：同一 (LOT-X, 1) 判冲突 → 更新。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-X", Seq = 1, Qty = 20m, Remark = "updated" })
                        .On(p => new { p.LotNo, p.Seq })
                        .Execute();

                    // 不同 seq：新行 → 插入。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-X", Seq = 2, Qty = 30m, Remark = "inserted" })
                        .On(p => new { p.LotNo, p.Seq })
                        .Execute();

                    // 共 2 行：seq=1 被更新为 20，seq=2 是新增的 30。
                    long count = db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-X").Count();
                    Assert.Equal(2, count);

                    UpsertScratch seq1 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-X" && x.Seq == 1)
                        .Select(x => x)
                        .First();
                    Assert.Equal(20m, seq1.Qty);
                    Assert.Equal("updated", seq1.Remark);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// §5.8 跳过无变化（除 MySQL 外）：新值 = 旧值时不写。
        /// <para>
        /// 先 Upsert 一行（插入），再对同一行用<b>相同值</b> Upsert 且 <c>.OnlyUpdateWhenChanged()</c>，
        /// 验证值未被改写（remark 保持第一次的值，而非第二次的 same-value 标记）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 跳过无变化_相同值不覆盖(DbEngine engine)
        {
            if (engine == DbEngine.MySql)
            {
                return;  // MySQL 无 SQL 层「跳过无变化」，需 Fallback，另测。
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-SKIP", Seq = 1, Qty = 10m, Remark = "original" })
                        .Execute();

                    // 相同值再 Upsert 且跳过无变化：remark 应保持 original。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-SKIP", Seq = 1, Qty = 10m, Remark = "original" })
                        .OnlyUpdateWhenChanged()
                        .Execute();

                    // ★ 用整行投影读回（Select(x => x)）而非单列投影（Select(x => x.Remark)）——
                    //   单列 string 投影存在既有的 Coerce 缺陷（String→Char[]），与本任务无关，先绕开。
                    UpsertScratch afterSame = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-SKIP" && x.Seq == 1)
                        .Select(x => x)
                        .First();
                    Assert.Equal("original", afterSame.Remark);

                    // 不同值再 Upsert 且跳过无变化：qty 变化 → 应更新 remark。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-SKIP", Seq = 1, Qty = 20m, Remark = "changed" })
                        .OnlyUpdateWhenChanged()
                        .Execute();

                    UpsertScratch afterChanged = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-SKIP" && x.Seq == 1)
                        .Select(x => x)
                        .First();
                    Assert.Equal(20m, afterChanged.Qty);
                    Assert.Equal("changed", afterChanged.Remark);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// §5.8 MySQL 跳过无变化降级：<c>.OnlyUpdateWhenChanged()</c> 默认抛，
        /// 配 <c>Fallback</c> 后降级为无条件更新且 <c>WasFallback = true</c>。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySql_跳过无变化_默认抛_Fallback降级()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                RealDbUpsertScratch.EnsureExists(DbEngine.MySql, db);
                try
                {
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-MY", Seq = 1, Qty = 10m, Remark = "r" })
                        .Execute();

                    // 默认：抛 NotSupportedException。
                    Assert.Throws<NotSupportedException>(() =>
                        db.Upsert<UpsertScratch>()
                            .Values(new UpsertScratch { LotNo = "LOT-MY", Seq = 1, Qty = 10m, Remark = "r" })
                            .OnlyUpdateWhenChanged()
                            .Execute());

                    // Fallback：降级为无条件更新，WasFallback = true。
                    UpsertResult result = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-MY", Seq = 1, Qty = 10m, Remark = "r" })
                        .OnlyUpdateWhenChanged()
                        .Config(c => c.Behavior = UnsupportedUpsertBehavior.Fallback)
                        .Execute();

                    Assert.True(result.WasFallback);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(DbEngine.MySql, db);
                }
            }
        }

        /// <summary>
        /// §5.8 临时表批量路径（仅 SQL Server）：<c>.Config(c =&gt; c.UseTempDB = true)</c> 走
        /// 「建临时表 → SqlBulkCopy 灌入 → 单次 MERGE → 删临时表」四步，结果与常规路径一致。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void SqlServer_临时表批量路径_结果与常规一致()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                RealDbUpsertScratch.EnsureExists(DbEngine.SqlServer, db);
                try
                {
                    // 先常规 Upsert 一行。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-BULK", Seq = 1, Qty = 10m, Remark = "first" })
                        .Execute();

                    // 用临时表批量路径：更新已存在的 (LOT-BULK,1) + 插入新 (LOT-BULK,2)。
                    var batch = new List<UpsertScratch>
                    {
                        new UpsertScratch { LotNo = "LOT-BULK", Seq = 1, Qty = 20m, Remark = "updated" },
                        new UpsertScratch { LotNo = "LOT-BULK", Seq = 2, Qty = 30m, Remark = "inserted" }
                    };

                    UpsertResult result = db.Upsert<UpsertScratch>()
                        .Values(batch)
                        .Config(c => c.UseTempDB = true)
                        .Execute();

                    Assert.True(result.AffectedRows > 0);

                    // 共 2 行：seq=1 更新为 20，seq=2 插入为 30。
                    long count = db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-BULK").Count();
                    Assert.Equal(2, count);

                    UpsertScratch seq1 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-BULK" && x.Seq == 1)
                        .Select(x => x)
                        .First();
                    Assert.Equal(20m, seq1.Qty);
                    Assert.Equal("updated", seq1.Remark);

                    UpsertScratch seq2 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-BULK" && x.Seq == 2)
                        .Select(x => x)
                        .First();
                    Assert.Equal(30m, seq2.Qty);

                    // 临时表应已清理（无残留 #upsert_staging_ 表）。
                    long stagingLeft = db.Ado.SqlScalar<long>(
                        "SELECT COUNT(*) FROM tempdb.sys.tables WHERE name LIKE '#upsert_staging_%'");
                    Assert.Equal(0L, stagingLeft);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(DbEngine.SqlServer, db);
                }
            }
        }

        /// <summary>
        /// <b>临时表路径 + 事务（V73）</b>：UseTempDB 的 SqlBulkCopy 灌数必须挂到外层事务上。
        /// <para>
        /// 未挂事务时 SqlBulkCopy 单参构造走内部独立事务，绕过外层事务 —— 外层 Rollback 撤销不掉
        /// MERGE 结果，破坏原子性。本用例验证：事务内 UseTempDB Upsert 后 Rollback，数据<b>不留痕</b>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void SqlServer_临时表路径_事务回滚_数据不留痕()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                RealDbUpsertScratch.EnsureExists(DbEngine.SqlServer, db);
                try
                {
                    // 先常规插一行，确认基线。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-TX", Seq = 1, Qty = 10m, Remark = "baseline" })
                        .Execute();

                    // 事务内用临时表路径 Upsert，然后回滚。
                    using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        var batch = new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-TX", Seq = 1, Qty = 999m, Remark = "should-rollback" },
                            new UpsertScratch { LotNo = "LOT-TX", Seq = 2, Qty = 30m, Remark = "should-rollback" }
                        };

                        db.Upsert<UpsertScratch>()
                            .Values(batch)
                            .Config(c => c.UseTempDB = true)
                            .Execute();

                        tx.Rollback();
                    }

                    // 回滚后：seq=1 仍为基线值（qty=10，remark=baseline），seq=2 不存在。
                    UpsertScratch seq1 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-TX" && x.Seq == 1)
                        .Select(x => x)
                        .First();
                    Assert.Equal(10m, seq1.Qty);
                    Assert.Equal("baseline", seq1.Remark);

                    long seq2 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-TX" && x.Seq == 2)
                        .Count();
                    Assert.Equal(0, seq2);

                    // 临时表也应随事务回滚/清理（无残留）。
                    long stagingLeft = db.Ado.SqlScalar<long>(
                        "SELECT COUNT(*) FROM tempdb.sys.tables WHERE name LIKE '#upsert_staging_%'");
                    Assert.Equal(0L, stagingLeft);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(DbEngine.SqlServer, db);
                }
            }
        }

        /// <summary>
        /// <b>临时表路径 + 事务提交（V73）</b>：事务内 UseTempDB Upsert 后 Commit，数据<b>正确可见</b>，
        /// 与常规路径语义一致（更新 + 插入）。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void SqlServer_临时表路径_事务提交_数据可见()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                RealDbUpsertScratch.EnsureExists(DbEngine.SqlServer, db);
                try
                {
                    using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        var batch = new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-TXC", Seq = 1, Qty = 20m, Remark = "updated" },
                            new UpsertScratch { LotNo = "LOT-TXC", Seq = 2, Qty = 30m, Remark = "inserted" }
                        };

                        db.Upsert<UpsertScratch>()
                            .Values(batch)
                            .Config(c => c.UseTempDB = true)
                            .Execute();

                        tx.Commit();
                    }

                    long count = db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-TXC").Count();
                    Assert.Equal(2, count);

                    UpsertScratch seq1 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-TXC" && x.Seq == 1)
                        .Select(x => x)
                        .First();
                    Assert.Equal(20m, seq1.Qty);
                    Assert.Equal("updated", seq1.Remark);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(DbEngine.SqlServer, db);
                }
            }
        }
    }
}
