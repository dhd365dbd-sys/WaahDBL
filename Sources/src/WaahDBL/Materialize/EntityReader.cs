using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Metadata;

namespace WaahDBL.Materialize
{
    /// <summary>
    /// 数据读取器 → 实体（阶段⑥物化）。
    /// <para>
    /// <b>按列序号取值，不按列名</b>：序号与 <see cref="TableInfo.Columns"/> 的顺序同源
    /// （都源自 <c>QueryBuilder.BuildDefaultProjection</c>）。按列名取值会引入一次字符串匹配、
    /// 且在列名大小写敏感/被别名的库上行为不一致。
    /// </para>
    /// </summary>
    internal static class EntityReader
    {
        internal static List<T> ReadList<T>(DbDataReader reader, TableInfo table) where T : class
        {
            return ReadRows<T>(reader, table, int.MaxValue);
        }

        /// <summary>
        /// 最多读 <paramref name="maxRows"/> 行 —— <c>First</c> / <c>Single</c> 族的执行核心。
        /// <para>
        /// <b>为什么需要它</b>：这些终态此前一律走 <c>ToList()</c> —— 只为取第一行却把整表拉进
        /// 内存（<c>Single</c> 为了判「是否多于一行」，也只需要 2 行）。SQL 侧已经用
        /// <c>Take(1)</c> / <c>Take(2)</c> 限行（SQL Server 出 <c>TOP (n)</c>，其余出
        /// <c>LIMIT n</c> / <c>FETCH FIRST n ROWS ONLY</c>），这里再按同一上限停读，
        /// 两边一致、不依赖驱动是否提前收尾。
        /// </para>
        /// </summary>
        /// <param name="reader">已打开的读器。</param>
        /// <param name="table">目标实体的列映射。</param>
        /// <param name="maxRows">最大读取行数（<c>int.MaxValue</c> = 不限，等价原 <c>ReadList</c>）。</param>
        internal static List<T> ReadRows<T>(DbDataReader reader, TableInfo table, int maxRows) where T : class
        {
            List<T> list = new List<T>();

            while (list.Count < maxRows && reader.Read())
            {
                list.Add(ReadCurrent<T>(reader, table));
            }

            return list;
        }

        /// <summary>异步版 <see cref="ReadRows{T}"/>（同一上限、同一停读语义）。</summary>
        internal static async Task<List<T>> ReadRowsAsync<T>(
            DbDataReader reader, TableInfo table, int maxRows, CancellationToken cancellationToken) where T : class
        {
            List<T> list = new List<T>();

            while (list.Count < maxRows
                && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                list.Add(ReadCurrent<T>(reader, table));
            }

            return list;
        }

        /// <summary>
        /// <b>只物化当前行</b>（读器已定位在目标行上）—— 流式出口的逐行入口。
        /// <para>
        /// 与 <see cref="ReadRows{T}"/> 的关系：那个是「读到列表」，本方法是「读一行」。
        /// 流式出口不能走列表（那正是要避免的内存），故把逐行物化单独暴露出来；
        /// 两条路径共用同一段反射赋值逻辑，不存在第二套映射规则。
        /// </para>
        /// </summary>
        internal static T ReadCurrent<T>(DbDataReader reader, TableInfo table) where T : class
        {
            // ⚠️ 要求实体有 public 无参构造函数。若实体是"仅构造函数赋值"的形态（DDD 风格），
            //    这里会抛 MissingMethodException。届时需要扩展为"构造函数参数匹配"策略，
            //    但那属于新能力，须先拍板而非自行加入。
            T entity = Activator.CreateInstance<T>();

            for (int i = 0; i < table.Columns.Count; i++)
            {
                ColumnInfo column = table.Columns[i];

                if (reader.IsDBNull(i))
                {
                    // ★ P26 守卫：NULL → 非空值类型属性 ⇒ 抛，不让它静默保持 default(T)。
                    //   此前这里的 continue 会把 NULL 变成 0 / 0001-01-01 / false，
                    //   那是能进业务判断的假数据（详见 OuterJoinNullGuard 的定责说明）。
                    OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                        null,
                        i,
                        column.Property.Name,
                        column.ClrType,
                        null);

                    continue;
                }

                object raw = reader.GetValue(i);

                // ★ 值转换器（D289）必须在 Coerce **之前**：
                //   Coerce 是"按目标类型强转"，遇到"库里是 'A'、属性是枚举"它会直接抛
                //   （Enum.ToObject 只接受整型）。转换器的输出已经是属性类型的值。
                //   这里不传 null（上面 IsDBNull 已 continue），与 EF Core 的约定一致。
                object value = column.ToModelValue(raw);

                // ★ 走编译好的写入委托（D284）：SetValue 约 17ns/次，委托约 3ns（5.7x）。
                //   物化是「每行 × 每列」的最内层循环，百万行 × 10 列 = 一千万次。
                column.Setter(entity, value);
            }

