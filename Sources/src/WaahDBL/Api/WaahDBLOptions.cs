using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;

namespace WaahDBL
{
    /// <summary>
    /// 上下文配置。C# 6 形态：普通可写属性 + 构造函数给默认值（无 record/init）。
    /// </summary>
    /// <summary>
    /// <b>未设置路由时的行为</b>（D288）。
    /// <para>
    /// <b>这是分库应用的安全阀</b>：忘调 <c>db.SetRoute(...)</c> 时，
    /// 是"静默落到默认库"还是"立刻抛"。
    /// </para>
    /// </summary>
    public enum UnroutedBehavior
    {
        /// <summary>
        /// 走 <see cref="WaahDBLOptions.ConnectionString"/>，<c>LastTargetName</c> 记 <c>"unrouted"</c>。
        /// <para>
        /// <b>默认值</b>，适合单库应用：启动期的建表 / 迁移 / 健康检查不该要求先编一个工厂名。
        /// </para>
        /// </summary>
        UseDefaultDatabase = 0,

        /// <summary>
        /// <b>抛异常</b> —— <b>分库应用必须选这个</b>。
        /// <para>
        /// 理由：分库场景下"忘设路由"= <b>A 客户的数据写进默认库</b>，
        /// 只在 <c>LastTargetName</c> 里能看到（没人会在事故后去查这个字段）。
        /// 宁可启动失败，也不要静默错库。
        /// </para>
        /// <para>
        /// 选了它之后，启动期的建表要么先 <c>SetRoute</c>，要么用一个<b>不配策略的管理 Context</b>。
        /// </para>
        /// </summary>
        Throw = 1,
    }

    /// <summary>
    /// 上下文配置。C# 6 形态：普通可写属性 + 构造函数给默认值（无 record/init）。
    /// </summary>
    public sealed class WaahDBLOptions
    {
        /// <summary>连接串。仅执行期需要——纯 <c>ToRendered()</c> 路径不读它。</summary>
        public string ConnectionString { get; set; }

        /// <summary>
        /// 方言实例。**推荐入口**：编译期强类型、零注册、零查找。
        /// 与 <see cref="ProviderName"/> 二选一，本属性优先。
        /// </summary>
        public IDialect Dialect { get; set; }

        /// <summary>
        /// 方言名（走 <see cref="DialectRegistry"/> 查表）。适用于配置驱动的场景，
        /// 需先由 provider 包调用 <c>Register()</c>。
        /// <para>
        /// ⚠️ 注意：C# 6 下没有模块初始化器（<c>[ModuleInitializer]</c> 是 C# 9），
        /// 所以 provider 无法"自动注册"，必须显式注册——这是语言层面的约束，不是设计选择。
        /// </para>
        /// </summary>
        public string ProviderName { get; set; }

        /// <summary>
        /// 连接创建委托（参数为连接串）。
        /// <para>
        /// 不走"dialect 自带 CreateConnection"是因为 <see cref="IDialect"/> 被约束为无状态的
        /// 纯数据与纯函数，连接创建属于执行层的职责；同时这样核心包保持 0 驱动依赖。
        /// </para>
        /// </summary>
        public Func<string, DbConnection> ConnectionFactory { get; set; }

        // ════════════════════════════════════════════════════════════════
        //  读写分离 / 多工厂（D288）
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// <b>单库模式的读连接串</b>（读写分离）。
        /// <para>
        /// <b>null 或空串 = 不启用</b>（所有语句走 <see cref="ConnectionString"/>，行为与旧版完全一致）。
        /// 一个字段表达一件事 —— 不额外加 <c>EnableReadWriteSplitting</c> 开关，
        /// 否则会出现"开关为真但串为空"这种自相矛盾的状态。
        /// </para>
        /// <para>
        /// 典型值：
        /// <list type="bullet">
        /// <item>SQL Server AlwaysOn：<c>...;ApplicationIntent=ReadOnly</c>（走 AG 只读路由）</item>
        /// <item>PostgreSQL：<c>Host=replica1,replica2;...;Target Session Attributes=prefer-standby</c></item>
        /// <item>MySQL：<c>Server=replica-host;...</c>（无标准参数，直接指从库）</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>与 <see cref="RoutingPolicy"/> 的关系</b>：配了策略就由策略决定（本属性被忽略）。
        /// 没配策略时本属性生效（最简单的"1 主 1 从"）；两者都没有就是单库。
        /// </para>
        /// </summary>
        public string ReadConnectionString { get; set; }

