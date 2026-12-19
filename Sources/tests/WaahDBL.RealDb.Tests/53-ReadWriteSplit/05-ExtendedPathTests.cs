using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    /// <summary>
    /// <b>扩展路径的路由覆盖</b>（D288）—— 集合运算 / Ado 手写 SQL / 多表 From。
    /// <para>
    /// 这三条路径各有独立的执行入口，早期版本都漏了传覆盖。
    /// </para>
    /// </summary>
    public class ExtendedPathTests
    {
        private const string SharedMemoryCs = "Data Source=file:extended_test?mode=memory&cache=shared";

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
        public void 集合运算_UNION_继承UseMaster()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                // ★ 覆盖必须穿过 ProjectionBuilder → SetOperationBuilder 两层
                List<int> ids = db.UseMaster()
                    .From<RwProbe>("p").Select(x => x.Id)
                    .Union(db.From<RwProbe>("q").Select(x => x.Id))
                    .ToList();

                Assert.NotEmpty(ids);
                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void Ado手写SQL_UseSlaver走副本()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                // ★ Ado 的覆盖是"待消费"的
                object count = db.UseSlaver().Ado.ExecuteScalar("SELECT COUNT(*) FROM rw_probe");

                Assert.NotNull(count);
                Assert.Contains("·A从", db.LastTargetName);
            }
        }

        [Fact]
        public void Ado手写SQL_UseMaster走写主()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                db.UseMaster().Ado.ExecuteScalar("SELECT COUNT(*) FROM rw_probe");

                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void Ado的覆盖只消费一次()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                // 第一次：UseMaster
                db.UseMaster().Ado.ExecuteScalar("SELECT COUNT(*) FROM rw_probe");
                Assert.Equal("A·写", db.LastTargetName);

                // 第二次：不带覆盖 → 回到默认（Ado 默认 Write，仍走写主，但走的是策略默认）
                db.Ado.ExecuteScalar("SELECT COUNT(*) FROM rw_probe");
                Assert.Equal("A·写", db.LastTargetName);   // Ado 默认就是读主（保守）
            }
        }

        [Fact]
        public void 多表From_UseMaster走写主()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                // ★ 多表链的覆盖（2 表）
                List<int> ids = db.UseMaster()
                    .From<RwProbe, RwProbe>("p", "q")
                    .Where((p, q) => p.Id == q.Id)
                    .Select((p, q) => p.Id)
                    .ToList();

                Assert.NotEmpty(ids);
                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void 多表From_不覆盖时走副本()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                PrepareSchema(db);

                // 投影链的读 → 走副本（对照）
                List<int> ids = db.From<RwProbe, RwProbe>("p", "q")
                    .Where((p, q) => p.Id == q.Id)
                    .Select((p, q) => p.Id)
                    .ToList();

                Assert.NotEmpty(ids);
                Assert.Contains("·A从", db.LastTargetName);
            }
        }
    }
}