            return entity;
        }

        /// <summary>
        /// 把标量查询返回的原始值转成目标 CLR 类型（供 ToScalar 等单值出口复用）。
        /// </summary>
        internal static object CoerceScalar(object raw, Type targetType)
        {
            return Coerce(raw, targetType);
        }

        /// <summary>
        /// 把驱动返回的原始值转成目标 CLR 类型。
        /// <para>
        /// <b>已覆盖的形态</b>（都在下面这段代码里，别再当成缺口）：驱动以 <b>text</b> 返回时的
        /// <c>DateTime</c> / <c>Guid</c> / <c>TimeSpan</c> / <c>DateTimeOffset</c> / <c>DateOnly</c> / <c>TimeOnly</c>
        /// （SQLite 没有原生日期类型，日期与唯一标识落库就是 TEXT）；<c>TimeSpan</c> 的 ticks / interval 载体；
        /// <c>DateTimeOffset</c> 的无时区载体（<c>Unspecified</c> 约定为 UTC，见 D180）；
        /// 以及 <c>uint</c> 的越界显式抛（D184）。
        /// </para>
        /// <para>
        /// <b>无符号整数</b>：<c>uint</c> 与 <c>ulong</c> 都有专门的越界分支（报错带范围与两种改法）——
        /// <c>uint</c> 的载体是 <c>long</c>（D184），<c>ulong</c> 的载体是 <c>decimal(20,0)</c>（P37，
        /// 因为 <c>ulong.MaxValue</c> 装不进 <c>long</c>）。
        /// <c>ushort</c> / <c>sbyte</c> 仍<b>不在</b>列类型白名单（<see cref="Metadata.TypeRegistry"/> 的 Map），
        /// 属属性一标上就在映射期被拒的形态 —— 没有读回分支不是遗漏，是那段代码永远走不到。
        /// </para>
        /// <para>
        /// <b>记档（暂不处理，不是缺陷）</b>：<c>Guid</c> 只有「text 载体」一条读回分支，
        /// <b>没有 <c>byte[]</c> 载体</b>。现行五方言的 Guid 存储约定都到不了那里
        /// （Oracle <c>Varchar2</c>、SQLite TEXT、SQL Server / PG / MySQL 原生唯一标识类型），
        /// 所以今天怎么写都走不到这个缺口。将来若引入「BINARY(16)」约定，
        /// 物化期会抛 <c>InvalidCastException</c>（<b>不是</b>静默错值）—— 届时在这里补一条
        /// <c>raw is byte[]</c> 分支即可（<c>new Guid(bytes)</c>，注意 PG 与 SQL Server 的字节序不同）。
        /// </para>
        /// <para>
        /// <b>仍然缺的一块</b>：<b>自定义 CLR 类型 / provider 专有类型</b>没有值转换表（TypeHandler 的雏形），
        /// 会落到最后的 <see cref="Convert.ChangeType(object, Type, IFormatProvider)"/> 并抛
        /// <c>InvalidCastException</c>。遇到这类列：用可映射的基础类型承载，或用 <c>Sql.Ado</c> 自己读。
        /// （2026-11-10 核对：原注释说「text 形态处理不了」，代码早已补齐 —— 属过时描述，已更正。）
        /// </para>
        /// </summary>
        /// <summary>
        /// 把驱动返回的整数载体读成 <see cref="decimal"/>（P37）：用于窄整数与无符号整数的范围判定。
        /// <para>
        /// 认识的载体：<c>string</c>（SQLite 的 TEXT 存储）、有符号整数、<c>byte</c>/<c>sbyte</c>/<c>ushort</c>、
        /// <c>uint</c>/<c>ulong</c>、<c>decimal</c>、<c>double</c>/<c>float</c>。其它返回 <c>false</c>，
        /// 让调用方落到通用逻辑（由它报原始类型错，别在这里糊）。
        /// </para>
        /// </summary>
        private static bool TryGetIntegralDecimal(object raw, out decimal value)
        {
            if (raw is string)
            {
                return decimal.TryParse((string)raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
            }

            if (raw is long || raw is int || raw is short || raw is decimal
                || raw is byte || raw is sbyte || raw is ushort || raw is uint || raw is ulong
                || raw is double || raw is float)
            {
                value = Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
                return true;
            }

            value = 0m;
            return false;
        }

        /// <summary>数值族判定（只用于「枚举读回前归一」，不参与列类型白名单）。</summary>
        /// <param name="value">驱动返回值。</param>
        /// <returns>是否数值族。</returns>
        private static bool IsNumericValue(object value)
        {
            return value is sbyte || value is byte || value is short || value is ushort
                || value is int || value is uint || value is long || value is ulong
                || value is decimal || value is double || value is float;
        }

        private static object Coerce(object raw, Type targetType)
        {
            if (raw == null)
            {
                return null;
            }

            Type naked = TypeRegistry.StripNullable(targetType);

            if (naked.IsInstanceOfType(raw))
            {
                return raw;
            }

            if (naked.IsEnum)
            {
                // ★ P37：驱动返回的数值类型常常不是枚举的底层类型 ——
                //   Oracle 的 NUMBER(19) 读回来是 decimal、SQLite 的 INTEGER 是 long。
                //   Enum.ToObject 只接受「底层类型或它的装箱等价物」，传 decimal 会抛
                //   ArgumentException：The value passed in must be an enum base … such as an Int32。
                Type underlying = Enum.GetUnderlyingType(naked);

                // 只在「raw 是数值」时归一：字符串等其它形态交给 Enum.ToObject 自己抛 ——
                // 它的 ArgumentException 文案比 Convert 的 FormatException 清楚，
                // 匿名投影读不出枚举时正是靠它报错，不要改掉异常类型。
                if (raw.GetType() != underlying && IsNumericValue(raw))
                {
                    raw = Convert.ChangeType(raw, underlying, CultureInfo.InvariantCulture);
                }

                return Enum.ToObject(naked, raw);
            }

            // 驱动把日期/唯一标识以 text 形态返回时的兜底（SQLite 的典型行为：
            // 它没有原生日期类型，DateTime/Guid 列落库就是 TEXT）。
            string text = raw as string;
            if (text != null)
            {
                if (naked == typeof(DateTime))
                {
                    return DateTime.Parse(text, CultureInfo.InvariantCulture);
                }

                if (naked == typeof(Guid))
                {
                    return Guid.Parse(text);
                }

                // D180：时长与带偏移时间的文本载体（SQLite 的 TEXT / 各家的 interval 文本）
                if (naked == typeof(TimeSpan))
                {
                    // ★ ticks 的**文本形态**（P37）：本库的 TimeSpan 约定载体是 ticks
                    //   （SQL Server bigint / SQLite INTEGER / Oracle NUMBER）。若用户把列声明成
                    //   TEXT（SQLite 上很自然），写进去的是十进制文本如 "54000000000"，
                    //   而 TimeSpan.Parse 会因"分钟分量超出 24 小时"抛 OverflowException ——
                    //   那其实是一个完全合法的时长。所以先按 ticks 试一次。
                    long ticks;
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks))
                    {
                        return TimeSpan.FromTicks(ticks);
                    }

                    return TimeSpan.Parse(text, CultureInfo.InvariantCulture);
                }

                if (naked == typeof(DateTimeOffset))
                {
                    return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
                }

                // D182：SQLite 的日期/时刻都是 TEXT（"2024-02-29" / "13:45:30.2500000"）
                if (naked == typeof(DateOnly))
                {
                    return DateOnly.Parse(text, CultureInfo.InvariantCulture);
                }

                if (naked == typeof(TimeOnly))
                {
                    return TimeOnly.Parse(text, CultureInfo.InvariantCulture);
                }
            }

