using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// <c>EXISTS (SELECT …)</c> 节点（子查询返回 bool，主计划 §4.3.1）。
    /// <para>
    /// 语义：子查询存在至少一行时为真。渲染为 <c>EXISTS (SELECT 1 …)</c>。
    /// </para>
    /// </summary>
    public sealed class ExistsNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (SubQuery != null)
            {
                children.Add(SubQuery);
            }


            return children;
        }

        /// <summary>子查询（完整的 SELECT 语句节点）。</summary>
        public SelectNode SubQuery { get; private set; }

        /// <summary>是否取反（NOT EXISTS）。</summary>
        public bool Negated { get; private set; }

        /// <summary>构造 EXISTS 节点。</summary>
        public ExistsNode(SelectNode subQuery, bool negated)
        {
            SubQuery = subQuery;
            Negated = negated;
        }
    }

    /// <summary>
    /// <c>col IN (SELECT …)</c> 节点（子查询返回集合，主计划 §4.3.2）。
    /// <para>
    /// 与 <see cref="InNode"/>（本地参数集合）不同：这里的右值是一个 SELECT。
    /// </para>
    /// </summary>
    public sealed class InSubqueryNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Operand != null)
            {
                children.Add(Operand);
            }

            if (SubQuery != null)
            {
                children.Add(SubQuery);
            }


            return children;
        }

        /// <summary>左值（被判断的列/表达式）。</summary>
        public SqlNodeBase Operand { get; private set; }

        /// <summary>子查询（必须投影单列）。</summary>
        public SelectNode SubQuery { get; private set; }

        /// <summary>是否取反（NOT IN）。</summary>
        public bool Negated { get; private set; }

        /// <summary>构造 IN 子查询节点。</summary>
        public InSubqueryNode(SqlNodeBase operand, SelectNode subQuery, bool negated)
        {
            Operand = operand;
            SubQuery = subQuery;
            Negated = negated;
        }
    }

    /// <summary>
    /// 标量子查询节点（在投影列表里，主计划 §4.3.3）。
    /// <para>
    /// 渲染为 <c>(SELECT …)</c>，作为 SELECT 列表里的一列。SQL 要求标量子查询
    /// 恰好返回一行一列，超出行数由数据库报错（ORM 不预检）。
    /// </para>
    /// </summary>
    public sealed class ScalarSubqueryNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (SubQuery != null)
            {
                children.Add(SubQuery);
            }


            return children;
        }

        /// <summary>子查询（完整的 SELECT 语句节点）。</summary>
        public SelectNode SubQuery { get; private set; }

        /// <summary>构造标量子查询节点。</summary>
        public ScalarSubqueryNode(SelectNode subQuery)
        {
            SubQuery = subQuery;
        }
    }
}
