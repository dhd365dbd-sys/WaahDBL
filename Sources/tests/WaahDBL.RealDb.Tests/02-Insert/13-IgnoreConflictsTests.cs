using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <c>InsertBuilder.IgnoreConflicts()</c>（INSERT 侧「冲突即跳过」，D392）的<b>真库往返自证</b>。
    /// <para>
    /// 这一组钉的是「冲突行<b>真的没被改写</b>，新行真的进去了」——
    /// 只断言 SQL 文本或受影响行数都不够：PG/SQLite 的 <c>ON CONFLICT DO NOTHING</c>
    /// 与 MySQL 的 <c>ON DUPLICATE KEY UPDATE 列 = 表.列</c> 是三种形态，
    /// 只有读回值才能证明它们语义一致。数据表用 <c>waahdbltest.smoke_upsert</c>
    /// （复合主键 <c>lot_no + Seq</c>，均为非自增列），每条用例前后重建、结束即删。
    /// </para>
    /// <para>
    /// <b>方言范围</b>：能力位 <c>SupportsKeylessConflictSkip</c> 只对 PG / MySQL / SQLite 为 true；
    /// SQL Server / Oracle 在 <c>IgnoreConflicts()</c> 构建期抛（用例在这两家上就断言这条守卫，
    /// 不碰数据库）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class IgnoreConflictsTests
    {
        /// <summary>
        /// 不支持「无键冲突跳过」的方言（SQL Server / Oracle）：在这里把守卫断言完并返回 true；
        /// 支持的三家返回 false，继续跑真库往返。
        /// </summary>
        private static bool GuardOnlyIfUnsupported(DbEngine engine)
        {
            if (engine != DbEngine.SqlServer && engine != DbEngine.Oracle)
            {
                return false;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.InsertInto<UpsertScratch>().IgnoreConflicts(); });

                Assert.Equal("INSERT.IgnoreConflicts", error.Feature);
                Assert.Contains("Upsert", error.Message);
                Assert.Contains("DoNothing", error.Message);
            }

            return true;
        }

        private static void WithScratch(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.Drop(engine, db);
                RealDbUpsertScratch.EnsureExists(engine, db);

                try
                {
                    body(db);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        private static void SeedOne(WaahDBLContext db)
        {
            db.InsertInto<UpsertScratch>()
                .Values(new UpsertScratch
                {
                    LotNo = "LOT-I00001",
                    Seq = 1,
                    Qty = 10m,
                    Remark = "seed"
                })
                .Execute();
        }

        /// <summary>
        /// 混批：已存在键（想改成 qty=99 / remark=should-not-write）+ 新键（seq=2）。
        /// 断言四件事：① 总行数只 +1；② 冲突行 qty / remark 都是原值；
        /// ③ 新键真的插进去了；④ 受影响行数 —— 非 MySQL = 1（只数真插入的那行）；
        /// MySQL 的驱动按 matched 计数（同值 ODKU 也报影响行），故 = 2（与 Upsert DoNothing 用例同口径）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void IgnoreConflicts_混批_冲突行不改写_新行插入(DbEngine engine)
        {
            if (GuardOnlyIfUnsupported(engine))
            {
                return;
            }

            WithScratch(engine, delegate(WaahDBLContext db)
            {
                SeedOne(db);
                Assert.Equal(1L, db.From<UpsertScratch>().Count());

                int affected = db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        // 已存在键：这些值一个都不该落库。
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 1, Qty = 99m, Remark = "should-not-write" },
                        // 新键：应当插入。
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 2, Qty = 20m, Remark = "inserted" }
                    })
                    .IgnoreConflicts()
                    .Execute();

                Assert.Equal(engine == DbEngine.MySql ? 2 : 1, affected);
                Assert.Equal(2L, db.From<UpsertScratch>().Count());

                UpsertScratch existing = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 1)
                    .First();
                Assert.Equal(10m, existing.Qty);
                Assert.Equal("seed", existing.Remark);

                UpsertScratch inserted = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 2)
                    .First();
                Assert.Equal(20m, inserted.Qty);
                Assert.Equal("inserted", inserted.Remark);
            });
        }

        /// <summary>
        /// 全部命中冲突 ⇒ 一行都不动：非 MySQL 受影响行数 0；MySQL 因同值 UPDATE 按 matched 计数报 1。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void IgnoreConflicts_全部冲突_值不变_受影响行数为零或一(DbEngine engine)
        {
            if (GuardOnlyIfUnsupported(engine))
            {
                return;
            }

            WithScratch(engine, delegate(WaahDBLContext db)
            {
                SeedOne(db);

                int affected = db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch
                    {
                        LotNo = "LOT-I00001",
                        Seq = 1,
                        Qty = 99m,
                        Remark = "nope"
                    })
                    .IgnoreConflicts()
                    .Execute();

                Assert.Equal(engine == DbEngine.MySql ? 1 : 0, affected);
                Assert.Equal(1L, db.From<UpsertScratch>().Count());

                UpsertScratch row = db.From<UpsertScratch>().First();
                Assert.Equal(10m, row.Qty);
                Assert.Equal("seed", row.Remark);
            });
        }

        /// <summary>
        /// <b>分块后每块都带冲突子句</b>：<c>BatchSize(1)</c> 把「1 冲突 + 1 新行」拆成两条单行 INSERT，
        /// 两条都必须带 <c>ON CONFLICT DO NOTHING</c> / 同值 ODKU —— 若只在首块拼子句，
        /// 冲突那块会直接报唯一键冲突（或把冲突行改成新值）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void IgnoreConflicts_分块执行_每块都跳过冲突(DbEngine engine)
        {
            if (GuardOnlyIfUnsupported(engine))
            {
                return;
            }

            WithScratch(engine, delegate(WaahDBLContext db)
            {
                SeedOne(db);

                int affected = db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 1, Qty = 99m, Remark = "should-not-write" },
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 2, Qty = 20m, Remark = "inserted" }
                    })
                    .BatchSize(1)
                    .IgnoreConflicts()
                    .Execute();

                Assert.Equal(engine == DbEngine.MySql ? 2 : 1, affected);
                Assert.Equal(2L, db.From<UpsertScratch>().Count());

                UpsertScratch existing = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 1)
                    .First();
                Assert.Equal(10m, existing.Qty);
                Assert.Equal("seed", existing.Remark);

                UpsertScratch inserted = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 2)
                    .First();
                Assert.Equal(20m, inserted.Qty);
            });
        }

        /// <summary>
        /// <c>INSERT … SELECT</c> + 冲突跳过：用种子行当 SELECT 源，先投影成已存在键（冲突跳过、0 行），
        /// 再投影成新键（插入 1 行）。两条都要在 SELECT 源之后正确挂上冲突子句。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void IgnoreConflicts_InsertSelect_冲突跳过与正常插入(DbEngine engine)
        {
            if (GuardOnlyIfUnsupported(engine))
            {
                return;
            }

            WithScratch(engine, delegate(WaahDBLContext db)
            {
                SeedOne(db);

                int skipped = db.InsertInto<UpsertScratch>()
                    .From(db.From<UpsertScratch>()
                        .Where(x => x.Seq == 1)
                        .Select(x => new UpsertScratch
                        {
                            LotNo = "LOT-I00001",
                            Seq = 1,
                            Qty = 99m,
                            Remark = "should-not-write"
                        }))
                    .IgnoreConflicts()
                    .Execute();

                Assert.Equal(engine == DbEngine.MySql ? 1 : 0, skipped);
                Assert.Equal(1L, db.From<UpsertScratch>().Count());

                int inserted = db.InsertInto<UpsertScratch>()
                    .From(db.From<UpsertScratch>()
                        .Where(x => x.Seq == 1)
                        .Select(x => new UpsertScratch
                        {
                            LotNo = "LOT-I00002",
                            Seq = 1,
                            Qty = 30m,
                            Remark = "from-select"
                        }))
                    .IgnoreConflicts()
                    .Execute();

                Assert.Equal(1, inserted);
                Assert.Equal(2L, db.From<UpsertScratch>().Count());

                UpsertScratch existing = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 1)
                    .First();
                Assert.Equal(10m, existing.Qty);
                Assert.Equal("seed", existing.Remark);

                UpsertScratch fromSelect = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00002" && x.Seq == 1)
                    .First();
                Assert.Equal(30m, fromSelect.Qty);
                Assert.Equal("from-select", fromSelect.Remark);
            });
        }

        /// <summary>
        /// <b>只跳唯一冲突，不吞其他错误</b>：把 NOT NULL 的 <c>lot_no</c> 写 NULL 必须照常报错
        /// （驱动异常），表里不留任何行。SQLite 探针实测 <c>ON CONFLICT DO NOTHING</c> 仍报
        /// <c>NOT NULL constraint failed</c>；MySQL ODKU / PG 同理。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void IgnoreConflicts_NOT_NULL违反仍报错(DbEngine engine)
        {
            if (GuardOnlyIfUnsupported(engine))
            {
                return;
            }

            WithScratch(engine, delegate(WaahDBLContext db)
            {
                Assert.ThrowsAny<System.Data.Common.DbException>(delegate
                {
                    db.InsertInto<UpsertScratch>()
                        .Values(new UpsertScratch
                        {
                            LotNo = null,
                            Seq = 1,
                            Qty = 1m,
                            Remark = "bad"
                        })
                        .IgnoreConflicts()
                        .Execute();
                });

                Assert.Equal(0L, db.From<UpsertScratch>().Count());
            });
        }

        /// <summary>
        /// <b>同步 / 异步对称</b>：同样的「1 冲突 + 1 新行」分别走 <c>Execute</c> 与 <c>ExecuteAsync</c>，
        /// 受影响行数与落库结果必须一致（异步分块路径同样经过渲染器的冲突子句）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void IgnoreConflicts_同步异步对称(DbEngine engine)
        {
            if (GuardOnlyIfUnsupported(engine))
            {
                return;
            }

            WithScratch(engine, delegate(WaahDBLContext db)
            {
                SeedOne(db);

                int syncAffected = db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 1, Qty = 99m, Remark = "sync-bad" },
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 2, Qty = 20m, Remark = "sync-new" }
                    })
                    .IgnoreConflicts()
                    .Execute();

                int asyncAffected = db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 1, Qty = 88m, Remark = "async-bad" },
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 3, Qty = 30m, Remark = "async-new" }
                    })
                    .IgnoreConflicts()
                    .ExecuteAsync()
                    .GetAwaiter()
                    .GetResult();

                Assert.Equal(syncAffected, asyncAffected);
                Assert.Equal(3L, db.From<UpsertScratch>().Count());

                UpsertScratch original = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 1)
                    .First();
                Assert.Equal(10m, original.Qty);
                Assert.Equal("seed", original.Remark);

                UpsertScratch syncRow = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 2)
                    .First();
                Assert.Equal(20m, syncRow.Qty);
                Assert.Equal("sync-new", syncRow.Remark);

                UpsertScratch asyncRow = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 3)
                    .First();
                Assert.Equal(30m, asyncRow.Qty);
                Assert.Equal("async-new", asyncRow.Remark);
            });
        }

        /// <summary>
        /// <b><c>Output</c>（RETURNING）与冲突跳过共存</b>：只有真正插入成功的行才回到结果集 ——
        /// 冲突跳过的行不能出现在 <c>RETURNING</c> 输出里（SQLite 探针已实测）。
        /// 仅 PG / SQLite 支持 <c>RETURNING</c>；MySQL 在 <c>Output()</c> 构建期否决；
        /// SQL Server / Oracle 在 <c>IgnoreConflicts()</c> 构建期否决。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void IgnoreConflicts_Output只返回真正插入的行(DbEngine engine)
        {
            if (GuardOnlyIfUnsupported(engine))
            {
                return;
            }

            if (engine == DbEngine.MySql)
            {
                using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate
                        {
                            db.InsertInto<UpsertScratch>()
                                .Values(new UpsertScratch { LotNo = "LOT-I00001", Seq = 1, Qty = 10m, Remark = "seed" })
                                .IgnoreConflicts()
                                .Output<int>(x => x.Seq);
                        });
                }

                return;
            }

            WithScratch(engine, delegate(WaahDBLContext db)
            {
                SeedOne(db);

                List<int> returned = db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 1, Qty = 99m, Remark = "should-not-write" },
                        new UpsertScratch { LotNo = "LOT-I00001", Seq = 2, Qty = 20m, Remark = "inserted" }
                    })
                    .IgnoreConflicts()
                    .Output<int>(x => x.Seq)
                    .ToList();

                // 只返回真正插入成功的那一行（Seq=2）；冲突行 Seq=1 不出现。
                Assert.Equal(new int[] { 2 }, returned);
                Assert.Equal(2L, db.From<UpsertScratch>().Count());

                UpsertScratch existing = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-I00001" && x.Seq == 1)
                    .First();
                Assert.Equal(10m, existing.Qty);
                Assert.Equal("seed", existing.Remark);
            });
        }
    }
}
