using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b>OUTPUT/RETURNING 与「冲突即跳过」/「跳过无变化」组合时的语义</b>（D263）。
    /// <para>
    /// 这是最可能出现方言分歧的地方：<c>OUTPUT</c> 返回的是「<b>被处理的行</b>」，
    /// 而「有没有真的写」在两家的实现里不是同一个概念。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertOutputSemanticsTests
    {
        private static bool SupportsOutput(DbEngine engine)
        {
            return engine == DbEngine.SqlServer || engine == DbEngine.PostgreSql || engine == DbEngine.Sqlite;
        }

        /// <summary>
        /// <b>双参投影 <c>(incoming, existing)</c>：SQL Server 能同时拿到新值与旧值。</b>
        /// <para>
        /// 这是 UPSERT 独有的能力 —— INSERT 没有旧值、UPDATE 的双参是另一条 API。
        /// 对「这一行从什么改成了什么」的审计场景，它比「只返回新行」有用得多。
        /// </para>
        /// <para>
        /// PG / SQLite 的 <c>RETURNING</c> 没有旧值 ⇒ 构建期否决（见 Dialect 侧的守用例）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 双参投影_SqlServer拿到旧值与新值()
        {
            DbEngine engine = DbEngine.SqlServer;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    db.InsertInto<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-BOTH", Seq = 1, Qty = 10m, Remark = "before" }
                        })
                        .Execute();

                    var rows = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-BOTH", Seq = 1, Qty = 20m, Remark = "after" })
                        .On(x => new { x.LotNo, x.Seq })
                        // ★ 顺序是 (incoming, existing)：第 1 个新值、第 2 个旧值（与 UPDATE 的 Output 一致）。
                        .Output((incoming, existing) => new { OldQty = existing.Qty, NewQty = incoming.Qty })
                        .ToList();

                    Assert.Single(rows);

                    // ★ 旧值必须是库里原来的 10，新值必须是 20 —— 写反了就是「静默给错值」。
                    Assert.Equal(10m, rows[0].OldQty);
                    Assert.Equal(20m, rows[0].NewQty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>DoNothing</c> + Output：只返回真正插入的行，冲突行不返回。</b>
        /// <para>
        /// 三家语义应当一致（PG/SQLite 的 <c>DO NOTHING RETURNING</c> 与 SS 的
        /// <c>MERGE ... WHEN NOT MATCHED THEN INSERT ... OUTPUT</c> 都不产出冲突行）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void DoNothing加Output_只返回插入的行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        return;
                    }

                    db.InsertInto<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-DN", Seq = 1, Qty = 1m, Remark = "old" }
                        })
                        .Execute();

                    var rows = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-DN", Seq = 1, Qty = 2m, Remark = "new" })
                        .On(x => new { x.LotNo, x.Seq })
                        .DoNothing()
                        .Output(x => new { x.LotNo, x.Qty })
                        .ToList();

                    // 冲突 ⇒ 什么都没写 ⇒ 不该回读任何行。
                    Assert.Empty(rows);

                    // 且原值没被改。
                    Assert.Equal(1m, db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-DN").First().Qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>OnlyUpdateWhenChanged</c> + Output：值没变时，三家返回的行数可能不同。</b>
        /// <para>
        /// <b>实测结论：三家一致，都返回 0 行。</b>
        /// 我原本以为 SQL Server 会「产出参与 MERGE 但未更新的行」——<b>实测是错的</b>：
        /// <c>WHEN MATCHED AND (变化) THEN UPDATE</c> 不成立时，该行连 <c>OUTPUT</c> 都不产出。
        /// 这条用例钉住「三家同语义」，避免将来某个方言的渲染改动悄悄改变它。
        /// </para>
        /// <para>
        /// 用户侧仍然要注意：<b>「返回 0 行」不等于「这一行不存在」</b> —— 它只是「这一次没有写」。
        /// 要判断「到底有没有变化」，用 <c>Where</c> 自己比，别依赖返回行数。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void OnlyUpdateWhenChanged加Output_记录各方返回行数(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        return;
                    }

                    db.InsertInto<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-UC", Seq = 1, Qty = 5m, Remark = "same" }
                        })
                        .Execute();

                    // 源值与旧值完全相同 ⇒ 「无变化」。
                    var rows = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-UC", Seq = 1, Qty = 5m, Remark = "same" })
                        .On(x => new { x.LotNo, x.Seq })
                        .OnlyUpdateWhenChanged()
                        .Output(x => new { x.LotNo, x.Qty })
                        .ToList();

                    // ★ 三家一致（实测，D263）：无变化时都不产出任何行。
                    Assert.Empty(rows);

                    // 无论返回几行，值都没变。
                    Assert.Equal(5m, db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-UC").First().Qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
