using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>命令级 AOP 装饰器</b>：包住 <see cref="DbCommand"/>，在每次真正执行前后触发
    /// <see cref="Aop.Executing"/> / <see cref="Aop.Executed"/>。
    /// <para>
    /// <b>为什么用装饰器而不是在每个执行点埋代码</b>：全库有 95 处 <c>command.ExecuteXxx()</c>
    /// （同步 76 / 异步 19），逐点埋漏一处就<b>静默没有事件</b>，而且没有任何编译期提示；
    /// 装饰器只改「创建命令」这一个入口，覆盖 100%，以后新增路径也自动覆盖。
    /// </para>
    /// <para>
    /// <b>只在有订阅者时才包装</b>（<c>Context.CreateCommand</c> 里判 <see cref="Aop.HasAny"/>）——
    /// 没有订阅者时既不建包装对象、也不取时间戳、也不拍参数快照，开销为零。
    /// </para>
    /// <para>
    /// <b>同一条命令被反复执行</b>（<c>UpdateDataset</c> 逐行、批量分块）时，事件会<b>按执行次数</b>触发，
    /// 每次都是当时那一刻的参数快照 —— 这正是快照而非活参数对象的原因。
    /// </para>
    /// </summary>
    internal sealed class AopDbCommand : DbCommand
    {
        private readonly DbCommand _inner;
        private readonly Aop _aop;
        private readonly SqlStatementKind _kind;
        private readonly string _targetName;

        internal AopDbCommand(DbCommand inner, Aop aop, SqlStatementKind kind, string targetName)
        {
            if (inner == null)
            {
                throw new ArgumentNullException("inner");
            }

            _inner = inner;
            _aop = aop;
            _kind = kind;
            _targetName = targetName;
        }

        /// <summary>
        /// 剥掉 AOP 包装、取回驱动真实的命令。
        /// <para>
        /// 少数路径必须拿到<b>真实类型</b>才能工作（如 SQL Server 的
        /// <c>SqlCommand.ExecuteXmlReader</c> 是专有成员，<c>as SqlCommand</c> 对包装类型恒为 null）。
        /// </para>
        /// </summary>
        internal static DbCommand Unwrap(DbCommand command)
        {
            AopDbCommand wrapped = command as AopDbCommand;
            return wrapped == null ? command : wrapped._inner;
        }

        // ══════════════════════════════════════════════════════════════════
        //  执行拦截
        // ══════════════════════════════════════════════════════════════════

        public override int ExecuteNonQuery()
        {
            AopExecutingEventArgs before = Begin();
            try
            {
                int affected = _inner.ExecuteNonQuery();
                End(before, affected, null, affected, null);
                return affected;
            }
            catch (Exception ex)
            {
                End(before, null, null, null, ex);
                throw;
            }
        }

        public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            AopExecutingEventArgs before = Begin();
            try
            {
                int affected = await _inner.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                End(before, affected, null, affected, null);
                return affected;
            }
            catch (Exception ex)
            {
                End(before, null, null, null, ex);
                throw;
            }
        }

        public override object ExecuteScalar()
        {
            AopExecutingEventArgs before = Begin();
            try
            {
                object result = _inner.ExecuteScalar();

                // 标量没有"影响行数"概念：RowsAffected / RowsRead 都是 null，值在 Result 里。
                End(before, null, null, NormalizeScalar(result), null);
                return result;
            }
            catch (Exception ex)
            {
                End(before, null, null, null, ex);
                throw;
            }
        }

        public override async Task<object> ExecuteScalarAsync(CancellationToken cancellationToken)
        {
            AopExecutingEventArgs before = Begin();
            try
            {
                object result = await _inner.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                End(before, null, null, NormalizeScalar(result), null);
                return result;
            }
            catch (Exception ex)
            {
                End(before, null, null, null, ex);
                throw;
            }
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            AopExecutingEventArgs before = Begin();
            try
            {
                DbDataReader reader = _inner.ExecuteReader(behavior);

                // 没有 Executed 订阅者就不包读器 —— 少一层转发、少一次行计数。
                return _aop.NeedsReaderWrapper
                    ? (DbDataReader)new AopDataReader(reader, this, before)
                    : reader;
            }
            catch (Exception ex)
            {
                End(before, null, null, null, ex);
                throw;
            }
        }

        protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        {
            AopExecutingEventArgs before = Begin();
            try
            {
                DbDataReader reader = await _inner.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);
                return _aop.NeedsReaderWrapper
                    ? (DbDataReader)new AopDataReader(reader, this, before)
                    : reader;
            }
            catch (Exception ex)
            {
                End(before, null, null, null, ex);
                throw;
            }
        }

        /// <summary>
        /// <b>XML 读器专用执行口</b>：走方言的 <c>ExecuteXmlReader</c>（驱动专有成员），
        /// 不走 <c>DbCommand.ExecuteReader</c>，所以必须单独接一次 AOP。
        /// <para>
        /// 注意代价：<see cref="System.Xml.XmlReader"/> 的消费过程无法计数行数，
        /// 所以这里的耗时只算到「拿到流」，<see cref="AopExecutedEventArgs.RowsRead"/> 恒为 null。
        /// </para>
        /// </summary>
        internal System.Xml.XmlReader ExecuteXmlReader(Dialect.IXmlCommandDialect dialect)
        {
            AopExecutingEventArgs before = Begin();
            try
            {
                System.Xml.XmlReader reader = dialect.ExecuteXmlReader(_inner);
                End(before, null, null, null, null);
                return reader;
            }
            catch (Exception ex)
            {
                End(before, null, null, null, ex);
                throw;
            }
        }

        // ══════════════════════════════════════════════════════════════════
        //  前后事件
        // ══════════════════════════════════════════════════════════════════

        private AopExecutingEventArgs Begin()
        {
            // 墙钟与单调时钟在**同一刻**取：StartTime / EndTime / Elapsed 三者由此共用一个原点，
            // 保证 EndTime - StartTime 恒等于 Elapsed（不会因为中间取两次时间而对不上）。
            //
            // 取值点刻意放在 OnExecuting **之前** —— 处理器里要读 e.StartTime，
            // 若等处理器跑完再赋值，处理器看到的永远是 0001-01-01。
            // 代价：Elapsed 含处理器自身耗时（微秒级，且慢查询告警阈值远大于它）。
            DateTimeOffset startTime = DateTimeOffset.Now;
            long startTimestamp = Stopwatch.GetTimestamp();

            AopExecutingEventArgs args = new AopExecutingEventArgs(
                _kind, _inner.CommandText, _inner.CommandType, SnapshotParameters(), startTime, startTimestamp);

            // ★ 把"这条走了哪台"带进事件（D288）—— 分库排查时日志能直接对应。
            args.TargetName = _targetName;

            // ★ 挂上「属于哪一次操作、第几条」。
            //   批量 DML 会把 N 行拆成多条 SQL（250 行 → 3 条），命令级事件因此触发 3 次；
            //   但它们在语义上是**一次写入**（同一模板、只是参数不同）。处理器按 OperationId
            //   分组即可聚成一条审计记录，StatementIndex 就是「第几块」。
            //   只在操作作用域内才有值；db.Ado.* / 纯查询为 null / -1（见事件参数文档）。
            // ★ 取**本命令所属 Context 的** Aop 实例上的作用域（P37）：
            //   静态 AsyncLocal 会把别的 Context 的作用域也看见，于是并行写时串台。
            Aop.OperationScope scope = _aop.CurrentScope;
            if (scope != null)
            {
                // 序号在**进入执行时**分配一次，Executed 沿用它（见 AopExecutedEventArgs 构造）。
                args.AttachToOperation(scope.OperationId, scope.NextSequence());
            }

            if (_aop.HasExecuting)
            {
                // 处理器可以改 Sql。它抛异常时**不**发 Executed —— 执行根本没发生，
                // 补一条"已执行"只会让指标里多出一次不存在的调用。
                _aop.OnExecuting(args);

                if (!string.Equals(args.Sql, _inner.CommandText, StringComparison.Ordinal))
                {
                    _inner.CommandText = args.Sql;
                }
            }

            return args;
        }

        internal void End(AopExecutingEventArgs before, int? rowsAffected, int? rowsRead, object result, Exception exception)
        {
            if (before == null)
            {
                return;
            }

            // 只订阅了操作级（OperationExecuted）也要收集 —— 否则订阅者拿到的是一份空汇总。
            bool hasExecuted = _aop.HasExecuted;
            bool hasOperation = _aop.HasOperationSubscriber;
            if (!hasExecuted && !hasOperation)
            {
                return;
            }

            TimeSpan elapsed = Stopwatch.GetElapsedTime(before.StartTimestamp);
            AopExecutedEventArgs args = new AopExecutedEventArgs(before, elapsed, rowsAffected, rowsRead, result, exception);

            // 先发命令级（既有语义、顺序不变），再挂到操作级作用域。
            if (hasExecuted)
            {
                _aop.OnExecuted(args);
            }

            if (hasOperation)
            {
                _aop.AppendStatement(args);
            }
        }

        /// <summary>
        /// 拍一条参数快照（值 + DbType）。
        /// <para>
        /// <c>DBNull</c> 归一成 <c>null</c>：事件面向的是人（日志），不是驱动。
        /// </para>
        /// </summary>
        private List<AopParameterInfo> SnapshotParameters()
        {
            DbParameterCollection parameters = _inner.Parameters;
            if (parameters == null || parameters.Count == 0)
            {
                return new List<AopParameterInfo>(0);
            }

            List<AopParameterInfo> list = new List<AopParameterInfo>(parameters.Count);
            for (int i = 0; i < parameters.Count; i++)
            {
                DbParameter parameter = parameters[i];

                object value = parameter.Value;
                if (value == DBNull.Value)
                {
                    value = null;
                }

                list.Add(new AopParameterInfo(parameter.ParameterName, value, ReadDbType(parameter)));
            }

            return list;
        }

        /// <summary>
        /// 读 <c>DbType</c>：部分驱动在「值类型未声明」时会抛 <see cref="InvalidOperationException"/>。
        /// <para>
        /// 这里是诊断路径，不该因为"读不到类型"就让一次正常查询失败 ⇒ 返回 null（= 未声明）。
        /// </para>
        /// </summary>
        private static DbType? ReadDbType(DbParameter parameter)
        {
            try
            {
                return parameter.DbType;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private static object NormalizeScalar(object result)
        {
            return result == DBNull.Value ? null : result;
        }

        // ══════════════════════════════════════════════════════════════════
        //  属性 / 成员转发（除执行外的全部行为都走真实命令）
        // ══════════════════════════════════════════════════════════════════

        public override string CommandText
        {
            get { return _inner.CommandText; }
            set { _inner.CommandText = value; }
        }

        public override int CommandTimeout
        {
            get { return _inner.CommandTimeout; }
            set { _inner.CommandTimeout = value; }
        }

        public override CommandType CommandType
        {
            get { return _inner.CommandType; }
            set { _inner.CommandType = value; }
        }

        public override bool DesignTimeVisible
        {
            get { return _inner.DesignTimeVisible; }
            set { _inner.DesignTimeVisible = value; }
        }

        public override UpdateRowSource UpdatedRowSource
        {
            get { return _inner.UpdatedRowSource; }
            set { _inner.UpdatedRowSource = value; }
        }

        protected override DbConnection DbConnection
        {
            get { return _inner.Connection; }
            set { _inner.Connection = value; }
        }

        protected override DbParameterCollection DbParameterCollection
        {
            get { return _inner.Parameters; }
        }

        protected override DbTransaction DbTransaction
        {
            get { return _inner.Transaction; }
            set { _inner.Transaction = value; }
        }

        public override void Cancel()
        {
            _inner.Cancel();
        }

        public override void Prepare()
        {
            _inner.Prepare();
        }

        protected override DbParameter CreateDbParameter()
        {
            // 必须转给真实命令：参数类型是驱动专有的，
            // 自己 new 一个基类参数会让 AddRawParameter 绑不上（SQLite / Oracle 尤其敏感）。
            return _inner.CreateParameter();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
