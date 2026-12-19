using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Providers.Sqlite;
using WaahDBL.RealDb.Tests.ReadWriteSplit;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>临时表会话生命周期的四个漏口</b>（P41 补丁第二轮）。
    /// <para>
    /// P41 把「建表那条连接」钉住了，但钉的方式是<b>一个字段</b> —— 于是四件事没跟上：
    /// </para>
    /// <list type="number">
    /// <item><b>最后一张表释放后不拆钉子</b>：<c>UnregisterTempTable</c> 只清对象和表名，
    /// <c>_tempTableSession</c> 还指着旧连接 ⇒ <b>后续普通事务开在旧租户库上</b>，
    /// 业务数据被写进别的库（本项目最不能接受的一类错）。</item>
    /// <item><b>同名建表失败误删第一张表的登记</b>：名字登记用的是 <c>HashSet&lt;T&gt;.Add</c>，
    /// 返回值被忽略；失败分支无条件撤销 ⇒ 把<b>第一次成功登记</b>的名字也删了。
    /// 于是依赖文本扫描的 <c>Any()</c> / <c>Stream()</c> 失去"这是临时表"的信号。</item>
    /// <item><b>部分失败时补删的 DROP 发错库</b>：失败分支<b>先</b>撤销名字、<b>再</b>发 DROP ——
    /// 撤销之后那条 DROP 不再被识别成临时表语句，按当前 route 发出去，
    /// 而半成品实际在<b>已钉住的会话</b>里 ⇒ 清错库、半成品留下。</item>
    /// <item><b>裸连接入口绕过会话绑定</b>：<c>GetOpenConnection()</c> 不带临时表要求，
    /// 于是 <c>VerifyExists()</c>（以及 MySQL 原生批量通道）跑到<b>当前 route</b> 上 ——
    /// 表在 A、检查却在 B，误报「已不存在」。</item>
    /// </list>
    /// </summary>
    public class TempTableSessionLeakTests
    {
        private const string SharedMemoryCs = "Data Source=file:temp_session_leak?mode=memory&cache=shared";

        private static WaahDBLOptions BuildOptions(RoutingPolicyBase policy)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback-primary";
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate(string cs) { return new SqliteConnection(SharedMemoryCs); };
            return options;
        }

        private static FactoryPolicy BuildPolicy()
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A从1", "A-r1")));
            policy.Define(new WriteCluster("B", "B-writer", new NamedConnection("B从1", "B-r1")));
            return policy;
        }

        private static void CreateProbeTable(WaahDBLContext db)
        {
            db.Ado.ExecuteSql(
                "CREATE TABLE IF NOT EXISTS rw_probe (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Name\" TEXT)");
        }

        /// <summary>
        /// <b>最后一张临时表释放后，钉子必须拆掉</b>：否则后续事务开在旧租户库上。
        /// <para>
        /// 这是四条里最严重的一条：错的不是临时表，而是<b>普通业务数据被写进了另一个库</b>
        /// （多租户场景 = 写进别的租户）。
        /// </para>
        /// </summary>
        [Fact]
        public void 最后一张临时表释放后_事务回到当前route()
        {
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                CreateProbeTable(db);

                // 建一张、（正常）释放
                db.TempTable<RwProbe>().Create().Dispose();

                db.SetRoute(new FactoryScope { Factory = "B" });

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.InsertInto<RwProbe>().Values(new RwProbe { Id = 1, Name = "b" }).Execute();
                    tx.Commit();
                }

                Assert.Equal("B·写", db.LastTargetName);
            }
        }

        /// <summary>
        /// <b>同名建表失败，不能连累第一张表</b>：它登记在册，所以它还是"临时表"。
        /// <para>
        /// 断言用 <c>Any()</c>：这条路径<b>只靠文本扫描</b>判断"碰没碰临时表"
        /// （<c>ExistsProbe</c> 不传会话标志）。名字被误删后它就落到副本上，报"表不存在"。
        /// </para>
        /// </summary>
        [Fact]
        public void 同名建表失败_第一张表的路由登记仍在()
        {
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                CreateProbeTable(db);

                using (TempTable<RwProbe> first = db.TempTable<RwProbe>("dup").Create())
                {
                    db.InsertInto<RwProbe>(first).Values(new RwProbe { Id = 1, Name = "a" }).Execute();

                    // 第二次同名 CREATE 必然失败（表已存在）
                    Assert.ThrowsAny<Exception>(
                        delegate { db.TempTable<RwProbe>("dup").Create(); });

                    // ★ 第一张表仍然可用；Any() 走 EXISTS，只靠"名字在册"才能钉到原会话
                    Assert.True(db.From<RwProbe>(first).Any());
                    Assert.Equal("A·写", db.LastTargetName);
                }
            }
        }

        /// <summary>
        /// <b>部分建表失败的补删必须发到「表所在的会话」</b>：先撤名字再 DROP，DROP 就会发到当前 route。
        /// <para>
        /// 判据：失败后把 route 切回 A，再用同一个名字重建 —— 必须成功。
        /// 半成品如果没删掉，这一步会报"表已存在"。
        /// </para>
        /// </summary>
        [Fact]
        public void 部分建表失败_补删落在原会话()
        {
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                CreateProbeTable(db);

                using (TempTable<RwProbe> first = db.TempTable<RwProbe>("first").Create())
                {
                    db.SetRoute(new FactoryScope { Factory = "B" });

                    // 同名索引建两次 ⇒ 第二条必然失败（CREATE TABLE 已成功）
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.TempTable<RwProbe>("partial")
                            .Index("ix_same", x => x.Id)
                            .Index("ix_same", x => x.Name)
                            .Create();
                    });

                    db.SetRoute(new FactoryScope { Factory = "A" });

                    // ★ 半成品已被正确清掉 ⇒ 同名重建成功
                    using (TempTable<RwProbe> again = db.TempTable<RwProbe>("partial").Create())
                    {
                        Assert.NotNull(again);
                    }
                }
            }
        }

        /// <summary>
        /// <b>裸连接入口（<c>VerifyExists</c>）必须落在临时表会话上</b>。
        /// <para>
        /// 表建在 A，切到 B 之后检查存在性 —— 不带会话要求就会跑到 B，
        /// 那里当然"不存在"，于是误报「表已被外部删掉」（最吓人的一条错误）。
        /// 同步/异步两个出口都要修（本项目的老毛病：只改同步）。
        /// </para>
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task VerifyExists_切换route后仍查原会话()
        {
            FactoryPolicy policy = BuildPolicy();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(policy)))
            {
                db.SetRoute(new FactoryScope { Factory = "A" });
                CreateProbeTable(db);

                using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
                {
                    db.InsertInto<RwProbe>(tmp).Values(new RwProbe { Id = 1, Name = "a" }).Execute();

                    db.SetRoute(new FactoryScope { Factory = "B" });

                    // 同步版
                    Assert.Same(tmp, tmp.VerifyExists());

                    // 异步版（同一缺口，历史上漏过一次）
                    Assert.Same(tmp, await tmp.VerifyExistsAsync());
                }
            }
        }
    }
}
