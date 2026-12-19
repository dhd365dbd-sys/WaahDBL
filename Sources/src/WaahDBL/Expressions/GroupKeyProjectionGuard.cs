using System;
using System.Collections.Generic;
using System.Linq.Expressions;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// V37 门禁：一旦查询里出现了 <c>GroupBy</c>，<b>投影里裸露的列必须落在分组键内</b>
    /// （聚合调用内部不算）。D226 起<b>同一条判据也管 <c>Having</c></b>。
    /// <para>
    /// <b>为什么需要它</b>：<c>GROUP BY</c> 之后的 <c>SELECT</c> 列表不是随便写的 ——
    /// 除了分组键本身，其余每一项都必须被聚合函数包住。这条规则五家库的口径一致：
    /// ① PostgreSQL「column must appear in the GROUP BY clause or be used in an aggregate function」；
    /// ② SQL Server 错误 8120；③ Oracle ORA-00979；
    /// ④ MySQL 在 <c>ONLY_FULL_GROUP_BY</c>（5.7 起默认开）下报 1055。
    /// 写错了要到跑 SQL 那一刻才知道，且四家的报错文案各不相同 —— 属构建期就能拦下的事。
    /// </para>
    /// <para>
    /// <b>★ D226 为什么 <c>Having</c> 必须走同一道门</b>：<c>HAVING</c> 是「筛组」，
    /// 它和 <c>SELECT</c> 列表受<b>同一条</b> SQL 规则约束 —— 除分组键与聚合值外没有可用的列。
    /// 缺这道守卫的实测后果（五引擎真库）：
    /// SQL Server 8120 / PostgreSQL 42803 / Oracle ORA-00979 / MySQL
    /// <c>1054 Unknown column 'firstname' in 'having clause'</c>（<b>不是</b> 1055）；而
    /// <b>SQLite 不检查</b>，会静默取组内任意一行的值 —— 同一条链在四家跑不起来、
    /// 在 SQLite 上「跑得通但答案是错的」。这正是本库最不能容忍的形态。
    /// </para>
    /// <para>
    /// <b>与 <see cref="KeyMemberCollector"/> 同构</b>：同样在<b>表达式层</b>比对
    /// 「表实体类型 + 成员名」（与参数名/别名无关），同样复用
    /// <c>KeyMemberCollector.Collect</c> 的成员采集，只是把
    /// 「排序键 ∈ 投影」反过来成为「投影裸列 ∈ 分组键」。
    /// </para>
    /// <para>
    /// <b>聚合的口径</b>：<c>Sql.Count / CountDistinct / Sum / SumDistinct / Avg / AvgDistinct /
    /// Min / Max / StringAgg</c> 视为聚合（见 <see cref="IsAggregateCall"/>）；<c>Sql.Window.*</c> 不算 ——
    /// 窗口函数在分组之后求值，它的实参照样必须是分组键或聚合，所以继续向下收。
    /// </para>
    /// <para>
    /// ★ <c>Sql.StringAgg</c>（V63）必须在这份名单里：它是聚合容器，其<b>实参</b>
    /// （被拼接的列）与<b>排序键</b>都不需要出现在 <c>GROUP BY</c> 里 ——
    /// 与 <c>Sql.Count(o.X)</c> 同理。漏掉它的症状是「几乎全部 StringAgg 场景被误拦」
    /// （报成"裸列不在分组的键里"），且只在带 <c>GroupBy</c> 的查询上暴露
    /// （V63 落地时由真渲染器探针逮住，见 <c>.probe/probe_stringagg/</c>）。
    /// </para>
    /// <para>
    /// <b>嵌套 lambda 不计入（已知的保守放行）</b>：子查询（<c>Sql.Exists</c> / <c>Sql.In</c> …）的 lambda 体
    /// 在 <c>KeyMemberCollector.Collect</c> 里落到「未知形态 ⇒ 保守跳过」，
    /// 所以它内部的成员引用<b>不会</b>被当成本层裸列。代价是
    /// <c>HAVING COUNT(*) &gt; (SELECT … WHERE t2.x = outer.非分组列)</c> 这类<b>也会漏检</b>
    /// —— 与采集器既有的「保守放行」哲学一致（宁放过、不误判），D226 已显式登记，不新增缺口。
    /// </para>
    /// </summary>
    internal static class GroupKeyProjectionGuard
    {
        private const string ProjectionFeature = "分组键与投影";

        private const string HavingFeature = "分组键与 HAVING";

        /// <summary>被校验的子句位置 —— 判据相同，只有报错文案不同。</summary>
        private enum ClauseSlot
        {
            /// <summary><c>Select</c> 的投影 lambda。</summary>
            Projection,

            /// <summary><c>Having</c> 的谓词 lambda。</summary>
            Having
        }

        /// <summary>
        /// 校验：<paramref name="selector"/> 投影里裸露的每个成员引用都必须落在
        /// <paramref name="groupKeys"/> 内；违反则构建期抛（不静默生成非法 SQL）。
        /// </summary>
        /// <param name="groupKeys">分组键的<b>元素表达式</b>（已剥 Convert；一个元素 = 一个键）。</param>
        /// <param name="selector"><c>Select</c> 的投影 lambda。</param>
        /// <param name="dialectName">方言名（仅用于错误消息）。</param>
        internal static void Require(IList<Expression> groupKeys, LambdaExpression selector, string dialectName)
        {
            if (selector == null)
            {
                return;
            }

            RequireCore(groupKeys, selector.Body, ClauseSlot.Projection, dialectName);
        }

        /// <summary>
        /// 校验：<paramref name="predicate"/> 里裸露的每个成员引用都必须落在
        /// <paramref name="groupKeys"/> 内（D226）—— <c>HAVING</c> 与 <c>SELECT</c> 列表
        /// 受同一条 SQL 规则约束，判据必须只有一份。
        /// </summary>
        /// <param name="groupKeys">分组键的<b>元素表达式</b>（已剥 Convert；一个元素 = 一个键）。</param>
        /// <param name="predicate"><c>Having</c> 的谓词 lambda。</param>
        /// <param name="dialectName">方言名（仅用于错误消息）。</param>
        internal static void RequireHaving(IList<Expression> groupKeys, LambdaExpression predicate, string dialectName)
        {
            if (predicate == null)
            {
                return;
            }

            RequireCore(groupKeys, predicate.Body, ClauseSlot.Having, dialectName);
        }

        /// <summary>
        /// 两种子句共用的判据核心：<b>裸成员 ⊂ 分组键成员</b>（聚合内部整棵不算）。
        /// </summary>
        private static void RequireCore(
            IList<Expression> groupKeys, Expression body, ClauseSlot slot, string dialectName)
        {
            if (groupKeys == null || groupKeys.Count == 0 || body == null)
            {
                return;
            }

            IList<KeyMemberCollector.MemberRef> keyMembers = new List<KeyMemberCollector.MemberRef>();
            IList<Type> keyWholeTypes = new List<Type>();
            for (int i = 0; i < groupKeys.Count; i++)
            {
                KeyMemberCollector.Collect(groupKeys[i], keyMembers, keyWholeTypes);
            }

            // skipContainers = true：聚合容器与 Grouping 整棵跳过，只留下「裸奔的列引用」。
            IList<KeyMemberCollector.MemberRef> bareMembers = new List<KeyMemberCollector.MemberRef>();
            IList<Type> bareWholeTypes = new List<Type>();
            KeyMemberCollector.Collect(body, bareMembers, bareWholeTypes, true);

            for (int i = 0; i < bareMembers.Count; i++)
            {
                KeyMemberCollector.MemberRef reference = bareMembers[i];

                if (KeyMemberCollector.ContainsType(keyWholeTypes, reference.Type)
                    || KeyMemberCollector.ContainsMember(keyMembers, reference.Type, reference.Name))
                {
                    continue;
                }

                throw new NotSupportedException(
                    BuildBareMemberMessage(slot, reference.Type.Name, reference.Name),
                    slot == ClauseSlot.Having ? HavingFeature : ProjectionFeature,
                    dialectName,
                    null);
            }

            if (bareWholeTypes.Count > 0)
            {
                throw new NotSupportedException(
                    BuildWholeEntityMessage(slot, bareWholeTypes[0].Name),
                    slot == ClauseSlot.Having ? HavingFeature : ProjectionFeature,
                    dialectName,
                    null);
            }
        }

        /// <summary>「裸列不在分组键内」的报文 —— 两个子句各一份文案，判据共用。</summary>
        private static string BuildBareMemberMessage(ClauseSlot slot, string typeName, string memberName)
        {
            string target = "列「" + typeName + "." + memberName + "」";

            if (slot == ClauseSlot.Having)
            {
                return "HAVING 里只能出现分组键的列或聚合值，但 Having 引用了" + target
                    + "—— 它既不在 GROUP BY 里，也不在任何聚合函数内。"
                    + "这条 SQL 四家会拒绝：SQL Server 报 8120、PostgreSQL 报 42803、"
                    + "Oracle 报 ORA-00979、MySQL 报 1054（Unknown column … in 'having clause'）；"
                    + "而 SQLite 根本不检查，会静默取组内任意一行的值 —— 在它上面「跑得通、答案是错的」。"
                    + "三条出路：① 把该列加进 GroupBy 的分组键；"
                    + "② 把它包进聚合（Sql.Sum / Sql.Count / Sql.Max 等）；"
                    + "③ 若你本意是筛「行」而不是筛「组」，把条件挪到 Where。";
            }

            return "GROUP BY 之后，投影里只能出现分组键的列或聚合值，但 Select 引用了" + target
                + "—— 它既不在 GROUP BY 里，也不在任何聚合函数内。"
                + "两条出路：① 把该列加进 GroupBy 的分组键；"
                + "② 把它包进聚合（Sql.Count / Sql.Sum / Sql.Avg / Sql.Min / Sql.Max 等）。";
        }

        /// <summary>「整实体裸奔」的报文（投影位可能发生；Having 位是 bool 谓词，属防御性分支）。</summary>
        private static string BuildWholeEntityMessage(ClauseSlot slot, string typeName)
        {
            if (slot == ClauseSlot.Having)
            {
                return "HAVING 里不能出现整个实体（" + typeName + "）：分组之后只有分组键的列与聚合值可用。"
                    + "请把条件改成「分组键的列」或「聚合值的比较」。";
            }

            return "GROUP BY 之后不能投影整实体（" + typeName + "）："
                + "那等于把该实体的全部列都选出来，而分组之后只有分组键的列与聚合值可用。"
                + "请把要输出的列逐个写进投影 —— 分组键的列直接写，其余用聚合包住。";
        }

        /// <summary>
        /// 该调用内部的成员引用是否<b>不参与</b>「裸列 ∈ 分组键」的采集。
        /// <para>
        /// 两类：① <b>聚合容器</b>（实参列不必出现在 <c>GROUP BY</c> 里，见 <see cref="IsAggregateCall"/>）；
        /// ② <b><c>Sql.Func.Grouping(col)</c></b> —— 它的实参<b>必须</b>是分组列，但这条由
        /// <see cref="GroupingFunctionGuard"/> 在语句级用「列」判据校验，报文指得更准
        /// （「实参必须是本次 GroupBy 里出现过的列」）。
        /// </para>
        /// <para>
        /// ★ 为什么 Grouping 要在这里让路：两处都查时<b>先跑的一方会盖掉另一方的报文</b>。
        /// 本类在构建期（<c>Having</c> / <c>Select</c> 调用时）先跑，于是用户只会看到
        /// 「HAVING 里只能出现分组键的列」这条更宽泛的提示，而看不到「Grouping 的实参必须是分组列」
        /// 这条精确提示（<c>GroupingElementTests.Grouping_实参不是分组列时否决</c> 当场抓到）。
        /// 让路<b>不产生漏检</b>：Grouping 专属守卫覆盖 Items / Having / OrderBy 三个位置的实参。
        /// </para>
        /// </summary>
        internal static bool IsSkippedInBareCollection(MethodCallExpression call)
        {
            return IsAggregateCall(call) || IsGroupingCall(call);
        }

        /// <summary>该调用是不是 <c>Sql.Func.Grouping(...)</c>（D222）。</summary>
        private static bool IsGroupingCall(MethodCallExpression call)
        {
            return call.Method.DeclaringType == typeof(Sql.Func)
                && string.Equals(call.Method.Name, "Grouping", StringComparison.Ordinal);
        }

        /// <summary>
        /// 该调用是不是聚合函数：<see cref="Sql"/> 上的
        /// Count / CountDistinct / Sum / SumDistinct / Avg / AvgDistinct / Min / Max / StringAgg。
        /// <para>
        /// ⚠️ <c>Sql.Window.*</c> <b>不算</b> —— 它的声明类型是 <c>Sql.Window</c>，
        /// 天然落在本判据之外，于是采集会继续向下走。这正是想要的：
        /// <c>Sql.Window.Sum(Sql.Count())</c> 的实参是聚合，收不到裸列，放行；
        /// 而 <c>Sql.Window.RowNumber(null, x.Amount)</c> 的 <c>x.Amount</c> 会被收出来，
        /// 不在分组键内就抛 —— 与窗口函数「在分组之后求值」的语义一致。
        /// </para>
        /// <para>
        /// ★ <b>新增聚合型 API 时必须同步补这里</b>。本判据被四处复用（聚合跳过 / 锁+聚合 /
        /// 分组投影 / 分组 HAVING），漏一个就同时在这四处静默放行。
        /// </para>
        /// </summary>
        internal static bool IsAggregateCall(MethodCallExpression call)
        {
            if (call.Method.DeclaringType != typeof(Sql))
            {
                return false;
            }

            switch (call.Method.Name)
            {
                case "Count":
                case "CountDistinct":
                case "Sum":
                case "SumDistinct":
                case "Avg":
                case "AvgDistinct":
                case "Min":
                case "Max":
                case "StringAgg":
                // D204：条件聚合（FILTER 的等价形态）。它们同样是聚合容器 ——
                // 参数位与过滤条件里的列都不需要出现在 GROUP BY 里。
                case "CountIf":
                case "SumIf":
                case "AvgIf":
                case "MinIf":
                case "MaxIf":
                    return true;
                default:
                    return false;
            }
        }
    }
}
