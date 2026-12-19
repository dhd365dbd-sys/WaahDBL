using System;
using System.Collections.Generic;

namespace WaahDBL.Routing
{
    /// <summary>
    /// <b>路由策略基类</b> —— 开发者只需要回答一个问题：
    /// <b>"当前上下文该用哪个集群？"</b>
    /// <para>
    /// 集群内部的读写分离（读走副本、写走写主、事务内一律写主）由本基类实现，
    /// 开发者不用管，也不该管。
    /// </para>
    /// <para>
    /// <b>用法：继承泛型版本，参数类型由你定</b>（工厂 / 客户 / 机型 / 系统 / 任意组合）：
    /// </para>
    /// <code>
    /// // ① 定义上下文（普通类即可）
    /// public sealed class FactoryScope { public string Factory { get; set; } }
    ///
    /// // ② 写策略（只实现一个方法）
    /// public sealed class FactoryPolicy : RoutingPolicyBase&lt;FactoryScope&gt;
    /// {
    ///     protected override string ResolveGroup(FactoryScope s) =&gt; s.Factory;
    /// }
    ///
    /// // ③ 注册集群 + 使用
    /// var policy = new FactoryPolicy()
    ///     .Define(new WriteCluster("A", "A写主", new NamedConnection("A从1", "A-r1")))
    ///     .Define(new WriteCluster("B", "B写主", new NamedConnection("B从1", "B-r1")));
    ///
    /// db.SetRoute(new FactoryScope { Factory = "A" });
    /// db.From&lt;Order&gt;("o").ToList();   // → A 集群的只读副本
    /// </code>
    /// <para>
    /// <b>为什么是抽象基类而不是接口</b>：接口只能声明"要选集群"，
    /// 但"集群怎么注册、选中后怎么读写分派、找不到集群怎么办"这些<b>骨架逻辑</b>
    /// 每个实现都一样 —— 放在基类里，开发者只写那一个方法，不会各写一遍、各错一遍。
    /// </para>
    /// </summary>
    public abstract class RoutingPolicyBase
    {
        private readonly Dictionary<string, WriteCluster> _clusters =
            new Dictionary<string, WriteCluster>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// <b>开发者实现：根据上下文返回集群名。</b>
        /// <para>
        /// 返回值必须与 <see cref="Define"/> 注册过的名字对应。
        /// <b>返回 null / 空 / 未注册的名字都会抛</b> —— 分库规则写错是配置错误，
        /// 不能静默落到某个"默认库"（那会把 A 客户的数据写到 B 客户库）。
        /// </para>
        /// <para>
        /// <b>推荐继承 <see cref="RoutingPolicyBase{TRoute}"/></b>，这样参数是强类型的；
        /// 直接继承本类只在"规则固定、不需要上下文"时有意义。
        /// </para>
        /// </summary>
        /// <param name="route">路由上下文（由 <c>db.SetRoute(...)</c> 设置；可能为 null）。</param>
        protected abstract string ResolveGroup(object route);

        /// <summary>注册一个集群（链式，便于一行写完所有集群）。</summary>
        /// <param name="cluster">集群（1 写主 + N 只读副本）。</param>
        public RoutingPolicyBase Define(WriteCluster cluster)
        {
            if (cluster == null)
            {
                throw new ArgumentNullException("cluster");
            }

            if (_clusters.ContainsKey(cluster.Name))
            {
                throw new ArgumentException(
                    "集群名重复：\"" + cluster.Name + "\"。每个集群的名字必须唯一（策略靠它定位）。");
            }

            _clusters.Add(cluster.Name, cluster);
            return this;
        }

        /// <summary>已注册的集群数（诊断用）。</summary>
        public int ClusterCount
        {
            get { return _clusters.Count; }
        }