        /// <summary>
        /// <b>未设置路由时的行为</b>（D288）—— 默认 <see cref="UnroutedBehavior.UseDefaultDatabase"/>。
        /// <para>
        /// <b>分库应用必须改成 <see cref="UnroutedBehavior.Throw"/></b>：
        /// 否则忘调 <c>SetRoute</c> 会静默写进 <see cref="ConnectionString"/> 那个库，
        /// 而 <c>LastTargetName</c> 的 <c>"unrouted"</c> 没人会主动去查。
        /// </para>
        /// <code>
        /// new WaahDBLOptions
        /// {
        ///     RoutingPolicy = policy,
        ///     OnUnrouted = UnroutedBehavior.Throw,   // ★ 分库必选
        /// }
        /// </code>
        /// </summary>
        public UnroutedBehavior OnUnrouted { get; set; }

        /// <summary>
        /// <b>路由策略</b>（开发者继承 <see cref="WaahDBL.Routing.RoutingPolicyBase"/> 实现分库规则）。
        /// <para>
        /// 配了它之后，每条语句执行前都会问策略"该用哪个集群"；集群内的读写分离
        /// （读走副本、写走写主、事务内一律写主）由基类实现，开发者不用写。
        /// </para>
        /// <para>
        /// <b>优先级</b>：<see cref="RoutingPolicy"/> &gt; <see cref="ReadConnectionString"/> &gt; 单库。
        /// 也就是说：配了策略就完全由策略决定；没配策略但配了读串，就用最简单的"1 主 1 从"；
        /// 两者都没有就是单库（旧行为）。
        /// </para>
        /// </summary>
        public WaahDBL.Routing.RoutingPolicyBase RoutingPolicy { get; set; }

        /// <summary>
        /// <b>按连接串缓存的路由连接数上限</b>（P40）。默认 <b>8</b>；<c>&lt;= 0</c> 表示不限制。
        /// <para>
        /// <b>为什么需要一个上限</b>：分库场景下 <c>db.SetRoute(...)</c> 可以在同一个 Context 上
        /// 切换任意多个库，每换一个连接串就缓存一条<b>已打开</b>的连接。长生命周期的 Context
        /// （后台作业、常驻 worker）依次跑过几百个租户后，这些连接会<b>全部留着</b> ——
        /// Context 释放前不回收，连接池被慢慢吃干。
        /// </para>
        /// <para>
        /// <b>行为</b>：超出上限时按 <b>LRU</b> 淘汰最久没用过的那条（连同驱动连接一起 Dispose）。
        /// 淘汰只发生在<b>新建连接之前</b>，此时上一条命令已执行完（流式读器守卫保证），
        /// 不会掐断在途操作。被淘汰的库下次访问会重新建连 —— 这正是"上限"要付的代价，
        /// 也正是不设上限的代价（连接泄漏）更不该付的地方。
        /// </para>
        /// <para>
        /// <b>「在途操作」之外还有两种"有人攥着"的连接，一律不淘汰</b>：
        /// ①<b>持有临时表的那条会话</b>（Dispose 它 = 一整批临时表凭空消失）；
        /// ②<b>开着事务的那条连接</b>（路由模式下事务连接本身就在缓存里；Dispose 它 =
        /// 驱动回滚未提交事务，用户的事务被无声回滚）。
        /// 两条都被占满时宁可在上限外多留一条，也不动它们。
        /// </para>
        /// </summary>
        public int MaxRoutedConnections { get; set; }

