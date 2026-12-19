using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.Dialect.Tests.Routing
{
    /// <summary>
    /// <b>路由决策的纯函数测试</b>（D288 / P36 问题 3）。
    /// <para>
    /// <b>为什么放在 Dialect.Tests 而不是真库工程</b>（P37）：本文件不需要任何数据库，
    /// 放在 RealDb.Tests 里会让「不连库的纯逻辑用例」跟真库用例一起排队（真库一轮 2.5 分钟），
    /// 也容易被误认为需要连接串。Dialect.Tests 只引用 provider 程序集、从不打开连接。
    /// </para>
    /// <para>
    /// 直接断言 <c>PlanConnection</c> 的返回，<b>不建任何数据库连接</b> ——
    /// 这是把"6 级优先级"从 <c>EnsureConnection</c> 里抽出来的全部意义：
    /// 顺序错了，这里立刻红，不需要等到某个真库场景。
    /// </para>
    /// <para>
    /// <b>为什么不测"事务内"分支</b>：它需要真的开事务（要连接）。
    /// 那一层由 `22-FailurePathTests` 的集成用例覆盖。
    /// </para>
    /// </summary>
    // ───────────────────── 路由夹具（本文件自用） ─────────────────────
    // ★ 与 RealDb.Tests 的 53-ReadWriteSplit/02-RoutingPolicyTests.cs 里的同名夹具**各存一份**：
    //   跨工程共享要么 link 源文件 + 给真库工程 8 个文件加 using（噪声大），
    //   要么让两个测试工程互相引用（更糟）。这两个类型总共 15 行，
    //   而且 RoutingPolicyBase 一旦加抽象成员，两边都会编译失败（不会静默漂移）。

    /// <summary>按工厂分库（与真库工程的同名夹具语义相同）。</summary>
    public sealed class FactoryScope : RoutingScope
    {
        public string Factory { get; set; }
    }

    /// <summary>按工厂分库的策略 —— 只实现一个方法。</summary>
    public sealed class FactoryPolicy : RoutingPolicyBase<FactoryScope>
    {
        protected override string ResolveGroup(FactoryScope scope)
        {
            return scope.Factory;
        }
    }

    public class PlanConnectionTests
    {
        private static WaahDBLOptions BuildOptions(RoutingPolicyBase policy = null)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "main-cs";

            if (policy != null)
            {
                options.RoutingPolicy = policy;
            }

            // 不建连接 —— 本文件只测决策
            options.ConnectionFactory = delegate (string cs)
            {
                throw new InvalidOperationException("纯决策测试不应该建连接（请求了 " + cs + "）");
            };

            return options;
        }

        private static FactoryPolicy BuildPolicy()
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer",
                new NamedConnection("A从1", "A-r1"),
                new NamedConnection("A从2", "A-r2")));
            return policy;
        }

        // ── ⑥ 单库 ──────────────────────────────────────

        [Fact]
        public void 无策略_写_走Attached()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions()))
            {
                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Write, null, false);

                Assert.Equal(ConnectionPlan.PlanKind.Attached, plan.Kind);
                Assert.Null(plan.TargetName);
            }
        }

        [Fact]
        public void 无策略_读_仍走Attached_因为没配读串()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions()))
            {
                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, false);

                Assert.Equal(ConnectionPlan.PlanKind.Attached, plan.Kind);
            }
        }

        // ── ⑤ 读连接串 ─────────────────────────────────

        [Fact]
        public void 有读串_读_走Routed副本()
        {
            WaahDBLOptions options = BuildOptions();
            options.ReadConnectionString = "replica-cs";

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, false);

                Assert.Equal(ConnectionPlan.PlanKind.Routed, plan.Kind);
                Assert.Equal("replica-cs", plan.ConnectionString);
                Assert.Equal("replica", plan.TargetName);
                Assert.True(plan.IsReadOnly);
            }
        }

        [Fact]
        public void 有读串_写_仍走Attached主库()
        {
            WaahDBLOptions options = BuildOptions();
            options.ReadConnectionString = "replica-cs";

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Write, null, false);

                Assert.Equal(ConnectionPlan.PlanKind.Attached, plan.Kind);
            }
        }

        // ── ④ 路由策略 ─────────────────────────────────

        [Fact]
        public void 有策略_未SetRoute_走默认库并标记unrouted()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, false);

                Assert.Equal(ConnectionPlan.PlanKind.Routed, plan.Kind);
                Assert.Equal("main-cs", plan.ConnectionString);
                Assert.Equal("unrouted", plan.TargetName);
                Assert.False(plan.IsReadOnly);
            }
        }

        [Fact]
        public void 有策略_已SetRoute_读走副本()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, false);

                Assert.Equal(ConnectionPlan.PlanKind.Routed, plan.Kind);
                Assert.Contains("·A从", plan.TargetName);
                Assert.True(plan.IsReadOnly);
            }
        }

        [Fact]
        public void 有策略_已SetRoute_写走写主()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Write, null, false);

                Assert.Equal(ConnectionPlan.PlanKind.Routed, plan.Kind);
                Assert.Equal("A·写", plan.TargetName);
                Assert.False(plan.IsReadOnly);
            }
        }

        // ── ③ 显式覆盖 ─────────────────────────────────

        [Fact]
        public void UseMaster_读也走写主()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                ConnectionPlan plan = db.PlanConnection(
                    SqlCommandKind.Read, RouteOverride.Master, false);

                Assert.Equal("A·写", plan.TargetName);
                Assert.False(plan.IsReadOnly);
            }
        }

        [Fact]
        public void UseSlaver_写也走副本()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                ConnectionPlan plan = db.PlanConnection(
                    SqlCommandKind.Write, RouteOverride.Slaver, false);

                Assert.Contains("·A从", plan.TargetName);
                Assert.True(plan.IsReadOnly);
            }
        }

        [Fact]
        public void UseSlaver指定名字_走那个副本()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                ConnectionPlan plan = db.PlanConnection(
                    SqlCommandKind.Read, RouteOverride.NamedReader("A从2"), false);

                Assert.Equal("A·A从2", plan.TargetName);
                Assert.Equal("A-r2", plan.ConnectionString);
            }
        }

        [Fact]
        public void 无策略时UseSlaver指定名字_抛()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions()))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.PlanConnection(SqlCommandKind.Read, RouteOverride.NamedReader("x"), false);
                    });

                Assert.Contains("没有策略就没有", ex.Message);
            }
        }

        // ── ② 临时表（requirePrimary）──────────────────

        [Fact]
        public void 临时表_无视UseSlaver_仍走写主()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                // requirePrimary = true，即使传了 Slaver 覆盖
                ConnectionPlan plan = db.PlanConnection(
                    SqlCommandKind.Read, RouteOverride.Slaver, true);

                Assert.Equal("A·写", plan.TargetName);
                Assert.False(plan.IsReadOnly);
            }
        }

        [Fact]
        public void 临时表_无策略_走Attached()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions()))
            {
                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, true);

                Assert.Equal(ConnectionPlan.PlanKind.Attached, plan.Kind);
            }
        }

        // ── 顺序：requirePrimary 优先于 override ──────

        [Fact]
        public void 优先级_临时表高于覆盖()
        {
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                ConnectionPlan withOverride = db.PlanConnection(
                    SqlCommandKind.Read, RouteOverride.Slaver, false);
                ConnectionPlan withTemp = db.PlanConnection(
                    SqlCommandKind.Read, RouteOverride.Slaver, true);

                // 有覆盖 → 副本；加 requirePrimary → 强制主库
                Assert.True(withOverride.IsReadOnly);
                Assert.False(withTemp.IsReadOnly);
            }
        }

        // ── OnUnrouted = Throw（分库安全阀）────────────

        [Fact]
        public void Throw模式_未SetRoute_抛()
        {
            WaahDBLOptions options = BuildOptions(BuildPolicy());
            options.OnUnrouted = UnroutedBehavior.Throw;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.PlanConnection(SqlCommandKind.Read, null, false); });

                Assert.Contains("SetRoute", ex.Message);
                Assert.Contains("分库模式", ex.Message);
            }
        }

        [Fact]
        public void Throw模式_已SetRoute_正常()
        {
            WaahDBLOptions options = BuildOptions(BuildPolicy());
            options.OnUnrouted = UnroutedBehavior.Throw;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, false);

                Assert.Contains("·A从", plan.TargetName);
            }
        }

        [Fact]
        public void Throw模式_UseMaster未SetRoute_也抛()
        {
            WaahDBLOptions options = BuildOptions(BuildPolicy());
            options.OnUnrouted = UnroutedBehavior.Throw;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // UseMaster 走 PlanDefault(Write) → 同样命中 Throw
                Assert.Throws<InvalidOperationException>(
                    delegate { db.PlanConnection(SqlCommandKind.Read, RouteOverride.Master, false); });
            }
        }

        [Fact]
        public void Throw模式_不配策略时不受影响()
        {
            WaahDBLOptions options = BuildOptions();
            options.OnUnrouted = UnroutedBehavior.Throw;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 单库模式没有"路由上下文"这个概念 → 不该抛
                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, false);

                Assert.Equal(ConnectionPlan.PlanKind.Attached, plan.Kind);
            }
        }

        [Fact]
        public void 默认模式_未SetRoute_不抛走unrouted()
        {
            // 默认 UseDefaultDatabase（单库应用的便利）
            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy())))
            {
                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, false);

                Assert.Equal("unrouted", plan.TargetName);
            }
        }

        // ── 顺序：策略高于读串 ─────────────────────────

        [Fact]
        public void 优先级_策略高于读串()
        {
            WaahDBLOptions options = BuildOptions(BuildPolicy());
            options.ReadConnectionString = "replica-cs";   // 同时配了读串

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                ConnectionPlan plan = db.PlanConnection(SqlCommandKind.Read, null, false);

                // 策略优先 → 走 A 的副本，不是 ReadConnectionString
                Assert.Contains("·A从", plan.TargetName);
                Assert.NotEqual("replica-cs", plan.ConnectionString);
            }
        }
    }
}