        /// <summary>
        /// <b>库调用：给一次请求做决策</b>（<c>internal</c>，开发者不直接调）。
        /// </summary>
        /// <param name="request">语句意图 + 事务状态。</param>
        /// <param name="route">路由上下文。</param>
        internal RouteDecision Resolve(RouteRequest request, object route)
        {
            // ★ 从没设过路由上下文（route == null）→ 返回 null，由 Context 走 ConnectionString。
            //   理由：应用启动时的建表 / 迁移 / 健康检查不该要求"先 SetRoute"，
            //   否则每个初始化语句都要先编一个工厂名。
            //   <b>类型不符仍然抛</b>（用户明确设了、只是设错了，那才是配置错误）。
            if (route == null)
            {
                return null;
            }

            string groupName = ResolveGroup(route);

            if (string.IsNullOrEmpty(groupName))
            {
                throw new InvalidOperationException(
                    "路由策略 " + GetType().Name + ".ResolveGroup 返回了空值。"
                    + "它必须返回一个已注册的集群名。路由上下文："
                    + DescribeRoute(route) + "。"
                    + "（分库规则写错是配置错误 —— 本库不会替你落到某个默认库，"
                    + "那会把 A 客户的数据写到 B 客户的库里。）");
            }

            WriteCluster cluster;
            if (!_clusters.TryGetValue(groupName, out cluster))
            {
                throw new InvalidOperationException(
                    "路由策略 " + GetType().Name + " 返回了未注册的集群名 \"" + groupName + "\"。"
                    + "已注册的集群："
                    + (_clusters.Count == 0 ? "（空）" : string.Join(", ", new List<string>(_clusters.Keys)))
                    + "。路由上下文：" + DescribeRoute(route) + "。"
                    + "请检查要么 Define(\"" + groupName + "\", ...)，要么 ResolveGroup 的映射表。");
            }

            return ResolveCore(request, route, cluster);
        }

        /// <summary>
        /// <b>取当前上下文所在集群的指定副本</b>（<c>db.UseSlaver("名字")</c> 用）。
        /// <para>副本名找不到、集群未注册都会抛 —— 拼错名字应该立刻发现。</para>
        /// </summary>
        internal RouteDecision ResolveNamedReader(object route, string readerName)
        {
            string groupName = ResolveGroup(route);

            if (string.IsNullOrEmpty(groupName))
            {
                throw new InvalidOperationException(
                    "路由策略 " + GetType().Name + ".ResolveGroup 返回了空值，"
                    + "无法在集群里查找副本 \"" + readerName + "\"。路由上下文：" + DescribeRoute(route) + "。");
            }

            WriteCluster cluster;
            if (!_clusters.TryGetValue(groupName, out cluster))
            {
                throw new InvalidOperationException(
                    "路由策略 " + GetType().Name + " 返回了未注册的集群名 \"" + groupName + "\"，"
                    + "无法在其中查找副本 \"" + readerName + "\"。"
                    + "已注册的集群："
                    + (_clusters.Count == 0 ? "（空）" : string.Join(", ", new List<string>(_clusters.Keys)))
                    + "。");
            }

            NamedConnection reader = ReaderOf(cluster, readerName);
            return new RouteDecision(reader.ConnectionString, cluster.Name + "·" + reader.Name, true);
        }

        /// <summary>
        /// <b>集群内的读写分派</b>（默认实现 = 读写分离）。
        /// <para>
        /// 默认规则（<b>不可配</b>，因为它是正确性要求而不是偏好）：
        /// <list type="number">
        /// <item>非读 → 写主</item>
        /// <item>没有只读副本 → 写主</item>
        /// <item>否则 → 轮询只读副本</item>
        /// </list>
        /// </para>
        /// <para>
        /// ★ <b>"事务内 → 写主"不在这里</b>（P40）：它是硬约束，由
        /// <c>WaahDBLContext.PlanConnection</c> 的第 ① 级在<b>问策略之前</b>短路
        /// （返回事务已绑定的那条连接）—— 换句话说，<b>事务内本方法不会被调用</b>。
        /// 原先这里有个 <c>request.InTransaction</c> 分支，可那个字段恒为 false（结构性恒假），
        /// 已于 P40 删除；现在这条规则只有一个权威地点。
        /// </para>
        /// <para>
        /// <b>什么时候重写它</b>：只有"报表要固定到某个专用副本"这类需求。
        /// 大多数策略<b>不该</b>重写 —— 想按业务选库，请改 <see cref="ResolveGroup(object)"/>（选另一个集群）。
        /// </para>
        /// </summary>
        /// <param name="request">请求。</param>
        /// <param name="route">路由上下文。</param>
        /// <param name="cluster">已选中的集群。</param>
        protected virtual RouteDecision ResolveCore(
            RouteRequest request, object route, WriteCluster cluster)
        {
            if (request.Kind != SqlCommandKind.Read || cluster.Readers.Count == 0)
            {
                return new RouteDecision(
                    cluster.WriterConnectionString, cluster.Name + "·写", false);
            }

            NamedConnection reader = cluster.NextReader();
            return new RouteDecision(reader.ConnectionString, cluster.Name + "·" + reader.Name, true);
        }

