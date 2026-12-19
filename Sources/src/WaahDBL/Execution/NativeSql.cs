using System;
using System.Collections.Generic;
using System.Data;
using System.Text;
using System.Data.Common;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using WaahDBL.Materialize;
using WaahDBL.Metadata;

namespace WaahDBL.Execution
{    /// <summary>
    /// 原生 SQL 与存储过程的执行引擎（主计划 §5.6）。
    /// <para>
    /// 挂在 <see cref="WaahDBLContext"/> 上的实例方法族的内部实现——共享同一连接与事务。
    /// 不生成 SQL 文本，只做「参数绑定 + 结果集反射映射」的薄封装；
    /// 存储过程走 provider 的 <c>CommandType.StoredProcedure</c>（5 库的 EXEC/CALL/匿名块差异由 provider 消化）。
    /// </para>
    /// </summary>
    internal static class NativeSql
    {
        /// <summary>
        /// 把参数对象（匿名类型 / Dictionary / 具名对象）解析成 参数名 → 值。
        /// 参数名统一去 <c>@</c> / <c>:</c> 前缀，键用裸名。
        /// </summary>
        internal static Dictionary<string, object> ResolveParameters(object parameters)
        {
            Dictionary<string, Type> ignored;
            return ResolveParameters(parameters, out ignored);
        }

        /// <summary>
        /// 与 <see cref="ResolveParameters(object)"/> 相同，额外给出<b>每个参数在调用方类型上的静态类型</b>
        /// （匿名对象 / 具名对象的属性类型；字典与集合无此信息，对应项不进字典）。
        /// <para>
        /// <b>为什么必须带出来</b>（P43）：<c>SqlQuery("… (@n IS NULL OR name = @n)", new { n = (string)null })</c>
        /// 里的 <c>n</c> 值是 <c>null</c>（没有运行时类型可看），而它的静态类型 <c>string</c>
        /// 就在被反射的属性上。丢掉它 ⇒ 这个参数以<b>无类型</b>出库 ⇒ PostgreSQL 直接
        /// <c>42P08 could not determine data type of parameter</c>。
        /// 更糟的是语义完全相同的另一个入口（<c>Sql.Param&lt;string&gt;(…)</c>）能跑通 ——
        /// 「同语义两入口行为不一致」是最难被用户理解的一类缺陷。
        /// </para>
        /// </summary>
        /// <param name="parameters">参数载体（可为 null）。</param>
        /// <param name="declaredTypes">参数名 → 静态类型（可能不含某项 = 未知）。</param>
        /// <returns>参数名 → 值。</returns>
        internal static Dictionary<string, object> ResolveParameters(
            object parameters, out Dictionary<string, Type> declaredTypes)
        {
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            declaredTypes = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

            if (parameters == null)
            {
                return result;
            }

            IDictionary<string, object> dictionary = parameters as IDictionary<string, object>;
            if (dictionary != null)
            {
                foreach (KeyValuePair<string, object> pair in dictionary)
                {
                    // 字典只有 object 这一层静态类型，等于没有 —— 有意不记（免得把
                    // 「未知」伪装成「object 类型」，反倒让绑定层以为拿到了线索）。
                    result[StripPrefix(pair.Key)] = pair.Value;
                }

                return result;
            }

            // 匿名对象 / 具名对象：反射取 public 属性（**连属性类型一起取**）。
            PropertyInfo[] props = parameters.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < props.Length; i++)
            {
                string name = StripPrefix(props[i].Name);
                result[name] = props[i].GetValue(parameters, null);

                Type propertyType = props[i].PropertyType;
                // object 声明等于「调用方自己也不知道」：不记，与字典分支同口径。
                if (propertyType != typeof(object))
                {
                    declaredTypes[name] = propertyType;
                }
            }

            return result;
        }

        private static string StripPrefix(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return name;
            }

            char c = name[0];
            if (c == '@' || c == ':')
            {
                return name.Substring(1);
            }

