using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// JOIN 子句节点（主计划 §4.2）。挂在 <see cref="FromNode.Joins"/> 上，
    /// 左表永远是 From 主表（或前一个 JOIN 的累积结果），右表是本节点的 <see cref="Target"/>。
    /// </summary>
    public sealed class JoinNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Target != null)
            {
                children.Add(Target);
            }

            if (On != null)
            {
                children.Add(On);
            }


            return children;
        }

        /// <summary>JOIN 类型。</summary>
        public JoinType Type { get; private set; }

        /// <summary>右表数据源（表名 + 别名）。</summary>
        public FromNode Target { get; private set; }

        /// <summary>ON 条件。CROSS JOIN 为 null（笛卡尔积无 ON）。</summary>
        public SqlNodeBase On { get; private set; }

        /// <summary>
        /// 构造 JOIN 节点。
        /// </summary>
        /// <param name="type">JOIN 类型。</param>
        /// <param name="target">右表。</param>
        /// <param name="on">ON 条件，可为 null（仅 CROSS）。</param>
        public JoinNode(JoinType type, FromNode target, SqlNodeBase on)
        {
            Type = type;
            Target = target;
            On = on;
        }
    }

    /// <summary>
    /// JOIN 类型族（主计划 §4.2：5 类 JOIN + §4.11：2 类 APPLY）。
    /// </summary>
    public enum JoinType
    {
        /// <summary>INNER JOIN。</summary>
        Inner,

        /// <summary>LEFT JOIN（LEFT OUTER JOIN）。</summary>
        Left,

        /// <summary>RIGHT JOIN（RIGHT OUTER JOIN）。</summary>
        Right,

        /// <summary>FULL JOIN（FULL OUTER JOIN）。</summary>
        Full,

        /// <summary>CROSS JOIN（笛卡尔积，无 ON）。</summary>
        Cross,

        /// <summary>CROSS APPLY（主计划 §4.11，相关子查询，无 ON）。</summary>
        CrossApply,

        /// <summary>OUTER APPLY（主计划 §4.11，相关子查询，等价 LEFT JOIN LATERAL … ON TRUE）。</summary>
        OuterApply
    }
}
