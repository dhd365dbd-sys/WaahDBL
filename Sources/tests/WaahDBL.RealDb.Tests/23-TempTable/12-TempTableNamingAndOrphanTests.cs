using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>自动命名的重名风险</b> 与 <b>崩溃残留清理</b> 这两件事的验证。
    /// <para>
    /// 前者是「多线程下会不会撞名」——撞名的后果不是报错，而是两个线程操作同一张表，
    /// 然后其中一个 <c>Drop</c> 掉它，另一个凭空消失。
    /// 后者是「上次崩溃留下的 GTT 会不会越堆越多，以及清理时会不会误伤活着的会话」。
    /// </para>
    /// <para>
    /// 本文件只碰<b>自己造的</b>临时表与 <c>TMP_ORPHAN*</c> 命名的裸 GTT，不碰任何其它用例的种子表。
    /// </para>
    /// </summary>
    public class TempTableNamingAndOrphanTests
    {
        // ───────────────────────── ③ 自动命名：多线程不重名 ─────────────────────────

        /// <summary>
        /// <b>8 个线程同时各建 3 张自动命名临时表 ⇒ 24 个名字互不相同，且各表数据互不串。</b>
        /// <para>
        /// 这条能抓两类问题：
        /// ① 名字生成不是确定唯一的（例如用随机数：数量一多就有生日碰撞，撞了以后两个线程
        /// 操作同一张表，其中一个 Drop 掉，另一个在后续语句里神秘失败）；
        /// ② 名字虽然不同、但方言映射把它们映射到一起（如 Oracle 截断长名字）。
        /// </para>
        /// <para>
        /// 每个线程用自己的 <c>WaahDBLContext</c>（Context 是单连接的，本来就不能跨线程共享）；
        /// 每张表插入<b>一条带自己名字的行</b>，读回来必须只有自己那一条 —— 这才能证明"表是各自的"。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 自动命名_多线程并发不重名(DbEngine engine)
        {
            const int ThreadCount = 8;
            const int PerThread = 3;
            const int Total = ThreadCount * PerThread;

            WithContext(engine, delegate(WaahDBLContext db)
            {
                string[] names = new string[Total];
                string[] mapped = new string[Total];
                bool[] dropped = new bool[Total];
                Exception[] errors = new Exception[ThreadCount];

                Task[] tasks = new Task[ThreadCount];
                for (int t = 0; t < ThreadCount; t++)
                {
                    int thread = t;
                    tasks[t] = Task.Run(delegate
                    {
                        try
                        {
                            using (WaahDBLContext own = RealDbTargets.CreateContext(engine))
                            {
                                for (int i = 0; i < PerThread; i++)
                                {
                                    int slot = thread * PerThread + i;
                                    TempTable<VerifyRow> hot = own.TempTable<VerifyRow>().Create();
                                    try
                                    {
                                        names[slot] = hot.LogicalName;
                                        mapped[slot] = hot.MappedName;

                                        own.InsertInto<VerifyRow>(hot).Values(new List<VerifyRow>
                                        {
                                            new VerifyRow { Id = 1, Name = hot.LogicalName }
                                        }).Execute();

                                        // 读回来必须只有自己那一行、值也是自己的名字。
                                        var rows = own.From<VerifyRow>(hot)
                                            .Select(r => new { r.Id, r.Name })
                                            .ToList();

                                        Assert.Single(rows);
                                        Assert.Equal(hot.LogicalName, rows[0].Name);
                                    }
                                    finally
                                    {
                                        hot.Drop();
                                        dropped[slot] = hot.IsDropped;
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            errors[thread] = ex;
                        }
                    });
                }

                Task.WaitAll(tasks);

                for (int t = 0; t < ThreadCount; t++)
                {
                    if (errors[t] != null)
                    {
                        throw new InvalidOperationException(
                            "线程 " + t + " 失败：" + errors[t], errors[t]);
                    }
                }

                // ① 名字必须两两不同 —— 这是「多线程不重名」的正面证据。
                Assert.Equal(Total, names.Distinct(StringComparer.Ordinal).Count());

                // ② 方言映射后也必须两两不同（防"逻辑名不同、映射后撞在一起"）。
                Assert.Equal(Total, mapped.Distinct(StringComparer.Ordinal).Count());

                // ③ 自动名的形态：tmp_ + 36 进制，短且可读。
                Assert.All(names, delegate(string n)
                {
                    Assert.StartsWith("tmp_", n);
                    Assert.InRange(n.Length, 5, 16);
                });

                // ④ 每个都真的被 Drop 掉了（线程内 finally 里 Drop 的）。
                Assert.All(dropped, delegate(bool ok) { Assert.True(ok); });
            });
        }

        // ───────────────────────── ② 同名二次创建：跨库行为固定 ─────────────────────────

        /// <summary>
        /// <b>同一逻辑名建两次：Oracle 得到两张不同的表，其余四库报「已存在」。</b>
        /// <para>
        /// 这是个<b>刻意的方言差异</b>，值得钉死而不是"修掉"：Oracle 的 GTT 是 schema 里的持久
        /// 对象，无法做到会话级同名隔离，所以映射时加了 8 位随机后缀 —— 于是同名两次 <c>Create</c>
        /// 得到的是两张互不相干的表（而不是报错）。其余四库的临时表本身就在会话作用域里，
        /// 同名再建必然冲突。
        /// </para>
        /// <para>
        /// 用例的第二个目的是保证<b>失败不留伤口</b>：四库上第二次 Create 抛了之后，第一张表
        /// 必须仍然可用、数据仍在。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 同名二次创建_跨库行为固定(DbEngine engine)
        {
            WithContext(engine, delegate(WaahDBLContext db)
            {
                using (TempTable<VerifyRow> first = db.TempTable<VerifyRow>("dup_name").Create())
                {
                    db.InsertInto<VerifyRow>(first).Values(new List<VerifyRow>
                    {
                        new VerifyRow { Id = 1, Name = "FIRST" }
                    }).Execute();

                    if (engine == DbEngine.Oracle)
                    {
                        // Oracle：不会冲突 —— 随机后缀让两次建表落到两个不同的物理名上。
                        using (TempTable<VerifyRow> second = db.TempTable<VerifyRow>("dup_name").Create())
                        {
                            Assert.NotEqual(first.MappedName, second.MappedName);

                            db.InsertInto<VerifyRow>(second).Values(new List<VerifyRow>
                            {
                                new VerifyRow { Id = 1, Name = "SECOND" }
                            }).Execute();

                            // 两张表各自独立：各读到各的。
                            Assert.Equal("FIRST", db.From<VerifyRow>(first)
                                .Where(r => r.Id == 1).Select(r => r.Name).First());
                            Assert.Equal("SECOND", db.From<VerifyRow>(second)
                                .Where(r => r.Id == 1).Select(r => r.Name).First());
                        }
                    }
                    else
                    {
                        // 其余四库：第二次建表必须失败（表名在会话内已占用）。
                        Assert.ThrowsAny<Exception>(delegate
                        {
                            db.TempTable<VerifyRow>("dup_name").Create().Dispose();
                        });
                    }

                    // ★ 不管走哪条路，第一张表都必须毫发无伤。
                    Assert.False(first.IsDropped);
                    Assert.Equal("FIRST", db.From<VerifyRow>(first)
                        .Where(r => r.Id == 1).Select(r => r.Name).First());
                }
            });
        }

        // ───────────────────────── ① 残留清理 ─────────────────────────

        /// <summary>
        /// <b>没有残留时返回 0，而且不会误删任何东西</b>（顺带钉住两条拒绝条件）。
        /// <para>
        /// 三个断言各有意义：返回值 0 说明没乱删；负阈值必须抛（否则「清理」会变成
        /// 「把刚建出来、正在用的表也扫掉」）；事务内必须抛（Oracle 的 DROP 是 DDL，会隐式提交）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 残留清理_没有残留时返回0(DbEngine engine)
        {
            WithContext(engine, delegate(WaahDBLContext db)
            {
                // 阈值一天：本用例刚造的东西一个都不该匹配。
                Assert.Equal(0, db.DropOrphanTempTables(TimeSpan.FromDays(1)));

                // 负阈值 ⇒ 拒绝（等于「把所有 TMP_ 表都当残留」）。
                Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.DropOrphanTempTables(TimeSpan.FromSeconds(-1));
                });

                // 事务内 ⇒ 拒绝（否则会隐式提交用户事务 / 或被回滚）。
                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    Assert.Throws<InvalidOperationException>(delegate
                    {
                        db.DropOrphanTempTables(TimeSpan.Zero);
                    });

                    tx.Rollback();
                }

                // 做完这些，自己的表照旧能用。
                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>().Create())
                {
                    db.InsertInto<VerifyRow>(hot).Values(new List<VerifyRow>
                    {
                        new VerifyRow { Id = 7, Name = "STILL-OK" }
                    }).Execute();

                    Assert.Equal("STILL-OK", db.From<VerifyRow>(hot)
                        .Where(r => r.Id == 7).Select(r => r.Name).First());
                }
            });
        }

        /// <summary>
        /// <b>Oracle 专属：别的会话"崩溃"留下的 GTT 能被清掉。</b>
        /// <para>
        /// 用裸 DDL 造一张 <c>TMP_ORPHPROBE_&lt;8 位十六进制&gt;</c> 并插入数据，
        /// 然后把造它的连接关掉（模拟进程被杀：表和数据都留在库里），
        /// 再在新会话里执行清理 —— 表应当消失。
        /// </para>
        /// </summary>
        [Fact]
        public void 残留清理_清掉崩溃会话留下的GTT()
        {
            string name = "TMP_ORPHPROBE_" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
            string q = "\"" + name + "\"";

            try
            {
                // ① 模拟一个随后被强杀的会话：建表 + 写数据，然后直接关连接，不做任何清理。
                using (WaahDBLContext crashed = RealDbTargets.CreateContext(DbEngine.Oracle))
                {
                    crashed.Ado.ExecuteSql("CREATE GLOBAL TEMPORARY TABLE " + q
                        + " (\"id\" NUMBER(10)) ON COMMIT PRESERVE ROWS");
                    crashed.Ado.ExecuteSql("INSERT INTO " + q + " (\"id\") VALUES (1)");
                }

                using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
                {
                    Assert.True(ExistsInUserTables(db, name), "前置条件：裸 DDL 建出的 GTT 应当留在库里");

                    // ② 清理（阈值 0：连「刚刚创建」的也纳入 —— 本用例只造了这一张）。
                    int dropped = db.DropOrphanTempTables(TimeSpan.Zero);

                    Assert.True(dropped >= 1, "至少应当清掉刚造的那张残表，实际 " + dropped);
                    Assert.False(ExistsInUserTables(db, name), "清理后这张 GTT 必须消失");

                    // ③ 重复调用是幂等的：**我们这张**已经没了。
                    //    ★ 不能断言「返回 0」（P37 修的一个脆弱断言）：DropOrphanTempTables 是
                    //    **全局**操作（清掉当前 schema 里所有 GTT），而本类的用例与其他临时表用例
                    //    不在一个 xUnit collection 里、会并行跑 —— 另一条用例刚好新建了 GTT，
                    //    这里就会数到它、断言失败。计数不属于本用例的契约，存在性才是。
                    Assert.False(ExistsInUserTables(db, name), "重复清理后这张 GTT 仍必须不存在");

                    int droppedAgain = db.DropOrphanTempTables(TimeSpan.Zero);
                    Assert.True(droppedAgain >= 0, "重复清理不应抛异常");
                }
            }
            finally
            {
                // 兜底（用例中途失败时别留垃圾）。
                using (WaahDBLContext cleanup = RealDbTargets.CreateContext(DbEngine.Oracle))
                {
                    try
                    {
                        cleanup.Ado.ExecuteSql("DROP TABLE " + q);
                    }
                    catch
                    {
                    }
                }
            }
        }

        /// <summary>
        /// <b>Oracle 专属：本进程里活着的临时表（哪怕是空表）不会被清理误杀。</b>
        /// <para>
        /// 这条补的是上一条的空档：数据库只能挡住「<b>有数据</b>的 GTT」（<c>ORA-14452</c>），
        /// <b>空表挡不住</b> —— 而"刚建好还没灌数"的临时表恰好是空表。
        /// 所以核心层维护了一份「进程级活表名册」，清理前把名单里的名字全部跳过。
        /// </para>
        /// <para>
        /// 断言看三件事：表还在（没被删）、还能写、还能读回自己写的那行 ——
        /// 少了名册，这条会在「清理返回 1、表消失」时变红。
        /// </para>
        /// </summary>
        [Fact]
        public void 残留清理_本进程活着的空表不会被误杀()
        {
            using (WaahDBLContext owner = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                using (TempTable<VerifyRow> hot = owner.TempTable<VerifyRow>("orph_live_empty").Create())
                {
                    // 空表：数据库层面挡不住 DROP，只能靠"活表名册"。
                    Assert.Equal(0L, owner.From<VerifyRow>(hot).Count());

                    using (WaahDBLContext cleaner = RealDbTargets.CreateContext(DbEngine.Oracle))
                    {
                        cleaner.DropOrphanTempTables(TimeSpan.Zero);

                        Assert.True(ExistsInUserTables(cleaner, hot.MappedName),
                            "本进程活着的临时表不该被清理删掉：" + hot.MappedName);
                    }

                    // 表还得能用：写进去、读回来。
                    owner.InsertInto<VerifyRow>(hot).Values(new List<VerifyRow>
                    {
                        new VerifyRow { Id = 9, Name = "ALIVE" }
                    }).Execute();

                    Assert.Equal("ALIVE", owner.From<VerifyRow>(hot)
                        .Where(r => r.Id == 9).Select(r => r.Name).First());
                }
            }
        }

        /// <summary>Oracle 专属：活着的会话在用同一张表时，清理必须放弃，而且不能把它的数据清掉。</summary>
        /// <para>
        /// 这条守的是探针里发现的那个坑：对被别的会话<b>正在使用</b>的 GTT，
        /// <c>TRUNCATE</c> <b>会成功</b>（数据被清空），只有 <c>DROP</c> 会被 <c>ORA-14452</c> 挡住。
        /// 所以实现里绝不能"先 TRUNCATE 再 DROP"—— 本用例断言 A 会话的数据<b>一条不少</b>。
        /// </para>
        /// </summary>
        [Fact]
        public void 残留清理_活会话的表不会被清掉且数据不丢()
        {
            string name = "TMP_ORPHLIVE_" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
            string q = "\"" + name + "\"";

            using (WaahDBLContext owner = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                owner.Ado.ExecuteSql("CREATE GLOBAL TEMPORARY TABLE " + q
                    + " (\"id\" NUMBER(10)) ON COMMIT PRESERVE ROWS");
                owner.Ado.ExecuteSql("INSERT INTO " + q + " (\"id\") VALUES (1)");
                owner.Ado.ExecuteSql("INSERT INTO " + q + " (\"id\") VALUES (2)");

                using (WaahDBLContext cleaner = RealDbTargets.CreateContext(DbEngine.Oracle))
                {
                    cleaner.DropOrphanTempTables(TimeSpan.Zero);

                    // 清不掉（被 ORA-14452 挡住）；返回值只统计真正删掉的，不包含这张。
                    Assert.True(ExistsInUserTables(cleaner, name), "活会话的表绝不能被删");

                    // ★ 原来这里是 `Assert.True(dropped >= 0)` —— 对 size_t/long 恒真，等于没写。
                    //   改成「再扫一遍必须一张都删不掉」：第一遍可能顺手清掉别的残表（与本用例无关），
                    //   第二遍若还能删掉，说明这张活表被计入/被误删了，或者清理不幂等。
                    int secondPass = cleaner.DropOrphanTempTables(TimeSpan.Zero);
                    Assert.Equal(0, secondPass);
                }

                // ★ 关键：数据必须一条不少（证明清理没有偷偷 TRUNCATE 过）。
                Assert.Equal(2, owner.Ado.SqlScalar<int>("SELECT COUNT(*) FROM " + q));

                try
                {
                    owner.Ado.ExecuteSql("TRUNCATE TABLE " + q);
                    owner.Ado.ExecuteSql("DROP TABLE " + q);
                }
                catch
                {
                }
            }
        }

        private static bool ExistsInUserTables(WaahDBLContext db, string name)
        {
            return db.Ado.SqlScalar<int>(
                "SELECT COUNT(*) FROM user_tables WHERE table_name = '" + name + "'") > 0;
        }

        // ───────────────────────── 辅助 ─────────────────────────

        /// <summary>
        /// 只开一个 Context 跑用例。
        /// <para>
        /// <b>刻意不建任何实体表</b>：本文件的用例全部只碰<b>自己造的临时表</b>与裸 GTT，
        /// 临时表的元数据来自类型特性、不需要库里有同名表。
        /// 早先这里建过一张一次性实体表，结果它在并行跑时会被库指纹用例数进去（瞬态表也算），
        /// 造成「全量跑偶发红、单跑全绿」—— 不建表就没有这个问题。
        /// </para>
        /// </summary>
        private static void WithContext(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                body(db);
            }
        }
    }
}
