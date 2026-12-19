namespace WaahDBL
{
    /// <summary>
    /// <b>一次连接决策的结果</b>（D288 / P36 问题 3）—— 只描述"用哪条连接"，不含任何 IO。
    /// <para>
    /// <b>为什么单独抽出来</b>：路由的 6 级优先级本来是 <c>EnsureConnection</c> 里的一串 <c>if</c>，
    /// 和"建连接 / 僵尸自愈 / 降级"混在一起，导致：
    /// ① 优先级顺序无法单独测（每条都要建库）；
    /// ② 加第 7 级时容易插错位置（D288 v1 就把策略分支插在了 <c>_connection</c> 判断之后）。
    /// </para>
    /// <para>
    /// 拆开后 <c>PlanConnection</c> 是<b>纯函数</b>（只读 Options / 事务状态 / scope），
    /// 可以用 <c>[Fact]</c> 断言"给定输入返回哪个串"，不需要任何数据库。
    /// </para>
    /// </summary>
    internal sealed class ConnectionPlan
    {
        internal enum PlanKind
        {
            /// <summary>用 <c>_connection</c> 槽位（事务连接 / 单库模式）。</summary>
            Attached,

            /// <summary>用 <c>_routedConnections</c> 缓存（路由 / 读串）。</summary>
            Routed,
        }

        private ConnectionPlan(PlanKind kind, string connectionString, string targetName, bool isReadOnly)
        {
            Kind = kind;
            ConnectionString = connectionString;
            TargetName = targetName;
            IsReadOnly = isReadOnly;
        }

        internal PlanKind Kind { get; private set; }

        /// <summary>目标连接串（<see cref="PlanKind.Routed"/> 时有意义）。</summary>
        internal string ConnectionString { get; private set; }

        /// <summary>目标名（写进 AOP / <c>LastTargetName</c>；null = 未路由）。</summary>
        internal string TargetName { get; private set; }

        /// <summary>是否只读连接（决定失败时是否允许降级写主）。</summary>
        internal bool IsReadOnly { get; private set; }

        /// <summary>用 <c>_connection</c> 槽位（事务内 / 单库）。</summary>
        internal static ConnectionPlan Attached(string targetName)
        {
            return new ConnectionPlan(PlanKind.Attached, null, targetName, false);
        }

        /// <summary>用一条按串缓存的连接。</summary>
        internal static ConnectionPlan Routed(string connectionString, string targetName, bool isReadOnly)
        {
            return new ConnectionPlan(PlanKind.Routed, connectionString, targetName, isReadOnly);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            if (Kind == PlanKind.Attached)
            {
                return "Attached(" + (TargetName ?? "unrouted") + ")";
            }

            return "Routed(" + TargetName + (IsReadOnly ? ", read-only" : ", write") + ")";
        }
    }
}
