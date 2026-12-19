using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Providers.Sqlite;
using WaahDBL.RealDb.Tests.ReadWriteSplit;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>临时表的「会话身份」必须被记住</b>（P41）。
    /// <para>
    /// 临时表是<b>会话级</b>对象：它只存在于创建它的那条连接上。而路由只看
    /// 「当前策略把这条语句派给哪个写主」，连接缓存只看「哪条最久没用」—— 两处都<b>不知道</b>
    /// 某条连接上还挂着一个活着的临时表。于是有两条确定的错路：
    /// </para>
    /// <list type="number">
    /// <item><b>建表后切换 route</b>：<c>Create()</c> 在 A 的主库建表，<c>SetRoute(B)</c> 之后
    /// 同一条查询被派到 <b>B 的主库</b> ⇒ 表不存在；更糟的是 B 库若有同名表，
    /// 会<b>静默读写错数据</b>。</item>
    /// <item><b>连接被淘汰 / 断线重建</b>：LRU 把 A 那条连接 Dispose 掉（或它 Closed 后重建），
    /// 新连接是<b>新会话</b> —— 表已随会话消失，而 <c>TempTable</c> 对象仍显示「未删除」，
    /// 后续查询在新会话上得到「表不存在」。</item>
    /// </list>
    /// <para>
    /// 修法：建表时把「持有本 Context 临时表的那条连接」钉住 ——
    /// ① 任何碰临时表的语句只走它（不管 route 怎么切）；
    /// ② LRU 淘汰<b>跳过</b>它；
    /// ③ 它若真的断了/被重建，立刻把所有活着的临时表标成「会话丢失」，
    /// 用一句能看懂的错拒绝后续使用，而不是静默落到新会话上。
    /// </para>
    /// </summary>
    public class TempTableSessionPinTests
    {
        private const string SharedMemoryCs = "Data Source=file:temp_session_pin?mode=memory&cache=shared";

        private static WaahDBLOptions BuildOptions(RoutingPolicyBase policy, int maxRouted, List<string> opened)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback-primary";
            options.RoutingPolicy = policy;
            options.MaxRoutedConnections = maxRouted;
            options.ConnectionFactory = delegate(string cs)
            {
                opened.Add(cs);
                return new SqliteConnection(SharedMemoryCs);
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

        private static void Seed(WaahDBLContext db, TempTable<RwProbe> tmp)
        {
            db.InsertInto<RwProbe>(tmp.Slot).Values(new RwProbe { Id = 1, Name = "a" }).Execute();
        }

        /// <summary>
        /// <b>建表后切换 route：临时表查询必须仍走建表的那条连接</b>。
        /// <para>
        /// 未修时：<c>SetRoute(B)</c> 后查询被派到 B 的主库 → <c>no such table: tmp_N</c>
        /// （B 库若有同名表则读到错数据）。
        /// </para>
        /// </summary>
        [Fact]
        public void 建表后切route_临时表查询仍走原会话()
        {
            FactoryPolicy policy = BuildPolicy();
            List<string> opened = new List<string>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, 8, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
                {
                    Seed(db, tmp);

                    // ★ 切到另一个分库的主库
                    db.SetRoute(new FactoryScope { Factory = "B" });

                    List<RwProbe> rows = db.From<RwProbe>(tmp.Slot).ToList();

                    Assert.Single(rows);
                    Assert.Equal(1, rows[0].Id);
                }
            }
        }

        /// <summary>
        /// <b>不得把「持有临时表的那条连接」当成 LRU 淘汰对象</b>。
        /// <para>
        /// 上限 1：建完表后访问别的库，缓存就满了。未修时 A 的连接会被 Dispose
        /// （表随会话消失），回到 A 再查就 <c>no such table</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 连接缓存淘汰_跳过持有临时表的连接()
        {
            FactoryPolicy policy = BuildPolicy();
            List<string> opened = new List<string>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, 1, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                // 普通表（不是临时表）：只用来制造「访问另一个库」的流量。
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Name\" TEXT)");

                using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
                {
                    Seed(db, tmp);

                    // 制造淘汰压力：访问 B 的写主（上限 1 ⇒ 一定会考虑淘汰 A 那条）
                    db.SetRoute(new FactoryScope { Factory = "B" });
                    db.InsertInto<RwProbe>().Values(new RwProbe { Id = 99, Name = "b" }).Execute();

                    // 回到 A：临时表必须还在（没有被淘汰、也没有被换会话）
                    db.SetRoute(new FactoryScope { Factory = "A" });

                    List<RwProbe> rows = db.From<RwProbe>(tmp.Slot).ToList();

                    Assert.Single(rows);
                    Assert.Equal("a", rows[0].Name);
                }
            }
        }

        /// <summary>
        /// <b>临时表之间也必须共享同一会话</b>：建了第一张之后再 <c>SetRoute</c> 建第二张，
        /// 第二张同样要落在<b>第一个会话</b>上 —— 否则同一个 Context 里两张临时表彼此看不见，
        /// 联表查询直接崩。
        /// </summary>
        [Fact]
        public void 建第二张临时表_仍落在同一会话()
        {
            FactoryPolicy policy = BuildPolicy();
            List<string> opened = new List<string>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy, 8, opened)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });

                using (TempTable<RwProbe> first = db.TempTable<RwProbe>("t1").Create())
                {
                    Seed(db, first);

                    db.SetRoute(new FactoryScope { Factory = "B" });

                    using (TempTable<RwProbe> second = db.TempTable<RwProbe>("t2").Create())
                    {
                        // 两张表都要有行，EXISTS 才有意义（空表会让断言"通过"但什么也没证明）。
                        Seed(db, second);

                        // 两张表在同一个会话里 → 这条联表语句能跑；跨会话的话第二张建在 B，
                        // 而 first 在 A，任何同时引用两张表的 SQL 都不可能成立。
                        List<RwProbe> rows = db.From<RwProbe>(first.Slot)
                            .Where(r => db.From<RwProbe>(second.Slot).Where(s => s.Id == r.Id).Any())
                            .ToList();

                        Assert.Single(rows);
                    }
                }
            }
        }
    }
}
