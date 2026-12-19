using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>路由覆盖的作用域</b>（P42）—— <c>db.UseMaster()</c> / <c>db.UseSlaver()</c> 的意图
    /// 只属于<b>这一次调用</b>，不属于"下一条语句"。
    /// <para>
    /// <b>缺陷形态</b>：<c>WaahDBLRoute.Ado</c> 在<b>取门面那一刻</b>就往 Context 上写
    /// <c>PendingRouteOverride</c>，而那个槽位只有"建命令时读走清空"一个消费者。于是
    /// <c>db.UseSlaver().Ado;</c>（只取门面、什么都不发）之后，<b>下一条无关的</b>
    /// <c>db.Ado.ExecuteSql("DELETE …")</c> 会把这次覆盖吃掉 —— 一条<b>写语句被派到只读副本</b>。
    /// 多表 <c>From</c> 那条路径早就用 try/finally 关掉了这个窗口，<c>.Ado</c> 这条漏了。
    /// </para>
    /// <para>
    /// 改法：覆盖<b>挂在 Ado 门面实例上</b>（每次读 <c>WaahDBLRoute.Ado</c> 都 new 一个带覆盖的门面），
    /// 门面自己的命令才用它。没有"待消费"状态，就没有可泄漏的窗口。
    /// </para>
    /// </summary>
    public class RouteOverrideScopeTests
    {
        /// <summary>集群名 = 路由上下文（<c>SetRoute("A")</c> → 集群 A）。</summary>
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

        private static WaahDBLContext CreateContext(Observed observed, out NamedClusterPolicy policy)
        {
            NamedClusterPolicy local = new NamedClusterPolicy();
            local.Define(new WriteCluster("A", "A-writer", new NamedConnection("A-r1", "A-r1-cs")));
            policy = local;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TempTableTestDialect();
            options.RoutingPolicy = local;
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                observed.ByConnectionString[cs] = connection;
                return connection;
            };

            WaahDBLContext db = new WaahDBLContext(options);
            db.SetRoute("A");
            return db;
        }

        /// <summary>
        /// <b>只取门面不发命令 ⇒ 什么都不能影响</b>：紧接着的无关写语句必须仍走<b>写主</b>。
        /// <para>
        /// 这是本组最重的一条：泄漏的方向是「副本」，后果是<b>写语句被派到只读副本</b>
        /// （PG 上直接报错；可写副本上则是静默写进另一个库）。
        /// </para>
        /// </summary>
        [Fact]
        public void 只取Slaver门面_不污染下一条无关语句()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                Ado slaver = db.UseSlaver().Ado;   // ★ 只取门面，不发任何命令

                db.Ado.ExecuteSql("DELETE FROM t_route_probe");

                Assert.Equal("A·写", db.LastTargetName);   // 泄漏时是 "A·A-r1"
            }
        }

        /// <summary>同上，方向相反：取了 <c>UseMaster().Ado</c> 不能把下一条读钉在主库上。</summary>
        [Fact]
        public void 只取Master门面_不污染下一条无关语句()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                Ado master = db.UseMaster().Ado;   // ★ 只取门面

                // 查询链的读：默认应走副本（策略给的那条）
                List<OrderProbe> rows = db.From<OrderProbe>("o").ToList();

                Assert.Empty(rows);
                Assert.Equal("A·A-r1", db.LastTargetName);   // 泄漏时是 "A·写"
            }
        }

        /// <summary>
        /// <b>门面自己的命令仍然兑现覆盖</b>：<c>var a = db.UseSlaver().Ado;</c> 之后
        /// 用 <c>a</c> 发的每条命令都走副本 —— 覆盖属于门面，不属于"下一条语句"。
        /// </summary>
        [Fact]
        public void 门面自己的命令_始终兑现覆盖()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                Ado slaver = db.UseSlaver().Ado;

                slaver.ExecuteSql("SELECT 1");
                Assert.Equal("A·A-r1", db.LastTargetName);

                // ★ 中间插一条无关语句（默认写主）……
                db.Ado.ExecuteSql("DELETE FROM t_route_probe");
                Assert.Equal("A·写", db.LastTargetName);

                // ……门面的意图不受影响：它还在自己身上
                slaver.ExecuteSql("SELECT 2");
                Assert.Equal("A·A-r1", db.LastTargetName);
            }
        }

        /// <summary>
        /// <b><c>.Ado.Proc(...)</c> 也必须兑现覆盖</b>（P44）。
        /// <para>
        /// <b>缺陷形态</b>：<c>Ado.Proc</c> 造 <c>ProcBuilder</c> 时没把门面上的覆盖带下去
        /// （其余入口 <c>ExecuteSql</c> / <c>Scalar</c> / <c>Query</c> / <c>ExecuteReader</c> /
        /// <c>CreateCommand</c> 都带了）。于是 <c>db.UseSlaver().Ado.Proc(…)</c> <b>语义上显式指定了副本，
        /// 实际打在主库</b>：不报错、只是没生效 —— 与本组另外几条（泄漏到"下一条语句"）方向相反，
        /// 这条是"根本没有生效"。
        /// </para>
        /// </summary>
        [Fact]
        public void UseSlaver_Ado_Proc_必须走副本()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                db.UseSlaver().Ado.Proc("get_report").Execute();

                Assert.Equal("A·A-r1", db.LastTargetName);
            }
        }

        /// <summary>
        /// <b>裸 SQL 的读副本必须显式声明</b>（P42，与 <c>ToCommandKind</c> 的口径一致）。
        /// <para>
        /// <c>db.Ado.SqlQuery&lt;T&gt;("SELECT …")</c> 走<b>写主</b>：裸 SQL 的类别是
        /// <c>Unknown</c>，而路由<b>不</b>按首关键字推断"这条是不是读"
        /// （<c>WITH … DELETE</c> / <c>SELECT … INTO</c> / <c>SELECT nextval(…)</c> 都像读）。
        /// 要副本就写 <c>db.UseSlaver().Ado.…</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 裸SQL的读写意图_只有显式声明才生效()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                // 默认：按写处理（安全底线，漏判只损失性能，不会写错库）
                db.Ado.SqlQuery<OrderProbe>("SELECT * FROM t_route_probe");
                Assert.Equal("A·写", db.LastTargetName);

                // 显式声明读：走副本
                db.UseSlaver().Ado.SqlQuery<OrderProbe>("SELECT * FROM t_route_probe");
                Assert.Equal("A·A-r1", db.LastTargetName);

                // 写后立即读：显式钉主库
                db.UseMaster().Ado.SqlQuery<OrderProbe>("SELECT * FROM t_route_probe");
                Assert.Equal("A·写", db.LastTargetName);
            }
        }
    }
}
