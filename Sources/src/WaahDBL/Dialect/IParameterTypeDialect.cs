using System.Data.Common;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>方言专有参数类型</b>钩子 —— 把「逻辑类型名」（如 <c>RefCursor</c>）落到 <c>DbParameter</c> 上。
    /// <para>
    /// <b>为什么需要它</b>：<see cref="ParameterSpec.DbType"/> 是 <see cref="System.Data.DbType"/>，
    /// 那是<b>跨库的公共枚举</b>，表达不了 provider 专有类型 —— Oracle 的
    /// <c>OracleDbType.RefCursor</c>、Npgsql 的 <c>NpgsqlDbType.Refcursor / Jsonb</c> 都没有对应值。
    /// 结果就是「存储过程返回结果集」在 Oracle / PostgreSQL 上<b>根本无法表达</b>：
    /// 它们的存储过程只能通过游标返回结果集，而游标参数只能用专有类型声明。
    /// </para>
    /// <para>
    /// <b>为什么用字符串而不是 <c>object</c>/枚举</b>：枚举类型在各 provider 程序集里，
    /// 核心包不能依赖它们（D37：核心包 0 驱动依赖）。字符串是「逃生舱」的既有惯例
    /// （<c>[Column(DbType = "varchar")]</c> 同理），由<b>方言自己</b>翻译成它的枚举。
    /// </para>
    /// <para>
    /// <b>不认识就必须返回 false</b>（调用方据此抛 <see cref="NotSupportedException"/>），
    /// 绝不能"尽力而为地当普通参数绑" —— 那会让一个游标参数变成 NULL 输出参数，
    /// 调用方拿到的是空结果集而不是错误。
    /// </para>
    /// </summary>
    public interface IParameterTypeDialect
    {
        /// <summary>
        /// 本方言支持的类型名（逗号分隔，用于报错与文档）。如 <c>"RefCursor"</c>。
        /// </summary>
        string SupportedParameterTypes { get; }

        /// <summary>
        /// 把类型名落到 <paramref name="parameter"/> 上。
        /// </summary>
        /// <param name="parameter">已建好（名称 / 方向 / 值已设）的驱动参数。</param>
        /// <param name="providerType">逻辑类型名，如 <c>RefCursor</c>（大小写不敏感）。</param>
        /// <returns><c>true</c> = 已应用；<c>false</c> = 不认识（调用方抛）。</returns>
        bool TryApplyParameterType(DbParameter parameter, string providerType);
    }
}
