namespace WaahDBL.Dialect
{
    /// <summary>
    /// 同一批实体里出现<b>重复冲突键</b>时怎么办（D137）。
    /// <para>
    /// <b>为什么必须有这个开关</b>：不处理的话，同一份代码在五家数据库上的结局不同
    /// （真库实测 2026-11-06）——
    /// SS / Oracle 抛主键冲突、PostgreSQL 抛 <c>21000: ON CONFLICT DO UPDATE command cannot affect
    /// row a second time</c>、MySQL / SQLite 静默取<b>最后</b>一条。更糟的是<b>它还随
    /// <c>BatchSize</c> 变化</b>：同一批数据按 1000 行/块执行会报错，改成 1 行/块就变成「静默取最后一条」。
    /// 也就是说「调一个性能参数」会改变语义。
    /// </para>
    /// <para>
    /// 三种取值都保证<b>五家结果一致、且与 <c>BatchSize</c> / <c>UseTempDB</c> 无关</b>（库内在构建期处理）。
    /// </para>
    /// </summary>
    public enum DuplicateKeyBehavior
    {
        /// <summary>
        /// <b>构建期抛</b>（默认）。不发任何 SQL，文案点名重复的键值与两条记录的下标。
        /// <para>
        /// 为什么默认这个：批内重复键<b>通常意味着上游数据有问题</b>（采集重放、多源合并没对齐）。
        /// 静默丢一条会让这类缺陷永远查不出来；而报错发生在构建期，代价只是重新组一次数据。
        /// 若你确实期望重复（后到的覆盖先到的），显式选 <see cref="KeepLast"/>。
        /// </para>
        /// </summary>
        ThrowException = 0,

        /// <summary>
        /// <b>保留最后一条</b>，其余丢弃。
        /// <para>
        /// 语义等于「把同一批按顺序逐条执行」的结果（后到的覆盖先到的），
        /// 也是 MySQL / SQLite 的原生行为。适用于「多个数据源合并，以最后读到的那份为准」。
        /// </para>
        /// <para>
        /// ⚠️ <b>静默丢弃</b>：如果重复键是数据缺陷，这个选择会把它藏起来。
        /// </para>
        /// </summary>
        KeepLast = 1,

        /// <summary>
        /// <b>保留第一条</b>，其余丢弃。
        /// <para>
        /// 语义等于「逐条插入，已存在就跳过」—— 与 <c>.DoNothing()</c> 的顺序语义天然一致。
        /// 适用于「先到先得」的幂等导入。
        /// </para>
        /// <para>
        /// ⚠️ <b>静默丢弃</b>，风险同 <see cref="KeepLast"/>。
        /// </para>
        /// </summary>
        KeepFirst = 2
    }
}
