using System;
using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <c>Sql.Raw</c> 片段文本的最终装配（P69）。
    /// 源码一份，编译进各 provider / 测试程序集自己的 DLL
    /// （与 <see cref="SqlWriter"/> / <see cref="PrettyLayout"/> / <see cref="OrderByNullsWriter"/> 同约定）。
    /// <para>
    /// 只做两件事：① 给片段套一层括号；② 把片段里<b>已登记</b>的 <c>@名字</c> 占位换成本方言的物理参数名。
    /// 片段的其余内容一律原样输出——它本来就是「用户自担风险」的显式标记。
    /// </para>
    /// </summary>
    internal static class RawFragmentWriter
    {
        /// <summary>
        /// 装配片段文本。
        /// <para>
        /// <b>括号</b>：片段一律渲染为 <c>( 片段 )</c>。否则
        /// <c>x.A == 1 &amp;&amp; Sql.Raw&lt;bool&gt;("B = 2 OR C = 3")</c> 会按 SQL 运算符优先级
        /// 变成 <c>a = @p0 AND B = 2 OR C = 3</c>，<b>静默改变语义</b>。
        /// </para>
        /// <para>
        /// <b>占位符</b>：只替换<b>本节点登记的</b>那几个名字（名字来自 <c>Sql.Param</c> 载体，
        /// 不是从片段文本里猜的），且按名字长度<b>降序</b>替换
        /// （<c>@qty10</c> 必须先于 <c>@qty</c>，否则前者会被后者截成 <c>:qty</c> + <c>"10"</c>）。
        /// 刻意<b>不</b>复用 <c>NativeSql.TranslatePlaceholders</c> 的全量 <c>@</c> → <c>:</c> 替换：
        /// 那条路径服务的是「整条原生 SQL」，会把片段里的 <c>@@变量</c> 与字符串字面量中的 <c>@</c>
        /// 一并改掉。两者是两套契约，不要合并。
        /// </para>
        /// <para>
        /// ⚠️ 替换是<b>朴素</b>的 <c>string.Replace</c>，看不见上下文 —— 字符串字面量 / 注释里的
        /// <c>@同名</c> 会被一并改写。这一格由<b>构建期</b>拦（Feature = <c>Raw 片段字面量</c>），
        /// 不在这里兜：渲染期已经看不到「哪段是字面量」之外的信息，能做这个判断的只有翻译器。
        /// </para>
        /// </summary>
        /// <param name="sql">片段原文（用户手写，可含 <c>@名字</c> 占位）。</param>
        /// <param name="parameters">片段登记的参数（名字来自 <c>Sql.Param</c>，如 <c>qty</c> / <c>status</c>）。</param>
        /// <param name="parameterPrefix">本方言的参数前缀（Oracle 是 <c>:</c>，其余四家是 <c>@</c>）。</param>
        internal static string Render(string sql, IList<ParamNode> parameters, string parameterPrefix)
        {
            if (sql == null)
            {
                throw new ArgumentNullException("sql");
            }

            string text = sql;

            if (parameters != null && parameters.Count > 0)
            {
                string[] names = new string[parameters.Count];
                for (int i = 0; i < parameters.Count; i++)
                {
                    names[i] = parameters[i].Name;
                }

                // 长度降序 —— 先长后短，让 @qty10 先于 @qty 被替换。
                Array.Sort(names, delegate (string left, string right)
                {
                    int byLength = right.Length.CompareTo(left.Length);
                    return byLength != 0 ? byLength : string.CompareOrdinal(left, right);
                });

                for (int i = 0; i < names.Length; i++)
                {
                    text = text.Replace("@" + names[i], parameterPrefix + names[i]);
                }
            }

            return "(" + text + ")";
        }
    }
}
