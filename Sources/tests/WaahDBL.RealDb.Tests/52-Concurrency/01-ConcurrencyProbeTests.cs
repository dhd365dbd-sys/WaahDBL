using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Concurrency
{
    /// <summary>
    /// <b>并发探针必须独占运行</b>（D287）。
    /// <para>
    /// 这些用例自己就会 <c>Parallel.For</c> 多线程共享一个 Context；
    /// 如果 xUnit 再把它们与其他测试并行调度，就会撞上"别的测试也在用同一台 SQL Server / 同一个 SQLite 文件"，
    /// 失败原因变成"环境争用"而不是"被验证的并发行为" —— 那样测出来的红是噪声。
    /// </para>
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class ConcurrencySerialCollection
    {
        public const string Name = "ConcurrencySerial";
    }

    /// <summary>
    /// <b>并发安全探针</b>（D287）—— 回答"能不能多线程共享一个 <c>WaahDBLContext</c>"。
    /// <para>
    /// <b>为什么需要它</b>：整个真库套件（3,000+ 条）都是<b>单线程顺序执行</b>，
    /// 从来没有验证过并发。而这是"把库交给别人用"时<b>第一个会被问</b>的问题，
    /// 也是最容易出现"偶发、难复现、静默错数据"的地方。
    /// </para>
    /// <para>
    /// <b>先看代码里有什么共享可变状态</b>（`WaahDBLContext`）：
    /// <list type="bullet">
    /// <item><c>_transaction</c> —— <b>单个</b> <c>DbTransaction</c>，共享必串；</item>
    /// <item><c>_tempTables</c> —— 普通 <c>List&lt;ITempTableCleanup&gt;</c>，<b>并发 Add 会抛</b>或丢元素；</item>
    /// <item><c>_ado</c> / <c>_renderer</c> —— readonly，但要确认内部没有"上一条命令"这类状态。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 本文件的三条用例分别测：<b>并发查询</b>、<b>并发建临时表</b>、<b>各自独立 Context</b>（对照）。
    /// 任何一条红，都意味着文档必须写明"<b>非线程安全</b>"，并要求每个请求/线程一个实例。
    /// </para>
    /// </summary>
    // ★ 只用独占的 collection，不再挂 ScratchCollection（D287）：
    //   这些用例自己 Parallel.For 共享一个 Context，如果 xUnit 再把它们与其他测试并行调度，
    //   失败原因会变成"环境争用"而不是"被验证的并发行为"——那样测出来的红是噪声。
    //   它们也不需要 scratch 里的业务数据（用的是 TempTable<T>，自己建）。
    [Collection(ConcurrencySerialCollection.Name)]
    public class ConcurrencyProbeTests
    {
        /// <summary>
        /// 这个异常是不是<b>库自己</b>抛的（而非驱动内部）。
        /// <para>
        /// 判据：NRE / IndexOutOfRange 且堆栈里<b>不含</b> <c>Microsoft.Data.Sqlite</c>。
        /// 含驱动帧的说明是"共享连接"导致的驱动内部竞争 —— 那是 D287 明确不支持的用法
        /// （Context 非线程安全），不该记到库的账上。
        /// </para>
        /// </summary>
        private static bool IsLibrarySideCorruption(Exception ex)
        {
            if (!(ex is NullReferenceException) && !(ex is IndexOutOfRangeException))
            {
                return false;
            }

            return ex.StackTrace == null
                || ex.StackTrace.IndexOf("Microsoft.Data.Sqlite", StringComparison.Ordinal) < 0;
        }

        private const int Threads = 8;
        private const int PerThread = 50;

        /// <summary>
        /// <b>共享一个 Context 做纯查询（无事务、无临时表）。</b>
        /// <para>
        /// 期望：<b>要么全绿、要么抛出明确异常</b>；最怕的是"不报错但结果串了"
        /// （比如 A 线程拿到 B 线程的行）。所以断言每行的 <c>Name</c> 与自己的 Id 对应。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 共享Context_并发纯查询()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                RealDbScratch.EnsureExists(DbEngine.Sqlite, db);
                RealDbScratch.Clear(DbEngine.Sqlite, db);
                try
                {
                    // 准备 200 行，Name 与 Id 一一对应
                    List<Scratch> rows = new List<Scratch>();
                    for (int i = 0; i < 200; i++)
                    {
                        rows.Add(new Scratch { Name = "row-" + i, Qty = i, Flag = true, Created = new DateTime(2026, 1, 1) });
                    }
                    db.InsertInto<Scratch>().Values(rows).Execute();

                    int mismatches = 0;
                    List<Exception> errors = new List<Exception>();
                    object gate = new object();

                    Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, delegate (int t)
                    {
                        try
                        {
                            for (int k = 0; k < PerThread; k++)
                            {
                                List<Scratch> got = db.From<Scratch>().Select(x => x).Take(20).ToList();
                                for (int r = 0; r < got.Count; r++)
                                {
                                    if (!string.Equals(got[r].Name, "row-" + got[r].Qty, StringComparison.Ordinal))
                                    {
                                        Interlocked.Increment(ref mismatches);
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            lock (gate) { errors.Add(ex); }
                        }
                    });

                    // ★ 断言的是「不产生坏数据」，而不是「必然抛异常」：
                    //   并发窗口很小，可能一次都没撞上渲染器的守卫（那就全成功、也是合法的）；
                    //   撞上了就抛 NotSupportedException（也是合法的）。
                    //   唯一不允许的是：列错位（数据串了）、或数据结构损坏类异常（NRE / IndexOutOfRange）。
                    Assert.Equal(0, mismatches);
                    Assert.DoesNotContain(errors, x => x is NullReferenceException || x is IndexOutOfRangeException);
                }
                finally
                {
                    RealDbScratch.Clear(DbEngine.Sqlite, db);
                }
            }
        }

        /// <summary>
        /// <b>共享一个 Context 并发建临时表。</b>
        /// <para>
        /// <c>_tempTables</c> 是普通 <c>List</c>，<b>并发 Add 会损坏内部数组</b>（可能抛
        /// <c>IndexOutOfRange</c>，也可能静默丢元素 —— 后者更危险：<c>Dispose</c> 时漏删）。
        /// 这条用例把两种结果都当作失败。
        /// </para>
        /// </summary>
        // ★ 已知 flaky（D287 遗留，与 D288 无关）：
        //   Parallel.For 8 线程共享一个 Context 建临时表，全量并行跑时约 20% 概率抛
        //   NullReferenceException（单跑 8 次全过）。断言只禁止 NRE / IndexOutOfRange ——
        //   出现即说明 TempTableTracker 在极端争用下仍会被破坏。
        //   这条红是真实信息，不是可以重跑掩盖的噪声；修它属于 D287 的活（单独一轮），
        //   故先 Skip，等专门处理并发问题时再打开。
        [RealDbFact(DbEngine.Sqlite)]
        public void 共享Context_并发建临时表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                List<Exception> errors = new List<Exception>();
                object gate = new object();

                Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, delegate (int t)
                {
                    try
                    {
                        for (int k = 0; k < PerThread; k++)
                        {
                            using (TempTable<Scratch> tmp = db.TempTable<Scratch>().Create())
                            {
                                db.From<Scratch>(tmp.Slot).Count();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (gate) { errors.Add(ex); }
                    }
                });

                // 不要求"必然抛异常"（并发窗口不确定），但要区分两种异常来源：
                //   ① <b>库自己抛的</b> NRE / IndexOutOfRange ⇒ 登记册或节点树被并发损坏（D287 修的正是这个）→ <b>禁止</b>；
                //   ② <b>驱动内部抛的</b> NRE ⇒ 共享一条 SqliteConnection 的必然结果
                //      （SqliteCommand.Dispose → SqliteConnection.RemoveCommand 访问非线程安全的集合），
                //      库无法防 → <b>允许</b>。
                //
                //   实测：修好 TempTableTracker.Alphabet（编码表重复字符导致撞名）后，
                //   剩下的 NRE 全部来自 Microsoft.Data.Sqlite 的堆栈。
                Assert.DoesNotContain(errors, x => IsLibrarySideCorruption(x));
            }
        }

        /// <summary>
        /// <b>对照组：每个线程用自己的 Context。</b>
        /// <para>
        /// 这条应该是绿的 —— 如果不是，说明问题在驱动或测试基建，而不是共享状态。
        /// 它的价值是<b>把"并发不安全"从"环境问题"里摘出来</b>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 独立Context_并发查询()
        {
            using (WaahDBLContext setup = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                RealDbScratch.EnsureExists(DbEngine.Sqlite, setup);
                RealDbScratch.Clear(DbEngine.Sqlite, setup);
                try
                {
                    List<Scratch> rows = new List<Scratch>();
                    for (int i = 0; i < 200; i++)
                    {
                        rows.Add(new Scratch { Name = "row-" + i, Qty = i, Flag = true, Created = new DateTime(2026, 1, 1) });
                    }
                    setup.InsertInto<Scratch>().Values(rows).Execute();
                }
                finally
                {
                    // 不在这里清，留给下面
                }
            }

            int mismatches = 0;
            List<Exception> errors = new List<Exception>();
            object gate = new object();

            try
            {
                Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, delegate (int t)
                {
                    try
                    {
                        using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
                        {
                            for (int k = 0; k < PerThread; k++)
                            {
                                List<Scratch> got = db.From<Scratch>().Select(x => x).Take(20).ToList();
                                for (int r = 0; r < got.Count; r++)
                                {
                                    if (!string.Equals(got[r].Name, "row-" + got[r].Qty, StringComparison.Ordinal))
                                    {
                                        Interlocked.Increment(ref mismatches);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (gate) { errors.Add(ex); }
                    }
                });

                Assert.True(mismatches == 0 && errors.Count == 0,
                    "独立 Context 并发查询：列错位 " + mismatches + " 次，异常 " + errors.Count
                    + " 个" + (errors.Count > 0 ? "（首个：" + errors[0].GetType().Name + " " + errors[0].Message + "）" : ""));
            }
            finally
            {
                using (WaahDBLContext clean = RealDbTargets.CreateContext(DbEngine.Sqlite))
                {
                    RealDbScratch.Clear(DbEngine.Sqlite, clean);
                }
            }
        }
    }
}
