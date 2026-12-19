using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Audit
{
    /// <summary>
    /// <b>UPSERT 的两条写入路径都必须跑值审计，且每格恰好一次</b>（V90 / E1）。
    /// <para>
    /// <b>为什么单列一条</b>：UPSERT 有一处 UPDATE / INSERT 都没有的形状 ——
    /// 同一组值<b>同时喂给「插入」与「冲突后更新」两个分支</b>，所以它有两条独立的写入路径：
    /// </para>
    /// <list type="bullet">
    /// <item><b>L2</b>（默认）：<see cref="UpsertBuilder"/> 把每行渲染成参数节点，
    /// 审计在 <c>RenderChunk</c> 里改参数 —— 这条<b>一直是好的</b>；</item>
    /// <item><b>L3</b>（<c>UseTempDB = true</c>）：建 staging 表 → 驱动<b>按属性灌数</b> → 单次 MERGE。
    /// 灌数不产生参数节点，所以 L2 的审计覆盖不到它。</item>
    /// </list>
    /// <para>
    /// 这与 E1 修的 UPDATE L3 / INSERT 原生批量是<b>同一个根因</b>（通道绕过参数节点），
    /// 但 UPSERT 这条更隐蔽：它在 L2 上是正常的，只有调大 <c>UseTempDB</c> 才失效 ——
    /// 一个「性能选项」悄悄改变了数据是否被脱敏。
    /// </para>
    /// <para>
    /// <b>断言口径</b>：L2 与 L3 <b>逐字相同</b> —— <c>行数 × 插入列数</c>，且两者<b>必须相等</b>。
    /// 只断言「大于 0」会放过「漏了几格」；只断言各自的值会放过「两条路径口径不一致」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertAuditTests
    {
        /// <summary>本用例的行数（10 行 × 4 列 = 40 次，手算得出来）。</summary>
        private const int RowCount = 10;

        /// <summary>审计后的 qty 值（与种子区分：种子是 0..9）。</summary>
        private const decimal AuditedQty = 777m;

        /// <summary>
        /// <b>L2（多行 VALUES）</b>：对照组 —— 修复前它就是对的，锁住它不被改成「审两遍」。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void Upsert_L2通道_每格恰好一次且落库()
        {
            Run(L2AuditCount, false);
        }

        /// <summary>
        /// <b>L3（临时表 + 驱动灌数）</b>：修复前审计回调 <b>0 次</b>、库里留下未审计的原值。
        /// <para>
        /// 只跑 SQL Server：它是 <c>IUpsertBulkDialect</c> 最初的实现，也是 E1 那批用例的
        /// 基准引擎；四家的 L3 语义一致性由 <c>23-UpsertBulk</c> 负责，「审计是否触发」
        /// 是通道级逻辑，与方言无关。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void Upsert_L3通道_每格恰好一次且落库()
        {
            Run(L2AuditCount, true);
        }

        /// <summary>
        /// 两条路径的回调次数<b>必须相等</b> —— 这是本组用例的核心。
        /// <para>
        /// 单独的「恰好 N 次」已经写在上面两条里；这条把它变成<b>跨通道不变量</b>，
        /// 将来若有人给某条路径加一次「预审计」，或让 L3 漏掉几列，这里会立刻红。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void Upsert_两条通道的回调次数相同()
        {
            Assert.Equal(RunAndReturn(L2AuditCount, false), RunAndReturn(L2AuditCount, true));
        }

        /// <summary>10 行 × 4 个插入列（lot_no / Seq / qty / remark，无自增列）。</summary>
        private static int L2AuditCount
        {
            get { return RowCount * 4; }
        }

        private static void Run(int expected, bool useTempDb)
        {
            Assert.Equal(expected, RunAndReturn(expected, useTempDb));
        }

        /// <summary>跑一遍并返回实际审计次数（断言细节都在里面）。</summary>
        private static int RunAndReturn(int expected, bool useTempDb)
        {
            DbEngine engine = DbEngine.SqlServer;
            int audited = 0;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                db.Ado.ExecuteSql("DELETE FROM " + RealDbUpsertScratch.Rel(engine));

                try
                {
                    List<UpsertScratch> rows = new List<UpsertScratch>(RowCount);
                    for (int i = 0; i < RowCount; i++)
                    {
                        rows.Add(new UpsertScratch
                        {
                            LotNo = "AUD-" + i.ToString("D4"),
                            Seq = 1,
                            Qty = i,
                            Remark = "r" + i
                        });
                    }

                    db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                    {
                        audited++;

                        if (string.Equals(e.Column.ColumnName, "qty", StringComparison.OrdinalIgnoreCase))
                        {
                            e.NewValue = AuditedQty;
                        }
                    };

                    UpsertBuilder<UpsertScratch> builder = db.Upsert<UpsertScratch>()
                        .Values(rows)
                        .On(x => new { x.LotNo, x.Seq });

                    if (useTempDb)
                    {
                        builder.Config(c => c.UseTempDB = true);
                    }

                    builder.Execute();

                    // ① 次数：恰好 40（10 行 × 4 列）。
                    Assert.Equal(expected, audited);

                    // ② 改写必须真的落库（修复前 L3 留的是 0..9 的原值）。
                    //    不排序：只断言「每一行都是审计值」，行序与本次目标无关。
                    List<UpsertScratch> stored = db.From<UpsertScratch>().ToList();

                    Assert.Equal(RowCount, stored.Count);
                    for (int i = 0; i < stored.Count; i++)
                    {
                        Assert.Equal(AuditedQty, stored[i].Qty);
                    }

                    // ③ D124：审计**不回写调用方实体**（改 POCO 是隐藏副作用）。
                    //    L2 改的是参数节点、L3 改的是克隆，两条路径都不该碰 rows。
                    Assert.Equal(0m, rows[0].Qty);
                    Assert.Equal(9m, rows[RowCount - 1].Qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }

            return audited;
        }
    }
}
