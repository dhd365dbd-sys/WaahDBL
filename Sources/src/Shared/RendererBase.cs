using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>五个方言渲染器的公共骨架</b>（V90 / B3 第一阶段）。
    /// <para>
    /// <b>为什么存在</b>：五个 <c>XxxRenderer</c> 共 13,375 行，重复部分约占一半。
    /// 重复的代价已经付过三次 —— Oracle 的 <c>INNER JOIN LATERAL</c>、
    /// PostgreSql 的 <c>LATERAL</c> 缺 <c>ON</c>、SQL Server 的 <c>FETCH NEXT 0 ROWS</c>，
    /// 三次都是「同一段语义被五个人各写一遍，改一处不提醒另外四处」。
    /// </para>
    /// <para>
    /// <b>本轮只搬「五份逐字相同」的方法</b>（脚本比对过，非人工挑）。凡是依赖
    /// <c>RenderExpression</c> / <c>RenderSelectCore</c> / <c>RenderTableSource</c> 等
    /// 方言实现的方法<b>一律留在派生类</b> —— 基类不设抽象钩子，避免把差异也抽象进来。
    /// </para>
    /// <para>
    /// ★ <b>放置位置</b>：<c>src/Shared/</c> 与其余 9 个共享渲染文件同构，
    /// 由各 provider 以源码链接方式编译进自己的 DLL
    /// （<c>&lt;Compile Include="..\Shared\**\*.cs" LinkBase="Shared" /&gt;</c>）。
    /// 因此它是 <c>internal</c> —— 不出现在任何 provider 的公共 API 面，
    /// 也不需要 <c>InternalsVisibleTo</c>。
    /// </para>
    /// <para>
    /// ★ <b>为什么基类可以是 internal</b>：派生类原本是 <c>public sealed</c>，
    /// 而 <c>IQueryRendererProvider.CreateRenderer()</c> 返回的是 <see cref="IQueryRenderer"/>
    /// 接口 —— 具体渲染器类型本来就不在公开契约里，故一并改为 <c>internal sealed</c>
    /// （否则 CS0060：基类不能比派生类更不可见）。
    /// </para>
    /// </summary>
    internal abstract class RendererBase
    {
        /// <summary>目标方言。</summary>
        protected readonly IDialect _dialect;

        /// <summary>
        /// 二元运算符的优先级阶梯（数值越大绑得越紧）。派生类的 <c>GetPrecedence</c> 与
        /// 本类的括号判定共用这一套刻度 —— 五个方言的刻度原本逐字相同，故收在这里。
        /// <para><c>Atom</c>（9）表示「原子/函数调用」，外层永不加括号。</para>
        /// </summary>
        protected const int PrecedenceLowest = 0;
        protected const int PrecedenceOr = 1;
        protected const int PrecedenceAnd = 2;
        protected const int PrecedenceComparison = 3;
        protected const int PrecedenceAdditive = 4;
        protected const int PrecedenceMultiplicative = 5;
        protected const int PrecedenceAtom = 9;

        /// <summary>当前渲染的 SQL 文本容器（每次 <c>Render</c> 换新实例，见派生类的 Render）。</summary>
        protected SqlWriter _sql;

        /// <summary>当前渲染收集到的参数清单。</summary>
        protected List<ParameterSpec> _parameters;

        /// <summary>
        /// 语句嵌套深度（顶层 = 1，集合运算操作数 / CTE 体 / 派生表 / 内联子查询逐层 +1）。
        /// <para>
        /// ★ <b>本字段与下面几个「由派生类在 Render 入口赋值、基类只读」</b>：两者在同一编译单元的
        /// 不同文件里，编译器在基类这侧看不到赋值，会对其中几个报 <c>CS0649（从未赋值）</c> ——
        /// 那是<b>假警告</b>，不是死字段。下面的显式初始化只为消音，不改变语义。
        /// </para>
        /// <para>
        /// ⚠️ <b>新增方言时必须照抄「Render 入口重置这几项」</b>：漏掉本字段会让
        /// <c>FOR UPDATE</c> 的嵌套深度判断沿用上一次渲染的残值，产出非法 SQL。
        /// </para>
        /// </summary>
        protected int _statementDepth = 0;

        /// <summary>UPSERT 渲染期的目标别名 / 源别名（非 Upsert 语境恒为 null）。由派生类赋值（见上）。</summary>
        protected string _upsertTargetAlias = null;

        /// <summary>UPSERT 渲染期的源别名（非 Upsert 语境恒为 null）。由派生类赋值（见上）。</summary>
        protected string _upsertSourceAlias = null;

        /// <summary>
        /// 当前正在渲染的 UPSERT 节点（V92）：哨兵「源列」引用要按
        /// <see cref="UpsertNode.SourceColumnNames"/> 把<b>物理列名翻成源列名</b>
        /// （<c>.From(查询)</c> 时源列名是属性名）。临时表通道下该映射为 null，翻译是恒等的。
        /// </summary>
        protected UpsertNode _upsertSourceNode = null;

        /// <summary>
        /// 源新值的引用是否<b>按目标列名</b>解析（V92）。
        /// <para>
        /// PG / SQLite 用 <c>EXCLUDED</c> —— 它是「本次待插入的候选行」，<b>列名就是目标表的列名</b>
        /// （<c>lot_no</c>），不是源查询的别名；而 MySQL / SQL Server / Oracle 直接用<b>源别名</b>
        /// （<c>new</c> / <c>source</c>）引用源列，列名是源查询的输出列名（属性名 <c>LotNo</c>）。
        /// 两者不能混：给 <c>EXCLUDED</c> 翻成属性名会渲出 <c>EXCLUDED."LotNo"</c> ⇒ 无效列。
        /// </para>
        /// </summary>
        protected bool _upsertSourceUsesTargetColumnNames = false;

        /// <summary>渲染期美化配置；<c>null</c> = 单行输出（全默认）。由派生类赋值（见上）。</summary>
        protected SqlFormatOptions _format = null;

        /// <summary>
        /// 当前是否启用美化（换行/缩进/对齐）。
        /// <para>
        /// 注意与"逻辑括号"分开：<c>IsPretty</c> 只表示<b>排版</b>是否启用；
        /// 去括号由 <see cref="ShouldUseReadableParentheses"/> 单独判定（两个开关相互独立）。
        /// 也就是说可以"只调括号不排版"。
        /// </para>
        /// </summary>
        protected bool IsPretty
        {
            get { return _format != null && _format.Enabled; }
        }

        /// <summary>
        /// 当前是否按可读性输出逻辑括号（独立于 <see cref="IsPretty"/>；只对排版出口生效，单行出口恒为最简括号）。
        /// </summary>
        protected bool ShouldUseReadableParentheses
        {
            get { return _format != null && _format.ReadableParentheses; }
        }

        /// <summary>构造基类。</summary>
        /// <param name="dialect">目标方言。</param>
        protected RendererBase(IDialect dialect)
        {
            _dialect = dialect;
        }

        // ─────────────────────────── 派生类必须提供的四个入口（D193）───────────────────────────
        //
        // 这四件事**每个方言渲染器都必然要做**，只是写法不同。声明成抽象方法的唯一目的是：
        // 把「基类里的公共骨架」与「方言实现」之间的边界钉死 —— 基类只依赖这四个入口，
        // 不再需要知道任何 provider 类型。
        //
        // ⚠️ 加新方言时：**只实现这四个**，其余方法都从基类继承（需要不同就 override，
        //    基类里的方法都是 virtual）。若发现自己要改五个以上，说明该差异应上升为
        //    能力位或方言钩子，而不是在渲染器里各写一份。

        /// <summary>
        /// 渲染一个表达式节点（分派到各节点类型的具体写法）。
        /// <para><paramref name="parentPrecedence"/> 是父运算符优先级，用于决定要不要加括号。</para>
        /// </summary>
        protected abstract void RenderExpression(SqlNodeBase node, int parentPrecedence);

        /// <summary>渲染 FROM 子句里的一个表源（表/派生表/内联子查询/横向连接…）。</summary>
        protected abstract void RenderTableSource(FromNode node);

        /// <summary>
        /// 把<b>目标列名</b>翻成<b>源列名</b>（V92）。
        /// <para>
        /// <b>为什么会有两个名字</b>：<c>INSERT INTO t (lot_no) SELECT src.LotNo</c> ——
        /// INSERT 一侧用<b>物理列名</b>，SELECT / MERGE 的源引用一侧用源查询的输出列名
        /// （<c>Select</c> 到实体时就是<b>属性名</b>）。
        /// <see cref="UpsertNode.SourceColumnNames"/> 为 <c>null</c> 时两者相同
        /// （临时表通道按物理名建表），此时原样返回。
        /// </para>
        /// </summary>
        protected static string SourceColumnName(UpsertNode node, string targetColumnName)
        {
            if (node.SourceColumnNames == null || node.Columns == null)
            {
                return targetColumnName;
            }

            for (int i = 0; i < node.Columns.Count; i++)
            {
                if (string.Equals(node.Columns[i].ColumnName, targetColumnName, StringComparison.OrdinalIgnoreCase))
                {
                    return node.SourceColumnNames[i];
                }
            }

            return targetColumnName;
        }

        /// <summary>把一条 SELECT 内联成子查询体（不含外层括号）。</summary>
        protected abstract void RenderInlineSubQuery(SelectNode subQuery);

        /// <summary>二元运算符的 SQL 文本（如 <c>+</c> / <c>||</c> / <c>MOD</c>）。</summary>
        protected abstract string GetOperatorText(BinaryOperator op);

        // ─────────────────────────── 抽象边界停在哪（重要）───────────────────────────
        //
        // 本类只收「**叶子与子句**」级骨架：表达式、子句拼装、分页尾、窗口帧、取模/位运算之外的
        // 通用节点写法。**语句骨架故意留在派生类**（`Render` / `RenderStatementCore` /
        // `RenderFrom` / `RenderSelect` / `RenderJoins`）—— 它们逐字相同不假，但要搬就得再开
        // 7 个钩子（RenderInsert / RenderUpdate / RenderDelete / RenderUpsert / RenderSetOperation /
        // RenderApply / RenderPoolTableSource），而买到的是每份约 100 行。
        //
        // 这条边界不是偷懒，是为「加新方言」保留的：钩子越多，新方言越要读完基类才知道
        // 自己该实现什么；而语句骨架恰恰是同族方言差异最大的地方（Oracle 的 INSERT ALL、
        // MySQL 的 ON DUPLICATE KEY 都在那一层），留着各写反而更清楚。

        /// <summary>当前正在渲染的线程 id（0 = 空闲）。</summary>
        private int _renderOwner;

        /// <summary>同线程重入深度（只在持有者线程上访问，不需要原子）。</summary>
        private int _renderDepth;

        /// <summary>
        /// 进入渲染：<b>同一实例不允许两个线程同时渲染</b>。
        /// <para>
        /// <b>为什么需要这个守卫</b>：渲染器实例挂在 <c>WaahDBLContext</c> 上复用，
        /// <c>_sql</c> / <c>_parameters</c> / <c>_statementDepth</c> / <c>_upsertTargetAlias</c>
        /// 全是<b>实例字段</b>。两个线程同时渲染会互相覆盖 —— 实测的结果不是「拿到错 SQL」
        /// 那么温和，而是 <see cref="System.Text.StringBuilder"/> 内部抛
        /// <c>ArgumentOutOfRangeException: chunkLength</c>，报文完全指不到真正原因
        /// （用户只会以为库有 bug）。
        /// </para>
        /// <para>
        /// <b>为什么不加锁自动串行化</b>：Context 按 DbContext 语义设计为单线程使用，
        /// 事务、临时表、连接状态都绑在它上面；悄悄加锁会让人误以为「并发共享是受支持的」，
        /// 而在事务跨线程时照样出错。显式报错比假装支持更安全。
        /// </para>
        /// <para>
        /// 允许<b>同一线程重入</b>（判据是持有者线程 id，不是「已被占用」）：
        /// 将来若有内部路径回到公开渲染入口，不会误伤。
        /// </para>
        /// </summary>
        protected void EnterRender()
        {
            int me = Environment.CurrentManagedThreadId;
            int owner = System.Threading.Interlocked.CompareExchange(ref _renderOwner, me, 0);

            if (owner == 0 || owner == me)
            {
                _renderDepth++;
                return;
            }

            throw new NotSupportedException(
                "同一个 WaahDBLContext 上的渲染器不支持多线程并发使用（当前 " + me
                + " 号线程，渲染中的是 " + owner + " 号线程）。"
                + "渲染器的 SQL 容器、参数表、语句嵌套深度都是 Context 级实例状态，"
                + "并发会互相覆盖 —— 实测会破坏 StringBuilder 内部状态，"
                + "抛出与你代码无关的 ArgumentOutOfRangeException。"
                + "两条出路：① 每个线程 / Task 用独立的 WaahDBLContext（推荐，与 DbContext 语义一致）；"
                + "② 若确实要共享，请用 lock 把「查询构建 + 执行」整段串行化。"
                + "注意：同一 Context 的事务、临时表、连接状态同样不能跨线程。",
                "并发渲染",
                _dialect == null ? null : _dialect.Name,
                null);
        }

        /// <summary>退出渲染（与 <see cref="EnterRender"/> 成对，须在 <c>finally</c> 里调用）。</summary>
        protected void ExitRender()
        {
            _renderDepth--;

            if (_renderDepth <= 0)
            {
                _renderDepth = 0;
                System.Threading.Volatile.Write(ref _renderOwner, 0);
            }
        }

        /// <summary>
        /// 渲染 OUTPUT/RETURNING 子句（若投影列非空）。
        /// </summary>
        protected void RenderOutputClause(IList<OutputColumn> output)
        {
            if (output == null || output.Count == 0)
            {
                return;
            }

            IOutputDialect outputDialect = _dialect as IOutputDialect;
            if (outputDialect == null)
            {
                throw new NotSupportedException(
                    "当前方言 " + _dialect.Name + " 不支持 OUTPUT/RETURNING。",
                    "OUTPUT",
                    _dialect.Name,
                    null);
            }

            // 方言返回的子句可能带前后空格，这里归一化：恰好一个前导空格，尾随空格由调用方处理。
            string clause = outputDialect.RenderOutputClause(output).Trim();
            _sql.Append(' ').Append(clause);
        }

        /// <summary>
        /// 判断集合运算的操作数是否需要括号（V44：委托给方言感知的公共判据）。
        /// </summary>
        protected bool NeedsSetOperandParentheses(SqlNodeBase operand, SetOperation parentOperation, bool isLeft)
        {
            SetOperationNode nested = operand as SetOperationNode;
            if (nested == null)
            {
                return false;
            }

            return SetOperationParenthesisRules.NeedParentheses(
                nested.Operation,
                parentOperation,
                isLeft,
                SetOperationParenthesisRules.ResolveModel(_dialect));
        }

        /// <summary>
        /// <b>右操作数</b>渲染时应传的「父优先级」—— 结合性修正（D185）。
        /// <para>
        /// <b>为什么只看优先级不够</b>：括号判定原本是 <c>子优先级 &lt; 父优先级</c>，
        /// 于是<b>同级</b>的右操作数永远不背包。对左结合的 SQL 运算符，这在右侧会改变语义：
        /// <c>a - (b + c)</c> 渲染成 <c>a - b + c</c>（值 8 而非 2）、
        /// <c>a / (b * c)</c> 渲染成 <c>a / b * c</c>（值 9 而非 1）。
        /// 五库真库探针（2026-11-09）五家全中，是<b>静默算错结果</b>。
        /// </para>
        /// <para>
        /// <b>做法</b>：把右操作数的要求抬一级（<c>precedence + 1</c>），
        /// 于是「同级 ⇒ 加括号、更紧的乘法级 ⇒ 不加」自动成立：
        /// <c>a - b * c</c> 仍是 <c>a - b * c</c>（乘除优先级更高，不加），
        /// <c>a - (b + c)</c> 变成 <c>a - (b + c)</c>。
        /// </para>
        /// <para>
        /// <b>为什么不一律抬级</b>：<c>+</c> / <c>AND</c> / <c>OR</c> 是可结合的 ——
        /// <c>a + (b + c)</c>、<c>a + (b - c)</c>、<c>a AND (b AND c)</c> 与去掉括号逐字等价，
        /// 抬级会凭空多出 <c>a + (b + c)</c> 这种噪音，破坏金样与可读性取向。
        /// </para>
        /// <para>
        /// ★ <b>乘号也抬级</b>：<c>a * (b / c)</c> 在实数上等于 <c>a * b / c</c>，
        /// 但整数除法是截断的（<c>2 * (7 / 2)</c> = 6，而 <c>2 * 7 / 2</c> = 7）——
        /// 只有用户真写了右嵌套括号才会走到，代价是一个多余的括号，收益是不静默改值。
        /// </para>
        /// <para>
        /// ⚠️ <b>只作用于右操作数</b>：左操作数在左结合运算符下恒安全
        /// （<c>(a - b) - c</c> 与 <c>a - b - c</c> 等价），抬级只会凭空加括号。
        /// </para>
        /// </summary>
        /// <param name="op">父节点的运算符。</param>
        /// <param name="precedence">父节点的优先级。</param>
        protected static int RightOperandPrecedence(BinaryOperator op, int precedence)
        {
            switch (op)
            {
                case BinaryOperator.Add:
                case BinaryOperator.And:
                case BinaryOperator.Or:
                    return precedence;

                default:
                    // Subtract / Divide / Multiply / Modulo / 比较 / LIKE：
                    // 同级右操作数必须背包，抬一级即可（更紧的子表达式仍不背包）。
                    return precedence + 1;
            }
        }

        /// <summary>
        /// 按 A2 对齐输出一个列块（供 SELECT 列表、INSERT 列名、CTE 列名复用）。
        /// </summary>
        /// <param name="texts">各项已渲染文本。</param>
        /// <param name="leading">行首关键字（仅第一行写；后续行靠缩进对齐）。</param>
        protected void EmitColumnBlock(IList<string> texts, string leading)
        {
            if (texts == null || texts.Count == 0)
            {
                return;
            }

            // V68 方案 B：列块排版（换行/对齐）已由 SqlPostProcessor 的重排版引擎统一接管，
            // 渲染器只负责按逗号分隔直写单行，不再做任何分行/对齐。
            for (int i = 0; i < texts.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(texts[i]);
            }
        }

        /// <summary>
        /// 把一次渲染动作的结果取成纯文本（用独立子缓冲，避免污染主缓冲）。
        /// <para>
        /// 与 <see cref="RenderToText"/> 的区别：本方法接受"动作委托"而非节点，
        /// 因此可以给任意渲染片段（如一个 SelectItem）单独开子缓冲量宽。
        /// 参数照旧并入主参数集合，保证参数编号连续。
        /// </para>
        /// </summary>
        /// <param name="render">实际渲染动作（内部写的是子缓冲）。</param>
        protected string RenderToTextOf(Action render)
        {
            SqlWriter sub = new SqlWriter(null);
            SqlWriter saved = _sql;
            List<ParameterSpec> savedParams = _parameters;
            List<ParameterSpec> subParams = new List<ParameterSpec>();

            _sql = sub;
            _parameters = subParams;

            try
            {
                render();

                for (int i = 0; i < subParams.Count; i++)
                {
                    savedParams.Add(subParams[i]);
                }

                return sub.ToString();
            }
            finally
            {
                _sql = saved;
                _parameters = savedParams;
            }
        }

        /// <summary>
        /// 把一条「冲突时更新」赋值表达式的<b>值</b>渲染成文本，供「跳过无变化」比较使用（D252）。
        /// <para>
        /// <b>为什么不能拿「源列」去比</b>：<c>.OnlyUpdateWhenChanged()</c> 的语义是
        /// 「<b>算出来的新值</b>与旧值不同才写」，而旧实现比的是 <c>source.col ≠ target.col</c>（源列 vs 旧值）。
        /// 当 <c>WhenMatched</c> 的赋值不是「直接取源列」时，两者不是一回事：
        /// <c>.WhenMatched((e, i) =&gt; new T { Qty = e.Qty + i.Qty })</c> 配 <c>OnlyUpdateWhenChanged</c>，
        /// 在 <c>i.Qty == e.Qty</c> 时源列「无变化」⇒ 跳过，但实际要写的是 <c>2 × e.Qty</c>
        /// —— <b>静默少更新</b>。所以比较对象必须是赋值表达式本身。
        /// </para>
        /// <para>
        /// 用 <see cref="RenderToTextOf"/> 渲染到子缓冲：同一个表达式只渲染一次，
        /// 多条件展开（NULL 安全的三个分支）复用这段文本，不会重复收集参数。
        /// </para>
        /// </summary>
        /// <param name="assignment">更新赋值。</param>
        /// <param name="node">当前 UPSERT 节点（供源列名映射）。</param>
        /// <param name="targetAliasPrefix">目标旧值的前缀文本（含点号或空串）。</param>
        /// <param name="sourceAliasPrefix">源新值的前缀文本（含点号；PG/SQLite 是 <c>EXCLUDED.</c>）。</param>
        /// <param name="sourceUsesTargetNames">源前缀是否按<b>目标列名</b>解析（PG/SQLite 的 <c>EXCLUDED</c> 是）。</param>
        protected string RenderAssignmentValue(
            SetAssignment assignment,
            UpsertNode node,
            string targetAliasPrefix,
            string sourceAliasPrefix,
            bool sourceUsesTargetNames)
        {
            if (assignment == null || assignment.Value == null)
            {
                return null;
            }

            // ★ 必须临时建立<b>哨兵上下文</b>（D252）：赋值表达式里对 <c>existing</c> / <c>incoming</c>
            //   的引用是哨兵别名（<c>\u0001upsert_target</c> / <c>\u0001upsert_source</c>），
            //   只有 <c>RenderColumn</c> 在 <c>_upsertSourceAlias != null</c> 时才把它们换成真实前缀。
            //   而「跳过无变化」的判断发生在 UPDATE SET 的 finally 之后（哨兵已复位），
            //   不临时设置就会把哨兵当普通别名 quote 出来（真库表现为「无效列」）。
            string savedSourceAlias = _upsertSourceAlias;
            string savedTargetAlias = _upsertTargetAlias;
            UpsertNode savedNode = _upsertSourceNode;
            bool savedUsesTargetNames = _upsertSourceUsesTargetColumnNames;

            _upsertSourceAlias = sourceAliasPrefix;
            _upsertTargetAlias = targetAliasPrefix;
            _upsertSourceNode = node;
            _upsertSourceUsesTargetColumnNames = sourceUsesTargetNames;

            try
            {
                return RenderToTextOf(delegate { RenderExpression(assignment.Value, PrecedenceLowest); });
            }
            finally
            {
                _upsertSourceAlias = savedSourceAlias;
                _upsertTargetAlias = savedTargetAlias;
                _upsertSourceNode = savedNode;
                _upsertSourceUsesTargetColumnNames = savedUsesTargetNames;
            }
        }

        /// <summary>
        /// 渲染语句级 <c>FOR UPDATE</c> 子句（主计划 §4.15）。
        /// 仅 PG/MySQL/Oracle 用（SQL Server 走表级提示；SQLite 不实现本协议 ⇒ 不渲染）。
        /// </summary>
        protected void RenderForUpdate(SelectNode node)
        {
            if (node.ForUpdateTargets.Count == 0)
            {
                return;
            }

            // ★ V53（乙档兜底）：FOR UPDATE 只能出现在**顶层** SELECT 上 —— 构建期已有
            //   Expressions/LockScopeGuard 拦同一件事，这里是渲染期第二道防线，
            //   兜住任何绕过构建期钩子的路径（双保险）。
            //   ★ 判据看「本次渲染的语句嵌套深度」，不看向上层要一个标志 —— 渲染器不得用实例字段
            //     承载「上一次调用的中间判定」（V46 的 RendererReentrancyTests 就是为这条立的闸门）。
            if (_statementDepth > 1 && !_dialect.Capabilities.SupportsForUpdateInSubquery)
            {
                throw new NotSupportedException(
                    "FOR UPDATE 只能出现在顶层 SELECT 上 —— " + _dialect.Name
                        + " 不允许把它带进非顶层位置（当前语句嵌套深度 " + _statementDepth
                        + "：集合运算操作数 / CTE 定义体 / 派生表 / 内联子查询之一）。"
                        + "Oracle 官方 SELECT 页原文：\"You can specify this clause only in a"
                        + " top-level SELECT statement, not in subqueries.\"。"
                        + "本库在渲染期否决，而不是把这条 SQL 发给库。三条出路："
                        + "① 去掉 Lock(…)；② 把锁放到外层那条顶层语句上；"
                        + "③ 换用允许在子查询 / CTE 里加锁的方言（见 DialectCapabilities."
                        + "SupportsForUpdateInSubquery）。",
                    "FOR UPDATE 挂非顶层 SELECT（渲染期兜底）",
                    _dialect.Name,
                    null);
            }

            ILockDialect lockDialect = _dialect as ILockDialect;
            if (lockDialect == null)
            {
                // ★ V50B §4：不实现 ILockDialect 的方言 = 不支持锁 ⇒ 一律**不渲染**（不抛）。
                //   省略方向恒为「锁得更紧或不变」（SQLite 写事务锁整库、其余走 MVCC），故安全。
                return;
            }

            // ★ V52 A2：整条语句**一次**调用 —— 多目标由方言内部 join 成一条子句。
            //   此前是"逐别名各调一次、每次返回完整子句"，两个别名就产出
            //   「FOR UPDATE FOR UPDATE」（Oracle 直接 ORA-00933，PG/MySQL 同样非法）。
            // ★ V52 A3：Oracle 的 OF 需要列名，已在构建期解析并随 LockTarget 带入。
            string clause = lockDialect.RenderForUpdateClause(node.LockType, node.ForUpdateTargets);
            _sql.Append(clause);
        }

        protected string GetJoinKeyword(JoinType type)
        {
            // 兜底能力门禁：外层链已在 MultiTableQueryBuilder.Join 拦过，但内层
            // （子查询 / WithApply 内层）经 SqlExpressionTranslator.HandleInnerJoin
            // 直接 new JoinNode，不经过那里 —— 而这里是所有 JOIN 渲染的必经点。
            JoinCapabilityGuard.EnsureSupported(_dialect, type);

            switch (type)
            {
                case JoinType.Inner: return "INNER JOIN";
                case JoinType.Left: return "LEFT JOIN";
                case JoinType.Right: return "RIGHT JOIN";
                case JoinType.Full: return "FULL JOIN";
                case JoinType.Cross: return "CROSS JOIN";
                default:
                    throw new System.InvalidOperationException("未识别的 JOIN 类型 " + type + "。");
            }
        }

        /// <summary>
        /// 渲染 frame 子句：<c>{ROWS|RANGE|GROUPS} BETWEEN start AND end</c>（或单边界形态）。
        /// 帧类型由 <see cref="SqlNode.WindowFrameKind"/> 决定（ROWS / RANGE / GROUPS）；
        /// 「能不能用」由能力位在构建期拦（见 SqlExpressionTranslator.ValidateWindowFrame）。
        /// </summary>
        /// <summary>
        /// 帧类型关键字。五家关键字完全一致（ANSI 范畴），差异只在「谁支持」——
        /// 那属于构建期门禁（<c>SqlExpressionTranslator.ValidateWindowFrame</c>），渲染器不做判定。
        /// </summary>
        protected static string WindowFrameKindText(SqlNode.WindowFrameKind kind)
        {
            switch (kind)
            {
                case SqlNode.WindowFrameKind.Rows: return "ROWS";
                case SqlNode.WindowFrameKind.Range: return "RANGE";
                case SqlNode.WindowFrameKind.Groups: return "GROUPS";
                default:
                    throw new System.InvalidOperationException("未识别的 frame 类型 " + kind + "。");
            }
        }

        protected void RenderWindowFrame(WindowFrameSpec frame)
        {
            _sql.Append(WindowFrameKindText(frame.Kind)).Append(' ');

            if (frame.End == null)
            {
                // 单边界形态：{KIND} <start>（等价于 BETWEEN <start> AND CURRENT ROW）。
                RenderWindowFrameBound(frame.Start);
            }
            else
            {
                _sql.Append("BETWEEN ");
                RenderWindowFrameBound(frame.Start);
                _sql.Append(" AND ");
                RenderWindowFrameBound(frame.End);
            }

            RenderWindowFrameExclude(frame.Exclude);
        }

        /// <summary>
        /// 帧的排除子句（<c>EXCLUDE CURRENT ROW / GROUP / TIES / NO OTHERS</c>）。
        /// <para>
        /// 它是<b>紧跟在边界之后</b>的一层（<c>ROWS BETWEEN … AND … EXCLUDE …</c>），
        /// <b>单边界形态也允许</b> —— 所以两条路径都得过这里（早先把排除漏在 return 之后会直接丢掉）。
        /// </para>
        /// <para>
        /// 「谁支持」不在这里判定：SQL Server / MySQL 由构建期门禁拦下（能力位
        /// <c>SupportsWindowFrameExclude</c>），渲染器只负责输出。
        /// </para>
        /// </summary>
        protected void RenderWindowFrameExclude(SqlNode.WindowFrameExclusion exclude)
        {
            switch (exclude)
            {
                case SqlNode.WindowFrameExclusion.None:
                    return;

                case SqlNode.WindowFrameExclusion.CurrentRow:
                    _sql.Append(" EXCLUDE CURRENT ROW");
                    return;

                case SqlNode.WindowFrameExclusion.Group:
                    _sql.Append(" EXCLUDE GROUP");
                    return;

                case SqlNode.WindowFrameExclusion.Ties:
                    _sql.Append(" EXCLUDE TIES");
                    return;

                case SqlNode.WindowFrameExclusion.NoOthers:
                    _sql.Append(" EXCLUDE NO OTHERS");
                    return;

                default:
                    throw new System.InvalidOperationException("未识别的 frame 排除子句 " + exclude + "。");
            }
        }

        protected void RenderWindowFrameBound(WindowFrameBound bound)
        {
            switch (bound.Kind)
            {
                case WindowFrameBoundKind.UnboundedPreceding:
                    _sql.Append("UNBOUNDED PRECEDING");
                    return;

                case WindowFrameBoundKind.UnboundedFollowing:
                    _sql.Append("UNBOUNDED FOLLOWING");
                    return;

                case WindowFrameBoundKind.CurrentRow:
                    _sql.Append("CURRENT ROW");
                    return;

                case WindowFrameBoundKind.Preceding:
                    _sql.Append(bound.Offset.Value.ToString(CultureInfo.InvariantCulture)).Append(" PRECEDING");
                    return;

                case WindowFrameBoundKind.Following:
                    _sql.Append(bound.Offset.Value.ToString(CultureInfo.InvariantCulture)).Append(" FOLLOWING");
                    return;

                default:
                    throw new System.InvalidOperationException("未识别的 frame 边界 " + bound.Kind + "。");
            }
        }

        protected static string GetWindowFunctionName(WindowFunctionKind kind)
        {
            switch (kind)
            {
                case WindowFunctionKind.RowNumber: return "ROW_NUMBER";
                case WindowFunctionKind.Rank: return "RANK";
                case WindowFunctionKind.DenseRank: return "DENSE_RANK";
                case WindowFunctionKind.Ntile: return "NTILE";
                case WindowFunctionKind.Sum: return "SUM";
                case WindowFunctionKind.Average: return "AVG";
                case WindowFunctionKind.Count: return "COUNT";
                case WindowFunctionKind.Min: return "MIN";
                case WindowFunctionKind.Max: return "MAX";
                case WindowFunctionKind.Lag: return "LAG";
                case WindowFunctionKind.Lead: return "LEAD";
                case WindowFunctionKind.FirstValue: return "FIRST_VALUE";
                case WindowFunctionKind.LastValue: return "LAST_VALUE";
                case WindowFunctionKind.NthValue: return "NTH_VALUE";
                case WindowFunctionKind.PercentRank: return "PERCENT_RANK";
                case WindowFunctionKind.CumeDist: return "CUME_DIST";
                default:
                    throw new System.InvalidOperationException("未识别的窗口函数 " + kind + "。");
            }
        }

        protected static string GetAggregateName(AggregateKind kind)
        {
            switch (kind)
            {
                case AggregateKind.Count: return "COUNT";
                case AggregateKind.Sum: return "SUM";
                case AggregateKind.Average: return "AVG";
                case AggregateKind.Min: return "MIN";
                case AggregateKind.Max: return "MAX";
                default:
                    throw new System.InvalidOperationException("未识别的聚合函数 " + kind + "。");
            }
        }

        protected void RenderColumn(ColumnNode node)
        {
            // V70（Upsert）：哨兵列引用 → 方言的「目标旧值 / 源新值」列前缀（已含点号或空串）。
            if (_upsertTargetAlias != null && node.Alias == UpsertNode.TargetColumnAlias)
            {
                _sql.Append(_upsertTargetAlias);
                _sql.Append(_dialect.QuoteIdentifier(node.ColumnName));
                return;
            }

            if (_upsertSourceAlias != null && node.Alias == UpsertNode.SourceColumnAlias)
            {
                _sql.Append(_upsertSourceAlias);
                _sql.Append(_dialect.QuoteIdentifier(
                    (_upsertSourceNode != null && !_upsertSourceUsesTargetColumnNames)
                        ? SourceColumnName(_upsertSourceNode, node.ColumnName)
                        : node.ColumnName));
                return;
            }

            if (!string.IsNullOrEmpty(node.Alias))
            {
                _sql.Append(_dialect.QuoteIdentifier(node.Alias)).Append('.');
            }

            _sql.Append(_dialect.QuoteIdentifier(node.ColumnName));
        }

        protected void RenderLiteral(LiteralNode node)
        {
            if (node.Value == null)
            {
                throw new NotSupportedException(
                    "LiteralNode 不接受 null —— 它只承载**语法位置**的字面量（LIMIT / TOP 的行数等）。"
                    + "SQL 的 NULL 值请用参数表达：查询参数、Sql.Param 的值、闭包变量都会被参数化；"
                    + "确实要在 SQL 文本里写字面 NULL 时，用 Sql.Raw<T>(\"NULL\") 拼进去。",
                    "字面量",
                    _dialect.Name,
                    null);
            }

            Type type = node.Value.GetType();

            // 只支持数字：字面量仅用于语法位置（LIMIT/TOP 的行数等）。
            // 布尔没有跨库统一写法（SQL Server 1/0、PG true/false），故不受理。
            if (type == typeof(int)
                || type == typeof(long)
                || type == typeof(short)
                || type == typeof(byte))
            {
                _sql.Append(Convert.ToString(node.Value, CultureInfo.InvariantCulture));
                return;
            }

            if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
            {
                // 必须走不变文化：否则受 locale 影响会把 1.5 写成 1,5。
                _sql.Append(Convert.ToString(node.Value, CultureInfo.InvariantCulture));
                return;
            }

            throw new NotSupportedException(
                "字面量不支持类型 " + type.Name + "（只受理数字）。"
                + "两条出路：① 若这是「值位置」，改用参数化（ParamNode）——值位置一律参数化是铁律；"
                + "② 若确需该形态的语法字面量，请提出补充需求。",
                "字面量",
                _dialect.Name,
                null);
        }

        /// <summary>
        /// 判断节点的顶层运算符是否为 AND（即"多个条件的 AND 组合"）。
        /// </summary>
        protected static bool IsTopLevelAnd(SqlNodeBase node)
        {
            BinaryNode binary = node as BinaryNode;
            return binary != null && binary.Operator == BinaryOperator.And;
        }

        /// <summary>
        /// NOT 的操作数是否需要括号。
        /// <para>
        /// 开关关闭时（机械形态）：一元/二元表达式一律加括号。
        /// 开关开启时（可读性形态）：<b>只有组合条件（AND/OR 或嵌套 NOT）才加括号</b>，
        /// 原子（列/字面量/参数）与<b>单条件比较</b>都不加 —— 后者对应需求定案
        /// 「NOT 原子不加括号」，输出 <c>NOT "col" = @p0</c> 而非 <c>NOT ("col" = @p0)</c>，
        /// 语义完全等价（NOT 的优先级低于比较运算符，五库一致）。
        /// </para>
        /// </summary>
        protected bool NeedsNotParentheses(SqlNodeBase operand)
        {
            if (operand is UnaryNode)
            {
                return true;
            }

            BinaryNode binary = operand as BinaryNode;
            if (binary == null)
            {
                return false;
            }

            if (ShouldUseReadableParentheses)
            {
                // 只有 AND/OR 组合才需要括号；单条件比较不加。
                return binary.Operator == BinaryOperator.And || binary.Operator == BinaryOperator.Or;
            }

            return true;
        }

        protected NotSupportedException UnsupportedNode(SqlNodeBase node, string family)
        {
            return new NotSupportedException(
                "渲染器不认识" + family + "节点类型 " + node.GetType().FullName + "。"
                + "这通常意味着新增了 SqlNode 却没有在渲染器里补对应渲染分支。",
                "SqlNode 渲染",
                _dialect.Name,
                null);
        }

        protected virtual void RenderFunction(FunctionNode node)
        {
            IFunctionDialect functionDialect = _dialect as IFunctionDialect;
            if (functionDialect == null)
            {
                throw new NotSupportedException(
                    "当前方言 " + _dialect.Name + " 未实现 IFunctionDialect，无法翻译标量函数 "
                    + node.Function + "。这通常是 provider 漏实现自己宣称的能力。",
                    "标量函数",
                    _dialect.Name,
                    null);
            }

            List<string> arguments = new List<string>(node.Arguments.Count);
            for (int i = 0; i < node.Arguments.Count; i++)
            {
                arguments.Add(RenderToText(node.Arguments[i]));
            }

            _sql.Append(functionDialect.RenderFunction(node.Function, arguments, node.MetaArguments));
        }

        protected virtual void RenderBetween(BetweenNode node)
        {
            RenderExpression(node.Operand, PrecedenceComparison);

            _sql.Append(node.Negated ? " NOT BETWEEN " : " BETWEEN ");
            RenderExpression(node.Low, PrecedenceAdditive);
            _sql.Append(" AND ");
            RenderExpression(node.High, PrecedenceAdditive);
        }

        protected virtual void RenderLike(LikeNode node)
        {
            RenderExpression(node.Operand, PrecedenceComparison);

            _sql.Append(node.Negated ? " NOT LIKE " : " LIKE ");
            RenderExpression(node.Pattern, PrecedenceComparison);

            _sql.Append(_dialect.LikeEscapeClause(node.EscapeChar));
        }

        protected virtual void RenderSelectItem(SelectItem item)
        {
            RenderExpression(item.Expression, PrecedenceLowest);

            if (string.IsNullOrEmpty(item.Alias))
            {
                return;
            }

            // 同名省略：纯列引用且别名与数据库列名 Ordinal 相等时省略 AS——
            // 结果集列名不变，物化不受影响。表达式列（函数/运算/窗口）与改名场景照常输出 AS。
            ColumnNode column = item.Expression as ColumnNode;
            if (column != null
                && string.Equals(column.ColumnName, item.Alias, StringComparison.Ordinal))
            {
                return;
            }

            _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(item.Alias));
        }

        /// <summary>
        /// 美化模式下渲染 SELECT 列块：先各自渲染到临时缓冲量宽，再按 A2（跨行最宽项）对齐输出。
        /// <para>
        /// 之所以"先量后写"：对齐要求知道<b>整块</b>的最宽项，而渲染是流式的。
        /// 做法是把每列渲染到独立子缓冲拿到纯文本，再一次性排版，因此不需要二次遍历 AST。
        /// </para>
        /// </summary>
        protected virtual void RenderSelectItemsPretty(IList<SelectItem> items)
        {
            List<string> texts = new List<string>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                SelectItem item = items[i];
                texts.Add(RenderToTextOf(delegate { RenderSelectItem(item); }));
            }

            EmitColumnBlock(texts, "SELECT ");
        }

        /// <summary>
        /// 渲染 OR 的一侧：顶层是 AND 组合则加括号，单条件/原子则不加。
        /// <para>
        /// 判据是"顶层运算符是不是 AND"，与节点类型无关，因此<b>不需要给 SqlNode 加优先级字段</b>，
        /// 也不改动任何 SqlNode 定义。
        /// </para>
        /// </summary>
        protected virtual void RenderOrOperand(SqlNodeBase operand)
        {
            if (IsTopLevelAnd(operand))
            {
                _sql.Append('(');
                RenderExpression(operand, PrecedenceLowest);
                _sql.Append(')');
                return;
            }

            RenderExpression(operand, PrecedenceOr);
        }

        protected virtual void RenderIn(InNode node)
        {
            RenderExpression(node.Operand, PrecedenceComparison);

            _sql.Append(node.Negated ? " NOT IN (" : " IN (");

            for (int i = 0; i < node.Values.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                RenderExpression(node.Values[i], PrecedenceLowest);
            }

            _sql.Append(')');
        }

        protected virtual void RenderExists(ExistsNode node)
        {
            _sql.Append(node.Negated ? "NOT EXISTS (" : "EXISTS (");
            RenderInlineSubQuery(node.SubQuery);
            _sql.Append(')');
        }

        protected virtual void RenderCase(CaseNode node)
        {
            _sql.Append("CASE");

            // V39 §2：简单式的操作数落在 CASE 与首个 WHEN 之间（CASE col WHEN …）。
            // 搜索式 Operand == null ⇒ 与历史输出逐字节相同。
            if (node.Operand != null)
            {
                _sql.Append(" ");
                RenderExpression(node.Operand, PrecedenceLowest);
            }

            for (int i = 0; i < node.Whens.Count; i++)
            {
                CaseWhen when = node.Whens[i];
                _sql.Append(" WHEN ");
                RenderExpression(when.Condition, PrecedenceLowest);
                _sql.Append(" THEN ");
                RenderExpression(when.Result, PrecedenceLowest);
            }

            if (node.Else != null)
            {
                _sql.Append(" ELSE ");
                RenderExpression(node.Else, PrecedenceLowest);
            }

            _sql.Append(" END");
        }

        protected virtual void RenderAggregate(AggregateNode node)
        {
            _sql.Append(GetAggregateName(node.Kind));
            _sql.Append('(');

            if (node.IsDistinct)
            {
                _sql.Append("DISTINCT ");
            }

            if (node.Filter == null)
            {
                if (node.Argument == null)
                {
                    // COUNT(*) 无参数形态。
                    _sql.Append('*');
                }
                else
                {
                    RenderExpression(node.Argument, PrecedenceLowest);
                }
            }
            else
            {
                // ★ D204：条件聚合统一改写成 CASE。
                //
                //   语义来源是 SQL 标准的 `agg(x) FILTER (WHERE c)`，但 MySQL / SQL Server /
                //   Oracle 都没有这个语法（真库实测：三家直接语法错）。而 CASE 改写五家等价
                //   —— 真库逐项对比过 SUM / COUNT(*) / AVG / COUNT(DISTINCT) / 字符串聚合，
                //   以及「全不满足」时的 SUM=NULL、COUNT=0、字符串聚合=NULL。
                //
                //   关键在于**省略 ELSE**：不满足的行贡献 NULL，而所有聚合都忽略 NULL ——
                //   这正是「不参与」的唯一可移植表达。写成 ELSE 0 会让 COUNT 变成 COUNT(*)、
                //   让 AVG 把不合格行算成 0，是静默错值。
                //
                //   为什么不按方言分叉（PG / SQLite 输出原生 FILTER）：那会让同一份查询在
                //   五家产生不同 SQL 文本，而本库的目标恰恰是「用户不用想方言」；
                //   AST 里保留了 node.Filter，将来要输出原生形态只需改这里一处。
                _sql.Append("CASE WHEN ");
                RenderExpression(node.Filter, PrecedenceLowest);
                _sql.Append(" THEN ");

                if (node.Argument == null)
                {
                    // COUNT(*) FILTER (WHERE c) ⇒ COUNT(CASE WHEN c THEN 1 END)
                    // 这里的 1 是「计数标记」而不是用户数据，故直接内联（不参数化）。
                    _sql.Append('1');
                }
                else
                {
                    RenderExpression(node.Argument, PrecedenceLowest);
                }

                _sql.Append(" END");
            }

            _sql.Append(')');
        }

    /// <summary>
        /// 把节点渲染为纯文本片段（不写入主输出），供函数参数等"子片段"场景复用。
        /// </summary>
        protected virtual string RenderToText(SqlNodeBase node)
        {
            // 用一个独立的 SqlWriter + 参数列表渲染子片段，
            // 渲染完后把子片段里产生的参数并入主参数集合（函数实参里的 ParamNode 一样要绑定）。
            //
            // ⚠️ 子片段必须压平在单行：COUNT(*)、ROW_NUMBER() OVER(...) 这类函数实参
            //    若内部换行会把括号结构拆碎、无法阅读。故进子缓冲前强制单行模式（EnterSingleLine），
            //    出来再恢复——这是美化功能下唯一需要跨缓冲区传递的状态。
            SqlWriter subSql = new SqlWriter(_format);
            List<ParameterSpec> subParams = new List<ParameterSpec>();

            SqlWriter savedSql = _sql;
            List<ParameterSpec> savedParams = _parameters;

            _sql = subSql;
            _parameters = subParams;

            try
            {
                RenderExpression(node, PrecedenceLowest);

                for (int i = 0; i < subParams.Count; i++)
                {
                    savedParams.Add(subParams[i]);
                }

                return subSql.ToString();
            }
            finally
            {
                _sql = savedSql;
                _parameters = savedParams;
            }
        }

        protected virtual void RenderInSubquery(InSubqueryNode node)
        {
            RenderExpression(node.Operand, PrecedenceComparison);
            _sql.Append(node.Negated ? " NOT IN (" : " IN (");
            RenderInlineSubQuery(node.SubQuery);
            _sql.Append(')');
        }

        protected virtual void RenderScalarSubquery(ScalarSubqueryNode node)
        {
            _sql.Append('(');
            RenderInlineSubQuery(node.SubQuery);
            _sql.Append(')');
        }

        /// <summary>
        /// 渲染分页子句。承接 <see cref="SelectNode"/> 与
        /// <see cref="SetOperationNode"/> 两个挂载点（V84）。
        /// </summary>
        protected virtual void RenderPagination(int? skip, int? take)
        {
            if (take.HasValue && skip.HasValue)
            {
                string clause = _dialect.SelectPagination(skip.Value, take.Value);
                _sql.Append(clause);
                return;
            }

            if (take.HasValue)
            {
                string clause = _dialect.SelectPagination(take.Value);
                _sql.Append(clause);
                return;
            }

            if (skip.HasValue)
            {
                // ⚠️ "只 Skip 不 Take" 的五库形态不统一（PG/SQLite 可裸 OFFSET，MySQL 需 LIMIT 极大值，
                //    SQL Server 需 OFFSET … FETCH 且必须有 ORDER BY）。
                //    形态分歧大且属罕见需求，M1 选择显式失败而非猜一种写法。
                //    ⚠️ 待拍板：是否补第二套分页模板（方言各出一个 "只 Skip" 模板）以支持该形态。
                throw new NotSupportedException(
                    "单用 Skip 而不给 Take 无法在五库上收敛成同一形态，已被显式否决。"
                    + "两条出路：① 补上 Take（Skip + Take 是五库一致的形态）；② 若确需「从第 N 行取到结尾」，"
                    + "走逃生舱（Db）手写该库的分页语句。",
                    "分页",
                    _dialect.Name,
                    null);
            }
        }

        protected virtual void RenderUnary(UnaryNode node, int parentPrecedence)
        {
            switch (node.Operator)
            {
                case UnaryOperator.Not:
                    _sql.Append("NOT ");
                    // NOT 的操作数若是一元/二元表达式，显式加括号（NOT (a AND b)、NOT (a > b)），
                    // 避免「NOT a > b」这类可读性差、且不同库可能解析歧义的输出。
                    // 简单列引用/字面量（原子）不加括号：NOT "col"。
                    //
                    // 去括号开关开启时收紧为"只有组合条件才加括号"：
                    //   NOT 列            → NOT "col"（原子）
                    //   NOT 列 = 值        → NOT "col" = @p0（单条件，不加括号）
                    //   NOT (a AND b)     → NOT ("a" = @p0 AND "b" = @p1)（多条件，加括号）
                    if (NeedsNotParentheses(node.Operand))
                    {
                        _sql.Append('(');
                        RenderExpression(node.Operand, PrecedenceLowest);
                        _sql.Append(')');
                    }
                    else
                    {
                        RenderExpression(node.Operand, PrecedenceLowest);
                    }

                    return;

                case UnaryOperator.Negate:
                    _sql.Append('-');
                    RenderExpression(node.Operand, PrecedenceAtom);
                    return;

                case UnaryOperator.IsNull:
                    RenderExpression(node.Operand, PrecedenceAtom);
                    _sql.Append(" IS NULL");
                    return;

                case UnaryOperator.IsNotNull:
                    RenderExpression(node.Operand, PrecedenceAtom);
                    _sql.Append(" IS NOT NULL");
                    return;

                default:
                    throw new NotSupportedException(
                        "渲染器不认识一元运算符 " + node.Operator + "。",
                        "一元运算",
                        _dialect.Name,
                        null);
            }
        }

        /// <summary>
        /// 最小括号化渲染（美化/去括号开关开启时走这条路）。
        /// <para>
        /// 规则（对应需求 S7 与三次追问的定案）：
        /// ① <b>AND 不背包</b>：AND 作为父节点时，AND 子节点直接平铺，
        ///    输出 <c>列1 = 值1 AND 列2 = 值2 AND 列3 = 值3</c>；
        /// ② <b>OR 侧判</b>：OR 的某一侧若顶层是 AND，则该侧加括号
        ///    （<c>列1 = 值1 OR (列2 = 值2 AND 列3 = 值3)</c>），单条件不加括号
        ///    （<c>列1 = 值1 OR 列2 = 值2</c>）；
        /// ③ 其余仍按优先级判背包，与历史行为一致，保证 <c>(a OR b) AND c</c> 不被误删。
        /// </para>
        /// </summary>
        protected virtual void RenderBinaryMinimal(BinaryNode node, int precedence, int parentPrecedence)
        {
            bool needParentheses = precedence < parentPrecedence;

            if (needParentheses)
            {
                _sql.Append('(');
            }

            if (node.Operator == BinaryOperator.Or)
            {
                // OR 两侧各自判断是否要因"顶层是 AND"而加括号。
                RenderOrOperand(node.Left);
                _sql.Append(" OR ");
                RenderOrOperand(node.Right);
            }
            else if (node.Operator == BinaryOperator.And)
            {
                // AND 平铺：子节点若是 AND，传 PrecedenceAnd 也不会背包（同级不背包），
                // 天然得到 `a AND b AND c` 的平铺形态。
                RenderExpression(node.Left, precedence);
                _sql.Append(" AND ");
                RenderExpression(node.Right, precedence);
            }
            else
            {
                RenderExpression(node.Left, precedence);
                _sql.Append(' ').Append(GetOperatorText(node.Operator)).Append(' ');
                // ★ D185：右操作数按结合性抬一级（同级右侧必须背包）。
                RenderExpression(node.Right, RightOperandPrecedence(node.Operator, precedence));
            }

            if (needParentheses)
            {
                _sql.Append(')');
            }
        }
    }
}
