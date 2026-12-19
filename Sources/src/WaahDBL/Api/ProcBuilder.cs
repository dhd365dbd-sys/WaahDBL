using System;
using System.Collections.Generic;
using System.Data;
using System.Text;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using WaahDBL.Execution;

namespace WaahDBL
{
    /// <summary>
    /// 存储过程调用链（主计划 §5.6）：入口是 <c>db.Ado.Proc(名)</c>。
    /// <para>
    /// 走 provider 的 <c>CommandType.StoredProcedure</c>——5 库的 EXEC / CALL / 匿名 PL/SQL 块
    /// 差异由 ADO.NET provider 各自消化，ORM 只做「参数集合 + 结果集读取」薄封装。
    /// </para>
    /// <para>
    /// ★ <b>D227：参数声明改走 <see cref="ParameterSpec"/> + <c>CommandFactory</c> 的同一处翻译</b>。
    /// 此前本类自己造 <c>DbParameter</c>（只设 <c>ParameterName</c> / <c>Value</c> / <c>Direction</c>），
    /// 于是输出参数既没有 <c>DbType</c> 也没有 <c>Size</c> —— 五引擎真库实测：
    /// <b>SQL Server 直接抛</b> <c>Size 属性具有无效大小值 0</c>；
    /// <b>Oracle 执行成功但拿回空值</b>（上层 <c>CoerceScalar</c> 再抛 <c>FormatException</c>）；
    /// PostgreSQL 恰好能自行推断所以一直没暴露。现在两个入口共用
    /// <c>CommandFactory.CreateParameter</c>，规则只有一份。
    /// </para>
    /// </summary>
    public sealed class ProcBuilder
    {
        private readonly WaahDBLContext _context;
        private readonly string _name;
        private readonly List<ParameterSpec> _specs;
        private int _commandTimeout;

        /// <summary>
        /// 本次调用的路由覆盖（<c>db.UseMaster().Ado.Proc(...)</c> / <c>UseSlaver()</c>）。
        /// <para>
        /// ★ <b>必须从 Ado 门面一路带到这里</b>（P44）：门面上其余入口（<c>ExecuteSql</c> /
        /// <c>Scalar</c> / <c>Query</c> / <c>ExecuteReader</c> / <c>CreateCommand</c>）都带了这个参数，
        /// 只有 <c>Proc</c> 漏了 —— 于是 <c>db.UseSlaver().Ado.Proc(...)</c> 悄悄落回默认路由：
        /// 语义上"显式指定了副本"，实际打在主库上，不报错、只是没生效。
        /// </para>
        /// </summary>
        private readonly RouteOverride _routeOverride;

        internal ProcBuilder(WaahDBLContext context, string name, RouteOverride routeOverride = null)
        {
            _context = context;
            _name = name;
            _specs = new List<ParameterSpec>();
            _commandTimeout = -1;
            _routeOverride = routeOverride;
        }

        /// <summary>追加输入参数（类型交由驱动按值推断）。</summary>
        public ProcBuilder In(string name, object value)
        {
            return In(name, value, null);
        }

        /// <summary>
        /// 追加输入参数（<b>显式声明类型</b>）。
        /// <para>
        /// 两条用途：① 值本身是 <c>null</c> —— 驱动无从推断，SQL Server 会退化成
        /// <c>nvarchar</c> 并在比较/转换处报错（D215 的同一根因）；② 值类型与列类型不一致需要说清。
        /// </para>
        /// </summary>
        public ProcBuilder In(string name, object value, DbType? dbType)
        {
            string fullName = FullName(name);
            _specs.Add(new ParameterSpec(
                fullName,
                value,
                dbType,
                null,
                null,
                null,
                ParameterDirection.Input,
                null,
                value == null ? null : value.GetType()));

            return this;
        }

        /// <summary>
        /// 追加输出参数（仅 SQL Server / Oracle / PG 11+）。
        /// <para>
        /// 类型由 <typeparamref name="T"/> 给出；<b>字符串 / 字节数组必须用带 <c>size</c> 的重载</b>
        /// （驱动按 <c>Size</c> 分配输出缓冲区，不给就按 0 处理 —— 变长类型的输出参数因此拿不到值）。
        /// </para>
        /// </summary>
        public ProcBuilder Out<T>(string name)
        {
            return OutCore(name, typeof(T), null);
        }

