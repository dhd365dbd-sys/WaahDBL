using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b><c>Upsert.Columns(...)</c>：只写指定列，其余交给数据库默认值</b>（D273）。
    /// <para>
    /// <b>为什么需要它</b>：默认行为是「插入全部非自增列」，于是「想让数据库取默认值的列」
    /// （例如带 <c>DEFAULT</c> 的时间戳、状态位）会被写成 <c>default(T)</c> ——
    /// <c>CreatedAt</c> 变成 <c>0001-01-01</c> 这种值。本能力让 Upsert 与 Insert 对齐。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertColumnsTests
    {
        /// <summary><b>列清单之外的列由数据库取默认值（这里是 NULL）。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Columns子集_未列出的列取默认值(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    // Remark 不在列清单里 ⇒ 插入时不该被写。
                    db.Upsert<UpsertScratch>()
                        .Columns(x => new { x.LotNo, x.Seq, x.Qty })
                        .Values(new UpsertScratch { LotNo = "LOT-COL", Seq = 1, Qty = 5m, Remark = "should-not-be-written" })
                        .On(x => new { x.LotNo, x.Seq })
                        .Execute();

                    UpsertScratch stored = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-COL" && x.Seq == 1)
                        .First();

                    Assert.Equal(5m, stored.Qty);
                    // ★ 关键断言：Remark 是 NULL，而不是传进去的那个字符串。
                    Assert.Null(stored.Remark);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary><b>冲突更新时，列清单之外的列保持原值（不参与更新）。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Columns子集_更新时未列出的列不被覆盖(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    // 先插一行（四列都写）。
                    db.InsertInto<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-COL2", Seq = 1, Qty = 1m, Remark = "keep-me" }
                        })
                        .Execute();

                    // 再 upsert：只声明 LotNo/Seq/Qty ⇒ Remark 不参与插入也不参与更新。
                    db.Upsert<UpsertScratch>()
                        .Columns(x => new { x.LotNo, x.Seq, x.Qty })
                        .Values(new UpsertScratch { LotNo = "LOT-COL2", Seq = 1, Qty = 99m, Remark = "new" })
                        .On(x => new { x.LotNo, x.Seq })
                        .Execute();

                    UpsertScratch stored = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-COL2" && x.Seq == 1)
                        .First();

                    Assert.Equal(99m, stored.Qty);
                    // ★ Remark 保持旧值：它既不在插入列、也不在更新列。
                    Assert.Equal("keep-me", stored.Remark);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
