using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 标记接口：该方言的多表 DML（<c>UPDATE</c> / <c>DELETE</c>）<b>目标表可以出现在 FROM 的 JOIN 树里</b>，
    /// 因此 <c>LEFT</c> / <c>RIGHT</c> / <c>FULL JOIN</c> 能被<b>如实表达</b>。
    /// <para>
    /// <b>谁实现</b>：SQL Server（<c>UPDATE o SET … FROM o JOIN d ON …</c>）与
    /// MySQL（<c>UPDATE o JOIN d ON … SET …</c>）—— 两者的目标表就是 JOIN 树的左端。
    /// </para>
    /// <para>
    /// <b>谁不实现</b>：PostgreSQL / SQLite（骨架是 <c>UPDATE t SET … FROM 关联表, … WHERE …</c>，
    /// 目标表<b>不能</b>进 FROM，关联条件只能平移进 WHERE —— 平移会让非 INNER 连接降级为 INNER）、
    /// Oracle（多表 DML 整体不支持，由 <c>SupportsMultiTableUpdate/Delete</c> 先拒）。
    /// </para>
    /// <para>
    /// ★ 用「独立标记接口」而不是新增 <c>DialectCapabilities</c> 布尔位 —— 与
    /// <see cref="ISetOperationGroupingDialect"/> / <see cref="IOutputDialect"/> 同一模式：
    /// 这里刻画的是「多表 DML 的 FROM 段长什么样」这一<b>结构事实</b>，
    /// 而不是「能不能」的开关（能不能还要看连接类型与开关配置，见
    /// <see cref="MultiTableDmlJoinGuard"/>）。
    /// </para>
    /// </summary>
    public interface IMultiTableDmlJoinTreeDialect
    {
    }

    /// <summary>
    /// 多表 DML 里 <b>JOIN 连接类型</b>的门禁（P62 探针逮到的静默降级）。
    /// <para>
    /// <b>病根</b>：PG / SQLite 的多表 DML 没有 JOIN 语法，渲染器把每个 JOIN 的 ON
    /// 无条件平移进 WHERE（<c>MergeJoinOnIntoWhere</c>）并只罗列表名。
    /// 这对 <c>INNER JOIN</c> 等价，但对 <c>LEFT JOIN</c> 是<b>语义改写</b>：
    /// 本该保留的行被 WHERE 过滤掉 —— SQL 照跑、结果集静默变小。
    /// </para>
    /// <para>
    /// <b>行为矩阵</b>（P66 正交拆分为两个开关：<c>AllowNonInnerJoinInMultiTableDml</c> 只管后续跳、
    /// <c>CoerceFirstHopJoinToInnerInMultiTableDml</c> 只管第 1 跳）：
    /// <list type="bullet">
    /// <item><b>SQL Server / MySQL</b>：两个开关都不参与 —— 目标表就在 JOIN 树左端，
    /// 非 INNER 连接（含第 1 跳）能正确表达，永不拦。</item>
    /// <item><b>PG / SQLite · 第 1 跳非 INNER</b>：<c>Coerce</c> 关（默认）⇒ <b>构建期抛</b>；
    /// <c>Coerce</c> 开 ⇒ 该跳被<b>归一化为 INNER</b>（产出与直接写 <c>InnerJoin</c> 逐字相同，P65）。</item>
    /// <item><b>PG / SQLite · 后续跳非 INNER</b>：<c>Allow</c> 关（默认）⇒ <b>构建期抛</b>；
    /// <c>Allow</c> 开 ⇒ 按真实 JOIN 类型出 JOIN 树、<b>如实保留</b>；
    /// 但该跳的 ON <b>引用了目标表</b>时仍抛（目标表不在 FROM / USING 里，ON 引用不到它）。</item>
    /// <item><b>PG / SQLite · 目标表不是链根</b>（P66）：只有「逗号形态」与「全 INNER 形态」能表达；
    /// JOIN 树形态下目标表总会落进 FROM 段 ⇒ 构建期抛
    /// （见 <see cref="EnsureTargetIsChainRootForJoinTree"/>）。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>为什么抛在构建期</b>：与 <c>DmlCapabilityGuard</c> / <c>JoinCapabilityGuard</c> 一致 ——
    /// 错误必须暴露在离调用点最近的地方（<c>.Update&lt;T&gt;()</c> / <c>.Delete&lt;T&gt;()</c> 那一刻），
    /// 而不是先把 AST 搭完、等到 <c>ToRendered()</c> 才炸。渲染器另有兜底（防止手改方言绕过门禁）。
    /// </para>
    /// </summary>
    internal static class MultiTableDmlJoinGuard
    {
        /// <summary>
        /// 校验多表 DML 的 JOIN 链接口类型是否可用；校验通过后还会做一次<b>归一化</b> ——
        /// PG / SQLite 上「第 1 跳非 INNER」这一写不出来的形态，在 <c>coerceFirstHopToInner</c> 开启时被
        /// 归一化为 INNER（方法末尾）。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="joins">FROM 上的 JOIN 链（顺序 = 调用顺序，第 0 跳与目标表相连）。</param>
        /// <param name="joinOnReferencesTarget">
        /// 与 <paramref name="joins"/> 等长的标记：第 i 跳的 ON 是否引用了目标表（主表）。
        /// 由 <c>MultiTableQueryBuilder.Join</c> 在解析 lambda 形参时记录（那里已算出参与表的索引）。
        /// 可为 null（此时跳过该判据，只在渲染期兜底）。
        /// </param>
        /// <param name="allowNonInner">
        /// <b>后续跳</b>是否允许非 INNER 连接（<c>WaahDBLOptions.AllowNonInnerJoinInMultiTableDml</c>）。
        /// </param>
        /// <param name="coerceFirstHopToInner">
        /// <b>第 1 跳</b>非 INNER 时是否归一化为 INNER
        /// （<c>WaahDBLOptions.CoerceFirstHopJoinToInnerInMultiTableDml</c>）。关 = 构建期抛。
        /// </param>
        /// <param name="operation">操作名（<c>UPDATE</c> / <c>DELETE</c>），用于错误消息。</param>
        /// <exception cref="WaahDBL.NotSupportedException">该组合在当前方言上无法如实表达。</exception>
        internal static void EnsureJoinTypesSupported(
            IDialect dialect,
            IList<JoinNode> joins,
            IList<bool> joinOnReferencesTarget,
            bool allowNonInner,
            bool coerceFirstHopToInner,
            string operation)
        {
            if (joins == null || joins.Count == 0)
            {
                // 逗号形态：一个 JOIN 都没调，连接类型无从谈起。
                return;
            }

            if (dialect is IMultiTableDmlJoinTreeDialect)
            {
                // SQL Server / MySQL：目标表就在 JOIN 树里，非 INNER 连接如实渲染即可。
                return;
            }

            // ── 第一趟：全链校验。任一处不合格即抛，此时 AST 零改动（归一化留到第二趟）。
            for (int i = 0; i < joins.Count; i++)
            {
                JoinType type = joins[i].Type;
                if (type == JoinType.Inner || type == JoinType.Cross)
                {
                    continue;
                }

                string keyword = KeywordOf(type);
                int nth = i + 1;

                if (i == 0)
                {
                    // 第 1 跳：左端是目标表，而目标表不能进 FROM / USING ——
                    // 该跳只能由 WHERE 表达（必然 INNER 语义）。要放行必须先由用户显式授权
                    // （P66 拆出的独立开关 CoerceFirstHopJoinToInnerInMultiTableDml），否则构建期抛。
                    if (!coerceFirstHopToInner)
                    {
                        throw RejectFirstHop(dialect, operation, keyword);
                    }

                    continue;
                }

                if (!allowNonInner)
                {
                    throw RejectByDefault(dialect, operation, nth, keyword);
                }

                if (joinOnReferencesTarget != null
                    && i < joinOnReferencesTarget.Count
                    && joinOnReferencesTarget[i])
                {
                    throw RejectOnReferencesTarget(dialect, operation, nth, keyword);
                }
            }

            // ── 第二趟：归一化第 1 跳。校验全部通过后才动手，保证抛错路径上 AST 不会被半改。
            // 把第 1 跳换成 INNER 副本节点（复用原 Target / On，不动 JoinNode 类）：
            // 渲染器随即走「第 0 跳的 ON 平移进 WHERE」这条老路，产出与用户直接写 InnerJoin 逐字相同。
            // ★ 只作用于这条已终结的链；渲染期兜底仍在 —— 手写节点绕过本守卫的路径照样抛。
            if (coerceFirstHopToInner
                && joins[0].Type != JoinType.Inner
                && joins[0].Type != JoinType.Cross)
            {
                JoinNode first = joins[0];
                joins[0] = new JoinNode(JoinType.Inner, first.Target, first.On);
            }
        }

        /// <summary>
        /// 校验：PG / SQLite 上若链里<b>仍有</b>非 INNER 跳（即要走 JOIN 树形态），
        /// 目标表必须是<b>链根</b>（<c>From(…)</c> 声明的第一张表）。
        /// <para>
        /// <b>为什么</b>：JOIN 树形态的骨架是
        /// <c>UPDATE 目标 SET … FROM 第1跳右表 LEFT JOIN 第2跳右表 ON …</c> ——
        /// 目标表<b>不进</b> <c>FROM</c> / <c>USING</c>，只出现在语句头（与 SET 限定）里。
        /// 目标表若不是链根，它就必然落在 JOIN 右表位（或链根本身要进 FROM），
        /// 两种情况都会让目标表出现在 FROM 段 ⇒ 该方言直接报
        /// <c>table name specified more than once</c>（PG）/
        /// <c>target object/alias may not appear in FROM clause</c>（SQLite）。
        /// </para>
        /// <para>
        /// <b>为什么必须在归一化之后判</b>：第 1 跳被归一化为 INNER 后，链可能变成全 INNER
        /// ⇒ 走逗号形态（目标表不进 FROM，目标非链根照样能表达）⇒ 那时不该拦。
        /// 故调用点位于 <see cref="EnsureJoinTypesSupported"/> <b>之后</b>。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="from">FROM 节点（链根与 JOIN 链）。</param>
        /// <param name="targetAlias">目标表别名。</param>
        /// <param name="operation">操作名（仅用于错误消息）。</param>
        internal static void EnsureTargetIsChainRootForJoinTree(
            IDialect dialect, FromNode from, string targetAlias, string operation)
        {
            if (from == null || from.Joins == null || from.Joins.Count == 0)
            {
                // 逗号形态（没调 JOIN）：目标表以逗号项出现，任何池成员都能当目标。
                return;
            }

            if (dialect is IMultiTableDmlJoinTreeDialect)
            {
                // SQL Server / MySQL：目标表本就在 JOIN 树里，放在哪一张都合法。
                return;
            }

            if (!HasNonInnerJoin(from))
            {
                // 全 INNER ⇒ 走逗号形态（表名平铺 + ON 平移），目标表不进 FROM ⇒ 目标非链根也能表达。
                return;
            }

            if (from.Alias == targetAlias)
            {
                // 目标表就是链根 —— 唯一能进 JOIN 树形态的排布。
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 的多表 " + operation + " 里，目标表 \"" + targetAlias
                + "\" 不是链条首表 \"" + from.Alias + "\"，而这条链里有非 INNER 连接（需要 JOIN 树形态）。"
                + "该形态的骨架是「" + operation + " 目标表 SET … " + ClauseOf(operation)
                + " 第 1 跳右表 LEFT JOIN 第 2 跳右表 …」—— 目标表不能进 "
                + ClauseOf(operation) + " 段，只能是链条首表。两条出路："
                + "① 把目标表挪到 From(…) 的第一位（让它成为链根）；"
                + "② 若这一跳其实只需要「关联过滤」语义，改回 InnerJoin"
                + "（全 INNER 走逗号形态，目标表不进 " + ClauseOf(operation) + "，任何一张表都能当目标）。",
                "多表 " + operation + " 的连接类型",
                dialect.Name,
                null);
        }

        /// <summary>JOIN 链里是否存在非 INNER / CROSS 的跳。</summary>
        private static bool HasNonInnerJoin(FromNode from)
        {
            for (int i = 0; i < from.Joins.Count; i++)
            {
                JoinType type = from.Joins[i].Type;
                if (type != JoinType.Inner && type != JoinType.Cross)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>JOIN 类型的 SQL 关键字（仅用于错误消息）。</summary>
        private static string KeywordOf(JoinType type)
        {
            switch (type)
            {
                case JoinType.Left: return "LEFT JOIN";
                case JoinType.Right: return "RIGHT JOIN";
                case JoinType.Full: return "FULL JOIN";
                case JoinType.CrossApply: return "CROSS APPLY";
                case JoinType.OuterApply: return "OUTER APPLY";
                default: return type.ToString() + " JOIN";
            }
        }

        /// <summary>多表 DML 的方言骨架名（仅用于错误消息）：<c>UPDATE…FROM</c> / <c>DELETE…USING</c>。</summary>
        private static string SkeletonOf(string operation)
        {
            return operation == "DELETE" ? "DELETE…USING" : "UPDATE…FROM";
        }

        /// <summary>骨架里承载「关联表」的段名（仅用于错误消息）：<c>FROM</c> / <c>USING</c>。</summary>
        private static string ClauseOf(string operation)
        {
            return operation == "DELETE" ? "USING" : "FROM";
        }

        /// <summary>出路示例里的终结算子（仅用于错误消息）：<c>.Update&lt;T&gt;()</c> / <c>.Delete&lt;T&gt;()</c>。</summary>
        private static string EntryOf(string operation)
        {
            return operation == "DELETE" ? ".Delete<T>()" : ".Update<T>()";
        }

        /// <summary>
        /// 第 1 跳（目标表 ↔ 第一张关联表）非 INNER 的拒绝消息（P66 从「后续跳」里独立出来，
        /// 由 <c>WaahDBLOptions.CoerceFirstHopJoinToInnerInMultiTableDml</c> 授权放行）。
        /// </summary>
        private static WaahDBL.NotSupportedException RejectFirstHop(
            IDialect dialect, string operation, string keyword)
        {
            return new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 的多表 " + operation + " 的第 1 跳（目标表与第一张关联表之间）是 "
                + keyword + "。该方言的 " + SkeletonOf(operation) + " 里目标表不能出现在 "
                + ClauseOf(operation) + " 列表中，这一跳只能由 WHERE 表达 —— 那必然是 INNER 语义，"
                + "写 " + keyword + " 并不会「保留目标表所有行」，只会被悄悄当成 INNER。"
                + "故在构建期显式否决，不静默降级。三条出路："
                + "① 若接受「这一跳按 INNER 处理」，打开 WaahDBLOptions."
                + "CoerceFirstHopJoinToInnerInMultiTableDml = true —— 它会被显式归一化为 InnerJoin，"
                + "产出与直接写 InnerJoin 逐字相同；"
                + "② 改回 InnerJoin（与 ① 同形，且无需开关）；"
                + "③ 若确实要「保留目标表所有行」，需用自连接写法给目标表另起别名："
                + "db.From<T, T, …>(\"目标\", \"副本\", …).InnerJoin<T, T>((a, b) => a.Id == b.Id)"
                + ".LeftJoin<…>((副本, 关联表) => …)" + EntryOf(operation)
                + "，把该连接写在副本与关联表之间。",
                "多表 " + operation + " 的连接类型",
                dialect.Name,
                null);
        }

        private static WaahDBL.NotSupportedException RejectByDefault(
            IDialect dialect, string operation, int nth, string keyword)
        {
            return new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 的多表 " + operation + " 里出现了 " + keyword
                + "（JOIN 链第 " + nth + " 跳），而该方言的多表 " + operation
                + " 没有 JOIN 语法 —— 目标表不能进 " + ClauseOf(operation)
                + "，每个 JOIN 的 ON 只能平移进 WHERE。"
                + "平移对 INNER JOIN 等价，对 " + keyword + " 则是语义改写："
                + "本该保留的行会被 WHERE 过滤掉，SQL 仍跑得通、只是结果集悄悄变了。"
                + "故在构建期显式否决，不静默降级。两条出路："
                + "① 改回 InnerJoin（" + operation + " 里绝大多数场景本就只需要「关联过滤」语义）；"
                + "② 打开 WaahDBLOptions.AllowNonInnerJoinInMultiTableDml = true —— "
                + "后续跳（JOIN 链第 2 跳起）会按真实 JOIN 类型出 JOIN 树、不再被平移"
                + "（其 ON 引用了目标表的仍抛）。"
                + "若确实要「保留目标表所有行」，需用自连接写法给目标表另起别名："
                + "db.From<T, T, …>(\"目标\", \"副本\", …).InnerJoin<T, T>((a, b) => a.Id == b.Id)"
                + ".LeftJoin<…>((副本, 关联表) => …)" + EntryOf(operation)
                + "，把该连接写在副本与关联表之间。",
                "多表 " + operation + " 的连接类型",
                dialect.Name,
                null);
        }

        private static WaahDBL.NotSupportedException RejectOnReferencesTarget(
            IDialect dialect, string operation, int nth, string keyword)
        {
            return new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 写不出这个连接树：多表 " + operation + " 的第 " + nth
                + " 跳（" + keyword + "）的 ON 条件引用了目标表，"
                + "但目标表不在 " + ClauseOf(operation) + " 列表里（该方言的 "
                + SkeletonOf(operation) + " 规定），"
                + "JOIN 的 ON 只能引用 " + ClauseOf(operation) + " 中已出现的表。两条出路："
                + "① 把这段引用挪进 Where（目标表在 WHERE 里是可用的）；"
                + "② 改回 InnerJoin，让这个关联条件一并平移进 WHERE（INNER 与 WHERE 等价）。",
                "多表 " + operation + " 的连接类型",
                dialect.Name,
                null);
        }
    }
}
