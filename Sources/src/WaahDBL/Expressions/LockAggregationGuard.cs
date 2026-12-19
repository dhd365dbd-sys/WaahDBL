using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// V52 批次 B 守卫：<c>FOR UPDATE</c> <b>不能</b>与「结果集形态类子句」
    /// （<c>GROUP BY</c> / <c>HAVING</c> / <c>DISTINCT</c> / 聚合函数）同处一条语句 ——
    /// 在<b>不支持的方言</b>上构建期抛，而不是产出一条目标库才拒绝的 SQL。
    /// <para>
    /// <b>为什么需要它</b>：这些形态下「返回行」不再与基表行一一对应，锁无从落到具体行上。
    /// PostgreSQL 官方原文「The locking clauses cannot be used in contexts where returned rows
    /// cannot be clearly identified with individual table rows; for example they cannot be
    /// used with aggregation.」；Oracle 同一约束报 <c>ORA-02014</c>（官方 RESTRICTIONS：
    /// 「You cannot specify this clause with … the DISTINCT operator, CURSOR expression,
    /// set operators, group_by_clause, or aggregate functions」）。
    /// 在此之前，<c>db.From&lt;T&gt;().Lock(…).GroupBy(…).Select(…)</c> 会<b>一路渲染成功</b>
    /// （实测：<c>… GROUP BY "o"."Id" FOR UPDATE OF "o"</c>），直到 SQL 送到库才报错。
    /// </para>
    /// <para>
    /// ★ <b>为什么是「抛」而不是「省略」</b>：省略 <c>FOR UPDATE</c> 会把"锁"整条丢掉 ⇒
    /// 并发保护<b>变弱</b>（丢的是「操作」，不是「强度」）。对照 <c>SupportsForUpdate</c> 为假的
    /// SQLite：那里是"本就没有等价物"，静默不渲染才是对的（V50B §4 二态表）。
    /// </para>
    /// <para>
    /// ★ <b>为什么写成本类 + 三个出口各挂一行</b>：判据<b>只能从 <see cref="SelectNode"/> 读</b>，
    /// 不能写成某个 builder 的私有方法 —— 投影节点在三条构建路径上各有一次"重建"
    /// （<c>QueryBuilder.SelectCore</c> / <c>MultiTableQueryBuilder.Select</c> /
    /// <c>SubQueryJoinBuilder.Select</c>），而 <c>DISTINCT</c> 还挂在 <c>Select</c> <b>之后</b>
    /// （V46 的分水岭，落点在 <c>ProjectionBuilder.Distinct</c>）⇒ 只在 <c>SelectCore</c> 一处判会漏。
    /// </para>
    /// <para>
    /// ★ <b>判据是「方言相关」的</b>：五方言探针（2026-10-07）实测四种形态在五家都"渲染成功"，
    /// 但只有 PG / Oracle 明文非法 ⇒ 由
    /// <see cref="DialectCapabilities.SupportsForUpdateWithGrouping"/> 逐家取真值，
    /// SQL Server / MySQL / SQLite 上这些组合<b>照常放行</b>（守卫不得过宽 ——
    /// V46 的排序键投影门禁（<c>OrderKeyProjectionGuard.Require</c>，类已改名 <c>KeyMemberCollector</c>）就是因判据过宽而退役的前车之鉴）。
    /// </para>
    /// </summary>
    internal static class LockAggregationGuard
    {
        /// <summary>被否决的能力名（供测试精确断言是哪一条防线触发的）。</summary>
        internal const string Feature = "FOR UPDATE 挂分组/DISTINCT/聚合";

        /// <summary>
        /// <c>Select</c> 出口的校验：语句上挂了 ForUpdate 族锁，而本方言不允许它与
        /// <c>GROUP BY</c> / <c>HAVING</c> / 聚合共存时，构建期抛。
        /// </summary>
        /// <param name="node">即将成为投影链起点的节点（已带锁目标与分组信息）。</param>
        /// <param name="dialect">当前方言（取能力位与名字）。</param>
        /// <param name="selector">投影 lambda —— 用于识别表达式里的聚合调用。</param>
        internal static void EnsureNoLockOnGroupedProjection(
            SelectNode node, IDialect dialect, LambdaExpression selector)
        {
            if (!NeedsCheck(node, dialect))
            {
                return;
            }

            IList<string> hits = new List<string>();

            if (node.GroupBy != null && node.GroupBy.Count > 0)
            {
                hits.Add("GROUP BY");
            }

            if (node.Having != null)
            {
                hits.Add("HAVING");
            }

            if (selector != null && ContainsAggregateCall(selector.Body))
            {
                hits.Add("聚合函数");
            }

            if (hits.Count == 0)
            {
                return;
            }

            throw new NotSupportedException(
                BuildMessage(dialect.Name, Join(hits)),
                Feature,
                dialect.Name,
                null);
        }

        /// <summary>
        /// <c>Distinct</c> 出口的校验（<c>DISTINCT</c> 挂在 <c>Select</c> <b>之后</b>，
        /// 是乙档多出来的第二个落点）。
        /// </summary>
        /// <param name="node">投影节点（<c>IsDistinct</c> 已被置位）。</param>
        /// <param name="dialect">当前方言。</param>
        internal static void EnsureNoLockOnDistinct(SelectNode node, IDialect dialect)
        {
            if (!NeedsCheck(node, dialect) || !node.IsDistinct)
            {
                return;
            }

            throw new NotSupportedException(
                BuildMessage(dialect.Name, "DISTINCT"),
                Feature,
                dialect.Name,
                null);
        }

        /// <summary>
        /// 是否需要检查：① 语句上确实挂了 ForUpdate 族的<b>语句级</b>锁；
        /// ② 本方言不支持它与结果集形态共存。
        /// <para>
        /// ★ <c>NoLock</c> 不落语句级（只写表级 <c>FromNode.LockType</c>）⇒
        /// <c>_node.LockType</c> 非 <c>None</c> 即可认定是 ForUpdate 族；
        /// 两者必须同时成立（<c>LockType</c> 与目标列表同生命周期，渲染器也按目标列表判空）。
        /// </para>
        /// </summary>
        private static bool NeedsCheck(SelectNode node, IDialect dialect)
        {
            if (node == null || dialect == null)
            {
                return false;
            }

            if (node.LockType == LockType.None || node.ForUpdateTargets.Count == 0)
            {
                return false;
            }

            return !dialect.Capabilities.SupportsForUpdateWithGrouping;
        }

        private static string BuildMessage(string dialectName, string hits)
        {
            return "FOR UPDATE 不能与「" + hits + "」同处一条语句 —— " + dialectName + " 不允许："
                + "这些形态下「返回行」不再与基表行一一对应，锁无从落到具体行上"
                + "（PostgreSQL 官方原文：\"The locking clauses cannot be used in contexts where "
                + "returned rows cannot be clearly identified with individual table rows; for example "
                + "they cannot be used with aggregation.\"；Oracle 同一约束报 ORA-02014）。"
                + "本库在构建期否决，而不是让你拿到一条目标库才拒绝的 SQL。"
                + "三条出路：① 去掉 Lock(…)；② 先 SELECT … FOR UPDATE 锁定主键行，再做分组 / 去重；"
                + "③ 换用允许该组合的方言（SQL Server / MySQL / SQLite —— 见 DialectCapabilities."
                + "SupportsForUpdateWithGrouping）。";
        }

        private static string Join(IList<string> parts)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(" + ");
                }

                sb.Append(parts[i]);
            }

            return sb.ToString();
        }

        /// <summary>
        /// 表达式树里是否出现聚合调用（口径复用 <see cref="GroupKeyProjectionGuard.IsAggregateCall"/>：
        /// <c>Sql</c> 上的 Count / CountDistinct / Sum / SumDistinct / Avg / AvgDistinct /
        /// Min / Max / StringAgg）。
        /// <para>
        /// 遍历的是 <see cref="Expression"/> 树（封闭的节点种类集合），不依赖 <c>SqlNode</c> 节点种类 ——
        /// <c>SqlNode</c> 会随版本新增类型，漏一个分支就是一次"静默放行"。
        /// </para>
        /// </summary>
        private static bool ContainsAggregateCall(Expression node)
        {
            if (node == null)
            {
                return false;
            }

            UnaryExpression unary = node as UnaryExpression;
            if (unary != null)
            {
                return ContainsAggregateCall(unary.Operand);
            }

            BinaryExpression binary = node as BinaryExpression;
            if (binary != null)
            {
                return ContainsAggregateCall(binary.Left) || ContainsAggregateCall(binary.Right);
            }

            ConditionalExpression conditional = node as ConditionalExpression;
            if (conditional != null)
            {
                return ContainsAggregateCall(conditional.Test)
                    || ContainsAggregateCall(conditional.IfTrue)
                    || ContainsAggregateCall(conditional.IfFalse);
            }

            MemberExpression member = node as MemberExpression;
            if (member != null)
            {
                return ContainsAggregateCall(member.Expression);
            }

            NewExpression created = node as NewExpression;
            if (created != null)
            {
                return ContainsAggregateCallIn(created.Arguments);
            }

            NewArrayExpression array = node as NewArrayExpression;
            if (array != null)
            {
                return ContainsAggregateCallIn(array.Expressions);
            }

            MemberInitExpression init = node as MemberInitExpression;
            if (init != null)
            {
                if (ContainsAggregateCall(init.NewExpression))
                {
                    return true;
                }

                for (int i = 0; i < init.Bindings.Count; i++)
                {
                    MemberAssignment assignment = init.Bindings[i] as MemberAssignment;
                    if (assignment != null && ContainsAggregateCall(assignment.Expression))
                    {
                        return true;
                    }
                }

                return false;
            }

            ListInitExpression listInit = node as ListInitExpression;
            if (listInit != null)
            {
                if (ContainsAggregateCall(listInit.NewExpression))
                {
                    return true;
                }

                for (int i = 0; i < listInit.Initializers.Count; i++)
                {
                    if (ContainsAggregateCallIn(listInit.Initializers[i].Arguments))
                    {
                        return true;
                    }
                }

                return false;
            }

            MethodCallExpression call = node as MethodCallExpression;
            if (call != null)
            {
                if (GroupKeyProjectionGuard.IsAggregateCall(call))
                {
                    return true;
                }

                return ContainsAggregateCall(call.Object) || ContainsAggregateCallIn(call.Arguments);
            }

            return false;
        }

        private static bool ContainsAggregateCallIn(IList<Expression> nodes)
        {
            if (nodes == null)
            {
                return false;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                if (ContainsAggregateCall(nodes[i]))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
