using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.Execution;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>临时表会话的两条保护</b>（P41）—— 用假连接才能看清的两件事：
    /// <list type="number">
    /// <item><b>LRU 淘汰必须跳过「持有临时表的那条连接」</b>。淘汰它 = 会话被 Dispose，
    /// 一整批临时表随之蒸发，而 <c>TempTable</c> 对象还以为自己活着。
    /// 真库上这一点测不出来：SQLite 连接有池化，Dispose 后从池里取回的可能还是同一个物理会话
    /// （实测：不加保护也能"通过"）。这里用 <see cref="FakeConnection.DisposeCount"/> 直接看。</item>
    /// <item><b>会话真的丢了时，必须显式报错</b>，而不是把语句派到新连接上得到一句
    /// 「表不存在」（更糟：同名实体表顶上来，静默读写错表）。</item>
    /// </list>
    /// </summary>
    public class TempTableSessionPinCoreTests
    {
        [Table("t_session_probe")]
        public class SessionProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        /// <summary>集群名 = 路由上下文（<c>SetRoute("A")</c> → 集群 A 的写主）。</summary>
        private sealed class NamedClusterPolicy : RoutingPolicyBase<string>
        {
            protected override string ResolveGroup(string scope)
            {
                return scope;
            }
        }

        private sealed class Observed
        {
            internal readonly Dictionary<string, FakeConnection> ByConnectionString =
                new Dictionary<string, FakeConnection>(StringComparer.Ordinal);
        }

        private static WaahDBLContext CreateContext(Observed observed, int maxRoutedConnections, out NamedClusterPolicy policy)
        {
            NamedClusterPolicy local = new NamedClusterPolicy();
            local.Define(new WriteCluster("A", "A-writer", new NamedConnection("A-r1", "A-r1-cs")));
            local.Define(new WriteCluster("B", "B-writer", new NamedConnection("B-r1", "B-r1-cs")));
            policy = local;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TempTableTestDialect();
            options.RoutingPolicy = local;
            options.MaxRoutedConnections = maxRoutedConnections;
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                observed.ByConnectionString[cs] = connection;
                return connection;
            };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>淘汰不能碰临时表会话</b>：上限 1、建表在 A、再去 B 取连接 ——
        /// 缓存满了，但唯一可淘汰的是 A（受保护）⇒ 一条都不该被 Dispose。
        /// </summary>
        [Fact]
        public void 淘汰跳过持有临时表的连接()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, 1, out policy))
            {
                db.SetRoute("A");

                using (TempTable<SessionProbe> tmp = db.TempTable<SessionProbe>().Create())
                {
                    Assert.True(observed.ByConnectionString.ContainsKey("A-writer"), "建表应落在 A 的写主上");

                    // 制造淘汰压力：上限 1，此时缓存里只有 A（= 临时表会话）
                    db.SetRoute("B");
                    db.From<SessionProbe>("p").ToList();

                    // 读走 B 的副本（集群里有 reader）⇒ 缓存里多的是 B-r1-cs，不是 B-writer
                    Assert.True(observed.ByConnectionString.ContainsKey("B-r1-cs"), "B 的副本连接应已建立");

                    // ★ 关键：A 那条（临时表会话）一条都没被淘汰
                    Assert.Equal(0, observed.ByConnectionString["A-writer"].DisposeCount);

                    // 回到 A：临时表仍然可用（会话没换）
                    db.SetRoute("A");

                    List<SessionProbe> rows = db.From<SessionProbe>(tmp.Slot).ToList();

                    Assert.Empty(rows);   // 假连接返回空结果集；能执行到这一步即证明会话没丢
                }
            }
        }

        /// <summary>
        /// <b>会话丢失之后，钉子仍然拆得掉</b>（P41-c）。
        /// <para>
        /// <b>缺陷形态</b>：会话丢失时旧表名被<b>故意保留</b>（好让后续语句报出真正原因），
        /// 但失效的临时表对象 <c>_dropped = true</c> ⇒ <c>Drop()</c> 提前 return ⇒ 永不走
        /// <c>UnregisterTempTable</c> ⇒ 名字<b>谁也删不掉</b>。于是：
        /// ① 新建一张表（新会话 S2）→ 正常释放 → <c>ReleaseTempTableSessionIfIdle</c> 因"名字还在"不拆钉；
        /// ② <c>BeginTransaction</c> 仍把事务开在 S2 上 ⇒ <b>切到 B 之后，普通业务 DML 还写进 A</b>。
        /// 这与 P41-b 的第 ① 条是同一个后果（数据写错库），只是换了条路径。
        /// </para>
        /// </summary>
        [Fact]
        public void 会话丢失后_最后一张表释放仍能拆钉()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, 8, out policy))
            {
                db.SetRoute("A");

                TempTable<SessionProbe> t1 = db.TempTable<SessionProbe>("t1").Create();

                // 会话丢失
                observed.ByConnectionString["A-writer"].Kick();

                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<SessionProbe>(t1.Slot).ToList(); });

                // 新会话：再建一张、正常释放
                using (TempTable<SessionProbe> t2 = db.TempTable<SessionProbe>("t2").Create())
                {
                    Assert.NotNull(t2);
                }

                // 此刻一张活表都没有了 ⇒ 钉子必须拆掉
                db.SetRoute("B");

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.InsertInto<SessionProbe>().Values(new SessionProbe { Id = 1, Name = "b" }).Execute();
                    tx.Commit();
                }

                Assert.Equal("B·写", db.LastTargetName);
            }
        }

        /// <summary>
        /// <b>「会话已丢失」的拦截不能被一次建表清零</b>（P41-c）。
        /// <para>
        /// <b>缺陷形态</b>：<c>RegisterTempTableName</c> 无条件把"丢失"标记清零 —— 哪怕这次建表
        /// <b>最终失败</b>、哪怕那个名字本来是<b>旧会话</b>的。清零之后旧名既没有会话、也不被认为丢失，
        /// 语句就按当前 route 发出去：目标库若有同名业务表，就<b>静默读写业务表</b>。
        /// </para>
        /// <para>
        /// 正解是"按名字记失效"：旧会话的名字进失效名单，任何语句引用它都拒绝，直到同名表被<b>真的</b>重建。
        /// </para>
        /// </summary>
        [Fact]
        public void 会话丢失的拦截_不被一次失败建表清零()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, 8, out policy))
            {
                db.SetRoute("A");

                TempTable<SessionProbe> t1 = db.TempTable<SessionProbe>("t1").Create();
                string lostName = t1.MappedName;

                observed.ByConnectionString["A-writer"].Kick();

                Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteSql("SELECT * FROM " + lostName); });

                // 新建一张表（新会话）并释放 —— 这一步**成功**，但它不是 t1 那个会话
                using (TempTable<SessionProbe> t2 = db.TempTable<SessionProbe>("t2").Create())
                {
                    Assert.NotNull(t2);
                }

                // ★ 旧名仍然必须被拦（否则会静默落到新会话/同名业务表上）
                InvalidOperationException again = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteSql("SELECT * FROM " + lostName); });

                Assert.Contains("会话", again.Message);
            }
        }

        /// <summary>
        /// <b>同名重建是恢复的唯一正当途径</b>（P41-c）：重建成功后，那条「失效」记录必须解除，
        /// 表也要落在<b>新会话</b>上、能正常读写。
        /// <para>
        /// 这条同时守住"别把拦截做死"：只记失效、不留恢复出口的话，用户遇到会话丢失就只能
        /// 换名字或换 Context —— 那是把正确性问题转嫁给调用方。
        /// </para>
        /// </summary>
        [Fact]
        public void 同名重建_解除失效并建立新会话()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, 8, out policy))
            {
                db.SetRoute("A");

                TempTable<SessionProbe> t1 = db.TempTable<SessionProbe>("t1").Create();
                string name = t1.MappedName;

                observed.ByConnectionString["A-writer"].Kick();

                Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteSql("SELECT * FROM " + name); });

                // ★ 同一个名字重建：CREATE 自身要放行（否则用户没有恢复途径）
                using (TempTable<SessionProbe> again = db.TempTable<SessionProbe>("t1").Create())
                {
                    db.InsertInto<SessionProbe>(again).Values(new SessionProbe { Id = 1, Name = "a" }).Execute();

                    // 重建后不再被拦：语句能正常执行（替身返回空结果集，所以断言"不抛 + 走了新会话"）
                    Assert.Empty(db.From<SessionProbe>(again).ToList());
                    Assert.Equal("A·写", db.LastTargetName);
                }
            }
        }

        /// <summary>
        /// <b>失败的建表不能把名字留在「存活名册」里</b>（P41-c）。
        /// <para>
        /// <b>缺陷形态</b>：<c>trackerWasAlive</c> 在 <c>MarkAlive</c> <b>之后</b>读 ⇒ 恒为 true ⇒
        /// 失败分支永不撤销。名字永久留在进程级 <c>Live</c> 里，而 <c>DropOrphanTempTables</c>
        /// 靠它跳过活表 ⇒ 库里残留的半成品<b>永远不被清理</b>（Oracle 上是永久垃圾），字典只增不减。
        /// </para>
        /// </summary>
        [Fact]
        public void 建表失败_名字不留在存活名册()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, 8, out policy))
            {
                db.SetRoute("A");

                // 先把 A 的写主连接建出来（一次普通命令即可），再让它后续执行全部失败 ——
                // 替身不模拟「索引重名」这类数据库语义，只能这样造"建表失败"。
                db.Ado.ExecuteSql("SELECT 1");
                observed.ByConnectionString["A-writer"].ExecuteThrows =
                    new InvalidOperationException("模拟：建表失败");

                Assert.ThrowsAny<Exception>(delegate
                {
                    db.TempTable<SessionProbe>("t_fail").Create();
                });

                Assert.False(
                    TempTableTracker.IsAlive("t_fail"),
                    "建表失败的名字仍留在存活名册里 —— 残留清理会永远跳过它。");
            }
        }

        /// <summary>
        /// <b>裸连接入口分两种</b>（P41-b）：<c>GetOpenConnection(true)</c> 给临时表用（必须是会话），
        /// 不带参数的那条仍按当前 route 走（普通批量通道不该被临时表带走）。
        /// <para>
        /// 这条钉的是 MySQL 原生批量通道的修复机制：它拿的是裸连接、不经过 <c>CreateCommand</c>，
        /// 所以在 <c>InsertInto&lt;T&gt;(tmp)</c> 时必须传 <c>IsTempTarget</c>。
        /// SQLite 上跑不到 <c>LOAD DATA</c>，只能在这一层把契约钉住。
        /// </para>
        /// </summary>
        [Fact]
        public void 裸连接入口_带临时表要求时返回会话连接()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, 8, out policy))
            {
                db.SetRoute("A");

                using (TempTable<SessionProbe> tmp = db.TempTable<SessionProbe>().Create())
                {
                    System.Data.Common.DbConnection session = db.GetOpenConnection(true);

                    db.SetRoute("B");

                    // 临时表通道：切 route 之后仍然是会话那条
                    Assert.Same(session, db.GetOpenConnection(true));

                    // 普通通道：仍按当前 route（B 的写主）—— 不能被临时表带走
                    Assert.NotSame(session, db.GetOpenConnection());
                }
            }
        }

        /// <summary>
        /// <b>会话丢失必须显式失败</b>：连接被驱动关掉（<see cref="FakeConnection.Kick"/>）后，
        /// ① 临时表对象立刻不可用，且原因写的是「会话」而不是「已释放」；
        /// ② 手里已经拿着旧表位的那条语句同样被拒，不会落到新连接上。
        /// </summary>
        [Fact]
        public void 会话丢失_对象与语句都显式报会话原因()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, 8, out policy))
            {
                db.SetRoute("A");

                using (TempTable<SessionProbe> tmp = db.TempTable<SessionProbe>().Create())
                {
                    // 先把表位抓在手里（用户常见的写法：var slot = tmp.Slot; 然后到处传）
                    TableSlot pinnedSlot = tmp.Slot;

                    // 驱动把连接关了（服务端踢连接 / 池回收）
                    observed.ByConnectionString["A-writer"].Kick();

                    // ① 语句侧：显式拒绝，原因指向「会话」
                    InvalidOperationException byQuery = Assert.Throws<InvalidOperationException>(
                        delegate { db.From<SessionProbe>(pinnedSlot).ToList(); });

                    Assert.Contains("会话", byQuery.Message);
                    Assert.Contains("重建", byQuery.Message);

                    // ② 对象侧：同样按「会话」解释（不是「已释放」）
                    InvalidOperationException bySlot = Assert.Throws<InvalidOperationException>(
                        delegate { TableSlot ignored = tmp.Slot; });

                    Assert.Contains("会话", bySlot.Message);
                    Assert.DoesNotContain("已释放", bySlot.Message);
                }
            }
        }
    }
}
