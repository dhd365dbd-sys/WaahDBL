using System;
using System.Data;
using System.Data.Common;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>方言专有参数类型</b>的落地器：把 <see cref="ParameterSpec.ProviderType"/> 交给方言翻译。
    /// <para>
    /// <b>为什么单独收一个类</b>：两条绑参路径（<c>WaahDBLContext.AddRawParameter</c> 与
    /// <c>CommandFactory.AddParameter</c>）都要做这件事。各写一份必然漂移 ——
    /// 而这里的漂移后果是「同一条规格从两个入口进去绑出两种参数」，且不报错。
    /// </para>
    /// <para>
    /// <b>方言不认识就抛</b>（构建期否决）：把 <c>RefCursor</c> 当普通参数绑，等于给 SQL 塞一个
    /// NULL 输出参数 —— 调用方拿到的是空结果集而不是错误，这是最难查的一类问题。
    /// </para>
    /// </summary>
    internal static class ParameterTypeBinder
    {
        /// <summary>
        /// 按<b>值类型</b>补上方言专有参数类型（D180）：<c>TimeSpan</c> 在 Oracle 上必须是
        /// <c>OracleDbType.IntervalDS</c>（<c>DbType</c> 里没有「间隔」这一项）。
        /// <para>
        /// 与 <see cref="Apply"/> 的区别：那个处理<b>用户显式声明</b>的类型名，
        /// 这个由方言自动判断 —— 方言不认识该值类型就静默跳过（不抛），
        /// 因为「没有专有类型」是常态。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="parameter">已设好名称/方向/值的驱动参数。</param>
        /// <param name="value">绑定的原值（可为 null）。</param>
        /// <param name="clrType">
        /// 声明的 CLR 类型。<b>空值时它才是唯一线索</b> —— 没有任何值类型可看，
        /// 只能按声明类型补 provider 专有类型（<c>TimeSpan</c> / <c>TimeOnly</c> → <c>IntervalDS</c>）。
        /// 用 CLR 类型而不是 <c>DbType</c> 是因为后者分不清「时长」与「整数」（两者都声明 <c>Int64</c>）。
        /// </param>
        internal static void ApplyForValue(
            IDialect dialect, DbParameter parameter, object value, Type clrType)
        {
            if (dialect == null || parameter == null)
            {
                return;
            }

            IParameterValueTypeDialect hook = dialect as IParameterValueTypeDialect;
            if (hook == null)
            {
                return;
            }

            if (value == null)
            {
                // NULL 没有值类型可看，只能按**声明的 CLR 类型**补（TimeSpan / TimeOnly → IntervalDS）。
                hook.TryApplyParameterNullType(parameter, clrType);
                return;
            }

            hook.TryApplyParameterValueType(parameter, value.GetType());
        }

        /// <summary>
        /// 应用 <paramref name="providerType"/>；方言不支持则抛 <see cref="NotSupportedException"/>。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="parameter">已设好名称/方向/值的驱动参数。</param>
        /// <param name="providerType">逻辑类型名（如 <c>RefCursor</c>）。</param>
        internal static void Apply(IDialect dialect, DbParameter parameter, string providerType)
        {
            if (string.IsNullOrEmpty(providerType) || parameter == null)
            {
                return;
            }

            IParameterTypeDialect hook = dialect as IParameterTypeDialect;
            if (hook != null && hook.TryApplyParameterType(parameter, providerType))
            {
                return;
            }

            string supported = hook == null ? "该方言没有实现参数类型映射" : "它支持：" + hook.SupportedParameterTypes;

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 不支持参数类型 “" + providerType + "”（" + supported + "）。"
                + "这不是「本框架还没实现」：" + providerType + " 是 provider 专有类型，"
                + "System.Data.DbType 里没有对应值，只能由方言翻译成它自己的枚举。"
                + "可行的替代：① 换用该方言支持的公共类型（DbType 枚举）；"
                + "② 若你要的是「存储过程返回结果集」，Oracle / PostgreSQL 必须用游标参数 —— "
                + "而本方言没实现它，只能改用能返回结果集的形态（如 PostgreSQL 用函数 SELECT * FROM fn()）。",
                "参数类型",
                dialect.Name,
                null);
        }
    }
}