            // 窄整数（P37）：byte / sbyte / ushort 以前不在白名单（映射期就拒），现在合法了，
            // 于是读回也要有边界检查 —— 与 uint / ulong 同一条铁律：**越界必须抛，不静默截断**。
            if (naked == typeof(byte) || naked == typeof(sbyte) || naked == typeof(ushort))
            {
                decimal asDecimal;

                if (TryGetIntegralDecimal(raw, out asDecimal))
                {
                    decimal min = naked == typeof(sbyte) ? sbyte.MinValue : 0m;
                    decimal max = naked == typeof(byte) ? byte.MaxValue
                        : naked == typeof(sbyte) ? sbyte.MaxValue
                        : (decimal)ushort.MaxValue;
                    string range = naked == typeof(byte) ? "0–255"
                        : naked == typeof(sbyte) ? "-128–127"
                        : "0–65535";

                    if (decimal.Truncate(asDecimal) != asDecimal || asDecimal < min || asDecimal > max)
                    {
                        throw new WaahDBL.NotSupportedException(
                            "数据库里的值 " + asDecimal.ToString(CultureInfo.InvariantCulture)
                            + " 无法写入 " + naked.Name + " 属性（范围 " + range + "）。"
                            + "两种改法：① 把该属性改成 int / long（能装下更大的值）；"
                            + "② 修正数据，使其落在范围内。"
                            + "（本库不会静默截断。）",
                            naked.Name + " 范围",
                            null,
                            null);
                    }

                    return Convert.ChangeType(asDecimal, naked, CultureInfo.InvariantCulture);
                }
            }

