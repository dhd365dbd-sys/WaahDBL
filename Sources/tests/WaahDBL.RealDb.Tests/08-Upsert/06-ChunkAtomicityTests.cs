using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b>分块 UPSERT 的原子性</b>（D248）。
    /// <para>
    /// <c>BatchSize</c> 会把一批拆成多条语句。没有外层事务时，「第 1 块已提交、第 2 块失败」
    /// 会留下<b>半批数据</b>：调用方收到异常、以为整批没进，实际库里已经多了一部分。
    /// 这类偏差在生产上极难发现（错的是「少了一半」而不是「全错」）。
    /// </para>
    /// <para>
    /// 同库的分块 UPDATE 早就是「无事务则自开、全成或全滚」，UPSERT 这条此前一直漏着。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertChunkAtomicityTests
    {
        /// <summary>
        /// <b>第 2 块必然失败 ⇒ 第 1 块也必须回滚。</b>
        /// <para>
        /// 构造方式：<c>BatchSize = 1</c> 让它逐行发语句；第二行的主键 <c>lot_no</c> 为 NULL
        /// （NOT NULL 约束）—— 第一行必然已成功执行，第二行必然失败。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分块_第二块失败_第一块必须回滚(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    List<UpsertScratch> rows = new List<UpsertScratch>
                    {
                        new UpsertScratch { LotNo = "LOT-CHUNK-1", Seq = 1, Qty = 1m, Remark = "first" },
                        // 主键 NULL ⇒ 第二块必然违反 NOT NULL。
                        new UpsertScratch { LotNo = null, Seq = 1, Qty = 1m, Remark = "boom" },
                    };

                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.Upsert<UpsertScratch>()
                            .Values(rows)
                            .On(x => new { x.LotNo, x.Seq })
                            .Config(c => c.BatchSize = 1)
                            .Execute();
                    });

                    // ★ 核心断言：第一块必须跟着回滚，表里不能留下任何一行。
                    Assert.Equal(0, db.From<UpsertScratch>().Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>已有外层事务时嵌套一层（SAVEPOINT）</b>：整批失败后，外层仍可继续使用。
        /// <para>
        /// 若实现里无条件 <c>BeginTransaction</c>，在已开启的事务上再开会走嵌套 SAVEPOINT，
        /// 回滚只撤销内层 —— 外层看起来正常但数据已经错位。这里断言「异常抛出后外层事务仍可提交，
        /// 且表里没有半批数据」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 已有外层事务_嵌套一层_失败只撤销本次且外层可用(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    using (WaahDBLTransaction outer = db.BeginTransaction())
                    {
                        List<UpsertScratch> rows = new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-CHUNK-2", Seq = 1, Qty = 1m, Remark = "first" },
                            new UpsertScratch { LotNo = null, Seq = 1, Qty = 1m, Remark = "boom" },
                        };

                        Assert.ThrowsAny<Exception>(delegate
                        {
                            db.Upsert<UpsertScratch>()
                                .Values(rows)
                                .On(x => new { x.LotNo, x.Seq })
                                .Config(c => c.BatchSize = 1)
                                .Execute();
                        });

                        // 外层事务仍可用：再插一行成功。
                        db.InsertInto<UpsertScratch>()
                            .Values(new List<UpsertScratch>
                            {
                                new UpsertScratch { LotNo = "LOT-CHUNK-3", Seq = 1, Qty = 2m, Remark = "after" }
                            })
                            .Execute();

                        outer.Commit();
                    }

                    // 只有外层那行在，UPSERT 的半批没有留下。
                    Assert.Equal(1, db.From<UpsertScratch>().Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
