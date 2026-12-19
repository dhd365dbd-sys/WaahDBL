using System;
using System.Collections.Generic;
using System.Data;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>按连接串缓存的路由连接必须有上限</b>（P40）。
    /// <para>
    /// <b>缺陷形态</b>：<c>WaahDBLContext._routedConnections</c> 是个没有上限的
    /// <c>Dictionary&lt;string, DbConnection&gt;</c>。分库场景下 <c>db.SetRoute(...)</c> 可以在同一个
    /// Context 上切换任意多个库，<b>每切一个就缓存一条已打开的连接</b>，直到 Context 释放才回收。
    /// 长生命周期的 Context（后台作业、常驻 worker）依次跑过几百个租户之后，
    /// 就攒下几百条打开着的连接 —— 连接池被慢慢吃干，而且看不出是谁占的。
    /// </para>
    /// <para>
    /// <b>改法</b>：<see cref="WaahDBLOptions.MaxRoutedConnections"/>（默认 8），按 <b>LRU</b> 淘汰，
    /// 淘汰时把驱动连接一起 Dispose（否则"淘汰"只是从字典里删掉引用，连接照样开着 —— 那等于没修）。
    /// </para>
    /// </summary>
    public class RoutedConnectionCacheTests
    {
        /// <summary>每次决策都返回<b>不同</b>连接串的策略（模拟「一个 Context 依次跑过很多库」）。</summary>
        private sealed class ManyTargetsPolicy : RoutingPolicyBase
        {
            internal int Calls;

            /// <summary>true = 每次都换连接串；false = 永远同一个串（测缓存命中）。</summary>
            internal bool VaryTargets = true;

            /// <summary>非 null 时用它当连接串（LRU 用例按名字驱动，需要精确控制顺序）。</summary>
            internal string NextConnectionString;

            protected override string ResolveGroup(object route)
            {
                return "A";
            }

            protected override RouteDecision ResolveCore(
                RouteRequest request, object route, WriteCluster cluster)
            {
                Calls++;

                string cs = NextConnectionString
                    ?? (VaryTargets
                        ? "cs-" + Calls.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : "cs-fixed");

                return new RouteDecision(cs, "T" + Calls.ToString(System.Globalization.CultureInfo.InvariantCulture), true);
            }
        }

        private sealed class Observed
        {
            internal readonly List<FakeConnection> Created = new List<FakeConnection>();
            internal readonly List<string> ConnectionStrings = new List<string>();
        }

        private static WaahDBLContext CreateContext(
            ManyTargetsPolicy policy, Observed observed, int maxRoutedConnections)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.RoutingPolicy = policy;
            options.MaxRoutedConnections = maxRoutedConnections;
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                observed.Created.Add(connection);
                observed.ConnectionStrings.Add(cs);
                return connection;
            };

            WaahDBLContext db = new WaahDBLContext(options);
            db.SetRoute("scope");   // 不设路由 → 策略不参与，走 ConnectionString
            return db;
        }

        private static void ReadOnce(WaahDBLContext db)
        {
            // 一条普通读：路由到策略给的连接串上执行（假连接返回空结果集）。
            db.From<OrderProbe>("o").ToList();
        }

        private static int CountDisposed(Observed observed)
        {
            int n = 0;
            for (int i = 0; i < observed.Created.Count; i++)
            {
                if (observed.Created[i].DisposeCount > 0)
                {
                    n++;
                }
            }

            return n;
        }

        /// <summary>
        /// <b>超过上限就淘汰，且被淘汰的连接必须被 Dispose</b>：上限 2、跑 5 个不同的库 ⇒
        /// 建 5 条、其中 3 条已被释放（只留最近 2 条）。
        /// <para>
        /// 「被释放」这一点是这条用例的重点：只从字典里删引用、不 Dispose，
        /// 连接仍然开着，等于把泄漏换了个地方藏。
        /// </para>
        /// </summary>
        [Fact]
        public void 超过上限_按LRU淘汰并释放连接()
        {
            ManyTargetsPolicy policy = new ManyTargetsPolicy();
            policy.Define(new WriteCluster("A", "A写主", new NamedConnection("A从1", "A-r1")));

            Observed observed = new Observed();

            using (WaahDBLContext db = CreateContext(policy, observed, 2))
            {
                for (int i = 0; i < 5; i++)
                {
                    ReadOnce(db);
                }

                Assert.Equal(5, observed.Created.Count);
                Assert.Equal(3, CountDisposed(observed));   // 5 - 上限 2
                Assert.Equal("T5", db.LastTargetName);      // 最后一次用的是第 5 个目标
            }
        }

        /// <summary>
        /// <b>上限内不淘汰</b>：5 个库、上限 8 ⇒ 一条都不释放（缓存仍然有用）。
        /// </summary>
        [Fact]
        public void 未超上限_一条都不释放()
        {
            ManyTargetsPolicy policy = new ManyTargetsPolicy();
            policy.Define(new WriteCluster("A", "A写主", new NamedConnection("A从1", "A-r1")));

            Observed observed = new Observed();

            using (WaahDBLContext db = CreateContext(policy, observed, 8))
            {
                for (int i = 0; i < 5; i++)
                {
                    ReadOnce(db);
                }

                Assert.Equal(5, observed.Created.Count);
                Assert.Equal(0, CountDisposed(observed));
            }
        }

        /// <summary>
        /// <b>同一个连接串复用一条连接</b>：这是缓存存在的理由，加了上限不能把它弄坏
        /// （上限只淘汰"不用的"，不是每次都重建）。
        /// </summary>
        [Fact]
        public void 同一目标_复用同一条连接()
        {
            ManyTargetsPolicy policy = new ManyTargetsPolicy();
            policy.VaryTargets = false;
            policy.Define(new WriteCluster("A", "A写主", new NamedConnection("A从1", "A-r1")));

            Observed observed = new Observed();

            using (WaahDBLContext db = CreateContext(policy, observed, 2))
            {
                for (int i = 0; i < 4; i++)
                {
                    ReadOnce(db);
                }

                Assert.Single(observed.Created);
                Assert.Equal(0, CountDisposed(observed));
            }
        }

        /// <summary>
        /// <b>LRU 淘汰的是「最久没用过」的那条，不是最早建的那条</b>。
        /// <para>
        /// 场景：上限 2，依次访问 A、B，然后<b>再访问一次 A</b>（A 变成最近用过），再访问 C ——
        /// 被淘汰的应当是 <b>B</b>。用「按创建顺序淘汰」的实现会淘汰 A，这条能区分两者。
        /// </para>
        /// </summary>
        [Fact]
        public void 淘汰最久未使用_而不是最早创建()
        {
            ManyTargetsPolicy policy = new ManyTargetsPolicy();
            policy.Define(new WriteCluster("A", "A写主", new NamedConnection("A从1", "A-r1")));

            Observed observed = new Observed();

            using (WaahDBLContext db = CreateContext(policy, observed, 2))
            {
                // 手动驱动：用 3 个固定目标，顺序 A → B → A → C。
                const string CsA = "cs-A";
                const string CsB = "cs-B";
                const string CsC = "cs-C";

                // ① A：新建
                Assert.Equal(0, ReadVia(db, observed, policy, CsA));
                Assert.Single(observed.Created);

                // ② B：新建
                Assert.Equal(0, ReadVia(db, observed, policy, CsB));
                Assert.Equal(2, observed.Created.Count);

                // ③ 再访问 A：命中缓存（不新建）—— 同时把 A 变成「最近用过」
                Assert.Equal(1, ReadVia(db, observed, policy, CsA));
                Assert.Equal(2, observed.Created.Count);

                // 访问 CsC：超上限 ⇒ 淘汰最久未用的 CsB（不是 CsA）。
                ReadVia(db, observed, policy, CsC);
                Assert.Equal(3, observed.Created.Count);

                // 判据：CsA 那条连接<b>还活着</b>（DisposeCount == 0），CsB 那条已被释放。
                FakeConnection a = Find(observed, CsA);
                FakeConnection b = Find(observed, CsB);

                Assert.NotNull(a);
                Assert.NotNull(b);
                Assert.Equal(0, a.DisposeCount);   // A 是最近用过的，不该被淘汰
                Assert.Equal(1, b.DisposeCount);   // B 才是 LRU
            }
        }

        private static FakeConnection Find(Observed observed, string connectionString)
        {
            for (int i = 0; i < observed.ConnectionStrings.Count; i++)
            {
                if (string.Equals(observed.ConnectionStrings[i], connectionString, StringComparison.Ordinal))
                {
                    return observed.Created[i];
                }
            }

            return null;
        }

        /// <summary>
        /// <b>淘汰必须跳过「事务连接」</b>（P42）—— 路由模式下事务连接本身就是缓存里的一条
        /// （<c>BeginTransaction</c> → 按连接串取连接 → 缓存 → <c>_connection = connection</c>）。
        /// <para>
        /// <b>为什么必须跳过</b>：淘汰 = 对那条连接 <c>Dispose</c>，而真库上
        /// <c>Dispose</c> 一条<b>还有未提交事务</b>的连接会按驱动约定<b>回滚它</b> ——
        /// 用户的事务被无声回滚，事务内后续语句报「连接已关闭」。这不是性能损失，是数据丢失。
        /// </para>
        /// <para>
        /// ★ <b>这条用例的定位要说清楚</b>：在<b>当前</b>结构下它<b>拿不到红</b> ——
        /// 事务内所有语句都走 <c>PlanConnection</c> 第 ①级（Attached），期间<b>不会新建路由连接</b>，
        /// 而淘汰只发生在新建之前，所以"事务开着却触发淘汰"这个时序目前不存在。
        /// 但它钉的是<b>契约</b>：<c>IsEvictionProtected</c> 是对"谁在用这条连接"的唯一声明，
        /// 一旦有人把某条路径改成"事务内也走按串缓存"，这里会立刻抓住。
        /// 造压力的方式与真实场景一致（切 route 后发一条写），不依赖实现细节。
        /// </para>
        /// </summary>
        [Fact]
        public void 淘汰跳过事务连接()
        {
            ManyTargetsPolicy policy = new ManyTargetsPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A-r1", "A-r1-cs")));
            policy.Define(new WriteCluster("B", "B-writer", new NamedConnection("B-r1", "B-r1-cs")));

            // ★ 用集群名当路由上下文（ManyTargetsPolicy 的 ResolveGroup 恒返回 "A"，
            //   这里换成直接按串驱动，见下面的 NextConnectionString）。
            Observed observed = new Observed();

            using (WaahDBLContext db = CreateContext(policy, observed, 1))
            {
                policy.NextConnectionString = "A-writer";

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    // 事务连接 = 缓存里唯一的那条（上限 1）
                    Assert.Single(observed.Created);

                    // 制造淘汰压力：切到另一个目标并发一条语句
                    policy.NextConnectionString = "B-writer";
                    db.Ado.ExecuteSql("SELECT 1");

                    // ★ 关键：A（事务连接）一条都没被释放
                    Assert.Equal(0, Find(observed, "A-writer").DisposeCount);

                    tx.Commit();
                }
            }
        }

        /// <summary>用指定的连接串发一次读；返回这次是否命中了缓存（1 = 命中，0 = 新建）。</summary>
        private static int ReadVia(
            WaahDBLContext db, Observed observed, ManyTargetsPolicy policy, string connectionString)
        {
            int before = observed.Created.Count;

            // 借用策略的"下一次返回哪个串"：这里直接把 Calls 拨到目标串对应的序号上。
            // CsA/CsB/CsC 分别对应第 1/2/3 次 —— 但 A 的第二次访问要复用第 1 次的名字，
            // 所以按串内容决定：KnownTargets 里查得到就复用。
            policy.NextConnectionString = connectionString;

            ReadOnce(db);

            return observed.Created.Count == before ? 1 : 0;
        }
    }
}
