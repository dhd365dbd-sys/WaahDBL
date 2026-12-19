using WaahDBL.Dialect;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 的<b>时长 / 带偏移时间</b>存储形态（D180）。
    /// <para>
    /// <b>TimeSpan → <c>interval</c></b>：原生时长类型，能装跨天与负值；精度是<b>微秒</b>
    /// （100ns 刻度会被舍入 ⇒ 绑定期要求值能被 10 ticks 整除）。
    /// 参数<b>不声明 <c>DbType</c></b>，让 Npgsql 按 <c>TimeSpan</c> 推断成 interval。
    /// </para>
    /// <para>
    /// <b>DateTimeOffset → <c>timestamptz</c></b>：只存<b>瞬时</b>（实测 Npgsql 拒收非 UTC 偏移：
    /// <c>only offset 0 (UTC) is supported</c>），故写入前统一 <c>ToUniversalTime()</c>，读回 UTC。
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect : ITimeSpanDialect, IDateTimeOffsetDialect, ICalendarTypeDialect
    {
        /// <summary>驱动原生支持 <c>DateOnly</c>（真库实测 2026-11-08）。</summary>
        DateOnlyStorage ICalendarTypeDialect.DateOnlyStorage
        {
            get { return DateOnlyStorage.Native; }
        }

        /// <summary>驱动原生支持 <c>TimeOnly</c>（真库实测 2026-11-08）。</summary>
        TimeOnlyStorage ICalendarTypeDialect.TimeOnlyStorage
        {
            get { return TimeOnlyStorage.Native; }
        }

        /// <inheritdoc />
        TimeSpanStorage ITimeSpanDialect.TimeSpanStorage
        {
            get { return TimeSpanStorage.Interval; }
        }

        /// <summary>不支持「时刻语义」开关（本方言用原生 interval，没有对应需求）。</summary>
        bool ITimeSpanDialect.SupportsTimeSpanAsTime
        {
            get { return false; }
        }

        /// <inheritdoc />
        DateTimeOffsetStorage IDateTimeOffsetDialect.DateTimeOffsetStorage
        {
            get { return DateTimeOffsetStorage.UtcInstant; }
        }
    }
}