        /// <summary>
        /// <b>取集群的只读副本（供 <see cref="ResolveCore"/> 重写时用）</b>。
        /// <para>名字找不到时抛，不静默回落到第一个副本 —— 拼错名字应该立刻发现。</para>
        /// </summary>
        /// <param name="cluster">集群。</param>
        /// <param name="readerName">副本名。</param>
        protected static NamedConnection ReaderOf(WriteCluster cluster, string readerName)
        {
            NamedConnection reader = cluster.FindReader(readerName);

            if (reader == null)
            {
                throw new InvalidOperationException(
                    "集群 \"" + cluster.Name + "\" 没有名为 \"" + readerName + "\" 的只读副本。"
                    + "已有副本："
                    + (cluster.Readers.Count == 0
                        ? "（空）"
                        : string.Join(", ", NamesOf(cluster.Readers)))
                    + "。");
            }

            return reader;
        }

        private static string DescribeRoute(object route)
        {
            if (route == null)
            {
                return "null（没有调用 db.SetRoute(...)）";
            }

            RoutingScope scope = route as RoutingScope;
            return scope != null ? scope.Describe() : route.GetType().Name;
        }

        private static List<string> NamesOf(IReadOnlyList<NamedConnection> readers)
        {
            List<string> names = new List<string>(readers.Count);
            for (int i = 0; i < readers.Count; i++)
            {
                names.Add(readers[i].Name);
            }

            return names;
        }
    }

    /// <summary>
    /// <b>强类型路由策略基类</b> —— 参数类型由你定义，编译期对齐。
    /// <para>
    /// <typeparamref name="TRoute"/> 可以是任意类：<c>FactoryScope</c>、
    /// <c>CustomerMachineScope</c>、<c>TenantScope</c>……
    /// 框架不限制字段，策略自己解释。
    /// </para>
    /// </summary>
    /// <typeparam name="TRoute">路由上下文类型（由使用方定义）。</typeparam>
    public abstract class RoutingPolicyBase<TRoute> : RoutingPolicyBase
        where TRoute : class
    {
        /// <summary>
        /// <b>开发者实现：根据强类型上下文返回集群名。</b>
        /// <para>与 <c>db.SetRoute(new TRoute { ... })</c> 的类型一一对应，不需要 cast、不需要字符串键。</para>
        /// </summary>
        /// <param name="route">路由上下文（<b>保证非 null</b>，且类型正确）。</param>
        /// <returns>集群名。</returns>
        protected abstract string ResolveGroup(TRoute route);

        /// <summary>
        /// 把 <c>object</c> 上下文转成强类型后交给开发者实现。
        /// <para>
        /// <b>类型不符时抛明确异常</b>（而不是让开发者在 <c>ResolveGroup</c> 里收到 null 再猜原因）：
        /// 最常见的原因是"策略 A 的 scope 被传给了策略 B"，或者"忘了 <c>SetRoute</c>"。
        /// </para>
        /// </summary>
        /// <param name="route">运行时上下文。</param>
        protected sealed override string ResolveGroup(object route)
        {
            TRoute typed = route as TRoute;

            if (typed == null)
            {
                throw new InvalidOperationException(
                    "路由上下文类型不匹配：策略 " + GetType().Name + " 期望 "
                    + typeof(TRoute).Name + "，实际是 "
                    + (route == null ? "null（没有调用 db.SetRoute(...)）" : route.GetType().Name)
                    + "。请用 db.SetRoute(new " + typeof(TRoute).Name + " { ... }) 设置。");
            }

            return ResolveGroup(typed);
        }
    }
}
