using System;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b>批内重复冲突键</b>的三种处置在五家真库上的结果矩阵（D137）。
    /// <para>
    /// 每条用例都在回答同一个问题：<b>同一份代码、同一批数据，五家结果一样吗？</b>
    /// 这是「行为一致」唯一可验证的定义 —— 在此之前的事实是：默认 Upsert 三家报错、
    /// 两家静默取最后，而且<b>改 BatchSize 会改变结局</b>（见 <c>DuplicateKeyInspector</c> 的注释）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DuplicateKeyBehaviorTests
    {
        private static UpsertScratch Row(string lotNo, int seq, decimal qty, string remark)
        {
            return new UpsertScratch { LotNo = lotNo, Seq = seq, Qty = qty, Remark = remark };
        }

        private static UpsertScratch[] TwoSameKey()
        {
            return new UpsertScratch[]
            {
                Row("LOT-DUP", 1, 11m, "first"),
                Row("LOT-DUP", 1, 22m, "second")
            };
        }

        private static long CountOfKey(WaahDBLContext db, string lotNo)
        {
            return db.From<UpsertScratch>().Where(x => x.LotNo == lotNo).Count();
        }

        private static string RemarkOfKey(WaahDBLContext db, string lotNo)
        {
            return db.From<UpsertScratch>().Where(x => x.LotNo == lotNo).Select(x => x.Remark).First();
        }

        // ═══════════ 默认：构建期抛（五家一致）═══════════

        /// <summary>
        /// <b>默认策略 = 构建期抛，且五家完全一致</b>：不发任何 SQL、一行都不落库、异常里点名键值与两条记录的下标。
        /// <para>
        /// 与「方言原生」相比，这条把「3 家报错 / 2 家静默丢一条」变成了「5 家都报错」——
        /// 这是唯一能让用户在任何库上都得到同一答案的默认值。
        /// </para>
        /// <para>
        /// 断言「0 行落库」尤其重要：分块执行没有自动事务，若拦在渲染后，前面的块可能已提交。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 默认_重复键构建期抛_五家一致且零落库(DbEngine engine)
        {
            WithFresh(engine, delegate(WaahDBLContext db)
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<UpsertScratch>().Values(TwoSameKey()).Execute();
                });

                Assert.Contains("重复的冲突键", ex.Message);
                Assert.Contains("LOT-DUP", ex.Message);
                Assert.Contains("KeepLast", ex.Message);
                Assert.Equal(0L, CountOfKey(db, "LOT-DUP"));
            });
        }

        /// <summary>
        /// <b>抛的时机在构建期，与 <c>BatchSize</c> 无关</b>：两种批次大小都必须抛、且都不落库。
        /// <para>
        /// 这正是原方案（方言原生）做不到的：改 <c>BatchSize</c> 会让「报错」变成「静默取最后一条」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 默认_重复键_BatchSize不影响结论(DbEngine engine)
        {
            WithFresh(engine, delegate(WaahDBLContext db)
            {
                int[] batchSizes = new int[] { 1, 1000 };

                for (int i = 0; i < batchSizes.Length; i++)
                {
                    int size = batchSizes[i];
                    Assert.Throws<InvalidOperationException>(delegate
                    {
                        db.Upsert<UpsertScratch>().Values(TwoSameKey())
                            .Config(c => c.BatchSize = size)
                            .Execute();
                    });

                    Assert.Equal(0L, CountOfKey(db, "LOT-DUP"));
                }
            });
        }

        // ═══════════ KeepLast：五家都取最后一条（与 BatchSize 无关）═══════════

        /// <summary>
        /// <b><c>KeepLast</c>：五家都保留最后一条，且结果与 <c>BatchSize</c> 无关</b>。
        /// <para>
        /// 语义 = 「按顺序逐条执行」的结果（后到覆盖先到）。MySQL / SQLite 原生就是这个行为；
        /// SS / Oracle / PG 原本会报错，现在被库内前置去重抹平。
        /// </para>
        /// <para>
        /// 同时断言 <c>SkippedDuplicateRows = 1</c>：去重是静默丢行，必须让调用方看得见丢了几条。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void KeepLast_五家都取最后一条_与BatchSize无关(DbEngine engine)
        {
            WithFresh(engine, delegate(WaahDBLContext db)
            {
                int[] batchSizes = new int[] { 1, 1000 };

                for (int i = 0; i < batchSizes.Length; i++)
                {
                    int size = batchSizes[i];

                    // 每轮先清表，保证两轮互不影响。
                    db.Ado.ExecuteSql("DELETE FROM " + RealDbUpsertScratch.Rel(engine));

                    UpsertResult result = db.Upsert<UpsertScratch>().Values(TwoSameKey())
                        .Config(c =>
                        {
                            c.BatchSize = size;
                            c.DuplicateKeys = DuplicateKeyBehavior.KeepLast;
                        })
                        .Execute();

                    Assert.Equal(1L, CountOfKey(db, "LOT-DUP"));
                    Assert.Equal("second", RemarkOfKey(db, "LOT-DUP"));
                    Assert.Equal(22m, db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-DUP").Select(x => x.Qty).First());
                    Assert.Equal(1, result.SkippedDuplicateRows);
                }
            });
        }

        /// <summary>
        /// <b><c>KeepFirst</c>：五家都保留第一条</b> —— 语义 = 「逐条插入，已存在就跳过」，
        /// 与 <c>.DoNothing()</c> 的顺序语义天然一致。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void KeepFirst_五家都取第一条_与BatchSize无关(DbEngine engine)
        {
            WithFresh(engine, delegate(WaahDBLContext db)
            {
                int[] batchSizes = new int[] { 1, 1000 };

                for (int i = 0; i < batchSizes.Length; i++)
                {
                    int size = batchSizes[i];
                    db.Ado.ExecuteSql("DELETE FROM " + RealDbUpsertScratch.Rel(engine));

                    UpsertResult result = db.Upsert<UpsertScratch>().Values(TwoSameKey())
                        .Config(c =>
                        {
                            c.BatchSize = size;
                            c.DuplicateKeys = DuplicateKeyBehavior.KeepFirst;
                        })
                        .Execute();

                    Assert.Equal(1L, CountOfKey(db, "LOT-DUP"));
                    Assert.Equal("first", RemarkOfKey(db, "LOT-DUP"));
                    Assert.Equal(11m, db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-DUP").Select(x => x.Qty).First());
                    Assert.Equal(1, result.SkippedDuplicateRows);
                }
            });
        }

        // ═══════════ DoNothing 下的三种策略 ═══════════

        /// <summary>
        /// <c>.DoNothing()</c> + 批内重复键：默认抛；选 <c>KeepFirst</c> 则五家都「先到先得」。
        /// <para>
        /// 这是 DoNothing 最自然的组合 —— 原来 SS / Oracle 会抛主键冲突、其余三家取第一条，
        /// 现在两条路都一致了。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void DoNothing_批内重复键_默认抛_KeepFirst五家先到先得(DbEngine engine)
        {
            WithFresh(engine, delegate(WaahDBLContext db)
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<UpsertScratch>().Values(TwoSameKey()).DoNothing().Execute();
                });

                UpsertResult result = db.Upsert<UpsertScratch>().Values(TwoSameKey())
                    .DoNothing()
                    .Config(c => c.DuplicateKeys = DuplicateKeyBehavior.KeepFirst)
                    .Execute();

                Assert.Equal(1L, CountOfKey(db, "LOT-DUP"));
                Assert.Equal("first", RemarkOfKey(db, "LOT-DUP"));
                Assert.Equal(1, result.SkippedDuplicateRows);
            });
        }

        // ═══════════ 与既有场景的兼容：无重复时零影响 ═══════════

        /// <summary>
        /// <b>没有重复键时，三种策略的结果完全相同</b>，且 <c>SkippedDuplicateRows = 0</c>。
        /// <para>
        /// 这条防的是「为了修重复键，把正常路径也改了」：正常的多行 Upsert 必须一个字节都不变。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 无重复时_三种策略结果相同_零丢弃(DbEngine engine)
        {
            WithFresh(engine, delegate(WaahDBLContext db)
            {
                UpsertScratch[] rows = new UpsertScratch[]
                {
                    Row("LOT-N1", 1, 10m, "a"),
                    Row("LOT-N2", 1, 20m, "b"),
                    Row("LOT-N3", 1, 30m, "c")
                };

                DuplicateKeyBehavior[] behaviors = new DuplicateKeyBehavior[]
                {
                    DuplicateKeyBehavior.ThrowException,
                    DuplicateKeyBehavior.KeepLast,
                    DuplicateKeyBehavior.KeepFirst
                };

                for (int i = 0; i < behaviors.Length; i++)
                {
                    DuplicateKeyBehavior behavior = behaviors[i];
                    db.Ado.ExecuteSql("DELETE FROM " + RealDbUpsertScratch.Rel(engine));

                    UpsertResult result = db.Upsert<UpsertScratch>().Values(rows)
                        .Config(c => c.DuplicateKeys = behavior)
                        .Execute();

                    Assert.Equal(3L, db.From<UpsertScratch>().Count());
                    Assert.Equal(0, result.SkippedDuplicateRows);
                }
            });
        }

        private static void WithFresh(DbEngine engine, Action<WaahDBLContext> body)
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
    }
}
