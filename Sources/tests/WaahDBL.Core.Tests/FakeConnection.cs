using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;

using System.Threading;
using System.Threading.Tasks;
namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 核心层测试用的内存假连接：不连真实数据库，<c>ExecuteScalar</c>/<c>ExecuteReader</c>
    /// 返回预设值，并把命令文本记录下来供断言。用于验证聚合终态（Sum/SumDistinct/All/ToScalar）
    /// 内部构建的 SQL 是否正确，而不依赖任何真实驱动。
    /// </summary>
    internal sealed class FakeConnection : DbConnection
    {
        /// <summary>
        /// 假连接报告的服务端版本（D164 的版本门禁用）。
        /// <para>
        /// 默认 <c>"0"</c>：解析成 <c>0.0</c>，低于任何真实门槛 —— 但只有<b>声明了</b>
        /// <c>IMinimumServerVersionDialect</c> 的方言才会比较它，测试替身没声明，
        /// 所以既有用例行为不变。要测门禁就显式给一个版本串。
        /// </para>
        /// </summary>
        public string ServerVersionValue { get; set; }

        /// <summary>最近一次执行的 SQL 文本（供断言）。</summary>
        public string LastSql { get; internal set; }

        /// <summary>
        /// 已执行的命令<b>次数</b>（D236）。
        /// <para>
        /// <c>LastSql</c> 只能回答「最后一条是什么」，回答不了「一共发了几条」——
        /// 而「<c>Stream()</c> 是调用点执行还是枚举点执行」「重复枚举会不会再查一次库」
        /// 这两件事恰好只能靠<b>次数</b>来钉。
        /// </para>
        /// </summary>
        public int ExecutedCount { get; internal set; }

        /// <summary>
        /// 最近一次执行的命令类型（供断言）。
        /// <para>
        /// 存储过程走的是 <c>CommandType.StoredProcedure</c>，SQL 文本与普通查询长得一样 ——
        /// 不记录类型的话，「有没有真的按存储过程发」在假连接上完全看不见。
        /// </para>
        /// </summary>
        public CommandType LastCommandType { get; internal set; }

        /// <summary>已执行的全部命令文本（事务测试断言 TCL 序列用）。</summary>
        public List<string> SqlLog { get; private set; }

        /// <summary>ExecuteScalar 要返回的值。</summary>
        public object ScalarResult { get; set; }

        /// <summary>ExecuteReader 要返回的数据表。</summary>
        public DataTable ReaderResult { get; set; }

        /// <summary>
        /// 非 null 时用它造读器（默认 <c>null</c> ⇒ <see cref="DataTableReader"/>）。
        /// <para>
        /// <b>为什么需要它</b>：<see cref="DataTableReader"/> 的释放永远成功，于是
        /// 「读器关闭失败时命令行与读器作用域是否仍然退掉」在替身上<b>无法表达</b> ——
        /// 而这正是手写 <c>IAsyncEnumerable</c> 最容易漏的一条（<c>using</c> 嵌套天然保住了，
        /// 手写的释放序列不一定）。真实驱动上关闭失败是有的：连接被踢、TDS 流半途断开。
        /// </para>
        /// </summary>
        public Func<DataTable, DbDataReader> ReaderFactory { get; set; }

        /// <summary>ExecuteNonQuery 返回的影响行数。</summary>
        public int NonQueryResult { get; set; }

        /// <summary>
        /// <c>ExecuteNonQueryAsync</c> 被真正调用的次数（V89）。
        /// <para>
        /// <b>为什么需要这个计数</b>：<see cref="FakeCommand"/> 原先只实现同步的
        /// <c>ExecuteNonQuery</c>，而 <c>DbCommand.ExecuteNonQueryAsync</c> 的基类默认实现
        /// 就是「同步跑完包一个已完成 Task」—— 于是「假异步」（在 async 方法里直接调同步方法）
        /// 与「真异步」在假连接上**完全无法区分**，测试只能验证结果、验证不了行为。
        /// 现在异步入口会自增本计数，断言 <c>&gt; 0</c> 即证明走了异步路径。
        /// </para>
        /// </summary>
        public int AsyncNonQueryCalls { get; internal set; }

        /// <summary><c>ExecuteScalarAsync</c> 被真正调用的次数（D166，用来区分真假异步）。</summary>
        public int AsyncScalarCalls { get; internal set; }

        /// <summary><c>ExecuteReaderAsync</c> 被真正调用的次数（D166，用来区分真假异步）。</summary>
        public int AsyncReaderCalls { get; internal set; }

        /// <summary>
        /// <b>「尝试开读器」的次数</b> —— 在<b>任何令牌检查之前</b>自增。
        /// <para>
        /// 与 <see cref="AsyncReaderCalls"/> 的区别是<b>时机</b>：那个在
        /// <c>ThrowIfCancellationRequested()</c> <b>之后</b>，所以「已取消 ⇒ 抛」时它仍是 0 ——
        /// 于是「调用方自己有没有在开读器前先查一次取消」这件事，用它<b>完全看不出来</b>
        /// （D237 变异测试里 M10 就是这么存活的）。
        /// 本计数放在所有检查之前，回答的是「有没有<b>走到</b>驱动」。
        /// </para>
        /// <para>
        /// ★ 异步路径会计两次（<c>ExecuteDbDataReaderAsync</c> 一次、它内部调的
        /// <c>ExecuteDbDataReader</c> 再一次）—— 本计数只用于判断「是否为 0」，
        /// 不要拿它断具体次数。
        /// </para>
        /// </summary>
        public int ReaderOpenAttempts { get; internal set; }

        /// <summary>
        /// 非 null 时开读器直接抛它（模拟「执行阶段才发现连接断了」）。
        /// <para>
        /// 有了它才能验 <c>OpenAsync</c> 的失败路径：命令与读器作用域<b>必须退掉</b>，
        /// 否则该 <c>Context</c> 之后每条查询都撞排他守卫（永久污染）。
        /// </para>
        /// </summary>
        public Exception ReaderThrows { get; set; }

        /// <summary>
        /// 非 null 时，<c>ExecuteReaderAsync</c> 先等它（模拟「执行阶段很慢」）。
        /// <para>
        /// <b>为什么需要</b>：要测「枚举线程卡在 <c>ExecuteReaderAsync</c> 时，另一线程调
        /// <c>DisposeAsync</c>」这种竞争，就得有个地方把执行<b>停住</b>。
        /// 没有它，「Open 与 Dispose 竞争」在替身上根本表达不出来（D240）。
        /// </para>
        /// </summary>
        public Task ExecuteGate { get; set; }

        /// <summary>已经进入「等待 <see cref="ExecuteGate"/>」的信号（测试用来避免 sleep 猜时序）。</summary>
        public TaskCompletionSource<bool> ExecuteEntered { get; private set; }

        /// <summary>
        /// 非 null 时 <see cref="FakeCommand"/> 的 <c>Dispose</c> 直接抛它。
        /// <para>
        /// <b>为什么需要</b>：真实驱动关闭语句句柄时可能失败（网络断、连接被踢、游标失效），
        /// 而「释放期异常有没有顶掉真正的原因」只能靠这个通道观测 ——
        /// 没有它，<c>OpenAsync</c> 与 <c>DisposeQuietly</c> 两条失败路径的口径差异
        /// 在替身上<b>完全看不出来</b>（D238 复核第三轮）。
        /// </para>
        /// </summary>
        public Exception CommandDisposeThrows { get; set; }

        /// <summary>
        /// 被释放的命令数（<c>FakeCommand.Dispose</c> 计数）。
        /// <para>
        /// 「命令有没有被释放」在行为上通常看不见 —— 命令是托管对象，不释放也只是延迟 GC。
        /// 但长生命周期 <c>Context</c> + 大量查询时，未释放的 <c>DbCommand</c> 会持有参数与
        /// 语句句柄（Oracle 上是共享游标）。所以 <c>OpenAsync</c> 失败路径要在这里留痕。
        /// </para>
        /// </summary>
        public int CommandDisposeCount { get; internal set; }

        /// <summary>最后一条命令的 <c>CommandTimeout</c>（P37）：验证「超时重载真的传下去了」。</summary>
        public int LastCommandTimeout { get; internal set; }

        /// <summary>
        /// <c>DisposeAsync</c> 被调用的次数（P37）。
        /// <para>
        /// 用来区分「异步路径真的走了异步释放」与「异步方法里偷偷调了同步 <c>Dispose()</c>」——
        /// 后者行为上大多等价，但真驱动上同步释放可能阻塞，且属于
        /// 「同一件事两种写法」的漂移（AGENTS.md §1.5）。
        /// </para>
        /// </summary>
        public int CommandAsyncDisposeCount { get; internal set; }

        /// <summary>
        /// 非 null 时，<c>ExecuteNonQuery</c> 直接抛这个异常（模拟驱动失败）。
        /// <para>
        /// AOP 的"失败路径"必须可测：要验的是「异常先原样抛给调用方、同时执行后事件也能看到它」，
        /// 没有这条通道就只能靠真库造错，脆且慢。
        /// </para>
        /// </summary>
        public Exception ExecuteThrows { get; set; }

        /// <summary>
        /// <b>第 N 次 <c>ExecuteNonQuery</c> 决定抛什么</b>（D345）：返回非 null 即抛。
        /// <para>
        /// <b>为什么需要它</b>：<see cref="ExecuteThrows"/> 是「一抛就全抛」，
        /// 只能模拟「第一条语句就失败」。而分块写入的缺陷恰恰在<b>第 2 块</b>才暴露 ——
        /// 前 1 块已执行、回滚必须跟上。没有按次注入，就只能在真库上碰运气。
        /// </para>
        /// <para>
        /// 计数从 <b>1</b> 开始（第 1 次调用传入 1）；<c>ExecuteNonQueryAsync</c>
        /// 内部会调到同步体，所以两条路共用同一个计数。
        /// </para>
        /// </summary>
        public Func<int, Exception> NonQueryInterceptor { get; set; }

        /// <summary><c>ExecuteNonQuery</c> 被调用的累计次数（含异步路径，因为异步体内部调同步体）。</summary>
        public int NonQueryCallCount { get; internal set; }

        /// <summary>
        /// <c>ExecuteNonQuery</c> 之后回填给 Output / InputOutput 参数的值（P32）。
        /// <para>
        /// 真驱动在执行存储过程后会把 OUT 参数的值写回 <c>DbParameter.Value</c>，
        /// 假连接原先什么都不做 ⇒ <c>ProcBuilder.ExecuteWithOutput</c> 永远只能看到 null，
        /// 「OUT 参数真的有值」这条路径在 Core 层<b>无法表达</b>。
        /// 默认 <c>null</c>（等价于驱动没回填，也就是 NULL）。
        /// </para>
        /// </summary>
        public object OutputParameterValue { get; set; }

        /// <summary>当前活动事务（供命令关联）。</summary>
        public FakeTransaction ActiveTransaction { get; internal set; }

        /// <summary>
        /// <b>最后一次开启的事务</b>（D348）—— 提交/回滚后仍保留。
        /// <para>
        /// <see cref="ActiveTransaction"/> 在提交或回滚后会被置 <c>null</c>，
        /// 所以「收尾用的是 <c>CommitAsync</c> 还是同步 <c>Commit</c>」这类断言
        /// <b>必须</b>在另一个不会消失的引用上做。
        /// </para>
        /// </summary>
        public FakeTransaction LastTransaction { get; internal set; }

        /// <summary>
        /// 最近一条命令挂到的事务（P23）。<c>null</c> = 该命令没绑事务。
        /// <para>
        /// 为什么需要它：P13 侦察时已知 <c>BeginDbTransaction</c> 不写 <c>SqlLog</c>，
        /// 于是「开了事务」这件事在假连接上只能靠 <see cref="ActiveTransaction"/> 侧面观察；
        /// 但「<b>事务里的命令是否绑上了事务</b>」同样没留痕 —— 而它在真库上是硬错误。
        /// </para>
        /// </summary>
        public DbTransaction LastCommandTransaction { get; internal set; }

        public FakeConnection()
        {
            SqlLog = new List<string>();
            ExecuteEntered = new TaskCompletionSource<bool>();
            _state = ConnectionState.Open;
        }

        /// <summary>
        /// 当前连接状态（E3 的连接自愈用例需要模拟「连接被驱动关掉」）。
        /// <para>
        /// 默认 <see cref="ConnectionState.Open"/>，既有用例行为不变 ——
        /// 要造「僵尸连接」用 <see cref="Kick"/>。
        /// </para>
        /// </summary>
        private ConnectionState _state;

        /// <summary>
        /// <c>Open()</c> 被调用的次数。
        /// <para>
        /// E3 的自愈用例靠它自证「连接真的被重建了」：只断言「查询成功」是没用的 ——
        /// 假连接即使 State 是 Closed 也照样能返回数据，等于什么都没验证。
        /// </para>
        /// </summary>
        public int OpenCount { get; private set; }

        /// <summary>模拟「驱动因致命错误把连接关掉了」：服务端踢连接 / 池回收 / 网络断。</summary>
        public void Kick()
        {
            _state = ConnectionState.Closed;
        }

        /// <summary>把状态压成 <see cref="ConnectionState.Broken"/>（E3：这种状态刻意不自愈）。</summary>
        public void Break()
        {
            _state = ConnectionState.Broken;
        }

        /// <summary>
        /// <c>Dispose</c> 被调用的次数（E3：自愈时必须把旧连接释放掉，不能只丢引用）。
        /// <para>
        /// 用计数而不是布尔：<c>WaahDBLContext.Dispose()</c> 也会释放当前连接，
        /// 布尔值无法区分「自愈时释放」和「最后收尾时释放」。
        /// </para>
        /// </summary>
        public int DisposeCount { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeCount++;
            }

            base.Dispose(disposing);
        }

        public override string ConnectionString { get; set; }

        public override string Database
        {
            get { return "fake"; }
        }

        public override string DataSource
        {
            get { return "fake"; }
        }

        public override string ServerVersion
        {
            get { return string.IsNullOrEmpty(ServerVersionValue) ? "0" : ServerVersionValue; }
        }

        public override ConnectionState State
        {
            get { return _state; }
        }

        public override void Open()
        {
            OpenCount++;
            _state = ConnectionState.Open;
        }

        public override void Close()
        {
            _state = ConnectionState.Closed;
        }

        public override void ChangeDatabase(string databaseName)
        {
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            ActiveTransaction = new FakeTransaction(this, isolationLevel);
            // ★ D348：<b>提交/回滚后 <c>ActiveTransaction</c> 会被清空</b>，所以另存一份
            //   「最后一次开过的事务」—— 断言「收尾走的是 CommitAsync 还是同步 Commit」必须用它。
            LastTransaction = ActiveTransaction;

            // ★ 记下所有开过的事务（B35）：<c>ActiveTransaction</c> 在提交/回滚后会被置 null，
            //   而**原生批量通道**不建命令 ⇒ <c>LastCommandTransaction</c> 也是 null。
            //   于是「这个事务是怎么收尾的」在事后无从观察 —— 只能靠这条清单。
            BegunTransactions.Add(ActiveTransaction);
            return ActiveTransaction;
        }

        /// <summary>本连接上开过的所有事务（按时间顺序；用于事后断言提交/回滚形态）。</summary>
        public System.Collections.Generic.List<FakeTransaction> BegunTransactions { get; }
            = new System.Collections.Generic.List<FakeTransaction>();

        protected override DbCommand CreateDbCommand()
        {
            return new FakeCommand(this);
        }
    }

    /// <summary>假事务：记录 commit/rollback 动作。</summary>
    internal sealed class FakeTransaction : DbTransaction
    {
        private readonly FakeConnection _connection;

        public bool Committed { get; internal set; }

        public bool RolledBack { get; internal set; }

        /// <summary>
        /// 非 null 时 <see cref="Commit"/> 抛出它（<b>D228</b>：模拟「提交期才发现的失败」，
        /// 如延迟约束冲突 / 串行化失败 / 死锁受害者）。
        /// </summary>
        public Exception CommitFailure { get; set; }

        /// <summary>非 null 时 <see cref="Rollback"/> 抛出它（模拟连接已断等）。</summary>
        public Exception RollbackFailure { get; set; }

        /// <summary>
        /// 走的是<b>异步</b>提交路径（D230）。用于断言 <c>WaahDBLTransaction.CommitAsync()</c>
        /// 没有偷偷退回同步的 <c>Commit()</c> —— 那种「签名 async、行为 sync」从外部看不出来。
        /// </summary>
        public bool CommittedAsync { get; internal set; }

        /// <summary>走的是<b>异步</b>回滚路径（D230）。</summary>
        public bool RolledBackAsync { get; internal set; }

        /// <summary>
        /// 回滚时收到的令牌<b>已经是取消状态</b>（B33 / D316）。
        /// <para>
        /// <b>为什么要记这个</b>：<c>RollbackAsync</c> 第一句是
        /// <c>ThrowIfCancellationRequested</c> 守卫 —— 传入已取消的令牌时它<b>直接抛</b>，
        /// 回滚一步都没做，而外层 <c>catch</c> 又会把异常吞掉 ⇒ 「取消成功、回滚静默跳过」。
        /// 修法是把调用点改成 <c>CancellationToken.None</c>；
        /// 本字段让「传进去的那个令牌是不是已取消」变成可断言的事实
        /// （否则只能靠读代码判断）。
        /// </para>
        /// </summary>
        public bool RollbackTokenWasCancelled { get; internal set; }

        public FakeTransaction(FakeConnection connection, IsolationLevel isolationLevel)
        {
            _connection = connection;
            IsolationLevel = isolationLevel;
        }

        public override IsolationLevel IsolationLevel { get; }

        protected override DbConnection DbConnection
        {
            get { return _connection; }
        }

        public override void Commit()
        {
            if (CommitFailure != null)
            {
                throw CommitFailure;
            }

            Committed = true;
            _connection.ActiveTransaction = null;
        }

        public override void Rollback()
        {
            if (RollbackFailure != null)
            {
                throw RollbackFailure;
            }

            RolledBack = true;
            _connection.ActiveTransaction = null;
        }

        public override async System.Threading.Tasks.Task CommitAsync(
            System.Threading.CancellationToken cancellationToken)
        {
            // Task.Yield() 让「真异步」这件事可观察：同步实现是拿不到这一行的。
            await System.Threading.Tasks.Task.Yield();

            CommittedAsync = true;

            if (CommitFailure != null)
            {
                throw CommitFailure;
            }

            // ★ D348：<b>不再同时设 <c>Committed</c></b> —— 与 D346 对 `RollbackAsync` 的修法一致。
            //   此前两者都设，于是「提交走的是同步 Commit 还是 CommitAsync」在替身上无法区分，
            //   用 `Assert.False(Committed)` 断言异步路径会<b>恒红</b>（本轮就这么撞上的）。
            _connection.ActiveTransaction = null;
        }

        public override async System.Threading.Tasks.Task RollbackAsync(
            System.Threading.CancellationToken cancellationToken)
        {
            await System.Threading.Tasks.Task.Yield();

            // ★ B33 / D316：记录「传进来的令牌是不是已取消」——
            //   真实驱动的 RollbackAsync 第一句就是 ThrowIfCancellationRequested，
            //   已取消时根本回滚不了；这里把那个事实变成可断言的状态。
            RollbackTokenWasCancelled = cancellationToken.IsCancellationRequested;

            RolledBackAsync = true;

            if (RollbackFailure != null)
            {
                throw RollbackFailure;
            }

            // ★ D346：<b>不再同时设 <c>RolledBack</c></b> —— 那是同步路径的标记。
            //   此前两者都设，于是「回滚走了同步 Rollback() 还是异步 RollbackAsync()」
            //   在替身上<b>无法区分</b>：D344 的第一次尝试就是被这一点骗了
            //   （断言 `RolledBack == false` 恒红，报文却指向「走了同步回滚」这个假象）。
            //   现在两个字段各自只代表一条路径，与 <c>Committed</c> / <c>CommittedAsync</c> 对称。
            _connection.ActiveTransaction = null;
        }
    }

    /// <summary>假命令：ExecuteScalar/ExecuteReader 返回预设值，记录命令文本。</summary>
    internal sealed class FakeCommand : DbCommand
    {
        private readonly FakeConnection _connection;

        /// <summary>
        /// 本命令的参数集合（P32 起是<b>实例级、真的存下来</b>）。
        /// <para>
        /// 原先 <c>DbParameterCollection</c> 每次读都 <c>new</c> 一个空集合 ⇒
        /// <c>command.Parameters.Add(p)</c> 加完就丢，<c>ExecuteNonQuery</c> 拿不到参数，
        /// 于是「驱动回填 OUT 参数」这件事在假连接上根本无法模拟。
        /// </para>
        /// </summary>
        private readonly FakeParameterCollection _parameters;

        public FakeCommand(FakeConnection connection)
        {
            _connection = connection;
            _parameters = new FakeParameterCollection();

            // ★ 默认值必须显式给 Text：自动属性默认是 0，而 0 不是合法的 CommandType
            //   （Text=1 / StoredProcedure=4 / TableDirect=512）。真实驱动在构造函数里都会赋 Text，
            //   替身不赋的话，AOP 事件里读到的是 0 —— 一个数据库永远不接受的值。
            CommandType = CommandType.Text;
        }

        public override string CommandText { get; set; }

        private int _commandTimeout;

        /// <summary>超时设置会被记住（P37）—— 「重载有没有把参数传下去」只能这样断言。</summary>
        public override int CommandTimeout
        {
            get { return _commandTimeout; }
            set
            {
                _commandTimeout = value;
                _connection.LastCommandTimeout = value;
            }
        }

        public override CommandType CommandType { get; set; }

        public override bool DesignTimeVisible { get; set; }

        public override UpdateRowSource UpdatedRowSource { get; set; }

        protected override DbConnection DbConnection
        {
            get { return _connection; }
            set { }
        }

        protected override DbParameterCollection DbParameterCollection
        {
            get { return _parameters; }
        }

        private DbTransaction _transaction;

        protected override DbTransaction DbTransaction
        {
            get { return _transaction; }
            set { _transaction = value; }
        }

        public override void Cancel()
        {
        }

        public override int ExecuteNonQuery()
        {
            RecordSql();

            int callIndex = ++_connection.NonQueryCallCount;

            // ★ D345：按次注入（先于 ExecuteThrows —— 后者是「无条件全抛」的粗粒度开关）。
            if (_connection.NonQueryInterceptor != null)
            {
                Exception intercepted = _connection.NonQueryInterceptor(callIndex);
                if (intercepted != null)
                {
                    throw intercepted;
                }
            }

            if (_connection.ExecuteThrows != null)
            {
                throw _connection.ExecuteThrows;
            }


            // P32：模拟真驱动「执行后把 OUT/INOUT 参数的值写回」。
            FillOutputParameters();

            return _connection.NonQueryResult;
        }

        /// <summary>
        /// 异步执行：<b>真的让出一次</b>并记账，用来区分「真异步」与「同步包一层 Task」。
        /// <para>
        /// <c>Task.Yield()</c> 让出执行权后再跑同步体 —— 既保持 <c>NonQueryResult</c> /
        /// <c>ExecuteThrows</c> / 参数回填的既有语义，又保证调用方 <c>await</c> 时确实挂起过。
        /// </para>
        /// </summary>
        public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _connection.AsyncNonQueryCalls++;
            await Task.Yield();
            return ExecuteNonQuery();
        }

        public override object ExecuteScalar()
        {
            RecordSql();
            FillOutputParameters();
            return _connection.ScalarResult;
        }

        /// <summary>
        /// 异步标量执行（D166）：记账 + <c>Task.Yield()</c> 后再跑同步体。
        /// <para>
        /// 与 <see cref="ExecuteNonQueryAsync"/> 同一个理由 —— <c>DbCommand.ExecuteScalarAsync</c>
        /// 的基类默认实现就是「同步跑完包一个已完成 Task」，不记账的话
        /// 「真异步」与「在 async 方法里直接调同步方法」在替身上<b>完全无法区分</b>。
        /// </para>
        /// </summary>
        public override async Task<object> ExecuteScalarAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _connection.AsyncScalarCalls++;
            await Task.Yield();
            return ExecuteScalar();
        }

        /// <summary>异步读器（D166）：记账 + <c>Task.Yield()</c> 后再跑同步体。</summary>
        protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(
            CommandBehavior behavior, CancellationToken cancellationToken)
        {
            // ★ 计数放在令牌检查**之前**：要回答的是「有没有走到驱动」，
            //   而不是「驱动有没有接受这次调用」（M10 靠这一行才抓得住）。
            _connection.ReaderOpenAttempts++;

            if (_connection.ExecuteGate != null)
            {
                _connection.ExecuteEntered.TrySetResult(true);
                await _connection.ExecuteGate;
            }

            cancellationToken.ThrowIfCancellationRequested();
            _connection.AsyncReaderCalls++;
            await Task.Yield();
            return ExecuteDbDataReader(behavior);
        }

        /// <summary>
        /// 模拟真驱动「执行后把 OUT/INOUT 参数的值写回」。
        /// <para>
        /// 真驱动在 <c>ExecuteNonQuery</c> / <c>ExecuteScalar</c> 返回时、以及读器<b>关闭</b>时回填；
        /// 假连接只覆盖前两者（读器由用例直接构造 <see cref="WaahDBL.Execution.OutputParameterReader"/>
        /// 来验收尾逻辑，见 <c>OutputParameterTests</c>）。
        /// </para>
        /// </summary>
        private void FillOutputParameters()
        {
            for (int i = 0; i < _parameters.Count; i++)
            {
                DbParameter parameter = _parameters.ItemAt(i);
                if (parameter != null
                    && (parameter.Direction == ParameterDirection.Output
                        || parameter.Direction == ParameterDirection.InputOutput))
                {
                    parameter.Value = _connection.OutputParameterValue;
                }
            }
        }

        public override void Prepare()
        {
        }

        private void RecordSql()
        {
            _connection.LastSql = CommandText;
            _connection.ExecutedCount++;
            _connection.LastCommandType = CommandType;
            _connection.SqlLog.Add(CommandText);
            // 记下这条命令挂到了哪个事务上（P23）。之前只记文本，于是
            // 「事务里跑的命令到底有没有绑上 DbTransaction」这件事在假连接上完全看不见 ——
            // 真库上它是致命错误（SQLite: "cannot rollback - no transaction is active"），
            // 所以这里必须留痕，让 Core 层能拦住这类回归。
            _connection.LastCommandTransaction = _transaction;
        }

        /// <summary>
        /// 记下「异步释放被调用过一次」（P37），再走基类默认实现（它会转调 <see cref="Dispose(bool)"/>）。
        /// <para>
        /// 不写成 <c>async</c> 方法：本项目锁 C# 6，<c>async ValueTask</c> 写不了；
        /// 直接返回基类的 <c>ValueTask</c> 即可 —— 要验证的是「异步入口有没有被走到」，不是它内部怎么实现。
        /// </para>
        /// </summary>
        public override System.Threading.Tasks.ValueTask DisposeAsync()
        {
            _connection.CommandAsyncDisposeCount++;
            return base.DisposeAsync();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _connection.CommandDisposeCount++;

                if (_connection.CommandDisposeThrows != null)
                {
                    throw _connection.CommandDisposeThrows;
                }
            }

            base.Dispose(disposing);
        }

        protected override DbParameter CreateDbParameter()
        {
            return new FakeParameter();
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            _connection.ReaderOpenAttempts++;

            if (_connection.ReaderThrows != null)
            {
                throw _connection.ReaderThrows;
            }

            RecordSql();

            // 真驱动在「读器关闭」时回填输出参数；本替身感知不到关闭，只能在创建时先填上。
            // 「框架必须等关闭才拷」这件事由 OutputParameterTests 直接构造 OutputParameterReader 验收，
            // 不依赖这里的时序。
            FillOutputParameters();

            DataTable table = _connection.ReaderResult;

            if (_connection.ReaderFactory != null)
            {
                return _connection.ReaderFactory(table ?? new DataTable());
            }

            return table == null
                ? new DataTableReader(new DataTable())
                : new DataTableReader(table);
        }
    }

    /// <summary>
    /// 假参数集合：<b>真的把参数存下来</b>（P32）。
    /// <para>
    /// 原先是「读一次 new 一个空集合」，于是 <c>command.Parameters.Add(…)</c> 加完即丢 ——
    /// 「驱动回填 OUT 参数」这件事在假连接上无法表达，<c>ExecuteWithOutput</c> 的有值路径测不了。
    /// 现在改为实例级列表，<see cref="FakeCommand.ExecuteNonQuery"/> 才能遍历并回填。
    /// </para>
    /// </summary>
    internal sealed class FakeParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _items = new List<DbParameter>();

        /// <summary>按序号取参数（供 <see cref="FakeCommand"/> 回填 OUT 参数用；<c>GetParameter</c> 是 protected，外部取不到）。</summary>
        internal DbParameter ItemAt(int index)
        {
            return index >= 0 && index < _items.Count ? _items[index] : null;
        }

        public override int Count
        {
            get { return _items.Count; }
        }

        public override object SyncRoot
        {
            get { return _items; }
        }

        public override int Add(object value)
        {
            _items.Add((DbParameter)value);
            return _items.Count - 1;
        }

        public override void AddRange(Array values)
        {
            foreach (object value in values)
            {
                _items.Add((DbParameter)value);
            }
        }

        public override void Clear()
        {
            _items.Clear();
        }

        public override bool Contains(object value)
        {
            return _items.Contains((DbParameter)value);
        }

        public override bool Contains(string value)
        {
            return IndexOf(value) >= 0;
        }

        public override void CopyTo(Array array, int index)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                array.SetValue(_items[i], index + i);
            }
        }

        public override System.Collections.IEnumerator GetEnumerator()
        {
            return _items.GetEnumerator();
        }

        public override int IndexOf(object value)
        {
            return _items.IndexOf((DbParameter)value);
        }

        public override int IndexOf(string parameterName)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i].ParameterName, parameterName, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        public override void Insert(int index, object value)
        {
            _items.Insert(index, (DbParameter)value);
        }

        public override void Remove(object value)
        {
            _items.Remove((DbParameter)value);
        }

        public override void RemoveAt(int index)
        {
            _items.RemoveAt(index);
        }

        public override void RemoveAt(string parameterName)
        {
            int index = IndexOf(parameterName);
            if (index >= 0)
            {
                _items.RemoveAt(index);
            }
        }

        protected override DbParameter GetParameter(int index)
        {
            return ItemAt(index);
        }

        protected override DbParameter GetParameter(string parameterName)
        {
            int index = IndexOf(parameterName);
            return index < 0 ? null : _items[index];
        }

        protected override void SetParameter(int index, DbParameter value)
        {
            _items[index] = value;
        }

        protected override void SetParameter(string parameterName, DbParameter value)
        {
            int index = IndexOf(parameterName);
            if (index >= 0)
            {
                _items[index] = value;
            }
            else
            {
                _items.Add(value);
            }
        }
    }

    internal sealed class FakeParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; }
        public override string SourceColumn { get; set; }

        /// <summary>
        /// 参数取值版本的来源（<c>UpdateDataset</c> 用）。
        /// <para>
        /// <b>必须显式实现</b>：真实驱动对这个属性的默认值并不一致 ——
        /// SQLite 给 <c>Default</c>，其余给 <c>Current</c>（实测，见 Ado.BindRowParameters）。
        /// 替身若不声明，就继承基类的 <c>Current</c>，于是「Default 落进已删除行会炸」这条路径
        /// 在 Core 层根本复现不出来。
        /// </para>
        /// </summary>
        public override System.Data.DataRowVersion SourceVersion { get; set; }

        /// <summary>构造：把 <see cref="SourceVersion"/> 初始化成 <c>Current</c>（与真实驱动一致）。</summary>
        public FakeParameter()
        {
            // ★ 自动属性的默认值是 0，而 0 不是合法的 <see cref="System.Data.DataRowVersion"/>
            //   （合法值只有 Original/Current/Proposed/Default），传给 DataRow 会抛
            //   「Version must be Original, Current, or Proposed.」—— 真实驱动的构造函数都会赋 Current。
            SourceVersion = System.Data.DataRowVersion.Current;
        }

        public override object Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }
}
