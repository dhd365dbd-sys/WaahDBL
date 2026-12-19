using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// 事务句柄（主计划 §4.12）。
    /// <para>
    /// 实现「嵌套事务 → SAVEPOINT 仿真」：五库都不支持真嵌套事务，
    /// 最外层是真 <c>BEGIN</c>，内层每次 <c>Begin</c> 落一个 <c>SAVEPOINT sp_N</c>，
    /// 内层 <c>Commit</c> 等价 <c>RELEASE SAVEPOINT</c>，内层 <c>Rollback</c> 回滚到该保存点。
    /// </para>
    /// <para>
    /// <b>嵌套返回独立句柄</b>：每次 <c>db.BeginTransaction()</c> 都返回一个新的
    /// <see cref="WaahDBLTransaction"/> 句柄，句柄只记录它自己开启的那一层。
    /// 所有句柄共享同一个底层 <see cref="TransactionState"/>（DbTransaction + 深度 + 保存点栈），
    /// 所以 <c>inner.Commit()</c> 只释放内层保存点、<c>inner.Dispose()</c> 不影响外层——
    /// 这使 <c>using (var inner = db.BeginTransaction())</c> 的写法语义自洽。
    /// </para>
    /// <para>
    /// ★ <b>新增公开方法时必须遵守（D242/D244 的约定）</b>：凡<b>会改变事务状态</b>的方法，
    /// 首行都要调 <c>_state.Context.EnsureNoOpenReader("…动作名…")</c>。
    /// <b>为什么这条不能省</b>：同一个事务有<b>两种 API 风格</b> ——
    /// <c>db.Commit()</c>（Context 风格）与 <c>tx.Commit()</c>（句柄风格，本类）。
    /// 连接出口那边已经收口到 <c>EnsureConnection</c>（D244），但事务状态<b>没有单一出口</b>
    /// （两个类各有一半），所以只能逐方法守 —— D241 正是因为「只改了 Context 那一半」
    /// 而漏掉整个本类。
    /// <b>唯一例外是 <see cref="Dispose"/></b>：它走无守卫的 <c>RollbackCore</c>，
    /// 因为「尽力而为」的 API 不能复用「必须报错」的守卫（守卫一抛，尽力就变成不做）。
    /// </para>
    /// </summary>
    public sealed class WaahDBLTransaction : IDisposable
    {
        private readonly TransactionState _state;
        private readonly int _ownDepth;
        private bool _completed;

        /// <summary>方言是否支持「显式释放保存点」（SQL Server / Oracle = false）。</summary>
        public bool SupportsReleaseSavepoint
        {
            get { return _state.Context.Dialect.Capabilities.SupportsReleaseSavepoint; }
        }

        /// <summary>当前隔离级别。</summary>
        public IsolationLevel IsolationLevel
        {
            get { return _state.IsolationLevel; }
        }

        /// <summary>内部构造（由 <see cref="WaahDBLContext"/> 调用）。</summary>
        internal WaahDBLTransaction(TransactionState state, int ownDepth)
        {
            _state = state;
            _ownDepth = ownDepth;
        }

        /// <summary>
        /// 提交本层。最外层交给 ADO.NET 的 <c>DbTransaction.Commit()</c>；内层释放对应 SAVEPOINT。
        /// <para>
        /// ★ <b>P24（Bug1 的第二层）</b>：最外层此前会先发一条裸 SQL <c>COMMIT</c>
        /// （<c>_state.Execute(TranslateCommit())</c>），<b>再</b>让 <c>Close</c> 去
        /// <c>transaction.Commit()</c> —— 又是「同一个动作走两条路」。
        /// 而 SQLite 的事务由驱动侧的 <c>SqliteTransaction</c> 持有：
        /// 那条裸 <c>COMMIT</c> 一执行，驱动侧事务就被终结了，随后
        /// <c>transaction.Commit()</c> 立刻硬报错
        /// <c>cannot commit - no transaction is active</c>（P23 真库探针实证）。
        /// </para>
        /// <para>
        /// 这与 Bug1 的 <c>BEGIN</c> 是<b>同一个错的两个面</b>：
        /// 事务的开启与收尾都<b>只能有一处权威</b>，就是 ADO.NET。
        /// 本框架因此不再产生任何 TCL SQL（BEGIN / COMMIT / ROLLBACK）。
        /// 保留的只有 SAVEPOINT 系列 —— 那是 ADO.NET 没有的、必须由本框架发的 SQL。
        /// </para>
        /// </summary>
        public void Commit()
        {
            ThrowIfCompleted();

            // ★ 流式读器守卫（D242）：Transaction 风格与 Context 风格操作的是<b>同一个事务</b>，
            //   守卫必须在两条路上都在。D241 只补了 Context 那 6 处，这里 8 个出口全是裸的 ——
            //   而 `using var tx = db.BeginTransaction(); tx.Commit();` 比 `db.Commit()` 更常见。
            _state.Context.EnsureNoOpenReader("在流式读器关闭前提交事务");

            CommitCore();
        }

        /// <summary>真正的提交逻辑（<b>不含守卫</b>）。仅供 <see cref="Commit"/> 与内部路径调用。</summary>
        private void CommitCore()
        {
            if (_ownDepth == 1)
            {
                // 最外层：不发 SQL，整件事交给 ADO.NET 的 DbTransaction.Commit()。
                _state.Close(true);
            }
            else
            {
                // ★ <b>与 Rollback 同一套顺序</b>（P39）：先 Peek → 发 SQL → <b>成功了才弹栈</b>。
                //   此前是「先弹栈、后发 SQL」，而 RELEASE 是唯一可能失败的一步
                //   （连接断开 / 驱动报「保存点不存在」）：失败时保存点已经没了、深度也减了，
                //   但事务没结束 —— 调用方在 catch 里再 Rollback() 就会
                //   ① 两层时栈空抛 <c>Stack empty.</c>（真正该做的回滚没做）；
                //   ② 三层时拿到<b>父层</b>保存点，把父层已做的工作一起滚掉（回滚范围放大）。
                //   这就是 D241 的同型错误：同一个动作（收尾本层）两条路只修了一条。
                string sp = _state.PeekSavepoint();
                string release = _state.SavepointDialect.TranslateReleaseSavepoint(sp);
                if (!string.IsNullOrEmpty(release))
                {
                    _state.Execute(release);
                }

                // 只有 RELEASE 真的成功才撤销本层记账（方言不支持 RELEASE 时这里是无操作 SQL，
                // 上面那句不执行、直接落到这里 —— 那种方言的提交语义本来就是「保存点自然失效」）。
                _state.PopSavepointOnly();
            }

            _completed = true;
        }

        /// <summary>
        /// 回滚本层。最外层交给 ADO.NET 的 <c>DbTransaction.Rollback()</c>；内层回滚到 SAVEPOINT。
        /// <para>同 <see cref="Commit"/>：最外层不再自发裸 <c>ROLLBACK</c>（P24）。</para>
        /// </summary>
        public void Rollback()
        {
            ThrowIfCompleted();

            // 同 Commit（D242）。
            _state.Context.EnsureNoOpenReader("在流式读器关闭前回滚事务");

            RollbackCore();
        }

        /// <summary>真正的回滚逻辑（<b>不含守卫</b>）。<see cref="Dispose"/> 也走这里。</summary>
        private void RollbackCore()
        {
            if (_ownDepth == 1)
            {
                _state.Close(false);
            }
            else
            {
                string sp = _state.PeekSavepoint();
                _state.Execute(_state.SavepointDialect.TranslateRollbackToSavepoint(sp));
                // ★ P23（Bug6）：内层回滚此前调 Close()，把**整个**事务状态清成 0 层 ——
                // 于是外层再 Commit() 时 ownDepth 变成 2，走到「内层分支」去弹保存点，
                // 空栈直接抛 InvalidOperationException；即使侥幸不抛，也会漏掉真正的 COMMIT
                // 与 ADO.NET 收尾。内层回滚只应撤销**这一层**的保存点记账。
                _state.PopSavepointOnly();
            }

            _completed = true;
        }

        /// <summary>显式创建命名保存点（主计划 §4.12.2 的 <c>SavePoint(name)</c>）。</summary>
        /// <param name="name">保存点名（必须是未引用标识符，见 <see cref="SavepointName"/>）。</param>
        public void SavePoint(string name)
        {
            ThrowIfCompleted();
            _state.Context.EnsureNoOpenReader("在流式读器关闭前创建保存点");

            // ★ D304：名字会被原样拼进 SQL 文本（"SAVE TRAN " + name）⇒ 必须构期校验。
            //   六个公开入口（Context 三个 + 本类三个）都落在这里，判一次即覆盖全部。
            SavepointName.RequireValid(name, "创建保存点");

            _state.Execute(_state.SavepointDialect.TranslateSavepoint(name));
        }

        /// <summary>回滚到命名保存点。</summary>
        /// <param name="name">保存点名（必须是未引用标识符）。</param>
        public void RollbackToSavepoint(string name)
        {
            ThrowIfCompleted();
            _state.Context.EnsureNoOpenReader("在流式读器关闭前回滚到保存点");

            // 同一判据（D304）：三个动作必须共用一份 —— 各自校验会漂。
            SavepointName.RequireValid(name, "回滚到保存点");

            _state.Execute(_state.SavepointDialect.TranslateRollbackToSavepoint(name));
        }

        /// <summary>释放命名保存点（不支持方言 no-op）。</summary>
        /// <param name="name">保存点名（必须是未引用标识符）。</param>
        public void ReleaseSavepoint(string name)
        {
            ThrowIfCompleted();
            // ★ 守卫必须在 no-op 判断**之前**（D242）：不支持的方言直接跳过、不发 SQL，
            //   若放在 <c>if (!string.IsNullOrEmpty(release))</c> 里面，那条分支就完全不设防。
            _state.Context.EnsureNoOpenReader("在流式读器关闭前释放保存点");

            // ★ 同样在 no-op 判断之前（D304）：SQL Server / Oracle 的 RELEASE 是空串，
            //   但名字非法仍要抛 —— 否则「换个方言就不校验」，同一份调用在两个库上行为不同。
            SavepointName.RequireValid(name, "释放保存点");

            string release = _state.SavepointDialect.TranslateReleaseSavepoint(name);
            if (!string.IsNullOrEmpty(release))
            {
                _state.Execute(release);
            }
        }

        /// <summary>异步提交本层。</summary>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task CommitAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            ThrowIfCompleted();

            // 同 Commit（D242）。
            _state.Context.EnsureNoOpenReader("在流式读器关闭前提交事务");

            await CommitAsyncCore(cancellationToken).ConfigureAwait(false);
        }

        private async Task CommitAsyncCore(CancellationToken cancellationToken)
        {
            if (_ownDepth == 1)
            {
                // P24：不发裸 COMMIT，交给 ADO.NET；D230：这里必须走 *Async* ——
                // 异步方法里做同步阻塞提交，等于「签名是 async、行为是 sync」。
                await _state.CloseAsync(true, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // ★ 与同步版、与 RollbackAsync 同一套顺序（P39）：Peek → 发 SQL → 成功了才弹栈。
                //   只改同步版就等于「同一件事两条路只修了一条」—— D241 已经踩过一次。
                string sp = _state.PeekSavepoint();
                string release = _state.SavepointDialect.TranslateReleaseSavepoint(sp);
                if (!string.IsNullOrEmpty(release))
                {
                    await _state.ExecuteAsync(release, cancellationToken).ConfigureAwait(false);
                }

                _state.PopSavepointOnly();
            }

            _completed = true;
        }

        /// <summary>异步回滚本层。</summary>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task RollbackAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            ThrowIfCompleted();

            // 同 Commit（D242）。
            _state.Context.EnsureNoOpenReader("在流式读器关闭前回滚事务");

            await RollbackAsyncCore(cancellationToken).ConfigureAwait(false);
        }

        private async Task RollbackAsyncCore(CancellationToken cancellationToken)
        {
            if (_ownDepth == 1)
            {
                // P24：不发裸 ROLLBACK，交给 ADO.NET；D230：同样走异步出口。
                await _state.CloseAsync(false, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                string sp = _state.PeekSavepoint();
                await _state.ExecuteAsync(_state.SavepointDialect.TranslateRollbackToSavepoint(sp), cancellationToken).ConfigureAwait(false);
                // 同 Commit/Rollback：内层回滚只撤销本层记账（P23 Bug6）。
                _state.PopSavepointOnly();
            }

            _completed = true;
        }

        /// <summary>
        /// 释放资源。本层未提交/未回滚时，回滚本层（安全兜底）。
        /// </summary>
        public void Dispose()
        {
            if (_completed)
            {
                return;
            }

            // ★ <b>刻意不走 <c>Rollback()</c></b>（D242）：那条路有流式读器守卫，一抛就会
            //   跳过真正的回滚，留下一个既没提交也没回滚的悬空事务 —— 比「静默回滚」更糟。
            //   而且 <c>Dispose</c> 在 <c>using</c> 的 finally 里，抛异常会掩盖块内的原始异常。
            //   所以这里只做「尽力回滚」：<b>已知代价</b>是「流式读器还开着时静默回滚」，
            //   该场景的提示交给显式的 <c>Commit()</c> / <c>Rollback()</c>（它们有守卫）。
            try
            {
                RollbackCore();
            }
            catch
            {
                // Dispose 阶段吞异常，避免掩盖原始异常。
            }

            _completed = true;
        }

        private void ThrowIfCompleted()
        {
            if (_completed)
            {
                throw new InvalidOperationException("该事务层已提交或回滚，不能继续操作。");
            }
        }
    }

    /// <summary>
    /// 共享事务状态：底层 <see cref="DbTransaction"/> + 嵌套深度 + 保存点栈。
    /// <para>
    /// 由 <see cref="WaahDBLContext"/> 持有，所有嵌套句柄共享。每个句柄只记录
    /// 自己开启的层号（<c>_ownDepth</c>），据此决定 Commit/Rollback 是真 TCL 还是保存点操作。
    /// </para>
    /// </summary>
    internal sealed class TransactionState
    {
        private readonly Stack<string> _savepointStack;
        private int _depth;

        /// <summary>宿主上下文（用于创建命令 + 完成回调）。</summary>
        public WaahDBLContext Context { get; private set; }

        /// <summary>事务翻译方言。</summary>
        public ISavepointDialect SavepointDialect { get; private set; }

        /// <summary>隔离级别。</summary>
        public IsolationLevel IsolationLevel { get; private set; }

        internal TransactionState(WaahDBLContext context, ISavepointDialect savepointDialect, IsolationLevel level)
        {
            Context = context;
            SavepointDialect = savepointDialect;
            IsolationLevel = level;
            _savepointStack = new Stack<string>();
        }

        /// <summary>
        /// 开启一层：最外层已由 ADO.NET 开好事务（<c>DbConnection.BeginTransaction</c>），
        /// 内层落 SAVEPOINT。返回新开启的层号。
        /// <para>
        /// ★ <b>P22（Bug1 甲案）</b>：最外层此前会额外下发一条 <c>TranslateBegin</c>，
        /// 而 <c>WaahDBLContext.BeginTransaction</c> 已经调过 <c>connection.BeginTransaction</c> ——
        /// 于是数据库上<b>事务被开了两次</b>：
        /// SQLite 实测硬报错（<c>cannot start a transaction within a transaction</c>）；
        /// SQL Server 的 <c>@@TRANCOUNT</c> 静默变 2 ⇒ <c>Commit()</c> 后 <c>Dispose()</c>
        /// <b>回滚</b> = 静默丢数据（P0）。
        /// 现在 BEGIN 完全由 ADO.NET 权威管理，本方法不再产生任何 SQL。
        /// </para>
        /// </summary>
        internal int Begin(IsolationLevel? level)
        {
            _depth++;

            if (_depth == 1)
            {
                // 最外层：事务已由 ADO.NET 开启（见 WaahDBLContext.BeginTransaction），
                // 这里只记账，不发 SQL —— 否则就是双开（Bug1）。
                return _depth;
            }

            // 内层：SAVEPOINT sp_N（N = 递增前的深度，即「这是第几个保存点」）。
            string sp = "sp_" + (_depth - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _savepointStack.Push(sp);
            Execute(SavepointDialect.TranslateSavepoint(sp));
            return _depth;
        }

        // ⚠️ 这里**故意没有** PopSavepoint()（P39 删除，别再补回来）。
        //
        // 它做的是「先弹栈、再把名字交给调用方去发 SQL」—— 撤销记账与执行 SQL 分成两步、
        // 且顺序反了。而 RELEASE SAVEPOINT 是唯一会失败的一步（连接断开 / 驱动报"保存点不存在"）：
        // 一旦它失败，保存点已经没了、深度也减了，事务却没结束 —— 之后任何 Rollback()
        // 都会打到错的层（空栈抛异常，或滚到父层的保存点上）。
        //
        // 现在只剩两段式：PeekSavepoint() 拿名字 → 调用方发 SQL → 成功后才 PopSavepointOnly()。
        // 把「原子弹出」这个原语从 API 上拿掉，是为了让「先弹后发」这种写法**写不出来** ——
        // 比在注释里求下一个人注意更可靠。

        internal string PeekSavepoint()
        {
            return _savepointStack.Peek();
        }

        /// <summary>
        /// <b>最外层</b>结束：清空事务状态，并把 ADO.NET 事务真正收尾
        /// （<paramref name="commit"/> 决定 Commit 还是 Rollback —— 此前本框架只用
        /// <c>Execute("COMMIT"/"ROLLBACK")</c> 发裸 SQL，ADO.NET 事务从未被收尾）。
        /// </summary>
        internal void Close(bool commit)
        {
            // ★ <b>先收尾、后重置深度</b>（P37）。反过来的问题：
            //   提交期失败（约束冲突 / 串行化失败 / 死锁受害者 / 连接断开）时，
            //   深度已经被清零，但 _completed 仍是 false、事务也已经 Detach + Dispose ——
            //   调用方 catch 里的 tx.Rollback() 会对着一个"深度归零但事务已死"的状态再收一次尾。
            //   目前靠 OnTransactionAborted 里 DetachTransaction() 返回 null 兜住（no-op），
            //   语义上无害；但"状态机描述的是已失败的状态"这件事本身就不该发生。
            if (commit)
            {
                Context.OnTransactionEnded();      // 失败 → 抛，深度保持原样
            }
            else
            {
                Context.OnTransactionAborted();    // 回滚失败同样抛，深度保持
            }

            ResetDepth();                          // 只有真正收尾成功才重置
        }

        /// <summary>
        /// <see cref="Close"/> 的<b>异步版（D230）</b>：收尾动作走
        /// <c>DbTransaction.CommitAsync</c> / <c>RollbackAsync</c>，不再在 async 方法里做同步阻塞提交。
        /// </summary>
        /// <param name="commit">true = 提交，false = 回滚。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        internal async Task CloseAsync(bool commit, CancellationToken cancellationToken)
        {
            // ★ 与同步版同一顺序（见 Close 的注释）：先收尾、后重置深度。
            if (commit)
            {
                await Context.OnTransactionEndedAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Context.OnTransactionAbortedAsync(cancellationToken).ConfigureAwait(false);
            }

            ResetDepth();
        }

        /// <summary>
        /// <b>内层</b>回滚到保存点后的收尾：只清掉这一层的保存点记账，
        /// <b>不动整个事务</b> —— 外层仍然要在自己 Commit 后收尾。
        /// </summary>
        internal void PopSavepointOnly()
        {
            _depth--;
            if (_savepointStack.Count > 0)
            {
                _savepointStack.Pop();
            }
        }

        private void ResetDepth()
        {
            _depth = 0;
            _savepointStack.Clear();
        }

        internal void Execute(string sql)
        {
            if (string.IsNullOrEmpty(sql))
            {
                return;
            }

            using (DbCommand command = Context.CreateCommand(sql, null))
            {
                command.ExecuteNonQuery();
            }
        }

        internal async Task ExecuteAsync(string sql, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(sql))
            {
                return;
            }

            using (DbCommand command = Context.CreateCommand(sql, null))
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
