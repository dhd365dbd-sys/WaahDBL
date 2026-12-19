using System;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Materialize;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// OUTPUT / RETURNING 的结果查询（主计划 §5.4）。
    /// <para>
    /// 持有已渲染的 DML + OUTPUT 子句，执行后物化返回行集。物化复用
    /// <see cref="ProjectionBuilder{TResult}"/> 的策略（标量 / DTO / 匿名类型）。
    /// </para>
    /// </summary>
    /// <typeparam name="TResult">投影结果类型。</typeparam>
    public sealed class OutputQuery<TResult>
    {
        private readonly WaahDBLContext _context;
        private readonly SqlNodeBase _dmlNode;
        private readonly IList<PropertyInfo> _resultProperties;
        private readonly ConstructorInfo _ctor;
        private readonly ParameterInfo[] _ctorParams;

        /// <summary>
        /// 本次 OUTPUT 所属的 DML 类别（AOP 事件用，V89 B3）。
        /// <para>
        /// <b>为什么不写死 <c>Insert</c></b>：UPDATE / DELETE 的 OUTPUT 也走本类，
        /// 写死会让审计事件里出现「UPDATE 语句被记成 Insert」—— 不影响结果，但审计日志
        /// 是排查写入来源的第一手材料，标签错了比缺字段更误导（比如按 kind 统计写放大）。
        /// </para>
        /// </summary>
        private readonly SqlStatementKind _statementKind;

        /// <summary>
        /// 路由覆盖（<c>UseMaster()</c> / <c>UseSlaver(名)</c>）—— <b>B32 / D315</b>。
        /// <para>
        /// 本类此前<b>整体不持有</b>这一位：四个出口（<c>ToList</c> / <c>ToScalar</c> /
        /// <c>Stream</c> / <c>StreamAsync</c>）建命令时都不传。
        /// </para>
        /// <para>
        /// ★ <b>为什么默认 null 是安全的</b>：本类承载的语句是 <c>INSERT/UPDATE/DELETE … OUTPUT</c>，
        /// 其 <c>SqlStatementKind</c> 不是 <c>Read</c> ⇒ <c>PlanDefault</c> 本来就把它们路由到主库
        /// （写必须主库，这是路由的既有语义）。所以这里补的是<b>一致性与扩展点</b>，
        /// 不是修一个会产生错数据的洞 —— 四个出口至少彼此一致。
        /// </para>
        /// </summary>
        private readonly RouteOverride _routeOverride;

        internal OutputQuery(
            WaahDBLContext context,
            SqlNodeBase dmlNode,
            IList<PropertyInfo> resultProperties)
            : this(context, dmlNode, resultProperties, null, null, null)
        {
        }

        internal OutputQuery(
            WaahDBLContext context,
            SqlNodeBase dmlNode,
            IList<PropertyInfo> resultProperties,
            ConstructorInfo ctor,
            ParameterInfo[] ctorParams,
            RouteOverride routeOverride = null)
        {
            _context = context;
            _dmlNode = dmlNode;
            _resultProperties = resultProperties;
            _ctor = ctor;
            _ctorParams = ctorParams;
            _routeOverride = routeOverride;
            _statementKind = DmlKindOf(dmlNode);

            // ★ <b>旧值（deleted 伪表）只有 SQL Server 能回读</b>（D265）。
            //   PG / SQLite 的 RETURNING 只有「写入后的行」，且渲染器会<b>忽略伪表名</b> ——
            //   于是 `Output((i, d) => new { Old = d.Qty, New = i.Qty })` 会被渲成
            //   `RETURNING "qty" AS "Old", "qty" AS "New"`：<b>两列都是新值</b>，
            //   Old 静默等于 New。这类「不报错、只给错值」必须构建期否决。
            EnsureDeletedPseudoSupported(dmlNode);
        }

        /// <summary>投影里用了 <c>deleted</c>（旧值）时，要求方言支持 <c>SupportsOutput</c>（D265）。</summary>
        /// <param name="node">DML 节点。</param>
        private void EnsureDeletedPseudoSupported(SqlNodeBase node)
        {
            if (_context.Dialect.Capabilities.SupportsOutput)
            {
                return;
            }

            // ★ DELETE 必须放行（D265）：它的 RETURNING 返回的<b>就是被删的那行</b>，
            //   在语义上正是「旧值」。不排除的话，`Delete().Output(x => new { x.Id })`
            //   会被误杀 —— 而它是完全合法的（SqliteDmlSmokeTests 里有真库用例）。
            if (node is DeleteNode)
            {
                return;
            }

            IList<OutputColumn> columns = OutputColumnsOf(node);
            if (columns == null)
            {
                return;
            }

            for (int i = 0; i < columns.Count; i++)
            {
                if (string.Equals(columns[i].PseudoTable, "deleted", StringComparison.OrdinalIgnoreCase))
                {
                    throw new NotSupportedException(
                        "方言 " + _context.Dialect.Name + " 只能回读写入后的行（RETURNING），"
                        + "拿不到旧值（deleted.*）。Output 投影里用到了旧值 —— "
                        + "请只投影新行（单参 lambda），或改用 SQL Server。",
                        "OUTPUT deleted",
                        _context.Dialect.Name,
                        null);
                }
            }
        }

        /// <summary>取 DML 节点的 OUTPUT 投影（四种节点各有一份，无共同基类成员）。</summary>
        /// <param name="node">DML 节点。</param>
        private static IList<OutputColumn> OutputColumnsOf(SqlNodeBase node)
        {
            InsertNode insert = node as InsertNode;
            if (insert != null)
            {
                return insert.Output;
            }

            UpdateNode update = node as UpdateNode;
            if (update != null)
            {
                return update.Output;
            }

            DeleteNode delete = node as DeleteNode;
            if (delete != null)
            {
                return delete.Output;
            }

            UpsertNode upsert = node as UpsertNode;
            if (upsert != null)
            {
                return upsert.Output;
            }

            return null;
        }

        /// <summary>由 DML 节点类型推出 AOP 语句类别。</summary>
        /// <param name="node">DML 节点（Caller 已保证非空）。</param>
        /// <returns>Insert / Update / Delete。</returns>
        private static SqlStatementKind DmlKindOf(SqlNodeBase node)
        {
            if (node is UpdateNode)
            {
                return SqlStatementKind.Update;
            }

            if (node is DeleteNode)
            {
                return SqlStatementKind.Delete;
            }

            // ★ UPSERT 也有 OUTPUT/RETURNING（D261）：不区分的话它会被记成 Insert，
            //   而审计日志里「哪条语句是 upsert」正是排查写入来源的第一手材料。
            if (node is UpsertNode)
            {
                return SqlStatementKind.Upsert;
            }

            return SqlStatementKind.Insert;
        }

        /// <summary>
        /// 渲染完整产物：单行 SQL 加参数清单（不执行）。
        /// <para>
        /// <b>P31 起这是渲染的唯一出口</b>：单行 SQL 与参数清单一次交齐，
        /// 不再有只交付文本的方法（只要文本写 <c>ToRendered().Sql</c>）。
        /// </para>
        /// </summary>
        /// <returns>SQL 文本与参数清单的二元组。</returns>
        public RenderedSql ToRendered()
        {
            return Render();
        }

        /// <summary>
        /// 执行并物化返回行集。
        /// <para>
        /// ⚠️ <b>每次调用都会<b>重新执行一次</b> DML</b>（<c>ToList</c> / <c>ToScalar</c> / <c>Stream</c> 各自独立执行）。
        /// 这不是「先渲染再复用」的对象：它持有一条<b>尚未执行的写入语句</b>。
        /// 对 INSERT 重复执行会插入多行，对 UPSERT 会重复走一遍冲突分支 ——
        /// 需要多次消费结果请先 <c>ToList()</c> 拿到内存里的列表再遍历。
        /// </para>
        /// <para>
        /// ⚠️ <b>读取阶段失败时，DML 已经执行完了</b>：语句先发给数据库并成功，
        /// 之后才逐行物化。若物化抛（类型不匹配、NULL 进非空值类型等），
        /// <b>数据已经改了、不会自动回滚</b>。要保证「要么全成要么全不成」，
        /// 请把这次调用放进自己的事务里。
        /// </para>
        /// </summary>
        public List<TResult> ToList()
        {
            RenderedSql rendered = Render();

            // ★ B51 / D327：<b>OUTPUT 也是写，必须挂操作级 AOP 作用域</b>。
            //   此前本类 4 个出口都不 BeginOperation ⇒ AopDbCommand 拿不到 scope
            //   ⇒ `OperationId` 恒 null、`StatementIndex` 恒 -1：
            //   同一条 INSERT，走 .Execute() 有完整审计，走 .Output(…).ToList() 静默断一截。
            using (_context.Aop.BeginOperation(_statementKind))
            using (DbCommand command = _context.CreateCommand(rendered, _statementKind, _routeOverride))
            using (DbDataReader reader = command.ExecuteReader())
            {
                List<TResult> list = new List<TResult>();
                while (reader.Read())
                {
                    list.Add(ReadOne(reader));
                }

                return list;
            }
        }

        /// <summary>
        /// 流式读取（D236）—— 语义见 <see cref="ITerminal{TResult}.Stream"/>。
        /// <para>
        /// 语句类别沿用本对象的 <c>_statementKind</c>（<c>INSERT</c> / <c>UPDATE</c> /
        /// <c>DELETE</c> 而不是 <c>SELECT</c>）：AOP 事件按真实类别上报，
        /// 否则一次带 <c>OUTPUT</c> 的写入会被报成查询（D241 之前的同类教训）。
        /// </para>
        /// <para>
        /// ⚠️ <b>这是延迟执行的：只有第一次 <c>MoveNext</c>（<c>foreach</c> / <c>ToList()</c>）
        /// 才会真正发出 DML</b>（底层是 <c>yield return</c> 迭代器）。
        /// 对查询来说这是特性（不枚举就不查），对<b>写入</b>来说是个陷阱 ——
        /// <c>var s = q.Stream();</c> 之后什么都不做，<b>库里的数据没有变</b>。
        /// 只想拿到结果时请用 <see cref="ToList"/>。
        /// </para>
        /// </summary>
        public IEnumerable<TResult> Stream()
        {
            RenderedSql rendered = Render();
            SqlStatementKind kind = _statementKind;

            // ★ B51 / D327：本方法是 yield 迭代器 ⇒ `using` 必须把 yield 包在**里面**，
            //   否则作用域在方法返回时就释放了（那时还没有任何语句发出）。
            using (_context.Aop.BeginOperation(kind))
            {
                foreach (TResult item in QueryStream.Read<TResult>(
                    _context,
                    rendered,
                    kind,
                    delegate(DbDataReader reader) { return ReadOne(reader); },
                    // ★ B32 / D315：与 ToList 一致的覆盖（此前本类整体不持有这一位）。
                    _routeOverride))
                {
                    yield return item;
                }
            }
        }

        /// <summary>
        /// 异步流式读取（D237）—— 语义见 <see cref="ITerminal{TResult}.StreamAsync"/>。
        /// 语句类别同样沿用 <c>_statementKind</c>（AOP 不应把写入报成查询）。
        /// </summary>
        public IAsyncEnumerable<TResult> StreamAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            RenderedSql rendered = Render();
            SqlStatementKind kind = _statementKind;

            // ★ B51 / D327：本项目是 C# 6（不支持 `async IAsyncEnumerable` 迭代器），
            //   所以操作作用域不能靠 `using` + `yield` 包 —— 用 <see cref="OperationScopedAsyncEnumerable{T}"/>
            //   在**枚举器**的生命周期上开/关（BeginOperation 在 GetAsyncEnumerator、Release 在 DisposeAsync）。
            return new OperationScopedAsyncEnumerable<TResult>(
                new AsyncQueryStream<TResult>(
                    _context,
                    rendered,
                    kind,
                    delegate(DbDataReader reader) { return ReadOne(reader); },
                    cancellationToken,
                    // ★ B32 / D315：异步同样要带。
                    _routeOverride),
                _context.Aop,
                kind);
        }

        /// <summary>
        /// 把 <b>操作级 AOP 作用域</b>绑到异步枚举器的生命周期上（B51 / D327）。
        /// <para>
        /// 同步版可以用 <c>using</c> 包 <c>yield</c>；C# 6 的异步流没有这个能力，
        /// 只能在 <see cref="GetAsyncEnumerator"/> 里开、在 <c>DisposeAsync</c> 里关。
        /// 语义等价：整个枚举期间作用域都活着，早退（<c>break</c>）也会经 <c>DisposeAsync</c> 释放。
        /// </para>
        /// </summary>
        private sealed class OperationScopedAsyncEnumerable<T> : IAsyncEnumerable<T>
        {
            private readonly IAsyncEnumerable<T> _inner;
            private readonly Aop _aop;
            private readonly SqlStatementKind _kind;

            internal OperationScopedAsyncEnumerable(IAsyncEnumerable<T> inner, Aop aop, SqlStatementKind kind)
            {
                _inner = inner;
                _aop = aop;
                _kind = kind;
            }

            public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken)
            {
                // 先取内层枚举器（可能抛），再开作用域 —— 作用域不承担「构造失败」的清理。
                IAsyncEnumerator<T> inner = _inner.GetAsyncEnumerator(cancellationToken);
                IDisposable scope = _aop.BeginOperation(_kind);

                // ★ <b><c>BeginOperation</c> 在已有作用域（嵌套）或没有订阅者时返回 <c>null</c></b>
                //   （D327 引入的 bug，D334 修）：此前直接 `new ScopedEnumerator(inner, null)`，
                //   于是 <c>DisposeAsync</c> 里 `_scope.Dispose()` 抛 <c>NullReferenceException</c> ——
                //   <b>无 AOP 订阅者时 Output.StreamAsync 一用就崩</b>。
                //   同步版没这个问题：`using (null)` 在 C# 里是安全的。
                //   这里直接返回内层枚举器：不包装 ⇒ 零额外分配，也不需要摘作用域。
                if (scope == null)
                {
                    return inner;
                }

                return new ScopedEnumerator(inner, scope);
            }

            private sealed class ScopedEnumerator : IAsyncEnumerator<T>
            {
                private readonly IAsyncEnumerator<T> _inner;
                private readonly IDisposable _scope;

                internal ScopedEnumerator(IAsyncEnumerator<T> inner, IDisposable scope)
                {
                    _inner = inner;
                    _scope = scope;
                }

                public T Current
                {
                    get { return _inner.Current; }
                }

                public ValueTask<bool> MoveNextAsync()
                {
                    return _inner.MoveNextAsync();
                }

                public async ValueTask DisposeAsync()
                {
                    try
                    {
                        await _inner.DisposeAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        // 与同步版同口径：先收读器，再摘作用域（否则汇总会在语句还没结束时发出）。
                        _scope.Dispose();
                    }
                }
            }
        }

        /// <summary>
        /// 执行并取单个标量值（单列投影，如自增 Id 回填）。
        /// <para>
        /// <b>要求恰好一行</b>：0 行按 NULL 语义处理（落到非空值类型会抛，见 P32 守卫），
        /// 多于一行直接抛 —— DML 的 OUTPUT 已经在数据库里真实发生过，
        /// 这里丢掉的每一行都是<b>已经改掉的数据</b>，不能静默。
        /// </para>
        /// <para>
        /// ★ <b>为什么不像查询链的 <c>ToScalar</c> 那样在 SQL 上加限行</b>：
        /// 那一条是 <c>SELECT</c>，加 <c>TOP (1)</c> 只改变读多少行；
        /// 这一条是 <c>UPDATE / DELETE / INSERT</c>，限行等于限<b>改多少行</b>
        /// （<c>UPDATE TOP (1) …</c> 只会改一行）—— 那是把「取一行的值」偷偷变成
        /// 「只影响一行」，属于本库明令禁止的语义偷换。
        /// 需要多行结果请用 <see cref="ToList"/>。
        /// </para>
        /// </summary>
        public TResult ToScalar()
        {
            RenderedSql rendered = Render();

            using (DbCommand command = _context.CreateCommand(rendered, _statementKind, _routeOverride))
            using (DbDataReader reader = command.ExecuteReader())
            {
                // 0 行：与 ExecuteScalar 的语义一致（返回 null ⇒ 走 NULL 守卫）。
                if (!reader.Read())
                {
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        DBNull.Value, typeof(TResult), "OutputQuery.ToScalar", _context.Dialect.Name);

                    return default(TResult);
                }

                object raw = reader.IsDBNull(0) ? (object)DBNull.Value : reader.GetValue(0);

                // ★ #141：多行不再「静默取首行」。此前用 ExecuteScalar()，命中多行时只回第一行，
                //   调用方完全看不出另外 N-1 行被丢了 —— 而那些行是已经写进库里的。
                if (reader.Read())
                {
                    throw new NotSupportedException(
                        "本次 " + _statementKind + " 的 OUTPUT 返回了多行，而 ToScalar() 只承诺一行的值。"
                        + "多出来的行不会消失 —— 它们对应的数据已经被这条 DML 改掉了，"
                        + "静默丢掉第一行以外的结果会让调用方误判影响了多少行。"
                        + "出路：① 需要全部结果请用 ToList()；"
                        + "② 只想取一行就用 Where 把影响范围收窄到唯一一行"
                        + "（自增/回填场景通常配合主键条件）。"
                        + "本库不会把 TOP (1) 加到 DML 上替你『限行』—— 那会连写入行数一起改掉。",
                        "多行 OUTPUT 标量",
                        _context.Dialect.Name,
                        null);
                }

                if (raw == null || raw == DBNull.Value)
                {
                    // ★ P32 守卫：原先这里直接 return default(TResult) —— 读到 NULL 却拿回 0m/0，
                    //   与 ProjectionBuilder.ToScalar / NativeSql.Scalar 是同一个缺陷（P27 漏了这一处）。
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        raw, typeof(TResult), "OutputQuery.ToScalar", _context.Dialect.Name);

                    return default(TResult);
                }

                return (TResult)EntityReader.CoerceScalar(raw, typeof(TResult));
            }
        }

        private TResult ReadOne(DbDataReader reader)
        {
            // ① 匿名类型（V32）：属性只读、只有带参构造 ⇒ 必须按构造参数序物化。
            //    这条必须在「标量」之前判 —— 匿名类型的 _resultProperties 也是 null，
            //    与标量撞同一个分支，靠 _ctor 区分。
            if (_ctor != null)
            {
                // ★ D306：匿名类型这条此前也是 `i < args.Length && i < reader.FieldCount` ——
                //   少列时剩下的构造参数是 null，Activator 会抛一个与成因无关的 ArgumentNull，
                //   或者（值类型）拿到 0。统一成显式拒绝，与集合运算的 ReadAnonymous 同口径。
                ResultShapeGuard.RequireEnoughColumns(
                    _ctorParams.Length, reader.FieldCount, "OUTPUT 查询（匿名类型）", _context.Dialect.Name);

                object[] args = new object[_ctorParams.Length];
                for (int i = 0; i < args.Length && i < reader.FieldCount; i++)
                {
                    if (reader.IsDBNull(i))
                    {
                        // ★ P26 守卫：NULL 装进非空值类型构造参数 ⇒ 抛（否则被拆箱成 default）。
                        //   OUTPUT 是 DML、无 JOIN，故不传 SelectNode（消息里也不会有「可空表别名」段）。
                        OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                            null,
                            i,
                            _ctorParams[i].Name,
                            _ctorParams[i].ParameterType,
                            _context.Dialect.Name);

                        args[i] = null;
                        continue;
                    }

                    args[i] = EntityReader.CoerceScalar(reader.GetValue(i), _ctorParams[i].ParameterType);
                }

                return (TResult)_ctor.Invoke(args);
            }

            // ② 标量：直接取第 0 列。
            if (_resultProperties == null || _resultProperties.Count == 0)
            {
                if (reader.IsDBNull(0))
                {
                    // ★ P32 守卫：与 <see cref="ToScalar"/> 同病灶 —— 原先直接 return default(TResult)。
                    //   OUTPUT/RETURNING 的列可能为 NULL（列可空、CAST 失败、deleted.* 形态），
                    //   落到非空值类型就是能进业务判断的假数据。
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        DBNull.Value, typeof(TResult), "OutputQuery 标量投影", _context.Dialect.Name);

                    return default(TResult);
                }

                object scalar = reader.GetValue(0);
                return (TResult)EntityReader.CoerceScalar(scalar, typeof(TResult));
            }

            // ③ DTO：逐属性 set。
            // ★ D306：少列不许静默留 default（与投影 / 集合运算同一条判据）。
            ResultShapeGuard.RequireEnoughColumns(
                _resultProperties.Count, reader.FieldCount, "OUTPUT 查询", _context.Dialect.Name);

            TResult result = Activator.CreateInstance<TResult>();
            for (int i = 0; i < _resultProperties.Count && i < reader.FieldCount; i++)
            {
                PropertyInfo property = _resultProperties[i];

                if (reader.IsDBNull(i))
                {
                    // ★ P26 守卫：NULL → 非空值类型属性 ⇒ 抛（否则保留 default）。
                    OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                        null,
                        i,
                        property.Name,
                        property.PropertyType,
                        _context.Dialect.Name);

                    continue;
                }

                object raw = reader.GetValue(i);
                property.SetValue(result, EntityReader.CoerceScalar(raw, property.PropertyType), null);
            }

            return result;
        }

        private RenderedSql Render()
        {
            // DML 带 CTE 时这次渲染是唯一的报警点（OUTPUT 不经过 builder 的 Render）。
            return StatementCompiler.Compile(
                _context, _dmlNode, null, "OUTPUT 渲染", StatementCompiler.GuardSet.CteOnly);
        }
    }

    /// <summary>
    /// OUTPUT 投影的解析辅助：把 <c>.Output(lambda)</c> 的 lambda 解析成投影列清单。
    /// </summary>
    internal static class OutputProjectionParser
    {
        /// <summary>
        /// 解析 Output 投影。单参 lambda（inserted 或 deleted）、双参 lambda（inserted, deleted）、
        /// 整行通配（i =&gt; i）。
        /// </summary>
        /// <param name="projection">
        /// 整个 lambda（不是 body）—— 必须拿到<b>形参列表</b>才能按<b>位置</b>判定伪表，
        /// 只传 body 就只剩「按形参名字猜」一条路（历史实现正是 `Name == "d"`，
        /// 于是 `Output(x =&gt; x.Id)` 在 DELETE 上被渲染成 `inserted.id`，SQL Server 直接报
        /// 「multi-part identifier could not be bound」）。
        /// </param>
        /// <param name="table">目标表元数据（用于属性名 → 列名）。</param>
        /// <param name="singleParamIsDeleted">单参 lambda 的伪表是否为 deleted（DELETE 场景）。</param>
        /// <returns>投影列清单 + 结果可写属性。</returns>
        internal static OutputParseResult Parse(
            LambdaExpression projection,
            TableInfo table,
            bool singleParamIsDeleted)
        {
            if (projection == null)
            {
                throw new ArgumentNullException("projection");
            }

            // ★ 形参名 → 伪表，按<b>位置</b>判定，不猜名字：
            //   单参：DELETE ⇒ deleted，其余（INSERT / UPDATE / UPSERT 单参）⇒ inserted；
            //   双参：第 1 个 = <b>inserted（新值）</b>、第 2 个 = <b>deleted（旧值）</b>。
            Dictionary<string, string> pseudoByParam = new Dictionary<string, string>();
            if (projection.Parameters.Count == 1)
            {
                pseudoByParam[projection.Parameters[0].Name] =
                    singleParamIsDeleted ? "deleted" : "inserted";
            }
            else if (projection.Parameters.Count == 2)
            {
                // 双参约定：第 1 个 = <b>inserted（新值）</b>、第 2 个 = <b>deleted（旧值）</b>。
                //   （我曾以为「用户直觉是 (旧, 新)」而把它改反 —— 现有用例写的是
                //    `Output<Snapshot>((n, o) => new { New = n.Status, Old = o.Status })`，
                //    即约定本来就是 (新, 旧)。改反会让所有双参投影静默拿错值。）
                pseudoByParam[projection.Parameters[0].Name] = "inserted";
                pseudoByParam[projection.Parameters[1].Name] = "deleted";
            }
            else
            {
                throw new NotSupportedException(
                    "Output 投影只支持单参（i =&gt; …）或双参（(i, d) =&gt; …）lambda。",
                    "OUTPUT",
                    null,
                    null);
            }

            Expression body = projection.Body;
            List<OutputColumn> columns = new List<OutputColumn>();
            IList<PropertyInfo> resultProperties = null;

            // 整行通配：i => i（或 d => d）。
            ParameterExpression wholeRow = body as ParameterExpression;
            if (wholeRow != null)
            {
                // OUTPUT inserted.* / deleted.*：展开目标表全部列。
                string pseudo = ResolvePseudo(pseudoByParam, wholeRow.Name);
                List<PropertyInfo> wholeRowProperties = new List<PropertyInfo>(table.Columns.Count);

                for (int i = 0; i < table.Columns.Count; i++)
                {
                    ColumnInfo column = table.Columns[i];
                    columns.Add(new OutputColumn(pseudo, column.ColumnName, column.ColumnName));

                    // ★ 属性必须与列<b>按同一个顺序</b>收集（D264）：物化是按位置映射的，
                    //   列来自 `table.Columns`、属性若来自类型反射，两者顺序不同就会错位
                    //   （与 D262 同一个坑）。这里直接取列的 `Property`。
                    wholeRowProperties.Add(column.Property);
                }

                // ★ 整行投影的 <b>ResultProperties 不能是 null</b>（D264）：
                //   null 在 ReadOne 里表示「标量投影（取第 0 列）」，于是 `Output(x => x)`
                //   会把第一列（如 lot_no 的 string）强转成整个实体类型 ⇒ InvalidCastException。
                //   这里按<b>表列顺序</b>给出属性，让物化走「逐属性 set」。
                //   约束：整行投影要求 TResult 与目标实体同型（否则属性对不上）。
                return new OutputParseResult(columns, wholeRowProperties, true);
            }

            // 匿名对象 / 具名投影：new { Old = d.X, New = i.Y } 或 new { i.Id }。
            MemberInitExpression memberInit = StripConvert(body) as MemberInitExpression;
            if (memberInit != null)
            {
                // ★ <b>必须按「绑定顺序」收集属性，不能用 CollectWritableProperties(type)</b>（D262）：
                //   后者返回该类型的<b>全部可写属性</b>（反射顺序），而列清单只有投影里的那几个。
                //   物化是按<b>位置</b>映射（第 i 列 → 第 i 个属性），两者长度/顺序不一致就会错位：
                //   `new T { LotNo = x.LotNo, Qty = x.Qty }` 在 `T` 有 (LotNo, Seq, Qty, Remark) 时，
                //   第 2 列（qty 的值）会被塞进 `Seq`，而 `Qty` 保持默认 0 —— <b>不报错、静默给错值</b>。
                //   这是 Insert / Update / Delete 的 DTO 投影共有的老 bug（UPSERT 的 Output 落地时才暴露）。
                List<PropertyInfo> byBinding = new List<PropertyInfo>(memberInit.Bindings.Count);

                for (int i = 0; i < memberInit.Bindings.Count; i++)
                {
                    MemberAssignment assignment = memberInit.Bindings[i] as MemberAssignment;
                    if (assignment == null)
                    {
                        throw new NotSupportedException(
                            "Output 投影只支持「属性 = 列」形态。",
                            "OUTPUT",
                            null,
                            null);
                    }

                    OutputColumn column = ParseSingleColumn(assignment.Expression, table, pseudoByParam);
                    // 别名 = 属性名（结果集列名）。
                    columns.Add(new OutputColumn(column.PseudoTable, column.ColumnName, assignment.Member.Name));

                    PropertyInfo property = assignment.Member as PropertyInfo;
                    if (property != null)
                    {
                        byBinding.Add(property);
                    }
                }

                // 绑定里出现非属性成员（字段赋值）时退回按类型收集 —— 那种写法物化本就不可靠，
                // 但至少不改变既有行为。
                resultProperties = byBinding.Count == memberInit.Bindings.Count
                    ? byBinding
                    : CollectWritableProperties(memberInit.Type);

                return new OutputParseResult(columns, resultProperties, false);
            }

            // ★ 匿名类型（V32 新增）：new { i.Id, i.Status } —— NewExpression 形态。
            //   与 MemberInit 的区别只在「有没有显式成员名」：
            //   new { i.Id } 编译成 NewExpression（成员名由编译器从表达式推），
            //   new { Id = i.Id } 编译成 MemberInitExpression。
            //   两者在 SQL 上完全一样（都是「列 + AS 别名」），只是别名来源不同。
            NewExpression newExpr = StripConvert(body) as NewExpression;
            if (newExpr != null)
            {
                if (newExpr.Members == null || newExpr.Members.Count != newExpr.Arguments.Count)
                {
                    throw new NotSupportedException(
                        "Output 的匿名类型投影必须写成 new { i.列, i.列 } 或 new { 别名 = i.列 }。"
                        + "不支持带构造参数调用的 new（如 new Foo(i.Id)）—— "
                        + "请改成匿名类型或具名 DTO 的属性赋值形态。",
                        "OUTPUT",
                        null,
                        null);
                }

                // 匿名类型的属性只读、且只有带参构造 ⇒ 物化必须走「按构造参数序」，
                // 不能走「Activator + 属性赋值」。此处把构造信息一并交出。
                resultProperties = null;
                ConstructorInfo ctor = ResolveConstructor(newExpr.Type, newExpr.Arguments.Count);
                ParameterInfo[] ctorParams = ctor.GetParameters();

                for (int i = 0; i < newExpr.Arguments.Count; i++)
                {
                    OutputColumn column = ParseSingleColumn(newExpr.Arguments[i], table, pseudoByParam);
                    // 别名 = 匿名类型属性名（与 MemberInit 形态取 Member.Name 等价）。
                    columns.Add(new OutputColumn(
                        column.PseudoTable,
                        column.ColumnName,
                        newExpr.Members[i].Name));
                }

                return new OutputParseResult(columns, null, false, ctor, ctorParams);
            }

            // 单列投影：i => i.Id。
            OutputColumn single = ParseSingleColumn(body, table, pseudoByParam);
            columns.Add(single);
            return new OutputParseResult(columns, null, false);
        }

        /// <summary>
        /// 找出「参数个数 = 投影列数」的公开构造函数（匿名类型恒有且仅有一个）。
        /// <para>
        /// 找不到即抛 —— 匿名类型的构造参数个数<b>必然</b>等于属性个数（= 列数），
        /// 找不到说明类型不是编译器生成的匿名类型，或者用户手写的 DTO 缺构造。
        /// </para>
        /// </summary>
        private static ConstructorInfo ResolveConstructor(Type type, int arity)
        {
            ConstructorInfo[] ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < ctors.Length; i++)
            {
                if (ctors[i].GetParameters().Length == arity)
                {
                    return ctors[i];
                }
            }

            throw new NotSupportedException(
                "Output 投影结果类型 " + type.Name + " 没有「" + arity + " 个参数」的公开构造函数，"
                + "无法按列序物化。匿名类型请用 new { i.列, i.列 }；"
                + "具名类型请把参数个数改成与投影列数一致，或改用可写属性形态"
                + "（new Foo { A = i.A, B = i.B }）。",
                "OUTPUT",
                null,
                null);
        }

        /// <summary>
        /// 解析单列：i.Id → (inserted, id)。参数名决定伪表。
        /// </summary>
        private static OutputColumn ParseSingleColumn(
            Expression expression, TableInfo table, Dictionary<string, string> pseudoByParam)
        {
            MemberExpression member = StripConvert(expression) as MemberExpression;
            if (member == null || !(member.Expression is ParameterExpression))
            {
                throw new NotSupportedException(
                    "Output 投影里只支持伪表列引用（i.Col / d.Col）。",
                    "OUTPUT",
                    null,
                    null);
            }

            string pseudo = ResolvePseudo(pseudoByParam, ((ParameterExpression)member.Expression).Name);
            ColumnInfo column = table.FindColumn(member.Member.Name);
            if (column == null)
            {
                throw new NotSupportedException(
                    "实体 " + table.EntityType.Name + " 上不存在属性 " + member.Member.Name + "。",
                    "OUTPUT",
                    null,
                    null);
            }

            return new OutputColumn(pseudo, column.ColumnName, null);
        }

        /// <summary>
        /// 形参名 → 伪表（inserted / deleted）。按<b>位置</b>建的映射，查不到即抛 ——
        /// 不再像历史实现那样「名字不是 d 就当 inserted」（那会把 DELETE 的新值投影渲染成
        /// <c>inserted.col</c>，SQL Server 直接报 multi-part identifier 无法绑定）。
        /// </summary>
        private static string ResolvePseudo(Dictionary<string, string> pseudoByParam, string parameterName)
        {
            string pseudo;
            if (pseudoByParam.TryGetValue(parameterName, out pseudo))
            {
                return pseudo;
            }

            throw new NotSupportedException(
                "Output 投影引用了未知的形参 " + parameterName + "。",
                "OUTPUT",
                null,
                null);
        }

        private static Expression StripConvert(Expression node)
        {
            while (node.NodeType == ExpressionType.Convert || node.NodeType == ExpressionType.ConvertChecked)
            {
                node = ((UnaryExpression)node).Operand;
            }

            return node;
        }

        private static IList<PropertyInfo> CollectWritableProperties(Type type)
        {
            if (type.IsPrimitive || type.IsEnum || type == typeof(string)
                || type == typeof(decimal) || type == typeof(DateTime)
                || type == typeof(Guid) || type == typeof(byte[]))
            {
                return null;
            }

            PropertyInfo[] all = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            Array.Sort(all, delegate(PropertyInfo a, PropertyInfo b)
            {
                return a.MetadataToken.CompareTo(b.MetadataToken);
            });

            List<PropertyInfo> writable = new List<PropertyInfo>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].CanWrite && all[i].GetSetMethod() != null)
                {
                    writable.Add(all[i]);
                }
            }

            return writable;
        }
    }

    /// <summary>
    /// OUTPUT 投影解析结果。
    /// </summary>
    internal sealed class OutputParseResult
    {
        internal IList<OutputColumn> Columns { get; private set; }

        internal IList<PropertyInfo> ResultProperties { get; private set; }

        internal bool IsWholeRow { get; private set; }

        /// <summary>
        /// 匿名类型的构造函数（V32）。非 null 时 <see cref="OutputQuery{TResult}.ReadOne"/>
        /// 走「按构造参数序物化」而不是「Activator + 属性赋值」——
        /// 匿名类型属性只读、且只有带参构造，后者必然失败。
        /// </summary>
        internal ConstructorInfo Constructor { get; private set; }

        /// <summary><see cref="Constructor"/> 的参数表（与投影列一一对应）。</summary>
        internal ParameterInfo[] ConstructorParameters { get; private set; }

        internal OutputParseResult(IList<OutputColumn> columns, IList<PropertyInfo> resultProperties, bool isWholeRow)
            : this(columns, resultProperties, isWholeRow, null, null)
        {
        }

        internal OutputParseResult(
            IList<OutputColumn> columns,
            IList<PropertyInfo> resultProperties,
            bool isWholeRow,
            ConstructorInfo constructor,
            ParameterInfo[] constructorParameters)
        {
            Columns = columns;
            ResultProperties = resultProperties;
            IsWholeRow = isWholeRow;
            Constructor = constructor;
            ConstructorParameters = constructorParameters;
        }
    }
}
