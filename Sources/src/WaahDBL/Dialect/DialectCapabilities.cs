namespace WaahDBL.Dialect
{
    /// <summary>
    /// 方言能力标志集（当前 <b>57 个公开属性</b> = 55 个 <c>bool</c> + 2 个枚举
    /// （<see cref="RecursionDepthLimitForm"/> / <see cref="InsertDefaultValuesForm"/>）；
    /// 逐项与演进历史见 <c>CrossDialect/01-CapabilityMatrixTests.能力表字段总数_必须是57</c> 的注释）。
    /// <para>
    /// <b>原则（主计划 §3.3）</b>：标志只允许存在"有对应 API"的项——
    /// 能力矩阵必须等于"实际能调到的 API"，不允许出现"矩阵标得出来、代码调不到"的悬空声明。
    /// <b>反向同样成立</b>：API 退役后标志也须退役 —— P22 删掉
    /// <c>SupportsExplicitBegin</c> 即是此例（BEGIN 交还给 ADO.NET，方言侧不再翻译）。
    /// </para>
    /// <para>
    /// <b>历史上「删掉」的四个标志，三个已随 API 回归</b>（原文写"删掉四个"已不准，逐条订正）：
    /// </para>
    /// <list type="bullet">
    /// <item><description><c>SupportsUpsert</c> / <c>SupportsUpsertSkipUnchanged</c> —— <b>已回归</b>
    /// （V70 落地 <c>db.Upsert&lt;T&gt;()</c>）</description></item>
    /// <item><description><c>SupportsTruncate</c> 及 3 个 Truncate 细节位 —— <b>已回归</b>
    /// （V69 落地 <c>db.Truncate&lt;T&gt;()</c>）</description></item>
    /// <item><description><c>SupportsGroupingSets</c> —— <b>已回归</b>，并与新增的
    /// <c>SupportsRollup</c> / <c>SupportsCube</c> / <c>SupportsRollupWithPlainColumns</c>
    /// 一起构成分组元素四个位（D222）</description></item>
    /// <item><description><c>Merge</c> / <c>Pivot</c> —— <b>仍然没有标志</b>：两者都没有 API。
    /// MERGE 由 Upsert 覆盖其主要用途；PIVOT / UNPIVOT 已在 <b>D223 明确否决</b>
    /// （输出列名来自数据，与强类型投影互斥）</description></item>
    /// </list>
    /// <para>
    /// 标志的语义是"决定构建期抛异常还是等价降级"，不是"查询数据库能干什么"。
    /// </para>
    /// <para>
    /// <b>★ 标志有两种用途，只有第一种要求「有代码读它」（2026-11-10 审计）</b>：
    /// </para>
    /// <list type="number">
    /// <item><description><b>内部守卫的判据</b>（多数）：翻译期 / 渲染期真的读它来决定"抛"还是"改写成等价形态"。
    /// 例：<c>SupportsOutput</c> → <c>OutputCapabilityGuard</c>；<c>SupportsRollup</c> →
    /// <c>EnsureGroupingElementSupported</c>。</description></item>
    /// <item><description><b>对外声明</b>（少数）：<b>没有</b> <c>src/</c> 的消费点，用途是让调用方与文档能查
    /// "这个方言行不行"。这类位通常是<b>冗余</b>的 —— 真正的判据是「某个可选接口是否实现」
    /// 或「接口方法返回空串」。逐条见下方列出的 11 个。</description></item>
    /// </list>
    /// <para>
    /// <b>已知的 11 个「无 <c>src/</c> 消费点」的标志</b>（2026-11-10 全量扫描，逐个核对过，不是缺陷）：
    /// </para>
    /// <list type="bullet">
    /// <item><description><b>8 个五家全 true</b>（连对外查询也没信息量，属历史噪声）：
    /// <c>SupportsIntersect</c> · <c>SupportsExcept</c> · <c>SupportsCte</c> ·
    /// <c>SupportsRecursiveWith</c> · <c>SupportsWindowFunction</c> ·
    /// <c>SupportsDmlStatementWith</c> · <c>SupportsSavepoint</c> · <c>SupportsRollbackToSavepoint</c>。
    /// 渲染器直接出 <c>INTERSECT</c> / <c>WITH</c> / <c>OVER(…)</c>，不看这些位。</description></item>
    /// <item><description><b>真判据是「可选接口是否实现 / 返回空串」</b>：
    /// <c>SupportsForUpdate</c> 与 <c>SupportsNoLock</c> → 实际看 <c>ILockDialect</c> 是否实现
    /// （SQLite 不实现 ⇒ 锁一律不渲染，V50B §4 明文；PG 的 <c>RenderTableLockHint</c> 返回空串
    /// ⇒ <c>NoLock</c> 被静默忽略）；</description></item>
    /// <item><description><b>纯文档位</b>：<c>SupportsTrueAsyncExecution</c> → 13 处引用里 7 处是
    /// <c>&lt;see cref&gt;</c>，只用于让异步方法的 XML 注释能说"SQLite 上会同步阻塞"。</description></item>
    /// </list>
    /// <para>
    /// 因此 <b>D96 的原则要按「必须有 API 对应」来读，而不是「必须有 if 读它」</b>：
    /// 上列 11 个位背后都有真实的 API（<c>Intersect</c> / <c>With</c> / <c>Over</c> / <c>Lock</c> /
    /// <c>*Async</c>），
    /// 只是"不支持时怎么处理"由接口缺失或返回空串决定。若将来要精简，这 8 个全 true 的位是首选，
    /// 但那属于公共 API 的破坏性变更，需单独拍板。
    /// </para>
    /// <para>
    /// 用可写属性而非构造函数：能力表在 provider 的静态只读实例里用对象初始化器一次性写完，
    /// 按名赋值不会错位；56 个构造参数的写法则必然错位，且每加一个标志都要改五处方言构造调用。
    /// </para>
    /// </summary>
    public sealed class DialectCapabilities
    {
        // 注意：以下分组的「项数」是当前值，总数由测试钉住
        // （能力表字段总数_必须是54）；加/删能力位时请同步这里，别只改总数。
        // ───────────────────────── 域能力（20 项）─────────────────────────

        /// <summary>OUTPUT 子句。SQL Server ✓；PG/SQLite 走 RETURNING；Oracle 走 RETURNING INTO；MySQL ✗。</summary>
        public bool SupportsOutput { get; set; }

        /// <summary>RETURNING 子句。PG ✓、SQLite ✓、Oracle 23c+ ✓、MySQL ✗。</summary>
        public bool SupportsReturning { get; set; }

        /// <summary>INTERSECT。五库基本 ✓，MySQL 需 8.0.31+。</summary>
        public bool SupportsIntersect { get; set; }

        /// <summary>EXCEPT。Oracle 用 MINUS（等价改写，不算不支持）。</summary>
        public bool SupportsExcept { get; set; }

        /// <summary>LATERAL。SQLite ✗。</summary>
        public bool SupportsLateral { get; set; }

        /// <summary>APPLY 语法。SQL Server 独占，其余方言走 LATERAL（等价改写）。</summary>
        public bool SupportsApply { get; set; }

        /// <summary>多表 UPDATE。Oracle 23ai 前 ✗、SQLite 需 3.33.0+（D20/D21 版本二态）。</summary>
        public bool SupportsMultiTableUpdate { get; set; }

        /// <summary>多表 DELETE。Oracle 23ai 前 ✗、SQLite ✗（V13 勘误：主计划曾误标 ✅）。</summary>
        public bool SupportsMultiTableDelete { get; set; }

        /// <summary>WITH 子句。五库全 ✓。</summary>
        public bool SupportsCte { get; set; }

        /// <summary>WITH RECURSIVE。PG/MySQL/SQLite 需显式 RECURSIVE 关键字。</summary>
        public bool SupportsRecursiveWith { get; set; }

        /// <summary>窗口函数。五库现代版本全 ✓。</summary>
        public bool SupportsWindowFunction { get; set; }

        /// <summary>
        /// window frame 的 <c>RANGE</c> <b>带偏移</b>形态（<c>RANGE BETWEEN 1 PRECEDING AND CURRENT ROW</c>）。
        /// <para>
        /// <b>只有 SQL Server 为 false</b>（实测 + 官方明文：
        /// "RANGE is only supported with UNBOUNDED and CURRENT ROW window frame delimiters"）。
        /// 其余四家（MySQL / PostgreSQL / Oracle / SQLite）实测均支持。
        /// </para>
        /// <para>
        /// <b>只管偏移形态</b>：<c>RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW</c>
        /// 在五家都成立，不受本标志约束（见 <see cref="SupportsWindowGroupsFrame"/> 与
        /// <c>SqlExpressionTranslator.ValidateWindowFrame</c> 的三条判定）。
        /// </para>
        /// <para>
        /// 消费点：<c>Expressions/SqlExpressionTranslator.ValidateWindowFrame</c>，构建期否决。
        /// <b>不做 RANGE→ROWS 降级</b>：并列值上两者结果不同（10/30/50/80 vs 10/50/50/80），
        /// 降级等于静默改数字。
        /// </para>
        /// </summary>
        public bool SupportsWindowRangeFrameOffset { get; set; }

        /// <summary>
        /// window frame 的 <c>GROUPS</c> 形态（按「并列组」偏移）。
        /// <para>
        /// <b>SQL Server 与 MySQL 为 false</b>（实测：前者 <c>Incorrect syntax near 'GROUPS'</c>，
        /// 后者 <c>This version of MySQL doesn't yet support 'GROUPS'</c>；
        /// MySQL 8.4 手册的 <c>frame_units</c> 语法里也确实只有 <c>{ROWS | RANGE}</c>）。
        /// PostgreSQL / Oracle / SQLite 实测支持。
        /// </para>
        /// <para>
        /// 消费点：同 <see cref="SupportsWindowRangeFrameOffset"/>，构建期否决、不降级。
        /// </para>
        /// </summary>
        public bool SupportsWindowGroupsFrame { get; set; }

        /// <summary>
        /// window frame 的 <c>EXCLUDE</c> 子句（<c>EXCLUDE CURRENT ROW / GROUP / TIES / NO OTHERS</c>）。
        /// <para>
        /// <b>PostgreSQL / Oracle / SQLite 为 true，SQL Server / MySQL 为 false</b>。
        /// 依据是五真库实测：SS 报 <c>Incorrect syntax near 'EXCLUDE'</c>、MySQL 报
        /// <c>This version of MySQL doesn't yet support 'EXCLUDE'</c>，四种形态一个都不认；
        /// 注意连 <c>NO OTHERS</c>（语义上是空操作）也一样语法错。
        /// </para>
        /// <para>
        /// 消费点：<c>SqlExpressionTranslator.ValidateWindowFrame</c>，构建期否决、不降级
        /// —— 去掉 EXCLUDE 会改变结果（那是"少挖了行"，不是写法差异）。
        /// </para>
        /// </summary>
        public bool SupportsWindowFrameExclude { get; set; }

        /// <summary>Upsert（V11 立项后恢复的标志）。</summary>
        public bool SupportsUpsert { get; set; }

        /// <summary>
        /// Upsert 能否在 SQL 层表达「跳过无变化行」（= 新值 ≠ 旧值才写）。V70 新增。
        /// <para>
        /// 消费点唯一：<c>.OnlyUpdateWhenChanged()</c> 的守卫 <c>UpsertCapabilityGuard</c>。
        /// </para>
        /// <para>
        /// 逐家取值：
        /// <list type="bullet">
        /// <item>PostgreSQL ✓：<c>ON CONFLICT … DO UPDATE SET … WHERE … IS DISTINCT FROM …</c></item>
        /// <item>SQLite ✓：<c>ON CONFLICT … DO UPDATE SET … WHERE … IS NOT …</c></item>
        /// <item>SQL Server ✓：<c>MERGE … WHEN MATCHED AND source.col &lt;&gt; target.col THEN UPDATE</c></item>
        /// <item>Oracle ✓：<c>MERGE … WHEN MATCHED THEN UPDATE SET … WHERE …</c></item>
        /// <item>MySQL ✗：<c>ON DUPLICATE KEY UPDATE</c> 无 <c>WHERE</c> 过滤，只能在应用层判
        /// <c>ExecuteNonQuery</c> 返回值近似 —— 守卫据此按 <c>UnsupportedUpsertBehavior</c> 处置
        /// （默认抛，显式 <c>Fallback</c> 则降级并在 <c>UpsertResult.WasFallback</c> 标记）。</item>
        /// </list>
        /// </para>
        /// </summary>
        public bool SupportsUpsertSkipUnchanged { get; set; }

        /// <summary>
        /// <b>INSERT 的 <c>.IgnoreConflicts()</c>（不指定冲突键，任意唯一约束冲突即跳过）能否原生表达</b>
        /// （D392）。
        /// <para>
        /// 逐家取值：
        /// <list type="bullet">
        /// <item>PostgreSQL ✓：<c>INSERT … ON CONFLICT DO NOTHING</c>（<b>不带</b>冲突目标 ⇒ 任意唯一/排他约束冲突都跳过；NOT NULL 仍报错）。</item>
        /// <item>SQLite ✓：同 PG 形态 <c>ON CONFLICT DO NOTHING</c>（真库实测 2026-12-19：主键/二级唯一都跳过，NOT NULL 仍报错）。
        /// 不用 <c>INSERT OR IGNORE</c>：它把 NOT NULL / CHECK 也一并吞掉，与 PG 语义不一致。</item>
        /// <item>MySQL ✓：<c>ON DUPLICATE KEY UPDATE col = tbl.col</c>（对任意唯一索引都触发；不用 <c>INSERT IGNORE</c>，
        /// 它会把截断也降级成警告并写入坏值 —— D136 已否决）。</item>
        /// <item>SQL Server / Oracle ✗：冲突跳过只能走 <c>MERGE … ON &lt;键&gt;</c>，<b>必须</b>有匹配键 ⇒
        /// 无键形态构建期否决（由 <c>InsertConflictGuard</c> 抛；按主键/唯一键跳过请用
        /// <c>UpsertBuilder.DoNothing()</c> —— 它的冲突键来自显式 <c>.On(…)</c> 或主键推断）。</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>默认 false（fail-closed）</b>：新方言忘配时按不支持处理，构建期拒绝而不是渲染非法 SQL。
        /// 消费点：<c>InsertBuilder.IgnoreConflicts()</c>（无参重载）。
        /// </para>
        /// </summary>
        public bool SupportsKeylessConflictSkip { get; set; }

        /// <summary>TRUNCATE（V11 立项后新增的标志）。注意 SQLite **没有** TRUNCATE 语句（DELETE FROM 无 WHERE 不等价：不重置自增、语义不同）。</summary>
        public bool SupportsTruncate { get; set; }

        /// <summary>
        /// TRUNCATE 是否是「会隐式提交当前事务」的 DDL（V69 新增）。
        /// <para>
        /// MySQL / Oracle 的 TRUNCATE 是 DDL，会提交调用方整个事务；SQL Server / PostgreSQL 的
        /// TRUNCATE 可回滚（受事务保护）。守卫 <c>TruncateCapabilityGuard</c> 依据本位在检测到
        /// 活动事务时抛 <c>InvalidOperationException</c>，避免「清空表」悄悄把用户事务一起提交。
        /// </para>
        /// <para>
        /// ★ 为什么是能力位而不是守卫里的硬编码方言名：这是「方言事实应收口到能力矩阵」的铁律
        /// （同 <c>SupportsProcOutParameter</c> V32 的收口理由）—— 散落成字符串比较，加第六种方言时必漏改。
        /// </para>
        /// </summary>
        public bool TruncateImplicitCommit { get; set; }

        /// <summary>
        /// TRUNCATE 能否<b>重置</b>自增序列（V69 新增）。Oracle ✗ —— 它的 <c>TRUNCATE TABLE</c>
        /// 不回收 SEQUENCE 当前值，用户意图 <c>IdentityReset.Restart</c> 在 Oracle 上做不到 → 构建期否决。
        /// </summary>
        public bool TruncateRestartIdentity { get; set; }

        /// <summary>
        /// TRUNCATE 能否<b>保留</b>自增序列（V69 新增）。SQL Server / MySQL ✗ —— 它们原生就重置，
        /// 用户意图 <c>IdentityReset.Preserve</c> 在这两家上做不到 → 构建期否决。
        /// <para>
        /// ★ 与 <see cref="TruncateRestartIdentity"/> 分开两位而不是合成一位：两条轴互不重叠 ——
        /// Oracle（Restart ✗ / Preserve ✓）与 MySQL（Restart ✓ / Preserve ✗）恰好相反，
        /// 合成一位无法表达这两格。
        /// </para>
        /// </summary>
        public bool TruncatePreserveIdentity { get; set; }

        // ─────────────── 连接能力（V22 新增 2 项）───────────────

        /// <summary>
        /// RIGHT [OUTER] JOIN。SQLite 自 <b>3.39.0</b>（2022-06）起才支持，本项目 SQLite 基线即取该版本 → ✓。
        /// <para>
        /// 与 <see cref="SupportsFullJoin"/> 分开两位而不是合并成一位：MySQL 有 RIGHT 却没 FULL，
        /// 合并后无法表达这一格（要么误禁 MySQL 的 RIGHT，要么误放它的 FULL）。
        /// </para>
        /// </summary>
        public bool SupportsRightJoin { get; set; }

        /// <summary>
        /// FULL [OUTER] JOIN。MySQL <b>语法层面就没有</b>（只有 INNER / LEFT / RIGHT / CROSS）→ ✗；
        /// SQLite 与 RIGHT 同批（3.39.0+）→ ✓。
        /// <para>
        /// 标 false 时构建期显式否决，<b>不</b>自动改写成「LEFT JOIN ∪ RIGHT JOIN 的 UNION」——
        /// 那需要知道用哪一列做主键写反连接谓词（<c>WHERE 右表.主键 IS NULL</c>），
        /// 渲染层从 AST 推不出唯一键，属主计划 §3.3 的"假装等价"范畴。
        /// </para>
        /// </summary>
        public bool SupportsFullJoin { get; set; }

        // ─────────────── CTE × DML 组合能力（V22 新增 2 项）───────────────

        /// <summary>
        /// DML 语句能承载语句级 WITH 定义。五库全 ✓。
        /// <para>
        /// 语义只问"能不能承载"，<b>不问位置</b>：SQL Server / PG / SQLite 的三种 DML 都在语句首，
        /// MySQL 只有 UPDATE / DELETE 在语句首（INSERT 是"列清单之后、SELECT 之前"），
        /// Oracle 则完全没有语句首 WITH（INSERT 靠"列清单后"、UPDATE / DELETE 靠"下沉进子查询"）。
        /// 位置差异属渲染器实现细节，不上升为能力位 —— 否则 Oracle 会被误判成"不支持"。
        /// </para>
        /// <para>
        /// 注意与 <see cref="SupportsCte"/> 的分工：后者管"能否用 CTE"，本项管"CTE 能否与 DML
        /// 组合"。某方言若将来只支持 SELECT 侧 CTE，就会是 <c>SupportsCte = true</c> +
        /// 本项 <c>false</c>。
        /// </para>
        /// </summary>
        public bool SupportsDmlStatementWith { get; set; }

        /// <summary>
        /// 能直接把 CTE 名当作 DML 目标，即 <c>WITH c AS (…) UPDATE c SET …</c> / <c>DELETE FROM c …</c>
        /// （主计划 §四 档三）。<b>仅 SQL Server ✓</b>：其 CTE 可更新（可更新 CTE 规则下）。
        /// 其余四家都不行 —— PG 的 CTE 是临时结果集、MySQL 的 DML 目标必须是表或视图、
        /// Oracle / SQLite 同此 —— 表现是"把 CTE 名当表名用"（报"表不存在"）。
        /// </summary>
        /// <remarks>
        /// S3 只落位，暂<b>无消费者</b> —— 消费方是 S4 的 <c>UpdateBuilder/DeleteBuilder.OnCte</c>。
        /// 提前落位是为了让 S4 的构建期门禁与能力矩阵测试同步成型，避免 S4 再动一次闸门。
        /// </remarks>
        public bool SupportsDmlOnCte { get; set; }

        /// <summary>
        /// 递归 CTE 的<b>边界</b>（最后一个锚点 → 第一个递归成员）是否允许 <c>UNION</c>（去重）。
        /// <para>
        /// SQL Server / Oracle = <c>false</c>：官方强制边界用 <c>UNION ALL</c>
        /// （SS「UNION ALL is the only set operator allowed between the last anchor member and
        /// first recursive member」；Oracle「You must combine the recursive member with the anchor
        /// member using the UNION ALL set operator」）。
        /// PostgreSQL / MySQL / SQLite = <c>true</c>：两者皆可，<c>UNION</c> 每轮去重 → 天然防死循环。
        /// </para>
        /// <para>
        /// 锚点<b>之间</b>的 <c>UNION / INTERSECT / EXCEPT</c> 五家都允许，不受本项影响。
        /// </para>
        /// <para>
        /// V29：<b>按方言配死</b>，不提供任何用户配置入口 —— 这不是可调策略，是各库的语法事实。
        /// </para>
        /// </summary>
        public bool RecursiveUnionDistinct { get; set; }

        /// <summary>
        /// 是否允许<b>多个递归成员</b>（<c>anchor UNION ALL m1 UNION ALL m2</c>）。
        /// <para>
        /// SQL Server / MySQL / SQLite = <c>true</c>；Oracle「must contain two query blocks」、
        /// PostgreSQL「Only one recursive self-reference is permitted per query」= <c>false</c>。
        /// </para>
        /// <para>
        /// ★ <b>V42 订正</b>：MySQL / SQLite 原为 <c>false</c>，系<b>误读原文</b>所致 ——
        /// MySQL 8.0 官方 15.2.20「The recursive <c>SELECT</c> part must reference the CTE only once
        /// and only in its <c>FROM</c> clause, not in any subquery」是<b>按 query block</b>（每个
        /// 递归 <c>SELECT</c>）说的，<b>不是</b>「整个递归部分只能引用一次」；同章另有
        /// 「Each <c>SELECT</c> part can itself be a union of multiple <c>SELECT</c> statements.」
        /// 与「If the recursive part has multiple query blocks, iterations of each query block are
        /// scheduled in unspecified order…」。SQLite 官方「more than one of each is allowed」
        /// （复合 recursive-select 自 <b>3.34.0</b> 起支持，本项目 SQLite 基线 3.39.0 已满足）。
        /// </para>
        /// <para>
        /// 注意与「多个<b>锚点</b>」区分：锚点可以多个是五家一致的事实（V29 U3），不受本项影响。
        /// </para>
        /// <para>V29：同样按方言配死。</para>
        /// </summary>
        public bool SupportsMultipleRecursiveMembers { get; set; }

        /// <summary>
        /// <b>递归 CTE 深度上限的形态</b>（D235）—— 决定 <c>ctes["x"].WithMaxRecursion(n)</c> 怎么落。
        /// <para>
        /// SQL Server = <see cref="RecursionDepthLimitForm.StatementHint"/>（<c>OPTION (MAXRECURSION n)</c>，
        /// 默认上限 100、允许 0–32767）；MySQL = <see cref="RecursionDepthLimitForm.SessionOnly"/>
        /// （<c>@@cte_max_recursion_depth</c>，默认 1000，<b>没有</b>语句级写法）；
        /// PG / Oracle / SQLite = <see cref="RecursionDepthLimitForm.None"/>（无上限）。
        /// 五家真库实测见 <c>.probe/recursion-limits.txt</c>。
        /// </para>
        /// <para>
        /// ★ <b>为什么不是 bool</b>：要区分的是「有上限且可调（SS）」「有上限但只能在会话上调（MySQL）」
        /// 「根本没有上限（其余三家）」三种处置 —— 详见 <see cref="RecursionDepthLimitForm"/> 的说明。
        /// </para>
        /// <para>
        /// ★ 本项<b>不是</b>「有没有递归 CTE」（那是 <see cref="SupportsRecursiveWith"/>，五家全 true）。
        /// 它只回答「深度能不能从 SQL 里调」。
        /// </para>
        /// </summary>
        public RecursionDepthLimitForm RecursionDepthLimit { get; set; }

        // ───────────────────────── 事务能力（4 项）─────────────────────────
        //
        // ★ P22（Bug1 甲案）：原「显式 BEGIN」能力位 SupportsExplicitBegin 已删除。
        //   它从设立起就零消费 —— 没有任何读点，只被能力矩阵断言引用。
        //   而「开事务」的权威是 DbConnection.BeginTransaction（含隔离级别），
        //   方言侧不需要、也不应该再翻译一条 BEGIN 下发（那正是 Bug1 双开的来源）。
        //   没有 API 就不留位（铁律「凡有 API 才能加能力位」的反面）。

        /// <summary>SAVEPOINT。五库全 ✓。</summary>
        public bool SupportsSavepoint { get; set; }

        /// <summary>ROLLBACK TO SAVEPOINT。五库全 ✓。</summary>
        public bool SupportsRollbackToSavepoint { get; set; }

        /// <summary>RELEASE SAVEPOINT。SQL Server / Oracle ✗。</summary>
        public bool SupportsReleaseSavepoint { get; set; }

        /// <summary>原生批量通道（<see cref="IBulkInsertDialect"/>）在传入事务时能否真正参与其原子性。
        /// SQL Server（三参 <c>SqlBulkCopy(conn, opts, sqlTransaction)</c> 显式挂事务）/
        /// Oracle（数组绑定命令 <c>command.Transaction = tx</c>）/
        /// PostgreSQL（COPY 并入连接当前事务，且 BulkInsert 内已断言事务归属）✓；
        /// MySQL（LOAD DATA LOCAL INFILE 隐式提交）✗；SQLite 无原生通道、恒走多行 VALUES 故按 ✗ 处理。</summary>
        public bool SupportsTransactionalBulk { get; set; }

        // ───────────────────────── 异步能力（2 项）─────────────────────────

        /// <summary>
        /// 该驱动是否提供<b>真正的异步 I/O</b>（D166）。
        /// <para>
        /// <b>为什么需要这一位</b>：并不是所有 ADO.NET 驱动都把 <c>Async</c> 方法实现成异步。
        /// <b>Microsoft.Data.Sqlite</b> 的 <c>ExecuteReaderAsync</c> / <c>ExecuteNonQueryAsync</c>
        /// 等都是<b>同步执行包一个已完成的 Task</b> —— 文件型数据库本来就没有网络往返可等，
        /// 驱动选择如实如此。于是 <c>await query.ToListAsync()</c> 在 SQLite 上会
        /// <b>同步阻塞调用线程</b>，只是写法看着异步。
        /// </para>
        /// <para>
        /// ★ <b>本库不拦截、也不模拟</b>：拦截会让单机上位机程序（SQLite 的主要场景）白写一套异步 API；
        /// 模拟一个"假异步"则更糟 —— 把「同步」伪装成「异步」正是本库反对的静默降级。
        /// 所以这里只<b>如实标注</b>：调用方自查这一位，自己决定要不要在 SQLite 上用异步。
        /// </para>
        /// <para>默认 <c>true</c>（其它四家的驱动都有真异步实现）。</para>
        /// </summary>
        public bool SupportsTrueAsyncExecution { get; set; } = true;

        /// <summary>
        /// <b><c>AVG(整型列)</c> 是否返回整型（从而把小数截断）</b>。
        /// <para>
        /// <b>实测</b>（2026-11-08，五库真跑 <c>AVG(q)</c>，q 为 int 且值 1、2）：
        /// </para>
        /// <list type="bullet">
        /// <item>SQL Server：<c>1</c> —— 它的 <c>AVG</c> 返回<b>输入类型</b>（int），小数被截掉；</item>
        /// <item>PostgreSQL：<c>1.5000000000000000</c>；MySQL：<c>1.5000</c>；
        /// Oracle / SQLite：<c>1.5</c>。</item>
        /// </list>
        /// <para>
        /// <b>为什么要这个位</b>：<c>Average</c> 的签名是
        /// <c>decimal Average(Expression&lt;Func&lt;T, decimal&gt;&gt;)</c>，所以<b>每个调用者都必须写
        /// <c>(decimal)x.Qty</c></b>；而翻译器把「数值族之间的 Convert」当成无操作丢掉
        /// （`int → decimal` 在 SQL 里通常确实无需转换），于是这个意图传不到 SQL ——
        /// SQL Server 用户会<b>静默</b>拿到截断值（1 而不是 1.5）。
        /// </para>
        /// <para>
        /// 为真时，<c>Average</c> 在整型源列上补一个 <c>* 1.0</c>（参数位置的字面量，
        /// 实测 <c>AVG(q * 1.0)</c> 在 SQL Server 返回 1.500000）。不引入参数、不改其它方言。
        /// </para>
        /// <para>默认 <c>false</c>（四家不截断）；只有 SQL Server 显式置 true。</para>
        /// </summary>
        public bool AverageOverIntegralTruncates { get; set; }

        /// <summary>
        /// <b><c>SUM(整型列)</c> 是否返回整型（从而可能溢出）</b>（P37）。
        /// <para>
        /// <b>实测</b>（2026-11-15）：SQL Server 的 <c>SUM(int)</c> 返回 <b>int</b> ——
        /// 两行各 <c>1_500_000_000</c> 相加就 <c>Arithmetic overflow</c>；
        /// PostgreSQL 的 <c>SUM(int4)</c> 返回 bigint、MySQL 返回 DECIMAL、
        /// Oracle 返回 NUMBER、SQLite 返回 integer（9.2e18 才溢出）。
        /// </para>
        /// <para>
        /// <b>为什么要这个位</b>：<c>Sum</c> 的签名是
        /// <c>decimal Sum(Expression&lt;Func&lt;T, decimal&gt;&gt;)</c>，用户看到 <c>decimal</c> 会以为安全；
        /// 而 <c>Sum(x =&gt; x.IntColumn)</c> 靠隐式转换编译通过，SQL 里发的仍是
        /// <c>SUM(intcol)</c> —— 签名承诺的 <c>decimal</c> 与库侧实际算的 <c>int</c> 不是一回事。
        /// </para>
        /// <para>
        /// 为真时，<c>Sum</c> / <c>SumDistinct</c> 在整型源列上补一个 <c>* 1.0</c>
        /// （与 <see cref="AverageOverIntegralTruncates"/> 同一手法：参数位置的字面量，不占参数编号），
        /// 让库侧按小数求和，结果类型与签名一致。其余四家本来就返回宽类型，多乘一次只会让 SQL 变脏。
        /// </para>
        /// <para>默认 <c>false</c>；只有 SQL Server 显式置 true。</para>
        /// </summary>
        public bool SumOfIntegralOverflows { get; set; }

        // ───────────────────────── 锁能力（5 项）─────────────────────────

        /// <summary>读时锁行。SQL Server 走提示三件套、PG/MySQL 8.0+/Oracle 走 FOR UPDATE、SQLite ✗。</summary>
        public bool SupportsForUpdate { get; set; }

        /// <summary>NOLOCK 脏读。仅 SQL Server 原生；其余方言按 §3.3 属"假装等价"范畴，降级与否则由 D15 分界清单定。</summary>
        public bool SupportsNoLock { get; set; }

        /// <summary>
        /// <c>FOR UPDATE</c> 能否与<b>结果集形态类子句</b>（<c>GROUP BY</c> / <c>HAVING</c> /
        /// <c>DISTINCT</c> / 聚合函数）同处一条语句。V52 批次 B 新增。
        /// <para>
        /// <b>为什么单列一位</b>：这些形态下「返回行」不再与基表行一一对应，锁无从落到具体行上 ——
        /// PostgreSQL 官方原文「The locking clauses cannot be used in contexts where returned rows
        /// cannot be clearly identified with individual table rows; <b>for example they cannot be
        /// used with aggregation</b>.」；Oracle 同一约束报 <c>ORA-02014</c>（官方 RESTRICTIONS：
        /// 「You cannot specify this clause with … the DISTINCT operator, CURSOR expression,
        /// set operators, <b>group_by_clause</b>, or aggregate functions」）。
        /// </para>
        /// <para>
        /// <b>逐家取值（V52 五方言探针 + 官方原文，2026-10-07）</b>：
        /// <b>PostgreSQL ✗、Oracle ✗</b> ⇒ 构建期抛 <c>NotSupportedException</c>（守卫
        /// <c>Expressions/LockAggregationGuard</c>）；
        /// <b>SQL Server ✓</b> —— <c>WITH (UPDLOCK, ROWLOCK)</c> 是<b>表级提示</b>，与分组 / 去重 /
        /// 聚合无互斥关系（T-SQL 官方 table hints 页未设此类限制）；
        /// <b>MySQL ✓</b> —— 官方 SELECT 页对 <c>FOR UPDATE</c> 的限制只涉及 <c>OF tbl_name</c> 的写法
        /// 与 <c>CREATE TABLE … SELECT</c>，<b>未</b>列出分组 / 去重限制（= <b>未设限</b>，非明文允许）；
        /// <b>SQLite ✓</b> —— 本就不实现 <c>ILockDialect</c>、<c>FOR UPDATE</c> 一律不渲染 ⇒ 无冲突。
        /// </para>
        /// <para>
        /// ★ <b>为什么是抛而不是省略</b>（与 <see cref="SupportsForUpdate"/> 为假时的处置相反）：
        /// 省略 <c>FOR UPDATE</c> 会把"锁"整条丢掉 ⇒ 并发保护<b>变弱</b>，属"丢操作"；
        /// 而 <see cref="SupportsForUpdate"/> 为假是"本就没有等价物"，静默不渲染才是对的
        /// （见 V50B §4 二态表：省略方向恒为「更紧或不变」）。
        /// </para>
        /// </summary>
        public bool SupportsForUpdateWithGrouping { get; set; }

        /// <summary>
        /// <c>FOR UPDATE</c> 能否与<b>集合运算</b>（<c>UNION</c> / <c>UNION ALL</c> /
        /// <c>INTERSECT</c> / <c>EXCEPT</c>）同处一条语句。V53 新增。
        /// <para>
        /// <b>为什么单列一位</b>：它与 <see cref="SupportsForUpdateWithGrouping"/> 问的是
        /// <b>两条互不重叠的轴</b>。活证据 = MySQL：在「分组」轴上是宽松的（官方未设限 ⇒ true），
        /// 在「集合运算」轴上是严格的（8.0 起明文禁止 ⇒ false）。合并成一位必然错一格 ——
        /// 要么误放 MySQL 的 UNION 锁，要么误禁它的 GROUP BY 锁。
        /// </para>
        /// <para>
        /// <b>逐家取值（P55 五方言探针 + 官方原文，2026-10-08）</b>：
        /// <b>PostgreSQL ✗</b> —— 官方 SELECT 页「FOR NO KEY UPDATE, FOR UPDATE, FOR SHARE and
        /// FOR KEY SHARE cannot be specified either for a UNION result or for any input of a
        /// UNION」（INTERSECT / EXCEPT 同），报
        /// <c>FOR UPDATE is not allowed with UNION/INTERSECT/EXCEPT</c>；
        /// <b>MySQL ✗</b> —— 官方 UNION 页「Locking clauses (FOR UPDATE, LOCK IN SHARE MODE) are
        /// allowed only in non-UNION queries… This statement is no longer accepted as valid:
        /// <c>SELECT 1 FOR UPDATE UNION SELECT 1 FOR UPDATE;</c>」，报 <c>ER_WRONG_USAGE (1221)</c>；
        /// <b>Oracle ✗</b> —— 官方 SELECT 页 RESTRICTIONS「You cannot also specify the
        /// for_update_clause with the set operators.」；
        /// <b>SQL Server ✓</b> —— <c>WITH (UPDLOCK, ROWLOCK)</c> 是<b>表级提示</b>，
        /// 与集合运算无互斥关系（T-SQL 未设此类限制）；
        /// <b>SQLite ✓</b> —— 本就不实现 <c>ILockDialect</c> ⇒ <c>FOR UPDATE</c> 一律不渲染。
        /// </para>
        /// <para>
        /// ★ <b>为什么是抛而不是省略</b>（与 <see cref="SupportsForUpdate"/> 为假时的处置相反）：
        /// 省略 <c>FOR UPDATE</c> 会把"锁"整条丢掉 ⇒ 并发保护<b>变弱</b>，属"丢操作"；
        /// 而 <see cref="SupportsForUpdate"/> 为假是"本就没有等价物"，静默不渲染才是对的。
        /// 守卫 = <c>Expressions/LockScopeGuard</c>。
        /// </para>
        /// </summary>
        public bool SupportsForUpdateWithSetOperation { get; set; }

        /// <summary>
        /// <c>FOR UPDATE</c> 能否出现在<b>非顶层 SELECT</b> 里 —— 即 CTE 定义体、
        /// 派生表 / 连接子查询（<c>LeftJoinSub</c> / <c>Apply</c>）、表达式内联子查询。V53 新增。
        /// <para>
        /// <b>为什么单列一位</b>：这是「语句嵌套」轴，与「分组」轴、「集合运算」轴都不重叠。
        /// </para>
        /// <para>
        /// <b>逐家取值（P55 五方言探针 + 官方原文，2026-10-08）</b>：
        /// <b>Oracle ✗</b> —— 官方 SELECT 页「You can specify this clause only in a top-level
        /// SELECT statement, not in subqueries.」；
        /// <b>PostgreSQL ✓</b> —— 官方**明文允许且阐述语义**：「When a locking clause appears in a
        /// sub-SELECT, the rows locked are those returned to the outer query by the sub-query.」，
        /// 并给出 <c>SELECT * FROM (SELECT * FROM mytable FOR UPDATE) ss WHERE col1 = 5;</c>；
        /// 对 WITH 更反过来<b>推荐</b>把锁写在 CTE 里：「these clauses do not apply to WITH queries
        /// referenced by the primary query. If you want row locking to occur within a WITH query,
        /// specify a locking clause within the WITH query.」；
        /// <b>MySQL ✓</b> —— 官方锁读页「A locking read clause in an outer statement does not lock
        /// the rows of a table in a nested subquery unless a locking read clause is also specified
        /// in the subquery.」，并给出 <c>… (SELECT c1 FROM t2 FOR UPDATE) FOR UPDATE;</c>；
        /// <b>SQL Server ✓</b> —— 表级提示，不受「只能顶层」约束；
        /// <b>SQLite ✓</b> —— 不渲染 <c>FOR UPDATE</c>。
        /// </para>
        /// <para>
        /// ★ <b>为什么本项只有官方文档支撑</b>：Oracle 无本地真库（口径：文档优先）；
        /// 且 P54 探针已证 <c>WithSubQuery</c> 内层链的 <c>.Lock()</c> <b>不可达</b>
        /// （翻译层白名单直接抛 <c>APPLY 子查询链里不支持的方法 Lock()</c>）⇒ 本项的实际落点是
        /// CTE 定义体与 <c>LeftJoinSub</c> / <c>Apply</c> 的派生表。
        /// </para>
        /// </summary>
        public bool SupportsForUpdateInSubquery { get; set; }

        // ─────────────── 存储过程能力（V32 新增 1 项；D212 补 1 项）───────────────

        /// <summary>
        /// 该库<b>有没有存储过程</b>（<c>db.Ado.Proc(name)</c> 可用与否）。
        /// <para>
        /// <b>为什么必须有这一位</b>：D212 之前 <c>ProcBuilder.ThrowIfUnsupported</c> 写的是
        /// <c>if (_context.Dialect.Name == "Sqlite")</c> —— 而它<b>上一行</b>的注释刚写着
        /// 「不再硬编码方言名字符串」（D37）。后果不是「难看」而是具体错误：任何自定义方言
        /// 或包装方言（名字不叫 <c>Sqlite</c>）都会绕过这道门禁，然后在驱动层撞一句
        /// 与「没有存储过程」毫无关系的错。
        /// </para>
        /// <para>
        /// <b>默认 false</b>：新方言不声明就不给用 —— 与「宁可构建期否决、不可静默降级」同向。
        /// 四家显式置 true（SQL Server / PostgreSQL / MySQL / Oracle），SQLite 保持 false。
        /// </para>
        /// <para>
        /// ⚠️ 与 <see cref="SupportsProcOutParameter"/> 是两件事：本项问「有没有过程可以调」，
        /// 那位问「调到之后能不能取回 OUT / INOUT 参数」。SQLite 两项皆 false；
        /// MySQL 是「有过程、但没有 OUT 回填」。
        /// </para>
        /// </summary>
        public bool SupportsStoredProcedure { get; set; }

        /// <summary>
        /// 存储过程支持 <c>OUT</c> / <c>INOUT</c> 参数（<c>ProcBuilder.Out&lt;T&gt;</c> +
        /// <c>ExecuteWithOutput&lt;T&gt;</c> 能取回值）。
        /// <para>
        /// SQL Server / Oracle / PostgreSQL 11+ ✓；MySQL ✗ ——
        /// MySQL 的 <c>CALL</c> 要取 OUT 参数需要「三条语句 + 会话变量」，
        /// 语义与本库的单命令模型不齐（<c>ExecuteWithOutput&lt;T&gt;</c> 只发一次
        /// <c>ExecuteNonQuery</c>，没有「再查一次 <c>SELECT @var</c>」这一步）。
        /// SQLite 无存储过程，本项对它无意义（由 <c>ProcBuilder.ThrowIfUnsupported</c>
        /// 在更前面拦掉）。
        /// </para>
        /// <para>
        /// ⚠️ <b>不要与本类的 <see cref="SupportsOutput"/> 混淆</b> —— 那一位说的是
        /// 语句级 <c>OUTPUT</c> 子句（DML 的返回行集）。两者名字像、语义无关：
        /// 本项问「存储过程的参数方向」，<see cref="SupportsOutput"/> 问
        /// 「DML 能不能带 OUTPUT 子句」。V32 之前本项是 <c>ProcBuilder</c> 里的一个
        /// <b>私有属性</b>，靠硬编码方言名字符串判定 —— 与能力位同名却各说各话，
        /// 是真实的误导源，故收口到这里。
        /// </para>
        /// </summary>
        public bool SupportsProcOutParameter { get; set; }

        /// <summary>
        /// 驱动的 <c>DbParameter</c> 会<b>回填</b> <c>ParameterDirection.ReturnValue</c>
        /// （存储过程的 <c>RETURN</c> 值）。
        /// <para>
        /// <b>只有 SQL Server ✓</b>：<c>SqlCommand</c> 会把 <c>RETURN</c> 写进一个
        /// <c>Direction = ReturnValue</c> 的参数。
        /// </para>
        /// <para>
        /// ⚠️ <b>其余四家不是"报错"，而是<b>静默不管</b></b>（V80 实测）：
        /// MySQL / PostgreSQL / Oracle / SQLite 都<b>接受</b>这个方向、<b>不报错</b>，
        /// 但执行完参数值仍是 <c>null</c> —— 调用方拿到的是「成功 + 空值」，最难查的那类。
        /// 所以本库在<b>绑参阶段</b>就按本位否决（<c>Feature = "参数方向"</c>），
        /// 而不是把它交给驱动去"安静地忽略"。
        /// </para>
        /// <para>
        /// ⚠️ 与 <see cref="SupportsProcOutParameter"/> 是两件事：那一位问的是
        /// 「<c>ProcBuilder.ExecuteWithOutput&lt;T&gt;</c> 能不能拿到 OUT/INOUT」，
        /// 受<b>本库调用形态</b>限制（MySQL 因此为 false，但它的驱动其实支持 OUT 参数，
        /// 走 <c>Ado</c> + <see cref="ParameterSpec"/> 就能拿到）。
        /// 本项问的是「驱动会不会回填 <c>ReturnValue</c>」——纯驱动能力。
        /// </para>
        /// </summary>
        public bool SupportsReturnValueParameter { get; set; }

        // ─────────────── 字符串聚合能力（V63 新增 1 项）───────────────

        /// <summary>
        /// 字符串聚合（<c>Sql.StringAgg</c>）能否带<b>函数内 ORDER BY</b>（= 决定拼接顺序）。V63 新增。
        /// <para>
        /// <b>为什么单列一位</b>：五家的「无排序」形态都可用（函数名虽有三派 —— SQL Server / PG 的
        /// <c>STRING_AGG</c>、MySQL / SQLite 的 <c>GROUP_CONCAT</c>、Oracle 的 <c>LISTAGG</c> —— 但都能表达），
        /// 差别只在「能不能在聚合内部排序」，这是<b>独立的一条轴</b>：
        /// </para>
        /// <list type="bullet">
        /// <item>SQL Server ✓：<c>STRING_AGG(x, s) WITHIN GROUP (ORDER BY k)</c>（2017+）。</item>
        /// <item>PostgreSQL ✓：<c>string_agg(x, s ORDER BY k)</c>（ORDER BY 在参数列表内、所有参数之后）。</item>
        /// <item>MySQL ✓：<c>GROUP_CONCAT(x ORDER BY k SEPARATOR s)</c>（ORDER BY 在 SEPARATOR 之前）。</item>
        /// <item>Oracle ✓：<c>LISTAGG(x, s) WITHIN GROUP (ORDER BY k)</c>（WITHIN GROUP 与 ORDER BY 同进同退）。</item>
        /// <item>SQLite ✗：<c>GROUP_CONCAT</c> 的函数内 <c>ORDER BY</c> 要 <b>3.44.0+</b>（2023-11），
        /// 本项目 SQLite 基线取 <b>3.39.0</b>；本机 3.41.2 真库实测
        /// <c>SELECT group_concat(x ORDER BY x) …</c> 报 <c>near "ORDER": syntax error</c>。</item>
        /// </list>
        /// <para>
        /// ★ <b>为什么 SQLite 是「抛」而不是「静默丢排序」</b>：丢排序会让聚合结果顺序变成不确定，
        /// 属主计划 §3.3 的「假装等价」，且 SQLite 官方明确<b>不保证</b> <c>GROUP_CONCAT</c> 的顺序
        /// （所以也<b>不</b>改写成「子查询先 ORDER BY 再聚合」）。故默认构建期否决；确要接受
        /// 「无顺序保证」须显式打开 <see cref="WaahDBL.WaahDBLOptions.AllowStringAggOrderByDowngrade"/>。
        /// </para>
        /// <para>
        /// 本项<b>有 API</b>（<c>Sql.StringAgg</c> 的三参重载）+ <b>有真实消费点</b>
        /// （SQLiteRenderer 的 <c>RenderStringAgg</c>）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
        /// </para>
        /// </summary>
        public bool SupportsStringAggOrderBy { get; set; }

        /// <summary>
        /// <c>UPDATE … SET col = DEFAULT</c> 是否合法（D141）。
        /// <para>
        /// 真库实测（2026-11-06）：SQL Server / MySQL / PostgreSQL / Oracle <b>都接受裸 <c>DEFAULT</c></b>，
        /// 且列真的回到默认值；<b>SQLite 语法错</b>（<c>near "DEFAULT": syntax error</c>）——
        /// 它的 <c>UPDATE</c> 里根本没有 DEFAULT 这个位置，唯一出路是显式写默认值本身。
        /// </para>
        /// <para>
        /// ★ <b>不能靠 <c>Sql.Raw("DEFAULT")</c> 绕过</b>：<c>Sql.Raw</c> 一律给片段加一层括号，
        /// 产出 <c>SET col = (DEFAULT)</c> —— 实测只有 PostgreSQL 接受，其余四家（含本能力位为 true 的
        /// SS / MySQL / Oracle）全是语法错。所以这一项必须有真 API。
        /// </para>
        /// <para>
        /// 本项<b>有 API</b>（<c>UpdateBuilder.SetDefault</c> / <c>Sql.Default&lt;T&gt;()</c>）+ <b>有真实消费点</b>
        /// （<c>DefaultValueGuard</c> 的构建期否决）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
        /// </para>
        /// <para>
        /// ★ <b>同一个能力位也管 <c>INSERT … VALUES (DEFAULT)</c></b>（D197）：两者根因相同 ——
        /// SQLite 的 DML 语法里没有 DEFAULT 这个位置（<c>SET c = DEFAULT</c> 与 <c>VALUES (DEFAULT)</c>
        /// 都实测 <c>near "DEFAULT": syntax error</c>），其余四家都支持。
        /// </para>
        /// </summary>
        public bool SupportsSetDefault { get; set; }

        /// <summary>
        /// 「插入一行全默认值」的写法类别（D141，见 <see cref="InsertDefaultValuesForm"/>）。
        /// <para>
        /// 真库实测（带自增列的表）：<c>DEFAULT VALUES</c> = SS / PG / SQLite；<c>() VALUES ()</c> = 仅 MySQL；
        /// Oracle 两种都语法错，只能逐列写 <c>VALUES (DEFAULT, …)</c>。
        /// 构建器据本字段决定「要不要把列清单补齐」，渲染器据节点标志写自己的省略列形态。
        /// </para>
        /// <para>
        /// 默认值为 <see cref="InsertDefaultValuesForm.None"/>（<b>fail-closed</b>）：新方言忘配时
        /// 由守卫构建期否决，而不是渲染出一条谁也看不懂的 SQL。
        /// </para>
        /// </summary>
        public InsertDefaultValuesForm InsertDefaultValuesForm { get; set; }

        /// <summary>
        /// 二进制列（<c>byte[]</c>）能否参与 <c>= / &lt;&gt; / 大小比较</c>（D178）。
        /// <para>
        /// <b>真库实测（2026-11-08）</b>：SQL Server <c>varbinary(max)</c>、PostgreSQL <c>bytea</c>、
        /// MySQL <c>longblob</c>、SQLite <c>BLOB</c> 都能直接 <c>=</c> 比较；
        /// <b>Oracle 的 <c>BLOB</c> 不行</b> —— <c>ORA-00932: 数据类型不一致: 应为 -, 但却获得 BLOB</c>
        /// （LOB 不能按值比较，只能 <c>DBMS_LOB.COMPARE(a, b) = 0</c> 或先取哈希列）。
        /// </para>
        /// <para>
        /// 为 false 时，<c>Expressions/BinaryComparisonGuard</c> 在<b>构建期否决</b>
        /// （不静默降级）：报文点明「该方言的二进制列不支持按值比较」并给出两条出路。
        /// 与 <c>IS NULL</c> 无关 —— <c>x.Payload == null</c> 走的是 <c>IS NULL</c>，照常可用。
        /// </para>
        /// <para>默认 <c>false</c>（fail-closed：新方言忘配时构建期否决，而不是发一条必炸的 SQL）。</para>
        /// </summary>
        public bool SupportsBinaryEquality { get; set; }

        /// <summary>
        /// <b>整型相除是否天然向零截断</b>（D186：<c>int / int</c> 的 C# 语义）。
        /// <para>
        /// <b>真库实测（2026-11-09，种子 7/2、-7/2、10/3、7/-2）</b>：
        /// </para>
        /// <list type="bullet">
        /// <item>SQL Server / PostgreSQL / SQLite：<c>3 / -3 / 3 / -3</c>，与 C# 一致（整数除法）；</item>
        /// <item>MySQL / Oracle：<b>精确除法</b> —— 列类型是小数，<c>7/2 = 3.5</c>。<br/>
        /// 后果有两层：投影读回被 <c>Convert.ChangeType</c> 按<b>银行家舍入</b>变成 <c>4</c>；
        /// 谓词 <c>a / b == 3</c> 直接查不到行（真库实测 0 行，另三家 2 行）。
        /// Oracle 上 <c>10/3</c> 甚至会让驱动抛 <c>InvalidCastException</c>（循环小数）。</item>
        /// </list>
        /// <para>
        /// 为 <c>false</c> 时，渲染器对<b>两侧都是整型</b>的除法补一层截断：
        /// Oracle 用 <c>TRUNC(a / b)</c>、MySQL 用 <c>TRUNCATE(a / b, 0)</c>（二者都朝零，实测 ±1.5 → ±1）。
        /// 不能改用 <c>CAST(… AS int)</c>：PostgreSQL / Oracle 的 CAST 是<b>四舍五入</b>（实测 1.5 → 2）。
        /// </para>
        /// <para>默认 <c>true</c>（多数方言原生截断）；MySQL / Oracle 显式置 false。</para>
        /// </summary>
        public bool IntegerDivisionTruncates { get; set; } = true;

        /// <summary>
        /// <b>该方言有没有「空字符串」这个概念</b>（D186）。
        /// <para>
        /// Oracle 把 <c>''</c> 当作 <c>NULL</c>：写入空串读回来是 <c>NULL</c>，而比较
        /// <c>"s" = ''</c> 等价于 <c>= NULL</c>，恒为 UNKNOWN。真库实测（2026-11-09）：
        /// <c>S == ""</c> 返回 0 行、<c>S != ""</c> 也返回 <b>0 行</b>（后者本该命中全部非空行）——
        /// 两种写法都是<b>静默返回空集</b>，调用方看不到任何异常。
        /// </para>
        /// <para>
        /// 为 false 时，<c>Expressions/EmptyStringComparisonGuard</c> 在<b>构建期否决</b>
        /// 与空串字面量的相等/不等比较，并给出 <c>== null</c> / <c>!= null</c> 的等价写法。
        /// 不自动改写成 <c>IS NULL</c>：「没填」与「填了空串」在 Oracle 里本来就无法区分，
        /// 替用户做这个决定等于隐藏数据模型事实。
        /// </para>
        /// <para>默认 <c>true</c>；只有 Oracle 显式置 false。</para>
        /// </summary>
        public bool SupportsEmptyString { get; set; } = true;

        /// <summary>
        /// <b>默认排序（<c>ORDER BY</c> 未写 NULLS FIRST/LAST）里，NULL 是否被当作最小值</b>（D188）。
        /// <para>
        /// <b>真库实测（2026-11-09，行集含 <c>NULL</c>）</b>：<c>ORDER BY s</c> 的 NULL 位置 ——
        /// SQL Server / MySQL / SQLite 在<b>最前</b>（与 C# 的 <c>Comparer&lt;T&gt;.Default</c> 一致：
        /// <c>null</c> 小于任何值）；<b>PostgreSQL / Oracle 在最后</b>（它们把 NULL 当最大值）。
        /// 下降序时二者再反转，于是同一句 <c>OrderBy</c> 在五家给出<b>不同的行序</b>；
        /// 分页（<c>Skip/Take</c>）下会直接表现为<b>漏行 / 重行</b>，且没有任何异常。
        /// </para>
        /// <para>
        /// 为 <c>false</c> 时，翻译期对「可空 CLR 类型」的排序键在用户未显式指定排位时
        /// 补上 <c>NULLS FIRST</c>（升序）/ <c>NULLS LAST</c>（降序），使五家与 C# 一致。
        /// 为 <c>true</c> 的方言<b>不补</b> —— 它们的默认已经正确，SQL 文本<b>逐字不变</b>
        /// （避免无谓的语法噪音，也不动既有金样）。
        /// </para>
        /// <para>默认 <c>true</c>；PostgreSQL / Oracle 显式置 false。</para>
        /// </summary>
        public bool NullsSortAsSmallest { get; set; } = true;

        /// <summary>
        /// <b>本方言的 <c>IN</c> 列表上限，限的是「一个列表里能写几个表达式」还是「整条语句的参数总数」</b>
        /// （D192）。
        /// <para>
        /// <b>为什么必须分开</b>：这两种限制决定「拆成 <c>IN (…) OR IN (…)</c>」有没有用 ——
        /// 前者拆了有效（参数总数不变，但每个列表都回到限内），后者拆了完全无效（参数还是那么多）。
        /// 真库实测（2026-11-09，同一批参数、只是分不分段）：
        /// </para>
        /// <list type="table">
        /// <listheader><term>方言</term><description>单列表 → 拆两列表</description></listheader>
        /// <item><term>Oracle</term><description>1001 个 → <c>ORA-01795</c>；
        /// <b>500+501 通过</b>（参数总数仍 1001）；10×100 也通过 ⇒ <b>per-list</b></description></item>
        /// <item><term>SQL Server</term><description>2099 个 → <c>too many parameters</c>；
        /// 1049+1050（总数仍 2099）→ <b>仍然失败</b> ⇒ 语句总数</description></item>
        /// <item><term>SQLite</term><description>语句变量总数；拆了无效</description></item>
        /// <item><term>MySQL / PostgreSQL</term><description>协议上限约 65535，本库政策值取一半；拆了无效</description></item>
        /// </list>
        /// <para>
        /// 为 <c>true</c> 时，翻译期会把超限的 <c>IN</c> <b>自动拆成多个 <c>IN</c></b>
        /// （<c>OR</c> 连接；<c>NOT IN</c> 用 <c>AND</c>，德摩根）：<b>仍是同一条 SQL、一次往返、
        /// 一个结果集</b>，故 <c>Count</c> / <c>All</c> / 排序 / 分页语义<b>完全不变</b>。
        /// 为 <c>false</c> 时保持「构建期否决 + 三条出路」——那种限制只能靠分批查询 / 子查询 /
        /// 临时表绕，本库不替用户改语义。
        /// </para>
        /// <para>
        /// 默认 <c>false</c>（保守：第三方 provider 不声明就维持原行为，不会凭空改写 SQL）。
        /// 只有 Oracle 显式置 true。
        /// </para>
        /// </summary>
        public bool InListLimitIsPerList { get; set; }

        /// <summary>
        /// <b>ROLLUP（分组元素 <c>GROUP BY ROLLUP(a, b)</c>）—— 只有特定数据库支持（D222）。</b>
        /// <para>
        /// <b>这不是「写法不同」，而是「有没有」</b>：本库<b>不做</b> <c>UNION ALL</c> 模拟，
        /// 没有该语法的方言一律<b>构建期否决</b>（报文给三条出路）。
        /// </para>
        /// <list type="bullet">
        /// <item><term>SQL Server</term><description>✓ <c>GROUP BY ROLLUP(a, b)</c></description></item>
        /// <item><term>PostgreSQL</term><description>✓ 同形</description></item>
        /// <item><term>Oracle</term><description>✓ 同形</description></item>
        /// <item><term>MySQL</term><description>✓ 但是<b>后缀</b>写法：<c>GROUP BY a, b WITH ROLLUP</c>
        /// （8.0 全版本可用；`WITH ROLLUP` 与 `ORDER BY` 共存需 8.0.12+）</description></item>
        /// <item><term>SQLite</term><description>✗ <b>无任何等价语法</b>（<c>no such function: ROLLUP</c>，
        /// 实机 3.41 实测）⇒ 构建期否决</description></item>
        /// </list>
        /// <para>
        /// 将来若为 SQLite 实现 <c>UNION ALL</c> 模拟，再把它置为 <c>true</c> —— 届时必须同时
        /// 解决「嵌套位置 / 投影里的 <c>GROUPING()</c> / 参数按分支翻倍」三件事，不是一行开关。
        /// </para>
        /// </summary>
        public bool SupportsRollup { get; set; }

        /// <summary>
        /// <b>CUBE（<c>GROUP BY CUBE(a, b)</c>）—— 只有特定数据库支持，覆盖面比 ROLLUP 更窄（D222）。</b>
        /// <para>
        /// <b>SQL Server / PostgreSQL / Oracle</b> 支持；<b>MySQL 明确不支持</b>
        /// （实机报 <c>'CUBE' is not supported</c>）；<b>SQLite 不支持</b>。
        /// </para>
        /// <para>
        /// 比 ROLLUP 更严格：即便将来做模拟，<c>CUBE</c> 的分组集是 <b>2^n</b> 个
        /// （4 列 = 16 支、5 列 = 32 支），参数与文本都会成倍膨胀，且轻易撞上语句参数上限。
        /// </para>
        /// </summary>
        public bool SupportsCube { get; set; }

        /// <summary>
        /// <b>GROUPING SETS（<c>GROUP BY GROUPING SETS ((a),(b),())</c>）—— 只有特定数据库支持（D222）。</b>
        /// <para>
        /// <b>SQL Server / PostgreSQL / Oracle</b> 支持；<b>MySQL 明确不支持</b>
        /// （实机报 <c>' GROUPING_SETS' is not supported</c>）；<b>SQLite 不支持</b>。
        /// </para>
        /// <para>
        /// 分组集个数由用户给定，可大可小 —— 也因此<b>不适合</b>用 <c>UNION ALL</c> 兜底：
        /// 分支数不受库控制，无法给出稳定的成本上界。
        /// </para>
        /// </summary>
        public bool SupportsGroupingSets { get; set; }

        /// <summary>
        /// <b>ROLLUP 能否与「非 ROLLUP 的普通分组列」共存于同一个 <c>GROUP BY</c></b>（D222）。
        /// <para>
        /// 这决定 <c>GROUP BY region, ROLLUP(year, month)</c>（部分小计）能否表达 ——
        /// <b>它不是写法差异，而是能不能表达</b>。
        /// </para>
        /// <list type="bullet">
        /// <item><term>SQL Server / PostgreSQL / Oracle</term><description>✓ 原生元素语法，
        /// <c>GROUP BY region, ROLLUP(year, month)</c> 直接可用</description></item>
        /// <item><term>MySQL</term><description>✗ <b>无法表达</b>。<c>WITH ROLLUP</c> 是整条子句的后缀，
        /// 只作用于<b>全部</b>分组列 —— <c>GROUP BY region, year, month WITH ROLLUP</c>
        /// 等价于 <c>GROUP BY ROLLUP(region, year, month)</c>，比用户要的<b>多一行总计</b>。
        /// 真库实测（2026-11-10）：三行数据下多出 <c>(NULL, NULL, 22)</c> 这一行。
        /// ⇒ 构建期否决，不做「偷偷补 <c>HAVING GROUPING(...) = 0</c>」那种改写。</description></item>
        /// </list>
        /// </summary>
        public bool SupportsRollupWithPlainColumns { get; set; }

        // ───────────────────────── DDL 能力（D364 新增 3 项）─────────────────────────

        /// <summary>
        /// 该方言的 DDL 是否是「会隐式提交当前事务」的语句（D364）。
        /// <para>
        /// <b>MySQL / Oracle 为 true</b>；SQL Server / PostgreSQL / SQLite 为 false（DDL 受事务保护）。
        /// 实测（2026-12-04）：MySQL 上每条 DDL 隐式提交，且 DDL 之后的 DML 再 Rollback 也不回滚、
        /// 不报错；Oracle 上 DDL 之前的 DML 被提交、之后的 DML 才回滚 —— 两者都会静默丢掉半截事务。
        /// </para>
        /// <para>
        /// 消费点：<c>DdlCapabilityGuard.EnsureUsable</c> —— 活动事务内调用 DDL 时抛
        /// <c>InvalidOperationException</c>（与 TRUNCATE 的 <see cref="TruncateImplicitCommit"/> 同构）。
        /// </para>
        /// <para>
        /// <b>默认 true（fail-closed）</b>：未声明的新方言按「DDL 会提交事务」处理，
        /// 宁可拒绝也不把用户事务悄悄提交。已实现 DDL 的五家必须显式配置。
        /// </para>
        /// </summary>
        public bool DdlImplicitCommit { get; set; } = true;

        /// <summary>
        /// 能否修改已有列的定义（类型 / 可空 / 默认值）。
        /// <para>
        /// SQL Server / PostgreSQL / MySQL / Oracle 为 true；<b>SQLite 为 false</b> ——
        /// 它没有 <c>ALTER COLUMN</c>，改列只能重建表。消费点：
        /// <c>DdlCapabilityGuard.EnsureAlterColumnSupported</c>，构建期否决（不静默跳过改列）。
        /// </para>
        /// <para>默认 false（fail-closed）：未声明的新方言先拒绝，确认支持后再打开。</para>
        /// </summary>
        public bool SupportsAlterColumn { get; set; }

        /// <summary>
        /// 能否给表 / 列写注释。<b>SQLite 为 false</b>（没有注释语法）；
        /// 其余四家为 true（MySQL 内联 <c>COMMENT</c>，SQL Server 走扩展属性，
        /// PostgreSQL / Oracle 走 <c>COMMENT ON</c>）。
        /// <para>消费点：<c>DdlCapabilityGuard.EnsureCommentsSupported</c>，构建期否决。</para>
        /// <para>默认 false（fail-closed）：未声明的新方言不静默丢注释。</para>
        /// </summary>
        public bool SupportsDdlComments { get; set; }

        /// <summary>
        /// 能否改名（表 / 列）。五方言均为 true，但语法差异极大，故仍单列能力位。
        /// <para>
        /// SQL Server 走 <c>sp_rename</c>（必须显式给 <c>'OBJECT'</c> / <c>'COLUMN'</c>，且列要写成
        /// <c>schema.table.column</c>）；其余四家用 <c>ALTER TABLE … RENAME [COLUMN]</c>（MySQL 表改名是
        /// <c>RENAME TABLE</c>）。SQLite 的 <c>RENAME COLUMN</c> 需要 3.25+（本项目基线 3.41 实测通过）。
        /// </para>
        /// <para>消费点：<c>DdlCapabilityGuard.EnsureRenameSupported</c>，构建期否决。</para>
        /// <para>默认 false（fail-closed）。</para>
        /// </summary>
        public bool SupportsRename { get; set; }

        /// <summary>
        /// 能否<b>单独</b>修改已有列的注释（不重写列定义）。
        /// <para>
        /// SQL Server（扩属性）/ PostgreSQL（<c>COMMENT ON</c>）/ Oracle（<c>COMMENT ON</c>）为 true；
        /// <b>MySQL 为 false</b> —— 它只能走 <c>MODIFY COLUMN</c>，而 <c>MODIFY</c> 强制重写完整列定义，
        /// 只给注释会把类型 / 可空 / 默认值 / 自增静默丢掉。SQLite 连注释都没有
        /// （<see cref="SupportsDdlComments"/> = false，先被那条拦住）。
        /// </para>
        /// <para>
        /// <b>为什么单独一位而不是复用 <see cref="SupportsDdlComments"/></b>：建表时写注释与改已有列注释
        /// 是两件事。MySQL 能做前者、不能做后者；一个 bool 会把这两件事捆死。
        /// </para>
        /// <para>默认 false（fail-closed）。</para>
        /// </summary>
        public bool AltersColumnComment { get; set; }

        /// <summary>
        /// 能否<b>事后</b>增删表级约束（当前消费点是主键；唯一 / 外键 / CHECK 沿用同一位）。
        /// <para>
        /// SQL Server / PostgreSQL / MySQL / Oracle 为 true —— 它们都有
        /// <c>ALTER TABLE … ADD / DROP CONSTRAINT</c>（MySQL 的删主键是 <c>DROP PRIMARY KEY</c>，
        /// 语法不同但同样是一句话）。<b>SQLite 为 false</b>：它<b>没有任何</b> ALTER 增删约束的语句，
        /// 官方指定的做法是「建新表 → 灌数据 → 删旧表 → 改名」四步重建（12 步流程里的核心）。
        /// </para>
        /// <para>
        /// <b>为什么必须单开一位而不是复用 <see cref="SupportsAlterColumn"/></b>：SQL Server 与
        /// MySQL 都能改列，但「能不能 ALTER 加约束」是另一个语法族；反过来，
        /// 将来若有方言只能重建表改列却能加约束，一个 bool 会把两件事捆死。
        /// </para>
        /// <para>
        /// <b>这一位只说「语法存在」，不说「一定成功」</b>：加主键要求列已 NOT NULL、
        /// 表上没有第二个主键、被外键引用的主键不能直接删 —— 那些是数据库的事实，
        /// 本库不预检（预检要读行数与目录，且与执行之间仍有窗口），交给数据库报错。
        /// </para>
        /// <para>消费点：<c>DdlCapabilityGuard.EnsureConstraintsAlterable</c>，构建期否决。</para>
        /// <para>默认 false（fail-closed）：未声明的新方言先拒绝，确认支持后再打开。</para>
        /// </summary>
        public bool AltersConstraints { get; set; }
    }
}