            // ★ <b>有符号整数（int / long / short）同样要有「小数部分 + 范围」这两道判据</b>（P48）。
            //   原先它们<b>没有任何分支</b>，直接落到末尾的
            //   <c>return Convert.ChangeType(raw, naked, …)</c> —— 而 <c>Convert</c> 对小数是
            //   <b>四舍六入（银行家舍入）</b>：库里 <c>12.5</c> 读成 <c>int</c> 属性就是 <c>12</c>，
            //   既不是 12.5、也不是抛 —— <b>静默改值</b>，而 API 报成功。
            //   同一方法里 <c>byte/sbyte/ushort</c>、<c>uint</c>、<c>ulong</c> 三个分支<b>都</b>有这两道
            //   判据，只有有符号的这三个没有 —— 又是「同一不变式、三个出口修了两个」，
            //   而且漏掉的这三个<b>最常用</b>（int 是实体的默认主键类型）。
            //   范围检查也不是多余：<c>Convert.ChangeType</c> 越界抛的是 <c>OverflowException</c>，
            //   报文只有「值太大或太小」；这里换成能指出列、改法的报错。
            if (naked == typeof(int) || naked == typeof(long) || naked == typeof(short))
            {
                decimal asDecimal;

                if (TryGetIntegralDecimal(raw, out asDecimal))
                {
                    decimal min = naked == typeof(int) ? int.MinValue
                        : naked == typeof(short) ? short.MinValue
                        : long.MinValue;
                    decimal max = naked == typeof(int) ? int.MaxValue
                        : naked == typeof(short) ? short.MaxValue
                        : long.MaxValue;
                    string range = naked == typeof(int) ? "-2147483648–2147483647"
                        : naked == typeof(short) ? "-32768–32767"
                        : "-9223372036854775808–9223372036854775807";

                    // 报错文案用 C# 的写法（int / long / short），不用 <c>naked.Name</c>
                    // （那是 Int32 / Int64 / Int16）—— 用户写的是前者，搜代码时也是搜前者。
                    string typeName = naked == typeof(int) ? "int"
                        : naked == typeof(short) ? "short"
                        : "long";

                    if (decimal.Truncate(asDecimal) != asDecimal)
                    {
                        throw new WaahDBL.NotSupportedException(
                            "数据库里的值 " + asDecimal.ToString(CultureInfo.InvariantCulture)
                            + " 有小数部分，无法写入 " + typeName + " 属性"
                            + "（Convert 的自动转换会四舍六入，读回的值与库里不同且不报错）。"
                            + "请检查列定义（是不是把 decimal / double 列映射到了 " + typeName + " 属性），"
                            + "或改用 decimal / double 属性；若要显式取整，请在 SQL 里写 ROUND / TRUNC，"
                            + "把取整这件事写进代码，别让驱动替你决定。",
                            typeName + " 范围",
                            null,
                            null);
                    }

                    if (asDecimal < min || asDecimal > max)
                    {
                        throw new WaahDBL.NotSupportedException(
                            "数据库里的值 " + asDecimal.ToString(CultureInfo.InvariantCulture)
                            + " 超出 " + typeName + " 的范围（" + range + "）。"
                            + "两种改法：① 把该属性换成能装下它的类型（int 之上用 long，再之上用 decimal）；"
                            + "② 修正数据，使其落在范围内。"
                            + "（本库不会静默截断。）",
                            typeName + " 范围",
                            null,
                            null);
                    }

                    return Convert.ChangeType(asDecimal, naked, CultureInfo.InvariantCulture);
                }
            }

