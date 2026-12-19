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
    /// <summary>
    /// <b>显式路由覆盖</b>（D288）—— <c>db.UseMaster()</c> / <c>db.UseSlaver()</c>。
    /// <para>
    /// 覆盖挂在 Builder 上，只作用于那一条语句；事务内无效（一律走事务连接）。
    /// </para>
    /// </summary>
    public class RouteOverrideTests
    {
        private const string SharedMemoryCs = "Data Source=file:override_test?mode=memory&cache=shared";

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

        private static FactoryPolicy BuildPolicy()
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer",
                new NamedConnection("A从1", "A-r1"),
                new NamedConnection("A从2", "A-r2")));
            return policy;
        }

        private static void PrepareSchema(WaahDBLContext db)
        {
            db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
            db.Ado.ExecuteSql("INSERT OR IGNORE INTO rw_probe (id, name) VALUES (1, 'a')");
        }

        [Fact]
        public void UseMaster_强制走写主()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);
                opened.Clear();

                db.UseMaster().From<RwProbe>("p").ToList();

                // 连接可能被复用，所以看"路由决策"而不是"开了几条连接"
                Assert.Equal("A·写", db.LastTargetName);
                Assert.EndsWith("·写", db.LastTargetName);
            }
        }

        [Fact]
        public void UseSlaver_强制走副本()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);
                opened.Clear();

                db.UseSlaver().From<RwProbe>("p").ToList();

                Assert.Contains("·A从", db.LastTargetName);
            }
        }

        [Fact]
        public void UseSlaver指定名字_走那个副本()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);
                opened.Clear();

                db.UseSlaver("A从2").From<RwProbe>("p").ToList();

                Assert.Equal("A·A从2", db.LastTargetName);
                Assert.Equal("A·A从2", db.LastTargetName);
            }
        }

        [Fact]
        public void UseSlaver名字拼错_抛明确异常()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.UseSlaver("不存在的副本").From<RwProbe>("p").ToList(); });

                Assert.Contains("不存在的副本", ex.Message);
                Assert.Contains("A从1", ex.Message);   // 列出已有副本
            }
        }

        [Fact]
        public void 事务内UseSlaver无效_走事务连接()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                string beforeTx = db.LastTargetName;   // "A·写"（建表时）

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    // 事务内 UseSlaver 应该无效（跨连接事务不存在）
                    db.UseSlaver().From<RwProbe>("p").ToList();
                    tx.Commit();
                }

                // 覆盖被跳过 → LastTargetName 不变（没经过 ResolveOverride）
                Assert.Equal(beforeTx, db.LastTargetName);
            }
        }

        [Fact]
        public void 无策略时UseMaster走ConnectionString()
        {
            List<string> opened = new List<string>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "plain-primary";
            options.ConnectionFactory = delegate (string cs)
            {
                opened.Add(cs);
                return new SqliteConnection(SharedMemoryCs);
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                db.UseMaster().From<RwProbe>("p").ToList();

                Assert.Contains("plain-primary", opened);
            }
        }

        [Fact]
        public void 覆盖只作用于那一条语句()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                // 第一条：UseMaster
                db.UseMaster().From<RwProbe>("p").ToList();
                Assert.EndsWith("·写", db.LastTargetName);

                // 第二条：不带覆盖 → 回到默认（读走副本）
                db.From<RwProbe>("p").ToList();
                Assert.Contains("·A从", db.LastTargetName);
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