        /// <summary>追加输出参数（<b>变长类型</b>：字符串长度 / 字节数组长度）。</summary>
        public ProcBuilder Out<T>(string name, int size)
        {
            return OutCore(name, typeof(T), size);
        }

        /// <summary>
        /// 追加输出参数（<b>显式声明类型</b>）：泛型重载映射不到公共 <see cref="DbType"/> 时的
        /// 逃生舱（如自定义数值类型、方言专有类型）。
        /// </summary>
        public ProcBuilder Out(string name, DbType dbType, int? size = null)
        {
            _specs.Add(new ParameterSpec(
                FullName(name),
                null,
                dbType,
                size,
                null,
                null,
                ParameterDirection.Output,
                null,
                null));

            return this;
        }

        /// <summary>
        /// 追加输入输出参数。
        /// <para>
        /// 类型由 <paramref name="value"/> 的运行时类型给出；<b>值为 <c>null</c> 时无法推断</b>
        /// ⇒ 构建期抛（请改用带 <see cref="DbType"/> 的重载）。
        /// 字符串 / 字节数组同样要用带 <c>size</c> 的重载。
        /// </para>
        /// </summary>
        public ProcBuilder InOut(string name, object value)
        {
            return InOutCore(name, value, null, null);
        }

        /// <summary>追加输入输出参数（<b>变长类型</b>：字符串长度 / 字节数组长度）。</summary>
        public ProcBuilder InOut(string name, object value, int size)
        {
            return InOutCore(name, value, null, size);
        }

        /// <summary>追加输入输出参数（<b>显式声明类型</b>）。</summary>
        public ProcBuilder InOut(string name, object value, DbType dbType, int? size = null)
        {
            return InOutCore(name, value, dbType, size);
        }

        /// <summary>单独设置命令超时（长过程不必等全局配置）。</summary>
        public ProcBuilder CommandTimeout(int seconds)
        {
            _commandTimeout = seconds;
            return this;
        }

        /// <summary>执行并物化结果集（反射映射）。</summary>
        public List<T> Query<T>()
        {
            ThrowIfUnsupported();

            using (DbCommand command = BuildCommand())
            using (DbDataReader reader = command.ExecuteReader())
            {
                List<T> list = new List<T>();
                while (reader.Read())
                {
                    list.Add(Execution.NativeSql.MapByReflection<T>(reader, _context.Dialect.Name));
                }

                return list;
            }
        }

        /// <summary>执行并物化结果集（反射映射，<b>指定覆盖策略</b>，D199）。</summary>
        public List<T> Query<T>(SqlMappingMode mode)
        {
            ThrowIfUnsupported();

            using (DbCommand command = BuildCommand())
            using (DbDataReader reader = command.ExecuteReader())
            {
                List<T> list = new List<T>();
                while (reader.Read())
                {
                    list.Add(Execution.NativeSql.MapByReflection<T>(reader, _context.Dialect.Name, mode));
                }

                return list;
            }
        }

        /// <summary>执行并物化结果集（手动映射）。</summary>
        public List<T> Query<T>(Func<DbDataReader, T> mapper)
        {
            ThrowIfUnsupported();

            using (DbCommand command = BuildCommand())
            using (DbDataReader reader = command.ExecuteReader())
            {
                List<T> list = new List<T>();
                while (reader.Read())
                {
                    list.Add(mapper(reader));
                }

                return list;
            }
        }

        /// <summary>异步执行并物化结果集。</summary>
        public async Task<List<T>> QueryAsync<T>(CancellationToken cancellationToken = default(CancellationToken))
        {
            ThrowIfUnsupported();

            using (DbCommand command = BuildCommand())
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                List<T> list = new List<T>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    list.Add(Execution.NativeSql.MapByReflection<T>(reader, _context.Dialect.Name));
                }

