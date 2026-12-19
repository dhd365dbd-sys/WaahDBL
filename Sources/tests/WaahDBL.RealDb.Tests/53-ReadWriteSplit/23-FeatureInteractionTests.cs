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
    /// <summary>第 4 轮：<b>与既有功能交互</b> —— 临时表、子查询、DML。</summary>
    public class FeatureInteractionTests
    {
        private const string SharedMemoryCs = "Data Source=file:interaction_test?mode=memory&cache=shared";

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
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));
            return policy;
        }

        // ── 1. 临时表 + 事务（建表必须是 DDL 外） ──────────

        [Fact]
        public void 事务内建临时表_应抛()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    // Oracle 的 CREATE 是 DDL 会隐式提交；其余方言会随事务回滚导致释放时表已不在。
                    // 本库的约定是"建表必须在事务外"，所以这里应该抛。
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        using (TempTable<RwProbe> t = db.TempTable<RwProbe>("t_tx").Create())
                        {
                        }
                    });

                    tx.Rollback();
                }
            }
        }

        // ── 2. 子查询（Any）—— 外层决定路由 ─────────────

        [Fact]
        public void 带子查询的读_走副本()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.Ado.ExecuteSql("INSERT OR IGNORE INTO rw_probe (id, name) VALUES (1, 'a')");

                // 外层查询是读 → 走副本（子查询内联在同一条 SQL 里，不单独执行）
                db.From<RwProbe>("p")
                    .Where(p => db.From<RwProbe>("q").Where(q => q.Id == p.Id).Any())
                    .ToList();

                Assert.Contains("·A从", db.LastTargetName);
            }
        }

        // ── 3. 带子查询的写 —— 仍走主库 ─────────────────

        [Fact]
        public void 带子查询的写_走写主()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 0 行删除（子查询恒为假），验证写路径的路由
                db.Delete<RwProbe>()
                    .Where(p => db.From<RwProbe>("q").Where(q => q.Id == p.Id).Any())
                    .Execute();

                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        // ── 4. Insert 返回自增（ExecuteScalar 路径）──────

        [Fact]
        public void Insert返回自增_走写主()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // InsertBuilder 返回 Id 时走 ExecuteScalar —— 它是**写**，必须主库
                db.InsertInto<RwProbe>()
                    .Values(new RwProbe { Id = 100, Name = "x" })
                    .Execute();

                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        // ── 5. Update 带实体批量 ────────────────────────

        [Fact]
        public void Update批量实体_走写主()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(BuildPolicy(), created)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 0 行更新（Id < 0 恒不成立），验证 Update 路径的路由
                db.Update<RwProbe>()
                    .Set(p => p.Name, "u")
                    .Where(p => p.Id < 0)
                    .Execute();

                Assert.Equal("A·写", db.LastTargetName);
            }
        }
    }
}
