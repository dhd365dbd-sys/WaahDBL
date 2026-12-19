namespace WaahDBL
{
    /// <summary>
    /// 日期时间"取部分/加增量/截断"的单位（主计划 §4.14.6）。
    /// <para>
    /// 用于 <c>Sql.Func.DateAdd</c> / <c>DatePart</c> / <c>DateTrunc</c>。
    /// 与 <see cref="ElapsedUnit"/> 的分工：本枚举覆盖日历单位（年/月/周/日/时/分/秒），
    /// 后者只覆盖"固定秒数"单位（日/时/分/秒），因为 DateDiff 的周/月/年跨库语义不一致。
    /// </para>
    /// </summary>
    public enum DateUnit
    {
        /// <summary>年。</summary>
        Year,

        /// <summary>月。</summary>
        Month,

        /// <summary>周。</summary>
        Week,

        /// <summary>日。</summary>
        Day,

        /// <summary>时。</summary>
        Hour,

        /// <summary>分。</summary>
        Minute,

        /// <summary>秒。</summary>
        Second
    }

    /// <summary>
    /// 日期时间"求差"的单位（主计划 §4.14.6）。
    /// <para>
    /// 只收录"固定秒数"单位（日/时/分/秒），因为周/月/年的天数不固定，
    /// 五库对"两个日期差多少个月"的语义不一致，无法收敛成同一 SQL 形态。
    /// </para>
    /// </summary>
    public enum ElapsedUnit
    {
        /// <summary>日（86400 秒）。</summary>
        Day,

        /// <summary>时（3600 秒）。</summary>
        Hour,

        /// <summary>分（60 秒）。</summary>
        Minute,

        /// <summary>秒。</summary>
        Second
    }
}
