using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 集合运算节点（主计划 §4.6）：UNION / UNION ALL / INTERSECT / EXCEPT。
    /// <para>
    /// 左右操作数都是完整的 SELECT（或嵌套的集合运算）。渲染为
    /// <c>SELECT … [OP] SELECT …</c>；Oracle 上 EXCEPT 自动翻 MINUS。
    /// </para>
    /// <para>
    /// <b>结尾排序 / 分页挂在本节点上</b>（V84）：<c>A UNION B ORDER BY x LIMIT 10</c> 里
    /// 那半截属于<b>整个 compound</b>，不是某一条成员 SELECT 的 —— 挂在
    /// <see cref="SelectNode"/> 上就必然要再套一层 <c>SELECT * FROM (…) sq</c>，
    /// 多一层无意义嵌套。挂这里之后五方言都直接渲染成
    /// <c>… UNION … ORDER BY … LIMIT …</c>（SQL Server 用 <c>OFFSET/FETCH</c>，
    /// 因为 <c>TOP</c> 只能跟单条 SELECT，不能跟 compound）。
    /// </para>
    /// <para>
    /// ★ 与「成员自带 top-N」是<b>两件事</b>：<c>Left</c>/<c>Right</c> 若本身是带
    /// <c>OrderBy/Take</c> 的 <see cref="SelectNode"/>，那是成员自己的 query block，
    /// 必须留在该成员内部（SQL Server / SQLite 上还得包派生表）——
    /// 见 <c>SetOperationMemberWrapper</c>。
    /// </para>
    /// </summary>
    public sealed class SetOperationNode : SqlNodeBase, IWithStatement
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Left != null)
            {
                children.Add(Left);
            }

            if (Right != null)
            {
                children.Add(Right);
            }

            if (OrderBy != null)
            {
                for (int i = 0; i < OrderBy.Count; i++)
                {
                    children.Add(OrderBy[i].Expression);
                }
            }

            if (With != null)
            {
                for (int i = 0; i < With.Count; i++)
                {
                    children.Add(With[i]);
                }
            }


            return children;
        }

        /// <summary>左操作数。</summary>
        public SqlNodeBase Left { get; private set; }

        /// <summary>集合运算符。</summary>
        public SetOperation Operation { get; private set; }

        /// <summary>右操作数。</summary>
        public SqlNodeBase Right { get; private set; }

        /// <summary>
        /// 作用于<b>整个 compound</b> 的排序列表（有序）。空 = 无 ORDER BY。
        /// <para>
        /// ⚠️ 项内的表达式是<b>结果列</b>（裸列名，不带表别名限定符）——
        /// compound 层不存在表别名空间，写 <c>"sq"."Id"</c> 会解析失败。
        /// </para>
        /// </summary>
        public IList<OrderByItem> OrderBy { get; private set; }

        /// <summary>作用于整个 compound 的跳过行数（OFFSET）。null = 不生成。</summary>
        public int? Skip { get; set; }

        /// <summary>作用于整个 compound 的取行数（LIMIT / FETCH）。null = 不生成。</summary>
        public int? Take { get; set; }

        /// <summary>
        /// <b>整个语句的 WITH 定义区</b>（V86）。
        /// <para>
        /// <b>为什么必须挂在这里</b>：<c>WITH</c> 是<b>语句级</b>定义，一条语句只能有一处载体
        /// （<see cref="IWithStatement"/> 的铁律）。此前本节点不实现该接口，于是
        /// 「两侧成员各自带 WITH」的 compound 会渲染成
        /// <c>WITH c AS (…) SELECT … UNION WITH c AS (…) SELECT …</c> ——
        /// <b>中缀 WITH，五方言全部语法错误</b>，且构建期无任何拦截（实测）。
        /// </para>
        /// <para>
        /// ★ <b>构造函数<b>不</b>自动从操作数收集</b>：CTE 体内部的 compound
        /// （<c>WITH RECURSIVE t AS (锚点 UNION 递归成员)</c>）的成员本来就会挂同一份定义
        /// （递归成员要能引用自身）。若构造时无条件收集，那个定义会被提升到定义体内部，
        /// 渲染成 <c>WITH RECURSIVE t AS (… UNION WITH t AS (…))</c> —— 体内部不允许再出现 WITH
        /// （实测：12 条递归 CTE 用例因此变红）。
        /// </para>
        /// <para>
        /// 故「提升」是<b>调用方的显式动作</b>，只由 <c>SetOperationBuilder</c> 在
        /// 「本链将要成为一条完整语句」时执行（见其 <c>ResolveTopNode</c>），
        /// 集合运算被用作 CTE 体时不会经过那里。
        /// </para>
        /// </summary>
        public IList<CteNode> With { get; private set; }

        /// <summary>
        /// 构造集合运算节点。
        /// </summary>
        /// <param name="left">左操作数。</param>
        /// <param name="operation">运算符。</param>
        /// <param name="right">右操作数。</param>
        public SetOperationNode(SqlNodeBase left, SetOperation operation, SqlNodeBase right)
        {
            Left = left;
            Operation = operation;
            Right = right;
            OrderBy = new List<OrderByItem>();
            With = new List<CteNode>();
        }

        /// <summary>
        /// 把操作数上的 WITH 定义<b>按引用</b>并入 <paramref name="target"/>（同一 <see cref="CteNode"/>
        /// 只收一次）。递归穿透嵌套 compound —— <c>a UNION b UNION c</c> 的左边已是 compound。
        /// </summary>
        /// <param name="operand">操作数节点（可为 <c>null</c>）。</param>
        /// <param name="target">目标定义区。</param>
        internal static void CollectWithInto(SqlNodeBase operand, IList<CteNode> target)
        {
            if (operand == null || target == null)
            {
                return;
            }

            SetOperationNode nested = operand as SetOperationNode;
            if (nested != null)
            {
                for (int i = 0; i < nested.With.Count; i++)
                {
                    AppendIfAbsent(nested.With[i], target);
                }

                return;
            }

            IWithStatement statement = operand as IWithStatement;
            if (statement == null)
            {
                return;
            }

            for (int i = 0; i < statement.With.Count; i++)
            {
                AppendIfAbsent(statement.With[i], target);
            }
        }

        private static void AppendIfAbsent(CteNode cte, IList<CteNode> target)
        {
            if (cte == null)
            {
                return;
            }

            for (int i = 0; i < target.Count; i++)
            {
                if (ReferenceEquals(target[i], cte))
                {
                    return;
                }
            }

            target.Add(cte);
        }
    }

    /// <summary>
    /// 集合运算符（主计划 §4.6）。
    /// </summary>
    public enum SetOperation
    {
        /// <summary>UNION（去重）。</summary>
        Union,

        /// <summary>UNION ALL（不去重）。</summary>
        UnionAll,

        /// <summary>INTERSECT（交集）。</summary>
        Intersect,

        /// <summary>EXCEPT（差集；Oracle 自动 MINUS）。</summary>
        Except
    }
}
