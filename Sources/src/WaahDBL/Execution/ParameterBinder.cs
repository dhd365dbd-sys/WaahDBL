using System;
using System.Data;
using System.Globalization;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Execution
{
    /// <summary>
    /// 参数绑定前的「方言适配」——把渲染层声明的类型/值映射成目标方言**实际可绑定**的形态。
    /// <para>
    /// <b>为什么必须集中成一处</b>：本库有两条参数绑定路径 —— 查询物化走
    /// <see cref="CommandFactory"/>，裸 SQL / 事务 TCL 走 <c>WaahDBLContext.AddRawParameter</c>。
    /// 适配规则若各写一份，必然漂移（历史教训：只修一条路径，另一条静默照旧）。
    /// </para>
    /// <para>
    /// 规则清单：① 方言声明「小数按 REAL 存」（<see cref="IDecimalStorageDialect"/>，即 SQLite）时，
    /// <c>decimal</c> → <c>double</c>（含「精度会丢就拒绝」的往返判定，D178）；
    /// ② <c>DateTime</c> 的 <c>Kind</c> 一律抹成 <c>Unspecified</c>（墙上时间语义，D176）；
    /// ③ <c>TimeSpan</c> 按方言的 <see cref="ITimeSpanDialect"/> 选载体（ticks / interval / time，D180）；
    /// ④ <c>DateTimeOffset</c> 按 <see cref="IDateTimeOffsetDialect"/> 归一（原生保偏移 / UTC 瞬时 /
    /// UTC 墙上时间 / 文本）。
    /// </para>
    /// </summary>
    internal static class ParameterBinder
    {
        /// <summary>该方言是否把小数以 IEEE 双精度（REAL）存储（不实现接口 = 有原生十进制）。</summary>
        internal static bool StoresDecimalAsReal(IDialect dialect)
        {
            IDecimalStorageDialect storage = dialect as IDecimalStorageDialect;
            return storage != null && storage.StoresDecimalAsReal;
        }

        /// <summary>
        /// <b>统一的参数适配入口</b>：给出「实际绑定类型 + 实际绑定值」。
        /// <para>
        /// 两条绑定路径（<see cref="CommandFactory"/> 与 <c>WaahDBLContext.AddRawParameter</c>）
        /// 都只能调它 —— 规则各写一份必然漂移，而漂移的后果是「同一条 SQL 从两个入口进去绑出两种参数」，
        /// 且不报错。
        /// </para>
        /// <para>
        /// ★ <b>D183：先判类型、再判值</b>。形态（对哪个 <c>DbType</c> / 要不要声明类型）由
        /// <b>CLR 类型</b>决定，值只负责「怎么转」。这样 <b>NULL 与非 NULL 走同一条判定路径</b> ——
        /// 空值再也不会带着一个「中立但错」的声明出去（<c>TimeSpan</c> 的 <c>Int64</c> 在 PG 上是
        /// <c>bigint</c>，而列是 <c>interval</c>：实测 <c>42804</c> / <c>ORA-01790</c>）。
        /// </para>
        /// <para>
        /// <paramref name="dbType"/> 返回 <c>null</c> 表示<b>不要声明类型</b>，交给驱动按值或目标列推断
        /// （PG / Oracle 的 interval 就是这样：<c>DbType</c> 里没有「间隔」这一项）。
        /// </para>
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <param name="declared">渲染层声明的类型（可为 null）。</param>
        /// <param name="declaredClrType">
        /// 声明时的 CLR 类型（可为 null）：实体列的 <c>ClrType</c> 或 <c>Sql.Param&lt;T&gt;</c> 的泛型实参。
        /// 为 null 时退回<b>运行时值类型</b>（老行为）。
        /// </param>
        /// <param name="value">原值（可为 null）。</param>
        /// <param name="dbType">实际应声明的类型；null = 不声明。</param>
        /// <param name="boundValue">实际绑定值（空值时为 <see cref="DBNull.Value"/>）。</param>
        internal static void Resolve(
            IDialect dialect, DbType? declared, Type declaredClrType, object value,
            out DbType? dbType, out object boundValue)
        {
            // ★ 这里**不能**放空串门禁（B22 第一版踩过）：本方法同时服务**查询**参数，
            //   而 `Coalesce(x.Barcode, string.Empty)` 这类写法在查询里是合法且必要的 ——
            //   实测拦在会让 Oracle 的「拼接 + Coalesce」用例变红。
            //   门禁放在**写入**出口：`WaahDBLContext.AddRawParameter`（Ado / Proc）
            //   与 Builder 层既有守卫。
            dbType = declared;

            // ★ boundValue 必须在「枚举摊平」**之后**才赋值（P37）：
            //   摊平改的是局部 value，提前赋的话 boundValue 仍指向装箱的枚举 ——
            //   驱动拒绝（Npgsql）/ 按 int 强转（SqlClient）。
            Type clrType = TypeRegistry.StripNullable(declaredClrType);
            if (clrType == null && value != null)
            {
                clrType = value.GetType();
            }

            // ⓪ 枚举（P37）：先摊成**底层类型**再走后面的分支。
            //   为什么必须连值一起换：多数驱动不接受「枚举类型 + 数值 DbType」的组合
            //   （Npgsql 原话："Writing values of 'X' is not supported for parameters having NpgsqlDbType 'Integer'"）。
            //   换成底层类型后，`enum : uint` 还能继续落进 ③ 的无符号整数分支（D184 统一按 long 绑）。
            if (clrType != null && clrType.IsEnum)
            {
                Type underlying = Enum.GetUnderlyingType(clrType);

                if (value != null)
                {
                    value = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
                }

                clrType = underlying;

                if (!dbType.HasValue)
                {
                    DbType inferred;
                    if (TypeRegistry.TryResolve(underlying, out inferred))
                    {
                        dbType = inferred;
                    }
                }
            }

            boundValue = value;

            // ⓪'' 窄整数（P37）：byte / sbyte / ushort 的载体是 int。
            //   ★ 必须连**值**一起换：只声明 Int32 不够 —— Npgsql 会以
            //   "Writing values of 'System.UInt16' is not supported for parameters having NpgsqlDbType 'Integer'"
            //   拒绝（与枚举/ulong 同一类坑：DbType 对了，值类型没对上）。
            if (clrType == typeof(byte) || clrType == typeof(sbyte) || clrType == typeof(ushort))
            {
                dbType = DbType.Int32;
                boundValue = value == null
                    ? (object)DBNull.Value
                    : Convert.ToInt32(value, CultureInfo.InvariantCulture);
                return;
            }

            // ⓪' 无符号 64 位（P37）：载体 = decimal（20 位）。
            //   为什么不用 long：ulong.MaxValue 超出 long 上限。为什么不用 DbType.UInt64：
            //   SS / PG / Oracle 都不支持（同 D184 对 uint 的结论）。
            if (clrType == typeof(ulong))
            {
                dbType = DbType.Decimal;
                boundValue = value == null ? (object)DBNull.Value : (decimal)(ulong)value;
                return;
            }

            // ① decimal → REAL（SQLite），含精度守卫
            if (clrType == typeof(decimal) && StoresDecimalAsReal(dialect))
            {
                dbType = DbType.Double;
                boundValue = value == null
                    ? (object)DBNull.Value
                    : ToDoubleOrReject((decimal)value, dialect);
                return;
            }

            // ② DateTime.Kind 抹平（D176）
            if (clrType == typeof(DateTime))
            {
                if (value == null)
                {
                    boundValue = DBNull.Value;
                    return;
                }

                // ⚠️ **只在需要时换**：Kind 已经是 Unspecified 就原样返回（连装箱实例都不换）——
                //    「没有发生转换」本身是可断言的信号，无谓地重新装箱会让这类断言变成假红。
                DateTime stamp = (DateTime)value;
                if (stamp.Kind != DateTimeKind.Unspecified)
                {
                    // SpecifyKind 只换标记、不动刻度：墙上时间逐位不变（不是 ToUniversalTime）。
                    boundValue = DateTime.SpecifyKind(stamp, DateTimeKind.Unspecified);
                }

                return;
            }

            // ③ 无符号整数（D184）：统一按 long 载体绑（uint 全域装得下，五家都认 Int64）；
            //    DbType.UInt32 在 SS / PG / Oracle 上根本不被支持（真库实测）。
            if (clrType == typeof(uint))
            {
                dbType = DbType.Int64;
                boundValue = value == null ? (object)DBNull.Value : (long)(uint)value;
                return;
            }

            // ④ 时长 / 带偏移时间 / 日期 / 时刻：形态由方言钩子给出，空值只声明不转换。
            if (clrType == typeof(TimeSpan))
            {
                ResolveTimeSpan(dialect, declared, AsNullable<TimeSpan>(value), out dbType, out boundValue);
                return;
            }

            if (clrType == typeof(DateTimeOffset))
            {
                ResolveDateTimeOffset(
                    dialect, AsNullable<DateTimeOffset>(value), out dbType, out boundValue);
                return;
            }

            if (clrType == typeof(DateOnly))
            {
                ResolveDateOnly(dialect, AsNullable<DateOnly>(value), out dbType, out boundValue);
                return;
            }

            if (clrType == typeof(TimeOnly))
            {
                ResolveTimeOnly(dialect, AsNullable<TimeOnly>(value), out dbType, out boundValue);
                return;
            }

            if (value == null)
            {
                boundValue = DBNull.Value;
            }
        }

        /// <summary>把装箱值转成可空形态（null 保持 null，方便各 Resolve* 统一处理）。</summary>
        private static T? AsNullable<T>(object value) where T : struct
        {
            return value == null ? (T?)null : (T)value;
        }

        /// <summary>
        /// <c>DateOnly</c> 的绑定形态（D182）：<b>只有年月日</b>，没有时间部分。
        /// <para>
        /// 原生形态：值原样 + <c>DbType.Date</c>（四家驱动都收，SQLite 落成 <c>"2024-02-29"</c> 文本）。
        /// <c>DateTime</c> 形态（仅 Oracle）：值转成 <c>DateTime</c>（时间部分 00:00:00、Kind 为
        /// <c>Unspecified</c>）后同样声明 <c>DbType.Date</c> ⇒ 落成 Oracle 的 <c>DATE</c>。
        /// </para>
        /// </summary>
        private static void ResolveDateOnly(
            IDialect dialect, DateOnly? value, out DbType? dbType, out object boundValue)
        {
            ICalendarTypeDialect hook = dialect as ICalendarTypeDialect;
            if (hook == null)
            {
                throw new NotSupportedException(
                    "方言 " + NameOf(dialect) + " 未声明 DateOnly 的存储形态，无法绑定日期参数。",
                    "DateOnly",
                    NameOf(dialect),
                    null);
            }

            dbType = DbType.Date;

            if (value == null)
            {
                boundValue = DBNull.Value;
                return;
            }

            boundValue = hook.DateOnlyStorage == DateOnlyStorage.Native
                ? (object)value.Value
                : value.Value.ToDateTime(TimeOnly.MinValue);
        }

        /// <summary>
        /// <c>TimeOnly</c> 的绑定形态（D182）：<b>只有时分秒</b>，没有日期、不能跨天。
        /// <para>
        /// 原生形态：值原样 + <c>DbType.Time</c>（SQL Server 的 <c>time</c>、PG 的 <c>time</c>、
        /// MySQL 的 <c>time</c>、SQLite 的 TEXT）。
        /// <c>Interval</c> 形态（仅 Oracle，它没有 TIME 类型）：值转成 <c>TimeSpan</c>，
        /// <b>不声明 <c>DbType</c></b>（<c>DbType</c> 里没有「间隔」），由
        /// <see cref="ParameterTypeBinder.ApplyForValue"/> 按 <b>CLR 类型</b>补 <c>OracleDbType.IntervalDS</c>
        /// —— 空值同样如此（这就是 D183 补 CLR 类型的直接收益）。
        /// </para>
        /// </summary>
        private static void ResolveTimeOnly(
            IDialect dialect, TimeOnly? value, out DbType? dbType, out object boundValue)
        {
            ICalendarTypeDialect hook = dialect as ICalendarTypeDialect;
            if (hook == null)
            {
                throw new NotSupportedException(
                    "方言 " + NameOf(dialect) + " 未声明 TimeOnly 的存储形态，无法绑定时刻参数。",
                    "TimeOnly",
                    NameOf(dialect),
                    null);
            }

            if (hook.TimeOnlyStorage == TimeOnlyStorage.Native)
            {
                dbType = DbType.Time;
                boundValue = value == null ? (object)DBNull.Value : value.Value;
                return;
            }

            // Interval：DbType 无「间隔」项 ⇒ 交给 provider 的 IntervalDS（见 IParameterValueTypeDialect）。
            dbType = null;
            boundValue = value == null ? (object)DBNull.Value : value.Value.ToTimeSpan();
        }

        /// <summary>
        /// <c>TimeSpan</c> 的绑定形态（D180）。
        /// <para>
        /// 默认<b>时长语义</b>：Ticks 载体绑 <c>bigint</c>（值 = <c>TimeSpan.Ticks</c>）；
        /// Interval 载体绑原生时长类型（值原样，精度到微秒）；
        /// ClockTime 载体绑 <c>time</c>（MySQL，±838 小时）。
        /// </para>
        /// <para>
        /// 逐列的「时刻语义」（<c>StoreTimeSpanAsTime</c>）只有 SQL Server 支持：
        /// 绑 <c>time</c> 且要求 0 ≤ 值 &lt; 24h，否则报错（而不是让驱动抛 OverflowException）。
        /// </para>
        /// <para>
        /// ★ <b>D183：空值也走这里</b>。此前空值直接返回「声明的 <c>Int64</c>」，
        /// 而 <c>Int64</c> 是 <b>ticks 形态</b>的中立声明 —— 在 PG（<c>interval</c>）与
        /// Oracle（<c>INTERVAL DAY TO SECOND</c>）上是错类型（真库实测 <c>42804</c> / <c>ORA-01790</c>）。
        /// 现在按载体决定：ticks → <c>Int64</c>、interval → 不声明、clock → <c>DbType.Time</c>。
        /// </para>
        /// </summary>
        private static void ResolveTimeSpan(
            IDialect dialect, DbType? declared, TimeSpan? value, out DbType? dbType, out object boundValue)
        {
            ITimeSpanDialect hook = dialect as ITimeSpanDialect;
            if (hook == null)
            {
                throw new NotSupportedException(
                    "方言 " + NameOf(dialect) + " 未声明 TimeSpan 的存储形态，无法绑定时长参数。",
                    "TimeSpan",
                    NameOf(dialect),
                    null);
            }

            dbType = null;
            boundValue = value == null ? (object)DBNull.Value : value.Value;

            // 逐列「当时刻用」（只有 SQL Server 支持）。
            // ⚠️ MySQL 的 DbType.Time **不是**「时刻开关」——那是它的原生时长绑定形（ClockTime），
            //    走下面的 switch 分支，不能在这里被否决。
            if (declared == DbType.Time && hook.TimeSpanStorage != TimeSpanStorage.ClockTime)
            {
                if (!hook.SupportsTimeSpanAsTime)
                {
                    throw new NotSupportedException(
                        "StoreTimeSpanAsTime 只在 SQL Server 上有意义（它的 time 是生态惯用的列型，"
                        + "且装不下跨天时长）。" + NameOf(dialect)
                        + " 的 TimeSpan 载体是 " + hook.TimeSpanStorage
                        + "，请去掉 [Column(StoreTimeSpanAsTime = true)]。",
                        "TimeSpan 时刻语义",
                        NameOf(dialect),
                        null);
                }

                if (value.HasValue && (value.Value < TimeSpan.Zero || value.Value >= TimeSpan.FromDays(1)))
                {
                    throw new NotSupportedException(
                        "该列的 TimeSpan 按「时刻」绑定（StoreTimeSpanAsTime = true），"
                        + "而 time 只能表达 00:00:00–23:59:59.9999999，本次是 " + value.Value.ToString("c")
                        + "。要存跨天 / 负时长，请把列改成 bigint 并去掉这个开关（默认就是时长语义）。",
                        "TimeSpan 时刻语义",
                        NameOf(dialect),
                        null);
                }

                dbType = DbType.Time;
                return;
            }

            switch (hook.TimeSpanStorage)
            {
                case TimeSpanStorage.Ticks:
                    dbType = DbType.Int64;
                    boundValue = value == null ? (object)DBNull.Value : value.Value.Ticks;
                    return;

                case TimeSpanStorage.Interval:
                    // interval 由驱动按 TimeSpan 推断（PG）；Oracle 另需 IntervalDS 专有类型（见 provider）。
                    dbType = null;
                    if (value.HasValue)
                    {
                        RequireMicrosecondPrecision(value.Value, dialect);
                    }

                    return;

                default:
                    // ClockTime（MySQL 的 time）：±838:59:59
                    if (value.HasValue)
                    {
                        RequireMicrosecondPrecision(value.Value, dialect);
                        if (value.Value.Duration() > TimeSpan.FromHours(838))
                        {
                            throw new NotSupportedException(
                                NameOf(dialect) + " 的 time 只能表达 ±838:59:59，本次时长是 "
                                + value.Value.ToString("c") + "。更长的时长请改用 bigint（存 ticks）列。",
                                "TimeSpan 范围",
                                NameOf(dialect),
                                null);
                        }
                    }

                    dbType = DbType.Time;
                    return;
            }
        }

        /// <summary>
        /// <c>DateTimeOffset</c> 的绑定形态（D180）：契约是<b>瞬时相等</b>，偏移能保则保。
        /// <para>
        /// D183：空值同样按载体给出声明类型（MySQL 的 <c>DateTime</c> / 其余 <c>DateTimeOffset</c>），
        /// 否则会出现「有值能插、NULL 插不进」的瘸腿行为。
        /// </para>
        /// </summary>
        private static void ResolveDateTimeOffset(
            IDialect dialect, DateTimeOffset? value, out DbType? dbType, out object boundValue)
        {
            IDateTimeOffsetDialect hook = dialect as IDateTimeOffsetDialect;
            if (hook == null)
            {
                throw new NotSupportedException(
                    "方言 " + NameOf(dialect) + " 未声明 DateTimeOffset 的存储形态，无法绑定该参数。",
                    "DateTimeOffset",
                    NameOf(dialect),
                    null);
            }

            switch (hook.DateTimeOffsetStorage)
            {
                case DateTimeOffsetStorage.Native:
                    dbType = DbType.DateTimeOffset;
                    boundValue = value == null ? (object)DBNull.Value : value.Value;
                    return;

                case DateTimeOffsetStorage.UtcInstant:
                    // ★ Npgsql 对 timestamptz 只收 offset 0（非 0 直接 ArgumentException）。
                    dbType = DbType.DateTimeOffset;
                    boundValue = value == null ? (object)DBNull.Value : value.Value.ToUniversalTime();
                    return;

                case DateTimeOffsetStorage.UtcWallClock:
                    // 没有带时区类型：约定存 UTC 墙上时间（读回按 UTC 解释）。
                    dbType = DbType.DateTime;
                    boundValue = value == null ? (object)DBNull.Value : value.Value.UtcDateTime;
                    return;

                default:
                    // Text（SQLite）：必须写成 **UTC** 文本 —— 文本比较是字符串语义，
                    // 同一瞬时若保留不同偏移（+08:00 / -05:00）字符串就不等，相等查询会静默 0 行。
                    dbType = DbType.DateTimeOffset;
                    boundValue = value == null ? (object)DBNull.Value : value.Value.ToUniversalTime();
                    return;
            }
        }

        /// <summary>微秒载体的精度守卫：100ns 刻度不能被 10 整除时，写进去必然变值。</summary>
        private static void RequireMicrosecondPrecision(TimeSpan value, IDialect dialect)
        {
            if (value.Ticks % 10 == 0)
            {
                return;
            }

            throw new NotSupportedException(
                NameOf(dialect) + " 的时长类型只有微秒精度，本次是 " + value.Ticks
                + " ticks（100ns 刻度，不能被 10 整除），写进去会被舍入、读回不再相等。"
                + "两条出路：① 先把值 Round 到微秒（TimeSpan.FromTicks(x.Ticks / 10 * 10)）；"
                + "② 改用 bigint（存 ticks）列。",
                "TimeSpan 精度",
                NameOf(dialect),
                null);
        }

        private static string NameOf(IDialect dialect)
        {
            return dialect == null ? "该方言" : dialect.Name;
        }

        /// <summary>
        /// 把 <c>decimal</c> 转成 <c>double</c>；若<b>转不回来</b>（精度会丢）则拒绝（D178）。
        /// <para>
        /// <b>为什么拒绝而不是静默截断</b>：<c>IDecimalStorageDialect</c> 声明的方言（SQLite）
        /// 用 IEEE 双精度（REAL）存小数，只有约 <b>15–16 位有效数字</b>。真库实测：写入 18 位有效数字
        /// 读回被截成 15 位 —— 不报错、不告警，正是本库最忌讳的「静默错值」。
        /// 绑定期是做这条判断的唯一位置：只有这里同时知道<b>值</b>与<b>方言存储形态</b>
        /// （构建期拿不到值，读回时已经晚了）。
        /// </para>
        /// <para>
        /// <b>判据是「往返相等」而不是「位数」</b>：<c>1000000000000000000m</c>（19 位）能被 double
        /// 精确表示（2^18 × 5^18），照常放行；<c>0.1m</c> 也放行（转回仍是 0.1）。
        /// 只有真正会变形的值才拦。
        /// </para>
        /// </summary>
        private static double ToDoubleOrReject(decimal value, IDialect dialect)
        {
            double asDouble = Convert.ToDouble(value, CultureInfo.InvariantCulture);

            if (double.IsInfinity(asDouble) || double.IsNaN(asDouble))
            {
                throw Reject(value, asDouble, dialect);
            }

            decimal roundTrip;
            try
            {
                roundTrip = (decimal)asDouble;
            }
            catch (OverflowException)
            {
                throw Reject(value, asDouble, dialect);
            }

            if (roundTrip != value)
            {
                throw Reject(value, asDouble, dialect);
            }

            return asDouble;
        }

        /// <summary>精度会丢时的统一报错（报文含原值、实际会存成什么、三条出路）。</summary>
        private static WaahDBL.NotSupportedException Reject(decimal value, double asDouble, IDialect dialect)
        {
            return new WaahDBL.NotSupportedException(
                (dialect == null ? "该方言" : dialect.Name)
                + " 把小数按 REAL（IEEE 双精度）存储，只有约 15–16 位有效数字。"
                + "本次要绑定的值 " + value.ToString(CultureInfo.InvariantCulture)
                + " 无法精确保存（实际会存成 " + asDouble.ToString("R", CultureInfo.InvariantCulture)
                + "），继续执行就是静默丢精度。三条出路："
                + "① 存字符串（保留原文，比较时按文本）；"
                + "② 放大成整数（×10^小数位）存整数列；"
                + "③ 确实只需要近似值时，自己先 Convert.ToDouble 再传（本库不再拦）。",
                "decimal 精度",
                dialect == null ? "未知" : dialect.Name,
                null);
        }
    }
}
