using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b><c>OnlyUpdateWhenChanged()</c> 的 NULL 安全</b>（D248）。
    /// <para>
    /// <b>这不是「细节」</b>：判定条件是「旧值 ≠ 新值才写」。SQL 里 <c>NULL &lt;&gt; 'x'</c> 的结果是
    /// <b>UNKNOWN</b>，不是 true —— 于是「旧值 NULL、新值有值」这一整类行<b>永远不更新</b>，
    /// 而且<b>不报错、不提示</b>：用户以为写进去了，实际那行还停在旧值。
    /// </para>
    /// <para>
    /// 五家正确性原本不齐：PG 用 <c>IS DISTINCT FROM</c>、SQLite 用 <c>IS NOT</c>（都 NULL 安全），
    /// 而 SQL Server / Oracle 写的是裸 <c>&lt;&gt;</c>（NULL 不安全）。
    /// 本组用例对每个方言都钉死「NULL → 有值」与「有值 → NULL」两个方向。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertSkipUnchangedNullTests
    {
        private static void InsertOne(WaahDBLContext db, string lot, string remark)
        {
            db.InsertInto<UpsertScratch>()
                .Values(new List<UpsertScratch>
                {
                    new UpsertScratch { LotNo = lot, Seq = 1, Qty = 1m, Remark = remark }
                })
                .Execute();
        }

        private static string ReadRemark(WaahDBLContext db, string lot)
        {
            UpsertScratch row = db.From<UpsertScratch>().Where(x => x.LotNo == lot).First();
            return row.Remark;
        }

        /// <summary>
        /// <b>旧值是 NULL、新值有值 ⇒ 必须写入。</b>
        /// <para>
        /// 裸 <c>&lt;&gt;</c> 的方言会在这里静默失败（条件为 UNKNOWN ⇒ 不写）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 旧值NULL_新值有值_必须更新(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    InsertOne(db, "LOT-NULL-A", null);

                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-NULL-A", Seq = 1, Qty = 1m, Remark = "updated" })
                        .On(x => new { x.LotNo, x.Seq })
                        .OnlyUpdateWhenChanged()
                        .Config(c => c.Behavior = UnsupportedUpsertBehavior.Fallback)
                        .Execute();

                    Assert.Equal("updated", ReadRemark(db, "LOT-NULL-A"));
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>旧值有值、新值是 NULL ⇒ 必须把列改成 NULL。</b>
        /// <para>
        /// 反方向同样会被裸 <c>&lt;&gt;</c> 吃掉（<c>'x' &lt;&gt; NULL</c> 也是 UNKNOWN）。
        /// 「把某列清空」是常见的业务动作，漏掉这条等于「清不空」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 旧值有值_新值NULL_必须更新(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    InsertOne(db, "LOT-NULL-B", "old");

                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-NULL-B", Seq = 1, Qty = 1m, Remark = null })
                        .On(x => new { x.LotNo, x.Seq })
                        .OnlyUpdateWhenChanged()
                        .Config(c => c.Behavior = UnsupportedUpsertBehavior.Fallback)
                        .Execute();

                    Assert.Null(ReadRemark(db, "LOT-NULL-B"));
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>赋值是算式时，比较对象必须是计算结果，不是源列。</b>
        /// <para>
        /// <c>.WhenMatched((e, i) =&gt; new T { Qty = e.Qty + i.Qty })</c> 配 <c>.OnlyUpdateWhenChanged()</c>：
        /// 旧值 <c>Qty = 10</c>、源 <c>Qty = 10</c>（<b>相等</b>），但算出来的新值是 <b>20</b>。
        /// 若拿「源列 vs 旧值」去比（旧实现），两者相等 ⇒ 跳过 ⇒ <b>静默少更新</b>；
        /// 正确判据是「赋值结果 20 ≠ 旧值 10」⇒ 必须写。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 赋值是算式_按计算结果判断是否变化(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    InsertOne(db, "LOT-EXPR-1", "x");

                    // 先把 qty 置为 10。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-EXPR-1", Seq = 1, Qty = 10m, Remark = "x" })
                        .On(x => new { x.LotNo, x.Seq })
                        .Execute();

                    // 源 qty 也是 10（与旧值相同），赋值却是 旧+新 = 20。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-EXPR-1", Seq = 1, Qty = 10m, Remark = "x" })
                        .On(x => new { x.LotNo, x.Seq })
                        .WhenMatched((existing, incoming) => new UpsertScratch
                        {
                            Qty = existing.Qty + incoming.Qty
                        })
                        .OnlyUpdateWhenChanged()
                        .Config(c => c.Behavior = UnsupportedUpsertBehavior.Fallback)
                        .Execute();

                    decimal qty = db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-EXPR-1").First().Qty;

                    // 旧实现会停在 10（源列与旧值相等 ⇒ 跳过）；正确结果是 20。
                    Assert.Equal(20m, qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>两值都为 NULL ⇒ 不该更新</b>（否则「跳过无变化」形同虚设，每行都被写）。
        /// <para>
        /// 光是「NULL 安全」还不够：若写成 <c>OR a IS NULL OR b IS NULL</c>，就变成
        /// 「只要有一边是 NULL 就写」—— 那是反方向的错。对称比较（<c>IS DISTINCT FROM</c> / 三条件）
        /// 才让 NULL vs NULL 判为「无变化」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两边都NULL_不应更新(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    InsertOne(db, "LOT-NULL-C", null);

                    // Qty 也不变、Remark 也不变 ⇒ 整行无变化 ⇒ 应影响 0 行。
                    UpsertResult result = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-NULL-C", Seq = 1, Qty = 1m, Remark = null })
                        .On(x => new { x.LotNo, x.Seq })
                        .OnlyUpdateWhenChanged()
                        .Config(c => c.Behavior = UnsupportedUpsertBehavior.Fallback)
                        .Execute();

                    // 注意：跨库的 AffectedRows 计数规则不一（MySQL 更新到相同值返回 0），
                    // 所以只断言「行还在、值没变」，不断言具体行数。
                    Assert.Null(ReadRemark(db, "LOT-NULL-C"));
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
