using System;
using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 原生 SQL 片段节点（<c>Sql.Raw</c> 逃生舱，主计划 §5.6 的表达式级姊妹）。
    /// <para>
    /// <b>定位</b>：当某段 SQL 无法用受支持的能力表达（方言专有函数、非标语法）时，
    /// 由用户显式手写片段并嵌入表达式树。它不是常规路径，是"最后一道门"。
    /// </para>
    /// <para>
    /// <b>安全性</b>：<b>片段文本</b>由用户显式提供、原样输出——它不参与转义与标识符引用，
    /// 这是本节点显式的"用户自担风险"标记（也是「片段是方言专有文本」这条约束的由来）。
    /// </para>
    /// <para>
    /// ⚠️ <b>但值仍然是参数化的</b>：片段里的 <c>@名字</c> 占位由 <c>Sql.Raw&lt;T&gt;</c>
    /// 的载体实参（<c>Sql.Param("名字", 值)</c>）提供，随 <see cref="Parameters"/> 走执行层绑定。<b>不要</b>把值直接拼进片段文本
    /// （那才是绕过"常量一律参数化"铁律、真正打开注入面的写法）。
    /// </para>
    /// </summary>
    public sealed class RawNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Parameters != null)
            {
                for (int i = 0; i < Parameters.Count; i++)
                {
                    children.Add(Parameters[i]);
                }
            }


            return children;
        }

        /// <summary>SQL 片段文本（原样输出，不转义、不引用；渲染时由 <c>RawFragmentWriter</c> 统一套一层括号）。</summary>
        public string Sql { get; private set; }

        /// <summary>片段内的参数占位（名字由 <c>Sql.Param</c> 登记，对应片段文本里的 <c>@名字</c>）。</summary>
        public IList<ParamNode> Parameters { get; private set; }

        /// <summary>
        /// 片段的<b>声明值类型</b>（即 <c>Sql.Raw&lt;T&gt;</c> 里的 <c>T</c>），可为 null。
        /// <para>
        /// <b>为什么节点需要记住它</b>（D224）：片段文本是任意字符串，渲染器无法从中推断类型；
        /// 而「值位是否合法」恰好<b>取决于类型</b> —— <c>bool</c> 在 SQL Server / Oracle 上
        /// <b>没有值类型</b>，所以 <c>Sql.Raw&lt;bool&gt;("1 = 1")</c> 出现在投影位会渲染出
        /// <c>SELECT (1 = 1)</c>，在这两家是运行期语法错。守卫靠这个属性才认得出它。
        /// </para>
        /// </summary>
        public Type ClrType { get; private set; }

        /// <summary>
        /// 构造原生片段节点。
        /// </summary>
        /// <param name="sql">SQL 片段。</param>
        /// <param name="parameters">参数占位列表，可为空。</param>
        /// <param name="clrType">片段的声明值类型（<c>Sql.Raw&lt;T&gt;</c> 的 <c>T</c>），可为 null。</param>
        public RawNode(string sql, IList<ParamNode> parameters, Type clrType)
        {
            Sql = sql;
            Parameters = parameters ?? new List<ParamNode>();
            ClrType = clrType;
        }
    }
}
