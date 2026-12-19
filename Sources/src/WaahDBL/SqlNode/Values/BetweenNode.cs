using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// <c>col BETWEEN low AND high</c> 节点（主计划 §4.17.2）。
    /// <para>
    /// BETWEEN 等价于 <c>col &gt;= low AND col &lt;= high</c>，五库语义一致；
    /// 单独建模而非改写为 AND，是为了保留 SQL 原形态（更短、且某些库可走索引）。
    /// </para>
    /// </summary>
    public sealed class BetweenNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Operand != null)
            {
                children.Add(Operand);
            }

            if (Low != null)
            {
                children.Add(Low);
            }

            if (High != null)
            {
                children.Add(High);
            }


            return children;
        }

        /// <summary>被判断的表达式。</summary>
        public SqlNodeBase Operand { get; private set; }

        /// <summary>下界。</summary>
        public SqlNodeBase Low { get; private set; }

        /// <summary>上界。</summary>
        public SqlNodeBase High { get; private set; }

        /// <summary>是否取反（NOT BETWEEN）。</summary>
        public bool Negated { get; private set; }

        /// <summary>
        /// 构造 BETWEEN 节点。
        /// </summary>
        /// <param name="operand">被判断的表达式。</param>
        /// <param name="low">下界。</param>
        /// <param name="high">上界。</param>
        /// <param name="negated">是否 NOT BETWEEN。</param>
        public BetweenNode(SqlNodeBase operand, SqlNodeBase low, SqlNodeBase high, bool negated)
        {
            Operand = operand;
            Low = low;
            High = high;
            Negated = negated;
        }
    }
}
