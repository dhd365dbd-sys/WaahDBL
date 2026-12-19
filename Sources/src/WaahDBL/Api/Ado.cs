using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using WaahDBL.Dialect;

namespace WaahDBL
{
    /// <summary>
    /// <b>原生数据库访问门面</b>（主计划 §5.6）：表达式树覆盖不到的「最后 20%」从这里出去。
    /// <para>
    /// 入口形式：<c>db.Ado.SqlQuery&lt;T&gt;(…)</c>。为什么挂在 <see cref="WaahDBLContext"/> 实例上、
    /// 而不做成静态 helper（<c>AdoHelper.Execute(conn, sql)</c>）—— 静态类拿不到当前连接，
    /// <b>无法参与 <c>db.BeginTransaction()</c></b>：事务里混用会<b>静默跑到事务外</b>提交，
    /// 是最危险的一类 bug。本类只持有 Context 引用，命令一律经
    /// <c>WaahDBLContext.CreateCommand</c> 创建，因此<b>天然共用同一连接与事务</b>。
    /// </para>
    /// <para>
    /// <b>两族方法，按参数写法分工</b>（做的是同一件事，只是参数容器不同）：
    /// <list type="table">
    /// <listheader><term>族</term><description>参数写法 / 适用场景</description></listheader>
    /// <item><term><c>SqlQuery</c> / <c>ExecuteSql</c> / <c>SqlScalar</c> / <c>Proc</c></term>
    /// <description>匿名对象 <c>new { p = "%A%" }</c>，也接受 <c>Dictionary&lt;string, object&gt;</c>。
    /// 日常首选：短，且列名与参数名一眼对得上。</description></item>
    /// <item><term><c>ExecuteNonQuery</c> / <c>ExecuteScalar</c> / <c>ExecuteReader</c> /
    /// <c>ExecuteDataTable</c> / <c>ExecuteDataset</c> / <c>ExecuteXmlReader</c> /
    /// <c>FillDataset</c> / <c>UpdateDataset</c> / <c>CreateCommand</c></term>
    /// <description>显式 <see cref="ParameterSpec"/>（可指定 <c>DbType</c> / <c>Size</c> / <c>Precision</c> / <c>Scale</c>
    /// / <b>参数方向</b>），并可指定 <see cref="CommandType"/>（含 <c>StoredProcedure</c>）。沿用 Microsoft Data Access
    /// Application Block（SqlHelper）的方法名与形状，便于从老代码迁移。
    /// <para>
    /// <b>OUT / INOUT</b>：用 <c>ParameterSpec.Output(...)</c> / <c>InputOutput(...)</c> 声明，执行结束后
    /// 值<b>回写</b>到该规格的 <see cref="ParameterSpec.Value"/>（查询类等读器关闭）。
    /// </para></description></item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>SQL 文本明确不承诺跨方言</b>：SQL Server 的 <c>TOP 10</c> 拿到 PG 上就是错的。
    /// 框架只负责三件事：占位符翻译（统一写 <c>@name</c>，Oracle 自动翻 <c>:name</c>，<b>参数名一起翻</b>）、
    /// 参数绑定、结果映射。
    /// </para>
    /// <para>
    /// ⚠️ <b>单连接提醒</b>：一个 <see cref="WaahDBLContext"/> 只有一条连接。
    /// <see cref="ExecuteReader(CommandType, string, ParameterSpec[])"/> / <see cref="ExecuteXmlReader(CommandType, string, ParameterSpec[])"/> 返回的读器<b>在关闭前占着这条连接</b>，
    /// 此时在同一 Context 上再发命令会被驱动拒绝（如 SQL Server 的
    /// “There is already an open DataReader associated with this Connection”）。
    /// 所以：<b>必须 <c>using</c>，读完立刻释放</b>；需要边读边发命令请另开一个 Context。
    /// </para>
    /// <para>
    /// <b>读写分离下裸 SQL 默认走写主</b>（P42）：<c>db.Ado.*</c> 的语句类别是 <c>Unknown</c>，
    /// 而路由<b>不</b>按首关键字推断"这条是不是读"（<c>WITH … DELETE</c>、<c>SELECT … INTO</c>、
    /// <c>SELECT nextval(...)</c> 都长得像读）。要读副本请显式声明意图：
    /// <code>
    /// db.UseSlaver().Ado.ExecuteReader("SELECT * FROM big_table");   // → 副本（覆盖随门面走）
    /// db.UseMaster().Ado.ExecuteScalar("SELECT count(*) FROM t");    // → 写主（写后立即读）
    /// </code>
    /// 查询链（<c>db.From&lt;T&gt;()</c>）不受此限：它的类别由构建期显式给出。
    /// </para>
    /// </summary>
    public sealed class Ado
    {
        private readonly WaahDBLContext _context;

        /// <summary>
        /// 本门面的<b>路由覆盖</b>（D288）—— 只有 <c>db.UseMaster().Ado</c> 这条入口会给值。
        /// <para>
        /// <b>为什么挂在实例上而不是 Context 的"待消费"槽位</b>：槽位版（<c>PendingRouteOverride</c>）
        /// 的语义是"下一个命令读走即清空"，而 <c>db.UseMaster().Ado</c> 只取门面、还没发任何命令 ——
        /// 中间任何一条无关的 <c>db.Ado.xxx</c> 都会把它吃掉，于是"这次用主库"的意图
        /// 落到了<b>别人的语句</b>上，而真正想要主库的那条反而走了副本/主库默认值。
        /// 门面自己带着覆盖就没有这个窗口：谁建的 Ado，谁的意图就该由它自己的命令兑现，
        /// 用完随门面丢弃（<c>WaahDBLRoute</c> 本来就是"用完即弃"）。
        /// </para>
        /// </summary>
        private readonly RouteOverride _routeOverride;

        internal Ado(WaahDBLContext context)
            : this(context, null)
        {
        }

        internal Ado(WaahDBLContext context, RouteOverride routeOverride)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            _context = context;
            _routeOverride = routeOverride;
        }

        // ══════════════════════════════════════════════════════════════════════
        //  一族：匿名对象参数（原 WaahDBLContext 上的同名方法，整族迁到这里）
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// 原生 SQL 查询 → 实体列表（反射映射：列名 = 属性名，忽略大小写）。
        /// <para>
        /// SQL 文本不承诺跨方言；占位符统一 <c>@name</c>（Oracle 自动翻 <c>:name</c>）。
        /// </para>
        /// <para>
        /// <b>列与可写属性必须双向覆盖</b>（D196）：多列（结果集有、实体没有）抛；
        /// <b>少列也抛</b>（实体有、结果集没给）—— 少列会让属性静默保持 <c>default</c>，
        /// 那正是本库禁止的静默降级。只取部分列时用下面的 <c>mapper</c> 重载，
        /// 或把不参与映射的属性标 <c>[Column(IsIgnore = true)]</c>。
        /// </para>
        /// </summary>
        /// <typeparam name="T">结果<b>实体</b>类型 —— 按列名反射映射到可写属性，<b>不是标量</b>：取单个值请用 <see cref="SqlScalar{T}(string, object)"/>；只关心其中几列请传 <c>SqlMappingMode.Partial</c>；列名对不上会抛 <see cref="TypeMappingException"/>（D196，不静默忽略）。</typeparam>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数（匿名对象 / Dictionary / 具名对象），可为 null。</param>
        /// <returns>实体列表。</returns>
        public List<T> SqlQuery<T>(string sql, object parameters = null)
        {
            _context.ThrowIfDisposed();
            return Execution.NativeSql.Query<T>(_context, sql, parameters, null, CommandType.Text, routeOverride: _routeOverride);
        }

        /// <summary>
        /// 原生 SQL 查询 → 实体列表（<b>指定覆盖策略</b>，D199）。
        /// <para>
        /// <see cref="SqlMappingMode.Strict"/> 与无 mode 的重载一致（默认）；
        /// <see cref="SqlMappingMode.Partial"/> 用于「类上有些属性不在本次 SELECT 里」的部分映射：
        /// 只填对得上的列，缺列留 <c>default</c>、多列忽略 —— 这是<b>显式表态</b>，不是默认行为。
        /// </para>
        /// </summary>
        /// <typeparam name="T">结果<b>实体</b>类型 —— 按列名反射映射到可写属性，<b>不是标量</b>：取单个值请用 <see cref="SqlScalar{T}(string, object)"/>；只关心其中几列请传 <c>SqlMappingMode.Partial</c>；列名对不上会抛 <see cref="TypeMappingException"/>（D196，不静默忽略）。</typeparam>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数，可为 null。</param>
        /// <param name="mode">覆盖策略。</param>
        /// <returns>实体列表。</returns>
        public List<T> SqlQuery<T>(string sql, object parameters, SqlMappingMode mode)
        {
            _context.ThrowIfDisposed();
            return Execution.NativeSql.Query<T>(_context, sql, parameters, null, CommandType.Text, mode, _routeOverride);
        }

        /// <summary>
        /// 原生 SQL 查询 → 手动映射（列名对不上 / 需自定义转换时用）。
        /// </summary>
        /// <typeparam name="T">结果类型。</typeparam>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数。</param>
        /// <param name="mapper">行映射委托（<c>r =&gt; new { … }</c>）。</param>
        /// <returns>结果列表。</returns>
        public List<T> SqlQuery<T>(string sql, object parameters, Func<DbDataReader, T> mapper)
        {
            _context.ThrowIfDisposed();
            if (mapper == null)
            {
                throw new ArgumentNullException("mapper");
            }

            return Execution.NativeSql.Query<T>(_context, sql, parameters, mapper, CommandType.Text, routeOverride: _routeOverride);
        }

