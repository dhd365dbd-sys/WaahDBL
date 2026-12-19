using System;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <c>.DoNothing()</c>（冲突即跳过，D136）的<b>真库往返自证</b>。
    /// <para>
    /// 这一组要钉的<b>不是「SQL 能跑」</b>（五方言的金样已在 Dialect.Tests 里），而是
    /// 「冲突行<b>真的没被改写</b>」—— 这正是它与 <c>.OnlyUpdateWhenChanged()</c> 的分水岭：
    /// 后者仍走 UPDATE（加了过滤），触发器与自增照耗；前者根本不产生写入。
    /// 只看受影响行数分辨不出这两者（都是 0），所以必须<b>读回旧值</b>并同时证明「新键插进去了」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertDoNothingTests
    {
        /// <summary>
        /// 混批：已存在键（qty 想改成 99）+ 新键（seq=2）。
        /// <para>
        /// 断言四件事：① 总行数只 +1；② 已存在键的 qty / remark <b>都是原值</b>
        /// （remark 尤其重要 —— 若渲染成「冲突时更新」，它会被改成 should-not-write）；
        /// ③ 新键真插进去了且值正确；④ 受影响行数 = 1（只有那一次插入）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void DoNothing_冲突行不改写_新键正常插入(DbEngine engine)
        {
            WithScratch(engine, delegate(WaahDBLContext db)
            {
                // 种子两行（seq=1）。
                db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        new UpsertScratch { LotNo = "LOT-000001", Seq = 1, Qty = 10m, Remark = "seed" },
                        new UpsertScratch { LotNo = "LOT-000002", Seq = 1, Qty = 10m, Remark = "seed" }
                    })
                    .Execute();

                Assert.Equal(2L, db.From<UpsertScratch>().Count());

                UpsertResult result = db.Upsert<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        // 已存在键：这些值一个都不该落库。
                        new UpsertScratch { LotNo = "LOT-000001", Seq = 1, Qty = 99m, Remark = "should-not-write" },
                        // 新键：应当插入。
                        new UpsertScratch { LotNo = "LOT-000001", Seq = 2, Qty = 20m, Remark = "inserted" }
                    })
                    .DoNothing()
                    .Execute();

                // ① 只有新键那一行。
                Assert.Equal(3L, db.From<UpsertScratch>().Count());

                // ② 冲突行原样保留 —— 逐字段验，只验 qty 抓不到「remark 被覆盖」。
                UpsertScratch existing = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-000001" && x.Seq == 1)
                    .First();
                Assert.Equal(10m, existing.Qty);
                Assert.Equal("seed", existing.Remark);

                // ③ 新键真的写进去了（不是「跳过全生效、连插入也没了」）。
                UpsertScratch inserted = db.From<UpsertScratch>()
                    .Where(x => x.LotNo == "LOT-000001" && x.Seq == 2)
                    .First();
                Assert.Equal(20m, inserted.Qty);
                Assert.Equal("inserted", inserted.Remark);

                // ④ 受影响行数：四家 = 1（只数真插入的那行）。MySQL = 2 —— 它的驱动按
                //    "matched" 计数（同一次普通更新也报 2），被跳过的那行照样计入。
                Assert.Equal(engine == DbEngine.MySql ? 2 : 1, result.AffectedRows);
                Assert.False(result.WasFallback);
            });
        }

        /// <summary>
        /// <b>全部命中冲突 ⇒ 一行都不动、受影响行数 0</b>。
        /// <para>
        /// 这条同时是「DoNothing ≠ OnlyUpdateWhenChanged」的证据：后者在这种情况下也会执行 UPDATE
        /// （只是新旧相同不写），而这里连 UPDATE 分支都不存在 —— 表里没有触发器可验，
        /// 所以用「受影响行数 0 + 全表值未变」来钉住。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void DoNothing_全部冲突_值不变_受影响行数为零或一(DbEngine engine)
        {
            WithScratch(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        new UpsertScratch { LotNo = "LOT-000003", Seq = 1, Qty = 10m, Remark = "seed" }
                    })
                    .Execute();

                UpsertResult result = db.Upsert<UpsertScratch>()
                    .Values(new UpsertScratch[]
                    {
                        new UpsertScratch { LotNo = "LOT-000003", Seq = 1, Qty = 99m, Remark = "nope" }
                    })
                    .DoNothing()
                    .Execute();

                // 四家 0；MySQL 报 1 —— 它的 DoNothing 退化成同值 UPDATE，驱动按 matched 计数。
                // 这不是「写了值」的证据（值断言在下面），而是 MySQL 计数口径的既有差异。
                Assert.Equal(engine == DbEngine.MySql ? 1 : 0, result.AffectedRows);
                Assert.Equal(1L, db.From<UpsertScratch>().Count());

                UpsertScratch row = db.From<UpsertScratch>().First();
                Assert.Equal(10m, row.Qty);
                Assert.Equal("seed", row.Remark);
            });
        }

        /// <summary>
        /// <b>批内重复键：默认构建期抛；显式 <c>KeepFirst</c> 后五家都「先到先得」</b>。
        /// <para>
        /// 修 D137 之前这里是<b>方言分裂</b>：PG / SQLite / MySQL 逐行跳过（第一条赢），
        /// SQL Server / Oracle 报主键冲突（两条源行都 <c>NOT MATCHED</c> ⇒ 都 INSERT）。
        /// 现在重复键在<b>到达数据库之前</b>就按同一规则处理，五家结果一致且与 <c>BatchSize</c> 无关。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void DoNothing_同批重复键_默认抛_KeepFirst后五家一致(DbEngine engine)
        {
            WithScratch(engine, delegate(WaahDBLContext db)
            {
                UpsertScratch[] batch = new UpsertScratch[]
                {
                    new UpsertScratch { LotNo = "LOT-000009", Seq = 1, Qty = 11m, Remark = "first" },
                    new UpsertScratch { LotNo = "LOT-000009", Seq = 1, Qty = 22m, Remark = "second" }
                };

                // ① 默认：构建期抛，一行都不落。
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<UpsertScratch>().Values(batch).DoNothing().Execute();
                });
                Assert.Equal(0L, db.From<UpsertScratch>().Count());

                // ② 显式 KeepFirst：五家统一「先到先得」。
                UpsertResult result = db.Upsert<UpsertScratch>().Values(batch)
                    .DoNothing()
                    .Config(c => c.DuplicateKeys = DuplicateKeyBehavior.KeepFirst)
                    .Execute();

                Assert.Equal(1L, db.From<UpsertScratch>().Count());
                Assert.Equal(11m, db.From<UpsertScratch>().First().Qty);
                Assert.Equal("first", db.From<UpsertScratch>().First().Remark);
                Assert.Equal(1, result.SkippedDuplicateRows);
            });
        }

        /// <summary>
        /// <b>MySQL 专用：钉住这条方言限制 —— <c>DoNothing</c> 在 MySQL 上是「写同值」而不是「不写」</b>。
        /// <para>
        /// MySQL <b>没有</b> <c>DO NOTHING</c> / <c>ON CONFLICT</c>，只有两条路：
        /// <c>INSERT IGNORE</c> 或 <c>ON DUPLICATE KEY UPDATE 列 = 列</c>。本库取后者，因为真库实测
        /// <c>IGNORE</c> 会把「数据过长」也降级成 warning 并<b>真的写入被截断的行</b>
        /// （主键都被改写 —— 那是静默坏数据）。
        /// </para>
        /// <para>
        /// 代价就在这里：<b>值一个字节都不变，但确实发生了一次 UPDATE</b> —— 触发器会触发、自增会消耗。
        /// 读回数据永远看不出区别（两种写法值都一样），所以只能用 <c>AFTER UPDATE</c> 触发器当探针。
        /// 这条用例<b>故意断言「会触发」</b>，把限制摆在明面上；若将来 MySQL 支持了 <c>DO NOTHING</c>，
        /// 它会红，提醒回来改成 0。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySql_DoNothing是写同值_值不变但触发器会触发()
        {
            const string counterTable = "smoke_upsert_upd_cnt";
            const string triggerName = "trg_smoke_upsert_upd";

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                RealDbUpsertScratch.Drop(DbEngine.MySql, db);
                RealDbUpsertScratch.EnsureExists(DbEngine.MySql, db);

                string scratch = RealDbUpsertScratch.Rel(DbEngine.MySql);
                string counter = RealDbTargets.Rel(DbEngine.MySql, RealDbTargets.TestSchema, counterTable);

                try
                {
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + counter);
                    db.Ado.ExecuteSql("CREATE TABLE " + counter + " (`n` int NOT NULL)");
                    db.Ado.ExecuteSql("INSERT INTO " + counter + " (`n`) VALUES (0)");

                    db.Ado.ExecuteSql("DROP TRIGGER IF EXISTS `waahdbltest`.`" + triggerName + "`");
                    db.Ado.ExecuteSql(
                        "CREATE TRIGGER `waahdbltest`.`" + triggerName + "` AFTER UPDATE ON " + scratch
                        + " FOR EACH ROW UPDATE " + counter + " SET `n` = `n` + 1");

                    // 种一行。
                    db.InsertInto<UpsertScratch>()
                        .Values(new UpsertScratch[] { new UpsertScratch { LotNo = "LOT-TRG", Seq = 1, Qty = 10m, Remark = "seed" } })
                        .Execute();

                    // ① DoNothing 撞已存在键（还带了会把它改坏的值）⇒ 值必须不变。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-TRG", Seq = 1, Qty = 99m, Remark = "nope" })
                        .DoNothing()
                        .Execute();

                    UpsertScratch afterDoNothing = db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-TRG" && x.Seq == 1)
                        .First();
                    Assert.Equal(10m, afterDoNothing.Qty);
                    Assert.Equal("seed", afterDoNothing.Remark);

                    // ② 但触发器计数是 1：MySQL 上这是一次 UPDATE（方言限制，不是实现选择）。
                    Assert.Equal(1L, Convert.ToInt64(db.Ado.ExecuteScalar("SELECT `n` FROM " + counter)));

                    // ③ 对照：OnlyUpdateWhenChanged 真的改值 ⇒ 计数 +1、值也变。
                    db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch[] { new UpsertScratch { LotNo = "LOT-TRG", Seq = 1, Qty = 50m, Remark = "changed" } })
                        .OnlyUpdateWhenChanged()
                        .Config(c => c.Behavior = UnsupportedUpsertBehavior.Fallback)
                        .Execute();

                    Assert.Equal(2L, Convert.ToInt64(db.Ado.ExecuteScalar("SELECT `n` FROM " + counter)));
                    Assert.Equal(50m, db.From<UpsertScratch>()
                        .Where(x => x.LotNo == "LOT-TRG" && x.Seq == 1)
                        .Select(x => x.Qty)
                        .First());
                }
                finally
                {
                    Quietly(db, "DROP TRIGGER IF EXISTS `waahdbltest`.`" + triggerName + "`");
                    Quietly(db, "DROP TABLE IF EXISTS " + counter);
                    RealDbUpsertScratch.Drop(DbEngine.MySql, db);
                }
            }
        }

        private static void Quietly(WaahDBLContext db, string sql)
        {
            try
            {
                db.Ado.ExecuteSql(sql);
            }
            catch
            {
                // 清理失败不影响结论（真正的失败会在用例断言里体现）。
            }
        }

        /// <summary>干净起点 + 用完删表（与 <c>08-Upsert/01</c> 同一张 <c>smoke_upsert</c>，串行集合保证不互踩）。</summary>
        private static void WithScratch(DbEngine engine, Action<WaahDBLContext> body)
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
