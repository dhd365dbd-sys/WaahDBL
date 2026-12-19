using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b><c>PrepareEntities</c> 的幂等性</b>（D251）。
    /// <para>
    /// <b>为什么需要这条</b>：<c>PrepareEntities</c> 被 <c>Execute</c> / <c>ExecuteAsync</c> /
    /// <c>ToRendered</c> 三个入口各调一次，而它内部会重新做<b>批内去重</b>并覆盖
    /// <c>_removedDuplicateRows</c>。先 <c>ToRendered()</c> 再 <c>Execute()</c> 时，
    /// 第二次去重面对的是<b>已经裁剪过</b>的集合 ⇒ 丢弃数被归零。
    /// </para>
    /// <para>
    /// 这是「静默丢数据」家族的一员：<b>去重本身是静默的</b>（传 10 条、落库 9 条），
    /// 唯一让用户知道的就是那个计数；计数再归零，等于什么痕迹都没有。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertPrepareIdempotenceTests
    {
        private static List<UpsertScratch> DuplicateRows()
        {
            // ★ 必须是「2 个不同键 + 1 个重复」共 3 行（D251）：
            //   去重后剩 2 条 ⇒ 第二次 PrepareEntities 的 <c>_entities.Count &lt;= 1</c> 早退<b>不会</b>触发，
            //   才会真的重算并覆盖计数。若只有一个键（去重后 1 条），早退会掩盖这个 bug ——
            //   我第一版就这么写的，变异验证时它<b>抓不到</b>。
            return new List<UpsertScratch>
            {
                new UpsertScratch { LotNo = "LOT-DUP-1", Seq = 1, Qty = 1m, Remark = "first" },
                // 与上一行同键：KeepLast 下被丢弃。
                new UpsertScratch { LotNo = "LOT-DUP-1", Seq = 1, Qty = 2m, Remark = "second" },
                new UpsertScratch { LotNo = "LOT-DUP-2", Seq = 1, Qty = 3m, Remark = "other" },
            };
        }

        /// <summary><b>先 ToRendered 再 Execute，丢弃数必须保留。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ToRendered后再Execute_丢弃数不归零(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    UpsertBuilder<UpsertScratch> builder = db.Upsert<UpsertScratch>()
                        .Values(DuplicateRows())
                        .On(x => new { x.LotNo, x.Seq })
                        .Config(c => c.DuplicateKeys = DuplicateKeyBehavior.KeepLast);

                    builder.ToRendered();                 // 第一次 PrepareEntities

                    UpsertResult result = builder.Execute();   // 第二次 PrepareEntities —— 不许重置计数

                    Assert.Equal(1, result.SkippedDuplicateRows);
                    Assert.Equal(2, db.From<UpsertScratch>().Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary><b>连续两次 ToRendered 也不能把计数清掉。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两次ToRendered后再Execute_丢弃数不归零(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    UpsertBuilder<UpsertScratch> builder = db.Upsert<UpsertScratch>()
                        .Values(DuplicateRows())
                        .On(x => new { x.LotNo, x.Seq })
                        .Config(c => c.DuplicateKeys = DuplicateKeyBehavior.KeepLast);

                    builder.ToRendered();
                    builder.ToRendered();

                    UpsertResult result = builder.Execute();

                    Assert.Equal(1, result.SkippedDuplicateRows);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
