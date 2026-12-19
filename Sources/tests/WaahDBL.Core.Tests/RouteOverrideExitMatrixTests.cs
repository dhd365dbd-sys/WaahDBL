using System;
using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>路由覆盖的「出口矩阵」</b>—— 把 AGENTS §1.2 那张表变成可执行用例（D329）。
    /// <para>
    /// <b>为什么需要它</b>：D312–D328 修的约 30 条缺陷里，<b>83%</b> 是同一个形状 ——
    /// 「同一不变式、N 个出口，只修了一处」。路由覆盖这一族就丢了 <b>5 轮</b>
    /// （B28 Any → B32 Stream → B46 builder 交接 → B49 多表 Count → B50 Any 全链）。
    /// 每次都是「补上被指出的那一个出口」，而下一个出口永远在下一次。
    /// </para>
    /// <para>
    /// **这张矩阵的作用**：每新增一个读出口，往 <see cref="Exits"/> 加一行
    /// —— 不加就跑不到它，加了就永远被钉住。
    /// 它不能自动发现新出口（没有反射能做到），但它把「清单」从文档搬进了用例，
    /// 而且**失败信息直接指出是哪个出口**（Theory 的 name 参数）。
    /// </para>
    /// <para>
    /// **判据**：每一条都用 <c>UseMaster()</c> 调一次，断言连接串里<b>没出现 replica</b>。
    /// 覆盖丢失 ⇒ 走 <c>PlanDefault(Read)</c> ⇒ 落 <c>ReadConnectionString</c> ⇒ 断言红。
    /// </para>
    /// </summary>
    public class RouteOverrideExitMatrixTests
    {
        private const string Main = "main-connection";
        private const string Replica = "replica-connection";

        /// <summary>所有需要兑现 <c>routeOverride</c> 的读出口（新增出口往这里加一行）。</summary>
        public static IEnumerable<object[]> Exits()
        {
            // ── 单表（QueryBuilder）──
            yield return Row("From<T>.ToList()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").ToList();
            });

            yield return Row("From<T>.Count()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").Count();
            });

            yield return Row("From<T>.Any()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").Any();
            });

            yield return Row("From<T>.FirstOrDefault()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").FirstOrDefault();
            });

            // ── 注：`ProjectionBuilder.ToScalar` 有专门守卫「投影链上不支持」 ──
            //   聚合要写在 Select 之前（`db.From<T>().Sum(x => x.Qty)`），
            //   那条走 QueryBuilder 的聚合出口，已由 Count/Any 同族的路径覆盖。

            // ── 投影链（ProjectionBuilder）──
            yield return Row("Select(...).ToList()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").Select(o => o.Id).ToList();
            });

            yield return Row("Select(...).Count()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").Select(o => o.Id).Count();
            });

            yield return Row("Select(...).Any()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").Select(o => o.Id).Any();
            });

            // ── 集合运算（SetOperationBuilder）──
            yield return Row("Union(...).ToList()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").Select(o => o.Id)
                    .Union(db.From<OrderProbe>("i").Select(i => i.Id))
                    .ToList();
            });

            yield return Row("Union(...).Count()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").Select(o => o.Id)
                    .Union(db.From<OrderProbe>("i").Select(i => i.Id))
                    .Count();
            });

            yield return Row("Union(...).Any()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o").Select(o => o.Id)
                    .Union(db.From<OrderProbe>("i").Select(i => i.Id))
                    .Any();
            });

            // ── 多表（MultiTableQueryBuilder）──
            yield return Row("From<T1,T2>.ToList()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe, CustomerProbe>("o", "c")
                    .Where((o, c) => o.Id == c.Id)
                    .Select((o, c) => o.Id)
                    .ToList();
            });

            yield return Row("From<T1,T2>.Count()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe, CustomerProbe>("o", "c")
                    .Where((o, c) => o.Id == c.Id)
                    .Count();
            });

            yield return Row("From<T1,T2>.Any()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe, CustomerProbe>("o", "c")
                    .Where((o, c) => o.Id == c.Id)
                    .Any();
            });

            // ── 派生表连接（SubQueryJoinBuilder → ProjectionBuilder）──
            yield return Row("LeftJoinSub(...).Select(...).ToList()", delegate(WaahDBLContext db)
            {
                db.UseMaster().From<OrderProbe>("o")
                    .LeftJoinSub<CustomerProbe>(
                        db.From<CustomerProbe>("c").Select(c => c), "c", (o, c) => o.Id == c.Id)
                    .Select((o, c) => o.Id)
                    .ToList();
            });

            // ── 注：写路径（Insert/Update/Delete/Upsert/Output）**不该**有覆盖 ──
            //   它们不传 routeOverride ⇒ 走 PlanDefault(Write) ⇒ 主库。
            //   所以矩阵只覆盖读出口；写侧由 SlaverWriteGuardTests 钉住「Slaver + 写 ⇒ 抛」。
        }

        private static object[] Row(string name, Action<WaahDBLContext> call)
        {
            return new object[] { name, call };
        }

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
                return new FakeConnection { ReaderResult = table, NonQueryResult = 1 };
            };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>每个读出口都必须兑现 <c>UseMaster()</c></b> —— 连接串里不得出现 replica。
        /// <para>失败时 Theory 的 name 会直接告诉你是哪个出口丢了覆盖。</para>
        /// </summary>
        [Theory]
        [MemberData(nameof(Exits))]
        public void 出口必须兑现UseMaster(string name, Action<WaahDBLContext> call)
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                call(db);

                Assert.True(
                    seen.Count > 0,
                    name + " 没有发出任何命令 —— 用例本身没测到东西。");

                Assert.False(
                    seen.Contains(Replica),
                    name + " 把语句发到了副本（UseMaster 被丢弃）。实际连接串：" + string.Join(", ", seen.ToArray()));
            }
        }

        /// <summary>
        /// <b>对照：没有覆盖时仍走副本</b> —— 证明矩阵里的断言不是「永远绿」。
        /// <para>如果默认路由被改坏（比如恒走主库），这条会红。</para>
        /// </summary>
        [Fact]
        public void 无覆盖_仍走副本_对照()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                db.From<OrderProbe>("o").ToList();

                Assert.Contains(Replica, seen);
            }
        }
    }
}
