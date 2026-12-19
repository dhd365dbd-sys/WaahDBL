using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    /// <summary>第 7 轮：<b>扩展点与诊断</b> —— 自定义 ResolveCore / Describe / 派生 scope / AOP。</summary>
    public class ExtensionPointTests
    {
        private const string SharedMemoryCs = "Data Source=file:extension_test?mode=memory&cache=shared";

        private static WaahDBLOptions BuildOptions(RoutingPolicyBase policy, List<SqliteConnection> created)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback-primary";
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate (string cs)
            {
                SqliteConnection c = new SqliteConnection(SharedMemoryCs);
                created.Add(c);
                return c;
            };
            return options;
        }

        // ── 1. 重写 ResolveCore：报表固定到专用副本 ──────

        private sealed class ReportFixedPolicy : RoutingPolicyBase<FactoryScope>
        {
            protected override string ResolveGroup(FactoryScope scope)
            {
                return scope.Factory;
            }

            protected override RouteDecision ResolveCore(
                RouteRequest request, object route, WriteCluster cluster)
            {
                // 所有读都固定到 "A从2"
                // ★ 这里原本还写了 `&& !request.InTransaction` —— 那个字段恒为 false
                //   （事务内的语句根本不会来问策略，PlanConnection 第 ① 级就短路了），
                //   已随 P40 从 RouteRequest 上删除。判 Kind 就够。
                if (request.Kind == SqlCommandKind.Read)
                {
                    NamedConnection reader = ReaderOf(cluster, "A从2");
                    return new RouteDecision(reader.ConnectionString, cluster.Name + "·" + reader.Name, true);
                }

                return base.ResolveCore(request, route, cluster);
            }
        }

        [Fact]
        public void 重写ResolveCore_读固定到指定副本()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            ReportFixedPolicy policy = new ReportFixedPolicy();
            policy.Define(new WriteCluster("A", "A-writer",
                new NamedConnection("A从1", "A-r1"),
                new NamedConnection("A从2", "A-r2")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 连读 3 次，都应该是 A从2（不走轮询）
                for (int i = 0; i < 3; i++)
                {
                    db.From<RwProbe>("p").ToList();
                    Assert.Equal("A·A从2", db.LastTargetName);
                }
            }
        }

        [Fact]
        public void 重写ResolveCore_不影响写路径()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            ReportFixedPolicy policy = new ReportFixedPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从2", "A-r2")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                db.Delete<RwProbe>().Where(x => x.Id < 0).Execute();
                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        // ── 2. RoutingScope.Describe ────────────────────

        [Fact]
        public void Describe_输出所有属性()
        {
            CustomerMachineScope scope = new CustomerMachineScope
            {
                Customer = "C1",
                MachineModel = "M9",
            };

            string text = scope.Describe();

            Assert.Contains("Customer=C1", text);
            Assert.Contains("MachineModel=M9", text);
        }

        [Fact]
        public void 越界报错信息里带Describe()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer"));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "NOPE" });

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteSql("SELECT 1"); });

                // 报错里要有"上下文的实际内容"，否则排查时不知道是哪个 key 错了
                Assert.Contains("Factory=NOPE", ex.Message);
            }
        }

        // ── 3. 派生 scope（继承）────────────────────────

        public class BaseScope : RoutingScope
        {
            public string Factory { get; set; }
        }

        public sealed class DerivedScope : BaseScope
        {
            public string Line { get; set; }
        }

        private sealed class BasePolicy : RoutingPolicyBase<BaseScope>
        {
            protected override string ResolveGroup(BaseScope scope)
            {
                return scope.Factory;
            }
        }

        [Fact]
        public void 派生scope_可被基类策略接受()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            BasePolicy policy = new BasePolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A-r", "A-r-cs")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                // 传派生类实例 → route as BaseScope 成功
                db.SetRoute(new DerivedScope { Factory = "A", Line = "L1" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.From<RwProbe>("p").ToList();

                Assert.Contains("·A", db.LastTargetName);
            }
        }

        // ── 4. AOP 与路由共存 ──────────────────────────

        [Fact]
        public void AOP仍正常触发_路由不影响它()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A-r", "A-r-cs")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                int executingCount = 0;
                db.Aop.Executing += delegate { executingCount++; };

                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.From<RwProbe>("p").ToList();

                Assert.True(executingCount >= 2,
                    "AOP 只触发了 " + executingCount + " 次（期望 ≥2）");
            }
        }

        [Fact]
        public void AOP事件里带路由目标名()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                List<string> targets = new List<string>();
                db.Aop.Executing += delegate (object s, WaahDBL.AopExecutingEventArgs e)
                {
                    targets.Add(e.TargetName);
                };

                // 读 → 副本
                db.From<RwProbe>("p").ToList();
                Assert.Contains("·A从", targets[targets.Count - 1]);

                // 覆盖 → 写主
                db.UseMaster().From<RwProbe>("p").ToList();
                Assert.Equal("A·写", targets[targets.Count - 1]);
            }
        }
    }
}
