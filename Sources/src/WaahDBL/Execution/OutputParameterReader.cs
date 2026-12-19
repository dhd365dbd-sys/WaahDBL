using System;
using System.Collections;
using System.Data;
using System.Data.Common;
using System.Threading.Tasks;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>输出参数回写装饰器</b>：包住读器，在<b>关闭/释放</b>那一刻把驱动回填的
    /// OUT / INOUT 参数值拷回 <see cref="ParameterSpec"/>。
    /// <para>
    /// <b>为什么不能在 <c>ExecuteReader</c> 返回时就回写</b>：ADO.NET 的约定是
    /// 「输出参数在<b>读器关闭后</b>才可用」（结果集还没消费完时，服务端根本没算完）。
    /// 提前拷回来拿到的是 <c>DBNull</c> 或初值 —— 那比不拷更糟：看起来"回写成功"，
    /// 值是错的。所以必须挂到 <see cref="Close"/> / <see cref="Dispose(bool)"/> 上。
    /// </para>
    /// <para>
    /// <b>为什么 <c>Close</c> 与 <c>Dispose</c> 都可能来</b>：<c>using</c> 走 <c>Dispose</c>，
    /// 而 <c>while (r.Read())</c> 之后有人只调 <c>Close()</c>。两条路都会到 <see cref="Complete"/>，
    /// 靠 <c>_completed</c> 保证只回写一次（重复回写会把值覆盖成第二次读到的值，同样是错的）。
    /// </para>
    /// </summary>
    internal sealed class OutputParameterReader : DbDataReader
    {
        private readonly DbDataReader _inner;
        private readonly DbCommand _command;
        private readonly ParameterSpec[] _specs;
        private bool _completed;

        /// <summary>命令是否已释放（同步 / 异步两条路径互斥，只执行一次）。</summary>
        private bool _commandReleased;

        /// <summary>
        /// 读器<b>作用域</b>（D258）：读器存活期间必须让 Context 知道「有读器开着」，
        /// 否则 <c>EnsureNoOpenReader</c> 全线失效 —— 在 <c>using (reader)</c> 里开事务不会被拦，
        /// 而多数驱动在同一连接上「读器未关就开事务」会直接抛，报错位置离成因很远。
        /// </summary>
        private readonly IDisposable _scope;

        internal OutputParameterReader(DbDataReader inner, DbCommand command, ParameterSpec[] specs, IDisposable scope)
        {
            _inner = inner;
            _command = command;
            _specs = specs;
            _scope = scope;
        }

        /// <summary>
        /// 把驱动回填的值拷回规格。<b>只拷输出方向</b>；<c>DBNull</c> 归一成 <c>null</c>
        /// （与 AOP 参数快照的口径一致 —— 调用方判断「有没有值」用 <c>== null</c> 就够了）。
        /// </summary>
        internal static void WriteBack(ParameterSpec[] specs, DbCommand command)
        {
            if (specs == null || specs.Length == 0 || command == null)
            {
                return;
            }

            DbParameterCollection parameters = command.Parameters;

            // 参数个数对不上说明调方改过参数集合（或命令被替换），宁可不写也别按位置错位写 ——
            // 把「参数 A 的输出」写进「规格 B」是彻底的静默错数据。
            if (parameters == null || parameters.Count != specs.Length)
            {
                return;
            }

            for (int i = 0; i < specs.Length; i++)
            {
                ParameterSpec spec = specs[i];
                if (spec == null || spec.Direction == ParameterDirection.Input)
                {
                    continue;
                }

                object value = parameters[i].Value;
                spec.Value = value == DBNull.Value ? null : value;
            }
        }

        private void Complete()
        {
            if (_completed)
            {
                return;
            }

            _completed = true;

            // ★ 顺序不能换：① 回写要读 `_command.Parameters`；② 作用域。
            //   ③ 释放命令**不在**这里 —— 见 <see cref="ReleaseCommand"/> 的说明。
            WriteBack(_specs, _command);

            // 读器已收尾 ⇒ 释放作用域（Close 与 Dispose 都会走到这里，_completed 已去重）。
            if (_scope != null)
            {
                _scope.Dispose();
            }
        }

        /// <summary>
        /// 同步释放命令（同步出口用）。
        /// <para>
        /// ★ <b>B38 / D317</b>：命令由本装饰器持有，必须由本装饰器释放 ——
        /// <c>ExecuteReader</c> 把 command 交给装饰器后就不再管它（成功路径没有 using）。
        /// </para>
        /// <para>
        /// ★ <b>B43 / D319</b>：<b>为什么不在 <see cref="Complete"/> 里释放</b> ——
        /// <c>Complete()</c> 被同步与异步两条收尾路径<b>共用</b>，把它写死成同步
        /// <c>Dispose()</c> 会让 <c>await reader.DisposeAsync()</c> 里的命令释放
        /// 也退回同步（P37：异步入口里做同步阻塞）。这正是 D317 修复时重演的缺陷 ——
        /// 内层读器已经 <c>await DisposeAsync()</c> 了，命令那一格却漏了。
        /// </para>
        /// </summary>
        private void ReleaseCommand()
        {
            if (_command == null || _commandReleased)
            {
                return;
            }

            _commandReleased = true;
            _command.Dispose();
        }

        /// <summary>异步释放命令（异步出口用）—— 与 <see cref="ReleaseCommand"/> 成对，只执行一次。</summary>
        private async System.Threading.Tasks.Task ReleaseCommandAsync()
        {
            if (_command == null || _commandReleased)
            {
                return;
            }

            _commandReleased = true;
            await _command.DisposeAsync().ConfigureAwait(false);
        }

        // ────────────────────── 收尾 ──────────────────────

        public override void Close()
        {
            // 先关内层（驱动在这一步回填输出参数），再拷值：顺序反了拿到的还是旧值。
            _inner.Close();
            Complete();
            ReleaseCommand();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            Complete();
            ReleaseCommand();
            base.Dispose(disposing);
        }

        /// <summary>
        /// 异步释放 —— ★ <b>B39 / D317：必须重写</b>。
        /// <para>
        /// <see cref="DbDataReader.DisposeAsync"/> 的基类实现是「调同步 <c>Dispose()</c> +
        /// 返回一个已完成的 <c>ValueTask</c>」。不重写的话，调用方的
        /// <c>await reader.DisposeAsync()</c> 会退化成同步释放 ——
        /// 内层 <c>AopDataReader.DisposeAsyncCore</c>（以及更里面驱动的异步释放）
        /// <b>永远不会被调用</b>，D240 在 AopDataReader 那一层做的转发等于白做。
        /// </para>
        /// <para>
        /// 这是「同一不变式、装饰器一层层套」的第二层：里层补了异步、外层忘了补，
        /// 外部看到的行为仍然退化成同步，而且<b>没有任何报错</b>。
        /// </para>
        /// </summary>
        public override ValueTask DisposeAsync()
        {
            return new ValueTask(DisposeAsyncCore());
        }

        private async System.Threading.Tasks.Task DisposeAsyncCore()
        {
            try
            {
                await _inner.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                // 与同步版同一收尾顺序（回写 → 作用域 → 命令），_completed 保证前两步只跑一次；
                // ★ 但命令必须走**异步**释放（B43 / D319）—— 否则 `await reader.DisposeAsync()`
                //   里的命令释放会退回同步，P37 在异步入口重演。
                Complete();
                await ReleaseCommandAsync().ConfigureAwait(false);
            }
        }

        /// <summary>异步读一行 —— 同样必须重写（理由见 <see cref="DisposeAsync"/>）。</summary>
        public override System.Threading.Tasks.Task<bool> ReadAsync(
            System.Threading.CancellationToken cancellationToken)
        {
            return _inner.ReadAsync(cancellationToken);
        }

        /// <summary>异步取下一结果集 —— 同样必须重写。</summary>
        public override System.Threading.Tasks.Task<bool> NextResultAsync(
            System.Threading.CancellationToken cancellationToken)
        {
            return _inner.NextResultAsync(cancellationToken);
        }

        // ────────────────────── 转发 ──────────────────────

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

        public override bool Read()
        {
            return _inner.Read();
        }

        public override bool NextResult()
        {
            return _inner.NextResult();
        }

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

        public override DataTable GetSchemaTable()
        {
            return _inner.GetSchemaTable();
        }
    }
}
