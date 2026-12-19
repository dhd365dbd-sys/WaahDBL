using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>转发读器基类</b>：把全部成员转发给内部的 <see cref="DataTableReader"/>。
    /// <para>
    /// <b>为什么需要它</b>：<see cref="DataTableReader"/> 是 <c>sealed</c>，无法派生。
    /// 而 D237 的异步流有两条路径是「读器必须反常」才能验的：
    /// 关闭失败（<see cref="ThrowingOnDisposeReader"/>）、读期间挂住
    /// （<see cref="BlockingReadReader"/>）。没有这个基类，每个都要抄 150 行转发。
    /// </para>
    /// </summary>
    internal abstract class ForwardingReader : DbDataReader
    {
        private readonly DbDataReader _inner;

        protected ForwardingReader(DataTable table)
        {
            _inner = new DataTableReader(table);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override int Depth { get { return _inner.Depth; } }

        public override int FieldCount { get { return _inner.FieldCount; } }

        public override bool HasRows { get { return _inner.HasRows; } }

        public override bool IsClosed { get { return _inner.IsClosed; } }

        public override int RecordsAffected { get { return _inner.RecordsAffected; } }

        public override object this[int ordinal] { get { return _inner[ordinal]; } }

        public override object this[string name] { get { return _inner[name]; } }

        public override bool GetBoolean(int ordinal) { return _inner.GetBoolean(ordinal); }

        public override byte GetByte(int ordinal) { return _inner.GetByte(ordinal); }

        public override long GetBytes(int ordinal, long dataOffset, byte[] buffer, int bufferOffset, int length)
        {
            return _inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        }

        public override char GetChar(int ordinal) { return _inner.GetChar(ordinal); }

        public override long GetChars(int ordinal, long dataOffset, char[] buffer, int bufferOffset, int length)
        {
            return _inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        }

        public override string GetDataTypeName(int ordinal) { return _inner.GetDataTypeName(ordinal); }

        public override DateTime GetDateTime(int ordinal) { return _inner.GetDateTime(ordinal); }

        public override decimal GetDecimal(int ordinal) { return _inner.GetDecimal(ordinal); }

        public override double GetDouble(int ordinal) { return _inner.GetDouble(ordinal); }

        public override Type GetFieldType(int ordinal) { return _inner.GetFieldType(ordinal); }

        public override float GetFloat(int ordinal) { return _inner.GetFloat(ordinal); }

        public override Guid GetGuid(int ordinal) { return _inner.GetGuid(ordinal); }

        public override short GetInt16(int ordinal) { return _inner.GetInt16(ordinal); }

        public override int GetInt32(int ordinal) { return _inner.GetInt32(ordinal); }

        public override long GetInt64(int ordinal) { return _inner.GetInt64(ordinal); }

        public override string GetName(int ordinal) { return _inner.GetName(ordinal); }

        public override int GetOrdinal(string name) { return _inner.GetOrdinal(name); }

        public override string GetString(int ordinal) { return _inner.GetString(ordinal); }

        public override object GetValue(int ordinal) { return _inner.GetValue(ordinal); }

        public override int GetValues(object[] values) { return _inner.GetValues(values); }

        public override bool IsDBNull(int ordinal) { return _inner.IsDBNull(ordinal); }

        public override bool NextResult() { return _inner.NextResult(); }

        public override bool Read() { return _inner.Read(); }

        public override System.Collections.IEnumerator GetEnumerator() { return _inner.GetEnumerator(); }
    }

    /// <summary>
    /// <b>关闭时会抛异常的读器</b> —— 模拟真实驱动「关读器失败」。
    /// <para>
    /// <b>为什么要这个替身</b>：<see cref="DataTableReader"/> 的释放永远成功，于是
    /// 「读器关闭抛异常时，命令行与读器作用域是否仍然退掉」在假连接上<b>根本表达不出来</b> ——
    /// 而手写 <c>IAsyncEnumerable</c> 恰恰最容易在这里漏一条：
    /// 同步版靠 <c>using</c> 嵌套，编译器保证「前一个释放炸了，后两个照样执行」；
    /// 手写的释放序列没有这层保证（D237 首版就是顺序 <c>if</c>，漏了）。
    /// </para>
    /// <para>
    /// 真库上这不是假设：连接被服务端踢掉、TDS 流半途断开、网络闪断，
    /// 都会让 <c>reader.Dispose()</c> 在关闭过程中抛。
    /// </para>
    /// </summary>
    internal sealed class ThrowingOnDisposeReader : ForwardingReader
    {
        internal ThrowingOnDisposeReader(DataTable table)
            : base(table)
        {
        }

        /// <summary>
        /// 关键语义：底层读器<b>确实关掉了</b>（连接已空闲），但关闭过程报错。
        /// 于是「作用域计数没归零」只可能来自调用方的释放序列被异常打断 ——
        /// 正是要验的那件事。
        /// </summary>
        public override ValueTask DisposeAsync()
        {
            // 先让基类把底层读器关掉，再抛 —— 保证失败点只在「释放序列被中断」。
            base.DisposeAsync();

            throw new InvalidOperationException("模拟读器关闭失败");
        }
    }

    /// <summary>
    /// <b>耗尽之后再 <c>Read</c> 就抛</b>的读器 —— 用于证明「枚举结束后不再碰读器」。
    /// <para>
    /// <b>为什么需要</b>：<see cref="DataTableReader"/> 对「已耗尽后重复 <c>Read</c>」很宽容
    /// （一直返回 <c>false</c>），于是「枚举结束后有没有多读一次」在它身上<b>观测不到</b> ——
    /// D238 复核的 B 就是靠这个替身才证明的。真驱动不保证宽容：部分实现在结果集关闭后
    /// <c>Read</c> 直接抛。
    /// </para>
    /// </summary>
    internal sealed class OnceOnlyReader : ForwardingReader
    {
        private bool _exhausted;

        internal OnceOnlyReader(DataTable table)
            : base(table)
        {
        }

        /// <summary>是否已经读到过 <c>false</c>。</summary>
        internal bool ReachedEnd { get; private set; }

        public override bool Read()
        {
            if (_exhausted)
            {
                throw new InvalidOperationException("结果集已耗尽，不应再 Read");
            }

            bool ok = base.Read();

            if (!ok)
            {
                _exhausted = true;
                ReachedEnd = true;
            }

            return ok;
        }
    }

    /// <summary>
    /// <b>读时会挂住的读器</b> —— 用于证明取消令牌真的透传到了 <c>ReadAsync</c>。
    /// <para>
    /// <b>为什么必须有它</b>：<see cref="DataTableReader"/> 的 <c>ReadAsync</c> 立即完成，
    /// 于是「<c>ReadAsync(token)</c> 还是 <c>ReadAsync(None)</c>」在行为上<b>完全一样</b> ——
    /// 变异测试里 M11（把令牌换成 <c>None</c>）就是靠这个存活的。
    /// 一个永不返回、只随令牌取消而退出的 <c>ReadAsync</c>，才能把二者区分开：
    /// 令牌没透传 ⇒ 永远不返回。
    /// </para>
    /// <para>
    /// 真库上这是常态：长查询的下一批数据要等网络，那段时间<b>只</b>能被取消打断。
    /// </para>
    /// </summary>
    internal sealed class BlockingReadReader : ForwardingReader
    {
        private readonly TaskCompletionSource<bool> _entered =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly int _blockAfterReads;
        private int _reads;

        /// <param name="table">数据。</param>
        /// <param name="blockAfterReads">
        /// 前多少次 <c>ReadAsync</c> 正常返回，之后开始挂住。
        /// <c>0</c> = 第一次就挂（覆盖「首次读取」路径）；
        /// <c>1</c> = 读出一行后才挂（覆盖<b>快路径</b>的令牌透传）。
        /// </param>
        internal BlockingReadReader(DataTable table, int blockAfterReads = 0)
            : base(table)
        {
            _blockAfterReads = blockAfterReads;
        }

        /// <summary>已经进入 <c>ReadAsync</c> 的信号（测试用它避免「靠 sleep 猜时序」）。</summary>
        internal Task Entered
        {
            get { return _entered.Task; }
        }

        /// <summary>前 <c>blockAfterReads</c> 次正常读；此后永不返回，直到令牌取消。</summary>
        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            _reads++;

            if (_reads <= _blockAfterReads)
            {
                return Read();
            }

            _entered.TrySetResult(true);

            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);

            return false;
        }
    }

    /// <summary>
    /// <b>记录释放次数的读器</b> —— 用于证明「正常读完就释放，不必等 <c>DisposeAsync</c>」。
    /// <para>
    /// <b>为什么需要</b>：读完是否已经释放，在 <see cref="DataTableReader"/> 上<b>看不出来</b>
    /// （它被释放与否行为一样）。首版把释放全推给 <c>DisposeAsync</c>，
    /// 而调用方看到 <c>MoveNextAsync</c> 返回 <c>false</c> 就以为结束 —— 手写展开在 C# 6 里
    /// 是唯一选择，漏 <c>finally</c> 很常见，读器与连接就一直被占着（D238 复核 C）。
    /// </para>
    /// </summary>
    internal sealed class DisposeCountingReader : ForwardingReader
    {
        internal DisposeCountingReader(DataTable table)
            : base(table)
        {
        }

        /// <summary><c>Dispose</c> 被调用的次数（异步释放经由基类转到这里）。</summary>
        internal int DisposeCount { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeCount++;
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// <b>释放会挂住的读器</b> —— 用于证明「第二个 <c>DisposeAsync</c> 会等第一个真正完成」。
    /// <para>
    /// <b>为什么需要</b>：单线程顺序调用两遍 <c>DisposeAsync</c> 时，首版第二次直接返回
    /// <b>已完成的</b> <c>ValueTask</c> —— 而第一次可能还卡在 <c>reader.DisposeAsync()</c> 上，
    /// 于是「Dispose 返回」≠「资源已释放」。这个替身让第一次释放停在半路，
    /// 才能观测「第二次到底有没有等」（D238 复核 E）。
    /// </para>
    /// </summary>
    internal sealed class BlockingDisposeReader : ForwardingReader
    {
        private readonly TaskCompletionSource<bool> _entered =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource<bool> _release =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        internal BlockingDisposeReader(DataTable table)
            : base(table)
        {
        }

        /// <summary>已经进入 <c>DisposeAsync</c>（测试用它避免「靠 sleep 猜时序」）。</summary>
        internal Task Entered
        {
            get { return _entered.Task; }
        }

        /// <summary>放行释放。</summary>
        internal void Release()
        {
            _release.TrySetResult(true);
        }

        /// <summary>真正<b>完成</b>释放的次数（放行之后才自增，所以能区分「返回」与「完成」）。</summary>
        internal int CompletedDisposeCount { get; private set; }

        public override async ValueTask DisposeAsync()
        {
            _entered.TrySetResult(true);

            await _release.Task.ConfigureAwait(false);

            CompletedDisposeCount++;

            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
