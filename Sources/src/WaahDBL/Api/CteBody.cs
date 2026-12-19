using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.Expressions;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// CTE 定义实现（V32）。<b>声明 → 装载 → 追加体</b>，与 SQL 的
    /// <c>WITH 名 AS (体1 UNION ALL 体2 …)</c> 逐段对应。
    /// <code>
    /// CteSet&lt;TreeRow&gt; ctes = db.Ctes&lt;TreeRow&gt;("CTE_TREE");   // ① 声明（行类型在这行给出）
    /// ctes["CTE_TREE"].Body = anchor;                     // ② 装载锚点
    /// ctes["CTE_TREE"].UnionAll(member);                  // ② 追加体（一次 = 一个 UNION ALL）
    /// db.From&lt;TreeRow&gt;(ctes["CTE_TREE", "t"]).ToList();  // ③ 消费
    /// </code>
    /// <para>
    /// <b>为什么不是 <c>db.Cte&lt;T&gt;(名, 首个体)</c></b>：那会把「命名」与「首个定义」挤进一个调用，
    /// 读起来像凭空冒出一个 body；更要紧的是递归自引用时本定义还没构造出来，只能靠
    /// <c>db.Slot(本名, 别名)</c> 这个「看起来像表、其实是 CTE」的逃生舱绕过，违反「定义处一眼看出 SQL 形状」。
    /// 改成声明与装载分离后，集合先存在 ⇒ 自引用直接用 <c>ctes[本名, 别名]</c>，逃生舱不再需要。
    /// </para>
    /// <para>
    /// <b>为什么本类不带泛型</b>：一个定义区里各 CTE 的行类型可以不同
    /// （<c>db.Ctes&lt;LotRow, TreeRow&gt;("CTE_LOT", "CTE_TREE")</c>），而取回定义的索引器
    /// <c>ctes["名"]</c> <b>不能带类型参数</b>（C# 只有方法能）⇒ 返回类型必须固定，
    /// 故只能是非泛型。行类型改由<b>集合的位置泛型实参</b>给出，并在<b>装载那一刻</b>比对
    /// （<see cref="RequireRowType"/>）—— 类型错误照样在跑 SQL 之前拦下，只是从
    /// 编译期挪到了构建期，与本库「构建期否决、不静默降级」的铁律一致。
    /// </para>
    /// </summary>
    public sealed class CteBody
    {
        private readonly WaahDBLContext _context;
        private readonly string _name;

        /// <summary>本定义的行类型（来自 <c>db.Ctes&lt;…&gt;</c> 的位置泛型实参；null = 未指定，不校验）。</summary>
        private readonly Type _rowType;

        private readonly List<SqlNodeBase> _parts;
        private readonly List<SetOperation> _ops;

        /// <summary>是否已装载锚点（V32，见 <see cref="IsLoaded"/>）。</summary>
        private bool _loaded;

        /// <summary>缓存的 CteNode（引用相等是幂等去重的前提，见 <see cref="ToCteNode"/>）。</summary>
        private CteNode _node;

        /// <summary>缓存的自引用判定（null = 待算）；追加体时失效。</summary>
        private bool? _isRecursive;

        /// <summary>
        /// 递归深度上限（D235）；<c>null</c> = 未设置。
        /// 与 <see cref="_node"/> 同步失效：设置后必须重建节点，否则渲染器读到的是旧节点。
        /// </summary>
        private int? _maxRecursion;

        /// <summary>
        /// 构造一个<b>待装载</b>的 CTE 定义（V32）。用户侧入口是
        /// <c>db.Ctes&lt;…&gt;(名…)</c> 的声明表：<c>ctes["名"]</c> 取回本实例，给 <see cref="Body"/> 赋体装载。
        /// </summary>
        /// <param name="context">上下文（取方言名做错误消息）。</param>
        /// <param name="name">CTE 名（非空）。</param>
        /// <param name="rowType">行类型（来自集合的位置泛型实参；null = 不校验）。</param>
        internal CteBody(WaahDBLContext context, string name, Type rowType)
        {
            _context = context;
            _name = name;
            _rowType = rowType;
            _parts = new List<SqlNodeBase>();
            _ops = new List<SetOperation>();
        }

        /// <summary>CTE 名。</summary>
        public string Name
        {
            get { return _name; }
        }

        /// <summary>体序列（≥ 1）。</summary>
        public IList<SqlNodeBase> Parts
        {
            get { return _parts; }
        }

        /// <summary>算子序列（<c>Count == Parts.Count - 1</c>）。</summary>
        public IList<SetOperation> Ops
        {
            get { return _ops; }
        }

        /// <summary>
        /// 是否已装载过首个定义体（V32）。
        /// <para>
        /// <c>false</c> = 已声明、还没装载（<c>ctes["名"].Body = 体</c> 尚未执行）；
        /// <c>true</c> = 已装载。区分这两种状态是必须的：<c>ToCteNode()</c> 对「还没装载」
        /// 与「永远不会装载」的处置不同 —— 前者是使用顺序问题，后者才是定义缺失。
        /// </para>
        /// </summary>
        internal bool IsLoaded
        {
            get { return _loaded; }
        }

        /// <summary>
        /// 是否递归：任一体里引用了<b>本 CTE 自己的名字</b>即为递归。
        /// <para>
        /// 用 <see cref="SqlNodeInspector.ReferencesCte"/> 扫全树（含子查询、JOIN、表达式），
        /// 一条不落地查 —— 漏一处就会漏掉 <c>RECURSIVE</c> 关键字，产出静默错 SQL。
        /// </para>
        /// </summary>
        public bool IsRecursive
        {
            get
            {
                if (!_isRecursive.HasValue)
                {
                    bool found = false;
                    for (int i = 0; i < _parts.Count && !found; i++)
                    {
                        found = SqlNodeInspector.ReferencesCte(_parts[i], _name);
                    }

                    _isRecursive = found;
                }

                return _isRecursive.Value;
            }
        }

        /// <summary>
        /// <b>装载锚点</b>（V32）：<c>ctes["名"].Body = &lt;投影查询&gt;</c> 的落点。
        /// <para>
        /// 逐字对应 SQL 里 <c>WITH 名 AS (体 …)</c> 的<b>第一个体</b>。
        /// 只允许装一次 —— 再装等于「同一名字给两种定义」，取哪个都是错的（构建期否决）。
        /// 追加后续体请走 <see cref="UnionAll"/> 等算子。
        /// </para>
        /// <para>
        /// <b>只写不读</b>：这个属性是「定义的位置」，不是数据 —— 读它没有语义。
        /// 需要拿到体做别的事，请用 <see cref="Parts"/>。
        /// </para>
        /// <para>
        /// <b>为什么收 <c>object</c> 而不是 <c>IProjection&lt;T&gt;</c></b>：<c>ctes["名"]</c> 的
        /// 索引器不能带泛型 ⇒ 本类拿不到 <c>T</c>（见类注释）。类型改由<b>集合的位置泛型实参</b>
        /// 给出，在 <see cref="Combine(SetOperation, object)"/> 里做<b>构建期比对</b>：
        /// 不是本库投影、或行类型不符
        /// ⇒ 当场抛，不等到渲染、更不留给数据库。
        /// </para>
        /// </summary>
        public object Body
        {
            set { LoadFirst(value); }
        }

        /// <summary>
        /// <b>内部</b>装载锚点（V32）：<see cref="Body"/> 的落点。
        /// <para>
        /// 只允许装一次 —— 再装等于「同一名字给两种定义」，取哪个都是错的（构建期否决）。
        /// 追加后续体请走 <see cref="UnionAll"/> 等算子。
        /// </para>
        /// </summary>
        /// <param name="body">锚点投影（必须实现 <see cref="IProjectionNode"/>，即本库构建的投影查询）。</param>
        internal void LoadFirst(object body)
        {
            if (_loaded)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 已经装载过定义了 —— 一个 CTE 只能有一个锚点。"
                    + "追加后续体请用 ctes[\"" + _name + "\"].UnionAll(…)，"
                    + "不要用「再次赋值」表达 UNION ALL。",
                    "CTE",
                    DialectName,
                    null);
            }

            Combine(SetOperation.UnionAll, body, true);
        }

        /// <summary>
        /// <b>设置递归深度上限</b>（D235）—— 对应 SQL Server 的 <c>OPTION (MAXRECURSION n)</c>。
        /// <para>
        /// <b>写法</b>：
        /// <code>
        /// ctes["bom"].Body = …;                       // 锚点
        /// ctes["bom"].UnionAll(…);                    // 递归成员
        /// ctes["bom"].WithMaxRecursion(500);          // OPTION (MAXRECURSION 500)
        /// </code>
        /// </para>
        /// <para>
        /// <b>取值</b>：<c>0</c> = 无上限（SQL Server 自己的约定），否则 <c>1–32767</c>
        /// （超出报「The value … exceeds the allowed maximum of 32767」，真库实测）。
        /// 越界在这里就抛，不留给数据库。
        /// </para>
        /// <para>
        /// ★ <b>三种方言形态，各有不同处置</b>（判据见
        /// <see cref="RecursionDepthLimitForm"/>，五家真库实测于
        /// <c>.probe/recursion-limits.txt</c>）：
        /// <list type="bullet">
        /// <item><b>SQL Server</b>（<c>StatementHint</c>）：记录并在<b>最外层语句</b>尾部渲染
        ///   <c>OPTION (MAXRECURSION n)</c>。默认上限 100，超出会抛
        ///   <c>The maximum recursion 100 has been exhausted</c> —— 这个调用的用途就是抬它。</item>
        /// <item><b>MySQL</b>（<c>SessionOnly</c>）：<b>构建期否决</b>。它的上限是会话变量
        ///   <c>@@cte_max_recursion_depth</c>（默认 1000），<b>没有</b>语句级写法；
        ///   静默忽略会让用户以为已生效，实际仍在 1001 层炸。报文指路
        ///   <c>SET SESSION cte_max_recursion_depth = n</c>。</item>
        /// <item><b>PostgreSQL / Oracle / SQLite</b>（<c>None</c>）：<b>无操作，不抛也不渲染</b>。
        ///   本方言<b>根本没有</b>递归深度上限（实测 1200 层直接通过）⇒ 请求本来就已经满足，
        ///   不存在「降级」。（同一口径见锁提示：不实现 <c>ILockDialect</c> 的方言一律不渲染锁、
        ///   也不抛 —— 省略方向恒为「更安全或不变」。）</item>
        /// </list>
        /// </para>
        /// <para>
        /// ★ <b>一条语句只能有一个值</b>（<c>OPTION</c> 是语句级子句）：同一语句里多个 CTE
        /// 各设不同值时取<b>最大值</b>（最宽松 —— 放松上限不影响结果正确性，只影响
        /// 失控递归的保护强度；取最小值会把别人明确要的深度截掉）。
        /// </para>
        /// </summary>
        /// <param name="maxRecursion">上限；<c>0</c> = 无上限，其余须在 1–32767。</param>
        /// <returns>自身（可链式）。</returns>
        /// <exception cref="ArgumentOutOfRangeException">值不在 0–32767。</exception>
        /// <exception cref="NotSupportedException">
        /// 本方言的递归上限只能按会话设置（MySQL），语句级无法表达。
        /// </exception>
        public CteBody WithMaxRecursion(int maxRecursion)
        {
            // 值域先判：这是 SQL Server 的硬边界（0 = 无上限；1–32767），与方言无关 ——
            // 就算在别的方言上（无操作 / 否决），一个越界值也是调用方写错了。
            if (maxRecursion < 0 || maxRecursion > 32767)
            {
                throw new ArgumentOutOfRangeException(
                    "maxRecursion",
                    maxRecursion,
                    "递归深度上限必须在 0–32767 之间（0 = 无上限）。"
                        + "SQL Server 的 OPTION (MAXRECURSION n) 超过 32767 会报"
                        + "「The value … exceeds the allowed maximum of 32767」，"
                        + "负数则是语法错（Incorrect syntax near '-'）—— 两条都真库实测过。");
            }

            RecursionDepthLimitForm form = _context == null
                ? RecursionDepthLimitForm.StatementHint
                : _context.Dialect.Capabilities.RecursionDepthLimit;

            if (form == RecursionDepthLimitForm.SessionOnly)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 设置了递归深度上限 " + maxRecursion
                        + "，但本方言的递归上限是**会话级**设置，不是语句级选项 —— "
                        + "本库无法在 SQL 里表达它。"
                        + "该方言的上限默认 1000，超出会报"
                        + "「Recursive query aborted after 1001 iterations」。"
                        + "请在同一条连接上执行 SET SESSION cte_max_recursion_depth = " + maxRecursion
                        + "（或更大）后再查，或改用支持 OPTION (MAXRECURSION) 的方言。"
                        + "（MySQL 官方只提供 @@cte_max_recursion_depth 会话变量，没有语句写法。）",
                    FeatureRecursionMaxRecursion,
                    DialectName,
                    null);
            }

            if (form == RecursionDepthLimitForm.None)
            {
                // 本方言无递归深度上限（实测 1200 层通过）⇒ 请求已满足，无操作。
                // 不抛：省略方向是「更宽松」，且这是事实上的等价，不是降级。
                return this;
            }

            _maxRecursion = maxRecursion;

            // 节点已构建时带的是旧值 ⇒ 失效重建（与 Combine 里「体变了两个缓存都失效」同一处理）。
            _node = null;

            return this;
        }

        /// <summary>追加 <c>UNION ALL</c> 体（不去重）。</summary>
        public CteBody UnionAll(object body)
        {
            return Combine(SetOperation.UnionAll, body);
        }

        /// <summary>追加 <c>UNION</c> 体（去重）。</summary>
        public CteBody Union(object body)
        {
            return Combine(SetOperation.Union, body);
        }

        /// <summary>追加 <c>INTERSECT</c> 体（交集）。</summary>
        public CteBody Intersect(object body)
        {
            return Combine(SetOperation.Intersect, body);
        }

        /// <summary>追加 <c>EXCEPT</c> 体（差集；Oracle 渲染成 <c>MINUS</c>）。</summary>
        public CteBody Except(object body)
        {
            return Combine(SetOperation.Except, body);
        }

        /// <summary>转成 <see cref="CteNode"/>（缓存，见接口注释）。</summary>
        public CteNode ToCteNode()
        {
            if (_node == null)
            {
                if (_parts.Count == 0)
                {
                    // V32：区分「还没装载」与「永远不会装载」—— 前者的修法是把体赋进去。
                    throw new NotSupportedException(
                        "CTE \"" + _name + "\" 还没有装载定义体 —— 至少要有一个体（锚点）。"
                        + "请写 ctes[\"" + _name + "\"].Body = <投影查询> 给它装上锚点。",
                        "CTE",
                        DialectName,
                        null);
                }

                // 左结合组装：((b1 OP0 b2) OP1 b3) …，与 SQL 左结合的形状一致，
                // 渲染层（RenderSetOperation）无需任何改动。
                SqlNodeBase body = _parts[0];
                for (int i = 0; i < _ops.Count; i++)
                {
                    body = new SetOperationNode(body, _ops[i], _parts[i + 1]);
                }

                _node = new CteNode(_name, body, IsRecursive);
                _node.MaxRecursion = _maxRecursion;
            }

            return _node;
        }

        private CteBody Combine(SetOperation op, object body)
        {
            return Combine(op, body, false);
        }

        /// <summary>
        /// 入链（V32）：<paramref name="isFirstLoad"/> = true 表示这是装载锚点。
        /// <para>
        /// 锚点不参与列对齐校验（还没有参照物），故 <see cref="RequireColumnAlignment"/> 内部按
        /// <c>_parts.Count == 0</c> 自行跳过 —— 这里只需在成功后翻 <c>_loaded</c>。
        /// </para>
        /// </summary>
        private CteBody Combine(SetOperation op, object body, bool isFirstLoad)
        {
            if (body == null)
            {
                throw new ArgumentNullException(
                    "body",
                    "CTE \"" + _name + "\" 的定义体不能是 null。");
            }

            IProjectionNode node = body as IProjectionNode;
            if (node == null)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 的定义体必须是本库构建的投影查询（"
                    + "即 db.From<…>(…).…Select<…>(…) 的结果）。"
                    + "实际给的是 " + body.GetType().Name + "。"
                    + (isFirstLoad
                        ? "锚点请写成 ctes[\"" + _name + "\"].Body = db.From<…>(…).Select<…>(…)。"
                        : "追加体的右操作数同理。"),
                    "CTE",
                    DialectName,
                    null);
            }

            // 行类型校验（V32）：位置对应的泛型实参必须与体行类型一致。
            RequireRowType(node);

            // ★ 锚点列集守卫（P32）：锚点暴露的列名必须恰好等于行类型暴露的列名。
            //   只查锚点 —— 后续体由 RequireColumnAlignment 逐位与锚点对齐，锚点齐了它们必然都齐。
            RequireAnchorColumns(node.Node);

            // 构建期守卫（V29 §13-G2）：先校验列对齐，再入链。
            // 放在 Add 之前 —— 一旦列错位，这个体根本不该进链。
            RequireColumnAlignment(node.Node, op);

            // ★ 递归 CTE 形状守卫（V41 · R1/R2/R3）：三条「构建期放行、执行期必错」的形态。
            //   放在列对齐**之后** —— 列错位是更硬的形态（两个体根本不是同一张结果表），
            //   既有用例把那条防线锁在 Feature = "CTE 列对齐"，形状守卫不该抢在它前面报。
            RequireRecursiveShape(node.Node, op);

            // ★ V53（甲档 · 非顶层轴的 **CTE 定义体** 落点）：CTE 定义体是**非顶层** SELECT ——
            //   Oracle 官方「You can specify this clause only in a top-level SELECT statement,
            //   not in subqueries.」。PG / MySQL 官方反而明文允许（PG 甚至**推荐**把锁写在
            //   CTE 里：WITH 外的锁不会下沉进 WITH），故本行在四家都不触发的可能性很大，
            //   只有 Oracle 会拦。
            //   放在**最后**：前面三条既有防线（行类型 / 列对齐 / 递归形状）都有已锁定的
            //   Feature 断言，锁这条不该抢在它们前面报。
            LockScopeGuard.EnsureNoLockInSubquery(
                node.Node,
                _context.Dialect,
                "CTE \"" + _name + "\" 的定义体（第 " + (_parts.Count + 1) + " 个体）");

            _parts.Add(node.Node);
            if (!isFirstLoad)
            {
                _ops.Add(op);
            }
            else
            {
                _loaded = true;
            }

            // 体变了，两个缓存都失效。
            _node = null;
            _isRecursive = null;

            return this;
        }

        /// <summary>
        /// <b>行类型守卫</b>（V32）：<c>db.Ctes&lt;…&gt;(名…)</c> 按位置给出的泛型实参必须与
        /// 装载进来的体<b>行类型一致</b>。
        /// <para>
        /// <b>为什么需要它</b>：<c>ctes["名"]</c> 的索引器不能带泛型 ⇒ <see cref="Body"/> 只能收
        /// <c>object</c>，类型不符不再是 CS1503 —— 编译器管不到这一段。若不在此比对，
        /// 「<c>Ctes&lt;LotRow&gt;</c> 却装了 TreeRow 的体」会一路走到渲染，产出列名对不上的 SQL
        /// （<c>WITH</c> 定义与消费端的列清单各写各的），是最难查的那种错。
        /// </para>
        /// <para>
        /// <b>为什么不自动转换/放过</b>：类型是用户在声明处<b>亲口写下</b>的（位置泛型实参），
        /// 与体不符说明两处意图不一致 —— 按铁律在此否决，让用户改一处，而不是猜他想留哪一处。
        /// </para>
        /// <para>
        /// 未指定行类型（<c>_rowType == null</c>，仅内部累积容器会出现）时跳过。
        /// </para>
        /// </summary>
        /// <param name="node">即将入链的体。</param>
        private void RequireRowType(IProjectionNode node)
        {
            if (_rowType == null || node.RowType == null)
            {
                return;
            }

            if (_rowType != node.RowType)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 的行类型是 " + _rowType.Name + "，"
                    + "但装进来的体是 " + node.RowType.Name + " —— 二者必须一致。"
                    + "CTE 是一张结果表，它的行类型在声明处（db.Ctes<" + _rowType.Name + ">(…)）"
                    + "就定了，所有体必须同型。请改声明处的泛型实参，或改体的投影类型。",
                    "CTE",
                    DialectName,
                    null);
            }
        }

        /// <summary>构建期否决的能力名（P32：锚点列集）。测试据此精确断言是哪条防线触发的。</summary>
        private const string FeatureAnchorColumns = "CTE 锚点列集";

        /// <summary>
        /// <b>锚点列集守卫</b>（P32）—— 锚点暴露的列名必须<b>恰好等于</b>行类型暴露的列名。
        /// <para>
        /// <b>为什么需要它（P31 之后才可构造）</b>：<c>CteBody</c> 原先只有两道校验 ——
        /// <see cref="RequireColumnAlignment"/>（体<b>之间</b>逐位对齐，且<b>跳过锚点</b>）与
        /// <see cref="RequireRowType"/>（只比<b>类型身份</b>）。<b>没有任何地方看「锚点暴露了几列」</b>。
        /// <br/>
        /// 于是下面这个写法能一路合法地构造出来：
        /// <code>
        /// CteSet&lt;BomTreeView&gt; ctes = db.Ctes&lt;BomTreeView&gt;("tree");   // 行类型 5 列
        /// ctes["tree"].Body = db.From&lt;MaterialProbe&gt;(db["m"])
        ///     .Select&lt;MaterialProbe, BomTreeView&gt;(m =&gt; new BomTreeView    // 锚点只给 3 列
        ///     { Id = m.Id, Name = m.Name, ParentId = m.ParentId });
        /// db.From&lt;BomTreeView&gt;(ctes["tree", "x"]).ToList();             // 消费端却要 5 列
        /// </code>
        /// 消费端的默认投影是「行类型的每一列一个列引用」（<c>BuildDefaultProjection</c>），
        /// 于是它去找 <c>x.Path</c> / <c>x.Level</c> —— 而 CTE 里根本没有这两列。
        /// 错留给了数据库（<c>invalid column name</c>），正是「构建期否决、不静默降级」要消掉的东西。
        /// </para>
        /// <para>
        /// <b>为什么锚点与 P31「读法 B」不矛盾</b>：两者管的不是同一件事。
        /// <c>new 具名实体 { A = x }</c> 只按 lambda 赋值，说的是<b>投影</b>的语义
        /// （没写的成员不补列、不代填）；而 CTE 的行类型是<b>契约</b> ——
        /// <c>db.Ctes&lt;T&gt;(名)</c> 一旦写下，<c>T</c> 的全部列就是这张结果表的列清单。
        /// 所以「投影可以少写成员」成立，「CTE 体可以少给列」不成立。
        /// </para>
        /// <para>
        /// <b>为什么只比锚点</b>：后续体由 <see cref="RequireColumnAlignment"/> 逐位与锚点比对，
        /// 锚点与行类型齐了，后续体与锚点齐了 ⇒ 全体与行类型齐。逐体再查一遍是重复的。
        /// </para>
        /// <para>
        /// <b>为什么按名比、不按序比</b>：消费端是<b>按列名</b>引用（<c>x.Path</c>），
        /// 列顺序只影响「体之间是否对齐」（那是列对齐守卫的职责）。
        /// 强求锚点顺序 = 行类型属性顺序会拦掉一批本来正确的写法（SQL 里没有这条要求）。
        /// </para>
        /// </summary>
        /// <param name="anchor">即将入链的体（仅当它是锚点时才会真正比对）。</param>
        private void RequireAnchorColumns(SqlNodeBase anchor)
        {
            if (_rowType == null || _parts.Count > 0)
            {
                return;     // 未指定行类型 / 不是锚点
            }

            string[] declared = DeclaredColumnNames();
            string[] exposed = ColumnNamesOf(anchor, 1);

            bool complete = true;
            for (int i = 0; i < declared.Length && complete; i++)
            {
                complete = IndexOfName(exposed, declared[i]) >= 0;
            }

            if (complete && declared.Length == exposed.Length)
            {
                return;
            }

            List<string> missing = new List<string>();
            for (int i = 0; i < declared.Length; i++)
            {
                if (IndexOfName(exposed, declared[i]) < 0)
                {
                    missing.Add(declared[i]);
                }
            }

            List<string> extra = new List<string>();
            for (int i = 0; i < exposed.Length; i++)
            {
                if (IndexOfName(declared, exposed[i]) < 0)
                {
                    extra.Add(exposed[i]);
                }
            }

            StringBuilder message = new StringBuilder();
            message.Append("CTE \"").Append(_name).Append("\" 的锚点列集与行类型 ")
                .Append(_rowType.Name).Append(" 不一致：");
            message.Append("行类型暴露 ").Append(declared.Length).Append(" 列（").Append(JoinNames(declared)).Append("），");
            message.Append("锚点暴露 ").Append(exposed.Length).Append(" 列（").Append(JoinNames(exposed)).Append("）。");

            if (missing.Count > 0)
            {
                message.Append("锚点缺少 ").Append(missing.Count).Append(" 列：")
                    .Append(string.Join("、", ToArray(missing))).Append("。");
            }

            if (extra.Count > 0)
            {
                message.Append("锚点多出 ").Append(extra.Count).Append(" 列：")
                    .Append(string.Join("、", ToArray(extra))).Append("。");
            }

            message.Append("CTE 是一张结果表，它的列清单由声明处的行类型（db.Ctes<")
                .Append(_rowType.Name).Append(">(…)）定下 —— 消费端 db.From<")
                .Append(_rowType.Name).Append(">(ctes[…]) 的默认投影会给行类型的每一列写一个列引用，")
                .Append("锚点少一列就会变成「列不存在」而由数据库报错。")
                .Append("请把锚点写成覆盖行类型全部成员的对象初始化器（new ")
                .Append(_rowType.Name).Append(" { … }），或把行类型里用不到的属性删掉。");

            throw new NotSupportedException(message.ToString(), FeatureAnchorColumns, DialectName, null);
        }

        /// <summary>
        /// 行类型暴露的列名序列（顺序 = 元数据里的列顺序）。
        /// <para>
        /// <b>权威来源故意用 <see cref="TableInfo.ForProjection"/></b>，而不是自己反射一遍属性：
        /// 消费端 <c>BuildDefaultProjection</c> 引用的正是这份元数据（<c>column.ColumnName</c>），
        /// 而 <c>ForProjection</c> 把列名钉成<b>属性名</b>（<c>[Column(Name=…)]</c> 不参与 ——
        /// 见 <c>TableSlotResolver</c> 的「CTE 表位列名 = 属性名」）。
        /// 两边同源，守卫盯的就是消费端真正会去引用的那串名字。
        /// </para>
        /// </summary>
        private string[] DeclaredColumnNames()
        {
            TableInfo rowTable = TableInfo.ForProjection(_rowType);
            string[] names = new string[rowTable.Columns.Count];
            for (int i = 0; i < rowTable.Columns.Count; i++)
            {
                names[i] = rowTable.Columns[i].ColumnName;
            }

            return names;
        }

        private static int IndexOfName(string[] names, string name)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(names[i], name, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        private static string[] ToArray(List<string> list)
        {
            string[] array = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                array[i] = list[i];
            }

            return array;
        }

        /// <summary>构建期否决的能力名（测试据此精确断言是哪条防线触发的）。</summary>
        private const string FeatureColumnAlignment = "CTE 列对齐";

        /// <summary>方言名（仅用于报错消息；构建期未知方言时为 null）。</summary>
        private string DialectName
        {
            get { return _context == null ? null : _context.Dialect.Name; }
        }

        /// <summary>
        /// 列对齐守卫（V29 §13-G2 / V27 P0-b）—— <b>构建期抛，不静默降级</b>。
        /// <para>
        /// 集合体的两侧是<b>同一张结果表</b>，列必须<b>逐位对齐</b>：列数相同、第 i 列的名字相同。
        /// 这是 SQL 标准的要求，但各库的宽容度并不一致 —— 列数不等时，有的库直接报错，
        /// 有的库拿 NULL 补齐后继续跑。后者就是最坏的那种<b>静默错</b>：SQL 出得来、
        /// 值也对得上位置，只是多出来的那一列永远是 NULL —— 不报错、不告警。
        /// </para>
        /// <para>
        /// <b>行类型一致性编译器已经管了</b>（每个算子都收 <c>IProjection&lt;T&gt;</c>，
        /// 不同型 = CS1503），但<b>顺序</b>编译器管不了：<c>new T { Id = …, Name = … }</c> 与
        /// <c>new T { Name = …, Id = … }</c> 都是合法的 <c>T</c>，投影出来的列顺序却相反。
        /// 而列顺序 = 对象初始化器里成员的<b>书写顺序</b>（实测，见 .probe/colalign_probe.txt），
        /// 所以只有构建期逐位比对才拦得住。
        /// </para>
        /// <para>
        /// 比对基准是<b>首个体</b>（锚点）：SQL 的集合链左结合，逐段与首体一致 ⇔ 全体一致。
        /// </para>
        /// </summary>
        /// <param name="incoming">即将追加的体。</param>
        /// <param name="op">连接算子（仅用于报错消息）。</param>
        private void RequireColumnAlignment(SqlNodeBase incoming, SetOperation op)
        {
            if (_parts.Count == 0)
            {
                return;     // 首个体：还没有参照
            }

            int ordinal = _parts.Count + 1;
            string[] head = ColumnNamesOf(_parts[0], 1);
            string[] next = ColumnNamesOf(incoming, ordinal);

            if (head.Length != next.Length)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 的体列数不一致（" + OpName(op) + " 两侧必须同列数）："
                    + "首个体 " + head.Length + " 列（" + JoinNames(head) + "），"
                    + "第 " + ordinal + " 个体 " + next.Length + " 列（" + JoinNames(next) + "）。"
                    + "CTE 的各个体是同一张结果表，列必须逐位对齐。",
                    FeatureColumnAlignment,
                    DialectName,
                    null);
            }

            for (int i = 0; i < head.Length; i++)
            {
                if (!string.Equals(head[i], next[i], StringComparison.Ordinal))
                {
                    throw new NotSupportedException(
                        "CTE \"" + _name + "\" 的体列顺序不一致（" + OpName(op) + " 第 " + (i + 1) + " 列）："
                        + "首个体是 " + head[i] + "，第 " + ordinal + " 个体是 " + next[i] + "。"
                        + "两侧列清单：首个体（" + JoinNames(head) + "），"
                        + "第 " + ordinal + " 个体（" + JoinNames(next) + "）。"
                        + "列顺序 = 对象初始化器里成员的书写顺序，请让两侧写法一致。",
                        FeatureColumnAlignment,
                        DialectName,
                        null);
                }
            }
        }

        /// <summary>构建期否决的能力名（V41 · R1：非递归体排在递归体之后）。</summary>
        private const string FeatureRecursiveAnchor = "CTE 递归锚点";

        /// <summary>构建期否决的能力名（V41 · R3：递归体自引用次数 ≠ 1）。</summary>
        private const string FeatureRecursiveSelfReferenceCount = "CTE 递归自引用次数";

        /// <summary>
        /// 构建期否决的能力名（V41 · R5：自引用落在子查询里，而不是直接落在 FROM 子句）。
        /// <para>
        /// ★ 与 <see cref="FeatureRecursiveSelfReferenceCount"/> 分开：R3 管<b>次数</b>
        /// （顶层 FROM 里 0 次或 ≥2 次），R5 管<b>位置</b>（引用在不在顶层）。同一个体
        /// 可以「次数正好 1 次、但那次在子查询里」—— R3 数出来是 0 直接放行，
        /// 只有 R5 能拦。两条判据的失败面不同，能力名必须分开。
        /// </para>
        /// </summary>
        private const string FeatureRecursiveSelfReferencePosition = "CTE 递归自引用位置";

        /// <summary>构建期否决的能力名（V41 · R2：连接递归体的算子不在白名单内）。</summary>
        private const string FeatureRecursiveSetOperator = "CTE 递归边界算子";

        /// <summary>
        /// 构建期否决的能力名（V43 · R4：本方言不允许出现多个递归成员）。
        /// <para>
        /// ★ 为什么不复用 <see cref="FeatureRecursiveSetOperator"/>：R4 拦的是<b>成员个数</b>，
        /// 与「用什么算子连接」无关 —— SS 用 <c>UNION ALL</c> 连两个递归成员是<b>合法</b>的，
        /// 在 PG / Oracle 上才是非法。两条判据的依据与失败面都不同，能力名必须分开，
        /// 否则「R2 坏了 R4 的用例照绿」。
        /// </para>
        /// </summary>
        private const string FeatureRecursiveMemberCount = "CTE 递归成员个数";

        /// <summary>
        /// 构建期否決的能力名（D235：本方言的递归上限只能按会话设置，语句级无法表达）。
        /// </summary>
        private const string FeatureRecursionMaxRecursion = "CTE 递归深度上限";

        /// <summary>
        /// <b>递归 CTE 形状守卫</b>（V41）—— 三条「构建期放行、执行期必错」的形态在此否决。
        /// <para>
        /// <b>判据 = 目标方言执行时会不会报错</b>（用户定的尺子）：会报错 ⇒ 构建期抛；
        /// 不会报错 ⇒ 不抛。证据 = 五家<b>官方文档原文</b> + SQLite <b>真库实证</b>，
        /// 逐条引用见 <c>MyOrmDocs/02-Proposals/MyOrm-V41-Recursive-Cte-Guard.md</c>。
        /// </para>
        /// <list type="number">
        /// <item><b>R0 · 必须有非递归的锚点，且在最前</b> ⇒ 无条件抛（五家一致）。
        ///   SS「must contain at least two CTE query definitions, an anchor member and a recursive member」、
        ///   Oracle「The anchor member must appear before the recursive member, and it cannot reference query_name」、
        ///   PG「non_recursive_term UNION … recursive_term」、
        ///   MySQL「The first SELECT … does not refer to the CTE name」、
        ///   SQLite「One or more … must be non-recursive」。
        ///   ★ 与 R1 共用 <see cref="FeatureRecursiveAnchor"/>（同族），靠消息区分。</item>
        /// <item><b>R1 · 非递归项不得排在递归项之后</b> ⇒ 无条件抛（五家一致）。
        ///   SS「all anchor member query definitions must be put before the first recursive member」、
        ///   Oracle「The anchor member must appear before the recursive member」、
        ///   SQLite「All non-recursive SELECT statements must occur before any recursive SELECT statements」、
        ///   PG「the recursive self-reference must appear on the right-hand side of the UNION」、
        ///   MySQL「a nonrecursive SELECT part followed by a recursive SELECT part」。</item>
        /// <item><b>R3 · 单个递归体里自引用必须恰好一次</b> ⇒ 无条件抛（五家一致）。
        ///   SS「must refer only one time」、Oracle「exactly once」、
        ///   PG「Only one recursive self-reference is permitted per query」、
        ///   MySQL 错误码 3577、SQLite「exactly once … and must not appear anywhere else」。
        ///   ★ <b>只查顶层 FROM</b>（五家都限定自引用必须落在 FROM 子句，MySQL 还明说
        ///   <i>not in any subquery</i>）—— 子查询里的引用属 R5，本批不做。</item>
        /// <item><b>R5 · 自引用必须直接落在递归成员的 FROM 子句，不能藏在子查询里</b> ⇒ 无条件抛
        ///   （五家一致，2026-11-11 真库实测，探针 <c>.probe/cte-edges.txt</c>）：
        ///   SS <c>Recursive references are not allowed in subqueries.</c>、
        ///   PG <c>42P19 对查询 "x" 的递归引用不能出现在子查询中</c>、
        ///   MySQL <c>must be referenced only once, and not in any subquery</c>、
        ///   Oracle <c>ORA-32042 必须在其中一个 UNION ALL 分支中直接引用自身</c>、
        ///   SQLite <c>circular reference: x</c>。
        ///   ★ <b>与 R3 的分界</b>：R3 数的是「顶层 FROM 里几次」（0 次或 ≥2 次都拦），
        ///   R5 管的是「全部引用是否都在顶层」—— 一个只在子查询里的引用 R3 数出来是 0，
        ///   不补这条就会静默放行到执行期。</item>
        /// <item><b>R4 · 是否允许多个递归成员（逐家不同）</b> ⇒ 依能力位
        ///   <c>SupportsMultipleRecursiveMembers</c> 抛或不抛。
        ///   SS「Multiple anchor members <b>and recursive members</b> can be defined」、
        ///   MySQL「Each SELECT part can itself be a union of multiple SELECT statements」、
        ///   SQLite「more than one of each is allowed」⇒ 这三家允许；
        ///   Oracle「must contain two query blocks」、PG「Only one recursive self-reference is
        ///   permitted per query」⇒ 这两家不允许。
        ///   ★★ <b>与 R3 的分界</b>：R3 管<b>块内</b>（同一个 SELECT 里引用几次），
        ///   R4 管<b>跨块</b>（几个递归成员）。PG 那句原文同时是两条规则的依据，
        ///   故必须按此拆分归属，否则两条判据会互相顶包。</item>
        /// <item><b>R2 · 连接递归体的算子</b> ⇒ 白名单之外抛。
        ///   允许集 = <c>{ UNION ALL }</c> ∪（<c>{ UNION }</c> if 方言 <c>RecursiveUnionDistinct</c>）：
        ///   SS「UNION ALL is the only set operator allowed between the last anchor member and
        ///   first recursive member」、Oracle「You must combine … using the UNION ALL set operator」；
        ///   PG / MySQL / SQLite 三者还允许去重 <c>UNION</c>。
        ///   <c>INTERSECT</c> / <c>EXCEPT</c> 作递归边界<b>五家全非法</b>（SQLite 真库否证）。</item>
        /// </list>
        /// <para>
        /// ★★ <b>只拦「连接递归体」的那一刻，绝不拦锚点之间</b>：锚点之间用
        /// <c>UNION</c> / <c>INTERSECT</c> / <c>EXCEPT</c> <b>五家全合法</b>
        /// （SS 原文：<i>Anchor members must be combined by … UNION ALL, UNION, INTERSECT, or EXCEPT</i>），
        /// 拦了就是误杀。故判据挂在「<b>本追加体自引用本 CTE 名</b>」这个条件上，
        /// <b>不是</b>「链上出现过某个算子」—— 后者会把合法的多锚点写法一起拦掉。
        /// </para>
        /// <para>
        /// <b>判定顺序 = R0 → R1 → R3 → R5 → R4 → R2</b>：形状类按「锚点 → 引用次数 →
        /// 引用位置 → 成员个数」递进，算子类殿后。顺序会影响同一形态报哪个能力名
        /// （如 PG 上 <c>anchor UNION ALL r1 INTERSECT r2</c> 两条都违规 ⇒ 报 R4）。
        /// </para>
        /// <para>
        /// <b>本批已落地 R0 + R1 + R2 + R3 + R4 + R5</b>（R0 / R4 = V43 追加，用户拍板；
        /// R5 = 2026-11-11 追加）。<b>R6</b>（递归体内容限制：聚合 / GROUP BY /
        /// DISTINCT / window / ORDER BY / 外连接 / TOP）<b>仍不在本批</b>，静默放行 ——
        /// 它要逐家规则表 + 多个新能力位，且 MySQL 禁 <c>ORDER BY</c> 而 SQLite 明写允许，
        /// 一刀切必误杀，见提案文档 §8。
        /// </para>
        /// </summary>
        /// <param name="incoming">即将入链的体。</param>
        /// <param name="op">连接本体的算子（装载锚点时恒为 <c>UnionAll</c>，见 <see cref="LoadFirst"/>）。</param>
        private void RequireRecursiveShape(SqlNodeBase incoming, SetOperation op)
        {
            bool selfReferential = SqlNodeInspector.ReferencesCte(incoming, _name);

            // ── R0 · 首体即自引用（等于没有锚点）─────────────────────────────
            // 五家一致：递归 CTE 必须至少有一个**非递归**的锚点，且写在递归成员之前。
            //   SS「must contain at least two CTE query definitions, an anchor member and a
            //      recursive member」· Oracle「The anchor member must appear before the recursive
            //      member, and it cannot reference query_name」· PG「non_recursive_term UNION …
            //      recursive_term」· MySQL「The first SELECT … does not refer to the CTE name」·
            //      SQLite「One or more … must be non-recursive」。
            //   ⇒ 无条件抛（与能力位无关）。
            // ⚠️ 与 R1 的分工：R0 管「**第一个**体就自引用」，R1 管「递归体之后又冒出非递归体」。
            //    两条共用 FeatureRecursiveAnchor（同族），靠异常消息区分；
            //    且都在 `_parts` **入链之前**判（此刻 _parts.Count 就是「已有体数」）。
            if (selfReferential && _parts.Count == 0)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 的第一个体就引用了自己的名字 —— "
                    + "递归 CTE 必须至少有一个非递归的锚点，且写在递归成员之前（五家一致的要求）。"
                    + "请先写 ctes[\"" + _name + "\"].Body = <不引用本 CTE 的锚点查询>，"
                    + "再用 UnionAll 追加递归成员。",
                    FeatureRecursiveAnchor,
                    DialectName,
                    null);
            }

            // ── R1 · 非递归项排在递归项之后 ─────────────────────────────────
            // 判据挂在「链上已有自引用体」上 —— 与 IsRecursive 同一判据（它扫的正是 _parts，
            // 此刻 incoming 还没入链，故它算的是「已有体」）。
            // ⚠️ 绝不能写成「体数 > 1」：多个锚点是五家一致的合法形态（V29 U3）——
            //    那个判据会把 `anchor1 UNION ALL anchor2 UNION ALL recursive` 误杀。
            if (!selfReferential)
            {
                if (IsRecursive)
                {
                    throw new NotSupportedException(
                        "CTE \"" + _name + "\" 的体顺序不合法：第 " + (_parts.Count + 1)
                        + " 个体是非递归体，却排在了递归体之后。"
                        + "递归 CTE 的全部非递归体（锚点）必须写在递归体之前 —— 这是五家一致的要求。"
                        + "请把该体移到递归体之前。",
                        FeatureRecursiveAnchor,
                        DialectName,
                        null);
                }

                return;
            }

            // ── R3 · 单个递归体里自引用必须恰好一次 ─────────────────────────
            // 数「本体**顶层 FROM** 里指向本 CTE 的引用点」——五家原文都强调自引用必须落在
            // FROM 子句（SS「The FROM clause of a recursive member must refer only one time」、
            // MySQL「only once and only in its FROM clause, not in any subquery」），
            // 故只查顶层 FROM；子查询里的引用属 R5（本批不做，见提案文档 §8）⇒ 此处不抛。
            //
            // ⚠️ 绝不能改调 SqlNodeInspector.WalkCteReferences 去数回调次数：它同时遍历
            //    FromNode.DeclaredTables（表池）与 Joins[i].Target，而二者是**同一批表的两种视图**
            //    （主表 = pool[0]、JOIN 右表 = pool[i]）—— 同一个引用点会被回调两次
            //    （V41 实测：2 表 + 1 Join 的**合法单引用**回调 2 次、3 表自连接只回调 3 次），
            //    按回调次数判会**误杀既有金样**。CountSelfReferenceSites 按【表别名】去重，
            //    恰好把这两种视图折成一处。
            int referenceCount = CountSelfReferenceSites(incoming as SelectNode);

            if (referenceCount > 1)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 的递归体在 FROM 子句里引用了自己的名字 " + referenceCount
                    + " 次 —— 必须恰好一次（五家一致的要求）。"
                    + "把 CTE 自连接（FROM cte a JOIN cte b）之后，这个体就不再是一个递归成员了，"
                    + "五家都会在执行时报错。",
                    FeatureRecursiveSelfReferenceCount,
                    DialectName,
                    null);
            }

            // ── R5 · 自引用必须直接落在 FROM 子句，不能藏在子查询里 ──────────
            // 五家一致：自引用必须**直接**出现在递归成员的 FROM 子句。
            //   SS「Recursive references are not allowed in subqueries.」
            //   PG「42P19 对查询 "x" 的递归引用不能出现在子查询中」
            //   MySQL「must be referenced only once, and not in any subquery」
            //   Oracle「ORA-32042 递归 WITH 子句必须在其中一个 UNION ALL 分支中直接引用自身」
            //   SQLite「circular reference: x」
            // 2026-11-11 五引擎真库实测（探针 .probe/cte-edges.txt）：**全部执行期报错**，
            // 而构建期此前静默放行 —— 与 D226（HAVING 位缺同一份判据）/ D227（Proc OUT 走
            // 了另一条更薄的参数构造）同型：同一个语义，一种写法有门禁、另一种写法没有。
            // ⚠️ 与 R3 的分工：R3 数「顶层 FROM 里几次」，**只在子查询里的引用它数出来是 0**
            //    （0 不触发 >1）⇒ 上面那条拦不住本形态，必须单独判位置。
            if (IsNestedSelfReference(incoming))
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 的递归体把自引用放在了子查询里 —— "
                    + "递归成员必须**直接**在自己的 FROM 子句里引用 CTE 名"
                    + "（如 FROM cte t JOIN 子表 c ON …），不能写在 WHERE / SELECT / JOIN 的子查询中。"
                    + "五家都会在执行时报错（SQL Server「Recursive references are not allowed in subqueries」、"
                    + "PostgreSQL 42P19、MySQL「not in any subquery」、"
                    + "Oracle ORA-32042、SQLite「circular reference」）。"
                    + "请把自引用提到本体的顶层 FROM。",
                    FeatureRecursiveSelfReferencePosition,
                    DialectName,
                    null);
            }

            // ── R4 · 多个递归成员（逐家不同）─────────────────────────────────
            // IsRecursive 扫的正是 _parts（此刻 incoming 还没入链）⇒ 它算的是
            // 「**已有体**里有没有自引用体」。配合本体的 selfReferential，恰好等价于
            // 「本次追加的是第 2 个递归成员」—— 故无需新增计数器。
            // 依能力位判：SS / MySQL / SQLite 允许（true），PG / Oracle 不允许（false）。
            // ★★ 与 R3 的分界：R3 管**块内**（同一个 SELECT 里引用几次），R4 管**跨块**
            //    （几个递归成员）。PG 那句「Only one recursive self-reference is permitted
            //    per query」是两条规则的共同依据，故必须按此拆分归属。
            // ⚠️ 判定顺序（R0 → R1 → R3 → R4 → R2）：R3 先判 —— 块内自连接是更硬的形态，
            //    且 `anchor UNION ALL r1 INTERSECT r2` 在 PG 上两条都违规时先报 R4。
            if (IsRecursive
                && _context != null
                && !_context.Dialect.Capabilities.SupportsMultipleRecursiveMembers)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 已经定义过递归成员了，这里又追加了一个自引用体 —— "
                    + "本方言只允许一个递归成员。把多个递归成员合并成一个自引用体再追加。"
                    + "（SQL Server / MySQL / SQLite 允许多个递归成员；"
                    + "PostgreSQL / Oracle 只允许一个。）",
                    FeatureRecursiveMemberCount,
                    DialectName,
                    null);
            }

            // ── R2 · 连接递归体的算子白名单 ─────────────────────────────────
            if (op == SetOperation.UnionAll)
            {
                return;
            }

            bool allowed = op == SetOperation.Union
                && _context != null
                && _context.Dialect.Capabilities.RecursiveUnionDistinct;

            if (!allowed)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 的递归体用 " + OpName(op) + " 连接 —— "
                    + "该算子不是本方言允许的递归边界算子。"
                    + "允许集是 UNION ALL（PG / MySQL / SQLite 还允许去重 UNION）；"
                    + "INTERSECT / EXCEPT 作递归边界五家全非法。"
                    + "请改用 UNION ALL。",
                    FeatureRecursiveSetOperator,
                    DialectName,
                    null);
            }
        }

        /// <summary>
        /// 数一个体<b>顶层 FROM</b> 里指向本 CTE 的引用点个数（按表别名去重）。
        /// <para>
        /// <b>为什么要按别名去重</b>：<see cref="FromNode.DeclaredTables"/>（表池）与
        /// <see cref="FromNode.Joins"/> 是<b>同一批表的两种视图</b> —— 主表 = <c>pool[0]</c>、
        /// JOIN 右表 = <c>pool[i]</c>（见 <c>FromNode.DeclaredTables</c> 的「有意与 Joins 分离」说明）。
        /// 同一个表位在两边各描述一次，直接相加会把一次引用数成两次。
        /// </para>
        /// <para>
        /// <b>为什么只查顶层</b>：五家规则原文都限定「自引用必须落在递归成员的 FROM 子句」
        /// （MySQL 还明说 <i>not in any subquery</i>）⇒ 顶层就够了；子查询里的引用是 R5，
        /// 本批不做（提案文档 §8）。
        /// </para>
        /// </summary>
        /// <param name="body">递归体（本库的投影节点；null / 非 SelectNode 时返回 0）。</param>
        private int CountSelfReferenceSites(SelectNode body)
        {
            if (body == null || body.From == null)
            {
                return 0;
            }

            FromNode from = body.From;
            List<string> seenAliases = new List<string>();
            int count = RegisterSelfSite(from.CteName, from.Alias, seenAliases);

            IList<FromTableRef> pool = from.DeclaredTables;
            if (pool != null)
            {
                for (int i = 0; i < pool.Count; i++)
                {
                    count += RegisterSelfSite(pool[i].CteName, pool[i].Alias, seenAliases);
                }
            }

            IList<JoinNode> joins = from.Joins;
            if (joins != null)
            {
                for (int i = 0; i < joins.Count; i++)
                {
                    count += RegisterSelfSite(
                        joins[i].Target.CteName, joins[i].Target.Alias, seenAliases);
                }
            }

            return count;
        }

        /// <summary>
        /// 登记一个表位：仅当它指向本 CTE 且<b>别名未曾出现</b>时计入（同一表位在表池与
        /// JOIN 右表里各出现一次，别名相同 ⇒ 只算一处 —— 反之两个不同别名即自连接，
        /// 各算一处）。返回应计入的个数（0 或 1）。
        /// </summary>
        private int RegisterSelfSite(string cteName, string alias, List<string> seenAliases)
        {
            if (string.IsNullOrEmpty(cteName)
                || !string.Equals(cteName, _name, StringComparison.Ordinal))
            {
                return 0;
            }

            string key = alias ?? string.Empty;
            for (int i = 0; i < seenAliases.Count; i++)
            {
                if (string.Equals(seenAliases[i], key, StringComparison.Ordinal))
                {
                    return 0;
                }
            }

            seenAliases.Add(key);
            return 1;
        }

        /// <summary>
        /// <b>R5 判据</b>：该递归成员里是否存在「落在子查询中」的自引用。
        /// <para>
        /// <b>判据 = 整棵树的引用点总数 &gt; 顶层 FROM 的引用点总数</b>：
        /// 相等 ⇒ 所有引用都在顶层 FROM（合法）；多出来的必然在某一层子查询里。
        /// </para>
        /// <para>
        /// <b>为什么是「相减」而不是「数某个具体位置」</b>：自引用可能藏在 WHERE 的
        /// <c>IN (SELECT … FROM cte)</c>、SELECT 列表的标量子查询、JOIN 的派生表、
        /// 甚至 FROM 的派生表里 —— 逐个位置去枚举必然漏（这正是 D226 那种
        /// 「一处有一处没有」的来源）。相减只依赖两个可枚举的端点。
        /// </para>
        /// <para>
        /// <b>为什么两次计数都用「每个 FromNode 内部按别名去重」</b>：<c>FromNode</c> 的
        /// 表池与 <c>Joins</c> 是同一批表的两种视图，一次引用会描述两遍
        /// （见 <see cref="CountSelfReferenceSites"/> 的说明）。两次计数用同一套去重规则，
        /// 差值才有意义；若一边用回调次数、一边用别名去重，正常的单引用也会被算成嵌套。
        /// </para>
        /// <para>
        /// <b>未知形态保守跳过</b>：既不是投影也不是集合运算的体（理论上不该出现在这里）
        /// 认不出「顶层 FROM」在哪，相减会得出「全是嵌套」的假阳性 ⇒ 直接放行。
        /// 集合运算（多个 UNION ALL 分支组成的递归成员，SS / MySQL / SQLite 允许）
        /// 则按<b>每个分支各自的顶层 FROM</b>求和，不算嵌套。
        /// </para>
        /// </summary>
        /// <param name="body">即将入链的递归体。</param>
        private bool IsNestedSelfReference(SqlNodeBase body)
        {
            if (body == null)
            {
                return false;
            }

            if (!(body is SelectNode) && !(body is SetOperationNode))
            {
                return false;
            }

            int total = 0;
            CountReferenceSitesDeep(body, ref total);
            int top = CountTopLevelReferenceSites(body);
            return total > top;
        }

        /// <summary>
        /// 统计树里<b>所有</b> FromNode 上指向本 CTE 的引用点（每个 FromNode 内部按别名去重，
        /// 跨节点不合并 —— 不同节点必然是不同层的作用域）。
        /// </summary>
        private void CountReferenceSitesDeep(SqlNodeBase node, ref int total)
        {
            WalkReferenceSites(node, true, ref total);
        }

        /// <summary>
        /// 递归统计引用点。
        /// <para>
        /// ★★ <b><paramref name="countSites"/> 这个开关是必须的，不能直接用
        /// <c>GetChildren</c> 无脑递归</b>：<c>JoinNode.Target</c> 本身就是一个
        /// <see cref="FromNode"/>，而它携带的正是<b>已被父节点数过</b>的那个表位
        /// （<c>CountSelfReferenceSites</c> 里 <c>joins[i].Target.CteName</c> 与
        /// <c>pool[i].CteName</c> 是同一处引用）—— 无脑递归会把合法单引用数成 2，
        /// 于是每条正常递归体都被判成「嵌套」（首版就这么写了，14 条既有用例当场红）。
        /// 故进 JOIN 右表时传 <c>false</c>：不再计它自己的表位，只往下找它的派生表 / ON 里的子查询。
        /// </para>
        /// <para>
        /// <b>真正的「嵌套」只有三类来源</b>：FROM 的派生表（<see cref="FromNode.SubQuery"/>）、
        /// 表池成员的派生源（<c>DerivedSource</c>，但与 CTE 表位同源时跳过）、
        /// 以及其余所有子句（WHERE / SELECT / HAVING / ON …）里挂的 <see cref="SelectNode"/>。
        /// </para>
        /// </summary>
        private void WalkReferenceSites(SqlNodeBase node, bool countSites, ref int total)
        {
            if (node == null)
            {
                return;
            }

            FromNode from = node as FromNode;
            if (from != null)
            {
                if (countSites)
                {
                    total += CountOnFromNode(from);
                }

                // 派生表（FROM (SELECT …) x）：内层是自己的一层作用域，引用落在这里就是嵌套。
                WalkReferenceSites(from.SubQuery, true, ref total);

                IList<FromTableRef> pool = from.DeclaredTables;
                if (pool != null)
                {
                    for (int i = 0; i < pool.Count; i++)
                    {
                        // ★ 表池成员的 DerivedSource 若就是这个 CTE 引用本身（同一处表位的
                        //   另一种表示），再走一遍会重复计数 ⇒ 跳过。
                        if (pool[i].DerivedSource == null
                            || string.Equals(pool[i].CteName, _name, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        WalkReferenceSites(pool[i].DerivedSource, true, ref total);
                    }
                }

                IList<JoinNode> joins = from.Joins;
                if (joins != null)
                {
                    for (int i = 0; i < joins.Count; i++)
                    {
                        // 右表的表位已由 CountOnFromNode 计入 ⇒ countSites = false。
                        WalkReferenceSites(joins[i].Target, false, ref total);
                        // ON 条件里可以有子查询（相关子查询引用 CTE ⇒ 非法）。
                        WalkReferenceSites(joins[i].On, true, ref total);
                    }
                }

                return;
            }

            foreach (SqlNodeBase child in node.GetChildren())
            {
                // ★ 跳过 WITH 定义列表：本 CTE 的定义（锚点 + 已有递归体）会被挂在体的
                //   <c>SelectNode.With</c> 上一起带着走（渲染要它），它<b>不属于</b>本体的表达式。
                //   不跳过就会把「上一条递归成员里的自引用」当成本体的嵌套引用 ——
                //   首版正是这样误杀的（R4 第二条用例：parts=2 时 total 突然变 2）。
                //   ⚠️ 这是保守跳过：嵌套 WITH 里的引用不会被判成 R5，但那种写法本身极罕见。
                if (child is CteNode)
                {
                    continue;
                }

                WalkReferenceSites(child, true, ref total);
            }
        }

        /// <summary>单个 FromNode 上指向本 CTE 的引用点（按别名去重，与顶层计数同一套规则）。</summary>
        private int CountOnFromNode(FromNode from)
        {
            List<string> seenAliases = new List<string>();
            int count = RegisterSelfSite(from.CteName, from.Alias, seenAliases);

            IList<FromTableRef> pool = from.DeclaredTables;
            if (pool != null)
            {
                for (int i = 0; i < pool.Count; i++)
                {
                    count += RegisterSelfSite(pool[i].CteName, pool[i].Alias, seenAliases);
                }
            }

            IList<JoinNode> joins = from.Joins;
            if (joins != null)
            {
                for (int i = 0; i < joins.Count; i++)
                {
                    count += RegisterSelfSite(
                        joins[i].Target.CteName, joins[i].Target.Alias, seenAliases);
                }
            }

            return count;
        }

        /// <summary>
        /// 统计<b>顶层 FROM</b> 上的引用点数：投影体 = 它的 <c>From</c>；
        /// 集合运算 = 各分支的顶层之和（每层 UNION ALL 的两个分支都算「顶层」，
        /// 因为递归成员可以是「多个 SELECT 组成的 UNION ALL」，SS / MySQL / SQLite 允许）。
        /// </summary>
        private int CountTopLevelReferenceSites(SqlNodeBase body)
        {
            SelectNode select = body as SelectNode;
            if (select != null)
            {
                return CountSelfReferenceSites(select);
            }

            SetOperationNode set = body as SetOperationNode;
            if (set != null)
            {
                return CountTopLevelReferenceSites(set.Left)
                    + CountTopLevelReferenceSites(set.Right);
            }

            return 0;
        }

        /// <summary>
        /// 取一个体<b>暴露</b>的列名序列（顺序 = 对象初始化器的书写顺序）。
        /// <para>
        /// <b>列名的两种来源</b>（P32 补齐第二种）：
        /// <list type="number">
        /// <item>投影项有别名（<c>Select(… =&gt; new T { A = … })</c> 的每个成员）⇒ 用别名；</item>
        /// <item>投影项<b>没有</b>别名（裸列引用，如 <c>SELECT o.name</c> 不带 <c>AS</c>）⇒
        ///   SQL 标准下结果列名就是该列名，故回落到 <see cref="ColumnNode.ColumnName"/>。</item>
        /// </list>
        /// 两条都是<b>读事实</b>，不是猜 —— 原先第二种直接抛，
        /// 会把「缺省投影当锚点 + 有第二个体」这种合法形态误杀。
        /// </para>
        /// <para>
        /// 两种来源都拿不到列名时<b>抛</b> —— 不静默放行。列对齐与锚点列集是仅有的两道
        /// 「同类型但列对不上」的关卡，这里放行就等于把静默错留在库里（项目铁律：构建期否决）。
        /// </para>
        /// </summary>
        /// <param name="part">体（本库投影查询的 SELECT 节点）。</param>
        /// <param name="ordinal">体的序号（1 起，仅用于报错消息）。</param>
        private string[] ColumnNamesOf(SqlNodeBase part, int ordinal)
        {
            SelectNode select = part as SelectNode;
            if (select == null)
            {
                throw new NotSupportedException(
                    "CTE \"" + _name + "\" 的第 " + ordinal + " 个体不是本库构建的投影查询，"
                    + "无法做列对齐校验（实际是 " + part.GetType().Name + "）。",
                    FeatureColumnAlignment,
                    DialectName,
                    null);
            }

            string[] names = new string[select.Items.Count];
            for (int i = 0; i < select.Items.Count; i++)
            {
                SelectItem item = select.Items[i];

                string alias = item.Alias;
                if (string.IsNullOrEmpty(alias))
                {
                    // 无别名 ⇒ 结果列名就是被选的那一列的名字（SQL 标准）。
                    ColumnNode column = item.Expression as ColumnNode;
                    alias = column == null ? null : column.ColumnName;
                }

                if (string.IsNullOrEmpty(alias))
                {
                    throw new NotSupportedException(
                        "CTE \"" + _name + "\" 的第 " + ordinal + " 个体第 " + (i + 1) + " 列没有列名，"
                        + "无法做列对齐校验。列名来自 CTE 的行类型"
                        + (_rowType == null ? "" : "（" + _rowType.Name + "）")
                        + "，请用对象初始化器形态的投影（new "
                        + (_rowType == null ? "行类型" : _rowType.Name) + " { … }）。",
                        FeatureColumnAlignment,
                        DialectName,
                        null);
                }

                names[i] = alias;
            }

            return names;
        }

        /// <summary>集合算子的 SQL 写法（报错消息用）。</summary>
        private static string OpName(SetOperation op)
        {
            switch (op)
            {
                case SetOperation.UnionAll:
                    return "UNION ALL";
                case SetOperation.Union:
                    return "UNION";
                case SetOperation.Intersect:
                    return "INTERSECT";
                case SetOperation.Except:
                    return "EXCEPT";
                default:
                    return op.ToString();
            }
        }

        /// <summary>把列清单拼成「1=Id, 2=Name」形态（报错消息用）。</summary>
        private static string JoinNames(string[] names)
        {
            if (names.Length == 0)
            {
                return "无列";
            }

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < names.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(i + 1).Append('=').Append(names[i]);
            }

            return sb.ToString();
        }
    }
}
