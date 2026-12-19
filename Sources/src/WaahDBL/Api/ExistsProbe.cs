using System;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using WaahDBL.Expressions;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// <c>Any()</c> 的存在性探测：把 <c>SELECT COUNT(*) &gt; 0</c> 换成 <c>EXISTS</c>。
    /// <para>
    /// <b>为什么必须换</b>：<c>COUNT(*)</c> 要数完整个结果集才能回答「有没有」，
    /// 而 <c>EXISTS</c> 命中第一行就能短路。大表上两者是「扫全表」与「命中即停」的差别。
    /// </para>
    /// <para>
    /// <b>产物形态</b>（五方言一致，只有 Oracle 多一段 FROM）：
    /// </para>
    /// <code>
    /// SELECT CASE WHEN EXISTS (SELECT 1 FROM … WHERE …) THEN 1 ELSE 0 END
    /// SELECT CASE WHEN EXISTS (SELECT 1 FROM … WHERE …) THEN 1 ELSE 0 END FROM dual   -- Oracle
    /// </code>
    /// <para>
    /// ★ <b>为什么不直接 <c>SELECT EXISTS (…)</c></b>：SQL Server 与 Oracle 没有 boolean 值类型，
    /// 表达式位放谓词是语法错（N2 已把这条固化成构建期否决）—— 必须先收成 <c>CASE … THEN 1 ELSE 0</c>。
    /// </para>
    /// <para>
    /// ★ <b>复用 <see cref="ExistsNode"/></b>（而不是拼字符串）：子查询的渲染、参数编号、
    /// 嵌套深度计数全走现有通道，不新增一条「自己拼 SQL」的旁路。
    /// </para>
    /// </summary>
    internal static class ExistsProbe
    {
        /// <summary>
        /// 由「原查询」造「探测子查询」：保留<b>行集定义</b>（<c>FROM</c> + <c>WHERE</c>
        /// + <c>GROUP BY</c> + <c>HAVING</c> + <b>分页/排序</b>），投影换成常量 <c>1</c>。
        /// <para>
        /// 与各 builder 的 <c>Count()</c> 复制同一组字段 —— 两者回答的是同一个问题
        /// （「这次查询有多少行」vs「有没有行」），行集定义必须完全一致，否则
        /// <c>Any()</c> 与 <c>Count()</c> 会得出互相矛盾的结果。
        /// </para>
        /// <para>
        /// ★ <b><c>Skip</c> / <c>Take</c> / <c>OrderBy</c> 必须一起搬</b>（V90）：
        /// <c>q.Take(0).Any()</c> 必须是 <c>false</c>。此前不搬 ⇒ <c>EXISTS</c> 看到的是全表、
        /// 恒 <c>true</c>；<c>Skip</c> 的 <c>OFFSET</c> 在五家还都要求 <c>ORDER BY</c>。
        /// </para>
        /// <para>
        /// ★ <b>行锁（<c>FOR UPDATE</c> 族）不能搬</b>（P37）：探测语句渲染成
        /// <c>SELECT CASE WHEN EXISTS (…)</c>，把行锁放进 EXISTS 子查询<b>不可移植</b> ——
        /// 真库实测：PG 接受、<b>Oracle 直接 ORA-00907</b>；而且各家的行锁要与分页子句搭配
        /// （Oracle 的 <c>FETCH FIRST</c> 与 <c>FOR UPDATE</c> 互斥），<c>Any()</c> 又要靠分页截断。
        /// 所以这里<b>构建期否决</b>（此前是静默丢掉 ⇒ 并发防护形同虚设，最坏的一种错）。
        /// 要「锁一行并判断存在」：用 <c>Take(1).ToList()</c>（保留行锁）或先 <c>FirstOrDefault()</c>。
        /// </para>
        /// <para>
        /// ★ <b>V89 B0：GROUP BY / HAVING 必须跟着走</b>。此前只复制 From/Where，
        /// 于是 <c>GroupBy(a).Having(Sql.Count() &gt; 100).Any()</c> 会把 HAVING 整个丢掉、
        /// 变成一个「表里有没有行」的探测 —— 即使每个组都被 HAVING 滤掉，也返回 <c>true</c>。
        /// 加上它们之后，<c>EXISTS (… GROUP BY a HAVING …)</c> 的语义正是「有没有至少一个组」。
        /// </para>
        /// </summary>
        internal static SelectNode BuildProbe(SelectNode source)
        {
            // ★ 行锁不能跟着搬（见摘要）：在这里**构建期**拒绝，而不是悄悄丢掉。
            //   丢掉的效果是「写了 Lock(ForUpdate) 却完全没加锁」—— 并发防护失效且毫无提示。
            LockType lockType = source.LockType;
            if (lockType != LockType.None && source.ForUpdateTargets.Count > 0)
            {
                throw new NotSupportedException(
                    "Any() / AnyAsync() 不能带行锁（Lock(…, LockType." + lockType + ")）："
                    + "存在性探测渲染成 SELECT CASE WHEN EXISTS (…)，而行锁放进 EXISTS 子查询不可移植"
                    + "（真库实测：PostgreSQL 接受，Oracle 直接 ORA-00907）；"
                    + "且各家行锁必须与分页子句搭配，而 Any() 正是靠分页截断到 1 行"
                    + "（Oracle 的 FETCH FIRST 与 FOR UPDATE 互斥）。"
                    + "两条出路：① 要「锁一行并判断存在」⇒ 用 Take(1).ToList() / FirstOrDefault()；"
                    + "② 只要判断存在、不需要锁 ⇒ 去掉 Lock(...)。",
                    "Any 与行锁",
                    null,
                    null);
            }

            SelectNode probe = new SelectNode();
            probe.From = source.From;
            probe.Where = source.Where;
            probe.Having = source.Having;

            // ★ 分页必须一起搬（V90）：q.Take(0).Any() 必须是 false。
            //   此前不搬 ⇒ EXISTS 看到的是全表，恒 true。ORDER BY 也要搬：
            //   Skip 的 OFFSET 在五家都要求 ORDER BY（守卫已保证「Skip 必带排序」）。
            probe.Skip = source.Skip;
            probe.Take = source.Take;
            for (int i = 0; i < source.OrderBy.Count; i++)
            {
                probe.OrderBy.Add(source.OrderBy[i]);
            }

            probe.Items.Add(new SelectItem(new LiteralNode(1), null));

            for (int i = 0; i < source.GroupBy.Count; i++)
            {
                probe.GroupBy.Add(source.GroupBy[i]);
            }

            return probe;
        }

        /// <summary>对一条「原查询」判断是否存在至少一行。</summary>
        /// <param name="context">上下文。</param>
        /// <param name="source">原查询节点。</param>
        /// <param name="routeOverride">
        /// 本链的路由覆盖（<b>必填、无默认值</b>）—— B50 / D326。
        /// <para>
        /// ★ <b>为什么设成必填</b>（D315 已确立的判据）：同一个参数要传到最底层的链路，
        /// 一旦给默认值，漏传就是<b>静默丢失</b>。这里此前 4 个方法都没有这个形参，
        /// 于是 7 个 <c>Any()</c> 调用点全部丢失覆盖 —— <c>UseMaster().From&lt;T&gt;().Any()</c>
        /// 会落到副本（写后立即读失效），<c>UseSlaver("r2")</c> 的命名副本解析根本没被走到。
        /// 设成必填之后，下次再加出口时<b>编译器</b>会拦住，而不是靠人记。
        /// </para>
        /// </param>
        internal static bool Execute(WaahDBLContext context, SelectNode source, RouteOverride routeOverride)
        {
            return ExecuteProbe(context, source, BuildProbe(source), routeOverride);
        }

        /// <summary>异步版 <see cref="Execute"/>。</summary>
        internal static Task<bool> ExecuteAsync(
            WaahDBLContext context,
            SelectNode source,
            RouteOverride routeOverride,
            CancellationToken cancellationToken)
        {
            return ExecuteProbeAsync(context, source, BuildProbe(source), routeOverride, cancellationToken);
        }

        /// <summary>
        /// 对一条<b>已装配好</b>的探测子查询判断存在性。
        /// <para>
        /// 给集合运算用：<c>EXISTS (SELECT 1 FROM (A UNION B) AS "sq")</c> —— 那里没法从
        /// <see cref="SelectNode"/> 复制 From/Where，probe 得从 compound 自己包。
        /// </para>
        /// </summary>
        internal static bool ExecuteProbe(
            WaahDBLContext context,
            SelectNode withClauseSource,
            SelectNode probe,
            RouteOverride routeOverride)
        {
            RenderedSql rendered = RenderOuter(context, withClauseSource, probe);

            // ★ 这里**不需要**传 requirePrimary（P38）：源查询是临时表时，探测语句的文本里必然
            //   出现该临时表的表名，CreateCommand 会据此判到主库。曾经因为「这个出口没传标志」
            //   而把存在性探测发到副本上（副本没有这张表）—— 靠调用方逐个传标志的路子已经废掉了。
            //   ★ 但 routeOverride 不一样：它不是表名，**文本扫不出来**，必须显式传（B50 / D326）。
            using (DbCommand command = context.CreateCommand(rendered, SqlStatementKind.Select, routeOverride))
            {
                return ToBool(command.ExecuteScalar());
            }
        }

        /// <summary>异步版 <see cref="ExecuteProbe"/>。</summary>
        internal static async Task<bool> ExecuteProbeAsync(
            WaahDBLContext context,
            SelectNode withClauseSource,
            SelectNode probe,
            RouteOverride routeOverride,
            CancellationToken cancellationToken)
        {
            RenderedSql rendered = RenderOuter(context, withClauseSource, probe);

            // ★ 同同步版：requirePrimary 由 CreateCommand 的文本扫描兜底（P38），
            //   但 routeOverride 必须显式传 —— 它不是表名，扫不出来（B50 / D326）。
            using (DbCommand command = context.CreateCommand(rendered, SqlStatementKind.Select, routeOverride))
            {
                object raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return ToBool(raw);
            }
        }

        /// <summary>
        /// 只渲染、不执行 —— 测试与诊断出口。
        /// <para>
        /// <c>Any()</c> 的返回值是 <c>bool</c>，产物文本平时看不见；没有这个出口，
        /// 「到底渲染成 EXISTS 还是 COUNT」就只能靠真库行为倒推。与 <c>ToRendered()</c> 同一定位。
        /// </para>
        /// </summary>
        internal static RenderedSql RenderSql(WaahDBLContext context, SelectNode source)
        {
            return RenderOuter(context, source, BuildProbe(source));
        }

        /// <summary>只渲染、不执行 —— 已装配好 probe 的那条路径（集合运用）的测试出口。</summary>
        internal static RenderedSql RenderProbeSql(WaahDBLContext context, SelectNode withClauseSource, SelectNode probe)
        {
            return RenderOuter(context, withClauseSource, probe);
        }

        /// <summary>
        /// 装配并渲染最外层：<c>SELECT CASE WHEN EXISTS (probe) THEN 1 ELSE 0 END</c>。
        /// <para>
        /// <see cref="SelectNode.AllowNoFrom"/> 必须置 <c>true</c> —— 最外层本来就没有数据源，
        /// 而渲染器的「缺 FROM 直接抛」是给上游漏表用的报警，不能整片放宽。
        /// </para>
        /// <para>
        /// <c>WITH</c> 从原查询搬到最外层：CTE 是<b>语句级</b>定义（<c>IWithStatement</c> 的铁律
        /// 「一条语句的 WITH 只有一处载体」），内联子查询里的 CTE 引用得靠外层的 WITH 才解析得到。
        /// </para>
        /// </summary>
        private static RenderedSql RenderOuter(WaahDBLContext context, SelectNode withClauseSource, SelectNode probe)
        {
            CaseNode caseNode = new CaseNode();
            caseNode.Whens.Add(new CaseWhen(new ExistsNode(probe, false), new LiteralNode(1)));
            caseNode.Else = new LiteralNode(0);

            SelectNode outer = new SelectNode();
            outer.AllowNoFrom = true;
            outer.Items.Add(new SelectItem(caseNode, null));

            if (withClauseSource != null && withClauseSource.With.Count > 0)
            {
                for (int i = 0; i < withClauseSource.With.Count; i++)
                {
                    outer.With.Add(withClauseSource.With[i]);
                }
            }

            // ★ V86：probe 自己也可能带 WITH（集合运算的 Any() 把 compound 的定义放进来了）。
            //   一并提到最外层，然后**清空 probe 的** —— 否则子查询内部会再输出一次，
            //   得到 `SELECT CASE WHEN EXISTS (WITH … SELECT …)`，子查询里不允许 WITH。
            if (probe.With.Count > 0)
            {
                for (int i = 0; i < probe.With.Count; i++)
                {
                    outer.With.Add(probe.With[i]);
                }

                probe.With.Clear();
            }

            // ★ B44 / D319：<b>探测子查询同样要过分页排序守卫</b>。
            //   `GuardSet.CteOnly` 不跑 `PaginationOrderByGuard`（它只挂 SelectChain / SetOperation 上），
            //   而 `BuildProbe` 明确把 <c>Skip</c> / <c>Take</c> / <c>OrderBy</c> 搬进了探测子查询 ——
            //   那句注释写的是「ORDER BY 也要搬：Skip 的 OFFSET 在五家都要求 ORDER BY（**守卫已保证**）」，
            //   而这个「保证」在 Any() 这条出口上<b>根本不存在</b>。
            //   后果：SQL Server 渲染出 `EXISTS (SELECT 1 FROM … OFFSET 2 ROWS FETCH NEXT 1 ROWS ONLY)`
            //   —— 没有 ORDER BY 的 OFFSET…FETCH 是 T-SQL 语法错误，构建期一声不吭。
            //   判据与主出口同一个守卫、同一份报文（不另写一份）。
            PaginationOrderByGuard.Require(probe, context.Dialect, "Any 探测");

            // 与 Count() 一致：执行路径不套美化（美化只服务给人看的出口），
            // 否则同一条链上 Any 与 Count 的产物一个多行一个单行。
            return StatementCompiler.Compile(
                context, outer, null, "Any 探测", StatementCompiler.GuardSet.CteOnly);
        }

        /// <summary>
        /// 把 <c>ExecuteScalar</c> 的返回值收成 bool。
        /// <para>
        /// <c>NULL</c> 视为「不存在」：理论上 <c>CASE … ELSE 0</c> 不会产出 NULL，
        /// 但驱动器在极端情形（如语句被外层包裹）可能给回 NULL —— 那只能按 false 处理，
        /// 绝不能抛，否则 <c>Any()</c> 会因驱动差异变成会炸的方法。
        /// </para>
        /// </summary>
        private static bool ToBool(object raw)
        {
            if (raw == null || raw == DBNull.Value)
            {
                return false;
            }

            return Convert.ToInt64(raw, CultureInfo.InvariantCulture) != 0L;
        }
    }
}
