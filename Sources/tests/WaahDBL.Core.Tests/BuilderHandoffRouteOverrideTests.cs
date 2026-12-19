using System;
using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>builder 交接时必须复制路由覆盖</b>（B46 / D324）。
    /// <para>
    /// <b>缺陷</b>：`RouteOverride` 只有 4 个声明点，注入点唯一
    /// （<c>WaahDBLContext.CreateRouteBuilder</c> 把覆盖挂到起点 builder 上），
    /// 而 <c>WaahDBLContext</c> 侧<b>没有任何兜底</b>。于是 builder 交接时漏复制一次，
    /// 覆盖就<b>永久消失</b> —— 而丢失后 <c>PlanConnection</c> 走
    /// <c>PlanDefault(Read)</c> ⇒ 落到 <c>ReadConnectionString</c>（副本）。
    /// </para>
    /// <para>
    /// 与 B32（流式）同族但机制不同：那是「执行核心没有这个形参」，本条是「builder 交接时没复制字段」。
    /// </para>
    /// <para>
    /// <b>为什么必须单测、不能靠真库</b>：只在「1 主 N 从」时可见；
    /// 单库模式与五家真库单库回归全绿。事务内也不受影响（<c>PlanConnection</c> 第 ① 级先短路），
    /// 所以「事务内一切正常」也会掩盖它。
    /// </para>
    /// </summary>
    public class BuilderHandoffRouteOverrideTests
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
                table.Columns.Add("Id", typeof(int));
                return new FakeConnection { ReaderResult = table };
            };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>① LeftJoinSub 链</b>：<c>SubQueryJoinBuilder</c> 此前<b>一个字段都没有</b> ⇒ 覆盖在这一跳就断。
        /// </summary>
        [Fact]
        public void LeftJoinSub链_UseMaster_走主库()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster()
                    .From<OrderProbe>("o")
                    .LeftJoinSub<CustomerProbe>(db.From<CustomerProbe>("c").Select(c => c), "c", (o, c) => o.Id == c.Id)
                    .Select((o, c) => o.Id)
                    .ToList();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary>
        /// <b>② 集合运算结果上再投影</b>（<c>ISetQuery&lt;T&gt;.Select&lt;TResult&gt;</c>，公开 API）。
        /// </summary>
        [Fact]
        public void 集合运算_再投影_UseMaster_走主库()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster()
                    .From<OrderProbe>("o")
                    .Select(o => o.Id)
                    .Union(db.From<OrderProbe>("i").Select(i => i.Id))
                    .Select(x => x)
                    .ToList();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary>
        /// <b>③ 集合运算「链 op 叶」追加</b>（<c>CombineProjection</c>）。
        /// </summary>
        [Fact]
        public void 集合运算_链加叶_UseMaster_走主库()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster()
                    .From<OrderProbe>("o")
                    .Select(o => o.Id)
                    .Union(db.From<OrderProbe>("i").Select(i => i.Id))
                    .UnionAll(db.From<OrderProbe>("f").Select(f => f.Id))
                    .ToList();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary>
        /// <b>④ 叶 × 链</b>（<c>leaf.Except(chain)</c>，<c>CombineLeafWithChain</c> 静态方法）
        /// —— 修前它连实例属性都拿不到。
        /// </summary>
        [Fact]
        public void 集合运算_叶减链_UseMaster_走主库()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.UseMaster()
                    .From<OrderProbe>("o")
                    .Select(o => o.Id)
                    .Except(db.From<OrderProbe>("i").Select(i => i.Id)
                        .Union(db.From<OrderProbe>("f").Select(f => f.Id)))
                    .ToList();

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary><b>对照：没有覆盖时仍走副本</b>（证明默认路由没被改坏）。</summary>
        [Fact]
        public void 无覆盖_LeftJoinSub链_走副本()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.From<OrderProbe>("o")
                    .LeftJoinSub<CustomerProbe>(db.From<CustomerProbe>("c").Select(c => c), "c", (o, c) => o.Id == c.Id)
                    .Select((o, c) => o.Id)
                    .ToList();

                Assert.Contains(Replica, seen);
            }
        }
    }
}
