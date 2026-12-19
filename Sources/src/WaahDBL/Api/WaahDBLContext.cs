using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using WaahDBL.Routing;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Expressions;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// 查询/命令入口门面（D39：**短命、无跟踪**）。
    /// <para>
    /// 一个实例对应一次业务动作，用完即弃；不缓存实体、不跟踪状态、不做身份映射。
    /// 与 FreeSql 的进程级单例 <c>IFreeSql</c> 是这个维度上的根本分歧——
    /// 取 SqlSugar 的 <c>SqlSugarClient</c> 形态，因为它与"无 ChangeTracker"的立场自洽。
    /// </para>
    /// <para>
    /// <b>partial</b>：CTE 声明入口 <c>Ctes&lt;T1..TN&gt;(名…)</c> 的 1..MAX_ARITY 元重载
    /// 由 <c>gen_api.py</c> 生成到 <c>WaahDBLContext.Ctes.g.cs</c>（重载个数 = MAX_ARITY，
    /// 与 <c>IFrom2..N</c> 同源，故必须由同一处生成）。
    /// </para>
    /// <para>
    /// 线程安全：**不保证**。builder 是 per-call 的可变对象，Context 持连接。
    /// </para>
    /// </summary>
    public sealed partial class WaahDBLContext : IDisposable
    {
        private readonly WaahDBLOptions _options;
        private readonly IDialect _dialect;
        private readonly IQueryRenderer _renderer;
        private readonly Ado _ado;
        private readonly Aop _aop;
        private readonly DdlApi _ddl;
        private readonly DdlScriptApi _script;
        private readonly SchemaApi _schema;
        private DbConnection _connection;

        /// <summary>
        /// <b>路由上下文</b>（D288）—— 由 <c>db.SetRoute(scope)</c> 设置，类型由使用方定义。
        /// <para>
        /// 改它 = 在同一个 Context 内切换"当前分库条件"，不需要重建 Context。
        /// </para>
        /// </summary>
        private object _routeScope;

        /// <summary>
        /// 按<b>连接串</b>缓存的连接（D288）：策略 / 读串路径用。
        /// <para>
        /// 主库（单库模式）仍走 <see cref="EnsureConnection"/> 的 <see cref="_connection"/> 槽位 ——
        /// 那条路径已经过大量真库验证，不动它。
        /// </para>
        /// <para>
        /// ★ <b>有上限（P40）</b>：<see cref="WaahDBLOptions.MaxRoutedConnections"/>，按 LRU 淘汰。
        /// 此前无上限：分库场景下 <c>SetRoute</c> 每切一个库就多缓存一条<b>已打开</b>的连接，
        /// 长生命周期 Context 依次跑过几百个租户就会攒下几百条连接（Context 释放前不回收）。
        /// </para>
        /// </summary>
        private readonly Dictionary<string, RoutedConnectionEntry> _routedConnections =
            new Dictionary<string, RoutedConnectionEntry>(StringComparer.Ordinal);

        /// <summary>
        /// <b>持有本 Context 临时表的那条连接</b>（P41）—— 临时表是<b>会话级</b>对象，
        /// 会话就是这条连接。它在建第一张临时表时钉住，之后：
        /// <list type="bullet">
        /// <item>任何碰临时表的语句<b>只走它</b>，不管 <c>SetRoute</c> 切到哪个库；</item>
        /// <item>LRU 淘汰<b>跳过</b>它（否则淘汰一条 = 悄悄丢掉一整批临时表）；</item>
        /// <item>它若真的断了/被替换，见 <see cref="_lostTempTableNames"/>。</item>
        /// </list>
        /// </summary>
        private DbConnection _tempTableSession;

        /// <summary>临时表会话在创建时的目标名（诊断用：<c>LastTargetName</c> 要能指回去）。</summary>
        private string _tempTableSessionTarget;

        /// <summary>
        /// <b>属于「已经丢失的会话」的表名</b>（P41-c）。
        /// <para>
        /// <b>为什么是"按名字记失效"而不是一个 bool</b>：会话丢失后，用户常常<b>再建一批新表</b>
        /// （新会话）。用一个全局 bool 表示"丢了"，就只能二选一 ——
        /// <list type="bullet">
        /// <item>置 true ⇒ 新表也被拦，用户没法恢复；</item>
        /// <item>建表时清 false ⇒ <b>旧表名也跟着解禁</b>，语句落到新会话上：
        /// 轻则「表不存在」，重则<b>静默读写同名业务表</b>（本库最忌讳的一类错）。</item>
        /// </list>
        /// 按名字记就两者都对：旧名一直拦，直到同名表<b>真的</b>重建（成功建表会把它从本集合移除）。
        /// </para>
        /// </summary>
        private readonly HashSet<string> _lostTempTableNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 已登记（含<b>建表中</b>）的临时表映射名（P41）。路由判定用。
        /// <para>
        /// 与 <see cref="_tempTables"/>（清理兜底名单）分离：建表 DDL 的文本里已经有新表名，
        /// 但对象要建完才存在 —— 名字必须<b>先</b>登记，否则那条 <c>CREATE</c> 会被派到
        /// 「当前 route 的写主」而不是已有临时表的那条会话，于是同一个 Context 里出现两个会话。
        /// </para>
        /// </summary>
        private readonly HashSet<string> _tempTableNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>路由连接的 <b>LRU 顺序</b>：头部 = 最近用过，尾部 = 最早（淘汰从尾部取）。</summary>
        private readonly LinkedList<string> _routedLru = new LinkedList<string>();

        /// <summary>一条缓存的路由连接 + 它在 LRU 链表里的节点（删表项时要同时摘链）。</summary>
        private sealed class RoutedConnectionEntry
        {
            internal DbConnection Connection;

            internal LinkedListNode<string> Node;
        }

        /// <summary>
        /// <b>待消费的多表路由覆盖</b>（D288）—— 只服务 <c>db.UseMaster().From&lt;T1, T2&gt;(…)</c>。
        /// <para>
        /// 为什么还要"待消费"：多表 <c>From</c> 的覆盖必须在<b>建 builder 时</b>交给它，
        /// 而 <c>From</c> 的 8 个重载都在 Context 上（<c>WaahDBLRoute</c> 只是转发）。
        /// 这条路径<b>不能</b>改成"门面自带"：覆盖要落到 builder 上，而 builder 是 Context 造的。
        /// </para>
        /// <para>
        /// ★ <b>读写即清空，且只在 <c>From</c> 内部读</b>（见 <c>WaahDBLRoute</c> 的 try/finally）——
        /// 与 <c>Ado</c> 的那条覆盖不同：Ado 的覆盖已改为<b>挂在门面实例上</b>（P42），
        /// 因为"取了门面却没发命令"的窗口在链式调用里根本关不上。
        /// </para>
        /// </summary>
        internal RouteOverride PendingMultiRouteOverride { get; set; }

        /// <summary>最近一次路由选中的目标名（诊断用）。</summary>
        private string _currentTargetName;
        private DbTransaction _transaction;
        private TransactionState _txState;
        private WaahDBLTransaction _activeTransaction;
        private bool _disposed;

        /// <summary>
        /// 本 Context 创建过、尚未确认删除的临时表（「保证删除」的兜底名单）。
        /// <para>
        /// 登记发生在 <c>Create()</c>，注销发生在 DROP 成功那一刻。
        /// Context 释放时把剩下的逐个尽力清掉 —— 覆盖「用户忘了 using」「事务里推迟」
        /// 「Drop 本身失败」这三类残局。
        /// </para>
        /// </summary>
        /// <summary>
        /// 已登记的临时表（D287）。
        /// <para>
        /// <b>为什么是线程安全集合</b>：`Register` 与 `Unregister` 可能并发（例如 `Task.WhenAll`
        /// 里多个异步分支各自建表）。普通 `List` 在并发下会损坏内部数组，抛出一个
        /// <b>与调用方代码毫无关系</b>的 `NullReferenceException`。
        /// </para>
        /// <para>
        /// <b>但这不等于"支持并发"</b>：`WaahDBLContext` 按 `DbContext` 语义设计为<b>单线程使用</b> ——
        /// 事务、连接、渲染器状态都绑在实例上。这个集合只保证<b>登记册本身不被破坏</b>，
        /// 其余状态并发照样出错。所以这里是"<b>防损坏</b>"而不是"<b>串行化</b>"：
        /// 没有加锁、没有让并发查询变得可用，只是让失败点<b>可解释</b>。
        /// </para>
        /// <para>
        /// 用 `ConcurrentDictionary` 而非 `ConcurrentBag` 的原因：需要去重（`TryAdd` 原子）
        /// 与按引用移除（`TryRemove`）。清理顺序不再保证"后建先删"，但当前不支持表间依赖，
        /// 顺序无关。
        /// </para>
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<ITempTableCleanup, byte> _tempTables =
            new System.Collections.Concurrent.ConcurrentDictionary<ITempTableCleanup, byte>();

        /// <summary>
        /// 构造上下文。
        /// </summary>
        /// <param name="options">配置（方言与连接信息）。</param>
        public WaahDBLContext(WaahDBLOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException("options");
            }

            _options = options;
            _dialect = options.ResolveDialect();
            _renderer = ResolveRenderer();
            _ado = new Ado(this);
            _aop = new Aop();
            _ddl = new DdlApi(this);
            _script = new DdlScriptApi(this);
            _schema = new SchemaApi(this);
        }

        /// <summary>
        /// <b>原生数据库访问门面</b>（主计划 §5.6）：<c>db.Ado.SqlQuery&lt;T&gt;(…)</c>。
        /// <para>
        /// 原生 SQL 查询、非查询、标量、存储过程，以及 Microsoft SqlHelper 风格的方法族
        /// （<c>ExecuteNonQuery</c> / <c>ExecuteReader</c> / <c>ExecuteDataTable</c> /
        /// <c>ExecuteDataset</c> / <c>ExecuteXmlReader</c> / <c>FillDataset</c> /
        /// <c>UpdateDataset</c> / <c>CreateCommand</c>）全在这一个对象上。
        /// </para>
        /// <para>
        /// <b>为什么不是 Context 上的散装方法</b>：它们和 <c>From</c> / <c>InsertInto</c> /
        /// <c>Update</c> / <c>Delete</c> 不是同类 —— 后者是"表达式树能表达的 80%"，
        /// 前者是"逃逸到裸 SQL 的出口"。混在一个类型上，IntelliSense 列出来的方法里
        /// 一半是没有参数校验、没有方言保护的逃生舱，容易误用。
        /// 拆成一个对象后，<c>db.Ado.</c> 一敲出来就是"我现在要写裸 SQL 了"的明确切换。
        /// </para>
        /// <para>
        /// 本对象只持有 Context 引用，<b>共用同一连接与事务</b>；Context 释放后再调用会抛
        /// <see cref="InvalidOperationException"/>（不会静默跑到一条已关闭的连接上）。
        /// </para>
        /// </summary>
        public Ado Ado
        {
            get { return _ado; }
        }

        /// <summary>
        /// <b>执行期 AOP 门面</b>：<c>db.Aop.Executing</c> / <c>db.Aop.Executed</c>。
        /// <para>
        /// 挂上处理器后，<b>每一条经 <c>DbCommand</c> 发出的语句</b>都会在前后各回调一次：
        /// 执行前能看到类别 / SQL / 参数并<b>改写 SQL</b>，执行后能拿到耗时 / 影响行数 / 读取行数 / 异常。
        /// </para>
        /// <para>
        /// 覆盖：查询链（单表/多表/投影/集合运算）、Insert / Update / Delete / Upsert / Truncate /
        /// OUTPUT、<c>db.Ado.*</c>（含存储过程）、临时表 DDL、L3 批量路径里的 SQL。
        /// <b>不覆盖</b>驱动原生批量通道（<c>SqlBulkCopy</c> / <c>LOAD DATA</c> / <c>INSERT ALL</c>）——
        /// 它们没有 <c>DbCommand</c>。
        /// </para>
        /// <para>
        /// <b>没有订阅者时零开销</b>：不建包装对象、不取时间戳、不拍参数快照。
        /// </para>
        /// </summary>
        public Aop Aop
        {
            get { return _aop; }
        }

        /// <summary>
        /// <b>DDL 门面</b>（D364）：<c>db.Ddl.CreateTable&lt;T&gt;()</c> / <c>DropTable</c> /
        /// <c>AddColumn</c> / <c>DropColumn</c> / <c>AlterColumn</c> / <c>CreateIndex</c> / <c>DropIndex</c>。
        /// <para>
        /// 建表可来自实体（<c>CreateTable&lt;T&gt;()</c>，从 <c>[Table]</c> / <c>[Column]</c> 生成）
        /// 或手写 <see cref="WaahDBL.Ddl.DdlTable"/> 定义（默认值 / 注释 / 索引 / 外键）。
        /// </para>
        /// <para>
        /// <b>事务门禁</b>：MySQL / Oracle 的 DDL 会隐式提交事务 ⇒ 事务内调用抛
        /// <c>InvalidOperationException</c>；SQL Server / PostgreSQL / SQLite 正常参与事务，
        /// 随 <c>Rollback</c> 一起回滚。SQLite 还额外拒绝「改列 / 注释」（构建期抛）。
        /// </para>
        /// <para>本对象只持有 Context 引用，<b>共用同一连接与事务</b>；Context 释放后再调用会抛。</para>
        /// </summary>
        public DdlApi Ddl
        {
            get { return _ddl; }
        }

        /// <summary>
        /// <b>DDL 脚本门面</b>（D370）—— 对外入口是 <c>db.Ddl.Script</c>，不是 <c>db.Script</c>。
        /// <para>
        /// 只生成 SQL 文本、绝不执行；与 <see cref="Ddl"/> 共用同一份校验与渲染
        /// （<c>DdlStatementBuilder</c>），所以构建期否决完全一致。
        /// </para>
        /// <para>生成路径不做事务检查：生成文本不碰数据库。</para>
        /// </summary>
        internal DdlScriptApi Script
        {
            get { return _script; }
        }

        /// <summary>
        /// <b>结构检查门面</b>（D366）：<c>db.Schema.TableExists(…)</c> /
        /// <c>GetColumns(…)</c> / <c>GetIndexes(…)</c> / <c>CompareEntity&lt;T&gt;()</c>。
        /// <para>
        /// <b>只读</b>：不发任何 DDL；建删表、加删列、建删索引仍然走 <see cref="Ddl"/>。
        /// 结构比对只报告差异，不修改数据库。
        /// </para>
        /// <para>
        /// 第一期只覆盖普通表的列 / 主键 / 自增 / 表注释 / 手工索引；视图不参与存在性与索引读取。
        /// </para>
        /// <para>本对象只持有 Context 引用，<b>共用同一连接与事务</b>；Context 释放后再调用会抛。</para>
        /// </summary>
        public SchemaApi Schema
        {
            get { return _schema; }
        }

        /// <summary>当前方言。</summary>
        public IDialect Dialect
        {
            get { return _dialect; }
        }

        /// <summary>
        /// 当前语句渲染器（内部使用）。
        /// <para>
        /// SQL 语句怎么生成<b>完全由 provider 决定</b>：方言类型必须实现
        /// <see cref="IQueryRendererProvider"/> 交出自己的渲染器，Core 只负责在需要时调用它。
        /// 拿不到就直接抛（见 <see cref="ResolveRenderer"/>）—— 不做任何"通用兜底拼装"，
        /// 否则 <c>WaahDBL.dll</c> 又会背上它不该有的 SQL 知识。
        /// </para>
        /// <para>
        /// 之所以在这里解析一次并缓存在 Context 上：渲染器持有缓冲与参数表，
        /// 一次 Context 生命周期内复用同一个实例即可，也避免每个 builder 都去问一次方言。
        /// </para>
        /// </summary>
        internal IQueryRenderer Renderer
        {
            get { return _renderer; }
        }

        private IQueryRenderer ResolveRenderer()
        {
            IQueryRendererProvider provider = _dialect as IQueryRendererProvider;
            if (provider == null)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 “" + _dialect.Name + "” 没有提供语句渲染器："
                    + "SQL 生成归 provider，方言类型必须实现 IQueryRendererProvider。",
                    "SQL 渲染",
                    _dialect.Name,
                    null);
            }

            IQueryRenderer renderer = provider.CreateRenderer();

            // 把配置注入渲染器：个别能力位为假时「抛还是降级」取决于用户开关，
            // 而该判定发生在渲染期（见 IQueryRenderer.Options）。方言工厂本身不带选项，
            // 故在这里补一次赋值；未注入时渲染器按「全默认 = 从严」处理。
            renderer.Options = _options;

            return renderer;
        }

        /// <summary>当前配置。</summary>
        public WaahDBLOptions Options
        {
            get { return _options; }
        }

        /// <summary>
        /// <b>设置路由上下文</b>（D288）—— 强类型，无字符串键。
        /// <para>
        /// 类型必须与策略（<c>RoutingPolicyBase&lt;TRoute&gt;</c>）一致，
        /// 否则执行时抛"路由上下文类型不匹配"（<b>不会静默落到默认库</b>）。
        /// </para>
        /// <code>
        /// db.SetRoute(new FactoryScope { Factory = "B" });   // 一行切换
        /// db.From&lt;WorkOrder&gt;("w").ToList();               // → B 集群
        /// </code>
        /// <para>
        /// 没配 <see cref="WaahDBLOptions.RoutingPolicy"/> 时它只是一个"闲置槽位"，不影响任何行为。
        /// </para>
        /// </summary>
        /// <typeparam name="TRoute">路由上下文类型（由使用方定义，任意类）。</typeparam>
        /// <param name="route">上下文实例；null = 清空。</param>
        public void SetRoute<TRoute>(TRoute route) where TRoute : class
        {
            // 已释放的 Context 上设路由没有意义：后续查询一定抛，
            // 报错点落在 From 上、离成因很远。这里立刻抛更准。
            ThrowIfDisposed();

            _routeScope = route;
        }

        /// <summary>取当前路由上下文（类型不符返回 null）。</summary>
        /// <typeparam name="TRoute">路由上下文类型。</typeparam>
        public TRoute GetRoute<TRoute>() where TRoute : class
        {
            return _routeScope as TRoute;
        }

        /// <summary>当前路由上下文（未设置时为 null）。</summary>
        public object CurrentRoute
        {
            get { return _routeScope; }
        }

        /// <summary>
        /// 最近一次路由选中的目标名（如 <c>"工厂A·写"</c> / <c>"A·A从2"</c>）。
        /// <para>诊断用：出问题时能确认"这条语句实际走了哪条连接"。未路由时为 null。</para>
        /// </summary>
        public string LastTargetName
        {
            get { return _currentTargetName; }
        }

        /// <summary>
        /// 当前美化配置。
        /// <para>
        /// 内部渲染路径用：<c>ToRendered()</c> 恒定单行故忽略本值，只有 <c>ToRenderedPretty()</c> 与
        /// "开美化后执行"才读它。
        /// </para>
        /// <para>
        /// <b>默认就美化</b>：当 <see cref="WaahDBLOptions.Format"/> 未配置（null）或未开
        /// <see cref="SqlFormatOptions.Enabled"/> 时，返回一份「开启 + 默认参数」的美化配置，
        /// 使 <c>ToRenderedPretty()</c> 名副其实——不额外配置也会换行/缩进/对齐。
        /// 只有显式给了 <c>Format</c>（哪怕只调个别属性）才照单全收。
        /// </para>
        /// </summary>
        internal SqlFormatOptions FormatOptions
        {
            get
            {
                SqlFormatOptions format = _options.Format;
                if (format == null || !format.Enabled)
                {
                    SqlFormatOptions defaults = new SqlFormatOptions();
                    defaults.Enabled = true;
                    return defaults;
                }

                return format;
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  表位（TableSlot）与 CTE（V29：CTE = 表位的一种）
        // ══════════════════════════════════════════════════════════════

        /// <summary>
        /// 物理表位：<c>db["j"]</c>。
        /// <para>
        /// <b>表位不含类型</b> —— 类型由 <c>From&lt;T&gt;(db["j"])</c> 的<b>位置泛型</b>给
        /// （与 SQL 一致：<c>FROM tb AS j</c> 里没有类型）。这也是 <c>db.Slot&lt;T&gt;("j")</c>
        /// 被删掉的原因（V29 三轮 A）。
        /// </para>
        /// </summary>
        /// <param name="alias">表别名。</param>
        public TableSlot this[string alias]
        {
            get { return TableSlot.Physical(alias); }
        }

        /// <summary>
        /// 造一个「物理表名覆盖」的表位（分表用，V78）。
        /// <para>
        /// 让同一个实体类型 <c>T</c> 映射到另一张结构相同的物理表（如按月分表
        /// <c>order_202601</c> / <c>order_202602</c>），而不用为每张分表写一个实体类：
        /// <c>db.From&lt;Order&gt;(db.Table("order_202601", "o"))</c>。
        /// <b>schema 沿用</b> <c>[Table]</c> 特性里的默认 schema，列结构照旧 ——
        /// 只换表名，不换映射。
        /// </para>
        /// </summary>
        /// <param name="physicalName">物理表名（非空）。</param>
        /// <param name="alias">表别名；可为 null（= 不加限定）。</param>
        /// <returns>带物理表名覆盖的表位。</returns>
        public TableSlot Table(string physicalName, string alias = null)
        {
            ThrowIfDisposed();

            // 构建期校验：表名/别名必须是单个标识符。
            // 不校验的话 `db.Table("dbo.orders")` 会被整体加引号渲染成 "dbo.orders"（一个名字里
            // 含点号的表），数据库要到运行期才报「对象不存在」—— 明明构建期就能判定是笔误。
            IdentifierGuard.EnsurePhysicalTableName(physicalName, "physicalName", "db.Table");
            IdentifierGuard.EnsureAlias(alias, "alias", "db.Table");

            return TableSlot.Physical(alias, physicalName);
        }

        /// <summary>
        /// <b>声明一张临时表</b>（结构由 <typeparamref name="T"/> 定义）。
        /// <para>
        /// 用法：<c>using (TempTable&lt;HotOrder&gt; hot = db.TempTable&lt;HotOrder&gt;("hot").Create()) { … }</c>。
        /// 建表即刻发生，<c>Dispose</c> 即刻清理；期间该对象可当表位传给
        /// <c>From</c> / <c>InsertInto</c> / <c>Update</c> / <c>Delete</c>。
        /// </para>
        /// <para>
        /// <b>与 <see cref="Table(string, string)"/> 的区别</b>：那个只是「换表名的表位」（表由你建、活多久你管）；
        /// 本方法<b>代管生命周期</b>，并按方言映射名字（SQL Server 加 <c>#</c>、MySQL 加库名、Oracle 用 GTT）。
        /// </para>
        /// </summary>
        /// <typeparam name="T">临时表的行类型（列名/类型/主键/自增都来自它的元数据）。</typeparam>
        /// <param name="logicalName">逻辑名（裸名，会按方言映射成真实名）。</param>
        /// <returns>构建器：先链式声明索引，再 <c>Create()</c>。</returns>
        public TempTableBuilder<T> TempTable<T>(string logicalName) where T : class
        {
            ThrowIfDisposed();

            IdentifierGuard.EnsureLogicalName(logicalName, "logicalName", "db.TempTable<T>");

            return new TempTableBuilder<T>(this, logicalName);
        }

        /// <summary>
        /// <b>声明一张临时表</b>，名字<b>自动生成</b>（不与任何东西撞名，<b>多线程下也保证不重名</b>）。
        /// <para>
        /// 用法：<c>using (var hot = db.TempTable&lt;HotOrder&gt;().Create()) { … }</c>。
        /// 结构、生命周期、别名用法与带名重载完全一致，只是不必想名字。
        /// </para>
        /// <para>
        /// <b>名字怎么来</b>：进程内自增序号（36 进制），形如 <c>tmp_1</c> / <c>tmp_1f</c>。
        /// 这里刻意不用随机数 —— 随机是概率保证（生日碰撞），而多线程并发建表一旦撞名，
        /// 两个线程会操作同一张表，然后其中一个 <c>Drop</c> 掉它，另一个凭空失败。
        /// 原子自增是<b>确定性</b>的唯一，代价只是名字可预测（临时表名不需要保密）。
        /// 名字短也是刻意的：Oracle 的映射是 <c>TMP_ + 名 + _ + 8 位随机</c>，越长越容易顶到 30 字节旧限制。
        /// </para>
        /// <para>
        /// <b>什么时候该用带名的重载</b>：需要在日志/SQL 里一眼认出这张表时。
        /// 想事后取名字请用 <c>hot.LogicalName</c> / <c>hot.MappedName</c>。
        /// </para>
        /// </summary>
        /// <typeparam name="T">临时表的行类型（列名/类型/主键/唯一键/自增都从这里来）。</typeparam>
        /// <returns>构建器：先链式声明索引，再 <c>Create()</c> 或 <c>CreateFrom(…)</c>。</returns>
        public TempTableBuilder<T> TempTable<T>() where T : class
        {
            ThrowIfDisposed();

            return new TempTableBuilder<T>(this, TempTableTracker.NextAutoName());
        }

        // ★ db.Slot(名, 别名) 已在 V32 退役 —— 见「CTE 入口收敛」处的说明。

        /// <summary>
        /// <b>清理上次崩溃留下的临时表残骸</b>，返回真正清掉的数量。
        /// <para>
        /// <b>只有 Oracle 需要它</b>：GTT 是 schema 里的<b>持久对象</b>，会话结束只清数据、不删表 ——
        /// 进程被杀、连接被强杀之后，"TMP_xxx" 会永久留在库里，日积月累。
        /// 其余四家的临时表是<b>会话级</b>的（SQL Server 的 <c>#t</c>、MySQL / PG / SQLite 的临时表），
        /// 连接一断数据库自己就清了，<b>不存在残留</b> —— 那些方言上本方法直接返回 0。
        /// </para>
        /// <para>
        /// <b>安全边界（三条，缺一不可）</b>：
        /// <list type="number">
        /// <item><b>只认本框架的命名形态</b>（<c>TMP_&lt;名&gt;_&lt;8 位十六进制&gt;</c>）：
        /// 用户自己的 <c>TMP_AUDIT</c> 不会被扫进来；</item>
        /// <item><b>只碰「老于阈值」的表</b>：刚建出来的表永远不会被清（这是判断"残留"的唯一依据，
        /// 库里不记"谁建的、还活着吗"）；</item>
        /// <item><b>正在被使用的表删不掉也不强删</b>：Oracle 对「另一会话正在使用」的 GTT 执行
        /// <c>DROP</c> 会报 <c>ORA-14452</c>（实测），本方法捕获它并<b>跳过</b> —— 绝不为了"清干净"
        /// 先去 <c>TRUNCATE</c>（实测那条路<b>会成功</b>，代价是把活会话的数据清空）。
        /// 另外本进程里<b>还活着</b>的临时表（哪怕是空表、不会被 ORA-14452 挡住）也会被名单跳过。</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>怎么选阈值</b>：阈值 = "你愿意容忍多旧的活表被误判"。生产上临时表寿命通常是秒级到小时级，
        /// 传 <c>TimeSpan.FromHours(1)</c> 甚至 <c>FromDays(1)</c> 都很安全；
        /// <c>TimeSpan.Zero</c> 只适合"确认没有别的会话在跑"的运维时刻（测试里也用它）。
        /// </para>
        /// </summary>
        /// <param name="olderThan">只清"创建时间早于 现在 − 该时长"的表；不能为负。</param>
        /// <returns>真正被删掉的数量（被跳过的不计）。</returns>
        /// <exception cref="InvalidOperationException">当前有活动事务（DDL 会隐式提交 / 被回滚）。</exception>
        public int DropOrphanTempTables(TimeSpan olderThan)
        {
            ThrowIfDisposed();

            if (olderThan < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(
                    "olderThan",
                    "阈值不能为负数 —— 那会把「刚建出来、正在用」的临时表也当成残留。");
            }

            // ★ 事务内绝不做：Oracle 的 DROP 是 DDL，会隐式提交用户事务（未提交的业务数据静默落库）；
            //   其余方言上 DDL 会随事务回滚，清理等于没做。
            if (GetOpenTransaction() != null)
            {
                throw new InvalidOperationException(
                    "不能在有活动事务时清理临时表残骸。"
                    + (_dialect is ITempTableDialect && ((ITempTableDialect)_dialect).TempTableDdlImplicitCommit
                        ? "方言 " + _dialect.Name + " 的 DROP 是 DDL，会隐式提交当前事务。"
                        : "其余方言的 DROP 会随事务回滚，清理等于没做。")
                    + "请先提交或回滚事务。");
            }

            ITempTableOrphanCleanupDialect cleanup = _dialect as ITempTableOrphanCleanupDialect;
            if (cleanup == null)
            {
                // 会话级临时表：连接一断就没了，没有"残留"可言。返回 0 而不是抛
                // —— 抛会逼用户在代码里按方言分支，而"没事可做"本身是正确结果。
                return 0;
            }

            string listSql = cleanup.RenderListOrphanTempTables(olderThan);
            List<string> candidates = QueryTempTableNames(listSql);
            if (candidates.Count == 0)
            {
                return 0;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                string name = candidates[i];

                // 本进程里活着的表（含本 Context 的）一律跳过：空表挡不住 ORA-14452，只能靠名单。
                if (TempTableTracker.IsAlive(name))
                {
                    continue;
                }

                try
                {
                    // ★ <b>必须放到「失效临时表名」拦截之外</b>（P42）：这里清理的是
                    //   <b>库里</b>的残留表，与「本 Context 哪个会话还活着」毫无关系 ——
                    //   而残留名单里<b>可能正好就是刚失效那张表的名字</b>（名字已搬进失效名单，
                    //   物理对象还留在数据字典里，正是要清的那种）。所以传 allowLostTempNames。
                    //   不传的话：CreateCommand → EnsureNoLostTempTableReference 抛
                    //   InvalidOperationException（<b>不是 DbException</b>）⇒ 下面那个 catch 接不住，
                    //   整批清理直接中断，连后面那些真正无关的残留也一起清不掉。
                    using (DbCommand drop = CreateCommand(
                        cleanup.RenderDropOrphanTempTable(name), null,
                        CommandType.Text, SqlStatementKind.Ddl, true))
                    {
                        drop.ExecuteNonQuery();
                    }
                }
                catch (Exception)
                {
                    // ORA-14452 = 另一个会话正在使用它 ⇒ 跳过，下次再来。
                    // 其余驱动错误（权限、锁）同样跳过：清理是善后，不能因为某一张表失败就中断整批。
                    // ★ 接 Exception 而不是 DbException：本方法自己也会在**发到驱动之前**抛
                    //   （失效临时表名守卫、AOP 校验），那些都不是 DbException。上一版只接
                    //   DbException，于是"一张表失败"变成"整批不做"—— 与这句注释的承诺相反。
                }
            }

            // 「删掉了多少」以两次清点的差为准：被 ORA-14452 挡住的那张仍在，自然不计入。
            int remaining = QueryTempTableNames(listSql).Count;
            return candidates.Count - remaining;
        }

        /// <summary>跑一条"单列 = 表名"的查询（残留清理专用）。</summary>
        private List<string> QueryTempTableNames(string sql)
        {
            return Ado.SqlQuery<string>(sql, null,
                delegate(DbDataReader reader) { return Convert.ToString(reader.GetValue(0)); });
        }
        //   自引用改用 ctes[本名, 别名]（带定义区）。

        /// <summary>
        /// 打开查询链。
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="alias">表别名。null = 不生成 AS 子句，列引用也不加表限定（推荐）</param>
        /// <returns>查询链。</returns>
        public IFrom<T> From<T>(string alias = null) where T : class
        {
            ThrowIfDisposed();
            return new QueryBuilder<T>(this, alias);
        }

        /// <summary>
        /// 打开 2 表查询链（别名必须逐个声明，主计划 §4.2）。
        /// <para>
        /// ⚠️ <b>这一版只收别名 —— 两个表位都会被当成物理表</b>（靠 <c>[Table]</c> 回查）。
        /// 要混用 CTE / 临时表 / 物理表，请用<b>表位形态</b>的重载
        /// <see cref="From{T1, T2}(TableSlot, TableSlot)"/>：
        /// <c>db.From&lt;BomCteRow, BomTable&gt;(ctes["roots", "c"], TableSlot.Physical("b"))</c>。
        /// </para>
        /// <para>
        /// 把 CTE 的行类型（无 <c>[Table]</c>）喂给本重载会抛「没有 [Table] 特性」——
        /// <b>那是在说"这条入口不收 CTE"，不是"CTE 不能 JOIN"</b>（D277 的教训）。
        /// </para>
        /// </summary>
        public IFrom<T1, T2> From<T1, T2>(string a1, string a2)
            where T1 : class where T2 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder2<T1, T2>(this, TableSlot.PhysicalArray(a1, a2));
        }

        /// <summary>打开 3 表查询链。</summary>
        public IFrom<T1, T2, T3> From<T1, T2, T3>(string a1, string a2, string a3)
            where T1 : class where T2 : class where T3 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder3<T1, T2, T3>(this, TableSlot.PhysicalArray(a1, a2, a3));
        }

        /// <summary>打开 4 表查询链。</summary>
        public IFrom<T1, T2, T3, T4> From<T1, T2, T3, T4>(string a1, string a2, string a3, string a4)
            where T1 : class where T2 : class where T3 : class where T4 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder4<T1, T2, T3, T4>(this, TableSlot.PhysicalArray(a1, a2, a3, a4));
        }

        /// <summary>打开 5 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5> From<T1, T2, T3, T4, T5>(string a1, string a2, string a3, string a4, string a5)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder5<T1, T2, T3, T4, T5>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5));
        }

        /// <summary>打开 6 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6> From<T1, T2, T3, T4, T5, T6>(string a1, string a2, string a3, string a4, string a5, string a6)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder6<T1, T2, T3, T4, T5, T6>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6));
        }

        /// <summary>打开 7 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7> From<T1, T2, T3, T4, T5, T6, T7>(string a1, string a2, string a3, string a4, string a5, string a6, string a7)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder7<T1, T2, T3, T4, T5, T6, T7>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6, a7));
        }

        /// <summary>打开 8 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8> From<T1, T2, T3, T4, T5, T6, T7, T8>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder8<T1, T2, T3, T4, T5, T6, T7, T8>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6, a7, a8));
        }

        /// <summary>打开 9 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9> From<T1, T2, T3, T4, T5, T6, T7, T8, T9>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder9<T1, T2, T3, T4, T5, T6, T7, T8, T9>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6, a7, a8, a9));
        }

        /// <summary>打开 10 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder10<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10));
        }

        /// <summary>打开 11 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10, string a11)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder11<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11));
        }

        /// <summary>打开 12 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10, string a11, string a12)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder12<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12));
        }

        /// <summary>打开 13 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10, string a11, string a12, string a13)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder13<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13));
        }

        /// <summary>打开 14 表查询链。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10, string a11, string a12, string a13, string a14)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class where T14 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder14<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(this, TableSlot.PhysicalArray(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14));
        }

        // ── 表位形态的 From（V29）────────────────────────────────────────
        //  字符串形态原样保留（既有 253 处调用 + 对外 API 兼容）；表位形态是**新增** ——
        //  只有它才能表达「这一位是个 CTE」。两形态并存，见 V29 §10.4。

        /// <summary>打开查询链（表位形态：<c>db["j"]</c> / <c>db.Slot("名","m")</c> / <c>ctes["名","m"]</c>）。</summary>
        public IFrom<T> From<T>(TableSlot slot) where T : class
        {
            ThrowIfDisposed();

            // ★ 表位为 null 必须构建期拦下（D288）：否则渲染出 "FROM " 这种残缺 SQL，
            //   或者到驱动层才炸 —— 报错点离成因太远。
            if (slot == null)
            {
                throw new ArgumentNullException(
                    "slot",
                    "表位不能为 null。物理表请用 From<T>(\"别名\")，临时表请用 db.TempTable<T>() 拿到的 Slot。");
            }

            return new QueryBuilder<T>(this, slot);
        }

        /// <summary>打开 2 表查询链（表位形态）。</summary>
        public IFrom<T1, T2> From<T1, T2>(TableSlot s1, TableSlot s2)
            where T1 : class where T2 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder2<T1, T2>(this, new[] { s1, s2 });
        }

        /// <summary>打开 3 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3> From<T1, T2, T3>(TableSlot s1, TableSlot s2, TableSlot s3)
            where T1 : class where T2 : class where T3 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder3<T1, T2, T3>(this, new[] { s1, s2, s3 });
        }

        /// <summary>打开 4 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4> From<T1, T2, T3, T4>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4)
            where T1 : class where T2 : class where T3 : class where T4 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder4<T1, T2, T3, T4>(this, new[] { s1, s2, s3, s4 });
        }

        /// <summary>打开 5 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5> From<T1, T2, T3, T4, T5>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder5<T1, T2, T3, T4, T5>(this, new[] { s1, s2, s3, s4, s5 });
        }

        /// <summary>打开 6 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6> From<T1, T2, T3, T4, T5, T6>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder6<T1, T2, T3, T4, T5, T6>(this, new[] { s1, s2, s3, s4, s5, s6 });
        }

        /// <summary>打开 7 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7> From<T1, T2, T3, T4, T5, T6, T7>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6, TableSlot s7)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder7<T1, T2, T3, T4, T5, T6, T7>(this, new[] { s1, s2, s3, s4, s5, s6, s7 });
        }

        /// <summary>打开 8 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8> From<T1, T2, T3, T4, T5, T6, T7, T8>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6, TableSlot s7, TableSlot s8)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder8<T1, T2, T3, T4, T5, T6, T7, T8>(this, new[] { s1, s2, s3, s4, s5, s6, s7, s8 });
        }

        /// <summary>打开 9 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9> From<T1, T2, T3, T4, T5, T6, T7, T8, T9>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6, TableSlot s7, TableSlot s8, TableSlot s9)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder9<T1, T2, T3, T4, T5, T6, T7, T8, T9>(this, new[] { s1, s2, s3, s4, s5, s6, s7, s8, s9 });
        }

        /// <summary>打开 10 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6, TableSlot s7, TableSlot s8, TableSlot s9, TableSlot s10)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder10<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(this, new[] { s1, s2, s3, s4, s5, s6, s7, s8, s9, s10 });
        }

        /// <summary>打开 11 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6, TableSlot s7, TableSlot s8, TableSlot s9, TableSlot s10, TableSlot s11)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder11<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(this, new[] { s1, s2, s3, s4, s5, s6, s7, s8, s9, s10, s11 });
        }

        /// <summary>打开 12 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6, TableSlot s7, TableSlot s8, TableSlot s9, TableSlot s10, TableSlot s11, TableSlot s12)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder12<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(this, new[] { s1, s2, s3, s4, s5, s6, s7, s8, s9, s10, s11, s12 });
        }

        /// <summary>打开 13 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6, TableSlot s7, TableSlot s8, TableSlot s9, TableSlot s10, TableSlot s11, TableSlot s12, TableSlot s13)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder13<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(this, new[] { s1, s2, s3, s4, s5, s6, s7, s8, s9, s10, s11, s12, s13 });
        }

        /// <summary>打开 14 表查询链（表位形态）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(TableSlot s1, TableSlot s2, TableSlot s3, TableSlot s4, TableSlot s5, TableSlot s6, TableSlot s7, TableSlot s8, TableSlot s9, TableSlot s10, TableSlot s11, TableSlot s12, TableSlot s13, TableSlot s14)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class where T14 : class
        {
            ThrowIfDisposed();
            return new MultiTableBuilder14<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(this, new[] { s1, s2, s3, s4, s5, s6, s7, s8, s9, s10, s11, s12, s13, s14 });
        }

        /// <summary>打开 INSERT 构建链（主计划 §5.1）。</summary>
        public InsertBuilder<T> InsertInto<T>() where T : class
        {
            ThrowIfDisposed();
            return new InsertBuilder<T>(this);
        }

        /// <summary>
        /// 打开 INSERT 构建链（表位目标，V78 分表）：
        /// <c>db.InsertInto&lt;Order&gt;(db.Table("order_202601")).Columns(...).Values(...).Execute()</c>。
        /// <para>
        /// 表位给出<b>写入目标表名</b>，<typeparamref name="T"/> 只负责<b>列名映射</b>。
        /// 物理表位带 <see cref="TableSlot.PhysicalName"/> 覆盖时写分表、schema 沿用默认、列结构照旧。
        /// </para>
        /// </summary>
        /// <typeparam name="T">实体类型（列名映射来源）。</typeparam>
        /// <param name="target">写入目标表位（<c>db.Table("分表名")</c> 或 <c>db["别名"]</c>）。</param>
        /// <returns>INSERT 构建链。</returns>
        public InsertBuilder<T> InsertInto<T>(TableSlot target) where T : class
        {
            ThrowIfDisposed();
            return new InsertBuilder<T>(this, target);
        }

        // ── CTE 声明入口（V32）：Ctes<T1..TN>(名1..名N) 的 1..14 元重载 ──
        //    由 gen_api.py 生成到 WaahDBLContext.Ctes.g.cs（MAX_ARITY 改一处即全族重算）。
        //    为什么不写在手写文件里：重载个数 = MAX_ARITY，与 IFrom2..N 同源。
        // ── CTE 入口收敛（V32）────────────────────────────────────────────
        // 声明走 db.Ctes<T>(名…) ；装载走 ctes["名"] = 体 ；追加走 ctes["名"].UnionAll(体) ；
        // 消费走表位 ctes["名", 别名]（定义区随表位带入语句，链上不需要 .Ctes()）。
        //
        // ★ db.Slot(名, 别名) 已在 V32 退役：那是「静态引用、不带定义区」的兜底，
        //   存在前提是「递归自引用时本定义还没构造出来」。声明与装载分离后集合先存在，
        //   自引用直接用 ctes[本名, 别名] —— 兜底的前提消失，且它「看着像表、其实是 CTE」，
        //   违反「定义处一眼看出 SQL 形状」。

        // （原「无参定义区链 + 按集合名取数据源」两个入口已在 P3 退役：
        //   定义区改由 ctes["名","别名"] 表位携带。）

        /// <summary>打开 UPDATE 构建链（主计划 §5.2）。</summary>
        public UpdateBuilder<T> Update<T>() where T : class
        {
            ThrowIfDisposed();
            return new UpdateBuilder<T>(this);
        }

        /// <summary>
        /// 打开 UPDATE 构建链（V29 表位目标）：<c>db.Update&lt;Row&gt;(ctes["X", "c"]).Set(…)</c>。
        /// <para>
        /// 表位给出<b>写目标的表名 + 别名</b>，<typeparamref name="T"/> 只负责<b>列名映射</b>
        /// （故 CTE 的行类型<b>不要求</b> <c>[Table]</c>）。
        /// </para>
        /// <para>
        /// ⚠️ CTE 作写目标<b>仅 SQL Server</b>，其余四家在此<b>构建期抛</b>
        /// （<c>SupportsDmlOnCte</c>，见 <c>DmlCapabilityGuard</c>）。
        /// 物理表位（<c>db["t"]</c>）无方言限制。
        /// </para>
        /// </summary>
        /// <typeparam name="T">行类型（列名映射来源；CTE 场景下不必带 [Table]）。</typeparam>
        /// <param name="target">写目标表位（<c>db["t"]</c> 或 <c>ctes["名", "别名"]</c>）。</param>
        /// <returns>UPDATE 构建链。</returns>
        public UpdateBuilder<T> Update<T>(TableSlot target) where T : class
        {
            ThrowIfDisposed();
            return new UpdateBuilder<T>(this, target);
        }

        /// <summary>打开 DELETE 构建链（主计划 §5.3）。</summary>
        public DeleteBuilder<T> Delete<T>() where T : class
        {
            ThrowIfDisposed();
            return new DeleteBuilder<T>(this);
        }

        /// <summary>
        /// 打开 DELETE 构建链（V29 表位目标）：<c>db.Delete&lt;Row&gt;(ctes["X", "c"]).Where(…)</c>。
        /// <para>
        /// 语义与限制同 <see cref="Update{T}(TableSlot)"/>：表位给表名 + 别名、类型给列映射，
        /// CTE 作写目标仅 SQL Server（其余四家构建期抛）。
        /// </para>
        /// </summary>
        /// <typeparam name="T">行类型（列名映射来源；CTE 场景下不必带 [Table]）。</typeparam>
        /// <param name="target">写目标表位（<c>db["t"]</c> 或 <c>ctes["名", "别名"]</c>）。</param>
        /// <returns>DELETE 构建链。</returns>
        public DeleteBuilder<T> Delete<T>(TableSlot target) where T : class
        {
            ThrowIfDisposed();
            return new DeleteBuilder<T>(this, target);
        }

        /// <summary>
        /// 打开 UPSERT（插入或更新）构建链（V70，主计划 §5.8）。
        /// <para>
        /// 实体直传 <c>.Values(T)</c> / <c>.Values(IEnumerable&lt;T&gt;)</c>，冲突键 <c>.On()</c>
        /// （有主键可省略），更新列 <c>.WhenMatched((existing, incoming) =&gt; …)</c>，
        /// 终止 <c>.Execute()</c> 返回 <see cref="UpsertResult"/>。
        /// </para>
        /// </summary>
        public UpsertBuilder<T> Upsert<T>() where T : class
        {
            ThrowIfDisposed();
            return new UpsertBuilder<T>(this);
        }

        /// <summary>
        /// 打开 UPSERT（插入或更新）构建链，写目标由表位给出（分表场景，V78）。
        /// <para>
        /// 只接受物理表位（<c>db["t"]</c> / <c>db.Table("order_202601", "o")</c>）；
        /// UPSERT 的 MERGE 语义只对物理表有意义，CTE 表位在此无意义（构建期否决）。
        /// </para>
        /// </summary>
        /// <param name="target">写目标表位（物理表）。</param>
        public UpsertBuilder<T> Upsert<T>(TableSlot target) where T : class
        {
            ThrowIfDisposed();
            return new UpsertBuilder<T>(this, target);
        }

        // ─────────────────────────── 批量读回（D361） ───────────────────────────

        /// <summary>
        /// <b>按一批主键键值批量读回实体</b>（D361）。<b>只对大批量键有意义</b>。
        /// <para>
        /// 实现：把键灌进一张<b>只含键列</b>的临时表，再 <c>SELECT … INNER JOIN</c> 一次读回。
        /// 目的是把「N 个 Id 查详情」从「拆成几十条 <c>IN</c>」压成「一次建表 + 一次 JOIN」。
        /// </para>
        /// <para>
        /// ★ <b>什么时候<b>不该</b>用它</b>：键少于约一两千个时，单条 <c>IN</c> 查询
        /// （<c>Where(x =&gt; ids.Contains(x.Id))</c>，本库会按方言参数预算自动拆句）
        /// <b>更快</b> —— 没有建表/删表的往返。BulkRead 的收益只在
        /// 「键数超过单条语句参数上限」之后才显现（SQL Server 2098、其余各家更多）。
        /// </para>
        /// <para>
        /// ★ <b>返回顺序不保证</b>（JOIN 的物理顺序随执行计划变化）；要顺序请自己排序。
        /// ★ 结果<b>只含库里真实存在的行</b>：键不存在时不会出现在结果里，
        /// 数量可能少于输入 —— 这与 <c>IN</c> 查询一致，不做「补空行」。
        /// </para>
        /// <para>
        /// <b>三条构建期否决</b>（都给出路，不静默降级）：
        /// </para>
        /// <list type="bullet">
        /// <item>主键不是<b>单列</b> → 抛（复合主键没有唯一匹配列）。</item>
        /// <item>方言无「临时表 + JOIN」通道（当前 SQLite）→ 抛，出路是
        /// <c>Where(x =&gt; ids.Contains(x.Id))</c>。</item>
        /// <item>方言建临时表是 DDL（Oracle）且<b>处于活动事务</b> → 抛（DDL 会隐式提交，
        /// 破坏外层事务原子性）；事务外可用。</item>
        /// </list>
        /// </summary>
        /// <typeparam name="T">实体类型（须带 <c>[Table]</c>）。</typeparam>
        /// <typeparam name="TKey">键值类型（须能转换成键列的 CLR 类型）。</typeparam>
        /// <param name="keys">键值集合（可重复；重复不影响结果行数）。</param>
        /// <returns>命中的实体（可能少于键数）。</returns>
        public List<T> BulkRead<T, TKey>(IEnumerable<TKey> keys) where T : class, new()
        {
            ThrowIfDisposed();

            if (keys == null)
            {
                throw new ArgumentNullException("keys");
            }

            return BulkReadExecutor.Read<T, TKey>(this, new List<TKey>(keys));
        }

        // ─────────────────────────── TRUNCATE（V69，主计划 §5.7） ───────────────────────────

        /// <summary>
        /// 清空表（TRUNCATE）。<b>无 builder、无 <c>Execute()</c>，直呼即执行</b>（同 <c>db.Ado.Proc(名)</c>）。
        /// <para>
        /// <b>语义</b>：无条件清空整张表。与 <c>db.Delete&lt;T&gt;()</c>（无 WHERE）不同 ——
        /// TRUNCATE 不触发 <c>ON DELETE</c> 触发器、按方言重置自增序列、且是 DDL（日志极简、立即回收空间）。
        /// </para>
        /// <para>
        /// <b>方言门禁</b>（构建期否决，不静默降级）：
        /// </para>
        /// <list type="bullet">
        /// <item>SQLite 无 TRUNCATE → 抛 <c>NotSupportedException</c>（出路 <c>db.Delete&lt;T&gt;()</c>）。</item>
        /// <item><paramref name="reset"/> 意图在该方言上做不到（如 Oracle 的 Restart、SQL Server 的 Preserve）→ 抛。</item>
        /// <item>MySQL / Oracle 且<b>处于活动事务</b> → 抛 <c>InvalidOperationException</c>
        /// （TRUNCATE 是 DDL，会隐式提交整个事务）。</item>
        /// </list>
        /// </summary>
        /// <typeparam name="T">实体类型（须带 <c>[Table]</c>，表名/schema 从这里取）。</typeparam>
        /// <param name="reset">自增重置意图（默认 <see cref="IdentityReset.DialectDefault"/>，各库原生行为）。</param>
        /// <returns>
        /// 受影响行数。<b>该值跨驱动无统一语义</b>（TRUNCATE 多为 -1），不承诺任何含义，仅占位。
        /// </returns>
        public int Truncate<T>(IdentityReset reset = IdentityReset.DialectDefault) where T : class
        {
            ThrowIfDisposed();
            string sql = BuildTruncate<T>(null, reset);
            return Execution.NativeSql.Execute(this, sql, null, CommandType.Text);
        }

        /// <summary>
        /// 清空表（TRUNCATE），目标表由表位给出（分表场景，V78）。
        /// <para>只接受物理表位；TRUNCATE 是 DDL，CTE 表位在此无意义（构建期否决）。</para>
        /// </summary>
        public int Truncate<T>(TableSlot target, IdentityReset reset = IdentityReset.DialectDefault) where T : class
        {
            ThrowIfDisposed();

            // TRUNCATE 不走 TableSlotResolver（它只要表名），所以这里单独做一次存活检查。
            if (target != null)
            {
                target.EnsureUsable(this);
            }

            string sql = BuildTruncate<T>(target, reset);
            return Execution.NativeSql.Execute(this, sql, null, CommandType.Text);
        }

        /// <summary>清空表（TRUNCATE）异步版。语义与门禁同 <see cref="Truncate{T}(IdentityReset)"/>。</summary>
        public Task<int> TruncateAsync<T>(IdentityReset reset = IdentityReset.DialectDefault, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            ThrowIfDisposed();
            string sql = BuildTruncate<T>(null, reset);
            return Execution.NativeSql.ExecuteAsync(this, sql, null, CommandType.Text, cancellationToken);
        }

        /// <summary>清空表（TRUNCATE）异步版，目标表由表位给出（分表场景，V78）。</summary>
        public Task<int> TruncateAsync<T>(TableSlot target, IdentityReset reset = IdentityReset.DialectDefault, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            ThrowIfDisposed();

            // ★ 表位存活检查（P37）：TRUNCATE 不走 TableSlotResolver（它只要表名），
            //   所以同步版在这里单独查一次；异步版此前漏了 —— 临时表已 DROP / 表位过期时，
            //   同步给「表位已失效」，异步却一路走到数据库，报一句看不出成因的"对象不存在"。
            //   同一件事两个出口，必须同一套门禁。
            if (target != null)
            {
                target.EnsureUsable(this);
            }

            string sql = BuildTruncate<T>(target, reset);
            return Execution.NativeSql.ExecuteAsync(this, sql, null, CommandType.Text, cancellationToken);
        }

        /// <summary>拼出 TRUNCATE 语句文本（守卫 + 方言渲染，共用于同步/异步两入口）。</summary>
        private string BuildTruncate<T>(TableSlot slot, IdentityReset reset) where T : class
        {
            ITruncateDialect truncateDialect = _dialect as ITruncateDialect;

            // 守卫先行：能力位 + 自增意图裁决 + 事务陷阱。守卫不依赖方言是否实现 ITruncateDialect，
            // 所以即便能力位被错误地标成 true 却漏了实现，也会在下面「转型失败」处兜住。
            bool restartIdentity = TruncateCapabilityGuard.Resolve(
                _dialect, reset, _transaction != null);

            if (truncateDialect == null)
            {
                // 能力位 true 却未实现 ITruncateDialect：方言实现漏了，属程序错误，显式报。
                throw new WaahDBL.NotSupportedException(
                    "方言 “" + _dialect.Name + "” 声明支持 TRUNCATE（SupportsTruncate = true）"
                    + "却未实现 ITruncateDialect。",
                    "TRUNCATE",
                    _dialect.Name,
                    null);
            }

            TableInfo table = MetadataCache.Get<T>();

            // ★ B54 / D328：只读视图不得作 TRUNCATE 目标 —— 这是 DDL，
            //   MySQL / Oracle 上还会隐式提交用户的事务（TruncateImplicitCommit 正是为此存在）。
            WaahDBL.Dialect.ReadOnlyTargetGuard.EnsureWritable(Dialect, table, "TRUNCATE");

            // 表位目标（分表，V78）：只接受物理表位；CTE 表位对 TRUNCATE（DDL）无意义，构建期否决。
            string schema = table.Schema;
            string tableName = table.TableName;
            if (slot != null)
            {
                if (slot.IsCte)
                {
                    throw new WaahDBL.NotSupportedException(
                        "TRUNCATE 只作用于物理表，不接受 CTE 表位。清空 CTE 无意义（它是查询，不是存储）。",
                        "TRUNCATE",
                        _dialect.Name,
                        null);
                }

                tableName = slot.ResolvePhysicalName(table);

                // ★ schema 也必须走表位解析，不能直接拿实体的：临时表的 schema 与实体相反 ——
                //   SQL Server 的 #t 不能带 schema、MySQL 的临时表必须带库名。
                //   漏了这一步会把临时表渲染成 "dbo"."hot"（PG/Oracle 报对象不存在）。
                schema = slot.ResolveSchema(table);
            }

            return truncateDialect.RenderTruncate(schema, tableName, restartIdentity);
        }

        // ─────────────────────────── DDL 执行（D364） ───────────────────────────

        /// <summary>
        /// 执行一条 DDL 语句（<see cref="SqlStatementKind.Ddl"/>，自动挂当前事务）。
        /// <para>
        /// <b>为什么不用 <c>NativeSql</c></b>：它把类别写死成 <see cref="SqlStatementKind.Unknown"/>，
        /// 而 DDL 需要正确的类别来做 AOP 标记与路由（<c>Ddl</c> 按写处理）。
        /// 事务内是否允许由 <c>DdlCapabilityGuard</c> 在渲染前判定，这里只负责发出去。
        /// </para>
        /// </summary>
        /// <param name="sql">已渲染的 DDL 文本（单条语句）。</param>
        internal void ExecuteDdl(string sql)
        {
            ThrowIfDisposed();

            using (DbCommand command = CreateCommand(
                sql, null, CommandType.Text, SqlStatementKind.Ddl))
            {
                command.ExecuteNonQuery();
            }
        }

        /// <summary>执行一条 DDL 语句的异步版。语义与 <see cref="ExecuteDdl"/> 完全一致。</summary>
        /// <param name="sql">已渲染的 DDL 文本（单条语句）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        internal async Task ExecuteDdlAsync(string sql, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            using (DbCommand command = CreateCommand(
                sql, null, CommandType.Text, SqlStatementKind.Ddl))
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 执行一条**会改状态的查询**并读回一格（D384：序列取下一个值）。
        /// <para>
        /// <b>为什么按 <see cref="SqlStatementKind.Ddl"/> 发</b>：<c>NEXTVAL</c> /
        /// <c>NEXT VALUE FOR</c> 都推进序列，是写不是读 —— 按只读查询路由会打到副本、
        /// 读到的是另一条序列的状态（PG 的 <c>nextval</c> 甚至不允许在只读事务里执行）。
        /// </para>
        /// <para>
        /// <b>为什么单独一个入口</b>：<c>db.Ado.SqlScalar</c> 会把语句判成只读查询，
        /// 而这里必须复用 DDL 的类别与路由。除「取序列值」外没有别的用途，
        /// 一旦发现有人在别处调它，说明那个操作其实该有自己的门面方法。
        /// </para>
        /// </summary>
        /// <param name="sql">已渲染的单条查询。</param>
        /// <returns>第一行第一列（空结果集返回 <c>null</c>）。</returns>
        internal object ExecuteDdlScalar(string sql)
        {
            ThrowIfDisposed();

            using (DbCommand command = CreateCommand(
                sql, null, CommandType.Text, SqlStatementKind.Ddl))
            {
                return command.ExecuteScalar();
            }
        }

        /// <summary>执行一条会改状态的查询并读回一格（异步版，语义同 <see cref="ExecuteDdlScalar"/>）。</summary>
        /// <param name="sql">已渲染的单条查询。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>第一行第一列。</returns>
        internal async Task<object> ExecuteDdlScalarAsync(string sql, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            using (DbCommand command = CreateCommand(
                sql, null, CommandType.Text, SqlStatementKind.Ddl))
            {
                return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // 原生 SQL 与存储过程（主计划 §5.6）已整体迁到 Ado —— db.Ado.SqlQuery / ExecuteSql / SqlScalar /
        // Proc，以及 Microsoft SqlHelper 风格的 ExecuteNonQuery / ExecuteReader / ExecuteDataTable /
        // ExecuteDataset / ExecuteXmlReader / FillDataset / UpdateDataset / CreateCommand。
        // 不留在本类的原因见 Ado 属性上的注释（不同类的东西不该挤在同一个 IntelliSense 列表里）。

        /// <summary>
        /// 由渲染产物创建命令。执行层入口，仅内部使用。
        /// 若存在活动事务，自动把命令挂到该事务上（主计划 §5.6.2「事务参与」）。
        /// </summary>
        /// <param name="rendered">渲染产物。</param>
        /// <param name="kind">
        /// 语句类别（AOP 事件用）。<b>必填、不给默认值</b>：这条路径产出的 SQL 一定是某个 builder 渲染的，
        /// 类别它自己知道。留默认值等于允许调用方偷懒，而猜错的代价是把
        /// <c>WITH … DELETE</c> 报成查询（写入漏审计、指标失真）。
        /// </param>
        /// <param name="routeOverride">
        /// 路由覆盖（<c>db.UseMaster()</c> / <c>db.UseSlaver()</c> 产生的）。
        /// null = 按策略默认判定。
        /// </param>
        /// <param name="requirePrimary">
        /// 是否强制主库 —— 语句涉及<b>临时表</b>时为 true（临时表只存在于会话连接上）。
        /// <para>
        /// ★ 这只是一个<b>可选的加速提示</b>（P38）：真正保证「碰临时表必走主库」的是本方法里那次
        /// <see cref="ReferencesTempTable"/> 扫描。别再依赖调用方把它们一个个传对 ——
        /// 那条路上已经漏过 4 处（<c>Any()</c> / 流式读 / 派生表内层 / CTE 体内），
        /// 而且漏的后果是<b>静默</b>走副本（MySQL 撞名时读到别的会话的数据）。
        /// </para>
        /// </param>
        /// <returns>待执行的命令。</returns>
        internal DbCommand CreateCommand(
            RenderedSql rendered, SqlStatementKind kind, RouteOverride routeOverride = null,
            bool requirePrimary = false)
        {
            // 流式读器排他守卫已<b>下沉</b>到 EnsureConnection（D244）—— 那里是
            // 「拿到连接」的唯一收口，不再需要在这里重复。

            // ★ 语句级参数总数守卫（V81c）：单个 IN 列表已经在翻译期按 min(IN 上限, 语句上限)
            //   拦过一遍；但「两个各 2000 元素的 IN」在 SQL Server 上是 4000 个参数 ——
            //   那不是任何单个列表能判的，只能在整条语句拼完之后判。
            //   放在这里（而不是 ToRendered）是因为这是**所有 builder 执行路径的唯一收口**
            //   （19 处 Render 各自渲染，但执行都走 CreateCommand）。
            EnsureParameterCountWithinStatement(rendered);

            // ★ 引用「已丢失会话」的临时表 ⇒ 执行前拒绝（P41-c）。
            //   放在这里而不是各 builder：这是所有渲染执行路径的唯一收口（同 P38 的理由）。
            //   顺序：先把"名字在册但会话已死"推进成"失效"，再判引用 —— 否则第一条语句会漏网。
            //   ★ 例外：本语句显式声明过的物理表名（db.Table(名) / 分表覆盖）—— 见
            //   AttachExplicitPhysicalNames（P42）。它由 StatementCompiler 挂在产物上。
            InvalidateTempSessionIfDead(rendered.Sql);
            EnsureNoLostTempTableReference(rendered.Sql, rendered.ExplicitPhysicalNames);

            DbConnection connection = EnsureConnection(
                "再发新的查询或命令", ToCommandKind(kind), routeOverride,
                requirePrimary || ReferencesTempTable(rendered.Sql));
            DbCommand command = CommandFactory.Create(connection, rendered, _options.CommandTimeout, _dialect);
            if (_transaction != null)
            {
                command.Transaction = _transaction;
            }

            return WrapForAop(command, kind);
        }

        /// <summary>
        /// 把 AOP 的语句类型映射成路由意图（D288）。
        /// <para>
        /// <b>只有 <c>Select</c> 算读</b>，其余（Insert / Update / Delete / Upsert / Truncate / Ddl / Unknown / Raw）
        /// 一律按写处理。<b>Unknown 走主库</b>是安全底线：漏判只损失性能，不会写错库。
        /// </para>
        /// <para>
        /// ★ <b>为什么<b>不</b>按首关键字推断</b>（P42 复核，这是刻意的）：裸 SQL 的首关键字
        /// 不足以判定"会不会写"。反例都不是理论问题 ——
        /// <c>WITH … DELETE</c>（首个关键字是 <c>WITH</c>，而 <c>StatementKindReader</c> 把 <c>WITH</c>
        /// 归成 SELECT）、<c>SELECT … INTO 新表</c>（SQL Server 建表）、
        /// <c>SELECT nextval(…)</c> / <c>SELECT my_writing_func()</c>（函数里带写）。
        /// 一旦猜成"读"，这条语句就被发到副本：只读副本上直接报错（还算好），
        /// <b>可写副本上则静默写进另一个库</b> —— 那正是本库最不能接受的一类错。
        /// 宁可让裸 SELECT 多走一次主库，也不给"猜错就把写发到副本"留口子；
        /// 要读副本请显式写 <c>db.UseSlaver().Ado.…</c>。
        /// </para>
        /// <para>
        /// 对比：查询链（<c>db.From&lt;T&gt;()</c> 等）的语句类别由<b>构建期</b>确定
        /// （每个 builder 渲染时显式声明 <c>SqlStatementKind</c>），所以那里"读走副本"从不靠猜。
        /// 差别只在裸 SQL：它的来源是用户的字符串，框架无从得知。
        /// </para>
        /// </summary>
        private static SqlCommandKind ToCommandKind(SqlStatementKind kind)
        {
            return kind == SqlStatementKind.Select ? SqlCommandKind.Read : SqlCommandKind.Write;
        }

        /// <summary>
        /// 整条语句的绑定参数总数是否超方言上限（<see cref="IStatementParameterLimitDialect"/>）。
        /// <para>
        /// <b>为什么必须单独一道</b>：<c>IN</c> 列表守卫管的是「一个列表几个值」，
        /// 而这里管的是「整条语句几个参数」—— 后者会被「多个 IN 叠加」「宽表多行 INSERT」
        /// 「WHERE 里一堆常量」撑爆，这些都不是单个子句能判的。
        /// </para>
        /// <para>
        /// 方言不实现该接口（或返回 0）⇒ 不判，行为与改动前一致（第三方 provider 不受影响）。
        /// </para>
        /// </summary>
        /// <param name="rendered">渲染产物（含最终参数清单）。</param>
        private void EnsureParameterCountWithinStatement(RenderedSql rendered)
        {
            if (rendered == null || rendered.Parameters == null)
            {
                return;
            }

            EnsureParameterCountWithinStatement(rendered.Parameters.Count, "builder 渲染的语句");
        }

        /// <summary>
        /// 整条语句的绑定参数总数是否超方言上限 —— <b>唯一的判据实现</b>，两条入口共用
        /// （渲染产物 / 裸 SQL 与存储过程）。
        /// <para>
        /// ★ <b>为什么必须让裸 SQL 也走这一道</b>（P43）：本方法的注释原先自称
        /// 「所有 builder 执行路径的唯一收口」—— 而 <c>db.Ado.*</c> 与 <c>ProcBuilder</c>
        /// <b>完全不经过 builder</b>。于是「批量条码过滤拼一条 3000 个参数的 IN」这种真实写法，
        /// 用户拿到的只有驱动那句 <c>too many parameters</c>，本库准备好的三条出路一个字都到不了他手上。
        /// 「构建期否决」的前提是判据覆盖<b>所有</b>出库路径，漏一条就等于没有。
        /// </para>
        /// </summary>
        /// <param name="actual">声明的参数个数。</param>
        /// <param name="anchor">
        /// 出错时帮助定位的路由/来源提示（可为 null）。目前只用于区分「builder 渲染」与
        /// 「裸 SQL / 存储过程」两种来源 —— 两者的解救办法不同（前者调 BatchSize，后者改语句）。
        /// </param>
        internal void EnsureParameterCountWithinStatement(int actual, string anchor)
        {
            int limit = Execution.ParameterCountBudget.StatementLimit(_dialect);
            if (limit <= 0 || actual <= limit)
            {
                return;
            }

            throw new NotSupportedException(
                "这条语句要绑定 " + actual + " 个参数，超过方言 " + _dialect.Name
                + " 的单条语句参数上限 " + limit + "（超了驱动会报 too many parameters / "
                + "too many SQL variables 之类，而且是在执行时）。"
                + "★ 注意这是「整条语句」的总数，不是单个 IN 列表的长度："
                + "多个 IN 叠加、宽表多行 INSERT、WHERE 里一堆常量都会累加。"
                + "三条出路：① 把 IN 拆成多批查询（每批元素数 × 批数 ≤ 上限）；"
                + "② 用子查询 / EXISTS / 临时表 JOIN 代替大 IN；"
                + "③ 批量写入减小 BatchSize（每块参数数 = 行数 × 列数）。"
                + (string.IsNullOrEmpty(anchor) ? string.Empty : "（来源：" + anchor + "）"),
                "参数个数",
                _dialect.Name,
                null);
        }

        /// <summary>
        /// 返回已打开的底层连接（V70 临时表批量路径用：SqlBulkCopy 需要裸连接而非 DbCommand）。
        /// <para>
        /// 仅供 provider 层的批量执行器内部使用；普通渲染/执行仍走 <see cref="CreateCommand(RenderedSql, SqlStatementKind, RouteOverride, bool)"/>，
        /// 不暴露连接。连接生命周期仍归本 Context 管理（Dispose 时关闭），调用方不得关闭。
        /// </para>
        /// </summary>
        /// <param name="requireTempSession">
        /// 这条通道是否<b>必须</b>用「持有临时表的那条连接」（P41-b）。
        /// <para>
        /// ★ <b>裸连接入口同样要受会话约束</b>：临时表探测（<c>VerifyExists</c>）与 MySQL 的
        /// <c>LOAD DATA</c> 原生批量通道都走这里，<b>不经过 <c>CreateCommand</c></b> ——
        /// 不传这一位就会按当前 route 拿连接：表建在 A、检查/写入却在 B，
        /// 轻则误报「表已被外部删掉」，重则往另一个库的同名表灌数据。
        /// </para>
        /// </param>
        internal DbConnection GetOpenConnection(bool requireTempSession = false)
        {
            // ★ <b>第三组入口</b>（D243）：驱动级批量通道（<c>SqlBulkCopy</c> / <c>COPY</c> /
            //   <c>LOAD DATA</c> / 数组绑定）与临时表探测<b>全都不经过 <c>CreateCommand</c></b> ——
            //   它们直接拿裸连接。守卫曾只挂在 <c>CreateCommand</c> 上，这一整族就是缺口。
            //   ★ D244 起守卫已下沉到 <see cref="EnsureConnection"/>，这里传动作名即可。
            return EnsureConnection(
                "使用底层连接（批量 / 临时表通道）", SqlCommandKind.Write, null, requireTempSession);
        }

        /// <summary>
        /// 返回当前活动事务（可能为 null，表示未开启事务）。
        /// <para>
        /// 仅供批量插入（<c>InsertBuilder.ExecuteBulk</c>）等需要把驱动专有 API 挂到事务上的
        /// 内部路径使用；普通命令经 <see cref="CreateCommand(RenderedSql, SqlStatementKind, RouteOverride, bool)"/> 已自动挂事务，无需此入口。
        /// </para>
        /// </summary>
        internal DbTransaction GetOpenTransaction()
        {
            return _transaction;
        }

        /// <summary>
        /// 由裸 SQL 文本创建命令（原生 SQL / 事务 TCL / 存储过程用）。
        /// 自动挂到活动事务上。执行层入口，仅内部使用。
        /// </summary>
        /// <param name="sql">SQL 文本。</param>
        /// <param name="parameters">参数清单（可为 null）。</param>
        /// <param name="commandType">命令类型（默认 Text）。</param>
        /// <param name="kind">
        /// 语句类别。默认 <see cref="SqlStatementKind.Unknown"/>。
        /// <para>
        /// <b>两个消费者，两种口径</b>（别再把它们当成一件事）：
        /// <list type="number">
        /// <item><b>AOP 事件</b>：<c>Unknown</c> ⇒ 按首关键字推断（<c>StatementKindReader.FromSql</c>）。
        /// 事件里"这条是 SELECT 还是 INSERT"只影响标记，猜错的代价是一行审计字段不准。</item>
        /// <item><b>路由</b>：<b>不做推断</b>，见 <see cref="ToCommandKind"/> —— <c>Unknown</c> 按写处理。
        /// 猜"读"猜错的代价是<b>把一次写发到副本</b>（PG 只读副本报错，可写副本静默写错库）。</item>
        /// </list>
        /// 所以裸 SQL 要读副本请<b>显式声明</b>：<c>db.UseSlaver().Ado.ExecuteReader(...)</c>
        /// （覆盖随 Ado 门面走，见 <c>WaahDBLRoute.Ado</c>）。</para>
        /// </param>
        /// <returns>待执行的命令。</returns>
        /// <param name="allowLostTempNames">
        /// 允许引用「已丢失会话」的临时表名（<b>只给本框架自己的临时表 DDL 用</b>）。
        /// <para>
        /// 例：会话丢失后用户用<b>同一个名字</b>重建临时表 —— 那条 <c>CREATE</c> 的文本里
        /// 正是失效名单里的名字。放行它，重建成功才能把名字从失效名单里摘掉（见
        /// <see cref="ExecuteTempTableDdl"/>）。用户手写的裸 SQL 一律不放行。
        /// </para>
        /// </param>
        /// <param name="routeOverride">
        /// 本条命令的路由覆盖（<c>db.UseMaster().Ado</c> 用）。
        /// <para>
        /// ★ 由<b>门面自己</b>传进来，不是从 Context 的"待消费槽位"读（P42）：
        /// 槽位版会让"取了 <c>UseMaster().Ado</c> 却没发命令"的意图被下一条无关命令吃掉。
        /// </para>
        /// </param>
        /// <param name="requirePrimary">
        /// 强制走「持有临时表的那条会话」（裸 SQL 形态）。
        /// <para>
        /// 给<b>框架自己发的、文本里看不出临时表的语句</b>用：批量 DML 的 staging 建表/删表
        /// （P42）—— 它们只提到 staging 表名，但整条通道必须和最终那条 UPDATE/DELETE
        /// 落在<b>同一条连接</b>上，否则 Oracle 上就是 ORA-00942（staging 在 B、目标表在 A）。
        /// 用户手写的裸 SQL 不用传：文本里有表名，按名字判就够了。
        /// </para>
        /// </param>
        internal DbCommand CreateCommand(
            string sql,
            IList<ParameterSpec> parameters,
            CommandType commandType = CommandType.Text,
            SqlStatementKind kind = SqlStatementKind.Unknown,
            bool allowLostTempNames = false,
            RouteOverride routeOverride = null,
            bool requirePrimary = false)
        {
            // ★ <b>参数总数守卫也要在裸 SQL 这条路上</b>（P43）。此前它只挂在「渲染产物」那条
            //   CreateCommand 上，注释还写着「所有 builder 执行路径的唯一收口」——
            //   而 <c>db.Ado.ExecuteSql("… IN (@p0,@p1,…)")</c> / 存储过程根本不经过 builder：
            //   于是「批量条码过滤用裸 SQL + 3000 个参数」这类常见写法，用户拿到的只有驱动那句
            //   <c>too many parameters</c>，拿不到本库准备好的「三条出路」。
            //   判据用<b>声明的参数个数</b>（不是占位符出现次数）：SQL Server 的 2098 上限数的就是
            //   sp_executesql 的参数声明数，同一条语句里重复引用同一个名字不额外计数。
            EnsureParameterCountWithinStatement(
                parameters == null ? 0 : parameters.Count, "裸 SQL / 存储过程的参数清单");

            // 守卫同样由 EnsureConnection 统一负责（D244）。
            if (!allowLostTempNames)
            {
                InvalidateTempSessionIfDead(sql);
                EnsureNoLostTempTableReference(sql);
            }

            // ★ 裸 SQL 同样要判（P38）：`db.Ado.ExecuteScalar("select count(*) from #hot")` 也是读，
            //   一样会走到副本上去找不到表。这里能拿到 SQL 文本，所以同一套判定。
            DbConnection connection = EnsureConnection(
                "再发新的查询或命令", ToCommandKind(kind), routeOverride,
                requirePrimary || ReferencesTempTable(sql));
            DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = commandType;

            if (_options.CommandTimeout > 0)
            {
                command.CommandTimeout = _options.CommandTimeout;
            }

            if (parameters != null)
            {
                for (int i = 0; i < parameters.Count; i++)
                {
                    AddRawParameter(command, parameters[i]);
                }
            }

            if (_transaction != null)
            {
                command.Transaction = _transaction;
            }

            // D189：裸 SQL 也可能出现「同一占位符多次出现」（Sql.Raw 里手写两次同一个 @名），
            //   与 CommandFactory 同口径地问一次方言（只在该情形下才会开启按名绑定）。
            IBindByNameDialect bindByName = _dialect as IBindByNameDialect;
            if (bindByName != null)
            {
                bindByName.ConfigureParameterBinding(command);
            }

            return WrapForAop(command, kind);
        }

        /// <summary>
        /// 当前打开的流式读器个数（D236）。正常只会是 0 或 1。
        /// <para>
        /// 用计数而不是 bool：<c>Stream()</c> 的读器作用域与「嵌套调用被拒」是两件事 ——
        /// 拒绝发生在 <see cref="EnsureNoOpenReader"/>，归零发生在作用域 <c>Dispose</c>；
        /// 计数能容忍将来出现「同一条流被包装两层」的写法而不误报。
        /// </para>
        /// </summary>
        /// <remarks>
        /// ★ <b>为什么是 <c>volatile</c></b>（D243）：写（<c>++</c> / <c>--</c>）发生在流式枚举线程，
        /// 读（<see cref="EnsureNoOpenReader"/>）可能发生在别的线程（并发 Dispose / 后台清理）。
        /// 与 <c>_disposed</c> 同一理由：没有 acquire/release 就<b>不保证可见</b>，
        /// x64 上通常能读到只是实现细节。<b>不保证计数原子</b> —— 同一条连接上并发开两个流式读器
        /// 本来就不在契约内，这里只需要「有没有」这个布尔判断的正确性。
        /// </remarks>
        private volatile int _openReaderCount;

        /// <summary>
        /// 登记「有一个流式读器打开了」，返回的作用域 <c>Dispose</c> 时归零。
        /// <para>
        /// <b>同步 <c>QueryStream</c> 与异步 <c>AsyncQueryStream</c> 都会调用它</b>
        /// （早先这里只写「只有 QueryStream」—— 会让下一个读代码的人以为异步流不计入守卫，
        /// 而异步流恰恰是主力路径）；返回的 <see cref="IDisposable"/> 被写在
        /// <c>using</c> 里，由编译器保证在 <c>break</c> / <c>return</c> / 异常时都执行 ——
        /// 这正是「提前跳出 foreach 之后还能继续用同一个 Context」的保障。
        /// </para>
        /// </summary>
        internal IDisposable BeginReaderScope()
        {
            _openReaderCount++;
            return new ReaderScope(this);
        }

        /// <summary>
        /// 同一连接上已有活动读器时拒绝再发命令，并给出可直接照做的出路。
        /// <para>
        /// <b>为什么不交给驱动报错</b>：SQL Server 报「There is already an open DataReader
        /// associated with this Connection」、PG 报「A command is already in progress」、
        /// MySQL 报同类文本 —— 它们都只说「不行」，不说「在这个库的语义里该怎么办」。
        /// 本库的调用方通常是在 <c>foreach (var row in q.Stream())</c> 里顺手又发了一条查询，
        /// 那正是需要被点名的那件事。
        /// </para>
        /// <para>
        /// <b>唯一例外是 SQL Server + MARS</b>（连接串 <c>MultipleActiveResultSets=True</c>）：
        /// 那是驱动层允许并发读器的配置，本守卫不区分（方言之外的连接串细节，
        /// 判它就得读连接串）。需要并发的调用方请按下方第 ② 条走独立 Context。
        /// </para>
        /// </summary>
        /// <param name="action">
        /// 被拒绝的<b>动作</b>（如「提交事务」）；<c>null</c> = 通用的「再发新的查询或命令」。
        /// ★ <b>为什么要带动作名</b>（D241）：事务生命周期方法（<c>Commit</c> / <c>Rollback</c> /
        /// <c>BeginTransaction</c> / SAVEPOINT 系列）也走这个守卫，但它们<b>有的不发 SQL</b>
        /// （最外层提交直接调 <c>DbTransaction.Commit()</c>）—— 用「不能再发命令」的报文会让人
        /// 对着一条没发命令的调用发呆。
        /// </param>
        internal void EnsureNoOpenReader(string action = null)
        {
            if (_openReaderCount == 0)
            {
                return;
            }

            string what = string.IsNullOrEmpty(action)
                ? "不能再发新的查询或命令"
                : "不能" + action;

            throw new InvalidOperationException(
                "同一 WaahDBLContext 上已经有一个打开的流式读器（Stream() / StreamAsync()），" + what + "。"
                + "流式读取期间读器独占连接：在 foreach 里再调 ToList / Count / Any / Execute"
                + "（或任何 .Ado.* / 事务生命周期方法）都会落到这条。"
                + "三种改法：① 先把流式枚举读完或 Dispose 掉，再做这件事；"
                + "② 需要并存就用另一个 WaahDBLContext（各自一条连接）；"
                + "③ 把循环里要查的东西一次性取出来，改成一次查询。"
                + "（SQL Server 若在连接串里开了 MultipleActiveResultSets=True，驱动层允许并发读器，"
                + "但本库仍按单读器口径守卫 —— 请走第 ② 条。）");
        }

        /// <summary>
        /// 读器作用域：<c>Dispose</c> 时把计数还回去。重复 <c>Dispose</c> 是幂等的。
        /// </summary>
        private sealed class ReaderScope : IDisposable
        {
            private WaahDBLContext _context;

            internal ReaderScope(WaahDBLContext context)
            {
                _context = context;
            }

            public void Dispose()
            {
                // 先摘引用再归零：重复 Dispose 不会把计数减成负数。
                WaahDBLContext context = _context;
                _context = null;

                if (context != null && context._openReaderCount > 0)
                {
                    context._openReaderCount--;
                }
            }
        }

        /// <summary>
        /// 有 AOP 订阅者时把命令包起来；否则原样返回（零开销路径）。
        /// </summary>
        private DbCommand WrapForAop(DbCommand command, SqlStatementKind kind)
        {
            if (!_aop.HasAny)
            {
                return command;
            }

            SqlStatementKind effective = kind == SqlStatementKind.Unknown
                ? Execution.StatementKindReader.FromSql(command.CommandText)
                : kind;

            return new Execution.AopDbCommand(command, _aop, effective, _currentTargetName);
        }

        private void AddRawParameter(DbCommand command, ParameterSpec spec)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = spec.Name;

            // 方向门禁：ReturnValue 只在 SQL Server 有意义，其余四家的驱动会「接受但不回填」。
            Execution.ParameterDirectionGuard.EnsureSupported(_dialect, spec.Direction);

            parameter.Direction = spec.Direction;

            DbType? effectiveType;
            object boundValue;

            // ★ B22 / D312：<b>空串门禁</b>。本方法是 Ado / 存储过程两条「用户自写 SQL」通道的
            //   公共出口（`CommandFactory` 只服务 Builder 渲染，那里已有 Builder 层守卫）。
            //   此前只有 Builder 层有守卫 ⇒ Oracle 上
            //   `db.Ado.ExecuteNonQuery(…, ParameterSpec.Input("p", ""))` 与 `Proc.In("v", "")`
            //   静默写 NULL，而同一份值走 `db.Insert(...)` 会抛。
            //   ⚠️ 只管**参数值**：SQL 文本里写死的 `''` 是用户自己的内容，库不该管。
            //   ⚠️ 也不能放 `ParameterBinder.Resolve`：那个方法同时服务**查询**参数，
            //   `Coalesce(x.Barcode, string.Empty)` 会被误伤（实测 Oracle 真库用例变红）。
            EmptyStringWriteGuard.RequireValue(_dialect, "Ado / 存储过程参数", spec.Name, spec.Value);

            ParameterBinder.Resolve(_dialect, spec.DbType, spec.ClrType, spec.Value, out effectiveType, out boundValue);

            if (effectiveType.HasValue)
            {
                parameter.DbType = effectiveType.Value;
            }

            if (spec.Size.HasValue)
            {
                parameter.Size = spec.Size.Value;
            }

            parameter.Value = boundValue;

            // 方言专有类型（如 RefCursor）：必须在 Value 之后应用 —— 部分提供程序会用当前值推算类型。
            Execution.ParameterTypeBinder.Apply(_dialect, parameter, spec.ProviderType);
            Execution.ParameterTypeBinder.ApplyForValue(_dialect, parameter, spec.Value, spec.ClrType);

            command.Parameters.Add(parameter);
        }

        /// <summary>
        /// 开启事务（<b>用驱动/数据库的默认隔离级别</b>，主计划 §4.12）。
        /// <para>
        /// 嵌套调用开启新的一层（SAVEPOINT 仿真），返回独立句柄——
        /// 内层句柄的 Commit/Dispose 只作用于自己这一层，不影响外层。
        /// </para>
        /// <para>
        /// ⚠️ <b>「默认」在五家并不相同</b>（2026-11-10 真库实测）：
        /// SQL Server <c>READ COMMITTED</c>、PostgreSQL <c>read committed</c>、
        /// <b>MySQL <c>REPEATABLE-READ</c></b>、SQLite 默认 <c>SERIALIZABLE</c>
        /// （<c>PRAGMA read_uncommitted = 0</c>）；Oracle 官方默认 <c>READ COMMITTED</c>
        /// （本机测试账号无 <c>v$parameter</c> 权限，未实测）。
        /// 也就是说同一份代码换库，并发下的可见性语义会跟着变 —— 需要确定语义时
        /// 请改用 <see cref="BeginTransaction(IsolationLevel)"/> 显式指定。
        /// </para>
        /// </summary>
        /// <returns>事务句柄。</returns>
        public WaahDBLTransaction BeginTransaction()
        {
            ThrowIfDisposed();
            return BeginTransaction(null);
        }

        /// <summary>
        /// 开启事务（<b>显式隔离级别</b> —— 跨库一致请走这个重载）。
        /// <para>
        /// 若方言不支持该隔离级别，构建期抛 <see cref="NotSupportedException"/>。
        /// </para>
        /// <para>
        /// 为什么建议显式：无参重载用的是各家默认值，而实测默认值不同
        /// （SQL Server / PostgreSQL <c>READ COMMITTED</c>、MySQL <c>REPEATABLE-READ</c>、
        /// SQLite <c>SERIALIZABLE</c>）—— 同一段业务代码在 MySQL 上不会出现不可重复读，
        /// 换到 PG 就会，而且不报错。
        /// </para>
        /// </summary>
        /// <param name="level">隔离级别。</param>
        /// <returns>事务句柄。</returns>
        public WaahDBLTransaction BeginTransaction(IsolationLevel level)
        {
            ThrowIfDisposed();
            return BeginTransaction((IsolationLevel?)level);
        }

        private WaahDBLTransaction BeginTransaction(IsolationLevel? level)
        {
            // 流式读器守卫由下面的 EnsureConnection("开启事务") 负责（D244）——
            //   读器开着时再开事务，读器属于「开事务之前」那条隐式边界，
            //   之后发出的命令却挂在事务上，两套边界并存。
            //   公开的两个重载都收敛到这里，所以只需一处。

            ISavepointDialect savepointDialect = _dialect as ISavepointDialect;
            if (savepointDialect == null)
            {
                throw new NotSupportedException(
                    "当前方言 " + _dialect.Name + " 未实现事务翻译（ISavepointDialect）。",
                    "事务",
                    _dialect.Name,
                    null);
            }

            if (level.HasValue && !IsIsolationLevelSupported(level.Value))
            {
                throw new NotSupportedException(
                    _dialect.Name + " 不支持隔离级别 " + level.Value + "。",
                    "隔离级别",
                    _dialect.Name,
                    null);
            }

            // 首次开启：建立底层 DbTransaction + 共享状态。
            if (_txState == null)
            {
                // ★ 有活着的临时表时，事务必须开在**那个会话**上（P41）：
                //   否则事务内的临时表查询走的是事务连接（第 ① 级 Attached），
                //   而那张表在另一个会话里 —— 事务里根本看不见。
                DbConnection connection = EnsureConnection(
                    "开启事务", SqlCommandKind.Write, null, _tempTableSession != null);

                // ★ 事务的连接要记下来（D288）：字典里有 N 条连接，但事务只绑其中一条。
                //   事务内的所有语句都必须走它（否则 SqlClient 抛"事务不与命令同一连接"，
                //   MySQL/PG 更糟 —— 静默用自动提交执行，数据分裂）。
                _connection = connection;

                _transaction = connection.BeginTransaction(level.HasValue ? level.Value : IsolationLevel.Unspecified);
                _txState = new TransactionState(this, savepointDialect, level.HasValue ? level.Value : IsolationLevel.Unspecified);
            }

            int ownDepth = _txState.Begin(level);
            _activeTransaction = new WaahDBLTransaction(_txState, ownDepth);
            return _activeTransaction;
        }

        /// <summary>
        /// 隔离级别是否支持。★ <b>P23（Bug7）</b>：这张表<b>故意不拦 SQLite 的 Serializable</b> ——
        /// 那是 <c>Microsoft.Data.Sqlite</c> 唯一真正接受的级别；但同时它<b>不再替驱动做否决</b>，
        /// 因为「驱动到底认哪些级别」只有驱动自己知道（这也是 P22 把隔离级别整个交给
        /// <c>BeginTransaction(level)</c> 的同一条理由：别再造第二套真相）。
        /// 这里只拦「本框架明确知道必然失败」的组合，其余交给驱动的 <c>BeginTransaction</c> 抛。
        /// </summary>
        private bool IsIsolationLevelSupported(IsolationLevel level)
        {
            // SQLite 的驱动只实现了 Serializable / ReadUncommitted；其余交给它抛更准。
            // （此前这里把 ReadCommitted / RepeatableRead 也一并拦下，但注释与实现并不自洽 ——
            //   Oracle 那半句「视为 ReadCommitted（降级，不拦）」在代码里其实是「拦」。）
            return true;
        }

        /// <summary>提交当前事务（语法糖，主计划 §4.12.2）。</summary>
        public void Commit()
        {
            ThrowIfDisposed();
            EnsureNoOpenReader("在流式读器关闭前提交事务");
            if (_activeTransaction == null)
            {
                throw new InvalidOperationException("没有活动事务可提交。");
            }

            WaahDBLTransaction transaction = _activeTransaction;
            transaction.Commit();
            // P23（Bug5）：最外层提交后事务已收尾，这里的句柄不能继续指着它，
            // 否则后续 Dispose 会对已提交的事务再动一次手。
            if (_activeTransaction == transaction)
            {
                _activeTransaction = null;
            }
        }

        /// <summary>回滚当前事务（语法糖）。</summary>
        public void Rollback()
        {
            ThrowIfDisposed();
            EnsureNoOpenReader("在流式读器关闭前回滚事务");
            if (_activeTransaction == null)
            {
                throw new InvalidOperationException("没有活动事务可回滚。");
            }

            WaahDBLTransaction transaction = _activeTransaction;
            transaction.Rollback();
            if (_activeTransaction == transaction)
            {
                _activeTransaction = null;
            }
        }

        /// <summary>创建命名保存点（语法糖）。</summary>
        public void SavePoint(string name)
        {
            ThrowIfDisposed();
            EnsureNoOpenReader("在流式读器关闭前创建保存点");
            if (_activeTransaction == null)
            {
                throw new InvalidOperationException("没有活动事务，不能创建保存点。");
            }

            _activeTransaction.SavePoint(name);
        }

        /// <summary>回滚到命名保存点（语法糖）。</summary>
        public void RollbackToSavepoint(string name)
        {
            ThrowIfDisposed();
            EnsureNoOpenReader("在流式读器关闭前回滚到保存点");
            if (_activeTransaction == null)
            {
                throw new InvalidOperationException("没有活动事务，不能回滚到保存点。");
            }

            _activeTransaction.RollbackToSavepoint(name);
        }

        /// <summary>释放命名保存点（语法糖，不支持方言 no-op）。</summary>
        public void ReleaseSavepoint(string name)
        {
            ThrowIfDisposed();
            EnsureNoOpenReader("在流式读器关闭前释放保存点");
            if (_activeTransaction == null)
            {
                throw new InvalidOperationException("没有活动事务，不能释放保存点。");
            }

            _activeTransaction.ReleaseSavepoint(name);
        }

        /// <summary>
        /// <b>事务收尾的唯一出口（提交语义）</b>：清空事务记账，并把 ADO.NET 事务真正 Commit 掉。
        /// <para>
        /// ★ <b>P23（Bug5）</b>：此前最外层 Commit/Rollback 之后，<c>_transaction</c> 会被置成
        /// <c>null</c> 却<b>从不真收尾</b> —— 于是 <see cref="Dispose"/> 里那条
        /// <c>_transaction.Dispose()</c> 不再触发，<b>ADO.NET 事务从未真正提交/回滚</b>，
        /// 连接始终停在活动事务上。
        /// </para>
        /// <para>
        /// 但反过来也错：如果什么都不清，<see cref="Dispose"/> 会对一个<b>已经收尾</b>的事务
        /// 再 Dispose 一次，驱动会去发第二条 ROLLBACK ——
        /// SQLite 实测硬报错 <c>cannot rollback - no transaction is active</c>。
        /// </para>
        /// <para>
        /// 所以正确形态是：<b>提交/回滚由本方法把 ADO.NET 事务收尾掉</b>（一次、且仅一次），
        /// 本方法把 <c>_transaction</c> 清空后，<see cref="Dispose"/> 那条就自然成了 no-op。
        /// </para>
        /// <para>
        /// ★ <b>D228：提交失败必须抛，绝不吞</b>。此处原先有一句
        /// <c>catch (DbException) { /* 驱动说事务已被提前终结 */ }</c> —— 那是 <b>P24 之前</b>
        /// 的兜底（当时本框架自己会发裸 <c>COMMIT</c>，于是 ADO.NET 再提交会报
        /// <c>no transaction is active</c>）。P24 之后本框架<b>不再产生任何 TCL SQL</b>，
        /// 这个场景已不可能出现；而 <c>catch</c> 的粒度是<b>整个</b> <c>DbException</c>，
        /// 于是把真正的提交失败也一起吞了。真库实测（PostgreSQL，延迟唯一约束）：
        /// 两条 INSERT 成功、<c>COMMIT</c> 时抛 <c>23505</c>、本库<b>不抛异常</b>、
        /// 数据一行都没落盘 —— 调用方以为提交成功，<b>静默丢数据</b>。
        /// 这是本库最不能接受的形态，故删除该 catch：失败必须冒泡。
        /// </para>
        /// </summary>
        internal void OnTransactionEnded()
        {
            DbTransaction transaction = DetachTransaction();
            if (transaction == null)
            {
                // 事务已经结束（例如调用方提前收尾）—— 仍要处理推迟删除的临时表。
                CleanupTempTables(true);
                return;
            }

            try
            {
                // 不 catch：提交失败（约束冲突 / 串行化失败 / 死锁受害者 / 连接断开）
                // 必须让调用方知道，否则「以为写成功、实际全回滚」。
                transaction.Commit();
            }
            finally
            {
                transaction.Dispose();
                // 事务已提交 ⇒ 之前被推迟的 DROP 现在可以真正执行了。
                // 注意：这条在提交失败时也会执行，此时表其实已随事务回滚消失，
                // CleanupTempTables 内部的 try/catch 会静默跳过（见其实现）。
                CleanupTempTables(true);
            }
        }

        /// <summary>
        /// <b>提交语义的异步出口（D230）</b> —— 与 <see cref="OnTransactionEnded"/> 逐条对应，
        /// 唯一区别是走 <c>DbTransaction.CommitAsync</c>。
        /// <para>
        /// ★ <b>为什么必须单独有一条</b>：此前 <c>WaahDBLTransaction.CommitAsync()</c> 的
        /// <b>最外层</b>分支直接调同步的 <c>Close(true)</c>，也就是「异步 API 在做同步阻塞提交」。
        /// 内层（保存点）那条早就是 <c>await ExecuteAsync</c> 了，于是同一个方法里
        /// 一层真异步、一层假异步 —— 这类「名为 async 实为 sync」在 IO 密集 / 高并发下会把
        /// 线程池吃光，而且从签名上完全看不出来。
        /// </para>
        /// <para>
        /// <b>CleanupTempTables 仍保持同步</b>：它是收尾清理（通常 0～N 条 DROP），
        /// 且「取消」时半途而废反而会留下残留表；把它异步化收益极小、风险不小。
        /// 「提交」这一步才是真正等网络的地方，异步化的价值都在那里。
        /// </para>
        /// <para>
        /// ⚠️ 与同步版同一条铁律：<b>失败必须冒泡</b>（D228），不 catch。
        /// </para>
        /// </summary>
        /// <param name="cancellationToken">取消令牌（透传给驱动）。</param>
        internal async System.Threading.Tasks.Task OnTransactionEndedAsync(
            System.Threading.CancellationToken cancellationToken)
        {
            DbTransaction transaction = DetachTransaction();
            if (transaction == null)
            {
                CleanupTempTables(true);
                return;
            }

            try
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                transaction.Dispose();
                CleanupTempTables(true);
            }
        }

        /// <summary>
        /// 收尾 ADO.NET 事务（回滚语义）。语义与 <see cref="OnTransactionEnded"/> 对称，
        /// 区别是用 <c>Rollback()</c> 而不是 <c>Commit()</c>。
        /// <para>
        /// ★ <b>D228：同样不吞异常</b>。原先是 <c>catch (InvalidOperationException) { }</c>
        /// （理由是「驱动已无活动事务时不二次发难」）。但那条兜底同样来自 P24 之前，
        /// 而现在它会把「连接已断 / 事务已被异常终止」这类<b>真失败</b>一起吞掉。
        /// 显式调 <c>Rollback()</c> 的调用方应当知道回滚没成功；
        /// <c>Dispose()</c> 那条路径本来就有自己的 try/catch 兜底（见
        /// <c>WaahDBLTransaction.Dispose</c>），所以不会因为这里不吞而让「用完没提交」变得危险。
        /// </para>
        /// </summary>
        internal void OnTransactionAborted()
        {
            DbTransaction transaction = DetachTransaction();
            if (transaction == null)
            {
                CleanupTempTables(true);
                return;
            }

            try
            {
                transaction.Rollback();
            }
            finally
            {
                transaction.Dispose();
                // 事务已回滚 ⇒ 推迟的 DROP 现在可以执行（表还在，正好删掉）。
                CleanupTempTables(true);
            }
        }

        /// <summary>
        /// <b>回滚语义的异步出口（D230）</b>：与 <see cref="OnTransactionAborted"/> 逐条对应，
        /// 走 <c>DbTransaction.RollbackAsync</c>。理由见 <see cref="OnTransactionEndedAsync"/>。
        /// </summary>
        /// <param name="cancellationToken">取消令牌（透传给驱动）。</param>
        internal async System.Threading.Tasks.Task OnTransactionAbortedAsync(
            System.Threading.CancellationToken cancellationToken)
        {
            DbTransaction transaction = DetachTransaction();
            if (transaction == null)
            {
                CleanupTempTables(true);
                return;
            }

            try
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                transaction.Dispose();
                CleanupTempTables(true);
            }
        }

        /// <summary>
        /// 把 <c>_transaction</c> 从上下文上<b>摘下来</b>并返回（没有则 null）。
        /// <para>
        /// 摘链必须先做：即使后面的 Commit/Rollback 抛异常，<see cref="Dispose"/> 也不会
        /// 对同一个事务再收尾一次（否则驱动会发第二条 ROLLBACK —— SQLite 实测
        /// <c>cannot rollback - no transaction is active</c>）。
        /// 四个收尾出口（提交/回滚 × 同步/异步）共用这一处，避免「四份摘链逻辑各写一遍」。
        /// </para>
        /// </summary>
        private DbTransaction DetachTransaction()
        {
            _activeTransaction = null;
            _txState = null;

            DbTransaction transaction = _transaction;
            _transaction = null;
            return transaction;
        }

        /// <summary>
        /// 释放上下文与其持有的连接。
        /// <para>
        /// ★ <b>P23</b>：<c>_transaction</c> 的 <c>Dispose()</c> <b>不能放在这里</b>。
        /// 收尾 ADO.NET 事务的两条唯一通路是
        /// <see cref="OnTransactionEnded"/> / <see cref="OnTransactionAborted"/>（由
        /// <c>WaahDBLTransaction</c> 在最外层 Commit/Rollback 时调用），
        /// 两者都会把 <c>_transaction</c> 摘成 null；走到这里时它**正常就应该已经是 null**。
        /// </para>
        /// <para>
        /// 保留原先那句 `_transaction.Dispose()` 是错的：显式 Commit/Rollback 之后事务已经收尾，
        /// 再 Dispose 一次会触发驱动内部的 RollbackInternal()，而事务早已不在 ——
        /// SQLite 实测硬报错 <c>cannot rollback - no transaction is active</c>。
        /// 这也正是「把事务收尾权收归一处」的必然结果：清理点多一个，就多一次二次收尾的机会。
        /// </para>
        /// <para>
        /// 万一还有漏网的未提交事务，连接层的 <c>Dispose</c> 会按驱动约定回滚它，
        /// 无需本框架再插一手。
        /// </para>
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            // ★ `_disposed` 必须**最后**才置 true：清理临时表要真的发 SQL，
            //   而 ExecuteSql 开头就 ThrowIfDisposed —— 先置位会把兜底清理变成静默空转
            //   （Oracle / SQLite 实测：表会留下来，因为它们不做会话级自动清理）。

            // ── ① 先把还没结束的事务收掉 ──
            //   必须在删临时表**之前**：Oracle 的 DROP 是 DDL，会隐式提交当前事务 ——
            //   若放任它先跑，用户未提交的 DML 会被静默落库。
            //   主动 Rollback 与「连接 Close 时驱动自动回滚」等价，不改变用户能观察到的结果。
            //
            // ★ <b>必须收的是「整个 ADO.NET 事务」，不是「最内层那一层」</b>（P43）。
            //   原先调的是 <c>_activeTransaction.Rollback()</c> —— 那是<b>深度感知</b>的：
            //   嵌套 3 层时它只 <c>ROLLBACK TO SAVEPOINT sp_2</c>，<b>外层事务仍然活着</b>。
            //   紧接着 <c>CleanupTempTables</c> 要发 DROP（DDL），在 Oracle 上<b>隐式提交</b>
            //   那个还活着的外层事务 ⇒ 用户未提交的 DML 被静默落库。这正是本段开头
            //   「必须在删表前」那条注释想防的事，只是防的方式用错了对象。
            //   直接对 <c>DbTransaction</c> 调 <c>Rollback()</c> 才是「这一整笔都不要了」——
            //   与驱动在连接关闭时的兜底行为逐字等价，也顺带绕开流式读器守卫（那是给用户
            //   主动提交/回滚用的；收尾阶段它只会让回滚<b>做不成</b>）。
            bool transactionSettled = true;

            DbTransaction pending = _transaction;
            if (pending != null)
            {
                transactionSettled = false;

                try
                {
                    pending.Rollback();
                    transactionSettled = true;
                }
                catch
                {
                    // 三种原因：① 已回滚过；② 连接已断（驱动自己在 Close 时还会兜一次）；
                    // ③ 流式读器还开着 ⇒ 驱动拒绝（SQL Server「已有打开的读器」）。
                    // 这里静默是正确的（Dispose 在 finally 里，抛会掩盖原始异常），
                    // 但「回滚没做成」不能就这么算完 —— 见下面 ② 的处置。
                }
                finally
                {
                    try
                    {
                        pending.Dispose();
                    }
                    catch
                    {
                        // 收尾阶段不抛：会掩盖用户真正关心的原始异常。
                    }

                    // 摘链：无论回滚成败，这一笔都不再归本 Context 管。
                    // （用户的 WaahDBLTransaction.Dispose 之后再来收尾时，
                    //  DetachTransaction 会返回 null ⇒ 不会对同一个事务回滚第二次。）
                    _transaction = null;
                    _activeTransaction = null;
                    _txState = null;
                }
            }

            // ── ② 清理临时表（含用户忘了 using、Drop 被推迟、Drop 失败留下的）──
            //   放在关连接之前：这些 DROP 需要连接。每个都吞异常，失败也不影响后续清理。
            //   ★ <b>回滚没做成时一律不清理</b>（P43）：这些 DROP 是 DDL，Oracle 上会隐式提交 ——
            //   在「事务还挂在那里」的前提下发 DDL，等于把用户未提交的 DML 落库，而删表只是善后。
            //   两害相权：宁可漏删一批临时表（其余四家会随会话消失，Oracle 由启动期的
            //   DropOrphanTempTables 兜底），也绝不动用户的数据。
            if (transactionSettled)
            {
                CleanupTempTables(null);
            }

            // ── ③ 本进程不再声称这些表"归自己管" ──
            //   走到这里说明 Context 马上就要消失：无论清理是**失败**了还是**根本没执行**
            //   （回滚失败），都不该继续把它们记在 TempTableTracker 的"活着"名册里 ——
            //   残留清理（DropOrphanTempTables）靠那份名册跳过"自己人"，
            //   而 Oracle 的 GTT 是 <b>schema 持久对象</b>：名册里赖着不走 = 启动期永远清不掉它。
            //   其余四家的表随会话消失，这条只是无害的簿记。
            MarkRemainingTempTablesAsOrphaned();

            _disposed = true;
            _activeTransaction = null;
            _txState = null;

            // 事务句柄在 ① 里已经摘掉并 Dispose 过（P43 起连「嵌套层只回滚一层」的旧写法一起改掉）。
            // 保留这行只是让「走到这里时它必然已经是 null」这件事在代码上显式可见 ——
            // 别再加第二次 Dispose：那会触发驱动内部的 RollbackInternal()，
            // SQLite 实测硬报错 cannot rollback - no transaction is active。
            _transaction = null;

            // ★ 释放所有按连接串缓存的连接（D288）。
            foreach (KeyValuePair<string, RoutedConnectionEntry> pair in _routedConnections)
            {
                try
                {
                    pair.Value.Connection.Dispose();
                }
                catch
                {
                    // 释放失败不打断其余清理（Dispose 在 finally 里，抛会掩盖原始异常）。
                }
            }

            _routedConnections.Clear();
            _routedLru.Clear();

            // 会话引用也要断（P41）：连接马上就要被释放，攥着它只会误导后面的代码。
            _tempTableSession = null;
            _tempTableSessionTarget = null;

            if (_connection != null)
            {
                // ★ 与上面 _routedConnections 的 try/catch 对称（P37 并发审计）：
                //   Dispose 通常在 finally 里，任何抛出都会掩盖原始异常。
                //   实测（SQLite 8 线程共享一个 Context）：驱动的 SqliteConnection.Close()
                //   在"关闭一个已被别的线程 Dispose 过的连接"时抛 NullReferenceException ——
                //   那是驱动内部状态竞争，不是调用方能防的，只能在这里吞掉。
                try
                {
                    _connection.Dispose();
                }
                catch
                {
                    // 释放失败不打断清理。
                }

                _connection = null;
            }
        }

        /// <summary>
        /// <b>这条 SQL 是否引用了本 Context 下还活着的临时表</b>（P38）。
        /// <para>
        /// <b>为什么按文本判、而不是按各 builder 传的标志位</b>：标志位要在 19 个渲染出口
        /// 各自传递，已经漏过 4 处（<c>Any()</c> / 流式读 / 派生表内层 / CTE 体内）。
        /// 而「引用临时表」这件事在<b>产物文本</b>里必然可见 —— 无论表名出现在顶层 FROM、
        /// JOIN 右表、派生表、WHERE 子查询还是 CTE 体内。放在 <c>CreateCommand</c>
        /// （所有执行路径的唯一收口）判一次，就不会再有第 5 处。
        /// </para>
        /// <para>
        /// <b>取的是「还活着」的表</b>：<c>Drop()</c> 会从登记册移除，所以临时表释放之后
        /// 同名查询不再被钉在主库（MySQL / PG / SQLite 上临时表是<b>遮蔽</b>同名实体表的，
        /// 释放后同一个名字就该落回业务表、正常走副本）。
        /// </para>
        /// <para>
        /// <b>匹配偏宽</b>（忽略大小写、只判标识符边界）：误判为「有」只是多走一次主库，
        /// 误判为「没有」才是静默错 —— 见 <see cref="SqlIdentifierMention"/> 的方向性说明。
        /// 极端情形（临时表与实体表同名，且该实体表在<b>另一个 schema</b>）会过度走主库：
        /// 那是性能上的保守，不是正确性问题。
        /// </para>
        /// </summary>
        /// <param name="sql">即将发出的 SQL 文本。</param>
        /// <returns>是否引用了活着的临时表。</returns>
        private bool ReferencesTempTable(string sql)
        {
            if (string.IsNullOrEmpty(sql) || _tempTableNames.Count == 0)
            {
                return false;
            }

            foreach (string name in _tempTableNames)
            {
                if (SqlIdentifierMention.Appears(sql, name))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// <b>登记一个临时表名</b>（建表 <b>之前</b>调，P41）。
        /// <para>
        /// 顺序要紧：DDL 文本里已经出现"新表还没建、但它必须落在这个会话里"这件事 ——
        /// 名字先登记，<c>CREATE TABLE tmp_2</c> 才会被判成"要临时表会话"，
        /// 从而落在<b>已有临时表的那条连接</b>上，而不是当前 route 的写主。
        /// </para>
        /// </summary>
        /// <param name="mappedName">方言映射后的真实表名。</param>
        internal bool RegisterTempTableName(string mappedName)
        {
            if (string.IsNullOrEmpty(mappedName))
            {
                return false;
            }

            bool added;

            lock (_tempTableNames)
            {
                added = _tempTableNames.Add(mappedName);
            }

            // ⚠️ 这里**不**清"失效名单"（P41-c）：登记发生在建表**之前**，
            //   而这次建表完全可能失败。一登记就清，等于让旧会话的名字提前解禁 ——
            //   语句会落到新会话/同名业务表上。清只能发生在建表**成功**之后
            //   （见 ExecuteTempTableDdl）。

            // ★ <b>返回"是不是本次新加的"</b>（P41-b）：建表失败时只能撤销<b>自己</b>登记的那条。
            //   同名重复创建（第二次 CREATE 必然失败）时名字本来就在册 ——
            //   无条件撤销会把<b>第一张成功的表</b>的名字删掉，
            //   于是它之后不再被识别成"临时表"，查询落到副本上报表不存在。
            return added;
        }

        /// <summary>撤销名字登记（建表失败时调，避免它永远占一个"活表"位）。</summary>
        /// <param name="mappedName">方言映射后的真实表名。</param>
        internal void UnregisterTempTableName(string mappedName)
        {
            if (string.IsNullOrEmpty(mappedName))
            {
                return;
            }

            lock (_tempTableNames)
            {
                _tempTableNames.Remove(mappedName);
            }

            ReleaseTempTableSessionIfIdle();
        }

        /// <summary>
        /// <b>最后一张临时表消失后，把「会话钉子」拆掉</b>（P41-b）。
        /// <para>
        /// <b>为什么必须拆</b>：<c>_tempTableSession</c> 一旦留着，<c>BeginTransaction</c> 会认为
        /// "还有临时表"，把事务开在那条<b>旧连接</b>上 —— 而这条连接很可能属于<b>另一个库</b>
        /// （多租户下就是另一个租户）。于是后续普通业务 DML 全部写进旧库：
        /// 这不是"临时表不准"，是<b>数据写错地方</b>，本库最不能接受的一类错。
        /// </para>
        /// <para>
        /// 判据是「对象表与名字表都空了」：两者在正常路径上同生共死，
        /// 但建表失败窗口里可能只剩名字（那种情况下会话还要留着，下一次 CREATE 得落在同一会话）。
        /// </para>
        /// </summary>
        private void ReleaseTempTableSessionIfIdle()
        {
            if (!_tempTables.IsEmpty)
            {
                return;
            }

            lock (_tempTableNames)
            {
                if (_tempTableNames.Count > 0)
                {
                    return;
                }
            }

            _tempTableSession = null;
            _tempTableSessionTarget = null;
        }

        /// <summary>
        /// 执行一条临时表 DDL，并把「持有临时表的会话」钉在这条连接上（P41）。
        /// <para>
        /// <b>为什么必须在这里钉</b>：只有 <c>DbCommand.Connection</c> 能准确回答
        /// 「这条 CREATE 到底落在哪条连接上」。事后再调 <c>GetOpenConnection()</c> 去猜，
        /// 猜到的可能是另一条（路由/缓存刚变过），于是钉错对象 —— 那比不钉更糟。
        /// </para>
        /// </summary>
        /// <param name="sql">建表 / 建索引 DDL。</param>
        /// <param name="mappedName">
        /// 本 DDL 建的<b>临时表名</b>（可空）。给了就表示"这张表真的存在了"——
        /// 成功后把它从失效名单里摘掉：同名重建是用户从「会话丢失」里恢复的唯一正当途径。
        /// </param>
        internal void ExecuteTempTableDdl(string sql, string mappedName = null)
        {
            // allowLostTempNames: 重建同名表时，这条 CREATE 的文本里就是失效名单里的名字。
            using (DbCommand command = CreateCommand(
                sql, null, CommandType.Text, SqlStatementKind.Ddl, true))
            {
                command.ExecuteNonQuery();

                if (command.Connection != null)
                {
                    _tempTableSession = command.Connection;
                    _tempTableSessionTarget = _currentTargetName;
                }

                if (!string.IsNullOrEmpty(mappedName))
                {
                    lock (_tempTableNames)
                    {
                        _lostTempTableNames.Remove(mappedName);
                    }
                }
            }
        }

        /// <summary>
        /// <b>临时表会话丢失</b>：连接被关闭 / 被换成新连接（P41）。
        /// <para>
        /// 临时表随会话消失，本 Context 里所有活着的临时表对象立刻失效 ——
        /// 这是"如实失败"：留着它们在，用户会拿着一个指向<b>旧会话</b>的表位去查新连接，
        /// 得到「表不存在」（MySQL / PG / SQLite 上更糟：同名实体表会顶上来，静默读写错表）。
        /// </para>
        /// <para>
        /// ★ 表名<b>不撤、而是搬进 <see cref="_lostTempTableNames"/></b>（P41-c）：
        /// 一是保住"这些语句碰的是临时表"这个事实（否则语句会静默按当前 route 发出去）；
        /// 二是让"活表名册"能干净地变空 —— 失效的表对象 <c>_dropped = true</c>，
        /// <c>Drop()</c> 从此提前返回、<b>谁也删不掉它的名字</b>；
        /// 名字若留在活表名册里，「最后一张表释放后拆钉」就永远不会发生，
        /// 于是事务会被一直钉在这条旧连接上（= 普通业务数据写进旧库）。
        /// </para>
        /// </summary>
        private void InvalidateTempTableSession()
        {
            _tempTableSession = null;
            _tempTableSessionTarget = null;

            // 活表名册整体搬进失效名单（同一个锁里做，避免和并发的登记/注销交错）
            lock (_tempTableNames)
            {
                foreach (string name in _tempTableNames)
                {
                    _lostTempTableNames.Add(name);
                }

                _tempTableNames.Clear();
            }

            if (_tempTables.IsEmpty)
            {
                return;
            }

            ITempTableCleanup[] snapshot = new ITempTableCleanup[_tempTables.Count];
            _tempTables.Keys.CopyTo(snapshot, 0);
            _tempTables.Clear();

            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    snapshot[i].OnSessionLost();
                }
                catch
                {
                    // 标记失败不影响"会话已经没了"这个事实；清理路径一律吞异常。
                }
            }
        }

        /// <summary>
        /// <b>这条 SQL 是否引用了「属于已丢失会话」的临时表</b>（P41-c）—— 引用即拒绝。
        /// <para>
        /// 拒绝而不是"按当前 route 发出去"：那个名字在本会话里<b>不存在</b>了，
        /// 发出去只有两种下场 —— 报「表不存在」（还算好），或者命中同名的<b>业务表</b>
        /// （静默读写错数据，本库最不能接受的那种）。
        /// </para>
        /// <para>
        /// ★ <b>必须遍历完所有失效名，不能在第一个命中的名字上早退</b>（P42）：
        /// 一条语句可能同时提到两个失效名，其中一个是<b>显式声明过的物理表</b>（放行）、另一个不是。
        /// 早退会让"先扫到谁"决定放不放行 —— 同一句话两种结果。
        /// </para>
        /// </summary>
        /// <param name="sql">即将发出的 SQL。</param>
        /// <param name="explicitPhysicalNames">本语句显式声明的物理表名（null = 没有）。</param>
        /// <param name="mappedName">命中的、<b>且不允许放行</b>的失效表名。</param>
        /// <returns>是否命中。</returns>
        private bool ReferencesLostTempTable(
            string sql, IList<string> explicitPhysicalNames, out string mappedName)
        {
            mappedName = null;

            if (string.IsNullOrEmpty(sql) || _lostTempTableNames.Count == 0)
            {
                return false;
            }

            foreach (string name in _lostTempTableNames)
            {
                if (!SqlIdentifierMention.Appears(sql, name))
                {
                    continue;
                }

                if (IsExplicitlyPhysical(name, explicitPhysicalNames))
                {
                    continue;   // 显式声明过：这条语句指的是那个名字的物理表
                }

                mappedName = name;
                return true;
            }

            return false;
        }

        /// <summary>这个名字是否被本语句<b>显式声明</b>为物理表（<c>db.Table(名)</c> / 分表覆盖）。</summary>
        /// <param name="name">失效名单里的名字。</param>
        /// <param name="explicitPhysicalNames">本语句显式声明的物理表名（null = 没有）。</param>
        /// <returns>true = 放行。</returns>
        private static bool IsExplicitlyPhysical(string name, IList<string> explicitPhysicalNames)
        {
            if (explicitPhysicalNames == null)
            {
                return false;
            }

            for (int i = 0; i < explicitPhysicalNames.Count; i++)
            {
                if (string.Equals(explicitPhysicalNames[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// <b>名字在册、但会话已经不在了 ⇒ 当场把名字搬进失效名单</b>（P41-c）。
        /// <para>
        /// <b>为什么要在这里做</b>：失效原本只发生在 <see cref="EnsureConnection"/> 里（拿到连接时才检查）。
        /// 那时语句已经决定要发了 —— 名字还是"活"的，<see cref="EnsureNoLostTempTableReference"/>
        /// 拦不到它，于是这条语句会落到<b>新会话</b>上（表不存在，或命中同名业务表）。
        /// 先在 <c>CreateCommand</c> 把状态推进到位，拒绝才能发生在执行之前。
        /// </para>
        /// </summary>
        /// <param name="sql">即将发出的 SQL。</param>
        private void InvalidateTempSessionIfDead(string sql)
        {
            if (_tempTableSession == null)
            {
                return;   // 从没建过 / 已经失效过 —— 没东西可失效
            }

            if (ReadStateSafe(_tempTableSession) == ConnectionState.Open)
            {
                return;
            }

            if (!ReferencesTempTable(sql))
            {
                return;   // 这条语句根本不碰临时表：留给真正碰表的那条去触发
            }

            InvalidateTempTableSession();
        }

        /// <summary>引用失效会话的临时表 ⇒ 构建期（执行前）显式拒绝。</summary>
        /// <param name="sql">即将发出的 SQL。</param>
        /// <param name="explicitPhysicalNames">
        /// 本语句<b>显式声明</b>的物理表名（<c>db.Table("t")</c> / 分表覆盖），null = 没有。
        /// <para>
        /// 这些名字<b>不受</b>失效名单约束：用户说的是"我要物理表 t"，而那张临时表已经随会话消失 ——
        /// 拦住它等于把用户永久锁死（同名业务表再也查不了，改成 <c>db.Table</c> 也一样，
        /// 因为拦截按文本判、而 <c>db.Table</c> 渲染出的文本里同样是这个名字）。
        /// </para>
        /// </param>
        private void EnsureNoLostTempTableReference(string sql, IList<string> explicitPhysicalNames = null)
        {
            string name;
            if (!ReferencesLostTempTable(sql, explicitPhysicalNames, out name))
            {
                return;
            }

            throw new InvalidOperationException(
                "临时表 " + name + " 属于一个<b>已经丢失的会话</b>（连接被关闭或换成了新连接），"
                + "这张表已随会话消失。本库不会把这条语句发到新会话上：那样只会得到一句「表不存在」，"
                + "更糟的是目标库若有同名业务表，会<b>静默读写错数据</b>。"
                + "两条出路：① 重建这张临时表（同一个名字重建即可，重建成功后本条限制自动解除）；"
                + "② 如果要查的是业务表，请用 db.Table(表名) 明确指定（那是<b>显式声明</b>，"
                + "不受本条限制）。");
        }

        /// <summary>
        /// <b>把「本语句显式声明的物理表名」挂到渲染产物上</b>（P42）。
        /// <para>
        /// <b>为什么需要这一趟遍历</b>：<c>db.Table("t")</c> 与临时表渲染出的 SQL 文本
        /// <b>逐字相同</b>，而「失效临时表名」的拦截只能在文本层做（<see cref="CreateCommand(RenderedSql, SqlStatementKind, RouteOverride, bool)"/>
        /// 是唯一收口）。名字是否"显式声明"这件事，只有在<b>节点</b>上还看得见 ——
        /// 所以在这里从节点收集一次，随产物一起交给守卫。
        /// </para>
        /// <para>
        /// ★ <b>没有失效临时表名时直接返回</b>（<c>_lostTempTableNames.Count == 0</c>）：
        /// 正常路径不遍历、不分配 —— 这条守卫只在"会话已经丢过"的病态情形下才有活干。
        /// </para>
        /// </summary>
        /// <param name="rendered">渲染产物（会被写入 <see cref="Dialect.RenderedSql.ExplicitPhysicalNames"/>）。</param>
        /// <param name="node">语句根节点。</param>
        internal void AttachExplicitPhysicalNames(Dialect.RenderedSql rendered, SqlNode.SqlNodeBase node)
        {
            if (rendered == null || node == null)
            {
                return;
            }

            if (_lostTempTableNames.Count == 0)
            {
                return;
            }

            List<string> names = null;
            CollectExplicitPhysicalNames(node, ref names);
            rendered.ExplicitPhysicalNames = names;
        }

        /// <summary>
        /// 深度优先收集节点树里「显式声明过的物理表名」（<see cref="FromNode.ExplicitPhysicalName"/>）。
        /// </summary>
        /// <param name="node">子树根（可为 null）。</param>
        /// <param name="names">收集结果（惰性创建；null = 还没命中过）。</param>
        private static void CollectExplicitPhysicalNames(SqlNode.SqlNodeBase node, ref List<string> names)
        {
            if (node == null)
            {
                return;
            }

            SqlNode.FromNode from = node as SqlNode.FromNode;

            if (from != null)
            {
                AppendExplicitPhysicalName(from.ExplicitPhysicalName, ref names);

                if (from.DeclaredTables != null)
                {
                    for (int i = 0; i < from.DeclaredTables.Count; i++)
                    {
                        AppendExplicitPhysicalName(from.DeclaredTables[i].ExplicitPhysicalName, ref names);
                    }
                }
            }

            foreach (SqlNode.SqlNodeBase child in node.GetChildren())
            {
                CollectExplicitPhysicalNames(child, ref names);
            }
        }

        /// <summary>把非空的显式物理表名收进列表（去重，惰性建表）。</summary>
        /// <param name="name">候选名（null / 空 = 跳过）。</param>
        /// <param name="names">收集结果。</param>
        private static void AppendExplicitPhysicalName(string name, ref List<string> names)
        {
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            if (names == null)
            {
                names = new List<string>(2);
            }

            for (int i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            names.Add(name);
        }

        /// <summary>
        /// 把临时表登记进兜底名单（由 <c>TempTable&lt;T&gt;.Create()</c> 调用）。
        /// </summary>
        /// <param name="table">临时表。</param>
        internal void RegisterTempTable(ITempTableCleanup table)
        {
            if (table == null)
            {
                return;
            }

            _tempTables.TryAdd(table, 0);
            RegisterTempTableName(table.MappedName);
        }

        /// <summary>DROP 成功后从兜底名单移除。</summary>
        /// <param name="table">临时表。</param>
        internal void UnregisterTempTable(ITempTableCleanup table)
        {
            if (table == null)
            {
                return;
            }

            byte ignored;
            _tempTables.TryRemove(table, out ignored);
            UnregisterTempTableName(table.MappedName);   // 内部会在"没表了"时拆钉子
        }

        /// <summary>
        /// 清理登记过的临时表。
        /// <para>
        /// <paramref name="onlyDeferred"/> 为 <c>true</c> 时只清理「被推迟」的那批
        /// （事务结束时调用，避免把用户还在用的表删掉）；
        /// 为 <c>false</c>（Context 释放）时清理<b>全部</b>。
        /// </para>
        /// <para>倒序遍历：后建的表先删，万一将来支持表间依赖也不会删出问题。</para>
        /// </summary>
        /// <param name="onlyDeferred">是否只清理被推迟删除的表；null = 全部。</param>
        private void CleanupTempTables(bool? onlyDeferred)
        {
            // 先取快照：清理会真的执行 DROP（可能慢），遍历期间不应持有任何集合结构。
            ITempTableCleanup[] snapshot = new ITempTableCleanup[_tempTables.Count];
            _tempTables.Keys.CopyTo(snapshot, 0);

            for (int i = snapshot.Length - 1; i >= 0; i--)
            {
                ITempTableCleanup table = snapshot[i];

                if (onlyDeferred == true && !table.HasDeferredDrop)
                {
                    continue;
                }

                bool gone = table.CleanupBeforeContextDispose();

                // ★ <b>只有"表确实不在了"才摘出兜底名单</b>（P43）。
                //   原先是"成功会自己 Unregister；失败也移除，避免下次重复尝试同一个坏对象" ——
                //   前半句对，后半句的动机（避免重复尝试）代价太大：连接<b>瞬断</b>造成的失败
                //   被当成永久失败，这张表再也不会被重试（下一次事务结束 / Context 释放都不会）。
                //   其余四家的临时表随会话消失，漏一次无所谓；<b>Oracle 的 GTT 是 schema 持久对象</b>，
                //   漏一次就是库里一个永久 TMP_ 垃圾表 —— 长期运行的 MES 会持续攒。
                //   留着重试的代价只是"下次再发一条 DROP"，而 DROP 本来就幂等。
                if (gone)
                {
                    UnregisterTempTable(table);
                }
            }
        }

        /// <summary>
        /// Context 销毁前的最后一步簿记：把<b>还没删掉</b>的临时表从「本进程活着」名册里摘掉（P43）。
        /// <para>
        /// <b>为什么必须做</b>：<c>DropOrphanTempTables</c> 用 <see cref="TempTableTracker.IsAlive"/>
        /// 跳过「自己的表」（防止把正在用的表当残留删掉）。而 Oracle 的 GTT 是<b>schema 里的持久对象</b>：
        /// 清理失败（连接瞬断 / 权限）后若名字继续留在名册里，启动期扫描会一直跳过它 ——
        /// 结果是库里永久累积 <c>TMP_</c> 垃圾表，而唯一的回收手段失效了。
        /// </para>
        /// <para>
        /// 摘掉是安全的：名册的语义是「本进程<b>还活着、可能正在用</b>的表」，
        /// 而 Context 销毁后没有任何代码会再用这张表（对象本身也一起失效）。
        /// </para>
        /// </summary>
        private void MarkRemainingTempTablesAsOrphaned()
        {
            if (_tempTables.IsEmpty)
            {
                return;
            }

            foreach (KeyValuePair<ITempTableCleanup, byte> pair in _tempTables)
            {
                try
                {
                    TempTableTracker.MarkDropped(pair.Key.MappedName);
                }
                catch
                {
                    // 簿记失败不打断释放（Dispose 在 finally 里，抛会掩盖原始异常）。
                }
            }
        }

        /// <param name="action">
        /// 被拒绝的<b>动作</b>（传给 <see cref="EnsureNoOpenReader"/> 用于报文）。
        /// </param>
        /// <param name="kind">语句意图：<c>Read</c> 可走只读副本，其余一律写主。</param>
        /// <param name="routeOverride">单条语句的显式覆盖（优先于策略默认判定，事务内无效）。</param>
        /// <param name="requirePrimary">是否强制主库（临时表专用；优先于策略与覆盖）。</param>
        private DbConnection EnsureConnection(
            string action = null, SqlCommandKind kind = SqlCommandKind.Write,
            RouteOverride routeOverride = null, bool requirePrimary = false)
        {
            // ★ <b>流式读器守卫的唯一挂载点</b>（D244）：本方法是「拿到连接」的所有路径的收口。
            //   D236 → D241 → D242 → D243 的教训：守卫分散在多处时，每补一处又发现新的一组。
            EnsureNoOpenReader(action);

            // ★ <b>临时表会话（P41）</b>：碰临时表的语句只能走「建表时那条连接」。
            //   之前这里是走「当前 route 的写主」—— 于是 SetRoute 之后同一条语句落到另一个库，
            //   表不存在；那个库若有同名表，就是静默读写错数据。
            //   会话是"这条连接"，不是"主库"这个角色 —— 角色的指向会变，会话不会。
            if (requirePrimary)
            {
                if (_tempTableSession != null)
                {
                    ConnectionState sessionState = ReadStateSafe(_tempTableSession);

                    if (sessionState != ConnectionState.Open)
                    {
                        // 会话已经断了：如实失败（下面统一报原因）。
                        InvalidateTempTableSession();
                    }
                    else
                    {
                        _currentTargetName = _tempTableSessionTarget;
                        return _tempTableSession;
                    }
                }

                // 走到这里说明"名字在册、但会话没了"，且刚才的失效处理已把名字搬进
                // 失效名单 —— 语句级别的拦截在 CreateCommand 里按名字做
                // （EnsureNoLostTempTableReference）。这里不再用全局布尔判断：
                // 那个做法会让"建了新表"与"旧表仍失效"互相打架（P41-c）。
            }

            // ★ <b>决策与执行分离</b>（P36 问题 3）：
            //   PlanConnection 是纯函数（6 级优先级全在里面，可单测）；
            //   Materialize 才碰连接（建 / 复用 / 僵尸自愈 / 降级）。
            ConnectionPlan plan = PlanConnection(kind, routeOverride, requirePrimary);

            _currentTargetName = plan.TargetName;

            return Materialize(plan, action);
        }

        /// <summary>
        /// <b>6 级优先级（纯函数）</b>（D288）—— 只决定"用哪条连接"，不做任何 IO。
        /// <para>
        /// 顺序<b>不可调换</b>，每一级都有理由：
        /// <list type="number">
        /// <item><b>事务内</b> → 事务绑定的连接（跨连接事务不存在；且事务内的读必须读到自己的写）</item>
        /// <item><b>临时表</b> → 写主（会话级对象，走副本会表不存在；<b>硬约束，连 UseSlaver 也不能覆盖</b>）</item>
        /// <item><b>显式覆盖</b> → UseMaster / UseSlaver</item>
        /// <item><b>路由策略</b> → 开发者定义的集群选择</item>
        /// <item><b>读连接串</b> → 最简单的 1 主 1 从</item>
        /// <item><b>单库</b> → ConnectionString（旧行为）</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="kind">语句意图。</param>
        /// <param name="routeOverride">单条语句的覆盖（null = 无）。</param>
        /// <param name="requirePrimary">是否强制主库（临时表）。</param>
        internal ConnectionPlan PlanConnection(
            SqlCommandKind kind, RouteOverride routeOverride, bool requirePrimary)
        {
            // ① 事务内 → 已绑定
            if (HasOpenTransaction && _connection != null)
            {
                return ConnectionPlan.Attached(_currentTargetName);
            }

            // ② 临时表 → 写主（无视 override）
            if (requirePrimary)
            {
                return PlanDefault(SqlCommandKind.Write);
            }

            // ③ 显式覆盖
            if (routeOverride != null)
            {
                return PlanOverride(routeOverride);
            }

            // ④⑤⑥ 策略 / 读串 / 单库
            return PlanDefault(kind);
        }

        /// <summary>策略 → 读串 → 单库（后两级由 <see cref="PlanDefault"/> 依次尝试）。</summary>
        private ConnectionPlan PlanDefault(SqlCommandKind kind)
        {
            // ④ 配了策略
            if (_options.RoutingPolicy != null)
            {
                // ★ 事务内的语句不走到这里（第 ① 级已按事务连接短路），所以 RouteRequest
                //   不再携带"是否在事务内"—— 那个字段恒为 false，P40 已删除。
                RouteDecision decision = _options.RoutingPolicy.Resolve(
                    new RouteRequest(kind), _routeScope);

                // 没设过路由上下文 → 按 OnUnrouted 决定行为（D288）。
                if (decision == null)
                {
                    if (_options.OnUnrouted == UnroutedBehavior.Throw)
                    {
                        throw new InvalidOperationException(
                            "分库模式（OnUnrouted = Throw）下没有设置路由上下文。"
                            + "请先 db.SetRoute(...) —— 分库应用的『忘设路由』等于『A 客户的数据写进默认库』，"
                            + "而 ConnectionString 那个库通常不属于任何客户。"
                            + "如果这是启动期的建表 / 迁移 / 健康检查，请用一个不配 RoutingPolicy 的管理 Context。");
                    }

                    return ConnectionPlan.Routed(_options.ConnectionString, "unrouted", false);
                }

                return ConnectionPlan.Routed(
                    decision.ConnectionString, decision.TargetName, decision.IsReadOnly);
            }

            // ⑤ 没有策略但有读串 → 1 主 1 从
            if (kind == SqlCommandKind.Read
                && !string.IsNullOrEmpty(_options.ReadConnectionString))
            {
                return ConnectionPlan.Routed(_options.ReadConnectionString, "replica", true);
            }

            // ⑥ 单库
            return ConnectionPlan.Attached(null);
        }

        /// <summary>显式覆盖（<c>db.UseMaster()</c> / <c>db.UseSlaver()</c>）的决策。</summary>
        private ConnectionPlan PlanOverride(RouteOverride routeOverride)
        {
            bool wantMaster = routeOverride.Mode == RouteOverride.OverrideMode.Master;
            string readerName = routeOverride.ReaderName;

            if (wantMaster)
            {
                return PlanDefault(SqlCommandKind.Write);
            }

            if (readerName == null)
            {
                return PlanDefault(SqlCommandKind.Read);
            }

            // 指定副本名 —— 必须有策略（"命名副本"是策略的概念）
            if (_options.RoutingPolicy == null)
            {
                throw new InvalidOperationException(
                    "调用了 UseSlaver(「" + readerName + "」)，但没有配置 RoutingPolicy —— "
                    + "没有策略就没有「命名副本」的概念。"
                    + "请改用 UseSlaver()（走 ReadConnectionString），"
                    + "或配置 WaahDBLOptions.RoutingPolicy 并在 WriteCluster 里注册副本名。");
            }

            RouteDecision named = _options.RoutingPolicy.ResolveNamedReader(_routeScope, readerName);
            return ConnectionPlan.Routed(named.ConnectionString, named.TargetName, true);
        }

        /// <summary>把决策落地：<c>Attached</c> 用 <c>_connection</c>，<c>Routed</c> 用按串缓存。</summary>
        private DbConnection Materialize(ConnectionPlan plan, string action)
        {
            if (plan.Kind == ConnectionPlan.PlanKind.Routed)
            {
                return EnsureRoutedConnection(plan.ConnectionString, action, plan.IsReadOnly);
            }

            return EnsureAttachedConnection(action);
        }

        /// <summary>
        /// <b><c>_connection</c> 槽位</b>（事务连接 / 单库）—— 含 E3 僵尸自愈。
        /// </summary>
        private DbConnection EnsureAttachedConnection(string action)
        {
            if (_connection != null)
            {
                ConnectionState state = ReadConnectionState();

                if (state == ConnectionState.Open)
                {
                    return _connection;
                }

                // ★ E3：连接可能已经「僵尸化」—— 驱动因致命错误把它关掉了，但字段还在。
                //   只自愈「Closed 且无事务」这一种：
                //   · Broken 不碰（语义模糊，自动重建可能掩盖"连接被污染"）
                //   · 有事务不碰（事务绑在旧连接上，换新连接接不回来）
                if (state != ConnectionState.Closed || HasOpenTransaction)
                {
                    return _connection;
                }

                // ★ 僵尸自愈释放的若正是临时表会话 ⇒ 表随会话消失（P41）。
                if (ReferenceEquals(_connection, _tempTableSession))
                {
                    InvalidateTempTableSession();
                }

                _connection.Dispose();
                _connection = null;
            }

            if (_options.ConnectionFactory == null)
            {
                throw new InvalidOperationException(
                    "未配置连接工厂，无法执行查询。"
                    + "ToRendered() 只做渲染、不需要连接；ToList/First/Count/Any 会真的连库。"
                    + "请在 WaahDBLOptions.ConnectionFactory 里给出创建 " + _dialect.Name + " 连接的委托。");
            }

            DbConnection created = _options.ConnectionFactory(_options.ConnectionString);

            // ★ 打开失败必须自己释放：工厂造出来的实例已握有池槽位/非托管句柄。
            try
            {
                created.Open();
            }
            catch
            {
                created.Dispose();
                throw;
            }

            // ★ D164：连接期校验服务端版本（目前只有 SQL Server 声明"需要 2012+"）。
            try
            {
                ServerVersionGuard.Require(created, _dialect);
            }
            catch
            {
                created.Dispose();
                throw;
            }

            _connection = created;
            return _connection;
        }

        /// <summary>
        /// <b>本条查询强制走写主</b>（D288）。
        /// <para>典型用途：<b>写后立即读</b>（副本有复制延迟，可能读不到刚写的数据）。</para>
        /// <code>
        /// db.InsertInto&lt;Order&gt;().Values(o).Execute();
        /// var fresh = db.UseMaster().From&lt;Order&gt;("o").Where(x =&gt; x.Id == o.Id).First();
        /// </code>
        /// <para>事务内调用无效（事务内的语句一律走事务连接）。</para>
        /// </summary>
        public WaahDBLRoute UseMaster()
        {
            return new WaahDBLRoute(this, RouteOverride.Master);
        }

        /// <summary>
        /// <b>本条查询强制走只读副本</b>（D288）—— 明确「接受最终一致」。
        /// <para>没有配副本时（既无策略的 Readers，也无 ReadConnectionString）回写主。</para>
        /// </summary>
        public WaahDBLRoute UseSlaver()
        {
            return new WaahDBLRoute(this, RouteOverride.Slaver);
        }

        /// <summary>
        /// <b>本条查询走指定名称的副本</b>（D288）—— 例如报表固定到专用副本，避免和业务读抢。
        /// <para>
        /// 名字必须与 <c>WriteCluster</c> 里注册的 <see cref="NamedConnection.Name"/> 一致；
        /// 找不到时抛（不静默回落到第一个副本 —— 拼错名字应该立刻发现）。
        /// </para>
        /// </summary>
        /// <param name="readerName">副本名（如 <c>"A从2"</c>）。</param>
        public WaahDBLRoute UseSlaver(string readerName)
        {
            return new WaahDBLRoute(this, RouteOverride.NamedReader(readerName));
        }

        /// <summary>给门面创建一条带覆盖的查询（<c>WaahDBLRoute</c> 专用）。</summary>
        internal IFrom<T> CreateRouteBuilder<T>(string alias, TableSlot slot, RouteOverride routeOverride)
            where T : class
        {
            QueryBuilder<T> builder = slot == null
                ? new QueryBuilder<T>(this, alias)
                : new QueryBuilder<T>(this, slot);

            builder.RouteOverride = routeOverride;
            return builder;
        }



        /// <summary>
        /// <b>按连接串取连接</b>（D288）—— 路由策略 / 读串路径专用。
        /// <para>
        /// 为什么按<b>连接串</b>做 key：配了策略后，连接串有几种完全由策略决定
        /// （可能是 3 个集群 × 每个 1 主 2 从）。"同一个串复用一个连接"是唯一稳定的不变式。
        /// </para>
        /// <para>
        /// 与 <see cref="EnsureConnection"/> 分开的原因：那条路径（单库）已经过大量真库验证，
        /// 不动它就能保证"不启用路由时行为完全一致"。
        /// </para>
        /// </summary>
        /// <param name="connectionString">目标连接串。</param>
        /// <param name="action">动作名（守卫报文用）。</param>
        /// <param name="isRead">是否只读连接（决定失败时是否允许降级写主）。</param>
        private DbConnection EnsureRoutedConnection(string connectionString, string action, bool isRead)
        {
            // 连接串为 null 时不缓存（Dictionary 不接受 null key）：
            // 这是"单元测试用 mock 工厂、不给连接串"的既有用法。
            bool cacheable = connectionString != null;

            DbConnection existing = TryGetRoutedConnection(connectionString);
            if (existing != null)
            {
                ConnectionState state = ReadStateSafe(existing);

                if (state == ConnectionState.Open)
                {
                    return existing;
                }

                if (state != ConnectionState.Closed || HasOpenTransaction)
                {
                    return existing;
                }

                // 已关闭且无事务 → 这条缓存废了，释放后重建（顺带从 LRU 链上摘掉）。
                RemoveRoutedConnection(connectionString, true);
            }

            if (_options.ConnectionFactory == null)
            {
                throw new InvalidOperationException(
                    "未配置连接工厂，无法执行查询。请在 WaahDBLOptions.ConnectionFactory 里给出创建 "
                    + _dialect.Name + " 连接的委托。");
            }

            DbConnection created = null;
            try
            {
                created = _options.ConnectionFactory(connectionString);
                created.Open();
                ServerVersionGuard.Require(created, _dialect);
            }
            catch
            {
                // ★ 半成品必须释放：工厂造出来的实例已握有池槽位/句柄，不 Dispose 就等终结器。
                if (created != null)
                {
                    created.Dispose();
                    created = null;
                }

                // 只读连接失败 → 按配置决定降级写主还是抛。写主失败一律抛（没有更高一级）。
                if (isRead && _options.FallbackToPrimaryOnReadFailure)
                {
                    // 降级到"写主"：有策略时是策略选的写主，没策略时是 ConnectionString。
                    // 用 Write 意图再进一次分发 —— 写主自己失败时 isRead=false，不会再递归。
                    // ★ 这里<b>刻意不传 routeOverride</b>（D326）：带着覆盖会重新解析回同一个副本
                    //   （`UseSlaver()` 的 PlanOverride 恒返回副本）⇒ 无限递归。
                    //   降级的语义就是"忽略原意图、改走写主"，所以丢覆盖是**对的**，别当 bug 修。
                    return EnsureConnection(action, SqlCommandKind.Write);
                }

                throw;
            }

            if (cacheable)
            {
                CacheRoutedConnection(connectionString, created);
            }

            return created;
        }

        /// <summary>取一条缓存的路由连接（命中时把它挪到 LRU 头部）；没有则 null。</summary>
        /// <param name="connectionString">目标连接串；null = 不缓存。</param>
        private DbConnection TryGetRoutedConnection(string connectionString)
        {
            if (connectionString == null)
            {
                return null;
            }

            RoutedConnectionEntry entry;
            if (!_routedConnections.TryGetValue(connectionString, out entry))
            {
                return null;
            }

            // 命中即「最近用过」：摘下来再挂回头部。
            _routedLru.Remove(entry.Node);
            _routedLru.AddFirst(entry.Node);

            return entry.Connection;
        }

        /// <summary>缓存一条新连接；超出 <see cref="WaahDBLOptions.MaxRoutedConnections"/> 就按 LRU 淘汰。</summary>
        /// <param name="connectionString">连接串（非 null）。</param>
        /// <param name="connection">已打开的连接。</param>
        private void CacheRoutedConnection(string connectionString, DbConnection connection)
        {
            int max = _options.MaxRoutedConnections;

            // ★ 先淘汰、后插入：淘汰发生在**新建连接之前**（此刻上一条命令已结束，见类注释），
            //   所以不会掐断在途操作。但"没有在途命令"不等于"这条连接没人要"：
            //   临时表会话与**开着事务的连接**都必须跳过（见 IsEvictionProtected）——
            //   Dispose 一条还有未提交事务的连接，真库上会把它回滚掉。
            //   max <= 0 表示不限制（保持老行为，给需要的人一条退路）。
            while (max > 0 && _routedConnections.Count >= max)
            {
                if (!EvictLeastRecentlyUsedRoutedConnection())
                {
                    break;   // 没有可淘汰的了（全被占用），避免死循环
                }
            }

            RoutedConnectionEntry entry = new RoutedConnectionEntry();
            entry.Connection = connection;
            entry.Node = _routedLru.AddFirst(connectionString);
            _routedConnections[connectionString] = entry;
        }

        /// <summary>淘汰最久没用过的那条路由连接（连驱动连接一起释放）。</summary>
        /// <returns>真的淘汰了一条则为 true。</returns>
        private bool EvictLeastRecentlyUsedRoutedConnection()
        {
            // ★ 从尾往前找第一条**可以**淘汰的；一条都没有就返回 false
            //   （宁可在上限外多留一条，也不动「还有人攥着」的那几条 —— 见 IsEvictionProtected）。
            LinkedListNode<string> node = _routedLru.Last;

            while (node != null)
            {
                RoutedConnectionEntry entry;
                if (_routedConnections.TryGetValue(node.Value, out entry))
                {
                    if (!IsEvictionProtected(entry.Connection))
                    {
                        RemoveRoutedConnection(node.Value, true);
                        return true;
                    }
                }

                node = node.Previous;
            }

            return false;
        }

        /// <summary>
        /// <b>这条路由连接不能被淘汰</b> —— 它还在被本 Context 使用。
        /// <para>
        /// <b>两种占用，两种后果</b>：
        /// <list type="number">
        /// <item><b>临时表会话</b>（P41）：淘汰它 = 悄悄丢掉一整批临时表。会话被 Dispose 后
        /// 表随之消失，而 <c>TempTable</c> 对象还以为自己活着 —— 后续语句要么报表不存在，
        /// 要么在 MySQL / PG / SQLite 上落到<b>同名业务表</b>（静默读写错表）。</item>
        /// <item><b>事务连接</b>：路由模式下事务连接本身就是路由缓存里的一条
        /// （<c>BeginTransaction</c> → 按连接串取连接 → 缓存 → <c>_connection = connection</c>）。
        /// 淘汰它会对一条<b>还有未提交事务</b>的连接执行 <c>Dispose</c>：真库上驱动按约定
        /// <b>回滚</b>该事务 —— 用户的事务被无声回滚，事务内后续语句报「连接已关闭」。
        /// 这不是"性能损失"，是数据丢失。</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>为什么事务那一条现在其实删不到</b>（仍然要写）：事务内所有语句都走
        /// <see cref="PlanConnection"/> 第 ①级（Attached），期间<b>不会新建路由连接</b>，
        /// 而淘汰只发生在新建之前 ⇒ 目前不存在"事务开着却触发淘汰"的时序。
        /// 这里仍然显式保护，是因为那是**路由结构**给出的巧合，不是本方法的契约：
        /// 谁把某条路径改成"事务内也走按串缓存"，这条判断就会是唯一的拦网。
        /// </para>
        /// </summary>
        /// <param name="connection">候选连接。</param>
        /// <returns>true = 不能淘汰。</returns>
        private bool IsEvictionProtected(DbConnection connection)
        {
            if (ReferenceEquals(connection, _tempTableSession))
            {
                return true;
            }

            return HasOpenTransaction && ReferenceEquals(connection, _connection);
        }

        /// <summary>从缓存与 LRU 链上同时移除一条路由连接（可选择性释放）。</summary>
        /// <param name="connectionString">连接串。</param>
        /// <param name="dispose">是否释放底层连接。</param>
        private void RemoveRoutedConnection(string connectionString, bool dispose)
        {
            if (connectionString == null)
            {
                return;
            }

            RoutedConnectionEntry entry;
            if (!_routedConnections.TryGetValue(connectionString, out entry))
            {
                return;
            }

            _routedConnections.Remove(connectionString);
            _routedLru.Remove(entry.Node);

            if (!dispose)
            {
                return;
            }

            // ★ 被释放的正是临时表会话 ⇒ 表随会话消失，必须立刻把对象标失效（P41）。
            //   否则后续查询会拿着旧表位落到新连接上：轻则「表不存在」，
            //   重则同名实体表顶上来、静默读写错表。
            if (ReferenceEquals(entry.Connection, _tempTableSession))
            {
                InvalidateTempTableSession();
            }

            try
            {
                entry.Connection.Dispose();
            }
            catch
            {
                // 释放失败不影响「已从缓存摘掉」这个事实：留着它反而会让下次命中一条坏连接。
            }
        }

        /// <summary>读任意连接的状态；读不到按 Closed 处理。</summary>
        private static ConnectionState ReadStateSafe(DbConnection connection)
        {
            try
            {
                return connection.State;
            }
            catch
            {
                return ConnectionState.Closed;
            }
        }

        /// <summary>
        /// 读连接状态；读不到时按 <see cref="ConnectionState.Closed"/> 处理（E3）。
        /// <para>
        /// 为什么包一层：自愈是<b>防御性</b>代码 —— 如果连 <c>State</c> 都读不到，
        /// 说明这个连接对象本身已经不可用，按「已关闭」走重建比把
        /// <c>ObjectDisposedException</c> 抛给用户更符合意图。
        /// </para>
        /// </summary>
        private ConnectionState ReadConnectionState()
        {
            try
            {
                return _connection.State;
            }
            catch
            {
                return ConnectionState.Closed;
            }
        }

        /// <summary>
        /// 是否有活动事务（E3：有事务时连接不可替换）。
        /// <para>
        /// 两个字段都判：<c>_transaction</c> 是驱动对象、<c>_activeTransaction</c> 是对外包装，
        /// 正常路径同生共死，但收尾中途可能存在只清了一个的瞬间 —— 在这里从严，宁可放过自愈。
        /// </para>
        /// </summary>
        private bool HasOpenTransaction
        {
            get { return _transaction != null || _activeTransaction != null; }
        }

        internal void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException("WaahDBLContext");
            }
        }
    }
}
