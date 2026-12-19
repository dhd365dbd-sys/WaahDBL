using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// CASE 表达式节点（主计划 §4.13 / V39）。
    /// <para>
    /// 两形态共用本节点，靠 <see cref="Operand"/> 区分：
    /// </para>
    /// <list type="bullet">
    /// <item><b>搜索式</b>：<c>Operand == null</c> ⇒ <c>CASE WHEN 条件 THEN 值 … END</c>
    /// （<see cref="Whens"/> 里每条的 <c>Condition</c> 是条件）；</item>
    /// <item><b>简单式</b>：<c>Operand != null</c> ⇒ <c>CASE 操作数 WHEN 值 THEN 结果 … END</c>
    /// （<see cref="Whens"/> 里每条的 <c>Condition</c> 承载的是<b>被比较的值</b>，不是条件）。</item>
    /// </list>
    /// <para>
    /// ⚠️ 历史上本节点注释曾自称「简单式刻意不做」，与主计划 §4.13 / Q22 的承诺相左 ——
    /// V39 已按承诺补齐，并把两形态拆成两个<b>不可混用</b>的入口（<c>Sql.Case</c> / <c>Sql.CaseWhen</c>）。
    /// </para>
    /// </summary>
    public sealed class CaseNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Operand != null)
            {
                children.Add(Operand);
            }

            if (Whens != null)
            {
                for (int i = 0; i < Whens.Count; i++)
                {
                    // 分支不是 SqlNodeBase 子类型（CaseWhen），在这里展开它的两个子节点。
                    if (Whens[i].Condition != null)
                    {
                        children.Add(Whens[i].Condition);
                    }

                    if (Whens[i].Result != null)
                    {
                        children.Add(Whens[i].Result);
                    }
                }
            }

            if (Else != null)
            {
                children.Add(Else);
            }


            return children;
        }

        /// <summary>
        /// 简单式的操作数（<c>CASE</c> 与首个 <c>WHEN</c> 之间的表达式）。
        /// <para>null = 搜索式（无操作数），此时渲染为 <c>CASE WHEN …</c>。</para>
        /// </summary>
        public SqlNodeBase Operand { get; set; }

        /// <summary>WHEN 分支（有序）。每个分支 = 条件（搜索式）或值（简单式） + 结果。</summary>
        public IList<CaseWhen> Whens { get; private set; }

        /// <summary>ELSE 值。null = 不生成 ELSE（SQL 语义为 ELSE NULL）。</summary>
        public SqlNodeBase Else { get; set; }

        /// <summary>
        /// 构造 CASE 节点。
        /// </summary>
        public CaseNode()
        {
            Whens = new List<CaseWhen>();
        }
    }

    /// <summary>
    /// CASE 的单个分支。
    /// <para>
    /// <see cref="Condition"/> 的含义随宿主 <see cref="CaseNode.Operand"/> 而定：
    /// 搜索式（<c>Operand == null</c>）时是<b>布尔条件</b>；简单式时是<b>被比较的值</b>。
    /// 渲染时统一走 <c>WHEN &lt;本节点&gt; THEN &lt;Result&gt;</c>，两种含义的 SQL 位置相同。
    /// </para>
    /// </summary>
    public sealed class CaseWhen
    {
        /// <summary>条件（搜索式）或值（简单式）。</summary>
        public SqlNodeBase Condition { get; private set; }

        /// <summary>命中的结果表达式。</summary>
        public SqlNodeBase Result { get; private set; }

        /// <summary>
        /// 构造分支。
        /// </summary>
        /// <param name="condition">条件。</param>
        /// <param name="result">结果。</param>
        public CaseWhen(SqlNodeBase condition, SqlNodeBase result)
        {
            Condition = condition;
            Result = result;
        }
    }
}
