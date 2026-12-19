using System;
using System.Collections;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>读器计数器</b>：包住 <see cref="DbDataReader"/>，统计读到的行数，并在<b>释放时</b>
    /// 触发 <see cref="Aop.Executed"/>。
    /// <para>
    /// <b>为什么必须包读器</b>：查询的耗时与行数只有读完才知道。若在
    /// <c>ExecuteReader</c> 返回时就发 After，测到的只是「首行就绪」的耗时 ——
    /// 大结果集能被低报一个数量级，那对慢查询监控是<b>误导</b>，比不报更糟。
    /// </para>
    /// <para>
    /// <b>为什么在 Dispose 而不是读完最后一行</b>：调用方可能中途 <c>break</c>（`while (r.Read())` 里
    /// 提前跳出）、也可能只取第一行走人。只有释放那一刻才能确定「这次读结束了」。
    /// </para>
    /// <para>
    /// 除「计数 + 收尾」外的一切都原样转发 —— 包括 <c>GetFieldValue&lt;T&gt;</c>、
    /// <c>GetStream</c> 这些基类虚方法（它们默认走这里已转发的抽象成员，行为不变）。
    /// </para>
    /// <para>
    /// ★ <b>异步成员必须显式转发（D240）</b>：<see cref="DbDataReader"/> 的
    /// <c>ReadAsync</c> / <c>NextResultAsync</c> / <c>DisposeAsync</c> 默认实现都是
    /// 「调同步版本 + 包一个已完成的 Task」。不重写的话，<b>一订阅 <c>Executed</c></b>
    /// 异步流就静默退化成同步读（<c>StreamAsync</c> 的「不占线程」立刻失效），
    /// 而且每行还多分配一个 <c>Task</c>（恰好抵消 D239 的快路径）。
    /// 这三个不会抛异常、不会报警，只会让「异步」变成名义上的。
    /// </para>
    /// </summary>
    internal sealed class AopDataReader : DbDataReader
    {
        private readonly DbDataReader _inner;
        private readonly AopDbCommand _owner;
        private readonly AopExecutingEventArgs _before;
        private int _rowsRead;
        private Exception _error;
        private bool _completed;

        internal AopDataReader(DbDataReader inner, AopDbCommand owner, AopExecutingEventArgs before)
        {
            _inner = inner;
            _owner = owner;
            _before = before;
        }

        // ────────────────────── 计数点 ──────────────────────

        public override bool Read()
        {
            try
            {
                bool has = _inner.Read();
                if (has)
                {
                    _rowsRead++;
                }

                return has;
            }
            catch (Exception ex)
            {
                // 读到一半失败（连接断、转换错）：记下来，释放时连同行数一起报出去。
                // 不在这里发事件 —— 调用栈正往上抛，此处发一条"已执行"会与真正的异常路径重复。
                _error = ex;
                throw;
            }
        }

        public override bool NextResult()
        {
            try
            {
                return _inner.NextResult();
            }
            catch (Exception ex)
            {
                _error = ex;
                throw;
            }
        }

        // ────────────────────── 异步转发（D240）──────────────────────
        // 基类默认实现都是「同步版本 + 已完成的 Task」：不重写就等于把异步吃掉。

        /// <summary>
        /// 异步读一行。<b>必须</b>转发给内层 —— 否则订阅 <c>Executed</c> 之后
        /// <c>StreamAsync</c> 的每一行都变成同步阻塞读（且多分配一个 Task）。
        /// </summary>
        public override Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            return ReadAsyncCore(cancellationToken);
        }

        private async Task<bool> ReadAsyncCore(CancellationToken cancellationToken)
        {
            try
            {
                bool has = await _inner.ReadAsync(cancellationToken).ConfigureAwait(false);

                if (has)
                {
                    _rowsRead++;
                }

                return has;
            }
            catch (Exception ex)
            {
                // 与同步版同口径：记下来，释放时连同行数一起报出去。
                _error = ex;
                throw;
            }
        }

        /// <summary>异步切下一个结果集（同样必须转发）。</summary>
        public override Task<bool> NextResultAsync(CancellationToken cancellationToken)
        {
            return NextResultAsyncCore(cancellationToken);
        }

        private async Task<bool> NextResultAsyncCore(CancellationToken cancellationToken)
        {
            try
            {
                return await _inner.NextResultAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _error = ex;
                throw;
            }
        }

        /// <summary>
        /// 异步释放：转发给内层的 <c>DisposeAsync</c>（否则内层的异步关闭也白写），
        /// 并在 <c>finally</c> 里触发 <c>Executed</c> —— 与同步 <c>Dispose</c> 的收尾口径一致。
        /// </summary>
        public override ValueTask DisposeAsync()
        {
            return new ValueTask(DisposeAsyncCore());
        }

        private async Task DisposeAsyncCore()
        {
            try
            {
                await _inner.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                Complete();
            }
        }

        public override void Close()
        {
            _inner.Close();
            Complete();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            Complete();
            base.Dispose(disposing);
        }

        private void Complete()
        {
            if (_completed)
            {
                return;   // Close + Dispose 双调用是常态，不能发两次
            }

            _completed = true;
            _owner.End(_before, null, _rowsRead, null, _error);
        }

        // ────────────────────── 属性转发 ──────────────────────

        public override int Depth
        {
            get { return _inner.Depth; }
        }

        public override int FieldCount
        {
            get { return _inner.FieldCount; }
        }

        public override bool HasRows
        {
            get { return _inner.HasRows; }
        }

        public override bool IsClosed
        {
            get { return _inner.IsClosed; }
        }

        public override int RecordsAffected
        {
            get { return _inner.RecordsAffected; }
        }

        public override object this[int ordinal]
        {
            get { return _inner[ordinal]; }
        }

        public override object this[string name]
        {
            get { return _inner[name]; }
        }

        // ────────────────────── 取值转发 ──────────────────────

        public override bool GetBoolean(int ordinal)
        {
            return _inner.GetBoolean(ordinal);
        }

        public override byte GetByte(int ordinal)
        {
            return _inner.GetByte(ordinal);
        }

        public override long GetBytes(int ordinal, long dataOffset, byte[] buffer, int bufferOffset, int length)
        {
            return _inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        }

        public override char GetChar(int ordinal)
        {
            return _inner.GetChar(ordinal);
        }

        public override long GetChars(int ordinal, long dataOffset, char[] buffer, int bufferOffset, int length)
        {
            return _inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        }

        public override string GetDataTypeName(int ordinal)
        {
            return _inner.GetDataTypeName(ordinal);
        }

        public override DateTime GetDateTime(int ordinal)
        {
            return _inner.GetDateTime(ordinal);
        }

        public override decimal GetDecimal(int ordinal)
        {
            return _inner.GetDecimal(ordinal);
        }

        public override double GetDouble(int ordinal)
        {
            return _inner.GetDouble(ordinal);
        }

        public override IEnumerator GetEnumerator()
        {
            return _inner.GetEnumerator();
        }

        public override Type GetFieldType(int ordinal)
        {
            return _inner.GetFieldType(ordinal);
        }

        public override float GetFloat(int ordinal)
        {
            return _inner.GetFloat(ordinal);
        }

        public override Guid GetGuid(int ordinal)
        {
            return _inner.GetGuid(ordinal);
        }

        public override short GetInt16(int ordinal)
        {
            return _inner.GetInt16(ordinal);
        }

        public override int GetInt32(int ordinal)
        {
            return _inner.GetInt32(ordinal);
        }

        public override long GetInt64(int ordinal)
        {
            return _inner.GetInt64(ordinal);
        }

        public override string GetName(int ordinal)
        {
            return _inner.GetName(ordinal);
        }

        public override int GetOrdinal(string name)
        {
            return _inner.GetOrdinal(name);
        }

        public override string GetString(int ordinal)
        {
            return _inner.GetString(ordinal);
        }

        public override object GetValue(int ordinal)
        {
            return _inner.GetValue(ordinal);
        }

        public override int GetValues(object[] values)
        {
            return _inner.GetValues(values);
        }

        public override bool IsDBNull(int ordinal)
        {
            return _inner.IsDBNull(ordinal);
        }
    }
}