                return list;
            }
        }

        /// <summary>异步执行并物化结果集（<b>指定覆盖策略</b>，D199）。</summary>
        public async Task<List<T>> QueryAsync<T>(
            SqlMappingMode mode, CancellationToken cancellationToken = default(CancellationToken))
        {
            ThrowIfUnsupported();

            using (DbCommand command = BuildCommand())
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                List<T> list = new List<T>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    list.Add(Execution.NativeSql.MapByReflection<T>(reader, _context.Dialect.Name, mode));
                }

                return list;
            }
        }

        /// <summary>执行非查询，返回影响行数。</summary>
        public int Execute()
        {
            ThrowIfUnsupported();

            using (DbCommand command = BuildCommand())
            {
                return command.ExecuteNonQuery();
            }
        }

        /// <summary>执行并取输出参数值（仅 SQL Server / Oracle / PG 11+）。</summary>
        public T ExecuteWithOutput<T>()
        {
            ExecuteCore();

            for (int i = 0; i < _specs.Count; i++)
            {
                ParameterSpec spec = _specs[i];
                if (spec.Direction == ParameterDirection.Output
                    || spec.Direction == ParameterDirection.InputOutput)
                {
                    object raw = spec.Value;
                    if (raw == null)
                    {
                        // ★ P32 守卫：OUT 参数读到 NULL 而 T 是非空值类型 ⇒ 抛。
                        //   methodShape = false：origin 是名词短语（含 OUT 参数名），补 "()" 反而更难读。
                        Materialize.OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                            raw,
                            typeof(T),
                            "存储过程 OUT 参数 " + spec.Name,
                            _context.Dialect.Name,
                            false);

                        return default(T);
                    }

                    return (T)Materialize.EntityReader.CoerceScalar(raw, typeof(T));
                }
            }

            // ★ 没有 OUT 参数 ⇒ 抛（P37）：此前 `return default(T)` ——
            //   链上忘了写 .Out<int>("x") 就会拿回 0，不报错，与「禁止静默降级」相悖。
            throw new InvalidOperationException(
                "存储过程没有 OUT / INOUT 参数，ExecuteWithOutput<" + typeof(T).Name + ">() 取不到任何返回值。"
                + "若过程用 RETURN 返回状态码，请改用 Execute()；若需要 OUT 参数，请先用 .Out<T>(\"参数名\") 声明。");
        }

        /// <summary>
        /// <b>按参数名取 OUT 值</b>（P37）：多 OUT 参数时不用再赌"取第一个"。
        /// <para>
        /// 名字匹配忽略大小写与方言前缀（<c>@x</c> / <c>:x</c> / <c>?x</c> 都认作 <c>x</c>）——
        /// 调用方写 <c>.Out&lt;int&gt;("Ret")</c> 还是 <c>.Out&lt;int&gt;("@Ret")</c> 都能取到。
        /// </para>
        /// </summary>
        /// <typeparam name="T">值类型。</typeparam>
        /// <param name="parameterName">OUT / INOUT 参数名。</param>
        /// <returns>该参数的值。</returns>
        public T ExecuteWithOutput<T>(string parameterName)
        {
            if (string.IsNullOrEmpty(parameterName))
            {
                throw new ArgumentNullException("parameterName");
            }

            ExecuteCore();

            for (int i = 0; i < _specs.Count; i++)
            {
                ParameterSpec spec = _specs[i];

                if (spec.Direction != ParameterDirection.Output
                    && spec.Direction != ParameterDirection.InputOutput)
                {
                    continue;
                }

                if (!NameEquals(spec.Name, parameterName))
                {
                    continue;
                }

                object raw = spec.Value;
                if (raw == null)
                {
                    Materialize.OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        raw,
                        typeof(T),
                        "存储过程 OUT 参数 " + spec.Name,
                        _context.Dialect.Name,
                        false);

                    return default(T);
                }

                return (T)Materialize.EntityReader.CoerceScalar(raw, typeof(T));
            }

            throw new InvalidOperationException(
                "存储过程没有名为「" + parameterName + "」的 OUT / INOUT 参数，取不到返回值。"
                + "已声明的参数：" + DescribeSpecs() + "。"
                + "请检查 .Out<T>(\"参数名\") 的拼写，或改用 ExecuteWithOutput<T>()（取第一个）。");
        }

        /// <summary>参数名比较：忽略大小写与前缀（<c>@</c> / <c>:</c> / <c>?</c> / <c>$</c>）。</summary>
        private static bool NameEquals(string left, string right)
        {
            return string.Equals(TrimPrefix(left), TrimPrefix(right), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>去掉占位符前缀。</summary>
        private static string TrimPrefix(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return name;
            }

            return name[0] == '@' || name[0] == ':' || name[0] == '?' || name[0] == '$'
                ? name.Substring(1)
                : name;
        }

        /// <summary>
        /// 两个出口的共同前半段：能力位门禁 + 执行 + OUT 值回写。
        /// <para>
        /// ★ 抽出来只为「一处写法」（P37）：<c>ExecuteWithOutput&lt;T&gt;()</c> 与按名重载
        /// 必须走完全相同的门禁与回写，否则又是一件事两个出口。
        /// </para>
        /// </summary>
        private void ExecuteCore()
        {
            if (!SupportsProcOutParameter)
            {
                throw new NotSupportedException(
                    "当前方言 " + _context.Dialect.Name + " 不支持存储过程 OUT 参数"
                    + "（仅 SQL Server / Oracle / PG 11+ 支持；MySQL 需三条语句，语义不齐）。",
                    "存储过程 OUT 参数",
                    _context.Dialect.Name,
                    null);
            }

            using (DbCommand command = BuildCommand())
            {
                command.ExecuteNonQuery();

                // ★ D227：输出值必须经同一处回写（DBNull → null 的归一也在这里）。
                //   此前是从 builder 自己持有的 DbParameter 上读 —— 那条路既拿不到值（没有 DbType/Size），
                //   也把 DBNull 归一漏在了外面。
                OutputParameterReader.WriteBack(_specs.ToArray(), command);
            }
        }

        /// <summary>已声明参数的摘要（用于报错：让用户看到到底声明了哪些）。</summary>
        private string DescribeSpecs()
        {
            if (_specs.Count == 0)
            {
                return "（无）";
            }

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < _specs.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append("、");
                }

                sb.Append(_specs[i].Name).Append('[').Append(_specs[i].Direction).Append(']');
            }

            return sb.ToString();
        }

        /// <summary>
        /// 当前方言是否支持存储过程 OUT/INOUT 参数。
        /// <para>
        /// 读能力位 <see cref="DialectCapabilities.SupportsProcOutParameter"/>，
        /// <b>不再硬编码方言名字符串</b>（V32 前是 <c>name == "SqlServer" || name == "Oracle" || name == "PostgreSql"</c>，
        /// 与 <see cref="DialectCapabilities.SupportsOutput"/> 同名却语义无关 —— 一个是
        /// 「语句级 OUTPUT 子句」，一个是「存储过程参数方向」，是真实的误导源）。
        /// </para>
        /// </summary>
        private bool SupportsProcOutParameter
        {
            get { return _context.Dialect.Capabilities.SupportsProcOutParameter; }
        }

        /// <summary>
        /// 门禁：当前方言<b>有没有存储过程</b>（D212 起读能力位，不再比方言名字符串）。
        /// </summary>
        private void ThrowIfUnsupported()
        {
            if (_context.Dialect.Capabilities.SupportsStoredProcedure)
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + _context.Dialect.Name + " 没有存储过程。请改用原生 SQL 查询（db.Ado.SqlQuery<T>）。",
                "存储过程",
                _context.Dialect.Name,
                null);
        }

        // ───────────────────────────── 参数构造 ─────────────────────────────

        private ProcBuilder OutCore(string name, Type clrType, int? size)
        {
            Type effective = Nullable.GetUnderlyingType(clrType) ?? clrType;

            // 变长类型的输出参数必须给 Size：驱动按它分配输出缓冲区，不给就按 0 处理。
            // SQL Server 在绑参阶段直接抛「Size 属性具有无效大小值 0」；
            // Oracle 更糟 —— 过程体里写值时就 ORA-06502「字符串缓冲区太小」。
            if ((effective == typeof(string) || effective == typeof(byte[])) && !size.HasValue)
            {
                throw new NotSupportedException(
                    "存储过程输出参数「" + name + "」是" + (effective == typeof(string) ? "字符串" : "字节数组")
                    + "，必须给出 size：驱动用 Size 分配输出缓冲区，不给就按 0 处理 —— "
                    + "SQL Server 会在绑参阶段直接抛「Size 属性具有无效大小值 0」，"
                    + "Oracle 则在过程体写值时抛 ORA-06502（字符串缓冲区太小）。"
                    + "没有安全默认值：SQL Server 接受 Size=-1（等于 MAX），Oracle 会抛 ArgumentOutOfRangeException。"
                    + "两条出路：① 用 Out<" + effective.Name + ">(名字, size) 给出实际长度；"
                    + "② 若确实不确定长度，改用 InOut 或把结果放进结果集（Query<T>）。",
                    "存储过程 OUT 参数",
                    _context.Dialect.Name,
                    null);
            }

            DbType? dbType = ToDbType(effective);
            if (!dbType.HasValue)
            {
                throw new NotSupportedException(
                    "存储过程输出参数「" + name + "」的类型 " + effective.Name
                    + " 映射不到公共 DbType，无法告诉驱动输出缓冲区的形态。"
                    + "两条出路：① 改用 Out(名字, DbType.…, size) 显式声明；"
                    + "② 若它其实是字符串/二进制，按对应类型 + 长度声明。",
                    "存储过程 OUT 参数",
                    _context.Dialect.Name,
                    null);
            }

            _specs.Add(new ParameterSpec(
                FullName(name),
                null,
                dbType,
                size,
                null,
                null,
                ParameterDirection.Output,
                null,
                effective));

            return this;
        }

        private ProcBuilder InOutCore(string name, object value, DbType? dbType, int? size)
        {
            Type clrType = value == null ? null : value.GetType();
            Type effective = clrType == null ? null : (Nullable.GetUnderlyingType(clrType) ?? clrType);

            DbType? declared = dbType;
            if (!declared.HasValue && effective != null)
            {
                declared = ToDbType(effective);
            }

            if (!declared.HasValue)
            {
                throw new NotSupportedException(
                    "存储过程输入输出参数「" + name + "」无法确定类型："
                    + (value == null
                        ? "值为 null 时没有运行时类型可看。"
                        : "类型 " + effective.Name + " 映射不到公共 DbType。")
                    + "两条出路：① 用 InOut(名字, 值, DbType.…) 显式声明；② 换成纯 Out<T> + 另传一个输入参数。",
                    "存储过程 INOUT 参数",
                    _context.Dialect.Name,
                    null);
            }

            if ((effective == typeof(string) || effective == typeof(byte[])) && !size.HasValue)
            {
                throw new NotSupportedException(
                    "存储过程输入输出参数「" + name + "」是"
                    + (effective == typeof(string) ? "字符串" : "字节数组") + "，必须给出 size："
                    + "输入输出参数的缓冲区也按 Size 分配，不给同样是「拿不到值」。"
                    + "请用 InOut(名字, 值, size) 或 InOut(名字, 值, DbType.…, size)。",
                    "存储过程 INOUT 参数",
                    _context.Dialect.Name,
                    null);
            }

            _specs.Add(new ParameterSpec(
                FullName(name),
                value,
                declared,
                size,
                null,
                null,
                ParameterDirection.InputOutput,
                null,
                effective));

            return this;
        }

        /// <summary>参数名统一成本方言的前缀形态（<c>@</c> / <c>:</c>）。</summary>
        private string FullName(string name)
        {
            if (name == null)
            {
                throw new ArgumentNullException("name");
            }

            return _context.Dialect.ParameterPrefix + name.TrimStart('@', ':');
        }

        /// <summary>
        /// CLR 类型 → 公共 <see cref="DbType"/>（<b>只覆盖能确定形态的常见类型</b>）。
        /// <para>
        /// 为什么需要这张表：输出参数没有值可供 ADO.NET 推断，而公共 <c>DbType</c> 是
        /// 「驱动该分配多大的输出缓冲区」的唯一依据。映射不到就<b>构建期抛</b>并指路
        /// <c>Out(name, DbType)</c> —— 不猜。
        /// </para>
        /// <para>
        /// ★ 本表只在本类内部使用，不是第二个「类型映射真相源」：
        /// 真正的方言适配仍由 <see cref="ParameterBinder.Resolve"/> 在
        /// <c>CommandFactory.CreateParameter</c> 里完成（例如 <c>TimeSpan</c> 在 PG 上是 interval）。
        /// </para>
        /// </summary>
        private static DbType? ToDbType(Type type)
        {
            if (type == typeof(bool)) { return DbType.Boolean; }
            if (type == typeof(byte)) { return DbType.Byte; }
            if (type == typeof(short)) { return DbType.Int16; }
            if (type == typeof(int)) { return DbType.Int32; }
            if (type == typeof(long)) { return DbType.Int64; }
            if (type == typeof(float)) { return DbType.Single; }
            if (type == typeof(double)) { return DbType.Double; }
            if (type == typeof(decimal)) { return DbType.Decimal; }
            if (type == typeof(DateTime)) { return DbType.DateTime; }
            if (type == typeof(DateTimeOffset)) { return DbType.DateTimeOffset; }

            // ★ <b>TimeSpan 不能映射成 DbType.Time</b>（D307 / B15）：<c>DbType.Time</c> 是
            //   <b>时刻语义</b>（00:00–23:59），而本库 DML 侧的 <c>TimeSpan</c> 默认载体是
            //   <b>时长</b>（SS / SQLite 存 ticks、PG 存 interval、Oracle 存 INTERVAL DAY TO SECOND、
            //   MySQL 存 time(6)）。
            //   映射成 <c>Time</c> 会走进 <c>ParameterBinder.ResolveTimeSpan</c> 的那条守卫 ——
            //   PG / Oracle 直接抛「请去掉 [Column(StoreTimeSpanAsTime = true)]」，
            //   <b>而存储过程参数根本没有那个特性入口</b>，报文指向一条用户走不通的路；
            //   SQL Server 则不抛，但 OUT 绑成 <c>time</c>，与同一过程的 <c>In("@ts", ts)</c>
            //   （按 ticks 绑 bigint）**同一个 CLR 类型、两种 SQL 类型**。
            //   用 <c>Int64</c> 作中立声明：<see cref="ParameterBinder"/> 见到
            //   <c>clrType = TimeSpan</c> 会按方言换成真正的载体（PG interval / Oracle IntervalDS …）。
            if (type == typeof(TimeSpan)) { return DbType.Int64; }
            if (type == typeof(Guid)) { return DbType.Guid; }
            if (type == typeof(string)) { return DbType.String; }
            if (type == typeof(byte[])) { return DbType.Binary; }
            return null;
        }

        private DbCommand BuildCommand()
        {
            // ★ B47 / D325：<b>这里有意不拦 <c>UseSlaver()</c></b>。
            //   理由：存储过程<b>不能</b>从调用形态判断读还是写 —— 只读报表过程读副本是
            //   合理且已有用例钉住的语义（<c>UseSlaver_Ado_Proc_必须走副本</c>）。
            //   在出口层按「可能是写」拦掉，等于把一条正确用法废掉（实测：拦上之后该用例直接红）。
            //   ⇒ 存储过程的路由由调用方负责：要写请显式 <c>UseMaster()</c>，不写覆盖时默认走主库。
            //   这与 Ado.ExecuteSql / ExecuteNonQuery 不同 —— 那两个的语义<b>就是</b>写。
            DbCommand command = _context.CreateCommand(
                _name, null, CommandType.StoredProcedure, SqlStatementKind.Procedure,
                false, _routeOverride);

            if (_commandTimeout > 0)
            {
                command.CommandTimeout = _commandTimeout;
            }

            for (int i = 0; i < _specs.Count; i++)
            {
                // ★ B22 / D312：<b>空串门禁</b>。存储过程 IN 参数同样是「用户给的值」，
                //   与 Ado（<c>WaahDBLContext.AddRawParameter</c>）是**两个出口**，必须各挂一次
                //   —— 本类走的是 <c>CommandFactory.CreateParameter</c>，不经过那条。
                //   不能挂进 <c>CommandFactory.CreateParameter</c>：那个也被**查询**参数用，
                //   `Coalesce(x.Barcode, string.Empty)` 会被误伤（实测真库用例变红）。
                //   OUT 方向的 Value 是 null ⇒ 放行。
                EmptyStringWriteGuard.RequireValue(
                    _context.Dialect, "存储过程参数", _specs[i].Name, _specs[i].Value);

                // 与普通语句共用同一处「规格 → DbParameter」翻译（D227）。
                command.Parameters.Add(CommandFactory.CreateParameter(command, _specs[i], _context.Dialect));
            }

            // D189：加完参数后再问方言「要不要按名绑定」。存储过程的命令文本是过程名、
            // 不含占位符，所以 Oracle 的判据（同一参数名在文本里出现两次）不会触发 ——
            // 维持「按位置绑定」，与 D189 之前的行为一致，但收在同一处。
            IBindByNameDialect bindByName = _context.Dialect as IBindByNameDialect;
            if (bindByName != null)
            {
                bindByName.ConfigureParameterBinding(command);
            }

            // ★ <b>参数预算守卫在这里补一次</b>（P44）。<c>CreateCommand</c> 里那道守卫拿的是
            //   调用方传进去的参数清单，而存储过程的参数是<b>建完命令才挂上</b>的（逐个
            //   <c>command.Parameters.Add</c>）⇒ 那条路径看到的个数恒为 0 ⇒ 守卫永不触发，
            //   用户拿到的仍是驱动那句 too many parameters。
            //   判据与报错文案仍只有一份（<c>EnsureParameterCountWithinStatement</c>），
            //   这里只是**在参数真的存在之后**再问一次。
            _context.EnsureParameterCountWithinStatement(
                command.Parameters.Count, "存储过程参数清单");

            return command;
        }
    }
}