            // D184：无符号整数 —— 驱动返回的是有符号大整数（PG/SS/MySQL/SQLite 给 long，
            // Oracle 的 NUMBER(19) 给 decimal）。**越界必须抛**：unchecked 转换会把 4294967296 变成 0。
            if (naked == typeof(uint))
            {
                object numeric = raw;
                if (numeric is long || numeric is int || numeric is short || numeric is decimal
                    || numeric is byte || numeric is double)
                {
                    decimal asDecimal = Convert.ToDecimal(numeric, CultureInfo.InvariantCulture);

                    // ★ <b>小数部分不为 0 = 库里放的不是整数</b>（P45）：<c>(uint)</c> 的显式转换
                    //   是<b>朝零截断</b>，于是 4294967294.7 会静默变成 4294967294 —— 与本方法
                    //   处处遵守的「越界必须抛、不静默改值」直接矛盾。
                    //   ulong（下面 20 行）与窄整数（上面 byte/sbyte/ushort）<b>都有</b>这道检查，
                    //   只有 uint 漏了 —— 典型的「同一不变式、三个出口修了两个」。
                    if (decimal.Truncate(asDecimal) != asDecimal)
                    {
                        throw new WaahDBL.NotSupportedException(
                            "数据库里的值 " + asDecimal.ToString(CultureInfo.InvariantCulture)
                            + " 有小数部分，无法写入 uint 属性（(uint) 转换会截断，静默改值）。"
                            + "请检查列定义（是不是把 decimal 列映射到了 uint 属性），"
                            + "或改用 decimal / double 属性。",
                            "uint 范围",
                            null,
                            null);
                    }

                    if (asDecimal < uint.MinValue || asDecimal > uint.MaxValue)
                    {
                        throw new WaahDBL.NotSupportedException(
                            "数据库里的值 " + asDecimal.ToString(CultureInfo.InvariantCulture)
                            + " 超出 uint 的范围（0–4294967295），无法写入 uint 属性。"
                            + "两种改法：① 把该属性改成 long / decimal（能装下更大的值）；"
                            + "② 修正数据，使其落在 uint 范围内。"
                            + "（本库不会静默截断 —— unchecked 转换会把 4294967296 变成 0。）",
                            "uint 范围",
                            null,
                            null);
                    }

                    return (uint)asDecimal;
                }
            }