            return name;
        }

        /// <summary>
        /// 把 SQL 里的 <c>@name</c> 占位符按方言翻译（Oracle → <c>:name</c>，其余原样）。
        /// </summary>
        internal static string TranslatePlaceholders(string sql, IDialect dialect)
        {
            if (dialect.ParameterPrefix == "@")
            {
                return sql;  // 原样，@ 是多数库的前缀。
            }

            // ★ 只翻「占位符」，不碰字面量（P37）：此前是整句 Replace("@", ":")，
            //   连字符串里的 @ 一起换 —— 'user@example.com' 会变成 'user:example.com'，**静默改数据**。
            //   这里按 SQL 词法扫描：字符串 / 引用标识符 / 注释整段照抄。
            if (sql.IndexOf('@') < 0)
            {
                return sql;
            }

            StringBuilder sb = new StringBuilder(sql.Length + 8);

            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];

                if (c == '\'' || c == '"' || c == '`')
                {
                    int end = SkipQuoted(sql, i, c);
                    sb.Append(sql, i, end - i);
                    i = end - 1;
                    continue;
                }

                if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    int end = sql.IndexOf('\n', i);
                    if (end < 0)
                    {
                        end = sql.Length;
                    }

                    sb.Append(sql, i, end - i);
                    i = end - 1;
                    continue;
                }

                if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? sql.Length : end + 2;
                    sb.Append(sql, i, end - i);
                    i = end - 1;
                    continue;
                }

                // 只有「@ + 标识符起首字符」才是占位符；@@（SQL Server 全局变量）不算。
                if (c == '@'
                    && (i == 0 || sql[i - 1] != '@')
                    && i + 1 < sql.Length
                    && IsParameterNameStart(sql[i + 1]))
                {
                    sb.Append(dialect.ParameterPrefix);
                    continue;
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        /// <summary>占位符名的起首字符（字母或下划线）；数字起首不算，避免误伤 <c>@1</c> 这类怪写法。</summary>
        private static bool IsParameterNameStart(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';
        }

        /// <summary>跳过一段被 <paramref name="quote"/> 包围的内容，返回其后的下标（含结束引号）。</summary>
        private static int SkipQuoted(string sql, int start, char quote)
        {
            int i = start + 1;

            while (i < sql.Length)
            {
                if (sql[i] == quote)
                {
                    // 双写即转义（'' / "" / ``）—— 跳过两个继续
                    if (i + 1 < sql.Length && sql[i + 1] == quote)
                    {
                        i += 2;
                        continue;
                    }

                    return i + 1;
                }

                i++;
            }

            return sql.Length;   // 未闭合：吃到末尾（构造期就会报 SQL 语法错，不在这里猜）
        }

        /// <summary>
        /// 把驱动原值转成属性值：<b>与 <c>ColumnInfo.ToModelValue</c> 逐句相同</b>（P37）。
        /// </summary>
        /// <param name="raw">驱动返回的原值。</param>
        /// <param name="converter">该属性声明的转换器（可空）。</param>
        /// <param name="clrType">属性类型。</param>
        /// <returns>可赋给属性的值。</returns>
        private static object ToModelValue(object raw, IValueConverter converter, Type clrType)
        {
            if (converter == null)
            {
                return EntityReader.CoerceScalar(raw, clrType);
            }

            if (raw == null || raw == DBNull.Value)
            {
                return null;
            }

            object normalized = EntityReader.CoerceScalar(raw, converter.ProviderType);
            return converter.ToModel(normalized);
        }

        /// <summary>
        /// 反射映射：按<b>列名</b>（忽略大小写）把 DataReader 当前行物化为 <typeparamref name="T"/>。
        /// <para>
        /// <b>列与可写属性必须双向覆盖</b>（D196）：
        /// ① 多列（SQL 返回了但实体没有对应属性）⇒ 抛；
        /// ② <b>少列</b>（实体有可写属性但结果集没给）⇒ 也抛。
        /// </para>
        /// <para>
        /// 为什么少列也要抛：反射物化只会写读到的列，缺列的属性会<b>静默保持</b> <c>default</c>
        /// （0 / null / 0001-01-01）—— 一个「看起来正常」的对象把错误值带进业务逻辑，
        /// 这是本库禁止的静默降级。确实只取部分列时有三条明路：补 SELECT、用手动映射重载、
        /// 或把 DTO 收窄到只含这些列（不参与映射的属性可标 <c>[Column(IsIgnore = true)]</c>）。
        /// </para>
        /// </summary>
        /// <param name="reader">数据读取器（已定位到当前行）。</param>
        /// <param name="dialectName">
        /// 方言名（仅用于 NULL 守卫的错误消息）；无上下文时传 <c>null</c>。
        /// </param>
        /// <param name="mode">
        /// 覆盖策略（D199）：<see cref="SqlMappingMode.Strict"/>（默认，多列/少列都抛）或
        /// <see cref="SqlMappingMode.Partial"/>（只填对得上的列，缺列留 default、多列忽略）。
        /// </param>
        internal static T MapByReflection<T>(
            DbDataReader reader, string dialectName = null, SqlMappingMode mode = SqlMappingMode.Strict)
        {
            T result = Activator.CreateInstance<T>();

            PropertyInfo[] props = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);

            // 每个属性的「有效列名」与「值转换器」（P37）—— 与实体映射同口径：
            //   · 列名：[Column(Name = "…")] 优先，否则属性名。
            //     此前只比属性名 ⇒ 标了 Name 的实体（如 [Column(Name = "lot_no")]）在原生 SQL 上
            //     永远对不上：Strict 模式报"少列"、Partial 模式静默留 default。
            //   · 转换器：与 ColumnInfo.ToModelValue 一致（先按 ProviderType 归一，再 ToModel），
            //     否则同一列走实体查询与走原生 SQL 会得到两种值。
            string[] effectiveNames = new string[props.Length];
            IValueConverter[] converters = new IValueConverter[props.Length];

            // 必须被结果集覆盖的属性：可写、非索引器、未被 [Column(IsIgnore)] 排除。
            List<PropertyInfo> required = new List<PropertyInfo>(props.Length);
            for (int p = 0; p < props.Length; p++)
            {
                if (!props[p].CanWrite || props[p].GetIndexParameters().Length > 0)
                {
                    effectiveNames[p] = null;
                    continue;
                }

                ColumnAttribute column = (ColumnAttribute)Attribute.GetCustomAttribute(
                    props[p], typeof(ColumnAttribute), false);
                if (column != null && column.IsIgnore)
                {
                    effectiveNames[p] = null;
                    continue;
                }

                effectiveNames[p] = column != null && !string.IsNullOrEmpty(column.Name)
                    ? column.Name
                    : props[p].Name;
                converters[p] = ValueConverterCache.Get(props[p]);

                required.Add(props[p]);
            }

            List<string> unmapped = new List<string>();
            System.Collections.Generic.HashSet<string> filled =
                new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < reader.FieldCount; i++)
            {
                string columnName = reader.GetName(i);

                PropertyInfo matched = null;
                int matchedIndex = -1;
                for (int p = 0; p < props.Length; p++)
                {
                    // ★ 用「有效列名」比（P37）：[Column(Name)] 与属性名不同名时，后者永远匹配不上。
                    if (effectiveNames[p] != null
                        && props[p].CanWrite
                        && string.Equals(effectiveNames[p], columnName, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = props[p];
                        matchedIndex = p;
                        break;
                    }
                }

                if (matched == null)
                {
                    unmapped.Add(columnName);
                    continue;
                }

                filled.Add(matched.Name);

                if (reader.IsDBNull(i))
                {
                    // ★ P32 守卫：原先直接 matched.SetValue(result, null) ——
                    //   对非空值类型属性，反射会把 null 静默转成 default(T)（0 / false / 0001-01-01），
                    //   与 EntityReader.ReadOne / ProjectionBuilder.ReadOne 是同一个缺陷（P27 漏了这一处）。
                    //   本方法是「按列名」映射，没有投影列表可按下标定位 ⇒ node 与 itemIndex 传 null / -1，
                    //   错误消息只报「属性名 + 目标类型」，不报列别名（拿不到）。
                    OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                        null, -1, matched.Name, matched.PropertyType, dialectName);

                    matched.SetValue(result, null, null);
                }
                else
                {
                    object raw = reader.GetValue(i);
                    matched.SetValue(result, ToModelValue(raw, converters[matchedIndex], matched.PropertyType), null);
                }
            }

            if (mode == SqlMappingMode.Strict && unmapped.Count > 0)
            {
                throw new TypeMappingException(
                    "原生 SQL 结果集中有 " + unmapped.Count + " 列未映射到类型 "
                    + typeof(T).Name + " 的可写属性：" + string.Join(", ", unmapped)
                    + "。请改用手动映射（SqlQuery<T>(sql, param, mapper)）或给实体补上对应属性；"
                    + "确实只关心其中几列 ⇒ 显式传 SqlMappingMode.Partial 忽略多余列。",
                    typeof(T),
                    unmapped.ToArray());
            }

            // ★ D196：少列 ⇒ 抛（与多列对称）。缺列会被静默留成 default，见方法注释。
            List<string> missing = new List<string>();
            for (int p = 0; p < required.Count; p++)
            {
                if (!filled.Contains(required[p].Name))
                {
                    missing.Add(required[p].Name);
                }
            }

            if (mode == SqlMappingMode.Strict && missing.Count > 0)
            {
                throw new TypeMappingException(
                    "原生 SQL 结果集只覆盖了类型 " + typeof(T).Name + " 的部分可写属性，缺少："
                    + string.Join(", ", missing)
                    + "。少列会让这些属性静默保持 default（0 / null / 0001-01-01），本库不做这种静默降级。"
                    + "四条出路：① 把缺失列补进 SELECT；② 改用手动映射（SqlQuery<T>(sql, param, mapper)）；"
                    + "③ 让 " + typeof(T).Name + " 只含查询实际返回的列（不参与映射的属性标 [Column(IsIgnore = true)]）；"
                    + "④ 确实要部分映射 ⇒ 显式传 SqlMappingMode.Partial（库不再替你检查覆盖）。",
                    typeof(T),
                    missing.ToArray());
            }

            return result;
        }

        /// <summary>
        /// 执行查询并物化列表。
        /// </summary>
        internal static List<T> Query<T>(
            WaahDBLContext context,
            string sql,
            object parameters,
            Func<DbDataReader, T> mapper,
            CommandType commandType,
            SqlMappingMode mode = SqlMappingMode.Strict,
            RouteOverride routeOverride = null)
        {
            using (DbCommand command = BuildCommand(context, sql, parameters, commandType, routeOverride))
            using (DbDataReader reader = command.ExecuteReader())
            {
                List<T> list = new List<T>();
                while (reader.Read())
                {
                    list.Add(mapper == null
                        ? MapByReflection<T>(reader, context.Dialect.Name, mode)
                        : mapper(reader));
                }

                return list;
            }
        }

        /// <summary>
        /// 异步执行查询并物化列表。
        /// </summary>
        internal static async Task<List<T>> QueryAsync<T>(
            WaahDBLContext context,
            string sql,
            object parameters,
            Func<DbDataReader, T> mapper,
            CommandType commandType,
            CancellationToken cancellationToken,
            SqlMappingMode mode = SqlMappingMode.Strict,
            RouteOverride routeOverride = null)
        {
            using (DbCommand command = BuildCommand(context, sql, parameters, commandType, routeOverride))
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                List<T> list = new List<T>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    list.Add(mapper == null
                        ? MapByReflection<T>(reader, context.Dialect.Name, mode)
                        : mapper(reader));
                }

                return list;
            }
        }

        /// <summary>
        /// 执行非查询，返回影响行数。
        /// </summary>
        internal static int Execute(
            WaahDBLContext context,
            string sql,
            object parameters,
            CommandType commandType,
            RouteOverride routeOverride = null)
        {
            using (DbCommand command = BuildCommand(context, sql, parameters, commandType, routeOverride))
            {
                return command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 异步执行非查询。
        /// </summary>
        internal static async Task<int> ExecuteAsync(
            WaahDBLContext context,
            string sql,
            object parameters,
            CommandType commandType,
            CancellationToken cancellationToken,
            RouteOverride routeOverride = null)
        {
            using (DbCommand command = BuildCommand(context, sql, parameters, commandType, routeOverride))
            {
                return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 执行并取标量。
        /// </summary>
        internal static T Scalar<T>(
            WaahDBLContext context,
            string sql,
            object parameters,
            CommandType commandType,
            RouteOverride routeOverride = null)
        {
            using (DbCommand command = BuildCommand(context, sql, parameters, commandType, routeOverride))
            {
                object raw = command.ExecuteScalar();
                if (raw == null || raw == DBNull.Value)
                {
                    // ★ P27 守卫：SqlScalar 读到 NULL 且目标是非空值类型 ⇒ 抛。
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        raw, typeof(T), "SqlScalar", context.Dialect.Name);

                    return default(T);
                }

                return (T)EntityReader.CoerceScalar(raw, typeof(T));
            }
        }

        /// <summary>
        /// 异步执行并取标量。
        /// </summary>
        internal static async Task<T> ScalarAsync<T>(
            WaahDBLContext context,
            string sql,
            object parameters,
            CommandType commandType,
            CancellationToken cancellationToken,
            RouteOverride routeOverride = null)
        {
            using (DbCommand command = BuildCommand(context, sql, parameters, commandType, routeOverride))
            {
                object raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (raw == null || raw == DBNull.Value)
                {
                    // ★ P27 守卫：与同步版一致。
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        raw, typeof(T), "SqlScalarAsync", context.Dialect.Name);

                    return default(T);
                }

                return (T)EntityReader.CoerceScalar(raw, typeof(T));
            }
        }

        /// <summary>
        /// 构建命令：占位符翻译 + 参数绑定 + 命令类型 + 超时。
        /// </summary>
        internal static DbCommand BuildCommand(
            WaahDBLContext context,
            string sql,
            object parameters,
            CommandType commandType,
            RouteOverride routeOverride = null)
        {
            if (sql == null)
            {
                throw new ArgumentNullException("sql");
            }

            string translated = TranslatePlaceholders(sql, context.Dialect);

            Dictionary<string, Type> declaredTypes;
            Dictionary<string, object> resolved = ResolveParameters(parameters, out declaredTypes);

            // 转成 ParameterSpec 交给 context.CreateCommand（自动挂事务）。
            List<ParameterSpec> specs = new List<ParameterSpec>(resolved.Count);
            foreach (KeyValuePair<string, object> pair in resolved)
            {
                // 参数名补回方言前缀。
                string fullName = context.Dialect.ParameterPrefix + pair.Key;

                Type declaredType;
                if (!declaredTypes.TryGetValue(pair.Key, out declaredType))
                {
                    declaredType = null;
                }

                // ★ 第 7 参（声明时的 CLR 类型）必须带（P43）：值为 null 时它是**唯一**的类型线索，
                //   不带就是无类型参数出库（PG 42P08）。见 ResolveParameters 的重载说明。
                specs.Add(new ParameterSpec(fullName, pair.Value, null, null, null, null, declaredType));
            }

            DbCommand command = context.CreateCommand(
                translated, specs, commandType, SqlStatementKind.Unknown, false, routeOverride);
            return command;
        }
    }
}
