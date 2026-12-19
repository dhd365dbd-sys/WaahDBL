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
    /// <summary>第 3 轮：<b>异常路径与状态污染</b> —— 流式读器、策略抛错后的恢复能力。</summary>
    public class FailurePathTests
    {
        private const string SharedMemoryCs = "Data Source=file:failure_test?mode=memory&cache=shared";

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
        public void 流式读器开着时_再查询被拦()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.Ado.ExecuteSql("INSERT OR IGNORE INTO rw_probe (id, name) VALUES (1, 'a')");

                // 读器开在副本上
                using (IEnumerator<RwProbe> e = db.From<RwProbe>("p").Stream().GetEnumerator())
                {
                    Assert.True(e.MoveNext());

                    // 读器开着时的任何查询都必须被守卫拦下（不论走主还是副本）
                    Assert.ThrowsAny<Exception>(delegate { db.From<RwProbe>("p").ToList(); });
                    Assert.ThrowsAny<Exception>(delegate { db.UseMaster().From<RwProbe>("p").ToList(); });
                }
            }
        }

        [Fact]
        public void 策略抛异常后_连接状态未被污染()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });   // ★ 建表也要先有合法 scope
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 先用一个未注册的工厂 → 策略抛
                db.SetRoute(new FactoryScope { Factory = "不存在" });
                Assert.Throws<InvalidOperationException>(delegate { db.From<RwProbe>("p").ToList(); });

                // ★ 换回合法工厂 → 必须能正常查（策略抛异常不应该污染任何连接状态）
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.From<RwProbe>("p").ToList();

                Assert.Contains("·A从", db.LastTargetName);
            }
        }

        [Fact]
        public void 副本全部失败_降级主库后仍可用()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            FactoryPolicy policy = BuildPolicy();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "A-writer";
            options.RoutingPolicy = policy;
            options.FallbackToPrimaryOnReadFailure = true;
            options.ConnectionFactory = delegate (string cs)
            {
                if (cs != "A-writer")
                {
                    throw new InvalidOperationException("副本不可用：" + cs);
                }

                SqliteConnection c = new SqliteConnection(SharedMemoryCs);
                created.Add(c);
                return c;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 读 → 副本失败 → 降级主库
                db.From<RwProbe>("p").ToList();
                Assert.Equal("A·写", db.LastTargetName);

                // ★ 降级之后，下一次读仍应该走副本（不能"记住失败"永久降级）
                db.From<RwProbe>("p").ToList();
                Assert.Equal("A·写", db.LastTargetName);   // 每次都降级（没有失败缓存）
            }
        }

        [Fact]
        public void 副本失败不降级时_抛且不影响后续()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "A-writer";
            options.RoutingPolicy = BuildPolicy();
            options.FallbackToPrimaryOnReadFailure = false;
            options.ConnectionFactory = delegate (string cs)
            {
                if (cs != "A-writer")
                {
                    throw new InvalidOperationException("副本不可用");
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

                // ★ 抛之后写操作仍可用（连接未被污染）
                db.Delete<RwProbe>().Where(x => x.Id < 0).Execute();
                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void 事务中策略抛错_事务仍可提交()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    // 事务内改 scope → 语句走事务连接，不问策略 → 不抛
                    db.SetRoute(new FactoryScope { Factory = "不存在" });
                    db.From<RwProbe>("p").ToList();

                    tx.Commit();
                }

                // 事务外：scope 是"不存在" → 抛
                Assert.Throws<InvalidOperationException>(delegate { db.From<RwProbe>("p").ToList(); });
            }
        }
    }
}
