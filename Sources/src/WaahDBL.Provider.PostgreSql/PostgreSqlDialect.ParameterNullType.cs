using System;
using System.Data.Common;
using Npgsql;
using NpgsqlTypes;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 的空值参数类型补全（D214）。
    /// <para>
    /// <b>问题（真库实测 2026-11-10，PG 18.6）</b>：PostgreSQL 对「无上下文位置」的
    /// <c>unknown</c> 参数拒绝做类型推断，直接抛
    /// <c>42P08 无法确定参数 $1 的数据类型</c>：
    /// </para>
    /// <code>
    /// SELECT CASE WHEN $1 IS NULL THEN 1 ELSE 2 END          -- 42P18：无法确定类型
    /// SELECT CASE WHEN $1 IS NULL OR $2 IS NULL THEN NULL
    ///             ELSE GREATEST(1, $1, $2) END               -- 42P08：同样失败
    /// </code>
    /// <para>
    /// 第二条值得注意：<b>即使 GREATEST 能提供上下文也没用</b> —— PG 先解析
    /// <c>CASE WHEN</c> 里的条件，此时 <c>$1</c> 仍是 unknown，于是整条语句在解析期就失败。
    /// 而 <c>IS NULL</c> 本身不约束类型，所以「把 NULL 参数用在 IS NULL 里」这条路
    /// 在 PG 上必须由客户端把类型说明白。
    /// </para>
    /// <para>
    /// <b>为什么必须由本 provider 补</b>：核心层的 <c>ParameterBinder</c>（internal）刻意在
    /// 「方言没有对应 <c>DbType</c>」时不声明类型（PG 的 <c>interval</c> 就没有中立 DbType），
    /// 把决定权留给驱动 —— 而驱动对 <c>DBNull</c> 也没有线索。扩展点
    /// <see cref="IParameterValueTypeDialect.TryApplyParameterNullType"/> 就是为这种情况留的
    /// （Oracle 用它补 <c>IntervalDS</c>，D182）。
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect : IParameterValueTypeDialect
    {
        /// <summary>
        /// 非空值不在这里处理：中立声明 + 驱动的值推断已经够用
        /// （<c>TimeSpan</c> 会被 Npgsql 直接映射成 <c>interval</c>）。
        /// </summary>
        bool IParameterValueTypeDialect.TryApplyParameterValueType(DbParameter parameter, Type clrType)
        {
            return false;
        }

        /// <summary>
        /// 空值时按<b>声明的 CLR 类型</b>补 <c>NpgsqlDbType</c>。
        /// <para>
        /// 只覆盖「PG 有明确同名类型」的 CLR 类型；其余返回 <c>false</c>（保持不声明），
        /// 以免把本来能被上下文推断好的参数写死成不兼容的类型
        /// （例如 <c>jsonb</c> 列上的 unknown 参数是可推断的，硬写 <c>text</c> 反而会失败）。
        /// </para>
        /// </summary>
        bool IParameterValueTypeDialect.TryApplyParameterNullType(DbParameter parameter, Type clrType)
        {
            NpgsqlParameter npgsqlParameter = parameter as NpgsqlParameter;
            if (npgsqlParameter == null || clrType == null)
            {
                return false;
            }

            Type naked = Nullable.GetUnderlyingType(clrType) ?? clrType;
            NpgsqlDbType? mapped = MapNullParameterType(naked);
            if (!mapped.HasValue)
            {
                return false;
            }

            npgsqlParameter.NpgsqlDbType = mapped.Value;
            return true;
        }

        /// <summary>
        /// CLR 类型 → PG 类型。刻意<b>不做</b> char / object / 自定义类型的映射：
        /// 拿不准就不声明，让上下文去推断。
        /// </summary>
        /// <param name="naked">已剥掉 <see cref="Nullable{T}"/> 的 CLR 类型。</param>
        /// <returns>PG 专有类型；不认识返回 null。</returns>
        private static NpgsqlDbType? MapNullParameterType(Type naked)
        {
            if (naked == typeof(bool)) { return NpgsqlDbType.Boolean; }
            if (naked == typeof(byte)) { return NpgsqlDbType.Smallint; }   // PG 没有 tinyint
            if (naked == typeof(short)) { return NpgsqlDbType.Smallint; }
            if (naked == typeof(int)) { return NpgsqlDbType.Integer; }
            if (naked == typeof(uint)) { return NpgsqlDbType.Bigint; }     // 与 uint 的绑定载体一致
            if (naked == typeof(long)) { return NpgsqlDbType.Bigint; }
            if (naked == typeof(float)) { return NpgsqlDbType.Real; }
            if (naked == typeof(double)) { return NpgsqlDbType.Double; }
            if (naked == typeof(decimal)) { return NpgsqlDbType.Numeric; }
            if (naked == typeof(string)) { return NpgsqlDbType.Text; }
            if (naked == typeof(Guid)) { return NpgsqlDbType.Uuid; }
            if (naked == typeof(DateTime)) { return NpgsqlDbType.Timestamp; }
            if (naked == typeof(DateTimeOffset)) { return NpgsqlDbType.TimestampTz; }
            if (naked == typeof(TimeSpan)) { return NpgsqlDbType.Interval; }
            if (naked == typeof(byte[])) { return NpgsqlDbType.Bytea; }
            if (naked == typeof(DateOnly)) { return NpgsqlDbType.Date; }
            if (naked == typeof(TimeOnly)) { return NpgsqlDbType.Time; }

            return null;
        }
    }
}
