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
    /// <summary>第 1 轮：<b>生命周期与状态</b> —— SetRoute / Dispose / 事务的交互顺序。</summary>
    public class LifecycleTests
    {
        private const string SharedMemoryCs = "Data Source=file:lifecycle_test?mode=memory&cache=shared";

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

        // ── 1. SetRoute(null) ─────────────────────────────

        [Fact]
        public void SetRoute传null_回到默认库()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 清空路由 → 等同"没设过" → 走 ConnectionString
                db.SetRoute<FactoryScope>(null);
                db.From<RwProbe>("p").ToList();

                Assert.Equal("unrouted", db.LastTargetName);
            }
        }

        // ── 2. Dispose 后 SetRoute ────────────────────────

        [Fact]
        public void Dispose后SetRoute_应该抛()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created));
            db.Dispose();

            // ★ 这里的期望是"抛"—— 对一个已释放的 Context 设置路由没有意义，
            //   静默接受会让用户以为后续查询有效（实际会抛在 From 上，报错点离成因很远）。
            Assert.Throws<ObjectDisposedException>(
                delegate { db.SetRoute(new FactoryScope { Factory = "A" }); });
        }

        [Fact]
        public void Dispose后GetRoute_仍可读_用于诊断()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created));
            db.SetRoute(new FactoryScope { Factory = "A" });
            db.Dispose();

            // 读操作不抛（诊断场景：Dispose 之后还想知道"当时设的是什么"）
            FactoryScope scope = db.GetRoute<FactoryScope>();

            Assert.NotNull(scope);
            Assert.Equal("A", scope.Factory);
        }

        // ── 3. 事务中 SetRoute ───────────────────────────

        [Fact]
        public void 事务中SetRoute_不影响当前事务()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    // 事务中切到"不存在的工厂" —— 不应该影响当前事务的语句
                    db.SetRoute(new FactoryScope { Factory = "不存在的工厂" });

                    // 事务内的语句走事务连接，根本不问策略 → 不抛
                    db.From<RwProbe>("p").ToList();

                    tx.Commit();
                }
            }
        }

        [Fact]
        public void 事务提交后SetRoute_立即生效()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.From<RwProbe>("p").ToList();
                    tx.Commit();
                }
                Assert.Equal("A·写", db.LastTargetName);

                // 事务结束后一切恢复
                db.From<RwProbe>("p").ToList();
                Assert.Contains("·A从", db.LastTargetName);
            }
        }

        // ── 4. 事务回滚后 ────────────────────────────────

        [Fact]
        public void 事务回滚后_路由恢复正常()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.From<RwProbe>("p").ToList();
                    tx.Rollback();
                }

                db.From<RwProbe>("p").ToList();
                Assert.Contains("·A从", db.LastTargetName);
            }
        }

        // ── 5. 多次 Dispose ─────────────────────────────

        [Fact]
        public void 多次Dispose_不抛()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created));

            db.SetRoute(new FactoryScope { Factory = "A" });
            db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
            db.From<RwProbe>("p").ToList();

            db.Dispose();
            db.Dispose();
            db.Dispose();
        }

        // ── 6. 未 SetRoute 就 Dispose（从未路由） ────────

        [Fact]
        public void 从未SetRoute_用完即弃_不抛()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                // 不 SetRoute、不查询，直接 Dispose
            }
        }
    }
}
