using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    // ══════════════════════════════════════════════════════════════════
    //  使用方定义的"路由上下文"—— 参数由使用方决定，库不预设任何字段
    // ══════════════════════════════════════════════════════════════════

    /// <summary>按工厂分库。</summary>
    public sealed class FactoryScope : RoutingScope
    {
        public string Factory { get; set; }
    }

    /// <summary>按客户 + 机型分库（参数组合）。</summary>
    public sealed class CustomerMachineScope : RoutingScope
    {
        public string Customer { get; set; }

        public string MachineModel { get; set; }
    }

    /// <summary>按工厂分库的策略 —— 只实现一个方法。</summary>
    public sealed class FactoryPolicy : RoutingPolicyBase<FactoryScope>
    {
        protected override string ResolveGroup(FactoryScope scope)
        {
            return scope.Factory;
        }
    }

    /// <summary>按客户 + 机型分库的策略。</summary>
    public sealed class CustomerMachinePolicy : RoutingPolicyBase<CustomerMachineScope>
    {
        protected override string ResolveGroup(CustomerMachineScope scope)
        {
            return scope.Customer + "-" + scope.MachineModel;
        }
    }

    /// <summary>
    /// <b>强类型路由策略</b>（D288）—— 使用方定义 scope 类、继承泛型基类，
    /// 框架负责集群内的读写分离。
    /// </summary>
    public class RoutingPolicyTests
    {
        private const string SharedMemoryCs = "Data Source=file:routing_test?mode=memory&cache=shared";

        private static WaahDBLOptions BuildOptions(RoutingPolicyBase policy, List<string> opened)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback-primary";
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate (string cs)
            {
                opened.Add(cs);
                return new SqliteConnection(SharedMemoryCs);
            };
            return options;
        }

        [Fact]
        public void 按工厂分库_读走副本_写走写主()
        {
            List<string> opened = new List<string>();

            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));
            policy.Define(new WriteCluster("B", "B-writer", new NamedConnection("B从1", "B-r1")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                // ★ 强类型，无字符串键
                db.SetRoute(new FactoryScope { Factory = "A" });

                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.Ado.ExecuteSql("INSERT INTO rw_probe (id, name) VALUES (1, 'a')");

                int readsBefore = CountOf(opened, "A-r1");

                List<RwProbe> rows = db.From<RwProbe>("p").ToList();

                Assert.Single(rows);
                Assert.True(CountOf(opened, "A-r1") > readsBefore,
                    "ToList 没有走 A 的只读副本。已打开：" + string.Join(",", opened));
                Assert.Equal("A·A从1", db.LastTargetName);
            }

            Assert.Contains("A-writer", opened);
        }

        [Fact]
        public void 运行时切换工厂_同一Context不重建()
        {
            List<string> opened = new List<string>();

            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));
            policy.Define(new WriteCluster("B", "B-writer", new NamedConnection("B从1", "B-r1")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // ★ 切到 B：换一个 scope 实例，不重建 Context
                db.SetRoute(new FactoryScope { Factory = "B" });
                db.From<RwProbe>("p").ToList();

                Assert.True(CountOf(opened, "B-r1") > 0,
                    "切到 B 之后没有走 B 的副本。已打开：" + string.Join(",", opened));
                Assert.Equal("B·B从1", db.LastTargetName);

                int aBefore = CountOf(opened, "A-r1");
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.From<RwProbe>("p").ToList();

                Assert.Equal(aBefore + 1, CountOf(opened, "A-r1"));
                Assert.Equal("A·A从1", db.LastTargetName);
            }
        }

        [Fact]
        public void 事务内一律走写主()
        {
            List<string> opened = new List<string>();

            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                int replicaBefore = CountOf(opened, "A-r1");

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.From<RwProbe>("p").ToList();
                    tx.Commit();
                }

                Assert.Equal(replicaBefore, CountOf(opened, "A-r1"));
                Assert.True(CountOf(opened, "A-writer") > 0);
            }
        }

        [Fact]
        public void 按客户加机型分库_参数组合由使用方定义()
        {
            List<string> opened = new List<string>();

            CustomerMachinePolicy policy = new CustomerMachinePolicy();
            policy.Define(new WriteCluster("cust1-M1", "cust1-M1-writer",
                new NamedConnection("r1", "cust1-M1-r1")));
            policy.Define(new WriteCluster("cust2-M2", "cust2-M2-writer",
                new NamedConnection("r1", "cust2-M2-r1")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new CustomerMachineScope { Customer = "cust1", MachineModel = "M1" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                db.SetRoute(new CustomerMachineScope { Customer = "cust2", MachineModel = "M2" });
                db.From<RwProbe>("p").ToList();

                Assert.Equal("cust2-M2·r1", db.LastTargetName);
                Assert.Contains("cust2-M2-r1", opened);
            }
        }

        [Fact]
        public void 策略返回未注册的集群_抛明确异常()
        {
            List<string> opened = new List<string>();

            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "不存在的工厂" });

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteSql("SELECT 1"); });

                Assert.Contains("未注册的集群名", ex.Message);
                Assert.Contains("不存在的工厂", ex.Message);
            }
        }

        [Fact]
        public void 上下文类型不匹配_抛明确异常()
        {
            List<string> opened = new List<string>();

            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer"));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                // 故意传错类型
                db.SetRoute(new CustomerMachineScope { Customer = "c", MachineModel = "m" });

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteSql("SELECT 1"); });

                Assert.Contains("类型不匹配", ex.Message);
                Assert.Contains("FactoryScope", ex.Message);
            }
        }

        [Fact]
        public void 忘记SetRoute_走默认库并标记unrouted()
        {
            List<string> opened = new List<string>();

            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer"));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                // 从没 SetRoute → 走 ConnectionString（启动期建表/迁移不该要求先设工厂）
                db.Ado.ExecuteSql("SELECT 1");

                Assert.Equal("unrouted", db.LastTargetName);
                Assert.Contains("fallback-primary", opened);
            }
        }

        private static int CountOf(List<string> opened, string marker)
        {
            int n = 0;
            for (int i = 0; i < opened.Count; i++)
            {
                if (string.Equals(opened[i], marker, StringComparison.Ordinal))
                {
                    n++;
                }
            }

            return n;
        }
    }
}
