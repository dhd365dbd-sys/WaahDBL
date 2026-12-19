using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// V49 守卫：<b>「投影类占位」（类型上无 <c>[Table]</c>）被用作 FROM 表位、却没有绑定子查询
    /// ⇒ 构建期抛</b>。
    /// <para>
    /// <b>为什么要守</b>：这类类型没有物理表名（元数据层的 <c>TableName</c> 只是"类型名兜底"），
    /// 放行会渲染出 <c>FROM "类型名"</c> 这种不存在的表 —— 构建期一声不吭、到数据库才报
    /// "表不存在"，属静默降级。
    /// </para>
    /// <para>
    /// <b>判据只认一件事</b>：「<b>它出现在 FROM 表位上，且类型无 <c>[Table]</c></b>」。
    /// 两类合法用法不受影响：
    /// <list type="bullet">
    /// <item>投影类作为 <c>Select</c> 的<b>投影结果类型</b>（<c>Select(x =&gt; new Xxx { … })</c>）——
    /// 它压根不在 FROM 表位上，本守卫碰不到（这正是「投影类可以成为任何表的投影结果」的合法性）。</item>
    /// <item>CTE 引用同样"无 <c>[Table]</c>"，但它带着 <c>CteName</c> ⇒ 有出处，不算未绑定。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>为什么守卫读节点、而不是写在各 builder 里</b>：渲染出口不止一个 ——
    /// 多表链 <c>Select</c> 之后会转到 <c>ProjectionBuilder</c>，那是另一个出口。
    /// 只有从 <see cref="SelectNode"/> 读判据的守卫才能全覆盖（V49 首跑正是漏在投影链出口上）。
    /// </para>
    /// </summary>
    internal static class SubQuerySourceGuard
    {
        /// <summary>渲染前校验：占位必须有出处（派生表源 / CTE / 内联子查询）。</summary>
        /// <param name="node">待渲染的 SELECT 节点。</param>
        /// <param name="dialect">方言名（进异常信息）。</param>
        /// <param name="operation">调用方描述（进异常信息，便于定位出口）。</param>
        internal static void Require(SelectNode node, string dialect, string operation)
        {
            if (node == null || node.From == null)
            {
                return;
            }

            FromNode from = node.From;

            // ① 单表链：主表位挂在本节点上。
            if (from.IsProjectionPlaceholder && from.SubQuery == null)
            {
                throw new NotSupportedException(
                    "类型 " + Display(from.TableName) + " 没有 [Table]，被当作「投影类占位」"
                    + "用作 FROM 表位，但没有绑定子查询 ⇒ 会渲染出不存在的表名。请补上：\n"
                    + "    db.From<" + Display(from.TableName) + ">(\"别名\")"
                    + ".WithSubQuery(\"别名\", () => 子查询)（" + operation + "）",
                    "子查询数据源", dialect, null);
            }

            // ② 多表链：逐个表池成员查（主表也在池里）。
            IList<FromTableRef> pool = from.DeclaredTables;
            if (pool == null)
            {
                return;
            }

            for (int i = 0; i < pool.Count; i++)
            {
                FromTableRef table = pool[i];

                if (!table.IsProjectionPlaceholder)
                {
                    continue;
                }

                // 有出处即放过（三条路径）：
                //   ① 派生表源 —— 0 元 WithSubQuery（不相关）直接填 DerivedSource；
                //   ② CTE 引用 —— 带着 CteName；
                //   ③ 已被 JOIN / APPLY 消费 —— 相关 WithSubQuery / WithApply 走横向连接，
                //      占位变成 JOIN 右表（这条路径**不留** DerivedSource，只看前两条会误抛）。
                if (table.DerivedSource != null
                    || !string.IsNullOrEmpty(table.CteName)
                    || table.IsConsumed)
                {
                    continue;
                }

                throw new NotSupportedException(
                    "表位 \"" + (table.Alias ?? "(null)") + "\" 的类型 " + Display(table.TableName)
                    + " 没有 [Table]，被当作「投影类占位」，但没有绑定子查询 ⇒ "
                    + "会渲染出不存在的表名。请用 WithSubQuery / WithApply 绑定派生表。"
                    + "（" + operation + "）",
                    "子查询数据源", dialect, null);
            }
        }

        /// <summary>兜底显示名（占位类的元数据 TableName 就是类型名）。</summary>
        private static string Display(string name)
        {
            return string.IsNullOrEmpty(name) ? "(未知)" : name;
        }
    }
}
