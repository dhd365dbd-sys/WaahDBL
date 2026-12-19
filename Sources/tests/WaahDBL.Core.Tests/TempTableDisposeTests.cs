using System;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>临时表收尾的异常语义</b>（P37）—— 不连库，用 <see cref="FakeConnection.ExecuteThrows"/> 造失败。
    /// <para>
    /// 契约：<c>Drop()</c> = 「我明确要删，删不掉就报错」；<c>Dispose()</c> = 「using 收尾」，
    /// <b>绝不能抛</b> —— 否则会顶掉 using 体内的原始异常（与 D257 / 258 同一条原则）。
    /// 这两条分开之前，<c>Dispose()</c> 直接转调 <c>Drop()</c>。
    /// </para>
    /// <para>
    /// ★ <b>三个释放入口都要锁</b>：<c>Dispose()</c>、<c>DisposeAsync()</c>（公有 Task 版）、
    /// <c>IAsyncDisposable.DisposeAsync()</c>（<c>await using</c> 走的显式 ValueTask 版）。
    /// P37 复查时就栽在这："同步修了、异步没修" —— 两条异步路径当时还在直接 <c>Drop()</c>。
    /// </para>
    /// <para>
    /// <b>为什么不用真库</b>：SS / PG / SQLite 的 DROP 都是 <c>IF EXISTS</c>（删不存在的表会成功），
    /// Oracle 的 <c>ORA-14452</c> 又要专门夹具 ⇒ 只有假连接能稳定复现「DROP 失败」。
    /// </para>
    /// </summary>
    public class TempTableDisposeTests
    {
        [Table("dispose_probe")]
        public class DisposeProbeRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TempTableTestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>DROP 失败时 Dispose 必须吞掉，且不许假装成功。</b>
        /// <para>
        /// 同一个失败条件下 <c>Drop()</c> 仍然抛 —— 这条同时证明了「吞」只发生在 Dispose，
        /// 不是把 <c>DropCore</c> 的异常处理掉了。
        /// </para>
        /// </summary>
        [Fact]
        public void Dispose_删除失败_不抛且不假装成功()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                TempTable<DisposeProbeRow> table = db.TempTable<DisposeProbeRow>("probe").Create();
                Assert.False(table.IsDropped);

                // 建表已成功，现在让所有后续命令失败（模拟"连接已断 / ORA-14452"）。
                connection.ExecuteThrows = new InvalidOperationException("模拟 DROP 失败");

                // ★ 核心断言：收尾不抛
                table.Dispose();

                // 没删成就不许声称删了 —— 否则调用方会以为表已经没了。
                Assert.False(table.IsDropped);

                // 对照：Drop() 是显式调用，必须把失败说出来。
                Assert.Throws<InvalidOperationException>(delegate { table.Drop(); });
            }
        }

        /// <summary>
        /// 失败后重试能成功：把 <c>ExecuteThrows</c> 撤掉，<c>Drop()</c> 应当立即生效。
        /// <para>
        /// 防的是「Dispose 吞掉之后把对象标成已删除」这类偷懒实现 —— 那样这张表就永远清不掉了。
        /// </para>
        /// </summary>
        [Fact]
        public void 失败后重试_仍能删掉()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                TempTable<DisposeProbeRow> table = db.TempTable<DisposeProbeRow>("probe2").Create();

                connection.ExecuteThrows = new InvalidOperationException("模拟 DROP 失败");
                table.Dispose();
                Assert.False(table.IsDropped);

                // 环境恢复
                connection.ExecuteThrows = null;
                table.Drop();

                Assert.True(table.IsDropped);

                // 幂等：再 Dispose 一次不该做事，也不该抛
                table.Dispose();
            }
        }

        /// <summary>
        /// <b>公有 <c>DisposeAsync()</c> 同样吞</b>（它是用户显式 <c>await table.DisposeAsync()</c> 的入口）。
        /// </summary>
        [Fact]
        public async Task DisposeAsync_删除失败_不抛且不假装成功()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                TempTable<DisposeProbeRow> table = db.TempTable<DisposeProbeRow>("probe_async").Create();

                connection.ExecuteThrows = new InvalidOperationException("模拟 DROP 失败");

                await table.DisposeAsync();     // ★ 不抛

                Assert.False(table.IsDropped);  // ★ 不假装成功
            }
        }

        /// <summary>
        /// <b>接口版 <c>IAsyncDisposable.DisposeAsync()</c> 同样吞</b> —— 这是<b>另一个方法体</b>
        /// （返回 <c>ValueTask</c>），与上面那条公有 <c>Task</c> 版分别命名、分别实现。
        /// <para>
        /// ⚠️ <b>为什么不用 <c>await using</c> 写</b>：本库锁定 <b>C# 6</b>，语言层面没有这个语法
        /// （编译器直接报 CS8059）。而 <c>await using</c> 在 C# 8+ 里编译出来调的**正是**这个显式实现，
        /// 所以「转成接口再 await」与它的调用路径完全一致。
        /// </para>
        /// </summary>
        [Fact]
        public async Task 接口DisposeAsync_删除失败_不抛()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                TempTable<DisposeProbeRow> table = db.TempTable<DisposeProbeRow>("probe_await").Create();

                connection.ExecuteThrows = new InvalidOperationException("模拟 DROP 失败");

                System.IAsyncDisposable asyncDisposable = table;
                await asyncDisposable.DisposeAsync();   // ★ 走 ValueTask 那个实现，不抛

                Assert.False(table.IsDropped);
            }
        }
    }
}
