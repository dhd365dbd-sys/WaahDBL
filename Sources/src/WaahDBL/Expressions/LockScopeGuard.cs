using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// V53 守卫：<c>FOR UPDATE</c> 落在<b>不支持的位置</b>时构建期抛 —— 两条互相独立的判据：
    /// <list type="number">
    /// <item><b>集合运算轴</b>：语句级锁与 <c>UNION</c> / <c>UNION ALL</c> / <c>INTERSECT</c> /
    /// <c>EXCEPT</c> 同处一句（<see cref="EnsureNoLockInSetOperation"/>）；</item>
    /// <item><b>非顶层轴</b>：语句级锁落到非顶层 SELECT 里 —— CTE 定义体 / 派生表 / 子查询
    /// （<see cref="EnsureNoLockInSubquery"/>）。</item>
    /// </list>
    /// <para>
    /// <b>为什么两条判据不合并</b>：它们问的是两条<b>互不重叠</b>的轴，逐家取值也不同 ——
    /// MySQL 在「分组」轴宽松、在「集合运算」轴严格，PG 在「集合运算」轴严格、
    /// 在「非顶层」轴反而明文允许甚至推荐 —— 合成一条必然错格。故各自对应一个能力位
    /// （<see cref="DialectCapabilities.SupportsForUpdateWithSetOperation"/> /
    /// <see cref="DialectCapabilities.SupportsForUpdateInSubquery"/>）。
    /// </para>
    /// <para>
    /// ★ <b>为什么是「抛」而不是「省略」</b>：省略 <c>FOR UPDATE</c> 会把"锁"整条丢掉 ⇒
    /// 并发保护<b>变弱</b>（丢的是「操作」，不是「强度」）。对照 <c>SupportsForUpdate</c> 为假的
    /// SQLite：那里是"本就没有等价物"，静默不渲染才是对的（V50B §4 二态表）。
    /// </para>
    /// <para>
    /// ★ <b>为什么写成本类 + 每个落点各挂一行</b>（与 <see cref="LockAggregationGuard"/> 同款纪律）：
    /// 判据<b>只能从 <see cref="SelectNode"/> 读</b>，不能写成某个 builder 的私有方法 ——
    /// 「会形成集合运算」的落点有两处（首次成链 <c>ProjectionBuilder.Combine</c>、
    /// 追加 <c>SetOperationBuilder.Combine</c>），「会把语句嵌成非顶层」的落点也有两处
    /// （<c>CteBody.Combine</c>、<c>SubQueryJoinBuilder</c> 的构造），
    /// 只在其中一处判必然漏掉另一条路径。
    /// </para>
    /// <para>
    /// ★ <b>与渲染期兜底（乙档）的分工</b>：本类是<b>构建期</b>第一道防线，覆盖已知的全部构建路径；
    /// 渲染器的语句嵌套深度计数是第二道，兜住任何绕过构建期钩子的路径。两道并存即「双保险」。
    /// </para>
    /// </summary>
    internal static class LockScopeGuard
    {
        /// <summary>集合运算轴的被否决能力名（供测试精确断言是哪一条防线触发的）。</summary>
        internal const string SetOperationFeature = "FOR UPDATE 挂集合运算";

        /// <summary>非顶层轴的被否决能力名（供测试精确断言是哪一条防线触发的）。</summary>
        internal const string SubqueryFeature = "FOR UPDATE 挂非顶层 SELECT";

        /// <summary>
        /// 集合运算落点校验：即将把两个操作数合成一个集合运算，若<b>任一操作数树</b>里挂着语句级
        /// ForUpdate 族锁，而本方言不允许该组合 ⇒ 构建期抛。
        /// <para>
        /// ★ 判据是<b>递归</b>的：<c>a UNION b UNION c</c> 会向左结合成
        /// <c>(a UNION b) UNION c</c>，故追加时传进来的左操作数本身可能已是
        /// <see cref="SetOperationNode"/> —— 只查顶层两个 <c>SelectNode</c> 会漏掉深处那一处。
        /// </para>
        /// </summary>
        /// <param name="left">左操作数（<c>SelectNode</c> 或嵌套的 <c>SetOperationNode</c>）。</param>
        /// <param name="right">右操作数（同上）。</param>
        /// <param name="dialect">当前方言（取能力位与名字）。</param>
        internal static void EnsureNoLockInSetOperation(SqlNodeBase left, SqlNodeBase right, IDialect dialect)
        {
            if (dialect == null || dialect.Capabilities.SupportsForUpdateWithSetOperation)
            {
                return;
            }

            IList<SelectNode> locked = new List<SelectNode>();
            CollectLockedSelects(left, locked);
            CollectLockedSelects(right, locked);

            if (locked.Count == 0)
            {
                return;
            }

            throw new NotSupportedException(
                BuildSetOperationMessage(dialect.Name, DescribeLockedTargets(locked)),
                SetOperationFeature,
                dialect.Name,
                null);
        }

        /// <summary>
        /// 非顶层落点校验：即将把 <paramref name="node"/> 嵌成<b>非顶层</b>语句
        /// （CTE 定义体 / 派生表 / 子查询），若它挂着语句级 ForUpdate 族锁而本方言不接受 ⇒ 构建期抛。
        /// </summary>
        /// <param name="node">即将被嵌入的语句节点。</param>
        /// <param name="dialect">当前方言。</param>
        /// <param name="site">落点的人话描述（进错误消息，如 <c>CTE "bom" 的定义体</c>）。</param>
        internal static void EnsureNoLockInSubquery(SelectNode node, IDialect dialect, string site)
        {
            if (dialect == null || node == null || dialect.Capabilities.SupportsForUpdateInSubquery)
            {
                return;
            }

            if (!HasStatementLock(node))
            {
                return;
            }

            throw new NotSupportedException(
                BuildSubqueryMessage(dialect.Name, site, DescribeLockedTargets(One(node))),
                SubqueryFeature,
                dialect.Name,
                null);
        }

        /// <summary>
        /// 语句级锁判据：<c>LockType</c> 非 <c>None</c> <b>且</b>目标列表非空。
        /// <para>
        /// ★ 两者必须同时成立 —— 与 <c>LockAggregationGuard.NeedsCheck</c> 同口径：
        /// <c>NoLock</c> 只写表级 <c>FromNode.LockType</c>、不落 <c>ForUpdateTargets</c>，
        /// 故目标列表非空即可认定是 ForUpdate 族；而 <c>LockType</c> 与目标列表同生命周期
        /// （渲染器也按目标列表判空），双条件可挡掉任何半成品状态。
        /// </para>
        /// </summary>
        private static bool HasStatementLock(SelectNode node)
        {
            return node.LockType != LockType.None && node.ForUpdateTargets.Count > 0;
        }

        private static IList<SelectNode> One(SelectNode node)
        {
            IList<SelectNode> only = new List<SelectNode>();
            only.Add(node);
            return only;
        }

        /// <summary>
        /// 递归收集<b>语句级</b>带锁的 <see cref="SelectNode"/>。
        /// <para>
        /// ★ 只走「语句级子结构」（<see cref="SetOperationNode"/> 的左右操作数）——
        /// 不深挖 <c>SelectNode</c> 内部的 FROM / JOIN / 子查询：那些位置由
        /// <see cref="EnsureNoLockInSubquery"/> 负责，两条判据各管一条轴，互不越界。
        /// </para>
        /// </summary>
        private static void CollectLockedSelects(SqlNodeBase node, IList<SelectNode> sink)
        {
            if (node == null)
            {
                return;
            }

            SelectNode select = node as SelectNode;
            if (select != null)
            {
                if (HasStatementLock(select))
                {
                    sink.Add(select);
                }

                return;
            }

            SetOperationNode setOperation = node as SetOperationNode;
            if (setOperation != null)
            {
                CollectLockedSelects(setOperation.Left, sink);
                CollectLockedSelects(setOperation.Right, sink);
            }
        }

        private static string DescribeLockedTargets(IList<SelectNode> locked)
        {
            StringBuilder text = new StringBuilder();

            for (int i = 0; i < locked.Count; i++)
            {
                IList<LockTarget> targets = locked[i].ForUpdateTargets;

                for (int j = 0; j < targets.Count; j++)
                {
                    if (text.Length > 0)
                    {
                        text.Append("、");
                    }

                    string alias = targets[j].Alias;
                    text.Append(string.IsNullOrEmpty(alias) ? "<无别名>" : alias);
                }
            }

            return text.Length == 0 ? "<未知>" : text.ToString();
        }

        private static string BuildSetOperationMessage(string dialectName, string aliases)
        {
            return "FOR UPDATE 不能与集合运算（UNION / UNION ALL / INTERSECT / EXCEPT）同处一条语句 —— "
                + dialectName + " 不允许：集合运算的结果集不是「某一张表的若干行」，"
                + "锁无从落到具体行上，各库的实现层就没有这个语义"
                + "（PostgreSQL 官方：\"FOR NO KEY UPDATE, FOR UPDATE, FOR SHARE and FOR KEY SHARE "
                + "cannot be specified either for a UNION result or for any input of a UNION\"；"
                + "MySQL 8.0 起同禁，报文 ER_WRONG_USAGE (1221)；Oracle RESTRICTIONS：\"You cannot "
                + "also specify the for_update_clause with the set operators\"）。"
                + "本次涉及的锁目标：" + aliases + "。"
                + "本库在构建期否决，而不是让你拿到一条目标库才拒绝的 SQL。三条出路："
                + "① 去掉 Lock(…)；② 先发一条 SELECT … FOR UPDATE 锁定要动的主键行，"
                + "再另发一条不带锁的集合运算查询；③ 换用允许该组合的方言"
                + "（SQL Server / SQLite —— 见 DialectCapabilities.SupportsForUpdateWithSetOperation）。";
        }

        private static string BuildSubqueryMessage(string dialectName, string site, string aliases)
        {
            return "FOR UPDATE 只能出现在顶层 SELECT 上 —— " + dialectName
                + " 不允许把它带进非顶层位置（本次落点：" + site + "，锁目标：" + aliases + "）。"
                + "Oracle 官方 SELECT 页原文：\"You can specify this clause only in a top-level "
                + "SELECT statement, not in subqueries.\"。"
                + "本库在构建期否决，而不是让你拿到一条目标库才拒绝的 SQL。三条出路："
                + "① 去掉 Lock(…)；② 把锁放到「外层那条顶层语句」上（本库的锁与语句同生命周期，"
                + "顶层 Lock 不会自动下沉进 CTE 定义体或派生表）；"
                + "③ 换成允许在子查询 / CTE 里加锁的方言 —— PostgreSQL 官方原文：\"When a locking "
                + "clause appears in a sub-SELECT, the rows locked are those returned to the outer "
                + "query by the sub-query.\"，MySQL 官方原文：\"A locking read clause in an outer "
                + "statement does not lock the rows of a table in a nested subquery unless a locking "
                + "read clause is also specified in the subquery.\""
                + "（见 DialectCapabilities.SupportsForUpdateInSubquery）。";
        }
    }
}
