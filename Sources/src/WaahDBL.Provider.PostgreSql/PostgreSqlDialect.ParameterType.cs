using System;
using System.Data.Common;
using Npgsql;
using NpgsqlTypes;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 的<b>方言专有参数类型</b>（<see cref="IParameterTypeDialect"/>）。
    /// <para>
    /// 只登记 <c>RefCursor</c>。注意 PG 的游标语义与 Oracle 不同：
    /// <list type="bullet">
    /// <item>必须是 <c>INOUT refcursor</c>（要传游标名进去），用
    /// <c>ParameterSpec.Cursor("@cur", "cur")</c>；</item>
    /// <item>游标活在<b>事务内</b>：<c>CALL proc(@cur)</c> 与 <c>FETCH ALL FROM cur</c>
    /// 必须在同一个事务里，否则游标已随事务结束失效。</item>
    /// </list>
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect : IParameterTypeDialect
    {
        /// <inheritdoc />
        public string SupportedParameterTypes
        {
            get { return "RefCursor"; }
        }

        /// <inheritdoc />
        public bool TryApplyParameterType(DbParameter parameter, string providerType)
        {
            if (!string.Equals(providerType, "RefCursor", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            NpgsqlParameter npgsqlParameter = parameter as NpgsqlParameter;
            if (npgsqlParameter == null)
            {
                return false;
            }

            npgsqlParameter.NpgsqlDbType = NpgsqlDbType.Refcursor;
            return true;
        }
    }
}
