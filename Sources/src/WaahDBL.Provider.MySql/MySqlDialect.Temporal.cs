using WaahDBL.Dialect;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// MySQL 的<b>时长 / 带偏移时间</b>存储形态（D180）。
    /// <para>
    /// <b>TimeSpan → <c>time(6)</c></b>：MySQL 的 <c>time</c> 是「时刻 + 时长」的混合体，
    /// 支持 <b>±838:59:59</b> 与负值（实测 36 小时、-90 分钟都能存），精度到微秒。
    /// 超出 ±838 小时的时长在绑定期否决（提示改用 bigint ticks 列）。
    /// </para>
    /// <para>
    /// <b>DateTimeOffset → <c>datetime(6)</c> 存 UTC 墙上时间</b>：MySQL <b>没有</b>带时区类型，
    /// 偏移丢失、读回按 UTC 解释。
    /// </para>
    /// </summary>
    public sealed partial class MySqlDialect : ITimeSpanDialect, IDateTimeOffsetDialect, ICalendarTypeDialect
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
            get { return TimeSpanStorage.ClockTime; }
        }

        /// <summary>不支持「时刻语义」开关（本方言本来就用 time 承载）。</summary>
        bool ITimeSpanDialect.SupportsTimeSpanAsTime
        {
            get { return false; }
        }

        /// <inheritdoc />
        DateTimeOffsetStorage IDateTimeOffsetDialect.DateTimeOffsetStorage
        {
            get { return DateTimeOffsetStorage.UtcWallClock; }
        }
    }
}
