using System;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 异步流式读取（D237）—— <b>逐条义务验收</b>。
    /// <para>
    /// 这组用例不是「能不能出数据」，而是把手写 <c>IAsyncEnumerable</c> 时必须自己保证的
    /// 9 条义务逐条钉住：① 执行推迟到首次 <c>MoveNextAsync</c>、② <c>Current</c> 语义、
    /// ③ 四条释放路径（读完 / 提前 Dispose / 异常 / <b>读器关闭失败</b>）、④ Dispose 幂等、
    /// ⑤ 异常先释放再原样抛、⑥ 取消的前置检查与逐层透传、⑦ <c>ValueTask</c> 只被消费一次、
    /// ⑧ <b>两个取消令牌合并</b>（手写独有的坑，编译器版本由 <c>[EnumeratorCancellation]</c> 保证）、
    /// ⑨ <b>枚举结束后状态稳定</b>（恒 <c>false</c>、不再碰令牌与读器）。
    /// 另有一条契约：构建期否决不被推迟到枚举点。
    /// </para>
    /// <para>
    /// ★ <b>测试本身就是「C# 6 怎么消费异步流」的示范</b>：本项目锁 C# 6，写不了
    /// <c>await foreach</c>，所以全部用手写展开 —— 那正是 <c>await foreach</c> 编译出来的形状：
    /// <code>
    /// IAsyncEnumerator&lt;T&gt; e = stream.GetAsyncEnumerator(token);
    /// try { while (await e.MoveNextAsync()) { Use(e.Current); } }
    /// finally { await e.DisposeAsync(); }
    /// </code>
    /// </para>
    /// </summary>
    public class AsyncStreamReadTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        private static DataTable BuildOrderRows()
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("lot_no", typeof(string));
            table.Columns.Add("qty", typeof(decimal));
            table.Columns.Add("created_at", typeof(DateTime));
            table.Columns.Add("status", typeof(string));

            table.Rows.Add(1, "A", 10m, new DateTime(2026, 1, 1), "Pending");
            table.Rows.Add(2, "B", 20m, new DateTime(2026, 1, 2), "Paid");
            table.Rows.Add(3, "C", 30m, new DateTime(2026, 1, 3), "Paid");

            return table;
        }

        /// <summary>手写展开 <c>await foreach</c>（C# 6 写法），并保证 Dispose。</summary>
        private static async Task<List<OrderProbe>> DrainAsync(IAsyncEnumerable<OrderProbe> stream)
        {
            List<OrderProbe> rows = new List<OrderProbe>();

            IAsyncEnumerator<OrderProbe> enumerator =
                stream.GetAsyncEnumerator(CancellationToken.None);

            try
            {
                while (await enumerator.MoveNextAsync())
                {
                    rows.Add(enumerator.Current);
                }
            }
            finally
            {
                await enumerator.DisposeAsync();
            }

            return rows;
        }

        // ─────────────────── ① 数据正确性 ───────────────────

        /// <summary>异步流式与 <c>ToList()</c> 逐行等价（行数 / 顺序 / 字段值）。</summary>
        /// <summary>
        /// <b>异步释放路径里，命令必须走 <c>DisposeAsync()</c> 而不是同步 <c>Dispose()</c></b>（P37）。
        /// <para>
        /// 行为上两者大多等价（<c>DbCommand.DisposeAsync</c> 默认就转调 <c>Dispose</c>），
        /// 但真驱动上同步释放可能阻塞（等网络往返收尾），而这条路径本来就是"异步清理"：
        /// 上面 reader 已经是 <c>reader.DisposeAsync()</c>，命令却调同步 <c>Dispose</c> ——
        /// 一处异步、一处同步，就是 AGENTS.md §1.5 说的漂移。
        /// </para>
        /// <para>
        /// 断言用假连接的两个计数器，能<b>区分</b>两种写法：同步 <c>Dispose()</c> 只会加
        /// <c>CommandDisposeCount</c>，只有真走了 <c>DisposeAsync()</c> 才会加
        /// <c>CommandAsyncDisposeCount</c>。
        /// </para>
        /// </summary>
        [Fact]
        public async Task 流式释放_命令走异步接口()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                await DrainAsync(db.From<OrderProbe>().StreamAsync());

                Assert.Equal(1, connection.CommandAsyncDisposeCount);
            }
        }

        [Fact]
        public async Task StreamAsync_逐行产出_与ToList一致()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<OrderProbe> buffered = db.From<OrderProbe>().ToList();

                connection.ReaderResult = BuildOrderRows();

                List<OrderProbe> streamed =
                    await DrainAsync(db.From<OrderProbe>().StreamAsync());

                Assert.Equal(buffered.Count, streamed.Count);
                for (int i = 0; i < buffered.Count; i++)
                {
                    Assert.Equal(buffered[i].Id, streamed[i].Id);
                    Assert.Equal(buffered[i].LotNo, streamed[i].LotNo);
                    Assert.Equal(buffered[i].Qty, streamed[i].Qty);
                }
            }
        }

        /// <summary>空结果集：一次都不产出。</summary>
        [Fact]
        public async Task StreamAsync_空结果_零行()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = new DataTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Empty(await DrainAsync(db.From<OrderProbe>().StreamAsync()));
            }
        }

        // ─────────────────── ② 执行时机（义务 ①）───────────────────

        /// <summary>
        /// <b>★ 义务 ①</b>：<c>StreamAsync()</c> 与 <c>GetAsyncEnumerator</c> 都<b>不发 SQL</b>，
        /// 首次 <c>MoveNextAsync</c> 才发。
        /// </summary>
        [Fact]
        public async Task StreamAsync_调用点与GetEnumerator都不执行_首次MoveNext才执行()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerable<OrderProbe> stream = db.From<OrderProbe>().StreamAsync();
                Assert.Equal(0, connection.ExecutedCount);

                IAsyncEnumerator<OrderProbe> enumerator =
                    stream.GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    Assert.Equal(0, connection.ExecutedCount);

                    Assert.True(await enumerator.MoveNextAsync());
                    Assert.Equal(1, connection.ExecutedCount);

                    Assert.Equal(1, enumerator.Current.Id);
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>与同步版同口径：枚举两次执行两次。</summary>
        [Fact]
        public async Task StreamAsync_枚举两次_执行两次()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerable<OrderProbe> stream = db.From<OrderProbe>().StreamAsync();

                await DrainAsync(stream);

                connection.ReaderResult = BuildOrderRows();
                await DrainAsync(stream);

                Assert.Equal(2, connection.ExecutedCount);
            }
        }

        // ─────────────────── ③ 四条释放路径（义务 ③④⑤）───────────────────

        /// <summary>
        /// <b>★ 义务 ③</b>：提前 <c>DisposeAsync</c>（等价 <c>await foreach</c> + <c>break</c>）后，
        /// 同一 Context 必须还能查。
        /// <para>
        /// 这条同时验「读器释放」与「读器作用域归零」：任一没做，下一条查询都会撞 D236 的排他守卫。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_提前Dispose_同Context可继续查询()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    Assert.True(await enumerator.MoveNextAsync());
                    Assert.Equal(1, enumerator.Current.Id);
                    // 只读一行就走
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }

                connection.ReaderResult = BuildOrderRows();
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
            }
        }

        /// <summary>
        /// <b>★ 义务 ④</b>：<c>DisposeAsync</c> 幂等 —— <c>await foreach</c> 的
        /// <c>finally</c> 会再调一次，重复释放不能炸。
        /// </summary>
        [Fact]
        public async Task StreamAsync_Dispose两次_不抛()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                await enumerator.MoveNextAsync();
                await enumerator.DisposeAsync();
                await enumerator.DisposeAsync();   // 不抛即通过

                // 释放之后继续 MoveNext 应返回 false（不抛、不复活读器）。
                Assert.False(await enumerator.MoveNextAsync());

                connection.ReaderResult = BuildOrderRows();
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
            }
        }

        /// <summary>
        /// <b>★ 义务 ③（D238 复核 C）</b>：<b>正常读完</b>就释放读器，不必等 <c>DisposeAsync</c>。
        /// <para>
        /// 同步版天然如此：迭代器在 <c>while (reader.Read())</c> 结束后立刻离开 <c>using</c> 块。
        /// 首版异步版把释放全推给 <c>DisposeAsync</c> —— 于是「读到 <c>false</c>」与「资源释放」
        /// 之间有一个窗口：C# 6 用户只能手写展开，看到 <c>false</c> 就以为结束、漏掉 <c>finally</c>，
        /// 读器与连接就一直被占着直到 GC。
        /// </para>
        /// <para>
        /// 断言方式：读完时<b>还</b>没调 <c>DisposeAsync</c>，读器的 <c>Dispose</c> 必须已经发生，
        /// 且同 Context 能继续查询（证明读器作用域也退了）。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_读完即释放_不必等DisposeAsync()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            DisposeCountingReader counting = null;
            connection.ReaderFactory = delegate(DataTable table)
            {
                counting = new DisposeCountingReader(table);
                return counting;
            };

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                while (await enumerator.MoveNextAsync())
                {
                }

                // ★ 关键：此时一次 DisposeAsync 都还没调。
                Assert.Equal(1, counting.DisposeCount);

                connection.ReaderFactory = null;
                connection.ReaderResult = BuildOrderRows();

                // 作用域也归零了。
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);

                // 再调一次释放：幂等，不重复释放读器。
                await enumerator.DisposeAsync();
                Assert.Equal(1, counting.DisposeCount);
            }
        }

        /// <summary>
        /// <b>★ 义务 ④（D238 复核 E）</b>：第二次 <c>DisposeAsync</c> 必须<b>等第一个真正完成</b>，
        /// 而不是立刻返回一个已完成的 <c>ValueTask</c>。
        /// <para>
        /// 「Dispose 返回」≠「资源已释放」—— 单线程顺序调用碰不到，但 <c>await using</c>
        /// 与后台取消并存时会咬人（取消线程先跑完，主线程以为资源已退，接着建下一条命令撞守卫）。
        /// </para>
        /// <para>
        /// 断言方式：用 <see cref="BlockingDisposeReader"/> 把第一次释放停在半路，
        /// 第二次的 Task 必须<b>仍未完成</b>；放行后两者一起完成，且读器只被释放一次。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_重复Dispose_第二个等第一个真正完成()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            BlockingDisposeReader blocking = null;
            connection.ReaderFactory = delegate(DataTable table)
            {
                blocking = new BlockingDisposeReader(table);
                return blocking;
            };

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                Assert.True(await enumerator.MoveNextAsync());

                ValueTask first = enumerator.DisposeAsync();

                Task entered = await Task.WhenAny(blocking.Entered, Task.Delay(5000));
                Assert.Same(blocking.Entered, entered);

                ValueTask second = enumerator.DisposeAsync();
                Task secondTask = second.AsTask();

                // ★ 第一次还挂在释放里：第二次绝不能先完成。
                Task raced = await Task.WhenAny(secondTask, Task.Delay(200));
                Assert.NotSame(secondTask, raced);
                Assert.Equal(0, blocking.CompletedDisposeCount);

                blocking.Release();

                await first;
                await secondTask;

                Assert.Equal(1, blocking.CompletedDisposeCount);
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑤ + ⑥</b>：枚举中途取消 ⇒ 抛 <see cref="OperationCanceledException"/>，
        /// 并且<b>异常路径上也把读器释放掉</b>（随后同 Context 能继续查）。
        /// </summary>
        [Fact]
        public async Task StreamAsync_中途取消_抛出且释放读器()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(cts.Token)
                        .GetAsyncEnumerator(cts.Token);

                try
                {
                    Assert.True(await enumerator.MoveNextAsync());
                    cts.Cancel();   // ← 读了一行之后取消

                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        delegate { return enumerator.MoveNextAsync().AsTask(); });
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }

                connection.ReaderResult = BuildOrderRows();
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑥</b>：令牌在<b>开读器之前</b>就被检查 —— 已取消时一条 SQL 都不发。
        /// </summary>
        [Fact]
        public async Task StreamAsync_预取消_不发SQL()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();

                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(cts.Token)
                        .GetAsyncEnumerator(cts.Token);

                try
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        delegate { return enumerator.MoveNextAsync().AsTask(); });

                    Assert.Equal(0, connection.ExecutedCount);

                    // ★ 义务 ⑥ 的「省一次连接往返」：连驱动都没走到。
                    //   只断言 ExecutedCount 是**不够**的 —— 假命令自己也会检查令牌并抛，
                    //   于是「库有没有前置检查」在它身上完全看不出来。
                    //   （变异测试 M10 = 删掉前置检查，就是靠这一行才抓住的。）
                    Assert.Equal(0, connection.ReaderOpenAttempts);
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// <b>★ 释放不变式（D240）</b>：异常路径释放过之后，<c>DisposeAsync</c> 返回的必须
        /// <b>是同一个 <c>Task</c></b>，而不是「再新建一个空 Task」。
        /// <para>
        /// <b>为什么需要</b>：D239 给 <c>DisposeAsync</c> 立的语义是「第二个调用返回 = 第一个已真正完成」。
        /// 但只要有一条释放路径（当时是同步的 <c>DisposeQuietly</c>）没把 <c>_disposeTask</c> 填上，
        /// 异常之后的 <c>DisposeAsync</c> 就会新建一个空 Task —— 语义不成立，还多一次分配。
        /// 这是「同一个不变式两个出口、只修了一个」的典型形态。
        /// </para>
        /// <para>
        /// 断言方式：反射读私有字段 <c>_disposeTask</c>（异常路径后必须已非 null），
        /// 再与 <c>DisposeAsync().AsTask()</c> 比<b>引用相等</b>。
        /// 字段改名会让 <c>Assert.NotNull(field)</c> 直接红，不会静默失效。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_异常路径后_Dispose仍是同一个Task()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(cts.Token)
                        .GetAsyncEnumerator(cts.Token);

                Assert.True(await enumerator.MoveNextAsync());

                cts.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    delegate { return enumerator.MoveNextAsync().AsTask(); });

                FieldInfo field = enumerator.GetType().GetField(
                    "_disposeTask",
                    BindingFlags.Instance | BindingFlags.NonPublic);

                Assert.NotNull(field);

                Task cached = (Task)field.GetValue(enumerator);

                // ★ 关键：异常路径已经释放过，这个字段必须已经填上。
                Assert.NotNull(cached);

                // 之后每次 DisposeAsync 都返回同一个 Task。
                Assert.Same(cached, enumerator.DisposeAsync().AsTask());
                Assert.Same(cached, enumerator.DisposeAsync().AsTask());
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑤ 的兜底</b>：枚举中途抛异常、而调用方<b>忘了</b> <c>DisposeAsync</c>，
        /// 读器也必须已经被释放。
        /// <para>
        /// 为什么要专门测「忘了 Dispose」：<c>await foreach</c> 会替调用方释放，但手写展开
        /// （C# 6 用户唯一的选择）很容易漏掉 <c>finally</c>。实现里在异常路径上<b>主动</b>
        /// 释放，就是为了让「漏写 finally」只损失性能、不损失正确性。
        /// </para>
        /// <para>
        /// 断言方式：不调用 DisposeAsync，直接看同 Context 能否继续查询 ——
        /// 若读器还开着，会撞 D236 的排他守卫。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_异常后调用方忘记Dispose_仍不泄漏()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(cts.Token)
                        .GetAsyncEnumerator(cts.Token);

                Assert.True(await enumerator.MoveNextAsync());
                cts.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    delegate { return enumerator.MoveNextAsync().AsTask(); });

                // ★ 故意不 DisposeAsync —— 实现里的异常路径必须已经把资源退掉。

                connection.ReaderResult = BuildOrderRows();
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
            }
        }

        /// <summary>循环体里再发查询 ⇒ D236 的守卫先于驱动报错。</summary>
        [Fact]
        public async Task StreamAsync_循环内再查_抛出带出路的错误()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    Assert.True(await enumerator.MoveNextAsync());

                    InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                        delegate { db.From<OrderProbe>().ToList(); });

                    Assert.Contains("流式读器", ex.Message);
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }

                connection.ReaderResult = BuildOrderRows();
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
            }
        }

        /// <summary>
        /// <b>★ 义务 ③（OpenAsync 的失败路径）</b>：开读器就抛异常时，
        /// 命令行与读器作用域<b>都必须退掉</b>。
        /// <para>
        /// 这条是变异测试 M6 暴露出来的空白：把 <c>OpenAsync</c> 的 <c>catch</c> 清空
        /// （既不 <c>scope.Dispose()</c> 也不 <c>command.Dispose()</c>），
        /// 原有 16 条用例<b>全部照绿</b> —— 因为没有任何用例走到「执行阶段才失败」。
        /// </para>
        /// <para>
        /// 两条断言各管一件事：<c>CommandDisposeCount</c> 管命令（否则长生命周期 Context
        /// 上会积压未释放的语句句柄），后续查询管作用域（漏了就是永久污染）。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_开读器失败_命令与作用域仍释放()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();
            connection.ReaderThrows = new InvalidOperationException("模拟连接断开");

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                await Assert.ThrowsAnyAsync<InvalidOperationException>(
                    delegate { return enumerator.MoveNextAsync().AsTask(); });

                // ① 命令：必须在 OpenAsync 的 catch 里退掉。
                //    要在下一条查询之前断言 —— ToList 自己也会建一条命令并释放它。
                Assert.Equal(1, connection.CommandDisposeCount);

                // ② 作用域：没退就一定撞 D236 的排他守卫。
                connection.ReaderThrows = null;
                connection.ReaderResult = BuildOrderRows();
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);

                await enumerator.DisposeAsync();
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑤（OpenAsync 的失败路径）</b>：开读器失败、<b>而释放也失败</b>时，
        /// 调用方必须看到<b>真正的原因</b>，不能被释放期异常顶掉。
        /// <para>
        /// 首版 <c>OpenAsync</c> 的 catch 是裸的 <c>scope.Dispose(); command.Dispose(); throw;</c> ——
        /// 命令释放一抛（真实驱动关闭语句句柄时网络断 / 游标失效），
        /// 「连接断开」就被「释放也失败」覆盖。同一个类里 <c>DisposeQuietly</c> 却吞掉释放异常，
        /// <b>两条失败路径口径相反</b> —— 于是「调用方看到哪个错」取决于驱动在关闭时做了什么。
        /// </para>
        /// <para>
        /// ★ 这条是变异测试抓不到的（M6 只验了「有没有释放」，没验「报哪个错」）：
        /// 它由**逐行审查发现的「同一类里两条路径不一致」**找出，与缺陷三同一来源。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_开读器失败且命令释放也失败_原始异常优先()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = new DataTable();
            connection.ReaderThrows = new InvalidOperationException("连接断开");
            connection.CommandDisposeThrows = new ApplicationException("释放也失败");

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    Exception ex = await Record.ExceptionAsync(
                        delegate { return enumerator.MoveNextAsync().AsTask(); });

                    Assert.NotNull(ex);
                    Assert.Equal("连接断开", ex.Message);
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑥（快路径的令牌透传）</b>：读到<b>第二行</b>时取消，也必须能打断挂起的
        /// <c>ReadAsync</c>。
        /// <para>
        /// <b>为什么还要这一条</b>：上一条（读第一行时取消）走的是 <c>OpenAndMoveNextAsync</c>，
        /// 而<b>每行的主路径</b>是 <c>MoveNextAsync</c> 里的快路径 —— 两条路的 <c>ReadAsync</c>
        /// 是两处独立代码。变异测试 M11 只把快路径换成 <c>ReadAsync(None)</c> 时，
        /// 原来那条用例<b>照样全绿</b>（它压根没走到快路径）。
        /// 用 <see cref="BlockingReadReader"/> 的 <c>blockAfterReads = 1</c> 才能在第二行挂住。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_第二行取消_能打断挂起的ReadAsync()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            BlockingReadReader blocking = null;
            TaskCompletionSource<BlockingReadReader> created =
                new TaskCompletionSource<BlockingReadReader>();

            connection.ReaderFactory = delegate(DataTable table)
            {
                BlockingReadReader reader = new BlockingReadReader(table, 1);
                blocking = reader;
                created.TrySetResult(reader);
                return reader;
            };

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(cts.Token)
                        .GetAsyncEnumerator(cts.Token);

                try
                {
                    // 第一行：正常读出（走首次路径）。
                    Assert.True(await enumerator.MoveNextAsync());

                    // 第二行：挂在快路径的 ReadAsync 上。
                    Task<bool> moving = enumerator.MoveNextAsync().AsTask();

                    Task entered = await Task.WhenAny(blocking.Entered, Task.Delay(5000));
                    Assert.Same(blocking.Entered, entered);

                    cts.Cancel();

                    Task finished = await Task.WhenAny(moving, Task.Delay(5000));
                    Assert.Same(moving, finished);

                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        delegate { return moving; });
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑤（首次物化失败）</b>：第一行就物化失败时，读器与作用域仍须释放。
        /// <para>
        /// 变异测试 M4（删掉 <c>OpenAndMoveNextAsync</c> 的 <c>DisposeQuietly</c>）
        /// 原来<b>全绿</b> —— 因为没有任何用例让 <c>_readRow</c> 抛。
        /// 这里把 Id 列造成字符串 <c>"abc"</c>，物化到 <c>int</c> 时必抛。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_首行物化失败_仍释放读器()
        {
            FakeConnection connection = new FakeConnection();

            DataTable broken = new DataTable();
            broken.Columns.Add("Id", typeof(string));      // ← 类型不对，物化 int 时抛
            broken.Columns.Add("lot_no", typeof(string));
            broken.Columns.Add("qty", typeof(decimal));
            broken.Columns.Add("created_at", typeof(DateTime));
            broken.Columns.Add("status", typeof(string));
            broken.Rows.Add("abc", "A", 10m, new DateTime(2026, 1, 1), "Pending");

            connection.ReaderResult = broken;

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    await Assert.ThrowsAnyAsync<Exception>(
                        delegate { return enumerator.MoveNextAsync().AsTask(); });

                    // 若没释放，读器作用域还在 ⇒ 这条查询会撞 D236 守卫。
                    connection.ReaderResult = BuildOrderRows();
                    Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑥（令牌透传到 <c>ReadAsync</c>）</b>：取消必须能打断<b>正在等待</b>的读。
        /// <para>
        /// 这条是变异测试 M11 暴露出来的空白：把 <c>_reader.ReadAsync(_token)</c> 改成
        /// <c>ReadAsync(CancellationToken.None)</c>，原有 16 条用例<b>全部照绿</b> ——
        /// 因为 <see cref="DataTableReader"/> 的读<b>立即完成</b>，令牌传不传没有区别。
        /// 其余取消用例都在「两次 MoveNext 之间」取消，那时拦住它的是前置检查，与这里无关。
        /// </para>
        /// <para>
        /// 用 <see cref="BlockingReadReader"/> 让 <c>ReadAsync</c> 真正挂住：
        /// 令牌没透传 ⇒ 它永不返回 ⇒ 断言超时变红。<b>这是唯一能区分二者的观测方式。</b>
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_读期间取消_能打断挂起的ReadAsync()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            BlockingReadReader blocking = null;
            TaskCompletionSource<BlockingReadReader> created =
                new TaskCompletionSource<BlockingReadReader>();

            connection.ReaderFactory = delegate(DataTable table)
            {
                BlockingReadReader reader = new BlockingReadReader(table);
                blocking = reader;
                created.TrySetResult(reader);
                return reader;
            };

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(cts.Token)
                        .GetAsyncEnumerator(cts.Token);

                try
                {
                    Task<bool> moving = enumerator.MoveNextAsync().AsTask();

                    // 读器是在 ExecuteReaderAsync 里建出来的，此时 MoveNext 已挂起 ——
                    // 必须等「已创建」的信号，不能靠 sleep 猜。
                    Task made = await Task.WhenAny(created.Task, Task.Delay(5000));
                    Assert.Same(created.Task, made);
                    Assert.NotNull(blocking);

                    // 再等它真的进到 ReadAsync。
                    Task entered = await Task.WhenAny(blocking.Entered, Task.Delay(5000));
                    Assert.Same(blocking.Entered, entered);

                    cts.Cancel();

                    Task finished = await Task.WhenAny(moving, Task.Delay(5000));

                    // ★ 关键断言：读必须**因为取消**而结束，而不是「反正读完了」。
                    Assert.Same(moving, finished);

                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        delegate { return moving; });
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        // ─────────────────── ④ 枚举结束后的状态（D238 复核 A/B）───────────────────

        /// <summary>
        /// <b>★ 复核 A</b>：读完（已经返回过一次 <c>false</c>）之后取消令牌，
        /// <c>MoveNextAsync</c> 仍须返回 <c>false</c>，<b>不得</b>抛取消异常。
        /// <para>
        /// 同步版没有这个歧义：迭代器状态机停在 <c>yield break</c>，之后每次 <c>MoveNext</c>
        /// 都是 <c>false</c>。首版异步实现把「查令牌」放在所有分支之前 ⇒ 枚举结束后取消会抛 ——
        /// 同一份代码两个出口的语义不一致，且这种不一致只会在「已读完 + 期间被取消」时出现，
        /// 日常几乎碰不到，正好是最容易漏到生产的那类。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_枚举结束后取消_仍返回false()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(cts.Token)
                        .GetAsyncEnumerator(cts.Token);

                try
                {
                    while (await enumerator.MoveNextAsync())
                    {
                    }

                    Assert.False(await enumerator.MoveNextAsync());

                    cts.Cancel();

                    // 枚举已结束 ⇒ 取消不该把 false 变成异常。
                    Assert.False(await enumerator.MoveNextAsync());
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// <b>★ 复核 B</b>：读完之后再调 <c>MoveNextAsync</c>，<b>不得再碰读器</b>。
        /// <para>
        /// 首版会再走一遍 <c>ReadAsync</c>。<see cref="DataTableReader"/> 对此很宽容
        /// （一直返回 <c>false</c>），所以原有 18 条用例全都发现不了；但真驱动不保证宽容 ——
        /// 部分实现结果集关闭后 <c>Read</c> 直接抛。
        /// 用 <see cref="OnceOnlyReader"/> 把「多读一次」变成可见的异常。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_枚举结束后再MoveNext_不再碰读器()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            OnceOnlyReader onceOnly = null;
            connection.ReaderFactory = delegate(DataTable table)
            {
                onceOnly = new OnceOnlyReader(table);
                return onceOnly;
            };

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    while (await enumerator.MoveNextAsync())
                    {
                    }

                    // 底层读器已返回过 false；若实现再 Read 一次，这个替身会直接抛。
                    Assert.False(await enumerator.MoveNextAsync());
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }

            Assert.True(onceOnly.ReachedEnd);
        }

        // ─────────────────── ⑤ 令牌合并（义务 ⑧）───────────────────

        /// <summary>
        /// <b>★ 义务 ⑧ 分支 a</b>：token 只给了 <c>StreamAsync</c>，枚举器拿到的是
        /// <see cref="CancellationToken.None"/> —— 仍必须生效。
        /// <para>
        /// 这正是 C# 8 <c>await foreach</c> 的<b>默认形状</b>：编译器调
        /// <c>GetAsyncEnumerator(CancellationToken.None)</c>，不会把
        /// <c>StreamAsync(ct)</c> 的 token 带进去（那是 <c>.WithCancellation()</c> 才做的事）。
        /// </para>
        /// <para>
        /// <b>D237 首版在这里就是错的</b>：token 压根没被传进 <c>AsyncQueryStream</c>，
        /// 于是 <c>StreamAsync(ct)</c> 的取消<b>完全无效</b>，而且失败方式是静默的
        /// （取消不发生，SQL 照发）—— 没有任何异常可循。
        /// 既有两条取消用例都<b>同时</b>给两处传了同一个 token，正好把这个洞遮住。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_令牌只在可枚举对象上_仍生效()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();

                IAsyncEnumerable<OrderProbe> stream = db.From<OrderProbe>().StreamAsync(cts.Token);

                // await foreach 的形状：枚举器那侧是 None。
                IAsyncEnumerator<OrderProbe> enumerator =
                    stream.GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        delegate { return enumerator.MoveNextAsync().AsTask(); });

                    // 取消必须发生在开读器之前：一条 SQL 都不该发出去。
                    Assert.Equal(0, connection.ExecutedCount);
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑧ 分支 b</b>：<c>StreamAsync()</c> 不传，token 只给了
        /// <c>GetAsyncEnumerator</c>（<c>.WithCancellation()</c> 的形状）—— 仍必须生效。
        /// </summary>
        [Fact]
        public async Task StreamAsync_令牌只在枚举器上_仍生效()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();

                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync()
                        .GetAsyncEnumerator(cts.Token);

                try
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        delegate { return enumerator.MoveNextAsync().AsTask(); });

                    Assert.Equal(0, connection.ExecutedCount);
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// <b>★ 义务 ⑧ 分支 c</b>：两处给了<b>不同</b>的令牌 ⇒ 任一取消都必须生效
        /// （链接源），而不是「后一个覆盖前一个」。
        /// <para>
        /// 两行 <see cref="InlineDataAttribute"/> 分别取消「可枚举对象上那个」和「枚举器上那个」，
        /// 单独测任一边都发现不了「只取其一」的实现。
        /// </para>
        /// </summary>
        /// <param name="cancelStreamToken"><c>true</c> = 取消 <c>StreamAsync</c> 那个。</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task StreamAsync_两个不同令牌_任一取消都生效(bool cancelStreamToken)
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource streamCts = new CancellationTokenSource())
            using (CancellationTokenSource enumeratorCts = new CancellationTokenSource())
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(streamCts.Token)
                        .GetAsyncEnumerator(enumeratorCts.Token);

                try
                {
                    if (cancelStreamToken)
                    {
                        streamCts.Cancel();
                    }
                    else
                    {
                        enumeratorCts.Cancel();
                    }

                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        delegate { return enumerator.MoveNextAsync().AsTask(); });

                    Assert.Equal(0, connection.ExecutedCount);
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// <b>★ 义务 ③ 的第二缺口</b>：读器<b>关闭抛异常</b>时，命令行与读器作用域仍须退掉。
        /// <para>
        /// 首版释放是三个顺序 <c>if</c>：读器一抛，<c>command.Dispose()</c> 与
        /// <c>scope.Dispose()</c> 被整段跳过 ⇒ <c>_openReaderCount</c> 永不归零 ⇒
        /// 该 Context <b>此后每条查询</b>都撞排他守卫。这是<b>永久性污染</b>，
        /// 比那个「关闭失败」的原始错误严重得多。
        /// </para>
        /// <para>
        /// 同步版不会有这个问题：<c>using</c> 嵌套展开成嵌套 <c>finally</c>，
        /// 前一个释放抛异常，后两个照样执行。本用例要求的正是这个形状。
        /// </para>
        /// <para>
        /// 断言方式：不检查内部计数，直接看同 Context 能否继续查询 ——
        /// 作用域没退就一定撞守卫，无法蒙混。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_读器关闭抛异常_命令与作用域仍释放()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();
            connection.ReaderFactory =
                delegate(DataTable table) { return new ThrowingOnDisposeReader(table); };

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                Assert.True(await enumerator.MoveNextAsync());

                // 关闭失败可以抛给调用方（同步版也会抛）—— 但资源必须已经退干净。
                await Assert.ThrowsAnyAsync<InvalidOperationException>(
                    delegate { return enumerator.DisposeAsync().AsTask(); });

                connection.ReaderFactory = null;
                connection.ReaderResult = BuildOrderRows();

                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
            }
        }

        // ─────────────────── ⑥ 性能回归（D238 复核 D）───────────────────

        /// <summary>
        /// <b>★ 同步完成的驱动上，每行不分配 <c>Task</c></b>。
        /// <para>
        /// 首版每行都走一次 <c>async Task&lt;bool&gt;</c> 方法 ⇒ 每行一个 <c>Task&lt;bool&gt;</c>。
        /// 现在同步完成时直接构造 <c>ValueTask</c>（struct，零分配），只有真异步才分配。
        /// 实测 1000 行：<b>217.6 → 145.6 B/行</b>（省 72 B/行，约 33%）；按 1000 万行算差 720 MB。
        /// </para>
        /// <para>
        /// <b>阈值怎么取</b>：当前实测约 145 KB（剩下的是物化开销），回退成「每行一个 Task」
        /// 会到约 217 KB。取 180 KB —— 中间留 24% 余量，容忍 JIT / 平台差异，但仍能抓住回退。
        /// 这条是<b>性能回归钉</b>，不是性能断言（不做绝对值考核）。
        /// </para>
        /// </summary>
        [Fact]
        public void StreamAsync_同步完成的驱动_每行不分配Task()
        {
            const int rows = 1000;

            FakeConnection connection = new FakeConnection();
            DataTable table = BuildManyOrderRows(rows);

            using (WaahDBLContext db = CreateContext(connection))
            {
                // 取 3 次的最小值：过滤 tier-0 JIT 与 GC 噪声。
                // 每次都要重置 ReaderResult（枚举完会释放读器）。
                long best = long.MaxValue;

                for (int i = 0; i < 3; i++)
                {
                    connection.ReaderResult = table;

                    long allocated = MeasureStreamAllocation(db);

                    if (allocated < best)
                    {
                        best = allocated;
                    }
                }

                Assert.True(
                    best < 180000,
                    "1000 行分配了 " + best + " 字节（约 " + (best / rows)
                    + " B/行）。快路径可能已被回退成「每行一个 Task」。");
            }
        }

        /// <summary>
        /// 测量「枚举 1000 行」的分配。<b>同步等待</b>（<c>GetAwaiter().GetResult()</c>），
        /// 避免 <c>async</c> 状态机本身污染测量；数据源同步完成，不会真阻塞。
        /// </summary>
        private static long MeasureStreamAllocation(WaahDBLContext db)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();

            IAsyncEnumerator<OrderProbe> enumerator =
                db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

            try
            {
                while (enumerator.MoveNextAsync().GetAwaiter().GetResult())
                {
                }
            }
            finally
            {
                enumerator.DisposeAsync().GetAwaiter().GetResult();
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        /// <summary>造 <paramref name="count"/> 行数据（性能用例用）。</summary>
        private static DataTable BuildManyOrderRows(int count)
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("lot_no", typeof(string));
            table.Columns.Add("qty", typeof(decimal));
            table.Columns.Add("created_at", typeof(DateTime));
            table.Columns.Add("status", typeof(string));

            for (int i = 1; i <= count; i++)
            {
                table.Rows.Add(i, "A", 10m, new DateTime(2026, 1, 1), "Pending");
            }

            return table;
        }

        /// <summary>逐行读但不留存（排除 <c>List</c> 增长带来的分配）。</summary>
        private static async Task DrainWithoutMaterializing(WaahDBLContext db)
        {
            IAsyncEnumerator<OrderProbe> enumerator =
                db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

            try
            {
                while (await enumerator.MoveNextAsync())
                {
                    if (enumerator.Current == null)
                    {
                        throw new InvalidOperationException("物化结果不应为 null");
                    }
                }
            }
            finally
            {
                await enumerator.DisposeAsync();
            }
        }

        // ─────────────────── ⑦ 构建期否决不被推迟 ───────────────────

        /// <summary>
        /// 与同步版同口径：非法 SQL 在 <c>StreamAsync()</c> <b>调用点</b>就抛（渲染不推迟）。
        /// </summary>
        [Fact]
        public void StreamAsync_非法SQL在调用点抛_不拖到枚举()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Select(o => new { Id = o.Id, G = Sql.Func.Grouping(o.Id) })
                        .StreamAsync();
                });

                Assert.Equal(0, connection.ExecutedCount);
            }
        }

        // ─────────────────── ⑧ AOP 开启后的异步语义（D240）───────────────────

        /// <summary>
        /// <b>★ 并发释放（D240）</b>：枚举线程卡在 <c>ExecuteReaderAsync</c> 时，另一线程调
        /// <c>DisposeAsync</c> —— 刚建出来的读器必须被退掉，不能因为「释放时字段还是 null」而漏掉。
        /// <para>
        /// 首版的 <c>OpenAsync</c> 在 <c>await</c> 之后直接把读器写进字段。若这期间
        /// <c>DisposeAsync</c> 已经跑完（它取到的字段全是 null），这个读器就<b>再也没人释放</b>：
        /// 连接被占、读器作用域永不归零，此后该 Context 的每条查询都撞守卫。
        /// 单线程用法碰不到，但它与 D239 立的「重复 Dispose 必须等」是同一类并发语义。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_枚举中并发Dispose_刚建的读器仍被释放()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            TaskCompletionSource<bool> gate = new TaskCompletionSource<bool>();
            connection.ExecuteGate = gate.Task;

            using (WaahDBLContext db = CreateContext(connection))
            {
                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                Task<bool> moving = enumerator.MoveNextAsync().AsTask();

                // 确认已经卡在 ExecuteReaderAsync。
                Task entered = await Task.WhenAny(connection.ExecuteEntered.Task, Task.Delay(5000));
                Assert.Same(connection.ExecuteEntered.Task, entered);

                // 此时释放：字段还没赋值，DisposeCoreAsync 看到的是空。
                Task disposing = enumerator.DisposeAsync().AsTask();
                await Task.WhenAny(disposing, Task.Delay(5000));
                Assert.True(disposing.IsCompleted);

                // 放行：读器建出来之后，必须发现「已经释放了」并自己退掉。
                gate.TrySetResult(true);

                await Assert.ThrowsAnyAsync<ObjectDisposedException>(
                    delegate { return moving; });

                // 若漏了，读器作用域还在 ⇒ 这条查询会撞 D236 守卫。
                connection.ExecuteGate = null;
                connection.ReaderResult = BuildOrderRows();
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
            }
        }

        /// <summary>
        /// <b>★ 订阅 <c>Aop.Executed</c> 之后，读仍必须是真的异步</b>。
        /// <para>
        /// <b>这是本轮最严重的缺陷</b>：订阅 AOP 后命令被 <c>AopDbCommand</c> 包一层，
        /// 返回的读器变成 <c>AopDataReader</c> —— 而它当时只重写了同步 <c>Read()</c>，
        /// <b>没有重写 <c>ReadAsync</c></b>。基类 <c>DbDataReader.ReadAsync</c> 的默认实现是
        /// 「调同步 <c>Read()</c> 再包一个已完成的 Task」，于是：
        /// ① <c>StreamAsync</c> 的每一行都变成<b>同步阻塞读</b>（「取数不占线程」静默失效）；
        /// ② 每行还多分配一个 <c>Task</c>，正好抵消 D239 的快路径。
        /// 两者都不报错、不留痕 —— 只有把「订阅 AOP」和「异步流」放进同一个用例才看得见。
        /// </para>
        /// <para>
        /// 断言方式：用 <see cref="BlockingReadReader"/>（只有重写 <c>ReadAsync</c> 才会挂住）。
        /// 若包装层没有转发，基类会走同步 <c>Read()</c> 立即返回 ⇒ 这里等不到 <c>Entered</c>。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_订阅Aop后_读仍走异步路径()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            BlockingReadReader blocking = null;
            TaskCompletionSource<BlockingReadReader> created =
                new TaskCompletionSource<BlockingReadReader>();

            connection.ReaderFactory = delegate(DataTable table)
            {
                BlockingReadReader reader = new BlockingReadReader(table);
                blocking = reader;
                created.TrySetResult(reader);
                return reader;
            };

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                int executed = 0;
                db.Aop.Executed += delegate(object sender, AopExecutedEventArgs e) { executed++; };

                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync(cts.Token)
                        .GetAsyncEnumerator(cts.Token);

                try
                {
                    Task<bool> moving = enumerator.MoveNextAsync().AsTask();

                    // 读器是在 ExecuteReaderAsync 里建出来的，此时 MoveNext 已挂起。
                    Task made = await Task.WhenAny(created.Task, Task.Delay(5000));
                    Assert.Same(created.Task, made);
                    Assert.NotNull(blocking);

                    Task entered = await Task.WhenAny(blocking.Entered, Task.Delay(5000));
                    Assert.Same(blocking.Entered, entered);

                    cts.Cancel();

                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        delegate { return moving; });
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }

                // 订阅生效（否则上面的 WrapForAop 根本没包读器，用例也就白测了）。
                Assert.Equal(1, executed);
            }
        }

        /// <summary>
        /// <b>★ 订阅 <c>Aop.Executed</c> 之后，释放也必须走内层的 <c>DisposeAsync</c></b>。
        /// <para>
        /// 同一处缺陷的另一半：<c>AopDataReader</c> 当时也没重写 <c>DisposeAsync</c>，
        /// 于是内层读器的异步关闭从未被调用（基类默认实现走同步 <c>Dispose()</c>）。
        /// 对 <c>StreamAsync</c> 这种「读完即释放」的路径来说，这是每次都发生的。
        /// </para>
        /// </summary>
        [Fact]
        public async Task StreamAsync_订阅Aop后_释放仍走异步路径()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            BlockingDisposeReader blocking = null;
            connection.ReaderFactory = delegate(DataTable table)
            {
                blocking = new BlockingDisposeReader(table);
                return blocking;
            };

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Aop.Executed += delegate(object sender, AopExecutedEventArgs e) { };

                IAsyncEnumerator<OrderProbe> enumerator =
                    db.From<OrderProbe>().StreamAsync().GetAsyncEnumerator(CancellationToken.None);

                Assert.True(await enumerator.MoveNextAsync());

                ValueTask disposing = enumerator.DisposeAsync();

                // 只有转发到内层的 DisposeAsync，才会挂在这里。
                Task entered = await Task.WhenAny(blocking.Entered, Task.Delay(5000));
                Assert.Same(blocking.Entered, entered);

                blocking.Release();
                await disposing;

                Assert.Equal(1, blocking.CompletedDisposeCount);
            }
        }
    }
}
