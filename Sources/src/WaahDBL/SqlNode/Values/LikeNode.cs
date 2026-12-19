using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// LIKE 谓词节点（主计划 §4.17.1）。
    /// <para>
    /// 与 <see cref="BinaryOperator.Like"/> 的分工：后者是"裸 LIKE"（模式不经转义，
    /// 用户自负语义，如 <c>Sql.Func.Like</c> 的 pattern）；本节点是 <c>Contains / StartsWith /
    /// EndsWith</c> 的产物，模式已经过通配符转义，且必须带 <c>ESCAPE</c> 子句才能让转义生效。
    /// </para>
    /// </summary>
    public sealed class LikeNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Operand != null)
            {
                children.Add(Operand);
            }

            if (Pattern != null)
            {
                children.Add(Pattern);
            }


            return children;
        }

        /// <summary>被匹配的表达式（列）。</summary>
        public SqlNodeBase Operand { get; private set; }

        /// <summary>模式（已转义，参数化）。</summary>
        public SqlNodeBase Pattern { get; private set; }

        /// <summary>是否取反（NOT LIKE）。</summary>
        public bool Negated { get; private set; }

        /// <summary>转义字符（如 <c>\</c>）。转义已体现在 Pattern 里，这里供渲染 ESCAPE 子句用。</summary>
        public char EscapeChar { get; private set; }

        /// <summary>
        /// 构造 LIKE 节点。
        /// </summary>
        /// <param name="operand">被匹配表达式。</param>
        /// <param name="pattern">已转义的模式。</param>
        /// <param name="negated">是否 NOT LIKE。</param>
        /// <param name="escapeChar">转义字符。</param>
        public LikeNode(SqlNodeBase operand, SqlNodeBase pattern, bool negated, char escapeChar)
        {
            Operand = operand;
            Pattern = pattern;
            Negated = negated;
            EscapeChar = escapeChar;
        }
    }
}
