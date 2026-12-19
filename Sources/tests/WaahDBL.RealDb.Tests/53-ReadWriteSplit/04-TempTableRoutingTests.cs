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
    /// <b>临时表必须走主库</b>（D288）。
    /// <para>
    /// 临时表是<b>会话级</b>对象，只存在于创建它的那条连接上。如果查询被路由到副本：
    /// SQL Server / PG 报 "object not found"，<b>MySQL 可能命中另一个会话的同名表（静默错数据）</b>。
    /// </para>
    /// <para>
    /// 这条优先于策略与显式覆盖 —— 它不是在"选库"，是在"不能用别的库"。
    /// </para>
    /// </summary>
    public class TempTableRoutingTests
    {
        private const string SharedMemoryCs = "Data Source=file:temproute_test?mode=memory&cache=shared";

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

        [Fact]
        public void 临时表的查询_强制走主库()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
                {
                    // 先塞一行（写 → 主库）
                    db.InsertInto<RwProbe>(tmp.Slot)
                        .Values(new RwProbe { Id = 1, Name = "t" })
                        .Execute();

                    // ★ 这条是"读"（Select），但表位是临时表 → 必须走主库
                    List<RwProbe> rows = db.From<RwProbe>(tmp.Slot).ToList();

                    Assert.Single(rows);
                    Assert.Equal("A·写", db.LastTargetName);
                }
            }
        }

        [Fact]
        public void 普通表查询仍然走副本_与临时表形成对照()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                db.Ado.ExecuteSql(
                    "CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 普通表 → 走副本
                db.From<RwProbe>("p").ToList();

                Assert.Contains("·A从", db.LastTargetName);
            }
        }

        [Fact]
        public void 临时表的投影查询_也强制走主库()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
                {
                    db.InsertInto<RwProbe>(tmp.Slot)
                        .Values(new RwProbe { Id = 1, Name = "t" })
                        .Execute();

                    // ★ 投影链（Select）也必须走主库 —— ProjectionBuilder 有独立的执行路径
                    List<int> ids = db.From<RwProbe>(tmp.Slot).Select(p => p.Id).ToList();

                    Assert.Single(ids);
                    Assert.Equal("A·写", db.LastTargetName);
                }
            }
        }

        [Fact]
        public void UseMaster在投影链上也生效()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                db.Ado.ExecuteSql(
                    "CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                db.UseMaster().From<RwProbe>("p").Select(x => x.Id).ToList();

                Assert.Equal("A·写", db.LastTargetName);
            }
        }

        [Fact]
        public void 临时表查询_UseSlaver也无效()
        {
            List<string> opened = new List<string>();
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
                {
                    db.InsertInto<RwProbe>(tmp.Slot)
                        .Values(new RwProbe { Id = 1, Name = "t" })
                        .Execute();

                    // 即使显式 UseSlaver，临时表也必须走主库（否则表不存在）
                    db.UseSlaver().From<RwProbe>(tmp.Slot).ToList();

                    Assert.Equal("A·写", db.LastTargetName);
                }
            }
        }
    }
}
