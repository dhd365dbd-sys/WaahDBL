using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <b>分块 INSERT 的原子性</b>（D257）。
    /// <para>
    /// <c>BatchSize</c> 把一批拆成多条语句。没有外层事务时，「第 1 块已提交、第 2 块失败」会留下<b>半批数据</b> ——
    /// 调用方收到异常、以为整批没进，实际库里已经多了一部分。这类偏差在生产上极难发现
    ///（错的是「少了一半」而不是「全错」）。
    /// </para>
    /// <para>
    /// 同库的分块 UPDATE / DELETE / UPSERT 都已经是「无事务则自开、全成或全滚」，Insert 这条一直漏着。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class InsertChunkAtomicityTests
    {
        private static List<UpsertScratch> RowsWithBadTail()
        {
            return new List<UpsertScratch>
            {
                new UpsertScratch { LotNo = "LOT-INS-1", Seq = 1, Qty = 1m, Remark = "first" },
                // 主键 NULL ⇒ 第二块必然违反 NOT NULL。
                new UpsertScratch { LotNo = null, Seq = 1, Qty = 1m, Remark = "boom" },
            };
        }

        /// <summary><b>第 2 块必然失败 ⇒ 第 1 块也必须回滚。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分块插入_第二块失败_第一块必须回滚(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.InsertInto<UpsertScratch>()
                            .Values(RowsWithBadTail())
                            .BatchSize(1)
                            .Execute();
                    });

                    Assert.Equal(0, db.From<UpsertScratch>().Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary><b>异步路径同样要回滚</b>（与同步对称）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async System.Threading.Tasks.Task 异步分块插入_第二块失败_第一块必须回滚(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    await Assert.ThrowsAnyAsync<Exception>(async delegate
                    {
                        await db.InsertInto<UpsertScratch>()
                            .Values(RowsWithBadTail())
                            .BatchSize(1)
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
    }
}
