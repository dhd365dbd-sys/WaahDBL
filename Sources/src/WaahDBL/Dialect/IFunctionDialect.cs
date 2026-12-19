using System.Collections.Generic;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 标量函数的方言翻译钩子（D49 拆分的独立小接口）。
    /// <para>
    /// C# 6.0 没有 default interface members，所以这类"可选能力"不能挂进 <see cref="IDialect"/>
    /// 给默认实现。取值方式（V18 §4）：渲染器先看能力标志，再对方言做 <c>as IFunctionDialect</c>
    /// 转型取用；标志 ✅ 却转型失败 → 构建期抛（说明 provider 漏实现了自己宣称的能力）。
    /// </para>
    /// <para>
    /// 本接口的职责是<b>函数名翻译</b>，不是函数语义改写——每个 <see cref="SqlNode.SqlFunction"/>
    /// 都必须在五库有统一语义，语义有分歧的函数不该进函数族，应走 <c>Sql.Raw&lt;T&gt;</c> 逃生舱。
    /// </para>
    /// </summary>
    public interface IFunctionDialect
    {
        /// <summary>
        /// 把函数族 + 实参翻译为 SQL 文本片段。
        /// </summary>
        /// <param name="function">函数族。</param>
        /// <param name="arguments">已渲染成 SQL 文本的实参（按顺序）。</param>
        /// <param name="metaArguments">
        /// 非表达式元数据实参（可为 null/空），承载枚举常量这类语义标记，
        /// 例如 <c>DateAdd</c> 的 <c>DateUnit.Day</c>。provider 应把它们翻译成方言关键词。
        /// </param>
        /// <returns>完整函数调用文本（如 <c>COALESCE(a, b)</c>）。</returns>
        string RenderFunction(SqlNode.SqlFunction function, IList<string> arguments, IList<object> metaArguments);
    }
}