            // D184 的对称版（P37）：无符号 64 位。
            //   载体是 decimal（20 位）—— SQLite 把它存成 TEXT（读回是 string），
            //   其余四家读回 decimal。**越界必须抛**：(ulong) 的 unchecked 转换会把
            //   18446744073709551616 变成 0，静默错值。
            if (naked == typeof(ulong))
            {
                if (raw is ulong)
                {
                    return raw;
                }

                bool numeric = raw is string || raw is long || raw is int || raw is short
                    || raw is decimal || raw is byte || raw is double;

                // 认识的载体才转换；其它（如驱动给 byte[]）交给最后那段通用逻辑按原样报错。
                if (numeric)
                {
                    // ★ 不能按 Integer 解析：SQLite 把 decimal 存成文本时会带小数位
                    //   （实测 "18446744073709551615.0"），NumberStyles.Integer 会直接抛 FormatException。
                    decimal asDecimal = raw is string
                        ? decimal.Parse((string)raw, NumberStyles.Number, CultureInfo.InvariantCulture)
                        : Convert.ToDecimal(raw, CultureInfo.InvariantCulture);

                    // 小数部分不为 0 = 库里放的不是整数：截断会静默改值，直接拒绝。
                    if (decimal.Truncate(asDecimal) != asDecimal)
                    {
                        throw new WaahDBL.NotSupportedException(
                            "数据库里的值 " + asDecimal.ToString(CultureInfo.InvariantCulture)
                            + " 有小数部分，无法写入 ulong 属性（截断会静默改值）。"
                            + "请检查列定义或改用 decimal 属性。",
                            "ulong 范围",
                            null,
                            null);
                    }

                    if (asDecimal < ulong.MinValue || asDecimal > ulong.MaxValue)
                    {
                        throw new WaahDBL.NotSupportedException(
                            "数据库里的值 " + asDecimal.ToString(CultureInfo.InvariantCulture)
                            + " 超出 ulong 的范围（0–18446744073709551615），无法写入 ulong 属性。"
                            + "两种改法：① 把该属性改成 decimal（能装下更大的值，且不会溢出）；"
                            + "② 修正数据，使其落在 ulong 范围内。"
                            + "（本库不会静默截断 —— unchecked 转换会把 18446744073709551616 变成 0。）",
                            "ulong 范围",
                            null,
                            null);
                    }

                    return (ulong)asDecimal;
                }
            }

            // D182：日期 / 时刻的驱动原生返回形态
            if (naked == typeof(DateOnly) && raw is DateTime)
            {
                return DateOnly.FromDateTime((DateTime)raw);
            }

            if (naked == typeof(TimeOnly))
            {
                // SQL Server / PG / MySQL 的 time 列读回来是 TimeSpan；
                // Oracle 的 INTERVAL DAY TO SECOND 同样是 TimeSpan。
                if (raw is TimeSpan)
                {
                    return TimeOnly.FromTimeSpan((TimeSpan)raw);
                }

                if (raw is DateTime)
                {
                    return TimeOnly.FromDateTime((DateTime)raw);
                }
            }

            // D180：时长与带偏移时间的数值 / 时间载体
            if (naked == typeof(TimeSpan))
            {
                // ticks 载体（SQL Server bigint / SQLite INTEGER / Oracle NUMBER）
                if (raw is long)
                {
                    return TimeSpan.FromTicks((long)raw);
                }

                if (raw is int)
                {
                    return TimeSpan.FromTicks((int)raw);
                }

                if (raw is decimal)
                {
                    return TimeSpan.FromTicks((long)(decimal)raw);
                }
            }

            if (naked == typeof(DateTimeOffset))
            {
                // 无带时区类型时，约定「Unspecified 即 UTC」（MySQL 的 datetime 存储约定）；
                // Utc / Local 按各自的偏移换算，瞬时不变。
                if (raw is DateTime)
                {
                    DateTime stamp = (DateTime)raw;
                    if (stamp.Kind == DateTimeKind.Unspecified)
                    {
                        return new DateTimeOffset(DateTime.SpecifyKind(stamp, DateTimeKind.Utc));
                    }

                    return new DateTimeOffset(stamp);
                }
            }

            return Convert.ChangeType(raw, naked, CultureInfo.InvariantCulture);
        }
    }
}