        /// <summary>异步原生 SQL 查询 → 实体列表（反射映射）。</summary>
        /// <typeparam name="T">结果<b>实体</b>类型 —— 按列名反射映射到可写属性，<b>不是标量</b>：取单个值请用 <see cref="SqlScalar{T}(string, object)"/>；只关心其中几列请传 <c>SqlMappingMode.Partial</c>；列名对不上会抛 <see cref="TypeMappingException"/>（D196，不静默忽略）。</typeparam>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>结果列表。</returns>
        public Task<List<T>> SqlQueryAsync<T>(string sql, object parameters = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            _context.ThrowIfDisposed();
            return Execution.NativeSql.QueryAsync<T>(_context, sql, parameters, null, CommandType.Text, cancellationToken, routeOverride: _routeOverride);
        }

        /// <summary>异步原生 SQL 查询（<b>指定覆盖策略</b>，D199）。</summary>
        /// <typeparam name="T">结果<b>实体</b>类型 —— 按列名反射映射到可写属性，<b>不是标量</b>：取单个值请用 <see cref="SqlScalar{T}(string, object)"/>；只关心其中几列请传 <c>SqlMappingMode.Partial</c>；列名对不上会抛 <see cref="TypeMappingException"/>（D196，不静默忽略）。</typeparam>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数，可为 null。</param>
        /// <param name="mode">覆盖策略。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>实体列表。</returns>
        public Task<List<T>> SqlQueryAsync<T>(
            string sql, object parameters, SqlMappingMode mode,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            _context.ThrowIfDisposed();
            return Execution.NativeSql.QueryAsync<T>(
                _context, sql, parameters, null, CommandType.Text, cancellationToken, mode, _routeOverride);
        }

        /// <summary>原生 SQL 非查询 → 影响行数。</summary>
        /// <remarks>
        /// ★ <b>这里不做 <c>UseSlaver()</c> 拦截</b>（B47 / D325）：<c>ExecuteSql</c> 的语义是
        /// 「执行任意 SQL」，它既可能跑 <c>SELECT</c>（读副本的合法用法，已有用例
        /// <c>slaver.ExecuteSql("SELECT 1")</c> 钉住），也可能跑 <c>UPDATE</c>。
        /// 按首关键字猜读写违反 P-05（猜成「读」就是<b>写落副本</b>，属于「写错数据」而不是「丢性能」）。
        /// ⇒ 用 <c>ExecuteSql</c> 写数据请显式 <c>UseMaster()</c>；明确要写请用
        /// <see cref="ExecuteNonQuery(CommandType, string, ParameterSpec[])"/>（那条有守卫）。
        /// </remarks>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数，可为 null。</param>
        /// <returns>影响行数。</returns>
        public int ExecuteSql(string sql, object parameters = null)
        {
            _context.ThrowIfDisposed();
            return Execution.NativeSql.Execute(_context, sql, parameters, CommandType.Text, _routeOverride);
        }

        /// <summary>异步原生 SQL 非查询 → 影响行数。</summary>
        /// <remarks>★ SQLite 上会同步阻塞调用线程 —— 其驱动把 <c>*Async</c> 实现成「同步执行 + 已完成 Task」。详见 <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。</remarks>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>影响行数。</returns>
        public Task<int> ExecuteSqlAsync(string sql, object parameters = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            _context.ThrowIfDisposed();
            return Execution.NativeSql.ExecuteAsync(_context, sql, parameters, CommandType.Text, cancellationToken, _routeOverride);
        }

        /// <summary>
        /// <b>明确的写出口不得带 <c>UseSlaver()</c> 覆盖</b>（B47 / D325）。
        /// <para>
        /// <b>缺陷</b>：<c>PlanConnection</c> 的 ③ 级（显式覆盖）<b>优先于</b> ④ 级（语句类别），
        /// 而 <c>PlanOverride</c> 对「副本」一律返回<b>只读</b>连接 —— 它<b>不看 kind</b>。
        /// 于是写会落到副本：真物理副本报「只读事务」；<b>可写副本 / 读写分离代理上
        /// 静默写进另一个库</b> —— 主从分叉，且读不到自己刚写的数据。
        /// </para>
        /// <para>
        /// <b>作用范围有意很小</b>：只挂在 <c>ExecuteNonQuery</c>（语义<b>就是</b>写）。
        /// <c>ExecuteSql</c> 与 <c>Proc</c> <b>不拦</b> —— 它们无法从形态判定读写，
        /// 按文本猜会误伤「读副本」这条正确用法（实测：拦上之后既有用例直接红）。
        /// 这两条路径的约束写进了各自的文档。
        /// </para>
        /// </summary>
        private void RequireNotSlaverForWrite()
        {
            if (_routeOverride != null && _routeOverride.Mode == RouteOverride.OverrideMode.Slaver)
            {
                throw new InvalidOperationException(
                    "db.UseSlaver() 不能用于 ExecuteNonQuery（它明确是写）。"
                    + "路由覆盖的优先级高于语句类别，写会被发到副本："
                    + "真物理副本直接报「只读事务」，而可写副本 / 读写分离代理会把写静默落到另一个库 —— "
                    + "主从分叉，且本库读不到自己刚写的数据。"
                    + "写请用 db.UseMaster()（或不写覆盖，写入侧 builder 默认走主库）；"
                    + "要读副本请用 SqlQuery / SqlScalar / ExecuteReader / ExecuteScalar。"
                    + "（D325：本守卫只拦「明确是写」的出口，读出口不受影响。）");
            }
        }

        /// <summary>原生 SQL 标量查询。</summary>
        /// <typeparam name="T">标量类型（可空类型用于允许 NULL）。</typeparam>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数，可为 null。</param>
        /// <returns>标量值。</returns>
        public T SqlScalar<T>(string sql, object parameters = null)
        {
            _context.ThrowIfDisposed();
            return Execution.NativeSql.Scalar<T>(_context, sql, parameters, CommandType.Text, _routeOverride);
        }

        /// <summary>异步原生 SQL 标量查询。</summary>
        /// <typeparam name="T">标量类型。</typeparam>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>标量值。</returns>
        public Task<T> SqlScalarAsync<T>(string sql, object parameters = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            _context.ThrowIfDisposed();
            return Execution.NativeSql.ScalarAsync<T>(_context, sql, parameters, CommandType.Text, cancellationToken, _routeOverride);
        }

        /// <summary>
        /// 打开存储过程调用链（主计划 §5.6）。
        /// <para>
        /// 走 provider 的 <c>CommandType.StoredProcedure</c>——5 库的 <c>EXEC</c> / <c>CALL</c> /
        /// 匿名 PL/SQL 块差异由 ADO.NET provider 各自消化，框架只做「参数集合 + 结果集读取」薄封装。
        /// <para>
        /// <b>两条路都行</b>：这条链适合「过程调用 + 顺手取结果集」（<c>.Out&lt;T&gt;()</c> /
        /// <c>.ExecuteWithOutput&lt;T&gt;()</c>）；<c>db.Ado.ExecuteNonQuery(StoredProcedure, …)</c>
        /// + <see cref="ParameterSpec.Output"/> 适合「和普通命令长一个样」的写法。
        /// </para>
        /// </para>
        /// </summary>
        /// <param name="name">存储过程名（可带 schema）。</param>
        /// <returns>调用链构建器。</returns>
        public ProcBuilder Proc(string name)
        {
            _context.ThrowIfDisposed();
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentNullException("name");
            }

