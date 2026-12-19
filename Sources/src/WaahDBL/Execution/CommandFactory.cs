using System;
using System.Data;
using System.Data.Common;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// 渲染产物 → <see cref="DbCommand"/>。
    /// <para>
    /// 全程只用 <c>System.Data.Common</c> 抽象，不出现任何驱动类型——
    /// 这是"核心包 0 驱动依赖"（D37）在执行层的具体兑现方式。
    /// </para>
    /// </summary>
    internal static class CommandFactory
    {
        internal static DbCommand Create(
            DbConnection connection, RenderedSql rendered, int commandTimeout, IDialect dialect)
        {
            DbCommand command = connection.CreateCommand();
            command.CommandText = rendered.Sql;

            if (commandTimeout > 0)
            {
                command.CommandTimeout = commandTimeout;
            }

            for (int i = 0; i < rendered.Parameters.Count; i++)
            {
                AddParameter(command, rendered.Parameters[i], dialect);
            }

            // D189：参数加完后再问方言「要不要按名绑定」（判据要看命令文本里的占位符出现次数）。
            IBindByNameDialect bindByName = dialect as IBindByNameDialect;
            if (bindByName != null)
            {
                bindByName.ConfigureParameterBinding(command);
            }

            return command;
        }

        private static void AddParameter(DbCommand command, ParameterSpec spec, IDialect dialect)
        {
            command.Parameters.Add(CreateParameter(command, spec, dialect));
        }

        /// <summary>
        /// 把一个 <see cref="ParameterSpec"/> 翻译成 <see cref="DbParameter"/>（<b>不</b>加进集合）。
        /// <para>
        /// ★ <b>D227 起对外开放（internal）</b>：<c>ProcBuilder</c> 原先自己造参数
        /// （只设 <c>ParameterName</c> / <c>Value</c> / <c>Direction</c>），既不走
        /// <see cref="ParameterBinder"/>、也不用 <see cref="ParameterSpec.Size"/> 规则 ——
        /// 后果是<b>输出参数在 SQL Server 上直接抛</b>（<c>Size 属性具有无效大小值 0</c>）、
        /// <b>在 Oracle 上静默拿空值</b>（值回不来，上层再抛 <c>FormatException</c>）。
        /// 现在两个入口共用这一处翻译，规则只写一份。
        /// </para>
        /// </summary>
        internal static DbParameter CreateParameter(DbCommand command, ParameterSpec spec, IDialect dialect)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = spec.Name;

            // 方向：渲染产物恒为 Input（SQL 里没有 OUT 参数这回事），但规格是公共类型 ——
            // 有人手工拼 RenderedSql 喂进来时必须照搬，否则「声明了 Output 却被静默当输入」。
            ParameterDirectionGuard.EnsureSupported(dialect, spec.Direction);
            parameter.Direction = spec.Direction;

            // 方言适配（见 ParameterBinder）：一次拿到「实际类型 + 实际值」。
            // 实际类型为 null = 不声明，交给驱动按值推断（PG 的 TimeSpan → interval 就是这种）。
            DbType? effectiveType;
            object boundValue;
            ParameterBinder.Resolve(dialect, spec.DbType, spec.ClrType, spec.Value, out effectiveType, out boundValue);

            // SQLite 的 decimal 要按 REAL 绑定，否则 Microsoft.Data.Sqlite 会绑成 TEXT，
            // 与「无列亲和性的表达式」比较时恒 false。
            bool decimalToReal = spec.DbType.HasValue
                && spec.DbType.Value == DbType.Decimal
                && effectiveType == DbType.Double;

            if (effectiveType.HasValue)
            {
                parameter.DbType = effectiveType.Value;
            }

            if (spec.Size.HasValue)
            {
                parameter.Size = spec.Size.Value;
            }

            // double 没有 precision/scale 概念；decimal→REAL 时不再设，避免驱动按十进制语义处理。
            if (!decimalToReal)
            {
                if (spec.Precision.HasValue)
                {
                    parameter.Precision = spec.Precision.Value;
                }

                if (spec.Scale.HasValue)
                {
                    parameter.Scale = spec.Scale.Value;
                }
            }

            // null → DBNull：ADO.NET 在收到裸 null 时会抛，且 IS NULL 语义要求 DBNull。
            parameter.Value = boundValue;

            // 方言专有类型（如 RefCursor），与 AddRawParameter 同一收口。
            ParameterTypeBinder.Apply(dialect, parameter, spec.ProviderType);

            // 按值类型补专有类型（Oracle 的 TimeSpan → IntervalDS），D180。
            ParameterTypeBinder.ApplyForValue(dialect, parameter, spec.Value, spec.ClrType);

            return parameter;
        }
    }
}
