using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Audit
{
    /// <summary>
    /// <b>值审计必须覆盖所有写入通道，且每格恰好触发一次</b>（V90 / E1）。
    /// <para>
    /// <b>此前是什么样</b>：<c>db.Aop.AuditValue</c> 的实现方式是「改写即将绑定的参数节点」，
    /// 于是只有<b>真的渲染出 SQL</b> 的通道能审计到；两条批量通道绕过了参数节点：
    /// </para>
    /// <list type="bullet">
    /// <item><c>UPDATE</c> 的 L3（临时表 + JOIN）：<c>DmlBulkExecutor</c> 拿裸实体直接灌 staging；</item>
    /// <item><c>INSERT</c> 的原生批量（<c>SqlBulkCopy</c>）：方言钩子按属性读值，也没有参数节点。</item>
    /// </list>
    /// <para>
    /// 实测（修复前）：同样 100 行、同样一句 <c>.Values(rows).Execute()</c>，
    /// L2 触发 <b>100 次</b>、L3 触发 <b>0 次</b>，且库里留下的是<b>未审计的原值</b>。
    /// </para>
    /// <para>
    /// <b>断言口径</b>：次数必须<b>恰好等于「行数 × 被写列数」</b> ——
    /// 少一次说明漏审，多一次说明同一次执行审了两遍（D124 明确「每格只触发一次」）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class AuditBulkChannelTests
    {
        /// <summary>
        /// <b>UPDATE L2（分块合并 SQL）</b>：100 行 × 1 个 SET 列 ⇒ 恰好 100 次。
        /// 这条是既有的正确行为，作为对照组存在（防止修复把 L2 弄成两次）。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 更新_L2通道_每格恰好一次()
        {
            RunUpdateCase(0, "L2");
        }

        /// <summary>
        /// <b>UPDATE L3（临时表 + JOIN）</b>：把阈值压到 10 强制走 L3 ⇒ 仍然恰好 100 次，
        /// 且审计后的值真的落库。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 更新_L3通道_每格恰好一次且落库()
        {
            RunUpdateCase(10, "L3");
        }

        /// <summary>
        /// <b>INSERT 原生批量（SqlBulkCopy）</b>：100 行 × 4 列 ⇒ 恰好 400 次，且改写值落库。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_原生批量通道_每格恰好一次且落库(DbEngine engine)
        {
            // SQLite 没有原生批量通道（ExecuteBulk 会按策略降级或抛），本用例不适用。
            if (engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = new List<Scratch>();
                    for (int i = 0; i < 100; i++)
                    {
                        rows.Add(new Scratch
                        {
                            Name = "row" + i,
                            Qty = i,
                            Flag = false,
                            Created = new DateTime(2026, 1, 1)
                        });
                    }

                    int audited = 0;
                    db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                    {
                        audited++;
                        if (string.Equals(e.Column.ColumnName, "qty", StringComparison.OrdinalIgnoreCase))
                        {
                            e.NewValue = 777m;
                        }
                    };

                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig());

                    // 100 行 × 4 列（Name / Qty / Flag / Created）—— 恰好一次，不多不少。
                    Assert.Equal(400, audited);

                    List<Scratch> stored = db.From<Scratch>().Select(x => x).ToList();
                    Assert.Equal(100, stored.Count);
                    for (int i = 0; i < stored.Count; i++)
                    {
                        Assert.Equal(777m, stored[i].Qty);
                    }
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        private static void RunUpdateCase(int bulkThreshold, string label)
        {
            DbEngine engine = DbEngine.SqlServer;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = new List<Scratch>();
                    for (int i = 0; i < 100; i++)
                    {
                        rows.Add(new Scratch
                        {
                            Name = "row" + i,
                            Qty = i,
                            Flag = false,
                            Created = new DateTime(2026, 1, 1)
                        });
                    }

                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(rows)
                        .Execute();

                    List<Scratch> loaded = db.From<Scratch>().Select(x => x).ToList();

                    int audited = 0;
                    db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                    {
                        audited++;
                        if (string.Equals(e.Column.ColumnName, "qty", StringComparison.OrdinalIgnoreCase))
                        {
                            e.NewValue = 777m;
                        }
                    };

                    var builder = db.Update<Scratch>().Set(x => x.Qty);
                    if (bulkThreshold > 0)
                    {
                        builder = builder.BulkThreshold(bulkThreshold);
                    }

                    builder.Values(loaded).Execute();

                    // 100 行 × 1 个 SET 列 ⇒ 恰好 100 次（" + label + " 通道）。
                    Assert.Equal(100, audited);

                    // 审计值必须落库（修复前 L3 会留下原值）。
                    List<Scratch> stored = db.From<Scratch>().Select(x => x).ToList();
                    for (int i = 0; i < stored.Count; i++)
                    {
                        Assert.Equal(777m, stored[i].Qty);
                    }

                    // D124：审计**不回写调用方实体**（改 POCO 是隐藏副作用）。
                    Assert.Equal(0m, loaded[0].Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
