using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    /// <summary>第 2 轮：<b>轮询行为</b> —— 同一 Context / 多 Context 共享策略。</summary>
    public class RoundRobinTests
    {
        private const string SharedMemoryCs = "Data Source=file:rr_test?mode=memory&cache=shared";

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

        private static FactoryPolicy BuildPolicy()
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer",
                new NamedConnection("A从1", "A-r1"),
                new NamedConnection("A从2", "A-r2")));
            return policy;
        }

        [Fact]
        public void 连续读_轮询到不同副本()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                List<string> targets = new List<string>();
                for (int i = 0; i < 4; i++)
                {
                    db.From<RwProbe>("p").ToList();
                    targets.Add(db.LastTargetName);
                }

                HashSet<string> distinct = new HashSet<string>(targets);
                Assert.True(distinct.Count >= 2,
                    "4 次读只用了 " + distinct.Count + " 个副本：" + string.Join(",", targets));
            }
        }

        [Fact]
        public void 多Context共享策略_轮询游标也共享()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db1 = new WaahDBLContext(BuildOptions(policy, created)))
            using (WaahDBLContext db2 = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db1.SetRoute(new FactoryScope { Factory = "A" });
                db2.SetRoute(new FactoryScope { Factory = "A" });

                db1.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                db1.From<RwProbe>("p").ToList();
                string first = db1.LastTargetName;

                db2.From<RwProbe>("p").ToList();
                string second = db2.LastTargetName;

                // 共享同一个 WriteCluster 实例 → 游标共享 → 两台 Context 交替拿不同副本
                Assert.NotEqual(first, second);
            }
        }

        [Fact]
        public void 只有1个副本时_每次都同一个()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("单从", "A-r1")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                db.From<RwProbe>("p").ToList();
                Assert.Equal("A·单从", db.LastTargetName);
            }
        }

        [Fact]
        public void 没有副本时_读也走写主()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer"));   // 无副本

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                db.From<RwProbe>("p").ToList();
                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void 轮询游标_int溢出后仍正确取模()
        {
            // 直接测 WriteCluster（reflection 改游标到 int.MaxValue 附近）
            WriteCluster cluster = new WriteCluster("A", "w",
                new NamedConnection("r1", "cs1"),
                new NamedConnection("r2", "cs2"));

            System.Reflection.FieldInfo cursor = typeof(WriteCluster).GetField(
                "_cursor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

            cursor.SetValue(cluster, int.MaxValue - 1);

            // 跨过 int.MaxValue（溢出成负数）后仍要落在合法下标
            for (int i = 0; i < 5; i++)
            {
                NamedConnection reader = (NamedConnection)typeof(WriteCluster)
                    .GetMethod("NextReader", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(cluster, null);

                Assert.NotNull(reader);
            }
        }
    }
}