        /// <summary>
        /// 只读副本连接失败时是否降级到写主。
        /// <para>
        /// <b>默认 true</b>：从库故障时读操作仍可用（读到最新数据）。
        /// 设为 false 则直接抛异常 —— 适用于"宁可不服务，也不能压垮主库"的场景。
        /// </para>
        /// <para>
        /// 这只影响<b>单次连接失败</b>的降级，<b>不做</b>健康检查、摘除、恢复探测
        /// （那些交给驱动或代理层，见 P30）。
        /// </para>
        /// </summary>
        public bool FallbackToPrimaryOnReadFailure { get; set; }

        /// <summary>命令超时（秒）。默认 30。</summary>
        public int CommandTimeout { get; set; }

        /// <summary>
        /// SQL 美化输出配置（默认 null）。
        /// <para>
        /// 只影响 <c>ToRenderedPretty()</c> 的输出形态；<c>ToRendered()</c> <b>恒定单行</b>，
        /// 不受本配置影响（既有测试与线上日志依赖单行可复制）。
        /// </para>
        /// <para>
        /// 显式置 null 与保持默认等价：<c>ToRenderedPretty()</c> 会自动套一份默认美化配置
        /// （宽度 100、4 空格缩进、括号可读）。给了本配置则照单全收，用于微调宽度/缩进/列数/括号等。
        /// </para>
        /// </summary>
        public SqlFormatOptions Format { get; set; }

        /// <summary>
        /// 多表 DML（UPDATE / DELETE）的<b>后续跳</b>是否允许非 INNER 连接（LEFT / RIGHT / FULL / APPLY），
        /// 默认 <c>false</c>。第 1 跳另有开关，见
        /// <see cref="CoerceFirstHopJoinToInnerInMultiTableDml"/>。
        /// <para>
        /// <b>为什么默认拦</b>：PG / SQLite 的多表 DML 骨架是
        /// <c>UPDATE t SET … FROM 关联表, … WHERE …</c> —— 里面<b>没有 JOIN 语法</b>，
        /// 目标表也不能出现在 FROM 里，关联条件只能平移进 WHERE。
        /// 一旦平移，<c>LEFT JOIN</c> 就<b>静默变成 INNER JOIN</b>：
        /// 本该保留的行被过滤掉，SQL 照样跑得通，只是结果集悄悄变了
        /// （这正是"构建期否决、不静默降级"要堵的那类事）。
        /// 置 <c>false</c> 时，这类写法在<b>构建期</b>（<c>.Update&lt;T&gt;()</c> / <c>.Delete&lt;T&gt;()</c> 那一刻）直接抛。
        /// </para>
        /// <para>
        /// <b>置 true 会怎样</b>：渲染器改按<b>真实 JOIN 类型</b>渲染 FROM 的 JOIN 树
        /// （<c>FROM 关联表 LEFT JOIN 另一张 ON …</c>，只有第 1 跳的 ON 平移进 WHERE），
        /// 即后续跳的连接类型被<b>如实保留</b>。开关开启后仍抛的只剩两种：
        /// ① 后续跳的 ON <b>引用了目标表</b>（目标表不在 FROM 里，ON 引用不到它）；
        /// ② <b>第 1 跳</b>非 INNER，而 <see cref="CoerceFirstHopJoinToInnerInMultiTableDml"/> 未开启。
        /// </para>
        /// <para>
        /// <b>对 SQL Server / MySQL 无影响</b>：它们的多表 DML 骨架本来就
        /// <c>FROM 目标表 JOIN 关联表 ON …</c>（目标表就是 JOIN 树的左端），
        /// 非 INNER 连接能<b>正确表达</b>，因此无论本开关如何都放行。
        /// </para>
        /// <para>
        /// 与本选项无关的两处：单表 DML、以及 <c>SELECT</c> 里的 JOIN —— 它们不受任何限制。
        /// </para>
        /// </summary>
        public bool AllowNonInnerJoinInMultiTableDml { get; set; }

