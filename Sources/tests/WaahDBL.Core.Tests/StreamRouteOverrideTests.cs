using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>流式读取必须带上路由覆盖</b>（B32 / D315）。
    /// <para>
    /// <b>缺陷</b>：<c>QueryStream.Read</c> 与 <c>AsyncQueryStream</c> 都没有
    /// 「路由覆盖」形参，于是 8 个流式出口全部走 <c>CreateCommand</c> 的默认 <c>null</c> ⇒
    /// 路由落到「读语句 → 副本」：
    /// </para>
    /// <list type="bullet">
    /// <item><c>db.UseMaster().From&lt;T&gt;().Stream()</c> 读到<b>副本旧数据</b>（写后立即读失效）；</item>
    /// <item><c>db.UseSlaver("r2")</c> 的「固定副本」语义失效，落到轮询选出的副本。</item>
    /// </list>
    /// <para>
    /// <b>为什么回归抓不到</b>：只在「1 主 N 从」时可见；单库模式与真库单库回归全绿。
    /// 事务内也不受影响（<c>PlanConnection</c> 第 ① 级先短路到事务连接），
    /// 所以「事务内一切正常」会掩盖它。
    /// </para>
    /// <para>
    /// 判据：<b>连接工厂收到的连接串</b> —— 主库串 vs 副本串。
    /// </para>
    /// </summary>
    public class StreamRouteOverrideTests
    {
        private const string Main = "main-connection";
        private const string Replica = "replica-connection";

        /// <summary>造一个「1 主 1 从」的上下文，并把工厂收到的每个连接串记下来。</summary>
        private static WaahDBLContext CreateRouted(List<string> seen)
        {
            TestDialect dialect = new TestDialect();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionString = Main;
            options.ReadConnectionString = Replica;
            options.ConnectionFactory = delegate(string cs)
            {
                seen.Add(cs);

                DataTable table = new DataTable();
                table.Columns.Add("Id", typeof(int));
                return new FakeConnection { ReaderResult = table };
            };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b><c>UseMaster()</c> + <c>Stream()</c> ⇒ 必须连主库</b>。
        /// <para>修前：连的是副本（<c>replica-connection</c>），写后立即读拿到旧数据。</para>
        /// </summary>
        [Fact]
        public void UseMaster_Stream_走主库()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                foreach (OrderProbe row in db.UseMaster().From<OrderProbe>("o").Stream())
                {
                    // 空结果集：只为触发执行。
                    break;
                }

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary>
        /// <b><c>UseMaster()</c> + <c>StreamAsync()</c> ⇒ 必须连主库</b>。
        /// <para>异步是独立实现（还有一层嵌套枚举器），只修同步那条照样丢。</para>
        /// </summary>
        [Fact]
        public async Task UseMaster_StreamAsync_走主库()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                // ★ 项目语言版本是 C# 6（`await foreach` 不可用）⇒ 显式走枚举器。
                //   顺带把「枚举器惰性打开」这条契约也验了：GetAsyncEnumerator 本身不发 SQL。
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.UseMaster().From<OrderProbe>("o").StreamAsync()
                        .GetAsyncEnumerator(default(System.Threading.CancellationToken));

                try
                {
                    await enumerator.MoveNextAsync();
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary>
        /// <b>投影链的流式出口同样带覆盖</b>（三个 builder 各自持有该属性，各自要往下传）。
        /// </summary>
        [Fact]
        public void UseMaster_投影Stream_走主库()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                foreach (int id in db.UseMaster().From<OrderProbe>("o").Select(o => o.Id).Stream())
                {
                    break;
                }

                Assert.DoesNotContain(Replica, seen);
                Assert.Contains(Main, seen);
            }
        }

        /// <summary>
        /// <b>没有覆盖时仍然走副本</b>（证明守卫没把默认路由改坏）。
        /// </summary>
        [Fact]
        public void 无覆盖_Stream_走副本()
        {
            List<string> seen = new List<string>();

            using (WaahDBLContext db = CreateRouted(seen))
            {
                foreach (OrderProbe row in db.From<OrderProbe>("o").Stream())
                {
                    break;
                }

                Assert.Contains(Replica, seen);
            }
        }
    }
}
