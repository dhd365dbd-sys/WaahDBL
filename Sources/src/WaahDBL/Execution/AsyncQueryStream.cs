using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>异步流式读取的执行核心</b>（D237）—— <see cref="QueryStream"/> 的异步孪生。
    /// <para>
    /// <b>为什么是手写类而不是 <c>async</c> 迭代器</b>：<c>async IAsyncEnumerable&lt;T&gt;</c> +
    /// <c>yield return</c> 是 C# 8 语法，本库锁在 C# 6。手写等价物在能力上完全一样，
    /// 代价是下面这 9 条原本由编译器保证的事，现在必须逐条自己保证 ——
    /// 故每一条都在代码里标了编号，改动时**不要删掉任何一条**。
    /// </para>
    /// <para>
    /// <b>★ 为什么<b>做</b>「零分配快路径」（D239 订正）</b>：首版曾以「多一条测不到的分支」为由
    /// 不做，那个理由<b>是错的</b> —— 同步完成恰恰是<b>每行的主路径</b>（<c>DataTableReader</c>
    /// 与多数真驱动都同步完成），异步反而是要靠 <c>BlockingReadReader</c> 才测得出来的少数派。
    /// 实测 1000 行：<b>217.6 → 145.6 B/行</b>（省 72 B/行，约 33%；1000 万行差约 720 MB）。
    /// 现在 <see cref="Enumerator.MoveNextAsync"/> 在 <c>ReadAsync</c> 同步完成时直接构造
    /// <c>ValueTask&lt;bool&gt;</c>（struct，零分配），只有真异步才进 async 方法。
    /// </para>
    /// <para>
    /// <b>与同步版的语义完全一致</b>（见 <c>ITerminal&lt;T&gt;.StreamAsync</c>）：
    /// 渲染在调用点（构建期守卫立刻跑）、执行推迟到首次 <c>MoveNextAsync</c>、
    /// 枚举几次执行几次、读器独占连接。
    /// </para>
    /// </summary>
    /// <typeparam name="T">行类型。</typeparam>
    internal sealed class AsyncQueryStream<T> : IAsyncEnumerable<T>
    {
        private readonly WaahDBLContext _context;
        private readonly RenderedSql _rendered;
        private readonly SqlStatementKind _kind;
        private readonly Func<DbDataReader, T> _readRow;
        private readonly CancellationToken _streamToken;

        /// <summary>
        /// 路由覆盖（<c>UseMaster()</c> / <c>UseSlaver(名)</c>）—— <b>B32 / D315</b>。
        /// <para>
        /// 此前没有这一位，异步流式出口全部走 <c>CreateCommand</c> 的默认 <c>null</c>，
        /// 于是 <c>db.UseMaster().From&lt;T&gt;().StreamAsync()</c> 静默落到副本。
        /// </para>
        /// </summary>
        private readonly RouteOverride _routeOverride;

        internal AsyncQueryStream(
            WaahDBLContext context,
            RenderedSql rendered,
            SqlStatementKind kind,
            Func<DbDataReader, T> readRow,
            CancellationToken streamToken,
            RouteOverride routeOverride)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            if (rendered == null)
            {
                throw new ArgumentNullException("rendered");
            }

            if (readRow == null)
            {
                throw new ArgumentNullException("readRow");
            }

            _context = context;
            _rendered = rendered;
            _kind = kind;
            _readRow = readRow;
            _streamToken = streamToken;
            _routeOverride = routeOverride;
        }

        /// <summary>
        /// 每次枚举都返回一个<b>全新的</b>枚举器（对应「枚举几次执行几次」）。
        /// <para>
        /// ★ 义务 ①：本方法<b>不发 SQL</b> —— 它是同步的，而 <c>ExecuteReaderAsync</c> 要 await。
        /// 真正的打开放在首次 <c>MoveNextAsync</c>。
        /// </para>
        /// <para>
        /// ★ 义务 ⑧：<paramref name="cancellationToken"/> 与 <c>StreamAsync</c> 上那个
        /// <b>合并</b>使用，见 <see cref="Enumerator"/> 的构造函数。
        /// </para>
        /// </summary>
        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken)
        {
            return new Enumerator(
                _context, _rendered, _kind, _readRow, _streamToken, cancellationToken, _routeOverride);
        }

        /// <summary>
        /// 单次枚举的枚举器：持有命令 / 读器 / 读器作用域，负责它们的全部释放。
        /// </summary>
        private sealed class Enumerator : IAsyncEnumerator<T>
        {
            private readonly WaahDBLContext _context;
            private readonly RenderedSql _rendered;
            private readonly SqlStatementKind _kind;
            private readonly Func<DbDataReader, T> _readRow;
            private readonly CancellationToken _token;

            /// <summary>
            /// 路由覆盖 —— <b>必须穿透到这一层</b>（B32 / D315）。
            /// <para>
            /// 命令是在 <see cref="OpenAsync"/> 里建的，而那个方法属于<b>本嵌套类</b>，
            /// 读不到外层的 <c>_routeOverride</c>。只给外层加字段、不穿透到枚举器，
            /// 编译期就会报 <c>CS0120</c> —— 这个错误本身就是「漏了一层」的提示。
            /// </para>
            /// </summary>
            private readonly RouteOverride _routeOverride;

            /// <summary>
            /// 两个 token 都可取消时建的合并源（义务 ⑧）；否则 <c>null</c>。
            /// 必须随枚举器一起释放，否则 <c>CancellationTokenSource</c> 会在被取消方上留一个回调。
            /// <para>
            /// ★ <b>已知的未覆盖路径（D240 登记）</b>：调用方若<b>既不 Dispose、也不触发异常</b>
            /// （例如手动 <c>GetAsyncEnumerator</c> 之后只读一行就丢掉引用），这个源不会被释放，
            /// 上游令牌上会留一个回调。它与读器泄漏<b>同类</b>，都由「必须 Dispose」这条契约兜底 ——
            /// 没有额外的自动化测试（弱引用 + 反射是唯一观测手段，脆弱且测的是 GC 而非语义）。
            /// </para>
            /// </summary>
            private CancellationTokenSource _linkedTokenSource;

            private DbCommand _command;
            private DbDataReader _reader;
            private IDisposable _readerScope;
            private bool _opened;

            /// <summary>
            /// 已释放（含「读完」—— 读完即释放，见 <see cref="FinishAsync"/>）。
            /// <para>
            /// ★ <b>为什么是 <c>volatile</c></b>（D240）：写发生在
            /// <see cref="EnsureDisposeTask"/> 的锁内，而读发生在 <see cref="MoveNextAsync"/> /
            /// <see cref="OpenAsync"/> 的<b>锁外</b>（热路径上不能加锁）。「锁内写 + 锁外读」
            /// 在内存模型上<b>不保证</b>可见性 —— x64 上 bool 写通常立刻可见，所以实际碰不到，
            /// 但那是实现细节，不是契约。<c>volatile</c> 让这条读写对具备 acquire/release 语义，
            /// 代价只有一次对齐读。
            /// </para>
            /// </summary>
            private volatile bool _disposed;

            /// <summary>
            /// 释放任务的<b>唯一实例</b>（D238 复核 E）。重复 <c>DisposeAsync</c> 返回同一个 Task，
            /// 于是「第二个 Dispose 返回」= 「第一个已真正完成」。
            /// <para>
            /// ★ 一个被<b>删掉</b>的字段：原先还有一个 <c>_finished</c>（读完置位，用于「枚举结束后
            /// 恒返回 false」）。改成「读完即释放」之后，<c>_disposed</c> 在同一时刻就为 true，
            /// <c>_finished</c> 变成<b>永远与 <c>_disposed</c> 同值</b>的冗余状态位 ——
            /// 变异测试里「删掉 <c>_finished</c> 的判断」全绿，正是它冗余的证据。
            /// 义务 ⑨ 的语义没变，只是由 <c>_disposed</c> 承担（见 <see cref="FinishAsync"/>）。
            /// </para>
            /// </summary>
            private Task _disposeTask;

            /// <summary>
            /// 保护 <see cref="_disposeTask"/> 的创建（D240）。
            /// <para>
            /// ★ <b>为什么需要锁</b>：<see cref="EnsureDisposeTask"/> 的「判空 + 创建」不是原子操作。
            /// 两个线程同时进入会各建一个 <c>DisposeCoreAsync</c> —— 后者覆盖前者，
            /// 但<b>两个都在真正释放</b>，等于对同一批资源释放两次；而且先到的调用者拿到的是
            /// 被覆盖的那个 Task（不是最终发布出去的那个）。
            /// <c>IAsyncEnumerator</c> 约定单线程使用，但 D239 刚给 <c>DisposeAsync</c> 立了
            /// 「第二个调用等第一个完成」的绝对语义 —— 那就不能只在顺序调用时成立。
            /// 锁只在释放时取一次，不在热路径上。
            /// </para>
            /// </summary>
            private readonly object _disposeGate = new object();

            internal Enumerator(
                WaahDBLContext context,
                RenderedSql rendered,
                SqlStatementKind kind,
                Func<DbDataReader, T> readRow,
                CancellationToken streamToken,
                CancellationToken enumeratorToken,
                RouteOverride routeOverride)
            {
                _context = context;
                _rendered = rendered;
                _kind = kind;
                _readRow = readRow;
                _token = MergeTokens(streamToken, enumeratorToken, out _linkedTokenSource);
                _routeOverride = routeOverride;
            }

            /// <summary>
            /// ★ <b>义务 ⑧（手写 <c>IAsyncEnumerable</c> 独有的坑）</b>：合并两个取消令牌。
            /// <para>
            /// <b>为什么必须有这一步</b>：<c>StreamAsync(token)</c> 把 token 交给了<b>可枚举对象</b>，
            /// 而 C# 8 的 <c>await foreach</c> 调 <c>GetAsyncEnumerator</c> 时传的是
            /// <see cref="CancellationToken.None"/>（除非写 <c>.WithCancellation(…)</c>）。
            /// 不合并的话，<c>StreamAsync(ct)</c> 的 token <b>永远不起作用</b>，
            /// 而且失败方式是「取消没发生」—— 静默，没有任何异常可循。
            /// </para>
            /// <para>
            /// 编译器生成的 async 迭代器替我们做这件事（<c>[EnumeratorCancellation]</c> 的语义就是
            /// 「合并而非覆盖」），手写就必须自己来。
            /// 这一条是九条义务里<b>唯一一条「不改代码任何测试都不会红」</b>的 ——
            /// 直到有人真的用 token 取消（见 <c>StreamAsync_只在StreamAsync上取消_仍生效</c>）。
            /// </para>
            /// </summary>
            private static CancellationToken MergeTokens(
                CancellationToken streamToken,
                CancellationToken enumeratorToken,
                out CancellationTokenSource linked)
            {
                linked = null;

                // 绝大多数调用两处都不可取消：零分配，直接 None。
                if (!streamToken.CanBeCanceled)
                {
                    return enumeratorToken;
                }

                if (!enumeratorToken.CanBeCanceled || streamToken.Equals(enumeratorToken))
                {
                    return streamToken;
                }

                linked = CancellationTokenSource.CreateLinkedTokenSource(streamToken, enumeratorToken);
                return linked.Token;
            }

            /// <summary>
            /// ★ 义务 ②：只在 <see cref="MoveNextAsync"/> 返回 <c>true</c> 后才有意义。
            /// 未调用 / 返回 false 时它是 <c>default(T)</c> —— 与 <c>IEnumerator&lt;T&gt;</c> 的约定一致。
            /// </summary>
            public T Current { get; private set; }

            /// <summary>
            /// 读下一行。
            /// <para>
            /// ★ <b>零分配快路径（D238 复核 D）</b>：绝大多数驱动（含 <c>DataTableReader</c>）的
            /// <c>ReadAsync</c> 在数据已到达时<b>同步完成</b>。那条路径直接把结果包成
            /// <c>ValueTask&lt;bool&gt;</c>（struct 构造，零分配）返回，<b>不经过 async 方法</b>。
            /// 只有真异步（网络等待）才落到 <see cref="AwaitAndMoveNextAsync"/>。
            /// </para>
            /// <para>
            /// ★ <b>义务 ⑦（订正版）</b>：返回的 <c>ValueTask</c> 底层要么是 struct 直接构造
            /// （快路径）、要么包着一个 <c>Task</c>；<b>两者都可以安全地 await 多次</b>。
            /// 所以「<c>ValueTask</c> 不能被消费两次」这条规则<b>在这里不适用</b> ——
            /// 真正的约束是「<b>不要改成复用的 <c>IValueTaskSource</c></b>」，
            /// 那才会有「第二次 await 拿到垃圾」的问题。原注释把它写成硬约束，会误导维护者。
            /// </para>
            /// </summary>
            public ValueTask<bool> MoveNextAsync()
            {
                // ★ 义务 ⑨：已释放（含「读完」—— 见 FinishAsync）⇒ 稳定 false，
                //   不碰令牌也不碰读器。否则「已读完 + 期间取消」会抛异常而不是返回 false，
                //   与同步版（迭代器停在 yield break）语义不一致。
                if (_disposed)
                {
                    return new ValueTask<bool>(false);
                }

                // ★ 义务 ⑥：**每行**都先查一次取消。不能只靠 ReadAsync(token) ——
                //   驱动不一定检查它（DbDataReader 的基类实现会，但不是所有驱动都走基类）。
                //   不传令牌时 CanBeCanceled 为 false，这里只多一次标志位读，零分配。
                if (_token.CanBeCanceled)
                {
                    try
                    {
                        _token.ThrowIfCancellationRequested();
                    }
                    catch (OperationCanceledException)
                    {
                        // ★ 取消路径也要**异步**释放（D240）：同步释放走的是
                        //   reader.Dispose()，而真驱动关闭读器可能要向服务器发 cancel 请求 ——
                        //   在「取消就该快」这条路上同步阻塞，正好相反。
                        return new ValueTask<bool>(CancelAfterDisposeAsync());
                    }
                }

                // 首次：开读器只发生这一次，允许分配。
                if (!_opened)
                {
                    return new ValueTask<bool>(OpenAndMoveNextAsync());
                }

                // ★ 义务 ⑥：令牌逐层透传，取消能打断正在等待的 ReadAsync。
                Task<bool> pending = _reader.ReadAsync(_token);

                if (pending.IsCompletedSuccessfully)
                {
                    // 读完：交给异步收尾（含释放），异常原样抛 —— 与同步版 using 收尾一致。
                    if (!pending.Result)
                    {
                        return new ValueTask<bool>(FinishAsync());
                    }

                    // ★ 义务 ②：先读成功，再赋 Current。
                    try
                    {
                        Current = _readRow(_reader);
                        return new ValueTask<bool>(true);
                    }
                    catch (Exception ex)
                    {
                        // ★ 义务 ⑤：物化失败也要先释放；异常通过 ValueTask 抛，不在此处同步抛。
                        //   D240 起释放也走异步（ReleaseAndThrowAsync），与另外两条失败路径同口径。
                        return new ValueTask<bool>(ReleaseAndThrowAsync(ex));
                    }
                }

                return new ValueTask<bool>(AwaitAndMoveNextAsync(pending));
            }

            /// <summary>
            /// 取消路径的收尾：先<b>异步</b>释放，再把取消原样抛出（D240）。
            /// <para>
            /// 释放期异常被吞掉 —— 此时真正的原因是取消，不能被关闭失败顶掉。
            /// </para>
            /// </summary>
            private async Task<bool> CancelAfterDisposeAsync()
            {
                await ReleaseQuietlyAsync().ConfigureAwait(false);

                // 保留 canceled Task 的语义：await 时抛 TaskCanceledException。
                return await Task.FromCanceled<bool>(_token).ConfigureAwait(false);
            }

            /// <summary>
            /// <b>静默释放</b>：异常路径的统一入口（D240）。
            /// <para>
            /// 为什么走异步：同步 <c>reader.Dispose()</c> 在真驱动上可能阻塞（关闭读器要发
            /// cancel 请求给服务器）。而<b>异常路径最多出现在取消上</b> —— 越是被取消，
            /// 越不该卡在关闭里。
            /// </para>
            /// <para>
            /// 为什么吞异常：这里正在展开的是<b>另一个</b>异常（取消 / 物化失败 / 连接断），
            /// 释放失败若原样抛会把它顶掉。「该抛还是该吞」的判据是<b>有没有正在传播的异常</b>——
            /// 没有的话（正常读完）就该抛，见 <see cref="FinishAsync"/>。
            /// </para>
            /// </summary>
            private async Task ReleaseQuietlyAsync()
            {
                try
                {
                    await EnsureDisposeTask().ConfigureAwait(false);
                }
                catch
                {
                    // 释放期异常不重要 —— 正在展开的原始异常才是要报给调用方的。
                }
            }

            /// <summary>
            /// 物化失败路径：异步释放后把<b>原始异常原样抛出</b>（保留堆栈）。
            /// </summary>
            private async Task<bool> ReleaseAndThrowAsync(Exception error)
            {
                await ReleaseQuietlyAsync().ConfigureAwait(false);

                ExceptionDispatchInfo.Capture(error).Throw();

                return false;   // 不可达
            }

            /// <summary>
            /// 首次读取：开读器并读第一行。只会走一次，允许分配。
            /// <para>
            /// ★ 义务 ⑥ 的取消检查在 <see cref="MoveNextAsync"/> 里（唯一入口、且<b>每行</b>都查），
            /// 所以这里<b>不再重复</b>：两个检查点互为冗余时，「删掉一个」在测试上不可观测，
            /// 等于给自己一个永远抓不到的变异。检查必须在任何 <c>await</c> <b>之前</b>完成，
            /// 否则取消要等到 <c>ExecuteReaderAsync</c> 才失败，白占一次连接往返。
            /// </para>
            /// </summary>
            private async Task<bool> OpenAndMoveNextAsync()
            {
                try
                {
                    // 取消检查已经由 MoveNextAsync 做过（它是唯一入口）—— 这里不再重复，
                    // 否则两个检查点互为冗余，「删掉一个」在测试上不可观测（D238 复核）。
                    await OpenAsync().ConfigureAwait(false);

                    if (!await _reader.ReadAsync(_token).ConfigureAwait(false))
                    {
                        return await FinishAsync().ConfigureAwait(false);
                    }

                    Current = _readRow(_reader);
                    return true;
                }
                catch
                {
                    // ★ 义务 ⑤：任何异常都**先释放、再原样抛出**。
                    //   ★ D240：释放走**异步** —— 同步 reader.Dispose() 在真驱动上可能阻塞
                    //   （关闭读器要发 cancel 请求给服务器），而这里正是「取消 / 连接断」的路径，
                    //   越是被取消越不该卡在关闭上。释放期异常被吞掉，不顶掉原始原因。
                    //   ★ 义务 ③：这也是「调用方忘记 DisposeAsync 时不会泄漏」的兜底。
                    await ReleaseQuietlyAsync().ConfigureAwait(false);

                    throw;
                }
            }

            /// <summary>
            /// 真异步路径：等待 <paramref name="pending"/> 完成后读一行。
            /// 与快路径共用「读成功才赋 <c>Current</c>」的语义，只是多了一次 await。
            /// </summary>
            private async Task<bool> AwaitAndMoveNextAsync(Task<bool> pending)
            {
                try
                {
                    if (await pending.ConfigureAwait(false))
                    {
                        Current = _readRow(_reader);
                        return true;
                    }
                }
                catch
                {
                    // 与 OpenAndMoveNextAsync 的 catch 同口径（D240）：异步释放 + 吞释放期异常。
                    await ReleaseQuietlyAsync().ConfigureAwait(false);
                    throw;
                }

                return await FinishAsync().ConfigureAwait(false);
            }

            /// <summary>
            /// <b>读完即释放（D238 复核 C）</b>，然后返回 <c>false</c>。
            /// <para>
            /// ★ <b>为什么必须在这里释放</b>：同步版的迭代器在 <c>while (reader.Read())</c>
            /// 结束后<b>立刻</b>离开 <c>using</c> 块 ⇒ 读完那一刻就读器已释放。
            /// 首版异步版把释放全推给 <c>DisposeAsync</c> —— 而「读完」与「释放」之间就有一个窗口：
            /// 调用方看到 <c>false</c> 就认为结束、不调 <c>DisposeAsync</c>（手写展开在 C# 6 里是
            /// <b>唯一</b>选择，漏 <c>finally</c> 很常见），读器与连接就一直被占着直到 GC。
            /// 而且 <c>Current</c> 仍保留最后一行的值，与 <c>IEnumerator&lt;T&gt;</c> 一致。
            /// </para>
            /// <para>
            /// 释放异常在这里<b>原样抛</b>（同步版也是），并由 <see cref="EnsureDisposeTask"/>
            /// 保证「抛了也算释放过」，后续 <c>DisposeAsync</c> 不会重复释放。
            /// </para>
            /// <para>
            /// ★ <b>为什么这里「抛」而 <see cref="ReleaseQuietlyAsync"/> 那里「吞」</b>：
            /// 判据是<b>有没有另一个异常正在传播</b>。这里是正常读完（没有异常在飞），
            /// 释放失败就是唯一的错误，必须让调用方看见；而异常路径上正有取消 / 物化失败
            /// 在展开，吞掉释放异常是为了不把真正的原因顶掉。
            /// 两条路径都刻意写成现在这样，不是漏了 <c>catch</c>。
            /// </para>
            /// </summary>
            private async Task<bool> FinishAsync()
            {
                await EnsureDisposeTask().ConfigureAwait(false);

                return false;
            }

            /// <summary>
            /// 打开命令与读器。★ 义务 ③：中途失败时把已建的资源全部退掉，不挂到字段上。
            /// </summary>
            private async Task OpenAsync()
            {
                // ★ 不传 requirePrimary（P38）：本方法只拿得到「已渲染产物」，拿不到表位；
                //   路由判定统一在 CreateCommand 里按「SQL 是否引用已登记临时表」做，
                //   否则每加一条渲染出口就得记得多传一个布尔 —— 已经漏过 4 次。
                //   ★ 但 routeOverride 必须显式传（B32）：那是"用户明确指定的路由"，
                //   与「要不要强制主库」是两件事。
                DbCommand command = _context.CreateCommand(_rendered, _kind, _routeOverride);
                IDisposable scope = null;
                DbDataReader reader = null;

                try
                {
                    // 读器作用域在**建命令之后**登记：CreateCommand 自己会检查该计数，
                    // 先登记就会把自己拦下来（D236）。
                    scope = _context.BeginReaderScope();
                    reader = await command.ExecuteReaderAsync(_token).ConfigureAwait(false);
                }
                catch
                {
                    // ★ 义务 ⑤：释放期异常**不能顶掉真正的原因**（连接断开 / 取消 / 参数无效）。
                    //   与其它失败路径同一口径 —— 几条路径必须一致，否则「调用方看到哪个错」
                    //   取决于驱动在关闭时做了什么，而不是取决于真正出了什么事。
                    //   ★ D240：命令走**异步**释放，与读器路径一致 —— 此时已经知道执行失败
                    //   （很可能是连接断了），在失败路径上再同步阻塞一次没有道理。
                    //   scope 保持同步：它是 <c>ReaderScope</c>，纯计数、不会阻塞。
                    try
                    {
                        if (scope != null)
                        {
                            scope.Dispose();
                        }
                    }
                    catch
                    {
                    }

                    try
                    {
                        await command.DisposeAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                    }

                    throw;
                }

                // ★ 并发释放检查（D240）：等待 ExecuteReaderAsync 期间，若另一线程调了
                //   DisposeAsync，DisposeCoreAsync 取到的字段全是 null —— 刚建出来的读器
                //   就再也没人释放了（连接泄漏 + 读器作用域永不归零）。这里自己退掉并如实报错。
                //   单线程用法碰不到，但它和 D239 刚立的并发语义是同一类，故一并处理。
                if (_disposed)
                {
                    // ★ 与上面那个 catch 分支**同口径**（D240）：读器与命令都走异步释放。
                    //   两个分支是平行的（一个「执行失败」、一个「执行成功但已被释放」），
                    //   只改一个就是「同类路径改了一半」—— 上一轮正是这么漏的。
                    //   scope 保持同步：它纯计数、不会阻塞。
                    try
                    {
                        if (reader != null)
                        {
                            await reader.DisposeAsync().ConfigureAwait(false);
                        }
                    }
                    catch
                    {
                    }

                    try
                    {
                        scope.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        await command.DisposeAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                    }

                    throw new ObjectDisposedException("AsyncQueryStream");
                }

                _reader = reader;
                _command = command;
                _readerScope = scope;
                _opened = true;
            }

            /// <summary>
            /// ★ 义务 ③ + ④：释放读器 / 读器作用域 / 命令，幂等。
            /// <para>
            /// <b>顺序是「读器 → 作用域 → 命令」</b>（D240 订正）。这不是随手定的：同步版
            /// <c>using (command) using (scope) using (reader)</c> 展开后就是<b>逆序</b>
            /// reader → scope → command。两侧必须一致，否则「期间发出的命令会被谁拦住」
            /// 会随版本漂移。读器先关，连接才真正空闲；作用域在命令之前退，
            /// 是为了和同步版的展开形状逐字对应。
            /// </para>
            /// <para>
            /// ★ <b>义务 ③ 的第二个缺口</b>：三者必须<b>各自都执行到</b>，即使前一个释放抛异常。
            /// 首版是顺序 <c>if</c> 直落 —— 读器关闭失败（连接被踢 / TDS 流断开）时
            /// 后面两个被整段跳过，于是 <c>_openReaderCount</c> 永不归零，
            /// 此后该 Context 的每条查询都撞排他守卫 ——
            /// 一个<b>永久性</b>污染，比原始错误严重得多。
            /// 同步版靠 <c>using</c> 嵌套天然不会这样（那正是 <c>using</c> 的展开形状），
            /// 这里必须手工复刻嵌套 <c>finally</c>。
            /// </para>
            /// </summary>
            public ValueTask DisposeAsync()
            {
                return new ValueTask(EnsureDisposeTask());
            }

            /// <summary>
            /// 幂等<b>且可等待</b>：重复调用返回<b>同一个</b> Task，第二个调用者会等第一个真正释放完。
            /// <para>
            /// ★ <b>为什么不能「第二次直接返回已完成的 <c>ValueTask</c>」</b>（D238 复核 E）：
            /// 那样第二个调用者 <c>await DisposeAsync()</c> 返回时，第一个可能还卡在
            /// <c>reader.DisposeAsync()</c> —— 「<b>Dispose 返回</b>」≠「<b>资源已释放</b>」。
            /// 单线程顺序调用碰不到；但 <c>await using</c> 与后台取消并存时会咬人
            /// （取消线程先跑完，主线程以为资源已退，接着去建下一条命令 ⇒ 撞排他守卫）。
            /// </para>
            /// <para>
            /// `DisposeCoreAsync` 的同步段（取字段 + 置 null）在返回前已执行完，
            /// 所以后到的调用者看到 <c>_disposed</c> 时不会重复释放。
            /// </para>
            /// </summary>
            private Task EnsureDisposeTask()
            {
                lock (_disposeGate)
                {
                    if (_disposeTask == null)
                    {
                        // 先置位再启动：即使 DisposeCoreAsync 同步段抛，也不会重复进入。
                        _disposed = true;
                        _disposeTask = DisposeCoreAsync();
                    }

                    return _disposeTask;
                }
            }

            private async Task DisposeCoreAsync()
            {
                DbDataReader reader = _reader;
                DbCommand command = _command;
                IDisposable scope = _readerScope;
                CancellationTokenSource linked = _linkedTokenSource;

                _reader = null;
                _command = null;
                _readerScope = null;
                _linkedTokenSource = null;

                try
                {
                    if (reader != null)
                    {
                        await reader.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    // ★ 顺序与同步版**一致**（D240）：同步版是
                    //   using (command) using (scope) using (reader) ⇒ 展开后逆序释放
                    //   reader → scope → command。这里刻意照抄，免得两侧逻辑漂移
                    //   （scope 先退、command 后退，期间若有人拿这个 Context 建命令，
                    //     会先撞 D236 的守卫而不是驱动报错）。
                    try
                    {
                        if (scope != null)
                        {
                            scope.Dispose();
                        }
                    }
                    finally
                    {
                        try
                        {
                            if (command != null)
                            {
                                // ★ 走异步释放（P37）：上面 reader 已经是 DisposeAsync，命令这里却调同步 Dispose ——
                                //   真驱动上同步释放可能阻塞（等网络往返收尾），而这条路径本来就是"异步清理"。
                                //   与 D240 同一条理由：异步方法里不该混入会阻塞的同步调用。
                                await command.DisposeAsync().ConfigureAwait(false);
                            }
                        }
                        finally
                        {
                            if (linked != null)
                            {
                                linked.Dispose();
                            }
                        }
                    }
                }
            }

        }
    }
}
