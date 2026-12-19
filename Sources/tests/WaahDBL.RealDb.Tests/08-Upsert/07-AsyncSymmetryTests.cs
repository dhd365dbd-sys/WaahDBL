using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b><c>ExecuteAsync</c> 与 <c>Execute</c> 的语义对称性</b>（D249）。
    /// <para>
    /// <b>为什么要单独立一组</b>：这两条路径曾是<b>两份独立实现</b>——异步版自己写了一遍分块循环，
    /// 于是漏掉了三件同步版做过的事（tempDB 裁决 / 分块事务 / IDENTITY_INSERT 包裹）。
    /// 这类漂移<b>不会报错</b>，只会让「同一段代码 await 与不 await 结果不同」。
    /// </para>
    /// <para>
    /// 覆盖方式：把同步用例的关键断言在异步路径上重跑一遍 —— 它们必须给出相同结论。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertAsyncSymmetryTests
    {
        private static List<UpsertScratch> RowsWithBadTail()
        {
            return new List<UpsertScratch>
            {
                new UpsertScratch { LotNo = "LOT-ASYNC-1", Seq = 1, Qty = 1m, Remark = "first" },
                // 主键 NULL ⇒ 第二块必然失败。
                new UpsertScratch { LotNo = null, Seq = 1, Qty = 1m, Remark = "boom" },
            };
        }

        /// <summary>
        /// <b>异步分块：第 2 块失败 ⇒ 第 1 块也必须回滚。</b>
        /// <para>
        /// 对称于同步的 <c>分块_第二块失败_第一块必须回滚</c>。异步版此前<b>没有事务</b>，
        /// 这条会留下半批。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步分块_第二块失败_第一块必须回滚(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    await Assert.ThrowsAnyAsync<Exception>(async delegate
                    {
                        await db.Upsert<UpsertScratch>()
                            .Values(RowsWithBadTail())
                            .On(x => new { x.LotNo, x.Seq })
                            .Config(c => c.BatchSize = 1)
                            .ExecuteAsync();
                    });

                    Assert.Equal(0, db.From<UpsertScratch>().Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>UseTempDB</c> + 外层事务：异步路径不得破坏原子性。</b>
        /// <para>
        /// Oracle 的 <c>StagingDdlImplicitCommit = true</c>（建 GTT 是 DDL，会隐式提交外层事务）。
        /// 同步版对此有裁决：「有外层事务 + 隐式提交 ⇒ 回退多行 VALUES」；
        /// 异步版此前直接进 L3，于是<b>静默把用户的外层事务提交掉</b>，之后的 Rollback 什么也撤不回。
        /// </para>
        /// <para>
        /// 断言方式：外层事务里插一行、异步 upsert 一行，然后回滚 —— 两行都必须消失。
        /// Oracle 上若仍走 L3，upsert 那行会被 DDL 隐式提交而留下。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步UseTempDB_有外层事务_不破坏原子性(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    // SQLite 既无驱动级 bulk 也无临时表通道，UseTempDB 在构建期就被否决 ——
                    // 这里把它当作<b>可断言的行为</b>记下来，而不是静默 return（后者会让"未覆盖"看起来像"通过"）。
                    if (engine == DbEngine.Sqlite)
                    {
                        await Assert.ThrowsAsync<NotSupportedException>(async delegate
                        {
                            await db.Upsert<UpsertScratch>()
                                .Values(new List<UpsertScratch>
                                {
                                    new UpsertScratch { LotNo = "LOT-ATOM-X", Seq = 1, Qty = 1m, Remark = "x" }
                                })
                                .On(x => new { x.LotNo, x.Seq })
                                .Config(c => c.UseTempDB = true)
                                .ExecuteAsync();
                        });
                        return;
                    }

                    using (WaahDBLTransaction transaction = db.BeginTransaction())
                    {
                        db.InsertInto<UpsertScratch>()
                            .Values(new List<UpsertScratch>
                            {
                                new UpsertScratch { LotNo = "LOT-ATOM-1", Seq = 1, Qty = 1m, Remark = "outer" }
                            })
                            .Execute();

                        await db.Upsert<UpsertScratch>()
                            .Values(new List<UpsertScratch>
                            {
                                new UpsertScratch { LotNo = "LOT-ATOM-2", Seq = 1, Qty = 2m, Remark = "tempdb" }
                            })
                            .On(x => new { x.LotNo, x.Seq })
                            .Config(c => c.UseTempDB = true)
                            .ExecuteAsync();

                        transaction.Rollback();
                    }

                    // 两行都必须被回滚掉（Oracle 上若走 L3，第二行会被 DDL 隐式提交）。
                    Assert.Equal(0, db.From<UpsertScratch>().Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>异步 <c>.From(查询)</c> 与同步结果一致</b>（这条路径异步版本来就是单条，但要有断言锁住）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步From查询_更新生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    db.InsertInto<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-ASYNC-FROM", Seq = 1, Qty = 10m, Remark = "old" }
                        })
                        .Execute();

                    IProjection<UpsertScratch> source = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-ASYNC-FROM")
                        .Select(x => new UpsertScratch
                        {
                            LotNo = x.LotNo,
                            Seq = x.Seq,
                            Qty = 99m,
                            Remark = "new"
                        });

                    UpsertResult result = await db.Upsert<UpsertScratch>()
                        .From(source)
                        .On(x => new { x.LotNo, x.Seq })
                        .WhenMatched((existing, incoming) => new UpsertScratch { Qty = incoming.Qty, Remark = incoming.Remark })
                        .ExecuteAsync();

                    Assert.True(result.AffectedRows > 0);
                    Assert.Equal(99m, db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-ASYNC-FROM").First().Qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
