namespace WaahDBL
{
    /// <summary>
    /// <b>单条语句的路由覆盖</b>（D288）—— 由 <c>db.UseMaster()</c> / <c>db.UseSlaver()</c> 产生。
    /// <para>
    /// <b>为什么挂在 Builder 上而不是 Context 上</b>：Context 上的开关是隐式状态，
    /// "调了 UseMaster 但没执行查询"会残留到后续语句。挂在 Builder 上，语句执行完就随对象丢弃，
    /// 不存在"忘了清"的问题。
    /// </para>
    /// <para>
    /// <b>事务内无效</b>：事务内的语句一律走事务连接（跨连接事务不存在）。
    /// </para>
    /// </summary>
    public sealed class RouteOverride
    {
        internal enum OverrideMode
        {
            Master,
            Slaver,
        }

        internal static readonly RouteOverride Master = new RouteOverride(OverrideMode.Master, null);
        internal static readonly RouteOverride Slaver = new RouteOverride(OverrideMode.Slaver, null);

        private RouteOverride(OverrideMode mode, string readerName)
        {
            Mode = mode;
            ReaderName = readerName;
        }

        internal OverrideMode Mode { get; private set; }

        /// <summary>指定副本名；null = 走默认（轮询）。</summary>
        internal string ReaderName { get; private set; }

        internal static RouteOverride NamedReader(string readerName)
        {
            if (string.IsNullOrEmpty(readerName))
            {
                throw new System.ArgumentException(
                    "UseSlaver(readerName) 的副本名不能为空。要「默认副本」请用无参的 UseSlaver()。",
                    "readerName");
            }

            return new RouteOverride(OverrideMode.Slaver, readerName);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            if (Mode == OverrideMode.Master)
            {
                return "UseMaster";
            }

            return ReaderName == null ? "UseSlaver" : "UseSlaver(\"" + ReaderName + "\")";
        }
    }
}
