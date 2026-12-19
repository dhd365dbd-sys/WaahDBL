using WaahDBL.Dialect;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>
    /// SQLite 的<b>时长 / 带偏移时间</b>存储形态（D180）。
    /// <para>
    /// <b>TimeSpan → <c>INTEGER</c>（ticks）</b>：SQLite 没有任何时长类型，
    /// ticks 是唯一无损（可负、可跨天、100ns）且可排序 / 可求和的载体。
    /// </para>
    /// <para>
    /// <b>DateTimeOffset → TEXT（UTC 文本）</b>：契约是「瞬时相等」，而 SQLite 的文本比较是
    /// <b>字符串</b>语义 —— 同一瞬时若写成不同偏移（<c>+08:00</c> / <c>-05:00</c>）字符串不等，
    /// 相等查询就会静默返回 0 行。故写入前统一转 UTC（<c>… +00:00</c>），偏移归一成 0。
    /// 实测：这样才能让「跨偏移相等查询」成立（真库用例 `带偏移时间_跨偏移相等查询`）。
    /// </para>
    /// </summary>
    public sealed partial class SqliteDialect : ITimeSpanDialect, IDateTimeOffsetDialect, ICalendarTypeDialect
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

        /// <summary>不支持「时刻语义」开关（本方言用 ticks 承载，没有 time 类型）。</summary>
        bool ITimeSpanDialect.SupportsTimeSpanAsTime
        {
            get { return false; }
        }

        /// <inheritdoc />
        DateTimeOffsetStorage IDateTimeOffsetDialect.DateTimeOffsetStorage
        {
            get { return DateTimeOffsetStorage.Text; }
        }
    }
}
