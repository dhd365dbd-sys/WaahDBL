using WaahDBL.Dialect;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 的<b>时长 / 带偏移时间</b>存储形态（D180）。
    /// <para>
    /// <b>TimeSpan → ticks（<c>bigint</c>）</b>：SQL Server <b>没有</b>时长类型 ——
    /// <c>time</c> 是「一天之内的时刻」（00:00:00–23:59:59.9999999），实测写 36 小时直接
    /// <c>OverflowException</c>。而 C# 的 <c>TimeSpan</c> 是<b>时长</b>（可负、可跨天、100ns 刻度），
    /// 只有 <c>bigint</c> 能无损表达，且天然可排序 / 可求和。
    /// </para>
    /// <para>
    /// 生态惯用的是 <c>time(7)</c>（EF Core 的默认映射）：若列已经是 <c>time</c>，
    /// 用 <c>[Column(StoreTimeSpanAsTime = true)]</c> 切过去（本方言是唯一支持该开关的）。
    /// </para>
    /// <para><b>DateTimeOffset → <c>datetimeoffset</c></b>：原生带时区类型，偏移保留。</para>
    /// </summary>
    public sealed partial class SqlServerDialect : ITimeSpanDialect, IDateTimeOffsetDialect, ICalendarTypeDialect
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
            get { return TimeSpanStorage.Ticks; }
        }

        /// <summary>支持逐列「时刻语义」开关 —— 因为 <c>time</c> 是 SQL Server 上最常见的列型。</summary>
        bool ITimeSpanDialect.SupportsTimeSpanAsTime
        {
            get { return true; }
        }

        /// <inheritdoc />
        DateTimeOffsetStorage IDateTimeOffsetDialect.DateTimeOffsetStorage
        {
            get { return DateTimeOffsetStorage.Native; }
        }
    }
}
