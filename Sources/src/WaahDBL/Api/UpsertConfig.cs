using WaahDBL.Dialect;

namespace WaahDBL
{
    /// <summary>
    /// Upsert 的一次性配置（V70）。<b>性能类 + 降级策略</b>分层承载：
    /// <para>
    /// <c>BatchSize</c> / <c>UseTempDB</c> 是性能类选项；<c>Behavior</c> 是「遇到不支持能力
    /// 怎么办」的策略（语义类，但因为它是 per-call 覆盖，与性能项同放在这个配置对象里，
    /// 由链式 <c>.Config(c =&gt; …)</c> 一次性给全）。
    /// </para>
    /// </summary>
    public sealed class UpsertConfig
    {
        /// <summary>
        /// 分批大小（多行 VALUES 路径），默认 1000。五库通用。
        /// <para>
        /// <b>必须大于 0</b>，否则构建期抛 <see cref="System.ArgumentException"/>（与 Insert / 批量更新同一规则）。
        /// </para>
        /// <para>
        /// <b>它只是「上限」，实际每块会更小</b>：五个方言都有单语句参数上限，渲染前按
        /// 「(上限 − 每条语句固定开销) ÷ 列数」再封顶。<b>最紧的是 SQL Server 的 2098</b>，
        /// 其次 SQLite 32766，PostgreSQL / MySQL / Oracle 都是 65535 ——
        /// 4 列 × 1000 行 = 4000 参数，不封顶就必炸。所以设 1000 不代表真的一次发 1000 行，
        /// 具体每块多少由「列数 + <c>WhenMatched</c> 里常量参数的个数」决定。
        /// </para>
        /// <para>
        /// ⚠️ <b>Oracle 的两个上限不是一回事</b>：语句绑定参数 <b>65535</b>，而 <c>IN</c> 列表是
        /// <b>1000</b>（ORA-01795）。多行 VALUES 不涉及 IN 列表，这里适用 65535 ——
        /// 别把它当成 1000，那会让 Oracle 看起来比 SQL Server 还紧。
        /// </para>
        /// </summary>
        public int BatchSize { get; set; }

        /// <summary>
        /// 是否走「临时表 + 驱动级灌数 + 单条 UPSERT」四步批量路径（L3）。
        /// <para>
        /// <b>四个方言生效</b>（V79 起从「仅 SQL Server」扩到四家）：
        /// SQL Server（SqlBulkCopy + MERGE）、PostgreSQL（COPY BINARY + ON CONFLICT）、
        /// MySQL（多行 INSERT + ON DUPLICATE KEY）、Oracle（数组绑定 + MERGE）。
        /// 唯一不支持的是 SQLite（无原生通道），置 true 时抛 <see cref="NotSupportedException"/>。
        /// </para>
        /// <para>
        /// 适用于万级以上的大批量 upsert，吞吐显著优于多行 VALUES。
        /// <b>Oracle 例外</b>：它的建表 DDL 会隐式提交，所以该路径<b>不具备整体原子性</b>；
        /// 若当前已有外层事务，会<b>回退</b>到多行 VALUES 以保住外层原子性（见
        /// <c>UpsertBuilder.ExecuteWithTempDb</c>）。
        /// </para>
        /// </summary>
        public bool UseTempDB { get; set; }

        /// <summary>
        /// 遇到本方言不支持的 Upsert 能力时怎么处置（当前唯一触发点：
        /// <c>.OnlyUpdateWhenChanged()</c> 在 MySQL 上）。
        /// <para>
        /// 默认取 <see cref="WaahDBLOptions.UpsertBehavior"/> 的全局基调；显式赋值即覆盖本次调用。
        /// </para>
        /// </summary>
        public UnsupportedUpsertBehavior? Behavior { get; set; }

        /// <summary>
        /// 同一批数据里出现<b>重复冲突键</b>时的处置（D137，默认 <see cref="DuplicateKeyBehavior.ThrowException"/>）。
        /// <para>
        /// 默认抛是刻意的：不处理的现状是「五家三种结局，且随 <c>BatchSize</c> 变化」——
        /// 同一批数据按 1000 行/块执行会报错、按 1 行/块执行就静默保留最后一条。
        /// 需要「后到覆盖先到」或「先到先得」时显式选 <see cref="DuplicateKeyBehavior.KeepLast"/> /
        /// <see cref="DuplicateKeyBehavior.KeepFirst"/>，此时五家结果一致。
        /// </para>
        /// </summary>
        public DuplicateKeyBehavior DuplicateKeys { get; set; }

        /// <summary>
        /// 构造配置（默认值）。
        /// </summary>
        public UpsertConfig()
        {
            BatchSize = 1000;
            UseTempDB = false;
            Behavior = null;
            DuplicateKeys = DuplicateKeyBehavior.ThrowException;
        }
    }
}