        /// <summary>
        /// 多表 DML（UPDATE / DELETE）的<b>第 1 跳</b>（目标表与第一张关联表之间）为非 INNER 时，
        /// 是否把它<b>归一化为 INNER</b>，默认 <c>false</c>（即构建期抛）。
        /// <para>
        /// <b>为什么第 1 跳是特例</b>：它的左端是<b>被操作的目标表</b>，而 PG / SQLite 的目标表
        /// 不能出现在 <c>FROM</c> / <c>USING</c> 里（否则报 <c>table name specified more than once</c>）。
        /// 所以这一跳只能由 <c>WHERE</c> 表达 —— 那<b>必然是 INNER 语义</b>：
        /// 写 <c>LEFT JOIN</c> 并不会「保留目标表所有行」，只会被悄悄当成 <c>INNER</c>。
        /// 故默认<b>构建期抛</b>，不静默降级。
        /// </para>
        /// <para>
        /// <b>置 true 会怎样</b>：构建期把该跳<b>显式替换为 <c>InnerJoin</c> 节点</b>，
        /// 渲染器随即走「第 0 跳的 ON 平移进 WHERE」这条老路 —— 产出与用户直接写 <c>InnerJoin</c>
        /// <b>逐字相同</b>（不是文案层面的等价，是 AST 层面的同一形态）。
        /// 开启即表示「我接受这一跳只能是 INNER」。
        /// </para>
        /// <para>
        /// <b>与 <see cref="AllowNonInnerJoinInMultiTableDml"/> 的关系（正交拆分，P66）</b>：
        /// 两者<b>互不代偿</b> —— 前者只管后续跳「如实保留」，本开关只管第 1 跳「降级为 INNER」。
        /// 四个组合（开/关 × 开/关）行为各不相同，见两开关各自的说明。
        /// </para>
        /// <para>
        /// <b>对 SQL Server / MySQL 无影响</b>：目标表就在 JOIN 树左端，第 1 跳的非 INNER 能如实表达。
        /// </para>
        /// </summary>
        public bool CoerceFirstHopJoinToInnerInMultiTableDml { get; set; }

        /// <summary>
        /// <c>Sql.StringAgg</c> 带排序位时，若当前方言<b>不支持</b>聚合内 <c>ORDER BY</c>
        /// （<c>DialectCapabilities.SupportsStringAggOrderBy = false</c>，当前只有 SQLite），
        /// 是否<b>丢弃排序段</b>继续渲染，默认 <c>false</c>（即构建期抛）。
        /// <para>
        /// <b>为什么默认拦</b>：SQLite 的 <c>GROUP_CONCAT</c> 要 <b>3.44.0+</b> 才接受函数内
        /// <c>ORDER BY</c>，本项目 SQLite 基线取 <b>3.39.0</b> ⇒ 带排序的写法渲染出来的 SQL
        /// 在目标库上<b>无法解析</b>（本机 3.41.2 实测报 <c>near "ORDER": syntax error</c>）。
        /// 故默认在渲染期显式否决，不静默降级。
        /// </para>
        /// <para>
        /// <b>置 true 会怎样</b>：不抛，排序段被<b>整个丢弃</b>，渲染成无排序形态
        /// （<c>GROUP_CONCAT(x, s)</c>）。⚠️ 这<b>不是等价替换</b> —— 拼接顺序改由数据库自行决定，
        /// 而 SQLite 官方明确<b>不作顺序保证</b>。开启即表示「我接受结果顺序不确定」。
        /// </para>
        /// <para>
        /// <b>对另外四家（SQL Server / PostgreSQL / MySQL / Oracle）无影响</b>：
        /// 它们的 <c>SupportsStringAggOrderBy = true</c>，带排序照常输出。
        /// </para>
        /// <para>
        /// 与本选项无关的两处：<c>Sql.StringAgg</c> 的<b>无排序</b>形态（五家都支持）、
        /// 以及分隔符守卫（那是任何方言都要过的编译期常量校验）。
        /// </para>
        /// </summary>
        public bool AllowStringAggOrderByDowngrade { get; set; }

