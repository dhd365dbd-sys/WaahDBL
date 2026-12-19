namespace WaahDBL.Routing
{
    /// <summary>
    /// <b>一次路由请求</b> —— 库告诉策略"这条语句是什么性质"，策略据此决定去哪里。
    /// <para>
    /// <b>为什么只有一个字段</b>（P40）：原先还有一个 <c>InTransaction</c>，但它在
    /// <c>WaahDBLContext.PlanConnection</c> 里<b>恒传 false</b> —— 因为"事务内 → 写主"是
    /// <b>硬约束</b>，由该方法的第 ① 级（<c>HasOpenTransaction → Attached</c>）在<b>问策略之前</b>
    /// 就短路了：策略在事务内根本不会被调用。于是那个字段是<b>永远为假的公开契约</b>，
    /// 读到它的策略作者只会得到一个假信号（"我在事务外"）。
    /// 与其留着并"喂真值"（那条路照样测不出来），不如删掉，让"事务内"这件事只有一个权威地点。
    /// </para>
    /// </summary>
    public sealed class RouteRequest
    {
        internal RouteRequest(SqlCommandKind kind)
        {
            Kind = kind;
        }

        /// <summary>语句意图（Read / Write / ReadWrite）。</summary>
        public SqlCommandKind Kind { get; private set; }
    }

    /// <summary>
    /// <b>一次路由决策</b> —— 策略告诉库"用哪条连接串"。
    /// </summary>
    public sealed class RouteDecision
    {
        /// <summary>创建一个决策。</summary>
        /// <param name="connectionString">选中的连接串。</param>
        /// <param name="targetName">目标名（写进 AOP 的 <c>TargetName</c>，便于排查）。</param>
        /// <param name="isReadOnly">这条连接是否只读（仅诊断用，不影响行为）。</param>
        public RouteDecision(string connectionString, string targetName, bool isReadOnly)
        {
            ConnectionString = connectionString;
            TargetName = targetName;
            IsReadOnly = isReadOnly;
        }

        /// <summary>连接串。</summary>
        public string ConnectionString { get; private set; }

        /// <summary>目标名（如 <c>"工厂A·写"</c> / <c>"A从2"</c>）。</summary>
        public string TargetName { get; private set; }

        /// <summary>是否只读连接。</summary>
        public bool IsReadOnly { get; private set; }
    }
}
