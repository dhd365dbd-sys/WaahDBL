using System;
using System.Data.Common;
using Oracle.ManagedDataAccess.Client;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// Oracle 的<b>方言专有参数类型</b>（<see cref="IParameterTypeDialect"/>）。
    /// <para>
    /// 只登记 <c>RefCursor</c>：Oracle 的存储过程<b>只能</b>通过 <c>OUT SYS_REFCURSOR</c>
    /// 返回结果集（没有"过程直接 SELECT"这回事），而 <see cref="System.Data.DbType"/> 里
    /// 没有表达游标的值 —— 这就是本钩子存在的唯一理由。
    /// </para>
    /// <para>
    /// <b>为什么只认这一个名字</b>：每多认一个就多一份"声明了却没人验过"的面。
    /// 需要别的（<c>XmlType</c> / <c>Json</c> / <c>IntervalDS</c> 等）时按同样形状加，
    /// 但必须同时补真库用例 —— 否则等于给用户一个没验证过的开关。
    /// </para>
    /// </summary>
    public sealed partial class OracleDialect : IParameterTypeDialect
    {
        /// <inheritdoc />
        public string SupportedParameterTypes
        {
            get { return "RefCursor, IntervalDS"; }
        }

        /// <inheritdoc />
        public bool TryApplyParameterType(DbParameter parameter, string providerType)
        {
            if (string.Equals(providerType, "IntervalDS", StringComparison.OrdinalIgnoreCase))
            {
                // D180：时长（TimeSpan）必须绑 IntervalDS —— DbType 里没有「间隔」这一项。
                OracleParameter intervalParameter = parameter as OracleParameter;
                if (intervalParameter == null)
                {
                    return false;
                }

                intervalParameter.OracleDbType = OracleDbType.IntervalDS;
                return true;
            }

            if (!string.Equals(providerType, "RefCursor", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            OracleParameter oracleParameter = parameter as OracleParameter;
            if (oracleParameter == null)
            {
                return false;   // 不是 ODP.NET 的参数（不该发生）⇒ 交给调用方抛，别猜
            }

            oracleParameter.OracleDbType = OracleDbType.RefCursor;
            return true;
        }
    }
}
