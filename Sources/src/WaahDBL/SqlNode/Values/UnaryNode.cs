using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 一元运算节点（含 IS NULL / IS NOT NULL）。
    /// </summary>
    public sealed class UnaryNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Operand != null)
            {
                children.Add(Operand);
            }


            return children;
        }

        /// <summary>运算符。</summary>
        public UnaryOperator Operator { get; private set; }

        /// <summary>操作数。</summary>
        public SqlNodeBase Operand { get; private set; }

        /// <summary>
        /// 构造一元运算节点。
        /// </summary>
        /// <param name="operator">运算符。</param>
        /// <param name="operand">操作数。</param>
        public UnaryNode(UnaryOperator @operator, SqlNodeBase operand)
        {
            Operator = @operator;
            Operand = operand;
        }
    }
}
