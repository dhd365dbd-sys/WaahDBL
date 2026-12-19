using System;
using System.Data.Common;
using Oracle.ManagedDataAccess.Client;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// Oracle 的<b>时长 / 带偏移时间</b>存储形态（D180）。
    /// <para>
    /// <b>TimeSpan → <c>INTERVAL DAY TO SECOND</c></b>：原生时长类型（可负、可跨天），
    /// 精度微秒。参数必须显式指定 <c>OracleDbType.IntervalDS</c> ——
    /// 实测绑 <c>DbType.Time</c> 会得到 <c>ORA-50028: Invalid parameter binding</c>，
    /// 而 <c>DbType</c> 枚举里根本没有「间隔」这一项，故由本方言在绑定期自动补上。
    /// </para>
    /// <para>
    /// <b>DateTimeOffset → <c>TIMESTAMP WITH TIME ZONE</c></b>：原生带时区类型，偏移保留。
    /// </para>
    /// </summary>
    public sealed partial class OracleDialect : ITimeSpanDialect, IDateTimeOffsetDialect, ICalendarTypeDialect,
        IParameterValueTypeDialect
    {
        /// <summary>
        /// Oracle 驱动<b>不收</b> <c>DateOnly</c>（实测 <c>ArgumentException: Value does not fall
        /// within the expected range</c>；带 <c>DbType.Date</c> 时是 <c>InvalidCastException</c>，
        /// 因为 <c>DateOnly</c> 不实现 <c>IConvertible</c>）⇒ 转 <c>DateTime</c> 后按 <c>DATE</c> 绑。
        /// </summary>
        DateOnlyStorage ICalendarTypeDialect.DateOnlyStorage
        {
            get { return DateOnlyStorage.DateTime; }
        }

        /// <summary>
        /// Oracle <b>没有 TIME 类型</b>，驱动也不收 <c>TimeOnly</c>（实测 <c>ORA-50028</c>）⇒
        /// 转 <c>TimeSpan</c> 并绑 <c>IntervalDS</c>（与 <c>TimeSpan</c> 的载体一致，
        /// 列建成 <c>INTERVAL DAY TO SECOND</c>）。
        /// </summary>
        TimeOnlyStorage ICalendarTypeDialect.TimeOnlyStorage
        {
            get { return TimeOnlyStorage.Interval; }
        }

        /// <inheritdoc />
        TimeSpanStorage ITimeSpanDialect.TimeSpanStorage
        {
            get { return TimeSpanStorage.Interval; }
        }

        /// <summary>不支持「时刻语义」开关（Oracle 没有独立的 TIME 类型）。</summary>
        bool ITimeSpanDialect.SupportsTimeSpanAsTime
        {
            get { return false; }
        }

        /// <inheritdoc />
        DateTimeOffsetStorage IDateTimeOffsetDialect.DateTimeOffsetStorage
        {
            get { return DateTimeOffsetStorage.Native; }
        }

        /// <summary>
        /// <c>TimeSpan</c> → <c>OracleDbType.IntervalDS</c>（D180）。
        /// <para>
        /// <b>为什么必须在这里做</b>：<c>DbType</c> 是跨库公共枚举，没有「间隔」值；
        /// 用户也不可能为每个参数手写 provider 类型 —— 值类型已经足够判断。
        /// </para>
        /// </summary>
        bool IParameterValueTypeDialect.TryApplyParameterValueType(DbParameter parameter, Type clrType)
        {
            // TimeSpan = 时长；TimeOnly = 时刻（没有 TIME 类型，也落 IntervalDS）。
            // ⚠️ 判据用的是**原值类型**（ParameterBinder 已把 TimeOnly 转成 TimeSpan，
            //    但 ApplyForValue 拿到的是 spec.Value，即转换前的值）。
            if (clrType != typeof(TimeSpan) && clrType != typeof(TimeOnly))
            {
                return false;
            }

            OracleParameter oracleParameter = parameter as OracleParameter;
            if (oracleParameter == null)
            {
                return false;   // 不是 ODP.NET 的参数（不该发生）⇒ 交给调用方，别猜
            }

            oracleParameter.OracleDbType = OracleDbType.IntervalDS;
            return true;
        }

        /// <summary>
        /// <b>空值</b>形态（D182）：<c>TimeOnly</c> 的声明类型是 <c>DbType.Time</c>，而 Oracle 没有
        /// TIME 类型、列是 <c>INTERVAL DAY TO SECOND</c> ⇒ 必须显式给 <c>IntervalDS</c>。
        /// <para>
        /// 实测：<c>NULL + DbType.Time</c> 报 <c>ORA-00932</c>（应为 INTERVAL，却获得 TIMESTAMP）；
        /// <c>NULL + IntervalDS</c> 正常。<b>不能靠「不声明类型」绕</b> —— 多行插入在 Oracle 上渲染成
        /// <c>INSERT ... SELECT :p0, :p1 FROM dual UNION ALL SELECT :p2, :p3 FROM dual</c>，
        /// 无类型的 NULL 与另一行的强类型参数凑不成同一列类型，直接 <c>ORA-01790</c>（真库实测）。
        /// </para>
        /// </summary>
        bool IParameterValueTypeDialect.TryApplyParameterNullType(DbParameter parameter, Type clrType)
        {
            // 时长与时刻在 Oracle 上都落 INTERVAL DAY TO SECOND；两者的 CLR 类型是唯一线索
            // （DbType 里一个声明成 Int64、一个声明成 Time，都不是「间隔」）。
            Type naked = clrType == null ? null : Nullable.GetUnderlyingType(clrType) ?? clrType;
            if (naked != typeof(TimeSpan) && naked != typeof(TimeOnly))
            {
                return false;
            }

            OracleParameter oracleParameter = parameter as OracleParameter;
            if (oracleParameter == null)
            {
                return false;
            }

            oracleParameter.OracleDbType = OracleDbType.IntervalDS;
            return true;
        }
    }
}
