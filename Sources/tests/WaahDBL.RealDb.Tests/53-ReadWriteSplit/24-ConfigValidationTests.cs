using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    /// <summary>第 5 轮：<b>配置边界</b> —— 重名、空值、大小写。全是构建期校验。</summary>
    public class ConfigValidationTests
    {
        // ── WriteCluster 构造 ──────────────────────────

        [Fact]
        public void 集群名为空_抛()
        {
            Assert.Throws<ArgumentException>(delegate { new WriteCluster("", "w"); });
            Assert.Throws<ArgumentException>(delegate { new WriteCluster(null, "w"); });
            Assert.Throws<ArgumentException>(delegate { new WriteCluster("   ", "w"); });
        }

        [Fact]
        public void 写主连接串为空_抛()
        {
            Assert.Throws<ArgumentException>(delegate { new WriteCluster("A", null); });
            Assert.Throws<ArgumentException>(delegate { new WriteCluster("A", "  "); });
        }

        [Fact]
        public void 副本重名_抛()
        {
            Assert.Throws<ArgumentException>(delegate
            {
                new WriteCluster("A", "w",
                    new NamedConnection("r1", "cs1"),
                    new NamedConnection("R1", "cs2"));   // 大小写不同也算重名
            });
        }

        [Fact]
        public void 副本数组里含null_抛()
        {
            // 注意：WriteCluster("A", "w", null) 的 null 是"整个数组为 null"（= 无副本，合法）；
            // 要测的是"数组里某个元素为 null"。
            Assert.Throws<ArgumentException>(delegate
            {
                new WriteCluster("A", "w", new NamedConnection[] { null });
            });
        }

        [Fact]
        public void 传null数组_视为无副本_合法()
        {
            WriteCluster cluster = new WriteCluster("A", "w", null);

            // xUnit2013：判空集合用 Assert.Empty，别用 Assert.Equal(0, Count)。
            Assert.Empty(cluster.Readers);
        }

        [Fact]
        public void NamedConnection名字为空_抛()
        {
            Assert.Throws<ArgumentException>(delegate { new NamedConnection("", "cs"); });
            Assert.Throws<ArgumentException>(delegate { new NamedConnection("n", ""); });
        }

        // ── Define 重名 ────────────────────────────────

        [Fact]
        public void Define重名集群_抛()
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "w1"));

            Assert.Throws<ArgumentException>(delegate { policy.Define(new WriteCluster("a", "w2")); });
        }

        // ── 策略返回值 ─────────────────────────────────

        [Fact]
        public void ResolveGroup返回空串_抛()
        {
            EmptyGroupPolicy policy = new EmptyGroupPolicy();
            policy.Define(new WriteCluster("A", "w"));

            List<SqliteConnection> created = new List<SqliteConnection>();
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback";
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate (string cs)
            {
                SqliteConnection c = new SqliteConnection("Data Source=file:cfg_test?mode=memory&cache=shared");
                created.Add(c);
                return c;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.SetRoute(new FactoryScope { Factory = "whatever" });

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteSql("SELECT 1"); });

                Assert.Contains("ResolveGroup 返回了空值", ex.Message);
            }
        }

        // ── UseSlaver 名字 ────────────────────────────

        [Fact]
        public void UseSlaver空名字_构造期抛()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "w", new NamedConnection("r1", "cs1")));

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback";
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate (string cs)
            {
                SqliteConnection c = new SqliteConnection("Data Source=file:cfg_test?mode=memory&cache=shared");
                created.Add(c);
                return c;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                Assert.Throws<ArgumentException>(delegate { db.UseSlaver(""); });
                Assert.Throws<ArgumentException>(delegate { db.UseSlaver((string)null); });
            }
        }

        [Fact]
        public void UseSlaver名字大小写不敏感()
        {
            List<SqliteConnection> created = new List<SqliteConnection>();
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback";
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate (string cs)
            {
                SqliteConnection c = new SqliteConnection("Data Source=file:cfg_test?mode=memory&cache=shared");
                created.Add(c);
                return c;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // "a从1" 与 "A从1" 应命中同一个副本（FindReader 用 OrdinalIgnoreCase）
                db.UseSlaver("a从1").From<RwProbe>("p").ToList();

                Assert.Equal("A·A从1", db.LastTargetName);
            }
        }

        private sealed class EmptyGroupPolicy : RoutingPolicyBase<FactoryScope>
        {
            protected override string ResolveGroup(FactoryScope scope)
            {
                return string.Empty;
            }
        }
    }
}
