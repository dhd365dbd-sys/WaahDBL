using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.UpdateDeleteValues
{
    /// <summary>
    /// <b>Update/Delete 实体直传批量（V74）真库冒烟测试</b>。
    /// <para>
    /// 收敛替代原 BulkUpdate/BulkDelete：<c>db.Update&lt;Scratch&gt;().Set(x =&gt; x.Qty).Values(rows).Execute()</c>
    /// 按主键逐行 UPDATE；<c>db.Delete&lt;Scratch&gt;().Values(rows).Execute()</c> 按主键逐行 DELETE。
    /// </para>
    /// <para>
    /// 核心命题：
    /// ① 多条记录在<b>一个事务</b>里原子生效（自动开事务 + 复用活动事务）；
    /// ② 按主键定位正确，不误伤非目标行；
    /// ③ 单条与多条语义一致。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BasicTests
    {
        /// <summary>插入 N 行，返回带主键的实体（id 由数据库回填）。</summary>
        private static List<Scratch> SeedRows(WaahDBLContext db, int count, decimal baseQty)
        {
            List<Scratch> seeded = new List<Scratch>(count);
            for (int i = 0; i < count; i++)
            {
                Scratch row = new Scratch
                {
                    Name = "bulk" + i,
                    Qty = baseQty + i,
                    Flag = i % 2 == 0,
                    Created = new DateTime(2026, 1, 2, 3, 4, 5)
                };

                // 用 OUTPUT/RETURNING 拿回自增主键（MySQL/Oracle 无 RETURNING，退回按 name 反查）。
                seeded.Add(row);
            }

            db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(seeded)
                .Execute();

            // 反查回填主键，保证后续按主键定位用的 id 正确。
            return seeded
                .Select(r => DmlRoundTrip.FindByName(db, r.Name))
                .Where(r => r != null)
                .ToList();
        }

        /// <summary>
        /// <b><c>Set</c> 与 <c>Values</c> 的调用顺序无关</b>：两种写法必须产出同一批 SQL、同一批值。
        /// <para>
        /// <b>为什么要这条用例</b>：截至 2026-12-05，全仓 25 处实体批量 Update <b>全部</b>写成
        /// <c>.Set(x =&gt; x.Col).Values(rows)</c>，<c>.Values(rows).Set(…)</c> <b>一处都没有</b>——
        /// 正确性靠的是「两个方法都只往 builder 里累积、真正取列发生在 <c>Execute → RenderChunk</c>」
        /// 这个实现细节，而<b>没有任何用例把它钉住</b>。若将来有人给 <c>Values</c> 加一句
        /// 「立刻校验列清单非空」（很自然的早期失败优化），反向顺序会当场抛错，
        /// 而其余 25 处用例<b>全绿</b>，无法发现它。
        /// </para>
        /// <para>
        /// <b>写法是成对的（P-15）</b>：同一份种子、同一批目标值，先在全新的两张表上各跑一种顺序，
        /// 再把「影响行数 + 逐行落库值」拼成字符串逐字比对 —— 只断言 <c>updated == 2</c>
        /// 抓不到「SET 段渲染成空」或「值串到别的主键上」。
        /// </para>
        /// <para>
        /// <b>为什么要在两次 <c>WithScratch</c> 里各建一次表</b>：第二种顺序必须从同一份初值出发，
        /// 否则第一次的写入会让第二次变成「改自己刚写的值」，比对失去意义。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多条更新_Set与Values顺序无关(DbEngine engine)
        {
            // Set 在前（仓里唯一的主流写法）。
            string setFirst = WithScratch(engine, db =>
            {
                List<Scratch> rows = SeedRows(db, 2, 10m);
                rows[0].Qty = 111m;
                rows[1].Qty = 222m;

                int updated = db.Update<Scratch>()
                    .Set(x => x.Qty)
                    .Values(rows)
                    .Execute();

                return updated + "|" + Quantities(db);
            });

            // Values 在前（此前零覆盖的写法）。
            string valuesFirst = WithScratch(engine, db =>
            {
                List<Scratch> rows = SeedRows(db, 2, 10m);
                rows[0].Qty = 111m;
                rows[1].Qty = 222m;

                int updated = db.Update<Scratch>()
                    .Values(rows)
                    .Set(x => x.Qty)
                    .Execute();

                return updated + "|" + Quantities(db);
            });

            // 先钉住绝对值：两种顺序都真的把两行改成了 111 / 222（不是「都错成一样」）。
            Assert.Equal("2|111,222", setFirst);
            Assert.Equal(setFirst, valuesFirst);
        }

        /// <summary>
        /// 多条 UPDATE：每条按主键定位、值取各自行对象；单次 Execute 内所有行原子生效。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多条更新_按主键逐行_值取各自行对象(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 3, 10m);

                    // 每行 Qty 改成各自不同的值。
                    rows[0].Qty = 100m;
                    rows[1].Qty = 200m;
                    rows[2].Qty = 300m;

                    int updated = db.Update<Scratch>()
                        .Set(x => x.Qty)
                        .Values(rows)
                        .Execute();

                    Assert.Equal(3, updated);

                    // 三行都按各自 id 更新到位。
                    Assert.Equal(100m, DmlRoundTrip.FindByName(db, "bulk0").Qty);
                    Assert.Equal(200m, DmlRoundTrip.FindByName(db, "bulk1").Qty);
                    Assert.Equal(300m, DmlRoundTrip.FindByName(db, "bulk2").Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 多条 UPDATE 不误伤非目标行：更新其中 2 行，第 3 行（不在 Values 里）保持不变。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多条更新_只命中传入行_不误伤其他行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 3, 10m);

                    // 只更新前两行。
                    rows[0].Qty = 111m;
                    rows[1].Qty = 222m;

                    int updated = db.Update<Scratch>()
                        .Set(x => x.Qty)
                        .Values(rows.Take(2).ToList())
                        .Execute();

                    Assert.Equal(2, updated);
                    Assert.Equal(111m, DmlRoundTrip.FindByName(db, "bulk0").Qty);
                    Assert.Equal(222m, DmlRoundTrip.FindByName(db, "bulk1").Qty);
                    // 第 3 行原值不变。
                    Assert.Equal(12m, DmlRoundTrip.FindByName(db, "bulk2").Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 单条 UPDATE：实体直传单条，与常规 Set+Where 语义一致。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 单条更新_实体直传(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 1, 10m);
                    rows[0].Qty = 42m;

                    int updated = db.Update<Scratch>()
                        .Set(x => x.Qty)
                        .Values(rows[0])
                        .Execute();

                    Assert.Equal(1, updated);
                    Assert.Equal(42m, DmlRoundTrip.FindByName(db, "bulk0").Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 多条 DELETE：按主键逐行删除，只删传入行。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多条删除_按主键逐行_只删传入行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 3, 10m);

                    // 删除前两行。
                    int deleted = db.Delete<Scratch>()
                        .Values(rows.Take(2).ToList())
                        .Execute();

                    Assert.Equal(2, deleted);

                    Assert.Null(DmlRoundTrip.FindByName(db, "bulk0"));
                    Assert.Null(DmlRoundTrip.FindByName(db, "bulk1"));
                    // 第 3 行仍在。
                    Assert.NotNull(DmlRoundTrip.FindByName(db, "bulk2"));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 单条 DELETE：实体直传单条删除。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 单条删除_实体直传(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 2, 10m);

                    int deleted = db.Delete<Scratch>()
                        .Values(rows[0])
                        .Execute();

                    Assert.Equal(1, deleted);
                    Assert.Null(DmlRoundTrip.FindByName(db, "bulk0"));
                    Assert.NotNull(DmlRoundTrip.FindByName(db, "bulk1"));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 多条 UPDATE 复用活动事务：调用方开事务 → 批量更新 → 回滚，数据全部还原。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多条更新_复用活动事务_回滚全部还原(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 3, 10m);

                    using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        rows[0].Qty = 500m;
                        rows[1].Qty = 600m;
                        rows[2].Qty = 700m;

                        int updated = db.Update<Scratch>()
                            .Set(x => x.Qty)
                            .Values(rows)
                            .Execute();

                        Assert.Equal(3, updated);
                        tx.Rollback();
                    }

                    // 回滚后全部还原。
                    Assert.Equal(10m, DmlRoundTrip.FindByName(db, "bulk0").Qty);
                    Assert.Equal(11m, DmlRoundTrip.FindByName(db, "bulk1").Qty);
                    Assert.Equal(12m, DmlRoundTrip.FindByName(db, "bulk2").Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 多条 DELETE 复用活动事务：调用方开事务 → 批量删除 → 回滚，数据全部还原。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多条删除_复用活动事务_回滚全部还原(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    List<Scratch> rows = SeedRows(db, 3, 10m);

                    using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        int deleted = db.Delete<Scratch>()
                            .Values(rows)
                            .Execute();

                        Assert.Equal(3, deleted);
                        tx.Rollback();
                    }

                    // 回滚后三行都还在。
                    Assert.NotNull(DmlRoundTrip.FindByName(db, "bulk0"));
                    Assert.NotNull(DmlRoundTrip.FindByName(db, "bulk1"));
                    Assert.NotNull(DmlRoundTrip.FindByName(db, "bulk2"));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 在「干净的 <c>scratch</c> 表」上跑一段逻辑并取回它的结果字符串。
        /// <para>
        /// 与用例里内联的 <c>EnsureExists / Clear / try-finally</c> 同规，只是把「建表 → 清表 →
        /// 跑 → 无论成败都清表」这段重复骨架收口成一处：需要跑<b>两次同形状</b>的场景
        /// （同步/异步对比、两种调用顺序对比）时，两次的清表动作必须一模一样，
        /// 否则「第二次看到的是第一次的残留」这类错会被 misread 成被测行为不一致。
        /// </para>
        /// </summary>
        private static string WithScratch(DbEngine engine, Func<WaahDBLContext, string> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    return body(db);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 按 name 升序把 <c>bulk*</c> 行的 <c>Qty</c> 拍平成 <c>"111,222"</c>。
        /// <para>
        /// ★ 排序键用 <c>Name</c> 而不是 <c>Id</c>：<c>SeedRows</c> 的主键是库端自增回填的，
        /// 五种方言的起始值/步长并不一致（Oracle 序列、SQLite rowid 各有一套），
        /// 按 Id 排会让期望值随方言漂移。name 是测试自己写死的 <c>bulk0..N</c>，跨库稳定。
        /// </para>
        /// <para>
        /// <c>0.##</c> 抹平方言间的 scale 差异（SQLite 小数是 REAL，读回可能是 <c>111.0</c>）。
        /// </para>
        /// </summary>
        private static string Quantities(WaahDBLContext db)
        {
            return string.Join(",", db.From<Scratch>()
                .Where(x => x.Name.StartsWith("bulk"))
                .Select(x => x)
                .OrderBy<Scratch>(x => new object[] { x.Name })
                .ToList()
                .Select(x => x.Qty.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
        }
    }
}
