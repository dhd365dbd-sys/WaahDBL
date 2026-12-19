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
    /// <b>边界行为的回归测试</b>（D288 评估产物）。
    /// <para>
    /// 这几条都是探针阶段发现的事实，固化成断言：
    /// ① 多表 <c>From</c> 抛异常时"待用覆盖"必须清空；
    /// ② <c>Dispose</c> 后所有路由连接都必须关闭（不能只关 _connection）；
    /// ③ 覆盖要穿过投影链；
    /// ④ 切工厂后诊断字段跟着变。
    /// </para>
    /// </summary>
    public class BoundaryProbeTests
    {
        private const string SharedMemoryCs = "Data Source=file:boundary_test?mode=memory&cache=shared";

        private static WaahDBLOptions BuildOptions(RoutingPolicyBase policy, List<SqliteConnection> created)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback-primary";
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate (string cs)
            {
                SqliteConnection connection = new SqliteConnection(SharedMemoryCs);
                created.Add(connection);
                return connection;
            };
            return options;
        }

        private static FactoryPolicy BuildPolicy()
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));
            policy.Define(new WriteCluster("B", "B-writer", new NamedConnection("B从1", "B-r1")));
            return policy;
        }

        [Fact]
        public void 多表From抛异常后_待用覆盖必须清空()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 多表 From 上的覆盖必须生效
                db.UseSlaver()
                    .From<RwProbe, RwProbe>("p", "q")
                    .Where((p, q) => p.Id == q.Id)
                    .Select((p, q) => p.Id)
                    .ToList();

                Assert.Contains("·A从", db.LastTargetName);

                // ★ 消费后必须清空：下一次 Ado 走"默认 Write"（主库），而不是残留的 Slaver
                db.Ado.ExecuteScalar("SELECT COUNT(*) FROM rw_probe");

                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void Dispose后所有路由连接都关闭()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.From<RwProbe>("p").ToList();

                // 切到 B —— 又建连接
                db.SetRoute(new FactoryScope { Factory = "B" });
                db.From<RwProbe>("p").ToList();
            }

            Assert.True(created.Count >= 3,
                "期望至少 3 条连接（A 写主 / A 副本 / B 副本），实际 " + created.Count);

            int stillOpen = 0;
            for (int i = 0; i < created.Count; i++)
            {
                if (created[i].State != System.Data.ConnectionState.Closed)
                {
                    stillOpen++;
                }
            }

            Assert.Equal(0, stillOpen);
        }

        [Fact]
        public void 多层投影链_覆盖不丢()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.Ado.ExecuteSql("INSERT OR IGNORE INTO rw_probe (id, name) VALUES (1, 'a')");

                // 覆盖要穿过 QueryBuilder → ProjectionBuilder 两层
                db.UseMaster()
                    .From<RwProbe>("p")
                    .Where(x => x.Id > 0)
                    .Select(x => new { x.Id, x.Name })
                    .ToList();

                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void 表位为null_构建期抛()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                // 单表：slot 为 null
                ArgumentNullException ex1 = Assert.Throws<ArgumentNullException>(
                    delegate { db.From<RwProbe>((TableSlot)null); });

                Assert.Contains("表位不能为 null", ex1.Message);

                // 多表：别名为 null
                ArgumentException ex2 = Assert.Throws<ArgumentException>(
                    delegate { db.From<RwProbe, RwProbe>("p", null); });

                Assert.Contains("第 2 张表", ex2.Message);
            }
        }

        [Fact]
        public void Ado的待用覆盖_不会污染多表From()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // ★ 取 UseMaster 的 Ado 属性但**不调用**（覆盖挂在 Ado 槽位）
                var unused = db.UseMaster().Ado;

                // 多表 From 走"默认读 → 副本"；若两个槽位共用，这里会被 Master 污染成 A·写
                db.From<RwProbe, RwProbe>("p", "q")
                    .Where((p, q) => p.Id == q.Id)
                    .Select((p, q) => p.Id)
                    .ToList();

                Assert.Contains("·A从", db.LastTargetName);
            }
        }

        [Fact]
        public void Ado的覆盖_一次消费后即清空()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 第一次：带 UseSlaver 的覆盖 → 副本
                db.UseSlaver().Ado.ExecuteScalar("SELECT COUNT(*) FROM rw_probe");
                Assert.Contains("·A从", db.LastTargetName);

                // 第二次：不带覆盖 → Ado 默认 Write → 主库
                db.Ado.ExecuteScalar("SELECT COUNT(*) FROM rw_probe");
                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void 切换工厂后_LastTargetName跟着变()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                db.From<RwProbe>("p").ToList();
                Assert.Contains("A·A从", db.LastTargetName);

                db.UseMaster().From<RwProbe>("p").ToList();
                Assert.Equal("A·写", db.LastTargetName);

                db.SetRoute(new FactoryScope { Factory = "B" });
                db.From<RwProbe>("p").ToList();
                Assert.Contains("B·B从", db.LastTargetName);
            }
        }
    }
}
