using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    /// <summary>第 6 轮：<b>连接资源</b> —— 大量集群、反复切换、读器未关时释放。</summary>
    public class ConnectionResourceTests
    {
        private const string SharedMemoryCs = "Data Source=file:resource_test?mode=memory&cache=shared";

        private static WaahDBLOptions BuildOptions(
            RoutingPolicyBase policy, List<SqliteConnection> created, string mainCs = "main-writer")
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = mainCs;
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate (string cs)
            {
                SqliteConnection c = new SqliteConnection(SharedMemoryCs);
                created.Add(c);
                return c;
            };
            return options;
        }

        [Fact]
        public void 二十个集群_各建一条连接_Dispose全关()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = new FactoryPolicy();

            for (int i = 0; i < 20; i++)
            {
                policy.Define(new WriteCluster("f" + i, "w" + i, new NamedConnection("r" + i, "r" + i)));
            }

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "f0" });   // 建表也需要合法 scope
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                for (int i = 0; i < 20; i++)
                {
                    db.SetRoute(new FactoryScope { Factory = "f" + i });
                    db.From<RwProbe>("p").ToList();     // → 各集群副本
                    db.Delete<RwProbe>().Where(x => x.Id < 0).Execute();   // → 各集群写主
                }
            }

            // 20 个集群 × (写主 + 副本) = 40 条，加上建表用的 1 条
            Assert.True(created.Count >= 40,
                "期望至少 40 条连接，实际 " + created.Count);

            int open = 0;
            for (int i = 0; i < created.Count; i++)
            {
                if (created[i].State != System.Data.ConnectionState.Closed)
                {
                    open++;
                }
            }

            Assert.Equal(0, open);
        }

        [Fact]
        public void 来回切换五十次_连接被复用()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-w", new NamedConnection("A-r", "A-r-cs")));
            policy.Define(new WriteCluster("B", "B-w", new NamedConnection("B-r", "B-r-cs")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });   // 建表也需要合法 scope
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                for (int i = 0; i < 50; i++)
                {
                    db.SetRoute(new FactoryScope { Factory = (i % 2 == 0) ? "A" : "B" });
                    db.From<RwProbe>("p").ToList();
                }
            }

            // 建表（1）+ A 副本 + B 副本 = 3 条；不是 50 条
            Assert.True(created.Count <= 4,
                "来回切换 50 次建了 " + created.Count + " 条连接（应该复用）");
        }

        [Fact]
        public void 流式读器未关就Dispose_不抛()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-w", new NamedConnection("A-r", "A-r-cs")));

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.Ado.ExecuteSql("INSERT OR IGNORE INTO rw_probe (id, name) VALUES (1, 'a')");

                IEnumerator<RwProbe> e = db.From<RwProbe>("p").Stream().GetEnumerator();
                e.MoveNext();

                // 读器没关就 Dispose Context —— 不应该卡住或抛（Dispose 要尽力清理）
                db.Dispose();

                // 不显式 Dispose 枚举器，模拟"忘了 using"
            }
        }

        [Fact]
        public void 异常在建连中途抛_不留半成品()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "main";
            options.RoutingPolicy = BuildSimplePolicy();
            options.FallbackToPrimaryOnReadFailure = false;
            options.ConnectionFactory = delegate (string cs)
            {
                // 副本串一律拒绝（模拟建连失败）
                if (cs != "main" && cs != "A-w")
                {
                    throw new InvalidOperationException("连不上：" + cs);
                }

                SqliteConnection c = new SqliteConnection(SharedMemoryCs);
                created.Add(c);
                return c;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                Assert.Throws<InvalidOperationException>(delegate { db.From<RwProbe>("p").ToList(); });

                // 失败后写路径仍可用（说明没有把坏连接挂在缓存里）
                db.Delete<RwProbe>().Where(x => x.Id < 0).Execute();
                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        private static FactoryPolicy BuildSimplePolicy()
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-w", new NamedConnection("A-r", "A-r-cs")));
            return policy;
        }
    }
}
