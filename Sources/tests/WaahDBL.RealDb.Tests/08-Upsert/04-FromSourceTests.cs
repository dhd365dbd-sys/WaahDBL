using System;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b><c>Upsert.From(查询)</c> 的真库验证</b>（V92）。
    /// <para>
    /// <b>为什么必须有一条真库用例</b>：渲染断言只能证明「SQL 拼得像」，证明不了五种方言接受它 ——
    /// 尤其 <c>INSERT … SELECT … ON CONFLICT</c>（SQLite 3.24+）与 <c>MERGE … WHEN NOT MATCHED THEN INSERT</c>
    /// 的列数/顺序。而且这里最容易错的一处（<b>INSERT 用物理列名、SELECT 用属性名</b>）
    /// 只有在真的执行时才会暴露成「无效列」。
    /// </para>
    /// <para>
    /// 只碰 <c>smoke_upsert</c>（<see cref="RealDbUpsertScratch"/>），用完即删。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertFromSourceTests
    {
        /// <summary>
        /// 从<b>同一张表的查询结果</b>合并回自己：取 50 行种子、把 <c>qty</c> 改成 77、<c>remark</c> 改成 from。
        /// <para>
        /// 断言三件事：① 总行数不变（全是更新，没有意外插入）；
        /// ② <c>qty = 77</c> 恰好 50 行（更新生效）；
        /// ③ <c>remark = 'from'</c> 恰好 50 行（<c>WhenMatched</c> 的赋值确实来自源列，而不是沿用旧值）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void From查询_更新已存在键_行数不变(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    RealDbUpsertScratch.Seed(engine, db);

                    long before = db.From<UpsertScratch>().Count();
                    Assert.Equal(RealDbUpsertScratch.RowCount, before);

                    // 源 = 种子表里 seq=1 的前 50 行，改写 qty / remark。
                    IProjection<UpsertScratch> source = db.From<UpsertScratch>()
                        .Where(x => x.Seq == 1)
                        .Select(x => new UpsertScratch
                        {
                            LotNo = x.LotNo,
                            Seq = x.Seq,
                            Qty = 77m,
                            Remark = "from"
                        })
                        .OrderBy(r => new object[] { r.LotNo })
                        .Take(50);

                    UpsertResult result = db.Upsert<UpsertScratch>()
                        .From(source)
                        .On(x => new { x.LotNo, x.Seq })
                        .WhenMatched((existing, incoming) => new UpsertScratch
                        {
                            Qty = incoming.Qty,
                            Remark = incoming.Remark
                        })
                        .Execute();

                    Assert.True(result.AffectedRows > 0, "Upsert.From 应影响行");

                    Assert.Equal(before, db.From<UpsertScratch>().Count());
                    Assert.Equal(50, db.From<UpsertScratch>().Where(x => x.Qty == 77m).Count());
                    Assert.Equal(50, db.From<UpsertScratch>().Where(x => x.Remark == "from").Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>源为空集 ⇒ 影响 0 行</b>，且一行都不改。
        /// <para>
        /// 这条抓的是「把空源渲染成非法 SQL 或意外全表更新」——
        /// <c>INSERT … SELECT … WHERE 1=0</c> 在五家都应该安静地什么也不做。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void From查询_源为空集_不写任何行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    RealDbUpsertScratch.Seed(engine, db);

                    // 不可能命中的条件。
                    IProjection<UpsertScratch> empty = db.From<UpsertScratch>()
                        .Where(x => x.Seq == -12345)
                        .Select(x => new UpsertScratch
                        {
                            LotNo = x.LotNo,
                            Seq = x.Seq,
                            Qty = 99m,
                            Remark = "never"
                        });

                    db.Upsert<UpsertScratch>()
                        .From(empty)
                        .On(x => new { x.LotNo, x.Seq })
                        .WhenMatched((existing, incoming) => new UpsertScratch { Qty = incoming.Qty })
                        .Execute();

                    Assert.Equal(0, db.From<UpsertScratch>().Where(x => x.Qty == 99m).Count());
                    Assert.Equal(RealDbUpsertScratch.RowCount, db.From<UpsertScratch>().Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
