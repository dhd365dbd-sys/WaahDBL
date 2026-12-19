using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 聚合函数调用节点（<c>SUM(col)</c>、<c>COUNT(*)</c>、<c>AVG(DISTINCT col)</c> 等）。
    /// <para>
    /// 用于终态方法（Sum/Average/Min/Max/Count/CountDistinct）与 GROUP BY 投影。
    /// 与 <see cref="CountStarNode"/> 的分工：后者是"无参数的 COUNT(*)"的历史特化，
    /// 本节点统一承载所有聚合形态（含参数、含 DISTINCT）。
    /// </para>
    /// </summary>
    public sealed class AggregateNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Argument != null)
            {
                children.Add(Argument);
            }

            if (Filter != null)
            {
                children.Add(Filter);
            }

            return children;
        }

        /// <summary>聚合函数。</summary>
        public AggregateKind Kind { get; private set; }

        /// <summary>聚合对象。null = 无参数形态（如 COUNT(*)、SUM(*)? 不存在但保留）。</summary>
        public SqlNodeBase Argument { get; private set; }

        /// <summary>是否 DISTINCT（SUM(DISTINCT col) / AVG(DISTINCT col) / COUNT(DISTINCT col)）。</summary>
        public bool IsDistinct { get; private set; }

        /// <summary>
        /// <b>条件聚合的过滤谓词</b>（D204）；<c>null</c> = 普通聚合。
        /// <para>
        /// 对应 SQL 标准的 <c>agg(x) FILTER (WHERE c)</c>。本库<b>不让用户写 FILTER</b>
        /// （MySQL / SQL Server / Oracle 都没有这个语法），而是在渲染期统一改写成
        /// <c>agg(CASE WHEN c THEN x END)</c> —— 真库实测二者在五家逐项等价。
        /// </para>
        /// <para>
        /// <b>为什么 AST 保留 Filter 而不是在翻译期就换成 CASE</b>：语义在这里、
        /// 方言形态在渲染器。若哪天要在 PostgreSQL / SQLite 上输出原生 <c>FILTER</c>，
        /// 只需改 <c>RendererBase.RenderAggregate</c> 一处，翻译器与用例都不用动。
        /// </para>
        /// </summary>
        public SqlNodeBase Filter { get; private set; }

        /// <summary>
        /// 构造普通聚合节点。
        /// </summary>
        /// <param name="kind">聚合函数。</param>
        /// <param name="argument">聚合对象，可为 null（COUNT(*)）。</param>
        /// <param name="isDistinct">是否 DISTINCT。</param>
        public AggregateNode(AggregateKind kind, SqlNodeBase argument, bool isDistinct)
            : this(kind, argument, isDistinct, null)
        {
        }

        /// <summary>
        /// 构造聚合节点（可带条件）。
        /// </summary>
        /// <param name="kind">聚合函数。</param>
        /// <param name="argument">聚合对象，可为 null（COUNT(*)）。</param>
        /// <param name="isDistinct">是否 DISTINCT。</param>
        /// <param name="filter">条件聚合的过滤谓词；null = 普通聚合。</param>
        public AggregateNode(AggregateKind kind, SqlNodeBase argument, bool isDistinct, SqlNodeBase filter)
        {
            Kind = kind;
            Argument = argument;
            IsDistinct = isDistinct;
            Filter = filter;
        }
    }

    /// <summary>
    /// 聚合函数族。
    /// </summary>
    public enum AggregateKind
    {
        /// <summary>COUNT。</summary>
        Count,

        /// <summary>SUM。</summary>
        Sum,

        /// <summary>AVG。</summary>
        Average,

        /// <summary>MIN。</summary>
        Min,

        /// <summary>MAX。</summary>
        Max
    }
}
