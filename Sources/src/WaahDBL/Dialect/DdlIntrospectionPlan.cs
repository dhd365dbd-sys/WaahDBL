using System;
using System.Collections.Generic;
using System.Data.Common;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 一条表结构读取查询的计划（D365）：已渲染 SQL + 参数规格。
    /// <para>
    /// 与 <c>QualifiedTableName</c> 同一性质 —— 它是「方言实现者的工具」，
    /// 公开只是为了让独立程序集里的 provider 能构造它，不是业务 API。
    /// </para>
    /// </summary>
    public sealed class DdlIntrospectionPlan
    {
        /// <summary>查询 SQL（已带方言参数占位符）。</summary>
        public string Sql { get; private set; }

        /// <summary>参数规格（名字必须与 SQL 里的占位符逐字一致）。</summary>
        public IList<ParameterSpec> Parameters { get; private set; }

        /// <summary>
        /// 执行前对<b>底层驱动命令</b>做的额外配置，可为 <c>null</c>。
        /// <para>
        /// 给「必须在命令行上设值、SQL 里表达不了」的驱动选项用 —— 目前只有 Oracle：
        /// <c>DATA_DEFAULT</c> 是 <c>LONG</c>，ODP.NET 默认 <c>InitialLONGFetchSize = 0</c>
        /// 会把值静默读成空串，必须设成 <c>-1</c>。
        /// </para>
        /// </summary>
        public Action<DbCommand> ConfigureCommand { get; private set; }

        /// <summary>构造查询计划。</summary>
        /// <param name="sql">查询 SQL。</param>
        /// <param name="parameters">参数规格；可为空集合。</param>
        /// <param name="configureCommand">底层命令的额外配置（可空）。</param>
        public DdlIntrospectionPlan(
            string sql, IList<ParameterSpec> parameters, Action<DbCommand> configureCommand = null)
        {
            Sql = sql;
            Parameters = parameters;
            ConfigureCommand = configureCommand;
        }
    }
}
