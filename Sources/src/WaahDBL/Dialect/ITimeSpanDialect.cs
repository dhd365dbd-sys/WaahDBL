namespace WaahDBL.Dialect
{
    /// <summary>
    /// <c>TimeSpan</c> 在数据库里的存储形态（D180）。
    /// <para>
    /// <b>为什么需要分类而不是「一个 DbType」</b>：<c>TimeSpan</c> 在 C# 里是<b>时长</b>
    /// （可负、可跨天、100ns 刻度），而各家的原生能力完全不同 ——
    /// SQL Server 根本没有时长类型（<c>time</c> 是一天内的时刻），PG / Oracle 有
    /// <c>INTERVAL</c>，MySQL 的 <c>time</c> 能装 ±838 小时，SQLite 什么都没有。
    /// </para>
    /// </summary>
    public enum TimeSpanStorage
    {
        /// <summary>
        /// 以 <c>bigint</c> / <c>INTEGER</c> 存 <see cref="System.TimeSpan.Ticks"/>（100ns 刻度）。
        /// <para>
        /// 唯一能<b>无损</b>表达 C# <c>TimeSpan</c> 全范围的形态（可负、可跨天、100ns），
        /// 且天然可排序 / 可求和。SQL Server 与 SQLite 用它。
        /// </para>
        /// </summary>
        Ticks,

        /// <summary>
        /// 用方言原生的<b>时长类型</b>：PG <c>interval</c>、Oracle <c>INTERVAL DAY TO SECOND</c>。
        /// <para>精度是<b>微秒</b>（100ns 会被舍入），故绑定期要求值能被微秒整除。</para>
        /// </summary>
        Interval,

        /// <summary>
        /// 用 <c>time</c> 类型承载（MySQL）：能装 ±838 小时、可为负，但精度到微秒、且不是日历时长。
        /// </summary>
        ClockTime
    }

    /// <summary>
    /// <c>DateTimeOffset</c> 在数据库里的存储形态（D180）。
    /// <para>
    /// 契约是<b>瞬时（instant）相等</b>：同一时刻、不同偏移的两个值判定相等；
    /// 至于<b>偏移本身能否保留</b>，取决于方言有没有带时区的类型。
    /// </para>
    /// </summary>
    public enum DateTimeOffsetStorage
    {
        /// <summary>
        /// 原生带时区类型，<b>偏移保留</b>：SQL Server <c>datetimeoffset</c>、
        /// Oracle <c>TIMESTAMP WITH TIME ZONE</c>。
        /// </summary>
        Native,

        /// <summary>
        /// 存「UTC 瞬时」（PG <c>timestamptz</c>）：写入前必须把偏移归零，读回是 UTC，**偏移丢失**。
        /// </summary>
        UtcInstant,

        /// <summary>
        /// 存「UTC 墙上时间」（MySQL <c>datetime</c>）：没有时区类型，偏移丢失、读回按 UTC 解释。
        /// </summary>
        UtcWallClock,

        /// <summary>
        /// 存带偏移的文本（SQLite）：偏移能保留，但排序 / 比较是<b>字符串</b>语义。
        /// </summary>
        Text
    }

    /// <summary>
    /// <b>时长（<c>TimeSpan</c>）的方言存储钩子</b>（D180）。
    /// <para>
    /// 消费点：<c>Execution/ParameterBinder</c>（绑定形态与守卫）+ <c>Materialize/EntityReader</c>
    /// （读回转换）。未实现本接口 = 不支持 <c>TimeSpan</c> 列 ⇒ 绑定/读取阶段显式抛错。
    /// </para>
    /// </summary>
    public interface ITimeSpanDialect
    {
        /// <summary>该方言把 <c>TimeSpan</c> 存在哪一类载体上。</summary>
        TimeSpanStorage TimeSpanStorage { get; }

        /// <summary>
        /// 是否支持逐列的「时刻语义」开关（<see cref="Metadata.ColumnAttribute.StoreTimeSpanAsTime"/>）。
        /// <para>
        /// 只有 SQL Server 为 <c>true</c>（<c>time(7)</c> 是生态惯用列型，且它装不下跨天时长）；
        /// 其余方言设这一位会在绑定前抛 <c>NotSupportedException</c>，不静默忽略。
        /// </para>
        /// </summary>
        bool SupportsTimeSpanAsTime { get; }
    }

    /// <summary>
    /// <b>日期 / 时刻（<c>DateOnly</c> / <c>TimeOnly</c>）的方言存储钩子</b>（D182）。
    /// <para>
    /// 这两者与 <c>DateTime</c> 的区别不是精度而是<b>表达面</b>：
    /// <c>DateOnly</c> 没有时间部分（"生日""账期"），<c>TimeOnly</c> 没有日期、也不能跨天
    /// （"每天 09:00 开门"）。用 <c>DateTime</c> 硬塞会凭空多出一个 00:00:00 或 1900-01-01，
    /// 比较与相等判断都会多出一层"约定"，所以它们该有自己的载体。
    /// </para>
    /// <para>
    /// 四家驱动都能直接收这两个 CLR 类型（真库实测 2026-11-08）；
    /// <b>Oracle 两个都不收</b> —— <c>DateOnly</c> 抛 <c>ArgumentException: Value does not fall
    /// within the expected range</c>（带 <c>DbType.Date</c> 时是 <c>InvalidCastException</c>，
    /// 因为 <c>DateOnly</c> 不实现 <c>IConvertible</c>），<c>TimeOnly</c> 抛
    /// <c>ORA-50028: Invalid parameter binding</c>。故由本钩子声明各自的转换形态。
    /// </para>
    /// </summary>
    public interface ICalendarTypeDialect
    {
        /// <summary><c>DateOnly</c> 的绑定形态。</summary>
        DateOnlyStorage DateOnlyStorage { get; }

        /// <summary><c>TimeOnly</c> 的绑定形态。</summary>
        TimeOnlyStorage TimeOnlyStorage { get; }
    }

    /// <summary><c>DateOnly</c> 的绑定形态（D182）。</summary>
    public enum DateOnlyStorage
    {
        /// <summary>驱动原生支持（值为 <c>DateOnly</c>，声明 <c>DbType.Date</c>）。</summary>
        Native = 0,

        /// <summary>驱动不支持 ⇒ 转成 <c>DateTime</c>（时间部分 00:00:00）再绑 <c>DbType.Date</c>。</summary>
        DateTime = 1
    }

    /// <summary><c>TimeOnly</c> 的绑定形态（D182）。</summary>
    public enum TimeOnlyStorage
    {
        /// <summary>驱动原生支持（值为 <c>TimeOnly</c>，声明 <c>DbType.Time</c>）。</summary>
        Native = 0,

        /// <summary>
        /// 驱动不支持 ⇒ 转成 <c>TimeSpan</c> 并用 provider 专有「时间间隔」类型
        /// （Oracle 的 <c>IntervalDS</c>）。SQLite / MySQL / PG 的 <c>time</c> 都能装下 00:00–23:59。
        /// </summary>
        Interval = 1
    }

    /// <summary>
    /// <b>按「值类型」指定 provider 专有参数类型</b>的钩子（D180）。
    /// <para>
    /// 与 <c>IParameterTypeDialect</c> 的分工：那个由<b>用户</b>显式声明类型名（如 <c>RefCursor</c>），
    /// 这个由<b>方言</b>按 CLR 值类型自动补上 —— <c>TimeSpan</c> 在 Oracle 上必须是
    /// <c>OracleDbType.IntervalDS</c>，而 <c>DbType</c> 里没有对应值。
    /// </para>
    /// </summary>
    public interface IParameterValueTypeDialect
    {
        /// <summary>
        /// 按值类型应用 provider 专有类型；不认识该类型返回 false（不抛、交给后续流程）。
        /// </summary>
        /// <param name="parameter">已设好名称/方向/值的驱动参数。</param>
        /// <param name="clrType">值的 CLR 类型；null = 值为 null。</param>
        /// <returns>是否应用了专有类型。</returns>
        bool TryApplyParameterValueType(System.Data.Common.DbParameter parameter, System.Type clrType);

        /// <summary>
        /// <b>空值</b>时按<b>声明类型</b>补 provider 专有类型（D182）。
        /// <para>
        /// <b>为什么需要它</b>：<c>DbType</c> 的中立声明有时在方言上没有对应类型 ——
        /// <c>TimeOnly</c> 声明为 <c>DbType.Time</c>，而 Oracle 只有
        /// <c>INTERVAL DAY TO SECOND</c>。<b>非空值</b>可以先转成 <c>TimeSpan</c> 再绑 <c>IntervalDS</c>；
        /// 但 <c>NULL</c> 没有值可转，只能靠「声明类型 → 专有类型」这一条线索。
        /// 实测：Oracle 上 <c>NULL + DbType.Time</c> 报 <c>ORA-00932</c>（应为 INTERVAL，却获得 TIMESTAMP），
        /// 而 <c>NULL + IntervalDS</c> 正常。
        /// </para>
        /// </summary>
        /// <param name="parameter">已设好名称/方向/值的驱动参数（值为 <c>DBNull</c>）。</param>
        /// <param name="clrType">
        /// 声明的 <b>CLR 类型</b>（可为 null）。<b>用 CLR 类型而不是 <c>DbType</c></b> 的理由：
        /// <c>TimeSpan</c> 与 <c>long</c> 的中立声明都是 <c>DbType.Int64</c>，
        /// 拿 <c>DbType</c> 判会连带把「可空整数」也当成时长。
        /// </param>
        /// <returns>是否应用了专有类型。</returns>
        bool TryApplyParameterNullType(System.Data.Common.DbParameter parameter, System.Type clrType);
    }

    /// <summary>
    /// <b>带偏移时间（<c>DateTimeOffset</c>）的方言存储钩子</b>（D180）。
    /// </summary>
    public interface IDateTimeOffsetDialect
    {
        /// <summary>该方言把 <c>DateTimeOffset</c> 存在哪一类载体上。</summary>
        DateTimeOffsetStorage DateTimeOffsetStorage { get; }
    }
}
