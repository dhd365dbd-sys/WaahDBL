using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b>UPSERT 的临时表批量通道（<c>UseTempDB = true</c>）在<b>每一个实现了该通道的方言</b>上都要真跑</b>（P49）。
    /// <para>
    /// <b>为什么补这一组</b>：这条通道此前只有 <b>SQL Server</b> 的真库用例
    /// （<c>08-Upsert/01-BasicTests</c> 里那两条），而 <see cref="IUpsertBulkDialect"/> 其实
    /// <b>四家都实现</b>（SQLite 没有驱动级灌数 + 临时表两件套，会在构建期抛出可读报文）。
    /// 四步（建临时表 → 灌数 → 单次 MERGE → 删临时表）在四家差别很大：
    /// </para>
    /// <list type="bullet">
    /// <item>SQL Server：<c>SELECT TOP 0 * INTO #t FROM target</c>，不隐式提交；</item>
    /// <item>PostgreSQL：<c>CREATE TEMP TABLE</c> + COPY，事务内可回滚；</item>
    /// <item>MySQL：<c>CREATE TEMPORARY TABLE</c> + LOAD DATA（<b>隐式提交</b>）；</item>
    /// <item>Oracle：<c>GLOBAL TEMPORARY TABLE</c>（schema 持久对象）+ 数组绑定，
    /// 且 DDL <b>隐式提交</b> ⇒ 核心层据此不把四步包进事务。</item>
    /// </list>
    /// <para>
    /// 用 SQL Server 的通过去推断另外三家是没有依据的 —— 这组的价值就是让每条通道各自有证据。
    /// </para>
    /// <para>
    /// ★ 断言只看<b>结果</b>（更新命中 + 新键插入 + 行数正确），不窥探「走了哪条通道」：
    /// 通道是内部实现细节，对外只承诺语义正确。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempDbPathTests
    {
        /// <summary>该引擎的方言是否实现临时表批量通道（SQLite 不实现 ⇒ 跳过）。</summary>
        private static bool SupportsTempDb(WaahDBLContext db)
        {
            return db.Dialect is IUpsertBulkDialect;
        }

        /// <summary>
        /// <c>UseTempDB = true</c>：同键更新、新键插入，结果与常规路径一致。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表批量通道_更新已存在键并插入新键(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                if (!SupportsTempDb(db))
                {
                    return;   // SQLite：该通道不存在（别的用例钉住了它的构建期报错）。
                }

                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    // 先常规 Upsert 一行，作为「已存在键」。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "TMPDB-A", Seq = 1, Qty = 10m, Remark = "first" })
                        .Execute();

                    List<UpsertScratch> batch = new List<UpsertScratch>
                    {
                        // 已存在键 ⇒ WHEN MATCHED 分支。
                        new UpsertScratch { LotNo = "TMPDB-A", Seq = 1, Qty = 20m, Remark = "updated" },
                        // 新键 ⇒ WHEN NOT MATCHED 分支。
                        new UpsertScratch { LotNo = "TMPDB-A", Seq = 2, Qty = 30m, Remark = "inserted" }
                    };

                    UpsertResult result = db.Upsert<UpsertScratch>()
                        .Values(batch)
                        .Config(c => c.UseTempDB = true)
                        .Execute();

                    Assert.True(result.AffectedRows > 0);

                    Assert.Equal(2L, db.From<UpsertScratch>().Where(x => x.LotNo == "TMPDB-A").Count());

                    UpsertScratch seq1 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "TMPDB-A" && x.Seq == 1)
                        .Select(x => x)
                        .Single();
                    Assert.Equal(20m, seq1.Qty);
                    Assert.Equal("updated", seq1.Remark);

                    UpsertScratch seq2 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "TMPDB-A" && x.Seq == 2)
                        .Select(x => x)
                        .Single();
                    Assert.Equal(30m, seq2.Qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <c>UseTempDB = true</c> + <c>DoNothing()</c>：已存在键<b>不动</b>，新键照插。
        /// <para>
        /// 这条防的是「临时表通道把 <c>doNothing</c> 丢了」—— 核心层为此专门走了 8 参全量重载
        /// （见 <c>UpsertBuilder.ExecuteViaTempDb</c> 的注释：7 参重载会把 <c>doNothing</c> 默认为 false，
        /// 于是 <c>DoNothing()</c> 仍写 <c>WHEN MATCHED THEN UPDATE SET</c>，而赋值列表是空的 ⇒ 非法 SQL）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表批量通道_DoNothing不覆盖已有行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                if (!SupportsTempDb(db))
                {
                    return;
                }

                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "TMPDB-D", Seq = 1, Qty = 10m, Remark = "keep" })
                        .Execute();

                    List<UpsertScratch> batch = new List<UpsertScratch>
                    {
                        new UpsertScratch { LotNo = "TMPDB-D", Seq = 1, Qty = 99m, Remark = "must-not-win" },
                        new UpsertScratch { LotNo = "TMPDB-D", Seq = 2, Qty = 30m, Remark = "inserted" }
                    };

                    db.Upsert<UpsertScratch>()
                        .Values(batch)
                        .DoNothing()
                        .Config(c => c.UseTempDB = true)
                        .Execute();

                    UpsertScratch seq1 = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "TMPDB-D" && x.Seq == 1)
                        .Select(x => x)
                        .Single();
                    Assert.Equal(10m, seq1.Qty);
                    Assert.Equal("keep", seq1.Remark);

                    Assert.Equal(2L, db.From<UpsertScratch>().Where(x => x.LotNo == "TMPDB-D").Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