            // ★ 把本门面的路由覆盖一起带下去（P44）：`db.UseSlaver().Ado.Proc(...)` 以前会
            //   悄悄落回默认路由（打主库）—— 因为这个构造点漏了它，而 Ado 其余入口都带了。
            return new ProcBuilder(_context, name, _routeOverride);
        }

        // ══════════════════════════════════════════════════════════════════════
        //  二族：Microsoft SqlHelper 风格（显式 ParameterSpec + CommandType）
        //
        //  为什么带 CommandType：SqlHelper 的九个方法一律以 (CommandType, string, params) 为骨架，
        //  存储过程（CommandType.StoredProcedure）与文本 SQL 因此共用同一套入口。
        //  每个方法另有「省略 CommandType」的重载（等价 CommandType.Text）——
        //  95% 的调用是文本 SQL，不该为此多写一个参数。
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// 执行非查询，返回影响行数（SqlHelper：<c>ExecuteNonQuery</c>）。
        /// <para>
        /// 与 <see cref="ExecuteSql"/> 做同一件事，区别只在参数容器：
        /// 这里用 <see cref="ParameterSpec"/>（可指定 <c>DbType</c> / <c>Size</c> 等），
        /// 那边用匿名对象。参数为 NULL 的列<b>必须</b>在这里显式给 <c>DbType</c>，
        /// 否则 ADO.NET 只能按 <c>DBNull</c> 推断（多数驱动会退化成 <c>nvarchar</c>）。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型（Text / StoredProcedure / TableDirect）。</param>
        /// <param name="commandText">命令文本或存储过程名。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>影响行数。</returns>
        public int ExecuteNonQuery(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteNonQueryCore(commandType, commandText, null, parameters);
        }

        /// <summary>
        /// 执行非查询，<b>本次调用单独指定命令超时</b>（秒，0 = 不限）。
        /// <para>
        /// 为什么要 per-call：<c>WaahDBLOptions.CommandTimeout</c> 是<b>整条连接</b>的默认值，
        /// 而「同样的连接上，这条报表要 5 分钟、那条按主键点查要 2 秒」是常态 ——
        /// 只有全局超时的时候，用户只能把全局调大（点查跟着变钝）或给个别语句改用 <c>CreateCommand</c> 手搓。
        /// </para>
        /// <para>
        /// ⚠️ 与驱动行为有关的实测差异：<b>SQL Server</b> 超时会抛 <c>SqlException</c>（可断言）；
        /// <b>MySQL</b> 的 <c>CommandTimeout</c> 只中断、不抛异常（要判断得自己计时）；
        /// <b>Oracle / PG / SQLite</b> 按各自的驱动语义走。文本层看不出这些差异，真库用例按方言断言。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本或存储过程名。</param>
        /// <param name="commandTimeout">本次命令的超时秒数（0 = 不限）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>影响行数。</returns>
        public int ExecuteNonQuery(CommandType commandType, string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteNonQueryCore(commandType, commandText, commandTimeout, parameters);
        }

        /// <summary>执行非查询并指定超时（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数（0 = 不限）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>影响行数。</returns>
        public int ExecuteNonQuery(string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteNonQueryCore(CommandType.Text, commandText, commandTimeout, parameters);
        }

        /// <summary>
        /// <see cref="ExecuteNonQuery(CommandType, string, ParameterSpec[])"/> 的实现核心。
        /// <para>
        /// <c>commandTimeout</c> 为 <c>null</c> ⇒ 用 <c>WaahDBLOptions.CommandTimeout</c>（由 CreateCommand 落下）；
        /// 非 <c>null</c> ⇒ 覆盖它。用一个私有核心而不是复制三份，避免「以后改一处忘两处」。
        /// </para>
        /// </summary>
        private int ExecuteNonQueryCore(CommandType commandType, string commandText, int? commandTimeout, ParameterSpec[] parameters)
        {
            // ★ B47 / D325：非查询 = 明确写，不许带 Slaver 覆盖（否则写落副本）。
            RequireNotSlaverForWrite();

            using (DbCommand command = CreateCommand(commandType, commandText, parameters))
            {
                ApplyCommandTimeout(command, commandTimeout);

                int affected = command.ExecuteNonQuery();

                // 非查询类：驱动在返回时已回填 OUT/INOUT，直接拷。
                Execution.OutputParameterReader.WriteBack(parameters, command);
                return affected;
            }
        }

        /// <summary>执行非查询（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>影响行数。</returns>
        public int ExecuteNonQuery(string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteNonQuery(CommandType.Text, commandText, parameters);
        }

        /// <summary>
        /// 执行并取首行首列（SqlHelper：<c>ExecuteScalar</c>），返回 <c>object</c>，
        /// <b>NULL 归一成 <c>null</c></b>。
        /// <para>
        /// 与 <see cref="SqlScalar{T}"/> 的区别：那个是泛型 + 强类型转换 + NULL 守卫；
        /// 这个是<b>不转换、不守卫</b>——把「没有行」和「首列是 NULL」<b>都</b>折成 <c>null</c>，
        /// 适合「先拿到值再自己判断」的场景。需要强类型请优先用 <see cref="SqlScalar{T}"/>。
        /// </para>
        /// <para>
        /// ⚠️ <b>与 <see cref="DbCommand.ExecuteScalar"/> 的语义不同</b>：驱动在「首列是 NULL」时给的是
        /// <see cref="DBNull"/>，本方法把它折成 <c>null</c>；「没有行」驱动也给 <c>null</c>。
        /// 于是<b>两种不同的情况在这里看起来一样</b> —— 写 <c>if (value == DBNull.Value)</c> 的人会
        /// 静默走进 else 分支（下一步通常就是 NRE 或 <c>InvalidCastException</c>）。
        /// 需要区分时用 <see cref="ExecuteScalarRaw(CommandType, string, ParameterSpec[])"/>。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>首行首列；无结果集或值为 NULL 时返回 <c>null</c>。</returns>
        public object ExecuteScalar(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteScalarCore(commandType, commandText, null, parameters);
        }

        /// <summary>执行并取首行首列，<b>本次调用单独指定命令超时</b>（秒，0 = 不限）。</summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>首行首列；NULL 或空结果时返回 <c>null</c>。</returns>
        public object ExecuteScalar(CommandType commandType, string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteScalarCore(commandType, commandText, commandTimeout, parameters);
        }

        /// <summary>执行并取首行首列并指定超时（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>首行首列；NULL 或空结果时返回 <c>null</c>。</returns>
        public object ExecuteScalar(string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteScalarCore(CommandType.Text, commandText, commandTimeout, parameters);
        }

        /// <summary>
        /// 执行并取首行首列，<b>强类型</b>返回（SqlHelper 的 <c>ExecuteScalar&lt;T&gt;</c>）。
        /// <para>
        /// 与返回 <c>object</c> 的 <see cref="ExecuteScalar(CommandType, string, ParameterSpec[])"/> 分工：
        /// 那个是「不转换、把 NULL 折成 <c>null</c>」，适合自己判断；
        /// 这个是「按 <typeparamref name="T"/> 转换 + NULL 守卫」，适合直接拿值。
        /// </para>
        /// <para>
        /// <b>NULL 的两种去路</b>（与 <c>db.Ado.SqlScalar&lt;T&gt;</c> 完全一致，同一个守卫）：
        /// <list type="bullet">
        /// <item><typeparamref name="T"/> 是引用类型或 <c>Nullable&lt;T&gt;</c> ⇒ 返回 <c>default</c>（即 null）；</item>
        /// <item><typeparamref name="T"/> 是<b>非空值类型</b> ⇒ <b>抛</b>（<c>Feature = "标量空值"</c>），
        /// 因为「把 NULL 装进 int」只能靠猜一个 0 出来 —— 那正是静默错值。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>转换后的标量值。</returns>
        public T ExecuteScalar<T>(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteScalarCore<T>(commandType, commandText, null, parameters);
        }

        /// <summary>强类型标量并指定超时。</summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>转换后的标量值。</returns>
        public T ExecuteScalar<T>(CommandType commandType, string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteScalarCore<T>(commandType, commandText, commandTimeout, parameters);
        }

        /// <summary>强类型标量（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>转换后的标量值。</returns>
        public T ExecuteScalar<T>(string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteScalarCore<T>(CommandType.Text, commandText, null, parameters);
        }

        /// <summary>强类型标量并指定超时（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>转换后的标量值。</returns>
        public T ExecuteScalar<T>(string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteScalarCore<T>(CommandType.Text, commandText, commandTimeout, parameters);
        }

        /// <summary>
        /// 执行并取首行首列，<b>原样返回驱动给的值</b>（<b>不</b>把 <see cref="DBNull"/> 归一成 <c>null</c>）。
        /// <para>
        /// <b>为什么需要它</b>：<see cref="ExecuteScalar(CommandType, string, ParameterSpec[])"/> 把
        /// 「<b>没有行</b>」（驱动给 <c>null</c>）和「<b>首列是 NULL</b>」（驱动给 <see cref="DBNull"/>）
        /// 折成了同一个 <c>null</c>。绝大多数场景无所谓，但下面两种不行：
        /// </para>
        /// <list type="bullet">
        /// <item><c>SELECT (SELECT x FROM t WHERE id = ?)</c> —— 子查询没找到行，与"找到了但值是 NULL"
        /// 是<b>两个业务含义</b>（"不存在"vs"存在但为空"）；</item>
        /// <item>移植自 ADO.NET 的代码 —— 那些代码写的是 <c>== DBNull.Value</c>，
        /// 拿到归一后的 <c>null</c> 会<b>静默走进 else 分支</b>。</item>
        /// </list>
        /// <para>
        /// 三种结果：<b>没有行 ⇒ <c>null</c></b>；<b>首列是 NULL ⇒ <see cref="DBNull"/>.Value</b>；
        /// <b>有值 ⇒ 值</b>。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>首行首列，未归一的驱动原值。</returns>
        public object ExecuteScalarRaw(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteScalarRawCore(commandType, commandText, null, parameters);
        }

        /// <summary>原样取首行首列并指定超时（秒，0 = 不限）。</summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>首行首列，未归一的驱动原值。</returns>
        public object ExecuteScalarRaw(CommandType commandType, string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteScalarRawCore(commandType, commandText, commandTimeout, parameters);
        }

        /// <summary>原样取首行首列（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>首行首列，未归一的驱动原值。</returns>
        public object ExecuteScalarRaw(string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteScalarRawCore(CommandType.Text, commandText, null, parameters);
        }

        /// <summary>原样取首行首列并指定超时（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>首行首列，未归一的驱动原值。</returns>
        public object ExecuteScalarRaw(string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteScalarRawCore(CommandType.Text, commandText, commandTimeout, parameters);
        }

        private object ExecuteScalarCore(CommandType commandType, string commandText, int? commandTimeout, ParameterSpec[] parameters)
        {
            object raw = ExecuteScalarRawCore(commandType, commandText, commandTimeout, parameters);

            // ★ 归一只有这一处：ExecuteScalar 与 ExecuteScalarRaw 共用同一条执行路径，
            //   差别只是这里要不要把 DBNull 折成 null（P37）。
            return raw == DBNull.Value ? null : raw;
        }

        /// <summary>
        /// <b>唯一的标量执行点</b>（P37）：两个公开方法都走它，只有归一方式不同。
        /// </summary>
        private object ExecuteScalarRawCore(CommandType commandType, string commandText, int? commandTimeout, ParameterSpec[] parameters)
        {
            using (DbCommand command = CreateCommand(commandType, commandText, parameters))
            {
                ApplyCommandTimeout(command, commandTimeout);

                object raw = command.ExecuteScalar();

                // 标量类：ExecuteScalar 会把结果集消费完，返回时输出参数已就绪。
                Execution.OutputParameterReader.WriteBack(parameters, command);
                return raw;
            }
        }

        private T ExecuteScalarCore<T>(CommandType commandType, string commandText, int? commandTimeout, ParameterSpec[] parameters)
        {
            using (DbCommand command = CreateCommand(commandType, commandText, parameters))
            {
                ApplyCommandTimeout(command, commandTimeout);

                object raw = command.ExecuteScalar();

                // 与 SqlScalar<T> 同一套：先回写 OUT，再做 NULL 守卫/转换（顺序不能反 ——
                // 转换抛了就不该留下半套 OUT 值，但反过来「先回写再抛」与既有行为一致）。
                Execution.OutputParameterReader.WriteBack(parameters, command);

                if (raw == null || raw == DBNull.Value)
                {
                    Materialize.OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        raw, typeof(T), "ExecuteScalar<T>", _context.Dialect.Name);

                    return default(T);
                }

                return (T)Materialize.EntityReader.CoerceScalar(raw, typeof(T));
            }
        }

        /// <summary>
        /// per-call 超时落地：<c>null</c> ⇒ 保留 CreateCommand 已设的全局值；非 null ⇒ 覆盖。
        /// <para>
        /// 负数构建期抛（<c>0</c> 在 ADO.NET 语义里是「不限」，合法）。
        /// 这里显式校验而不是直接赋给 <c>CommandTimeout</c>：后者对负数的行为由各驱动决定，
        /// 有的抛、有的当 0，属于「同一份代码换库换行为」。
        /// </para>
        /// </summary>
        private static void ApplyCommandTimeout(DbCommand command, int? commandTimeout)
        {
            if (!commandTimeout.HasValue)
            {
                return;
            }

            if (commandTimeout.Value < 0)
            {
                throw new ArgumentOutOfRangeException(
                    "commandTimeout",
                    commandTimeout.Value,
                    "命令超时不能为负数（0 表示不限；不传则用 WaahDBLOptions.CommandTimeout）。");
            }

            command.CommandTimeout = commandTimeout.Value;
        }

        /// <summary>
        /// 执行前对驱动命令做额外配置。必须剥掉 AOP 包装：包装类型不是驱动命令，
        /// 按驱动类型转型会拿到 <c>null</c> 然后静默跳过（P-05/P-09 的同类坑）。
        /// </summary>
        private static void ConfigureDriverCommand(DbCommand command, Action<DbCommand> configureCommand)
        {
            if (configureCommand != null)
            {
                configureCommand(Execution.AopDbCommand.Unwrap(command));
            }
        }

        /// <summary>执行并取首行首列（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>首行首列；NULL 或空结果时返回 <c>null</c>。</returns>
        public object ExecuteScalar(string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteScalar(CommandType.Text, commandText, parameters);
        }

        /// <summary>
        /// 执行查询并返回<b>流式</b>读器（SqlHelper：<c>ExecuteReader</c>）。
        /// <para>
        /// ⚠️ <b>调用方负责 <c>using</c></b>：读器关闭前它<b>占着本 Context 的唯一连接</b>，
        /// 期间在同一 Context 上再发命令会被驱动拒绝。需要边读边写请另开 Context。
        /// </para>
        /// <para>
        /// 读器关闭后，底层 <see cref="DbCommand"/> 由 GC 回收（本方法不持有它）——
        /// 这与 Microsoft SqlHelper 的行为一致。<b>连接不会被关闭</b>（它归 Context 所有），
        /// 也不会关闭事务；这一点与原版 SqlHelper 刻意不同（原版用
        /// <c>CommandBehavior.CloseConnection</c>，因为它自己就是连接的所有者）。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public DbDataReader ExecuteReader(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteReaderCore(CommandBehavior.Default, commandType, commandText, null, parameters);
        }

        /// <summary>
        /// 供框架内部（DDL 结构读取）使用的读器入口：执行前先对<b>驱动命令</b>做一次额外配置。
        /// <para>
        /// 配置作用在 AOP 包装<b>里面</b>（<see cref="Execution.AopDbCommand.Unwrap"/>），
        /// 否则拿到的是包装类型，按驱动类型转型会静默失败。
        /// </para>
        /// </summary>
        internal DbDataReader ExecuteReader(
            CommandType commandType, string commandText, Action<DbCommand> configureCommand, params ParameterSpec[] parameters)
        {
            return ExecuteReaderCore(CommandBehavior.Default, commandType, commandText, null, parameters, configureCommand);
        }

        /// <summary>异步版的 <see cref="ExecuteReader(CommandType, string, Action{DbCommand}, ParameterSpec[])"/>。</summary>
        internal Task<DbDataReader> ExecuteReaderAsync(
            CommandType commandType, string commandText, CancellationToken cancellationToken,
            Action<DbCommand> configureCommand, params ParameterSpec[] parameters)
        {
            return ExecuteReaderCoreAsync(
                CommandBehavior.Default, commandType, commandText, null, cancellationToken, parameters, configureCommand);
        }

        /// <summary>
        /// 异步执行查询并返回流式读器（D260）。
        /// <para>
        /// <b>为什么补这个</b>：<see cref="Ado"/> 的其余入口都有异步版（<c>SqlQueryAsync</c> /
        /// <c>ExecuteSqlAsync</c> / <c>SqlScalarAsync</c>），唯独「拿一个流式读器」只有同步版 ——
        /// 异步调用方要么阻塞，要么绕到 <c>WaahDBLContext</c> 的流式 API 上。
        /// </para>
        /// <para>
        /// 与同步版一致：**登记读器作用域**（`EnsureNoOpenReader` 才看得见它），
        /// 并保证 <c>Close</c> / <c>Dispose</c> 时释放。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="cancellationToken">取消令牌（只影响**开始执行**，不影响读器生命周期）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public Task<DbDataReader> ExecuteReaderAsync(
            CommandType commandType,
            string commandText,
            CancellationToken cancellationToken = default(CancellationToken),
            params ParameterSpec[] parameters)
        {
            return ExecuteReaderCoreAsync(CommandBehavior.Default, commandType, commandText, null, cancellationToken, parameters);
        }

        /// <summary>异步执行查询并返回流式读器（<see cref="CommandType.Text"/> 简写，D260）。</summary>
        public Task<DbDataReader> ExecuteReaderAsync(
            string commandText,
            CancellationToken cancellationToken = default(CancellationToken),
            params ParameterSpec[] parameters)
        {
            return ExecuteReaderCoreAsync(CommandBehavior.Default, CommandType.Text, commandText, null, cancellationToken, parameters);
        }

        /// <summary>指定读器行为的异步流式读器（P37：与同步版补齐形态）。</summary>
        /// <param name="behavior">读器行为（<c>CloseConnection</c> 会被构建期拒绝）。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="cancellationToken">取消令牌（只影响开始执行）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public Task<DbDataReader> ExecuteReaderAsync(
            CommandBehavior behavior,
            CommandType commandType,
            string commandText,
            CancellationToken cancellationToken = default(CancellationToken),
            params ParameterSpec[] parameters)
        {
            return ExecuteReaderCoreAsync(behavior, commandType, commandText, null, cancellationToken, parameters);
        }

        /// <summary>指定读器行为的异步流式读器（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="behavior">读器行为。</param>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="cancellationToken">取消令牌（只影响开始执行）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public Task<DbDataReader> ExecuteReaderAsync(
            CommandBehavior behavior,
            string commandText,
            CancellationToken cancellationToken = default(CancellationToken),
            params ParameterSpec[] parameters)
        {
            return ExecuteReaderCoreAsync(behavior, CommandType.Text, commandText, null, cancellationToken, parameters);
        }

        /// <summary>异步流式读器并指定本次命令超时。</summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数（0 = 不限）。</param>
        /// <param name="cancellationToken">取消令牌（只影响开始执行）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public Task<DbDataReader> ExecuteReaderAsync(
            CommandType commandType,
            string commandText,
            int commandTimeout,
            CancellationToken cancellationToken = default(CancellationToken),
            params ParameterSpec[] parameters)
        {
            return ExecuteReaderCoreAsync(CommandBehavior.Default, commandType, commandText, commandTimeout, cancellationToken, parameters);
        }

        /// <summary>异步流式读器并指定超时（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数（0 = 不限）。</param>
        /// <param name="cancellationToken">取消令牌（只影响开始执行）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public Task<DbDataReader> ExecuteReaderAsync(
            string commandText,
            int commandTimeout,
            CancellationToken cancellationToken = default(CancellationToken),
            params ParameterSpec[] parameters)
        {
            return ExecuteReaderCoreAsync(CommandBehavior.Default, CommandType.Text, commandText, commandTimeout, cancellationToken, parameters);
        }

        /// <summary>异步版的 <see cref="ExecuteReaderCore"/>：逻辑逐句对称，只差 <c>await</c>（D260）。</summary>
        private async Task<DbDataReader> ExecuteReaderCoreAsync(
            CommandBehavior behavior,
            CommandType commandType,
            string commandText,
            int? commandTimeout,
            CancellationToken cancellationToken,
            ParameterSpec[] parameters,
            Action<DbCommand> configureCommand = null)
        {
            if ((behavior & CommandBehavior.CloseConnection) == CommandBehavior.CloseConnection)
            {
                throw new NotSupportedException(
                    "ExecuteReaderAsync 不接受 CommandBehavior.CloseConnection：连接归 WaahDBLContext 所有，"
                    + "读器关闭时把它关掉会让本 Context 之后的所有查询失败（且报错出现在下一次调用，极难定位）。",
                    "ExecuteReaderAsync",
                    _context.Dialect.Name,
                    null);
            }

            DbCommand command = null;
            IDisposable readerScope = null;
            try
            {
                command = CreateCommand(commandType, commandText, parameters);
                ConfigureDriverCommand(command, configureCommand);
                ApplyCommandTimeout(command, commandTimeout);
                DbDataReader reader = await command.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);

                // 作用域必须在拿到 reader 之后登记（与同步版同一个坑：放在 CreateCommand 之前会自锁）。
                readerScope = _context.BeginReaderScope();

                return new Execution.OutputParameterReader(reader, command, parameters, readerScope);
            }
            catch
            {
                if (readerScope != null)
                {
                    readerScope.Dispose();
                }

                if (command != null)
                {
                    // ★ 异步入口的失败路径也走异步释放（P37）：同步 Dispose 在真驱动上可能阻塞，
                    //   与本方法的异步契约不符（上方 reader 用 DisposeAsync 是同一条理由）。
                    await command.DisposeAsync().ConfigureAwait(false);
                }

                throw;
            }
        }

        /// <summary>
        /// 执行查询并返回流式读器，<b>指定 <see cref="CommandBehavior"/></b>。
        /// <para>
        /// 常见用途：<c>SingleRow</c>（只读一行，驱动可提前收尾）、<c>SequentialAccess</c>
        /// （大字段按流读，不整列缓冲）、<c>SchemaOnly</c>（只要列结构，用于探测）。
        /// </para>
        /// <para>
        /// ⚠️ <b><c>CloseConnection</c> 会被构建期拒绝</b>：连接归 <see cref="WaahDBLContext"/> 所有，
        /// 读器关闭时把它关掉，后续所有查询都会失败 —— 而且失败点在<b>下一次</b>调用，极难定位。
        /// 原版 Microsoft SqlHelper 敢用它，是因为它自己就是连接的所有者。
        /// </para>
        /// </summary>
        /// <param name="behavior">读器行为。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public DbDataReader ExecuteReader(CommandBehavior behavior, CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteReaderCore(behavior, commandType, commandText, null, parameters);
        }

        /// <summary>指定读器行为的流式读器（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="behavior">读器行为。</param>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public DbDataReader ExecuteReader(CommandBehavior behavior, string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteReaderCore(behavior, CommandType.Text, commandText, null, parameters);
        }

        /// <summary>流式读器并指定本次命令超时。</summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public DbDataReader ExecuteReader(CommandType commandType, string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteReaderCore(CommandBehavior.Default, commandType, commandText, commandTimeout, parameters);
        }

        /// <summary>流式读器并指定超时（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="commandTimeout">本次命令的超时秒数。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public DbDataReader ExecuteReader(string commandText, int commandTimeout, params ParameterSpec[] parameters)
        {
            return ExecuteReaderCore(CommandBehavior.Default, CommandType.Text, commandText, commandTimeout, parameters);
        }

        private DbDataReader ExecuteReaderCore(
            CommandBehavior behavior, CommandType commandType, string commandText, int? commandTimeout,
            ParameterSpec[] parameters, Action<DbCommand> configureCommand = null)
        {
            if ((behavior & CommandBehavior.CloseConnection) == CommandBehavior.CloseConnection)
            {
                throw new NotSupportedException(
                    "ExecuteReader 不接受 CommandBehavior.CloseConnection：连接归 WaahDBLContext 所有，"
                    + "读器关闭时把它关掉会让本 Context 之后的所有查询失败（且报错出现在下一次调用，极难定位）。"
                    + "需要独占连接请另开一个 WaahDBLContext。",
                    "ExecuteReader",
                    _context.Dialect.Name,
                    null);
            }

            // ★ <b>登记读器作用域</b>（D258）：这是四组入口里唯一没设防的一条。
            //   此前 <c>ExecuteReader</c> 直接把裸 reader 返回，`_openReaderCount` 恒为 0，
            //   于是 <c>using (reader) { db.BeginTransaction(); }</c> 不会被 <c>EnsureNoOpenReader</c> 拦下。
            //   现在作用域挂在收尾装饰器上：reader 关掉（Close 或 Dispose）才释放。
            DbCommand command = null;
            IDisposable readerScope = null;
            try
            {
                command = CreateCommand(commandType, commandText, parameters);
                ConfigureDriverCommand(command, configureCommand);
                ApplyCommandTimeout(command, commandTimeout);
                DbDataReader reader = command.ExecuteReader(behavior);

                // ★ 作用域必须在 <c>CreateCommand</c> <b>之后</b>才登记（D258）：
                //   <c>CreateCommand</c> → <c>EnsureConnection</c> → <c>EnsureNoOpenReader</c>，
                //   先登记会让这条读器<b>把自己拦在门外</b>（实测：执行到 CreateCommand 就抛）。
                readerScope = _context.BeginReaderScope();

                // 无论有没有输出参数都包一层：它现在同时承载「读器作用域」与「输出参数回写」两件事。
                // 以前无输出参数时直接返回裸 reader（少一层转发），代价就是守卫看不见这个读器。
                return new Execution.OutputParameterReader(reader, command, parameters, readerScope);
            }
            catch
            {
                if (readerScope != null)
                {
                    readerScope.Dispose();
                }

                if (command != null)
                {
                    command.Dispose();
                }

                throw;
            }
        }

        /// <summary>执行查询并返回流式读器（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>读器（调用方释放）。</returns>
        public DbDataReader ExecuteReader(string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteReader(CommandType.Text, commandText, parameters);
        }

        /// <summary>
        /// 执行查询并填充 <see cref="DataTable"/>（SqlHelper：<c>ExecuteDataTable</c>）。
        /// <para>
        /// 只取<b>第一个</b>结果集（与 SqlHelper 一致）；多个结果集请用
        /// <see cref="ExecuteDataset(CommandType, string, ParameterSpec[])"/> 或 <see cref="FillDataset(DataSet, string[], CommandType, string, ParameterSpec[])"/>。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>已填充的 <see cref="DataTable"/>（表名为 <c>Table</c>）。</returns>
        public DataTable ExecuteDataTable(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            using (DbCommand command = CreateCommand(commandType, commandText, parameters))
            {
                DataTable table;
                using (DbDataReader reader = command.ExecuteReader())
                {
                    table = MaterializeResultSet(reader, "Table");
                }

                // 读器已释放 ⇒ 输出参数就绪
                Execution.OutputParameterReader.WriteBack(parameters, command);
                return table;
            }
        }

        /// <summary>执行查询并填充 <see cref="DataTable"/>（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>已填充的 <see cref="DataTable"/>。</returns>
        public DataTable ExecuteDataTable(string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteDataTable(CommandType.Text, commandText, parameters);
        }

        /// <summary>
        /// 执行查询并把<b>全部结果集</b>装进 <see cref="DataSet"/>（SqlHelper：<c>ExecuteDataset</c>）。
        /// <para>
        /// 表名按位置生成：<c>Table</c> / <c>Table1</c> / <c>Table2</c>…（与 <c>DbDataAdapter.Fill</c> 的命名一致）。
        /// 想自己命名请用 <see cref="FillDataset"/>。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>已填充的 <see cref="DataSet"/>。</returns>
        public DataSet ExecuteDataset(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            using (DbCommand command = CreateCommand(commandType, commandText, parameters))
            {
                DataSet dataSet = new DataSet();
                int index = 0;

                using (DbDataReader reader = command.ExecuteReader())
                {
                    do
                    {
                        // 非查询语句（UPDATE/DDL）经 ExecuteReader 会得到一个「零字段」的空结果集 —— 跳过，
                        // 否则会往 DataSet 里塞一张没有列的怪表。
                        if (reader.FieldCount == 0)
                        {
                            continue;
                        }

                        dataSet.Tables.Add(MaterializeResultSet(reader, AutoTableName(index)));
                        index++;
                    }
                    while (reader.NextResult());
                }

                Execution.OutputParameterReader.WriteBack(parameters, command);
                return dataSet;
            }
        }

        /// <summary>执行查询并把全部结果集装进 <see cref="DataSet"/>（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>已填充的 <see cref="DataSet"/>。</returns>
        public DataSet ExecuteDataset(string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteDataset(CommandType.Text, commandText, parameters);
        }

        /// <summary>
        /// 执行查询并把结果集<b>按给定表名</b>填进现有 <see cref="DataSet"/>（SqlHelper：<c>FillDataset</c>）。
        /// <para>
        /// 与 <see cref="ExecuteDataset(CommandType, string, ParameterSpec[])"/> 的差别有两点：① 表名由调用方给；② <b>合并进已有 DataSet</b>
        /// （已存在的同名表按 <see cref="LoadOption.PreserveChanges"/> 合并，即保留本地已修改的行）。
        /// 这是「DataSet 离线编辑 → 改完再批量写回」那套流程的入口。
        /// </para>
        /// </summary>
        /// <param name="dataSet">目标 DataSet（可已有同名表）。</param>
        /// <param name="tableNames">结果集 → 表名，按位置对应；<b>个数不得少于结果集个数</b>（多给的忽略）。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <exception cref="ArgumentException">未给表名。</exception>
        /// <exception cref="InvalidOperationException">结果集比表名多。</exception>
        public void FillDataset(
            DataSet dataSet,
            string[] tableNames,
            CommandType commandType,
            string commandText,
            params ParameterSpec[] parameters)
        {
            if (dataSet == null)
            {
                throw new ArgumentNullException("dataSet");
            }

            if (tableNames == null || tableNames.Length == 0)
            {
                throw new ArgumentException(
                    "FillDataset 必须给出至少一个表名：结果集要落到哪个 DataTable 上完全由它决定。"
                    + "不想命名就用 ExecuteDataset（表名自动为 Table / Table1 / …）。",
                    "tableNames");
            }

            using (DbCommand command = CreateCommand(commandType, commandText, parameters))
            {
                using (DbDataReader reader = command.ExecuteReader())
                {
                    int index = 0;
                    do
                    {
                        if (reader.FieldCount == 0)
                        {
                            continue;   // 非查询语句的零字段空结果集
                        }

                        if (index >= tableNames.Length)
                        {
                            throw new InvalidOperationException(
                                "查询返回的结果集比给定的表名多：已有 " + tableNames.Length + " 个表名，"
                                + "但第 " + (index + 1) + " 个结果集没有对应的表名。"
                                + "请补足 tableNames，或改用 ExecuteDataset。");
                        }

                        string tableName = tableNames[index];
                        if (string.IsNullOrEmpty(tableName))
                        {
                            throw new ArgumentException("tableNames 第 " + index + " 项为空。", "tableNames");
                        }

                        DataTable incoming = MaterializeResultSet(reader, tableName);

                        if (dataSet.Tables.Contains(tableName))
                        {
                            // 合并语义对齐 DbDataAdapter.Fill：已修改（Modified/Added）的行保留本地值，
                            // 其余行用库里的最新值覆盖 —— 这是「先 Fill、再改、再 Update」能成立的前提。
                            // preserveChanges = true 就是这个意思；反过来（false）会把用户还没写回的改动冲掉。
                            dataSet.Tables[tableName].Merge(incoming, true, MissingSchemaAction.Add);
                        }
                        else
                        {
                            dataSet.Tables.Add(incoming);
                        }

                        index++;
                    }
                    while (reader.NextResult());
                }

                Execution.OutputParameterReader.WriteBack(parameters, command);
            }
        }

        /// <summary>
        /// 把 <see cref="DataSet"/> 里的改动<b>逐行</b>写回数据库（SqlHelper：<c>UpdateDataset</c>）。
        /// <para>
        /// 按 <see cref="DataRow.RowState"/> 分派：<c>Added</c> → <paramref name="insertCommand"/>、
        /// <c>Modified</c> → <paramref name="updateCommand"/>、<c>Deleted</c> → <paramref name="deleteCommand"/>；
        /// <c>Unchanged</c> / <c>Detached</c> 跳过。
        /// </para>
        /// <para>
        /// <b>参数怎么取值</b>（与 <c>DbDataAdapter</c> 同一套规则，别猜）：
        /// 对命令里的每个参数，按 <see cref="DbParameter.SourceColumn"/>（为空则用参数名去掉 <c>@</c>/<c>:</c>）
        /// 去当前行取同名列，取值的版本由 <see cref="DbParameter.SourceVersion"/> 决定（默认 Current）。
        /// 因此「<c>WHERE id = @id</c> 要用原值」这类需求，只要把那一个参数的
        /// <c>SourceVersion</c> 设成 <see cref="DataRowVersion.Original"/> 即可。
        /// </para>
        /// <para>
        /// <b>事务</b>：命令自己带事务。用 <see cref="CreateCommand(CommandType, string, ParameterSpec[])"/>
        /// 建的命令会自动挂上当前事务；外部自建的命令<b>需要调用方自己设</b> <c>command.Transaction</c>，
        /// 否则会跑到事务外（这是本类唯一无法替你兜住的点）。
        /// </para>
        /// <para>
        /// <b>并且不做隐式事务</b>：一句 <c>BEGIN TRAN</c> 包住全部行能省事，但那等于替调用方决定
        /// 失败时是「全回滚」还是「保留已成功的部分」。要原子性请自己开
        /// <c>db.BeginTransaction()</c>（命令会自动加入）。
        /// </para>
        /// </summary>
        /// <param name="insertCommand">Added 行的命令；没有该状态的改动可传 null。</param>
        /// <param name="deleteCommand">Deleted 行的命令；可传 null。</param>
        /// <param name="updateCommand">Modified 行的命令；可传 null。</param>
        /// <param name="dataSet">含改动的 DataSet。</param>
        /// <param name="tableName">要写回的表名。</param>
        /// <returns>累计影响行数（各行 <c>ExecuteNonQuery</c> 之和）。</returns>
        public int UpdateDataset(
            DbCommand insertCommand,
            DbCommand deleteCommand,
            DbCommand updateCommand,
            DataSet dataSet,
            string tableName)
        {
            _context.ThrowIfDisposed();

            if (dataSet == null)
            {
                throw new ArgumentNullException("dataSet");
            }

            if (string.IsNullOrEmpty(tableName))
            {
                throw new ArgumentNullException("tableName");
            }

            DataTable table = dataSet.Tables[tableName];
            if (table == null)
            {
                throw new ArgumentException(
                    "DataSet 里没有名为 “" + tableName + "” 的表。现有表："
                    + DescribeTables(dataSet) + "。",
                    "tableName");
            }

            // ★ 先取快照再遍历：AcceptChanges 会把 Deleted 行从 Rows 里移走，
            //   边遍历边删会漏行（最典型的表现是「删了三行只删掉两行」，且下一轮 index 越界）。
            List<DataRow> rows = new List<DataRow>(table.Rows.Count);
            for (int i = 0; i < table.Rows.Count; i++)
            {
                rows.Add(table.Rows[i]);
            }

            int affected = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                DataRow row = rows[i];

                DbCommand command;
                switch (row.RowState)
                {
                    case DataRowState.Added:
                        command = insertCommand;
                        break;

                    case DataRowState.Modified:
                        command = updateCommand;
                        break;

                    case DataRowState.Deleted:
                        command = deleteCommand;
                        break;

                    default:
                        continue;   // Unchanged / Detached：没有要写的东西
                }

                if (command == null)
                {
                    // ★ 用快照下标（P37）：`table.Rows.IndexOf(row)` 在 Deleted 行被 AcceptChanges 之后
                    //   返回 -1（那里会把它从 Rows 里移走），+1 就成了「第 0 行」——
                    //   报错行号是给人定位用的，不能因为前一行被接受过就变形。
                    //   快照是按表内原顺序取的，故 i + 1 就是原始行号。
                    throw new InvalidOperationException(
                        "第 " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + " 行的状态是 " + row.RowState + "，需要对应的命令，但传入的是 null。"
                        + "三种状态各要一条命令（用不到的可以传 null，但用到的必须有）。");
                }

                BindRowParameters(command, row);
                affected += command.ExecuteNonQuery();

                // 与 DbDataAdapter 一致：这一行成功了才接受它的改动。
                // 中途失败时，已成功的行保持 Unchanged（重试不会重复写），失败行仍是 Modified（可重试）。
                row.AcceptChanges();
            }

            return affected;
        }

        /// <summary>
        /// 执行查询并返回 <see cref="XmlReader"/>（SqlHelper：<c>ExecuteXmlReader</c>），
        /// 只有 SQL Server 支持（<c>FOR XML</c> / <c>SqlCommand.ExecuteXmlReader</c>）。
        /// <para>
        /// <b>为什么只有 SQL Server</b>：这不是"没人写"而是"没有等价物"——
        /// <c>ExecuteXmlReader</c> 是 <c>SqlCommand</c> 的专有成员，其它驱动的命令类型上根本没有这个方法。
        /// 因此本方法靠方言的可选接口 <see cref="IXmlCommandDialect"/> 探测：只有
        /// SQL Server provider 实现它，其余方言在<b>构建期之外、执行之前</b>直接抛
        /// <see cref="NotSupportedException"/>（不会发出半条 SQL）。
        /// </para>
        /// <para>
        /// ⚠️ 返回的读器<b>必须</b>在关闭前保持底层命令存活：本方法不释放命令，
        /// 读器关闭后由 GC 回收（与 Microsoft SqlHelper 一致）。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本（通常形如 <c>SELECT … FOR XML AUTO</c>）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>XML 读器（调用方释放）。</returns>
        /// <exception cref="NotSupportedException">方言不支持（非 SQL Server）。</exception>
        public XmlReader ExecuteXmlReader(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            _context.ThrowIfDisposed();

            IXmlCommandDialect dialect = _context.Dialect as IXmlCommandDialect;
            if (dialect == null)
            {
                throw new NotSupportedException(
                    "方言 " + _context.Dialect.Name + " 不支持 ExecuteXmlReader。"
                    + "它是 SqlCommand 的专有成员（依赖 FOR XML），其余四家没有等价物，"
                    + "不是「本框架还没实现」。"
                    + "可用替代：① 用 ExecuteScalar 取回 XML 文本（大多数库可用 FOR XML / xmlelement 拼出来，但语法不通用）；"
                    + "② 换 SQL Server 执行这条查询。",
                    "ExecuteXmlReader",
                    _context.Dialect.Name,
                    null);
            }

            DbCommand command = CreateCommand(commandType, commandText, parameters);
            IDisposable readerScope = null;
            try
            {
                // XML 读器走的是方言专有成员（SqlCommand.ExecuteXmlReader），不经过
                // DbCommand.ExecuteReader，所以 AOP 的包装必须在这里显式接一次；
                // 而方言那边要拿到**真实**的 SqlCommand，因此传下去的一定是剥掉包装的命令。
                Execution.AopDbCommand wrapped = command as Execution.AopDbCommand;
                XmlReader reader = wrapped != null
                    ? wrapped.ExecuteXmlReader(dialect)
                    : dialect.ExecuteXmlReader(command);

                // ★ B40 / D317：<b>登记读器作用域</b>（与 ExecuteReader 同一处、同一个坑：
                //   必须在拿到读器之后登记，放前面会自锁）。此前 XML 路径完全没登记 ⇒
                //   `using (xmlReader)` 里开事务不会被 EnsureNoOpenReader 拦下。
                readerScope = _context.BeginReaderScope();

                // ★ D140 + B40：<b>始终包一层</b>（原来只在有输出参数时包）。
                //   装饰器现在同时承载三件事：输出参数回写、读器作用域、命令释放 ——
                //   裸返回的话「命令由谁释放」就没人认领（无输出参数的 XML 查询同样泄漏一个
                //   DbCommand）。这与 ExecuteReader 的注释是同一个决定：无论有没有输出参数都包。
                return (XmlReader)new Execution.OutputParameterXmlReader(
                    reader, command, parameters, readerScope);
            }
            catch
            {
                if (readerScope != null)
                {
                    readerScope.Dispose();
                }

                command.Dispose();
                throw;
            }
        }

        /// <summary>执行查询并返回 XML 读器（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>XML 读器（调用方释放）。</returns>
        public XmlReader ExecuteXmlReader(string commandText, params ParameterSpec[] parameters)
        {
            return ExecuteXmlReader(CommandType.Text, commandText, parameters);
        }

        /// <summary>
        /// 由裸 SQL 文本创建命令（SqlHelper：<c>CreateCommand</c>），供
        /// <see cref="UpdateDataset"/> 之类的场景自己拼命令，或需要设置
        /// <c>CommandTimeout</c> / <c>UpdatedRowSource</c> 等本类未暴露的属性时使用。
        /// <para>
        /// 命令已完成的适配：占位符按方言翻译（<c>@name</c> → Oracle 的 <c>:name</c>，
        /// <b>参数名同步翻译</b>）、参数绑定、命令超时、<b>自动挂当前事务</b>。
        /// </para>
        /// <para>
        /// ⚠️ <b>命令由调用方释放</b>（<c>using</c>）。连接归 Context 所有 ——
        /// <b>不要</b> <c>command.Connection.Close()</c>/<c>Dispose()</c>，那会把本 Context 的连接关掉，
        /// 后续所有查询都会失败。
        /// </para>
        /// <para>
        /// <b>参数方向</b>：<see cref="ParameterSpec"/> 支持 <see cref="ParameterDirection"/> ——
        /// <c>ParameterSpec.Output("@total", DbType.Int64)</c> 即可声明 OUT 参数，
        /// 执行结束后从该规格的 <see cref="ParameterSpec.Value"/> 读结果（见
        /// <see cref="ExecuteNonQuery(CommandType, string, ParameterSpec[])"/> 一族的说明）。
        /// </para>
        /// <para>
        /// ⚠️ <b>本方法建的命令由调用方自己执行，所以框架不会回写</b> ——
        /// 要自动回写请走 <c>ExecuteNonQuery</c> / <c>ExecuteScalar</c> / <c>ExecuteDataTable</c> 等；
        /// 自己执行的话，执行完调 <see cref="ReadOutputParameters"/>（查询类要等读器关闭）。
        /// </para>
        /// </summary>
        /// <param name="commandType">命令类型。</param>
        /// <param name="commandText">命令文本（或存储过程名）。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>待执行的命令（调用方释放）。</returns>
        public DbCommand CreateCommand(CommandType commandType, string commandText, params ParameterSpec[] parameters)
        {
            _context.ThrowIfDisposed();

            if (commandText == null)
            {
                throw new ArgumentNullException("commandText");
            }

            // 占位符翻译必须与「匿名对象族」完全一致，否则同一句 SQL 从两个入口进去会得到两种结果
            // （Oracle 上尤其致命：文本翻了、参数名没翻，驱动会说参数不存在）。
            string translated = Execution.NativeSql.TranslatePlaceholders(commandText, _context.Dialect);

            return _context.CreateCommand(
                translated, NormalizeParameters(parameters), commandType,
                SqlStatementKind.Unknown, false, _routeOverride);
        }

        /// <summary>由裸 SQL 文本创建命令（<see cref="CommandType.Text"/> 简写）。</summary>
        /// <param name="commandText">SQL 文本。</param>
        /// <param name="parameters">参数规格（可空）。</param>
        /// <returns>待执行的命令（调用方释放）。</returns>
        public DbCommand CreateCommand(string commandText, params ParameterSpec[] parameters)
        {
            return CreateCommand(CommandType.Text, commandText, parameters);
        }

        /// <summary>
        /// <b>取本会话最近一次插入生成的自增主键</b>（方言钩子 <see cref="IIdentityDialect"/>）。
        /// <para>
        /// 五家机制完全不同，**没有可移植写法**：SQL Server 用 <c>SCOPE_IDENTITY()</c>（当前作用域）、
        /// MySQL 用 <c>LAST_INSERT_ID()</c>（连接级）、PostgreSQL 用 <c>lastval()</c>（本会话最后取过的序列值）、
        /// SQLite 用 <c>last_insert_rowid()</c>。
        /// </para>
        /// <para>
        /// ⚠️ <b>语义按方言</b>，别跨库假设：
        /// <list type="bullet">
        /// <item>MySQL / SQLite 是<b>连接级</b>「最后一条」—— 批量插入多行时只记<b>第一个</b>生成的值；</item>
        /// <item>PG 的 <c>lastval()</c> 只在插入用了序列（serial / identity）时成立；</item>
        /// <item><b>Oracle 不支持</b>（没有「会话级最后自增值」，<c>CURRVAL</c> 必须先知道序列名）⇒ 抛。</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>要和插入严格配对就用返回值</b>：<c>INSERT … RETURNING id</c> /
        /// <c>OUTPUT inserted.id</c> / <c>INSERT … RETURNING id INTO :id</c>（见 <c>Output()</c> 与
        /// <see cref="ParameterSpec.Output"/>）。本方法适合「刚插完立刻要 id」的短路径。
        /// </para>
        /// <para>
        /// ⚠️ <b>别用它判断「我刚才有没有插入成功」</b>：这个值活在<b>物理连接</b>上，而连接是池化的 ——
        /// 一个刚被回收的物理连接还带着上一个逻辑会话的值（MySQL / PG / SQLite 尤其明显）。
        /// 所以「没插入却读到正数」是可能的，我们**不做**「未插入就返回 0」这类保证
        /// （那只会制造一个看起来精确的假值）。要判断插入是否发生，看影响行数。
        /// </para>
        /// </summary>
        /// <returns>自增值。</returns>
        /// <exception cref="NotSupportedException">方言不支持回读（Oracle）。</exception>
        /// <exception cref="InvalidOperationException">本会话没有可回读的值（尚未插入 / 表无自增列）。</exception>
        public long LastInsertId()
        {
            _context.ThrowIfDisposed();

            IIdentityDialect dialect = _context.Dialect as IIdentityDialect;
            string sql = dialect == null ? null : dialect.LastInsertIdSql;

            if (string.IsNullOrEmpty(sql))
            {
                throw new NotSupportedException(
                    "方言 " + _context.Dialect.Name + " 不支持回读自增值：它没有「本会话最后生成的值」这个概念"
                    + "（Oracle 的 CURRVAL 必须先知道序列名，且同一序列的 CURRVAL 在会话里要先用 NEXTVAL）。"
                    + "可行替代：① INSERT ... RETURNING id INTO :id（Oracle 用 "
                    + "ParameterSpec.Output(\"@id\", DbType.Int64) 接）；② 自己先 SELECT 序列的 NEXTVAL，把值显式写进 INSERT。",
                    "自增回读",
                    _context.Dialect.Name,
                    null);
            }

            object raw = Execution.NativeSql.Scalar<object>(_context, sql, null, CommandType.Text, _routeOverride);

            if (raw == null)
            {
                throw new InvalidOperationException(
                    "本会话没有可回读的自增值（" + sql + " 返回 NULL）："
                    + "要么还没插入过，要么目标表没有自增列。");
            }

            return Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 从<b>已执行的</b>命令把 OUT / INOUT 参数值手工拷回规格（<see cref="CreateCommand(CommandType, string, ParameterSpec[])"/> 的配套）。
        /// <para>
        /// 只给「自己执行命令」的场景用：<c>ExecuteNonQuery</c> 一族已经替你做了这件事，
        /// 不要重复调用（重复拷不会出错，但说明调用方多此一举）。
        /// </para>
        /// <para>
        /// ⚠️ 查询类必须等<b>读器关闭</b>后再调 —— 结果集没消费完时驱动还没回填。
        /// </para>
        /// </summary>
        /// <param name="command">已执行（查询类：读器已关闭）的命令。</param>
        /// <param name="parameters">当初建命令用的规格数组（按位置对应）。</param>
        public static void ReadOutputParameters(DbCommand command, params ParameterSpec[] parameters)
        {
            Execution.OutputParameterReader.WriteBack(parameters, command);
        }

        // ══════════════════════════════════════════════════════════════════════
        //  内部
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// 参数里有没有非输入方向的（OUT / INOUT / ReturnValue）。
        /// <para>用来决定要不要给读器套一层收尾装饰器 —— 全是输入参数时不该多一层转发。</para>
        /// </summary>
        private static bool HasOutputParameters(ParameterSpec[] parameters)
        {
            if (parameters == null)
            {
                return false;
            }

            for (int i = 0; i < parameters.Length; i++)
            {
                ParameterSpec spec = parameters[i];
                if (spec != null && spec.Direction != ParameterDirection.Input)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 把<b>当前结果集</b>物化成 <see cref="DataTable"/>（不碰后续结果集）。
        /// <para>
        /// <b>为什么不用 <c>DataTable.Load(reader)</c></b>（实测，不是猜）：它会把 reader
        /// <b>一路推到最后一个结果集之后</b> —— 之后 <c>NextResult()</c> 恒为 false。
        /// 于是"顺序 Load 每个结果集"的做法只会得到<b>第一张表</b>，而且不报错
        /// （第一版就是栽在这里：SQL 明明返回两组数据，DataSet 里只有一组）。
        /// </para>
        /// <para>
        /// 代价：列类型取自驱动的 <see cref="DbDataReader.GetFieldType"/>，
        /// <b>不复制</b> MaxLength / AutoIncrement / 唯一约束这些 schema 细节。
        /// 对"原生 SQL 逃生舱"来说这是合适的粗糙度 —— 要 schema 保真请回到 <c>db.From&lt;T&gt;</c>。
        /// </para>
        /// </summary>
        private static DataTable MaterializeResultSet(DbDataReader reader, string tableName)
        {
            DataTable table = new DataTable(tableName);

            // 列名去重：SQL 里 SELECT 1 AS A, 2 AS A 是合法的，而 DataColumn 重名会抛 DuplicateNameException。
            // 重名时补序号（A、A1、A2…），让调用方至少能按位置取值。
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < reader.FieldCount; i++)
            {
                string name = reader.GetName(i);
                if (string.IsNullOrEmpty(name))
                {
                    name = "Column" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                if (!used.Add(name))
                {
                    int suffix = 1;
                    string candidate;
                    do
                    {
                        candidate = name + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        suffix++;
                    }
                    while (!used.Add(candidate));

                    name = candidate;
                }

                Type columnType = null;
                try
                {
                    columnType = reader.GetFieldType(i);
                }
                catch (NotSupportedException)
                {
                    // 少数 provider 对个别类型不报类型（如 SQLite 的表达式列）⇒ 退化成 object。
                }

                table.Columns.Add(name, columnType == null ? typeof(object) : columnType);
            }

            object[] values = new object[reader.FieldCount];
            while (reader.Read())
            {
                reader.GetValues(values);

                // 每行拷一份：values 是复用的同一个数组，直接塞进 DataRow 会让所有行指向它。
                object[] row = new object[values.Length];
                Array.Copy(values, row, values.Length);
                table.Rows.Add(row);
            }

            // ★ 必须接受一次改动：Rows.Add 建出来的行状态是 <b>Added</b>，而这些行明明来自数据库。
            //   不纠正的后果很隐蔽：FillDataset 读回来后调用 UpdateDataset，
            //   每一行都会被当成"新行"走 INSERT —— 于是整表撞主键（实测五库全炸在同一处），
            //   而错误发生在写入阶段，与"读"看起来毫无关系，极难定位。
            //   DataTable.Load 的行为也是这样（行是 Unchanged），这里对齐它。
            table.AcceptChanges();

            return table;
        }

        /// <summary>结果集序号 → 表名（<c>Table</c> / <c>Table1</c> / <c>Table2</c>…，与 <c>DbDataAdapter.Fill</c> 一致）。</summary>
        private static string AutoTableName(int index)
        {
            return index == 0
                ? "Table"
                : "Table" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 把参数名统一成方言前缀（<c>@p1</c> / <c>:p1</c>）。
        /// <para>
        /// 为什么必须做：调用方按习惯写 <c>@p1</c>，而 Oracle 的 SQL 文本在翻译时已变成 <c>:p1</c> ——
        /// 只翻文本不翻参数名，ODP.NET 会报「参数未绑定」（而 SQL Server 上一切正常，
        /// 于是这个坑只在 Oracle 上炸，排查成本极高）。
        /// </para>
        /// </summary>
        private IList<ParameterSpec> NormalizeParameters(ParameterSpec[] parameters)
        {
            if (parameters == null || parameters.Length == 0)
            {
                return null;
            }

            string prefix = _context.Dialect.ParameterPrefix;
            List<ParameterSpec> list = new List<ParameterSpec>(parameters.Length);

            for (int i = 0; i < parameters.Length; i++)
            {
                ParameterSpec spec = parameters[i];
                if (spec == null)
                {
                    throw new ArgumentException("参数规格第 " + i + " 项是 null。", "parameters");
                }

                if (string.IsNullOrEmpty(spec.Name))
                {
                    throw new ArgumentException("参数规格第 " + i + " 项没有名字。", "parameters");
                }

                string bare = spec.Name;
                if (bare[0] == '@' || bare[0] == ':')
                {
                    bare = bare.Substring(1);
                }

                // D183：克隆时**必须带上声明的 CLR 类型** —— 空值的形态判定只剩这一条线索
                // （TimeSpan 与 long 的 DbType 都是 Int64）。
                list.Add(new ParameterSpec(
                    prefix + bare, spec.Value, spec.DbType, spec.Size, spec.Precision, spec.Scale,
                    spec.Direction, spec.ProviderType, spec.ClrType));
            }

            return list;
        }

        /// <summary>
        /// 按 <c>DbDataAdapter</c> 的规则，把当前行的值绑到命令参数上。
        /// </summary>
        private static void BindRowParameters(DbCommand command, DataRow row)
        {
            DbParameterCollection parameters = command.Parameters;
            for (int i = 0; i < parameters.Count; i++)
            {
                DbParameter parameter = parameters[i];

                string columnName = parameter.SourceColumn;
                if (string.IsNullOrEmpty(columnName))
                {
                    columnName = parameter.ParameterName;
                    if (!string.IsNullOrEmpty(columnName) && (columnName[0] == '@' || columnName[0] == ':'))
                    {
                        columnName = columnName.Substring(1);
                    }
                }

                if (string.IsNullOrEmpty(columnName) || !row.Table.Columns.Contains(columnName))
                {
                    // 命令里有「表格里没有」的参数：保留调用方自己设的值（例如常量、会话变量）。
                    // 这不是错误 —— DataAdapter 也是这个行为（找不到 SourceColumn 就不赋值）。
                    continue;
                }

                DataRowVersion version = parameter.SourceVersion;

                // ★ 先把 Default 归一成 Current：DbParameter.SourceVersion 的默认值**各驱动不一致**
                //   （SQLite 给 Default，其余给 Current）。Default 在 DataRow 上等价于"当前值"，
                //   但落到已删除的行上会抛 DeletedRowInaccessibleException ——
                //   于是同一条 UpdateDataset 在四家能跑、在 SQLite 上炸（实测）。
                if (version == DataRowVersion.Default)
                {
                    version = DataRowVersion.Current;
                }

                // Deleted 行取不到 Current 版本；Added 行取不到 Original 版本。
                // 不就地纠正的话会抛 VersionNotFoundException（消息还很不直观）。
                if (version == DataRowVersion.Current && row.RowState == DataRowState.Deleted)
                {
                    version = DataRowVersion.Original;
                }
                else if (version == DataRowVersion.Original && row.RowState == DataRowState.Added)
                {
                    version = DataRowVersion.Current;
                }

                object value = row[columnName, version];
                parameter.Value = value == null ? DBNull.Value : value;
            }
        }

        private static string DescribeTables(DataSet dataSet)
        {
            if (dataSet.Tables.Count == 0)
            {
                return "（空）";
            }

            List<string> names = new List<string>(dataSet.Tables.Count);
            for (int i = 0; i < dataSet.Tables.Count; i++)
            {
                names.Add(dataSet.Tables[i].TableName);
            }

            return string.Join(", ", names.ToArray());
        }
    }
}
