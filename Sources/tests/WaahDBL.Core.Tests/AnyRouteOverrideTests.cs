using System;
using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>Any()</c> 与多表 <c>Count()</c> 的路由覆盖</b>（B49 / B50，D326）。
    /// <para>
    /// <b>缺陷族</b>：这两条出口把 <c>routeOverride</c> 丢了（多表 Count 传 <c>null</c>；
    /// <c>ExistsProbe</c> 的 4 个执行方法<b>根本没有这个形参</b>），于是 7 个 <c>Any()</c> + 1 个
    /// 多表 <c>Count()</c> 全部丢覆盖。
    /// </para>
    /// <para>
    /// <b>为什么回归抓不到</b>：<c>UseSlaver()</c>（无参）恰好蒙对 ——
    /// <c>PlanDefault(Read)</c> 本来就走副本；只有 <c>UseMaster()</c> 与 <c>UseSlaver("名字")</c>
    /// 这两种「有明确意图」的写法才错。而单库模式与事务内都不受影响。
    /// </para>
    /// <para>
    /// <b>修法要点（D315 判据）</b>：<c>ExistsProbe</c> 的形参设成<b>必填、无默认值</b> ——
    /// 漏传时<b>编译器</b>报错，而不是静默丢失。这不是「补 7 个调用点」，是让第 8 个不可能出现。
    /// </para>
    /// </summary>
    public class AnyRouteOverrideTests
    {
        private const string Main = "main-connection";
        private const string Replica = "replica-connection";

        private static WaahDBLContext CreateRouted(List<string> seen)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = Main;
            options.ReadConnectionString = Replica;
            options.ConnectionFactory = delegate(string cs)
            {
                seen.Add(cs);

                System.Data.DataTable table = new System.Data.DataTable();
                table.Columns.Add("Count", typeof(long));
                table.Rows.Add(1L);
                return new FakeConnection { ReaderResult = table };
            };

            return new WaahDBLContext(options);
        }

        /// <summary><b>单表 <c>Any()</c></b>（<c>QueryBuilder</c> 出口）。</summary>
        [Fact]
        public void 单表Any_UseMaster_走主库()
        {
            List<string> seen = new List<string>();
            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster().From<OrderProbe>("o").Any();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary><b>投影链 <c>Any()</c></b>（<c>ProjectionBuilder</c> 出口）。</summary>
        [Fact]
        public void 投影链Any_UseMaster_走主库()
        {
            List<string> seen = new List<string>();
            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster().From<OrderProbe>("o").Select(o => o.Id).Any();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary><b>集合运算 <c>Any()</c></b>（<c>SetOperationBuilder</c> 出口，走 <c>ExecuteProbe</c>）。</summary>
        [Fact]
        public void 集合运算Any_UseMaster_走主库()
        {
            List<string> seen = new List<string>();
            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster()
                    .From<OrderProbe>("o").Select(o => o.Id)
                    .Union(db.From<OrderProbe>("i").Select(i => i.Id))
                    .Any();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary><b>多表 <c>Any()</c></b>（<c>MultiTableQueryBuilder</c> 出口）。</summary>
        [Fact]
        public void 多表Any_UseMaster_走主库()
        {
            List<string> seen = new List<string>();
            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster().From<OrderProbe, CustomerProbe>("o", "c").Where((o, c) => o.Id == c.Id).Any();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary><b>多表 <c>Count()</c></b>（B49 —— 修前显式传了 <c>null</c>）。</summary>
        [Fact]
        public void 多表Count_UseMaster_走主库()
        {
            List<string> seen = new List<string>();
            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster().From<OrderProbe, CustomerProbe>("o", "c").Where((o, c) => o.Id == c.Id).Count();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary>
        /// <b>对照：无覆盖时仍走副本</b> —— 证明默认路由没被改坏
        /// （<c>UseSlaver()</c> 无参之所以「恰好蒙对」就是靠这条默认路径）。
        /// </summary>
        [Fact]
        public void 无覆盖_Any仍走副本()
        {
            List<string> seen = new List<string>();
            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.From<OrderProbe>("o").Any();

                Assert.Contains(Replica, seen);
            }
        }
    }
}
