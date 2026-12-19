using System;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.GapProbe
{
    /// <summary>
    /// 两条<b>库内无法消除</b>的方言事实（决策依据，2026-11-06 实测）。
    /// <para>
    /// 批内重复键的处理（D137）已经把「我们识别出的重复键」统一成五家一致，但下面两条是
    /// <b>数据库层面</b>的差异，库内改不掉，只能如实登记：
    /// </para>
    /// <list type="number">
    /// <item><b>键等价性</b>：默认排序规则下，SS / MySQL 认为 <c>'LOT-A'</c> 与 <c>'lot-a'</c> 是同一个键，
    /// PG / Oracle / SQLite 认为是两个。</item>
    /// <item><b>AffectedRows 口径</b>：MySQL 驱动按 matched 计数（更新一行报 2），其余四家按 changed 报 1。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DialectKeyFactsTests
    {
        private static string RemarkOfKey(WaahDBLContext db)
        {
            return db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-DUP" && x.Seq == 1)
                .Select(x => x.Remark).First();
        }

        /// <summary>
        /// <b><c>'LOT-A'</c> 与 <c>'lot-a'</c> 在五家里不是同一个键 —— 两派</b>：
        /// SQL Server / MySQL（默认 CI 排序规则）视为同一个键（插第二行报重复），
        /// PostgreSQL / Oracle / SQLite 视为两个不同的键（两行都进）。
        /// <para>
        /// 这条决定了「批内去重的边界」：库内按 CLR 精确比较，于是 SS / MySQL 上仍可能出现
        /// 「我们没识别出、但数据库认为是重复」的键 —— 那种情况会退回到方言原生行为（报错或落两行），
        /// 而不是产生错值。反过来若按某家 collation 归一，就会在 PG 上把两个<b>不同</b>的键合并成一行，
        /// 那才是真错值。故：<b>只做精确比较，绝不归一</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 键大小写等价性_SS与MySQL视为同键_其余区分(DbEngine engine)
        {
            WithFresh(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[] { new UpsertScratch { LotNo = "LOT-A", Seq = 1, Qty = 1m, Remark = "upper" } })
                    .Execute();

                bool collides = engine == DbEngine.SqlServer || engine == DbEngine.MySql;

                if (collides)
                {
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.InsertInto<UpsertScratch>()
                            .Values(new UpsertScratch[] { new UpsertScratch { LotNo = "lot-a", Seq = 1, Qty = 2m, Remark = "lower" } })
                            .Execute();
                    });

                    Assert.Equal(1L, db.From<UpsertScratch>().Count());
                }
                else
                {
                    db.InsertInto<UpsertScratch>()
                        .Values(new UpsertScratch[] { new UpsertScratch { LotNo = "lot-a", Seq = 1, Qty = 2m, Remark = "lower" } })
                        .Execute();

                    Assert.Equal(2L, db.From<UpsertScratch>().Count());
                }
            });
        }

        /// <summary>
        /// <b>计数口径本来就是方言差异</b>（与 DoNothing / 去重无关）：
        /// 普通 Upsert <b>更新一行</b>时 MySQL 报 <b>2</b>、其余四家报 1 ——
        /// MySqlConnector 默认按「matched」而不是「changed」计数。
        /// <para>
        /// 所以任何「受影响行数」断言都必须按方言分支；本库的 <c>UpsertResult.AffectedRows</c>
        /// 文档里也写明了「跨库计数规则不一，仅供粗略参考」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void AffectedRows口径_更新一行MySQL报2其余报1(DbEngine engine)
        {
            WithFresh(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[] { new UpsertScratch { LotNo = "LOT-DUP", Seq = 1, Qty = 10m, Remark = "seed" } })
                    .Execute();

                UpsertResult updated = db.Upsert<UpsertScratch>()
                    .Values(new UpsertScratch[] { new UpsertScratch { LotNo = "LOT-DUP", Seq = 1, Qty = 99m, Remark = "changed" } })
                    .Execute();

                Assert.Equal(engine == DbEngine.MySql ? 2 : 1, updated.AffectedRows);

                // DoNothing 跳过同一行：同一口径的延续（MySQL 1、其余 0）。
                UpsertResult skipped = db.Upsert<UpsertScratch>()
                    .Values(new UpsertScratch[] { new UpsertScratch { LotNo = "LOT-DUP", Seq = 1, Qty = 77m, Remark = "skip" } })
                    .DoNothing()
                    .Execute();

                Assert.Equal(engine == DbEngine.MySql ? 1 : 0, skipped.AffectedRows);
                Assert.Equal("changed", RemarkOfKey(db));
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