        /// <summary>
        /// Upsert 遇到「本方言不支持的能力」时的全局默认策略（V70）。默认
        /// <see cref="Dialect.UnsupportedUpsertBehavior.ThrowException"/>（对齐「不静默降级」铁律）。
        /// <para>
        /// 当前唯一触发点：<c>.OnlyUpdateWhenChanged()</c> 在 MySQL 上（它的
        /// <c>ON DUPLICATE KEY UPDATE</c> 无 WHERE 过滤，无法在 SQL 层跳过无变化行）。
        /// 单次调用可用 <c>UpsertConfig.Behavior</c> 覆盖本基调。
        /// </para>
        /// </summary>
        public Dialect.UnsupportedUpsertBehavior UpsertBehavior { get; set; }

        /// <summary>
        /// <b>每次用临时表表位拼 SQL 之前，先向数据库确认那张表还在</b>，默认 <c>false</c>。
        /// <para>
        /// <b>不开会怎样（默认）</b>：框架只拦「被<b>我们</b>删掉的临时表」（<c>IsDropped</c>）。
        /// 若表是被<b>外部</b>删掉的（人工 <c>DROP</c>、清理工具、上一次异常残留被清），
        /// 本地无从知晓 —— 而在 MySQL / PostgreSQL / SQLite 上，临时表<b>遮蔽</b>同名实体表，
        /// 表一消失，同一个名字就落到业务表上：查询<b>不报错</b>，只是读写悄悄换了张表。
        /// </para>
        /// <para>
        /// <b>开了会怎样</b>：<c>db.From&lt;T&gt;(hot)</c> / <c>InsertInto</c> / <c>Update</c> /
        /// <c>Delete</c> / <c>Upsert</c> / <c>Truncate</c> 在<b>拼 SQL 之前</b>各发一次元数据查询
        /// （五家判据不同，见 <see cref="Dialect.ITempTableDialect.TempTableExists"/>），
        /// 表已不在就当场抛 <see cref="InvalidOperationException"/>，绝不把语句发出去。
        /// </para>
        /// <para>
        /// <b>为什么默认关闭</b>（这条很重要，别随手打开）：
        /// <list type="bullet">
        /// <item><b>代价是每次多一次往返</b> —— 同一个查询里每张临时表各一次；</item>
        /// <item><b>渲染就不再是离线的</b>：<c>ToRendered()</c> 本来<b>不需要连接</b>
        /// （<see cref="ConnectionString"/> 的注释就是这么写的），开启后会需要 ——
        /// 离线生成 SQL、CI 里无数据库的渲染测试都会因此失败。</item>
        /// </list>
        /// 所以它是「拿性能与离线能力换一道保险」的显式选择，不是默认行为。
        /// 只想<b>偶尔</b>确认一次时，用 <c>hot.VerifyExists()</c> 手动调，别开这个开关。
        /// </para>
        /// </summary>
        public bool VerifyTempTableExistsOnUse { get; set; }

        // ⚠️ 尚未落位：EnvironmentProfile（D26 环境兼容档位）——该决策讲了一半未拍板，
        //    现状与「需要什么才能拍」见决策账本 §12.1 第 5 条（2026-11-10 复核仍未落位），
        //    先不放字段，避免出现"配置项存在但行为是空壳"的悬空面。

        /// <summary>
        /// 构造配置。
        /// </summary>
        public WaahDBLOptions()
        {
            FallbackToPrimaryOnReadFailure = true;
            OnUnrouted = UnroutedBehavior.UseDefaultDatabase;
            CommandTimeout = 30;
            MaxRoutedConnections = 8;
            UpsertBehavior = WaahDBL.Dialect.UnsupportedUpsertBehavior.ThrowException;
        }

        /// <summary>
        /// 解析出实际使用的方言。
        /// </summary>
        /// <returns>方言实例。</returns>
        /// <exception cref="InvalidOperationException">两个入口都没给。</exception>
        internal IDialect ResolveDialect()
        {
            if (Dialect != null)
            {
                return Dialect;
            }

            if (!string.IsNullOrEmpty(ProviderName))
            {
                return DialectRegistry.Resolve(ProviderName);
            }

            throw new InvalidOperationException(
                "WaahDBLOptions 未指定方言。请设置 Dialect（推荐，直接给方言实例）"
                + "或 ProviderName（需先由 provider 包注册）。");
        }
    }
}
