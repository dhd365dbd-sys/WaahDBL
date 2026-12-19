using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using WaahDBL.Expressions;
using WaahDBL.Execution;
using WaahDBL.Materialize;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// 集合运算结果链实现（主计划 §4.6）。持有 SetOperationNode 树。
    /// <para>
    /// <b>V84 起</b>：<c>OrderBy</c>/<c>Skip</c>/<c>Take</c> 直接落在
    /// <see cref="SetOperationNode"/> 自身上，渲染成 <c>… UNION … ORDER BY … LIMIT …</c>，
    /// 不再外套一层 <c>SELECT * FROM (…) AS "sq"</c>。
    /// </para>
    /// <para>
    /// ★ 唯一还会包派生表的场合是<b>成员级 top-N</b>：
    /// 本链带着 <c>Skip/Take</c> 又要作为另一条集合运算的操作数时，
    /// 那半截分页属于「该成员自己的 query block」，必须封在成员内部
    /// （见 <see cref="ResolveLeftOperand"/> 与 <c>SetOperationMemberWrapper</c>）——
    /// 否则按 SQL 标准会作用到整个 compound 上。
    /// </para>
    /// </summary>
    /// <typeparam name="T">投影类型（左右两侧一致的列类型）。</typeparam>
    internal sealed class SetOperationBuilder<T> : ISetQuery<T>
    {
        private readonly WaahDBLContext _context;

        /// <summary>本条集合运算链的路由覆盖（D288），从来源继承。</summary>
        internal RouteOverride RouteOverride { get; set; }

        /// <summary>任一源表是临时表（D288）—— 集合运算同样要强制主库。</summary>
        internal bool IsTempSource { get; set; }
        private readonly IList<PropertyInfo> _resultProperties;

        /// <summary>
        /// 结果列的<b>真实形状</b>（列名 + CLR 类型，按列序）—— 列结构校验的判据。
        /// <para>
        /// ★ 与 <see cref="_resultProperties"/> 的分工：那个是<b>类型级</b>可写属性集，
        /// 只服务物化（逐属性 <c>SetValue</c>）；这个是<b>投影级</b>真实列集，只服务校验。
        /// 用类型级集合去校验会漏拦「部分投影」造成的列数/列义错位（详见
        /// <see cref="SetOperationColumnGuard"/> 的说明与两条实测记录）。
        /// </para>
        /// </summary>
        private readonly IList<ResultColumn> _resultColumns;

        /// <summary>
        /// 匿名类型的<b>唯一</b>公开构造（P0-a）。非 <c>null</c> ⇒ 物化走「构造参数按列序」。
        /// <para>
        /// 为什么要单独存一份：匿名类型的属性全是只读的，<see cref="_resultProperties"/> 因此
        /// 恒为空（它只收可写属性），而「为空」在 <see cref="ReadOne"/> 里原本等于「标量出口」——
        /// <c>Select(p =&gt; new { p.Id })</c> 的 <c>Int32</c> 会被硬转成匿名类型，
        /// 抛 <c>InvalidCastException</c>。判据与取值方式与 <c>ProjectionBuilder</c> 的 ③ 分支同源。
        /// </para>
        /// </summary>
        private readonly ConstructorInfo _ctor;

        /// <summary><see cref="_ctor"/> 的形参表（下标 = 结果列序）。</summary>
        private readonly ParameterInfo[] _ctorParams;

        private SqlNodeBase _setNode;
        private IList<OrderByItem> _orderBy;
        private int? _skip;
        private int? _take;

        internal SetOperationBuilder(
            WaahDBLContext context,
            SqlNodeBase setNode,
            IList<PropertyInfo> resultProperties,
            IList<ResultColumn> resultColumns)
        {
            _context = context;
            _setNode = setNode;
            _resultProperties = resultProperties;
            _resultColumns = resultColumns;
            _orderBy = new List<OrderByItem>();

            _ctor = ResolveAnonymousConstructor(resultProperties);
            _ctorParams = _ctor == null ? null : _ctor.GetParameters();
        }

        /// <summary>
        /// 匿名类型 ⇒ 找出按列序接值的那个构造；其它形状一律返回 <c>null</c>（保持原三条物化路径）。
        /// <para>
        /// 三条<b>同时</b>成立才认，缺一条都会错（两条反例都来自 <c>ProjectionBuilder</c> 的实测记录）：
        /// <list type="number">
        /// <item><b>非值类型</b> —— 否则 <c>decimal?</c> 会被当 DTO（它有 <c>HasValue</c>/<c>Value</c>
        /// 两个可写属性、外加一个参数个数恰好等于 1 的构造）⇒ 用户写 <c>decimal?</c> 却拿到 0；</item>
        /// <item><b>可写属性为空</b> —— 有可写属性说明它是 DTO，走 <c>SetValue</c> 那条路；</item>
        /// <item><b>确实是匿名类型</b> —— 否则 <c>string</c> 的 <c>string(char[])</c> 会被当匿名构造器
        /// <c>Invoke</c>，<c>Select(s =&gt; s.Name)</c> 直接炸。</item>
        /// </list>
        /// </para>
        /// <para>
        /// 匿名类型恒有<b>且仅有</b>一个公开构造（编译器按属性序生成），所以不必像
        /// <c>ProjectionBuilder</c> 那样按「参数个数 == 成员数」择优 —— 那时它要处理
        /// 「整实体展开后成员数 ≠ SELECT 列数」的去重场景（P28），本链没有这个前提。
        /// </para>
        /// </summary>
        private static ConstructorInfo ResolveAnonymousConstructor(IList<PropertyInfo> resultProperties)
        {
            Type type = typeof(T);

            if (type.IsValueType)
            {
                return null;
            }

            if (resultProperties != null && resultProperties.Count > 0)
            {
                return null;
            }

            if (!AnonymousTypes.Is(type))
            {
                return null;
            }

            ConstructorInfo[] constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            return constructors.Length == 1 ? constructors[0] : null;
        }

        /// <summary>
        /// 造一份<b>互不干扰</b>的副本（D165）。
        /// <para>
        /// <b>为什么必须复制</b>：<c>OrderBy</c> / <c>Skip</c> / <c>Take</c> / <c>Page</c> 此前是
        /// 「就地改字段 + <c>return this</c>」—— 链式写起来自然，但一旦把中间结果存进变量：
        /// </para>
        /// <code>
        /// var baseQuery = a.Union(b);
        /// var firstPage = baseQuery.Take(5);   // 与 baseQuery 是同一个对象
        /// var secondPage = baseQuery.Take(10); // 把 firstPage 也改成了 10
        /// </code>
        /// <para>
        /// 后一次调用会<b>静默改写前一次的结果</b>。这不符合链式 API 的普遍直觉（LINQ 的
        /// <c>Where/Take</c> 都返回新对象），而且这种错很难在评审里看出来 —— SQL 直到执行时才现形。
        /// </para>
        /// <para>
        /// ★ 节点（<c>_setNode</c>）是<b>共享只读</b>的：本类从不就地改它，
        /// 每次追加都经 <see cref="CreateCompound"/> 新建。所以副本之间共享同一棵子树是安全的。
        /// </para>
        /// </summary>
        private SetOperationBuilder<T> Clone()
        {
            SetOperationBuilder<T> copy =
                new SetOperationBuilder<T>(_context, _setNode, _resultProperties, _resultColumns);

            for (int i = 0; i < _orderBy.Count; i++)
            {
                copy._orderBy.Add(_orderBy[i]);
            }

            copy._skip = _skip;
            copy._take = _take;
            copy.RouteOverride = RouteOverride;
            copy.IsTempSource = IsTempSource;
            return copy;
        }

        private SetOperationBuilder<T> Combine(SetOperation op, SetOperationBuilder<T> right)
        {
            // ★ V44 门禁：在「文法里没有括号档」的方言（SQLite）上，需要显式分组的集合运算
            //   无法用 SQL 表达 —— 构建期拦下，而不是产出一条一定跑不通的 SQL。
            //   （CTE 侧无需接线：CteBody 的每个体都是单查询，右操作数恒为叶子。）
            SetOperationParenthesisGuard.Require(_setNode, op, right._setNode, _context.Dialect);

            // ★ V53（甲档 · 集合运算轴的**追加**落点）：左操作数可能已经是成链的 SetOperationNode
            //   ⇒ 守卫内部**递归**收集（只查顶层两个节点会漏掉 `a UNION b UNION c` 深处那一处）。
            LockScopeGuard.EnsureNoLockInSetOperation(_setNode, right._setNode, _context.Dialect);

            // ★ 列结构校验：与 CombineProjection（复合 op 叶）必须同源。
            //   两个 ISetQuery<T> 的 T 相同**并不**保证列结构相同 —— T 是结果类型，
            //   而投影可以是「部分投影」：同一个 DTO 既可能投影成 1 列（只赋 Id），
            //   也可能投影成 2 列（Id + Name）。类型相等 ⇒ 编译器放行 ⇒ 没有这道校验的话，
            //   产物是「2 列 UNION 1 列」，要到数据库才报错，违背「构建期否决」。
            SetOperationColumnGuard.Require(_resultColumns, right._resultColumns, _context.Dialect);

            // ★ D-4：成员自带排序/分页 ⇒ 包派生表（左操作数可能还是带 top-N 的叶子；
            //   右操作数在本路径恒为 SetOperationNode，Wrap 会原样返回）。
            return new SetOperationBuilder<T>(
                _context,
                CreateCompound(
                    ResolveLeftOperand(),
                    op,
                    SetOperationMemberWrapper.Wrap(right._setNode, _context.Dialect)),
                _resultProperties,
                _resultColumns)
            {
                RouteOverride = RouteOverride,
                IsTempSource = IsTempSource,
            };
        }

        /// <summary>
        /// 把<b>接收者这一侧</b>落成可用作集合运算操作数的节点。
        /// <para>
        /// 分三种情形：
        /// ① 本链上没有挂起的 <c>OrderBy/Skip/Take</c> ⇒ 交给
        ///    <see cref="SetOperationMemberWrapper.Wrap"/>（叶子成员自带的排序分页在那里处理，
        ///    <see cref="SetOperationNode"/> 原样返回）；
        /// ② 有挂起的分页（<c>Skip</c>/<c>Take</c>）⇒ 先用 <see cref="WrapSetOperation"/> 落成
        ///    <c>SELECT * FROM (…) AS "sq" ORDER BY … LIMIT …</c>，再包一层派生表
        ///    ⇒ <c>SELECT * FROM (…) AS "__u"</c>；
        /// ③ 有挂起的 <c>OrderBy</c> 但没有分页 ⇒ 与叶子成员同一规则：构建期否决。
        /// </para>
        /// <para>
        /// ★ <b>为什么必须落盘</b>：<c>_orderBy</c> / <c>_skip</c> / <c>_take</c> 三个字段是
        /// 「挂起状态」，读它们的地方有两处 —— 渲染末端的
        /// <see cref="ResolveTopNode"/>（挂到 compound 自己的 <see cref="SetOperationNode"/> 上），
        /// 以及这里的 <see cref="WrapSetOperation"/>（封成<b>成员</b>的派生表）。
        /// 此前 <c>Combine</c> 直接取 <c>_setNode</c>、两处都不读，
        /// 于是 <c>a.Union(b).Take(5).UnionAll(c)</c> 里的 <c>Take(5)</c> <b>被静默丢弃</b>
        /// —— 构建期不报错、运行期返回更多行，属「静默错结果」。
        /// </para>
        /// </summary>
        /// <returns>可直接参与集合运算的节点。</returns>
        private SqlNodeBase ResolveLeftOperand()
        {
            bool hasOrdering = _orderBy != null && _orderBy.Count > 0;
            bool hasLimiting = _skip.HasValue || _take.HasValue;

            if (!hasOrdering && !hasLimiting)
            {
                return SetOperationMemberWrapper.Wrap(_setNode, _context.Dialect);
            }

            // 只带 ORDER BY 不带分页：包成派生表也不保证顺序，与叶子成员同一规则 —— 否决。
            if (!hasLimiting)
            {
                throw SetOperationMemberWrapper.OrderingWithoutLimit(_context.Dialect);
            }

            SelectNode pending = WrapSetOperation();

            // SQL Server 的 OFFSET/FETCH 是语法级要求（必须配 ORDER BY），
            // 在这里也过一道 —— 否则会渲染出一条一定跑不通的 SQL。
            PaginationOrderByGuard.Require(pending, _context.Dialect, "集合运算成员分页");

            return SetOperationMemberWrapper.BuildDerivedTable(pending);
        }

        public ISetQuery<T> Union(ISetQuery<T> other)
        {
            return Combine(SetOperation.Union, RequireBuilder(other));
        }

        public ISetQuery<T> UnionAll(ISetQuery<T> other)
        {
            return Combine(SetOperation.UnionAll, RequireBuilder(other));
        }

        public ISetQuery<T> Intersect(ISetQuery<T> other)
        {
            return Combine(SetOperation.Intersect, RequireBuilder(other));
        }

        public ISetQuery<T> Except(ISetQuery<T> other)
        {
            return Combine(SetOperation.Except, RequireBuilder(other));
        }

        // ═══════════ 追加「叶子」成员（右操作数 = 一条投影查询）═══════════
        // 上面 4 个收 ISetQuery<T>（复合 op 复合），下面 4 个收 IProjection<TResult>（复合 op 叶）。
        // 两者不歧义：ISetQuery 不实现 IProjection，实参类型唯一决定候选。

        public ISetQuery<TResult> Union<TResult>(IProjection<TResult> other)
        {
            return CombineProjection(SetOperation.Union, other);
        }

        public ISetQuery<TResult> UnionAll<TResult>(IProjection<TResult> other)
        {
            return CombineProjection(SetOperation.UnionAll, other);
        }

        public ISetQuery<TResult> Intersect<TResult>(IProjection<TResult> other)
        {
            return CombineProjection(SetOperation.Intersect, other);
        }

        public ISetQuery<TResult> Except<TResult>(IProjection<TResult> other)
        {
            return CombineProjection(SetOperation.Except, other);
        }

        /// <summary>
        /// 追加一条投影查询作为右操作数（「复合 op 叶」那条边）。
        /// <para>
        /// 与 <see cref="Combine"/> 的分工：那个收 <see cref="ISetQuery{T}"/>（复合 op 复合），
        /// 这里收 <see cref="IProjection{TResult}"/>。两条路都必须走同一套
        /// 括号门禁 / 锁门禁 / 列结构校验 / 成员包裹，只是「从哪取节点」不同。
        /// </para>
        /// <para>
        /// ★ <b><c>TResult</c> 与 <c>T</c> 无关</b>：C# 没有类型参数相等约束，所以
        /// <c>TResult</c> 完全由实参推断。两边列结构是否一致由
        /// <see cref="SetOperationColumnGuard"/> 在<b>构建期</b>校验（列数 + 列名 + 类型）。
        /// </para>
        /// </summary>
        private ISetQuery<TResult> CombineProjection<TResult>(SetOperation op, IProjection<TResult> other)
        {
            ProjectionBuilder<TResult> projection = other as ProjectionBuilder<TResult>;
            if (projection == null)
            {
                throw new NotSupportedException(
                    "集合运算的右操作数必须是由 db.From(...).Select(...) 产生的投影查询。"
                    + "若你传的是另一条集合运算链，请用不带泛型实参的 Union/UnionAll/Intersect/Except 重载。",
                    "集合运算",
                    _context.Dialect.Name,
                    null);
            }

            // 门禁三连，顺序与既有 Combine 保持一致：先文法可行性，再锁，最后列结构。
            SetOperationParenthesisGuard.Require(_setNode, op, projection.SetNode, _context.Dialect);
            LockScopeGuard.EnsureNoLockInSetOperation(_setNode, projection.SetNode, _context.Dialect);

            // ★ 判据是「投影的真实列」，不是「结果类型的可写属性集」——
            //   后者在部分投影下与实际渲染列不等价，会让列数/列义错误静默通过。
            SetOperationColumnGuard.Require(_resultColumns, projection.ResultColumns, _context.Dialect);

            // D-4：成员自带排序/分页 ⇒ 包派生表（左可能是带 top-N 的叶子，右也可能是）。
            //      左若在本链上已追加 OrderBy/Skip/Take（尚未落盘）由 ResolveLeftOperand 一并处理。
            SetOperationNode setNode = CreateCompound(
                ResolveLeftOperand(),
                op,
                SetOperationMemberWrapper.Wrap(projection.SetNode, _context.Dialect));

            // 结果列用 **TResult 的**：返回的是 ISetQuery<TResult>，物化按它逐位置 SetValue。
            // （列结构已校验与左侧一致，用哪边都等价；用右侧语义更直白。）
            return new SetOperationBuilder<TResult>(
                _context,
                setNode,
                projection.ResultProperties,
                projection.ResultColumns)
            {
                // ★ B46 / D324：链 → 链 的交接同样要带（与 :163 / :197 逐字同款）。
                RouteOverride = RouteOverride,
                IsTempSource = IsTempSource
            };
        }

        /// <summary>
        /// 第三条边：<b>叶 × 链</b>（<c>leaf.Except(chain)</c>，D165）。
        /// <para>
        /// 此前只有两条边 —— 「叶 op 叶」（<c>ProjectionBuilder.Combine</c>）与
        /// 「链 op 链」（<see cref="Combine"/>）／「链 op 叶」（<see cref="CombineProjection{TResult}"/>）——
        /// 于是 <c>a.Except(b.Except(c))</c> 在类型层面写不出来（右操作数是 ISetQuery 不是 IProjection）。
        /// </para>
        /// <para>
        /// 门禁顺序与另外两条边<b>逐字同源</b>：列结构 → 括号 → 锁 → 成员包裹。
        /// 少一道就会出现「这条边放行、那条边拦住」的不一致。
        /// </para>
        /// </summary>
        /// <param name="context">上下文。</param>
        /// <param name="leafNode">左侧叶子的语句节点。</param>
        /// <param name="leafColumns">左侧叶子的真实投影列（列结构校验用）。</param>
        /// <param name="op">算子。</param>
        /// <param name="right">右侧已成的链。</param>
        /// <param name="routeOverride">左侧叶子的路由覆盖（可为 null）—— 交接时必须带（B46 / D324）。</param>
        /// <param name="isTempSource">左侧叶子是否来自临时表（B46 / D324）。</param>
        /// <returns>新的集合运算链。</returns>
        internal static ISetQuery<T> CombineLeafWithChain(
            WaahDBLContext context,
            SqlNodeBase leafNode,
            IList<ResultColumn> leafColumns,
            SetOperation op,
            SetOperationBuilder<T> right,
            RouteOverride routeOverride,
            bool isTempSource)
        {
            SetOperationColumnGuard.Require(leafColumns, right._resultColumns, context.Dialect);
            SetOperationParenthesisGuard.Require(leafNode, op, right._setNode, context.Dialect);
            LockScopeGuard.EnsureNoLockInSetOperation(leafNode, right._setNode, context.Dialect);

            // D-4：两侧成员自带排序/分页都要包派生表（与其余两条边同一规则）。
            SqlNodeBase leftWrapped = SetOperationMemberWrapper.Wrap(leafNode, context.Dialect);
            SqlNodeBase rightWrapped = SetOperationMemberWrapper.Wrap(right._setNode, context.Dialect);

            SetOperationNode compound = CreateCompound(leftWrapped, op, rightWrapped);

            // 结果列用右侧（= 返回类型的来源）那一份，与 CombineProjection 保持一致。
            return new SetOperationBuilder<T>(
                context, compound, right._resultProperties, right._resultColumns)
            {
                // ★ B46 / D324：交接必须带覆盖与临时表来源。
                //   ★ 左侧优先、其次右侧（`leaf.Except(chain)` 两条边都可能带覆盖）：
                //     左侧是调用方正在写的这条链，它的意图更直接；右侧的覆盖只在
                //     `leaf.Except(db.UseMaster()…)` 这种写法里才存在。
                //     这是**保守取舍**（修前是彻底丢失），不是精确语义 —— 两侧都有覆盖时取左侧。
                RouteOverride = routeOverride ?? right.RouteOverride,
                IsTempSource = isTempSource || right.IsTempSource
            };
        }

        private static SetOperationBuilder<T> RequireBuilder(ISetQuery<T> other)        {
            SetOperationBuilder<T> builder = other as SetOperationBuilder<T>;
            if (builder == null)
            {
                throw new NotSupportedException(
                    "集合运算的右操作数必须是同类型的集合查询。",
                    "集合运算",
                    null,
                    null);
            }

            return builder;
        }

        /// <summary>
        /// 追加排序（作用于整个集合运算结果）。连调即拼接。
        /// <para>
        /// 列必须写成编译期数组字面量：<c>.OrderBy(r =&gt; new object[] { r.A, r.B.Desc() })</c>。
        /// 排序项只能是<b>结果列</b>（compound 层没有表别名空间）—— 而 <typeparamref name="T"/>
        /// 由接收者给出，故这里**不写泛型实参**（投影结果常是匿名类型，写不出来）。
        /// </para>
        /// </summary>
        public ISetQuery<T> OrderBy(Expression<Func<T, object[]>> columns)
        {
            // ★ D165：先复制再改，返回值是新实例 —— 中间结果可以安全复用/分支。
            return Clone().AddOrderBy(columns, typeof(T));
        }

        /// <summary>
        /// 按结果列排序，并<b>显式声明结果类型</b>（与不带泛型的重载同义）。
        /// <para>
        /// <b>为什么加了泛型也不会歧义</b>：C# 不能从匿名 lambda 反推泛型方法的类型参数 ⇒
        /// <c>.OrderBy(r =&gt; …)</c> 时本候选<b>推断失败自动退出</b>，只剩非泛型那个；
        /// <c>.OrderBy&lt;OrderRow&gt;(r =&gt; …)</c> 才走这里。与
        /// <see cref="IProjection{TResult}.OrderBy{TTable}"/> 的共存机制完全相同。
        /// </para>
        /// <para>
        /// ★ <c>TResult</c> 是自由类型参数，与接收者的 <typeparamref name="T"/> 无关 ⇒
        /// 只在「显式换了类型」时校验它与当前结果列的列结构（列数 + 列名 + 类型）；
        /// 同类型必然一致，直接跳过反射。
        /// </para>
        /// </summary>
        public ISetQuery<T> OrderBy<TResult>(Expression<Func<TResult, object[]>> columns)
        {
            if (typeof(TResult) != typeof(T))
            {
                SetOperationColumnGuard.RequireType(_resultColumns, typeof(TResult), _context.Dialect);
            }

            return Clone().AddOrderBy(columns, typeof(TResult));
        }

        private ISetQuery<T> AddOrderBy(LambdaExpression key, Type resultType)
        {
            if (key == null)
            {
                throw new ArgumentNullException("key");
            }

            // 排序表达式里的成员 = 集合运算结果的列。
            // ★ V84：**不传表别名** —— 排序最终挂在 SetOperationNode 上，渲染成
            //   `… UNION … ORDER BY "Col"`。compound 层没有表别名空间，
            //   传 "sq" 会渲染出 `"sq"."Col"` 而外层根本没有 sq。
            //   （挂起状态在成员级 top-N 场景仍可能被包成派生表，裸列名在那层也解析得到。）
            // 参数的最终编号由渲染期的 RenderParameter 统一分配（跨成员/子片段连续递增），
            // 这里的收集器只负责承载「值 + 类型」，名字不会被写进 SQL —— 所以各链各建一份不会撞名。
            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                ResultTableMetadata.Build(resultType), null, new ParameterCollector(), _context.Dialect);

            int before = _orderBy.Count;

            // W32：走 TranslateOrderByItems 而非 Translate —— 通用管道不认 .Asc(…) / .Desc(…) 标记。
            translator.TranslateOrderByItems(key, _orderBy, "OrderBy");

            RequireResultColumnKeys(before);
            return this;
        }

        /// <summary>
        /// 集合运算的 <c>ORDER BY</c> 只能引用<b>结果列本身</b>（裸列），不能用表达式（D181）。
        /// <para>
        /// 这不是本库的取舍，而是 SQL 标准对 compound 的限制 —— 真库实测（2026-11-08）：
        /// SQL Server 报「ORDER BY items must appear in the select list if the statement contains
        /// a UNION, INTERSECT or EXCEPT operator」、Oracle 报 <c>ORA-01785</c>、
        /// PostgreSQL 报「无效的 UNION/INTERSECT/EXCEPT ORDER BY 子句」（0A000）、
        /// SQLite 报「1st ORDER BY term does not match any column in the result set」；
        /// <b>只有 MySQL 放行</b>。
        /// </para>
        /// <para>
        /// 故构建期否决（否则就是「MySQL 能跑、其余四家报错」的静默差异），给出两条改法。
        /// </para>
        /// </summary>
        private void RequireResultColumnKeys(int fromIndex)
        {
            for (int i = fromIndex; i < _orderBy.Count; i++)
            {
                if (_orderBy[i].Expression is SqlNode.ColumnNode)
                {
                    continue;
                }

                throw new NotSupportedException(
                    "集合运算（UNION / INTERSECT / EXCEPT）之后的 ORDER BY 只能引用结果列本身，"
                    + "不能用表达式（CASE WHEN / 算术 / 函数都算表达式）。四家数据库都拒绝"
                    + "（SQL Server「ORDER BY items must appear in the select list…」、"
                    + "Oracle ORA-01785、PostgreSQL 0A000、SQLite「does not match any column in the result set」），"
                    + "只有 MySQL 放行。两条出路：① 把这个表达式在<b>两侧</b>都投影成同一列"
                    + "（Select 里起同名别名），再按该结果列排序；② 先各自排好序再合并。",
                    "集合运算排序",
                    _context.Dialect.Name,
                    null);
            }
        }

        public ISetQuery<T> Skip(int count)
        {
            PageRange.RequireNonNegative("count", count);

            // Skip(0) 是 no-op，见 ProjectionBuilder.Skip 的同款说明。
            SetOperationBuilder<T> copy = Clone();
            copy._skip = count == 0 ? (int?)null : count;
            return copy;
        }

        public ISetQuery<T> Take(int count)
        {
            PageRange.RequireNonNegative("count", count);
            SetOperationBuilder<T> copy = Clone();
            copy._take = count;
            return copy;
        }

        /// <summary>
        /// 分页糖（V38 / D48 / D165）：<c>Page(k, n) ≡ Skip((k-1)*n).Take(n)</c>；1-based，越界抛。
        /// 第 1 页不设置 Skip ⇒ 不留多余 <c>OFFSET 0</c>。
        /// <para>
        /// ★ <b>D210：与 <c>Skip</c>/<c>Take</c> 是覆盖关系，第 1 页会清掉已设置的 Skip</b> ——
        /// 此前只在 <c>skip &gt; 0</c> 时赋值，<c>.Skip(50).Page(1, 5)</c> 会静默留在 OFFSET 50。
        /// </para>
        /// </summary>
        /// <param name="pageNumber">页码（1-based）。</param>
        /// <param name="pageSize">每页行数。</param>
        /// <returns>新的链（不修改当前实例）。</returns>
        public ISetQuery<T> Page(int pageNumber, int pageSize)
        {
            int skip = PageRange.ComputeSkip(pageNumber, pageSize);

            SetOperationBuilder<T> copy = Clone();

            // 无条件赋值（0 ⇒ null），与 ProjectionBuilder.Page 同一口径（D210）。
            copy._skip = skip > 0 ? (int?)skip : null;
            copy._take = pageSize;
            return copy;
        }

        /// <summary>
        /// 在集合运算结果上再投影一层（D165）。
        /// <para>
        /// <b>产物形态</b>：<c>SELECT &lt;投影&gt; FROM (A UNION B) AS "sq"</c> ——
        /// 必须包一层派生表，因为投影要引用「集合运算的结果列」，而 compound 没有表别名空间。
        /// </para>
        /// <para>
        /// ★ <b>CTE 必须提前摘出来</b>：WITH 是语句级定义，留在派生表内部会渲染成
        /// <c>SELECT … FROM (WITH … SELECT …) sq</c>，五方言全非法（子查询里不允许 WITH）。
        /// 走 <see cref="BuildCompoundForCount(List{CteNode})"/> 正是干这件事的。
        /// </para>
        /// <para>
        /// ★ <b>不允许与尚未落地的 OrderBy / Skip / Take 同时使用</b>：投影会改变结果列名，
        /// 而挂起的排序键是按<b>旧</b>列名翻译的（裸列名），落到新的一层会引用不存在的列。
        /// 与其产出一条跑不通的 SQL，不如构建期否决并指路（先投影、再排序分页）。
        /// </para>
        /// </summary>
        /// <typeparam name="TResult">投影结果类型。</typeparam>
        /// <param name="selector">投影选择器（形参类型即当前结果类型 <typeparamref name="T"/>）。</param>
        /// <returns>投影链。</returns>
        public IProjection<TResult> Select<TResult>(Expression<Func<T, TResult>> selector)
        {
            if (selector == null)
            {
                throw new ArgumentNullException("selector");
            }

            bool hasOrdering = _orderBy != null && _orderBy.Count > 0;
            bool hasLimiting = _skip.HasValue || _take.HasValue;
            if (hasOrdering || hasLimiting)
            {
                throw new NotSupportedException(
                    "集合运算结果上的 Select 不能与尚未落地的 OrderBy / Skip / Take 同时使用："
                    + "投影会改变结果列名，而排序键是在投影**之前**按旧列名翻译的，"
                    + "落到新的一层会引用一个不存在的列。"
                    + "请改成「先投影、再排序分页」：.Union(...).Select(...).OrderBy(...).Take(n)。",
                    "集合运算投影",
                    _context.Dialect.Name,
                    null);
            }

            // 结果列的类型形状：compound 没有表对象，借结果类型的属性表当「虚拟表」。
            // 列名取属性名 —— 与集合运算的列名约定一致（SetOperationColumnGuard 已保证两侧列名相同）。
            TableInfo sourceTable = ResultTableMetadata.Build(typeof(T));

            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                sourceTable, DeriveAlias(), new ParameterCollector(), _context.Dialect);

            translator.Context = ExprContext.Select;

            IList<ProjectionBinding> bindings;
            IList<SelectItem> items = translator.TranslateProjection(selector.Body, true, out bindings);

            // compound 只保留集合运算本身（WITH 被摘到 hoisted 里）。
            List<CteNode> hoisted = new List<CteNode>();
            SqlNodeBase compound = BuildCompoundForCount(hoisted);

            SelectNode projectionNode = new SelectNode();
            for (int i = 0; i < hoisted.Count; i++)
            {
                projectionNode.With.Add(hoisted[i]);
            }

            projectionNode.From = new FromNode(compound, DeriveAlias());

            for (int i = 0; i < items.Count; i++)
            {
                projectionNode.Items.Add(items[i]);
            }

            return new ProjectionBuilder<TResult>(
                _context,
                projectionNode,
                ProjectionShape.WritableProperties(typeof(TResult)),
                ProjectionShape.DeclaredTypes(selector, typeof(TResult)),
                bindings,
                null,
                new ParameterCollector())
            {
                // ★ B46 / D324：集合运算结果上再投影（`ISetQuery<T>.Select<TResult>`，公开 API）
                //   也要带 —— 否则 `UseMaster()...Union(...).Select(x => x)` 静默落副本。
                RouteOverride = RouteOverride,
                IsTempSource = IsTempSource
            };
        }

        /// <summary>
        /// 派生表别名。与 <see cref="Count"/> / <see cref="Any"/> / <see cref="WrapSetOperation"/>
        /// 用同一个名字（<c>"sq"</c>）—— 同一层里只会出现一个派生表，不会撞名；
        /// 换名字的唯一后果是各处产物形态不一致，调试时更难对照。
        /// </summary>
        private static string DeriveAlias()
        {
            return "sq";
        }

        /// <summary>
        /// 渲染完整产物：单行 SQL 加参数清单（不执行）。
        /// <para>
        /// <b>P31 起这是渲染的唯一出口</b>：单行 SQL 与参数清单一次交齐，
        /// 不再有只交付文本的方法（只要文本写 <c>ToRendered().Sql</c>）。
        /// </para>
        /// </summary>
        /// <returns>SQL 文本与参数清单的二元组。</returns>
        public RenderedSql ToRendered()
        {
            return Render();
        }

        /// <summary>
        /// 渲染<b>美化后</b>的完整产物：多行 SQL 加参数清单（不执行）。
        /// </summary>
        /// <returns>美化后的 SQL 文本与参数清单的二元组。</returns>
        public RenderedSql ToRenderedPretty()
        {
            return RenderPretty();
        }

        public List<T> ToList()
        {
            RenderedSql rendered = Render();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            using (DbDataReader reader = command.ExecuteReader())
            {
                List<T> list = new List<T>();
                while (reader.Read())
                {
                    list.Add(ReadOne(reader));
                }

                return list;
            }
        }

        /// <summary>
        /// 流式读取（D236）—— 语义见 <see cref="ITerminal{T}.Stream"/>。
        /// <para>
        /// 集合运算的列对齐守卫（<c>SetOperationColumnGuard</c>）在 <c>Render()</c> 里跑，
        /// 所以两侧列数不一致仍是<b>调用点</b>抛，不会拖到枚举。
        /// </para>
        /// </summary>
        public IEnumerable<T> Stream()
        {
            RenderedSql rendered = Render();

            return QueryStream.Read<T>(
                _context,
                rendered,
                SqlStatementKind.Select,
                delegate(DbDataReader reader) { return ReadOne(reader); },
                // ★ B32 / D315：集合运算链的流式出口同样要带路由覆盖。
                RouteOverride);
        }

        /// <summary>
        /// 异步流式读取（D237）—— 语义见 <see cref="ITerminal{T}.StreamAsync"/>。
        /// </summary>
        public IAsyncEnumerable<T> StreamAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            RenderedSql rendered = Render();

            return new AsyncQueryStream<T>(
                _context,
                rendered,
                SqlStatementKind.Select,
                delegate(DbDataReader reader) { return ReadOne(reader); },
                cancellationToken,
                // ★ B32 / D315：异步同样要带。
                RouteOverride);
        }

        private T ReadOne(DbDataReader reader)
        {
            // ③ 匿名类型：构造参数按列序（★ P0-a）。
            //   必须排在「标量」之前 —— 匿名类型的可写属性为空，落到标量分支会把第一列的值
            //   硬转成整个匿名类型（InvalidCastException）。
            if (_ctor != null)
            {
                return ReadAnonymous(reader);
            }

            // 标量（单列）。
            if (_resultProperties == null || _resultProperties.Count == 0)
            {
                if (reader.IsDBNull(0))
                {
                    // ★ P27 守卫：集合运算的标量出口，与 ProjectionBuilder 同病灶。
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        DBNull.Value, typeof(T), "集合运算标量", _context.Dialect.Name);

                    return default(T);
                }

                object scalar = reader.GetValue(0);
                return (T)EntityReader.CoerceScalar(scalar, typeof(T));
            }

            // DTO：逐属性 set。
            // ★ D306：少列不许静默留 default（与投影 / OUTPUT 查询同一条判据）。
            //   ⚠️ 判据用 **_resultColumns.Count（投影列数）**，不是 _resultProperties.Count（类型属性数）：
            //   `Select(o => new OrderProbe { Id = o.Id, LotNo = o.LotNo })` 是**合法**的部分投影 ——
            //   用户显式只写了 2 个属性，剩下 3 个保持 default 是他的意图，不是静默错值。
            //   用属性数会把这种用法一刀切掉（实测：SetOperationAsyncTests 立刻就红了）。
            ResultShapeGuard.RequireEnoughColumns(
                _resultColumns.Count, reader.FieldCount, "集合运算", _context.Dialect.Name);

            T result = Activator.CreateInstance<T>();
            for (int i = 0; i < _resultProperties.Count && i < reader.FieldCount; i++)
            {
                PropertyInfo property = _resultProperties[i];

                if (reader.IsDBNull(i))
                {
                    // ★ P32 守卫：集合运算的 DTO 分支原先是一句裸的 continue ——
                    //   NULL 会被静默留成 default(T)，与 ProjectionBuilder 的 DTO 分支是同一个缺陷，
                    //   只是发生在「UNION/INTERSECT/EXCEPT 之后」这条独立物化路径上（两个物化器）。
                    //   集合运算结果没有 JOIN 上下文可传（node 传 null），消息里因此没有「可空表别名」段。
                    OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                        null, i, property.Name, property.PropertyType, _context.Dialect.Name);

                    continue;
                }

                object raw = reader.GetValue(i);
                property.SetValue(result, EntityReader.CoerceScalar(raw, property.PropertyType), null);
            }

            return result;
        }

        /// <summary>
        /// 匿名类型的物化：<b>构造参数按列序</b>接值（★ P0-a）。
        /// <para>
        /// 与 <c>ProjectionBuilder</c> 的 ③ 分支同一条规则、同一个转换器
        /// （<see cref="EntityReader.CoerceScalar"/>）—— 跨库差异（SQLite 把日期/唯一标识以
        /// text 返回、各家 numeric 精度、enum 底型）全在那一个函数里收口。这里另写一份转换，
        /// 就会变成「投影链能读、集合运算读不了」的第三个物化器。
        /// </para>
        /// <para>
        /// <b>可空性判据用构造形参类型</b>：匿名类型的形参类型<b>就是</b>属性的真实类型
        /// （<c>new { p.ShipDate }</c> ⇒ <c>DateTime?</c>），不像 <c>Select&lt;T, decimal?&gt;</c>
        /// 那样存在「用户声明侧比初始化表达式更宽」的情形（P27）—— 匿名类型写不出显式泛型实参，
        /// 那个缺口在<b>本链</b>不存在。
        /// </para>
        /// </summary>
        private T ReadAnonymous(DbDataReader reader)
        {
            if (_ctorParams.Length != reader.FieldCount)
            {
                // 构建期已保证两边列结构一致、渲染也不增删列，走到这里说明物化契约被破坏了
                // （例如将来有人给集合运算加「自动补列」）。宁可显式拒绝，也不按位置错位读。
                throw new NotSupportedException(
                    "集合运算结果的列数与投影类型的构造参数个数不一致：结果 " + reader.FieldCount
                    + " 列，构造参数 " + _ctorParams.Length + " 个。"
                    + "物化按列序接值，个数不符就无法保证列与参数一一对应。",
                    "集合运算物化",
                    _context.Dialect.Name,
                    null);
            }

            object[] args = new object[_ctorParams.Length];
            for (int i = 0; i < args.Length; i++)
            {
                if (reader.IsDBNull(i))
                {
                    // ★ 与 P25/P32 同一条守卫：NULL 装进非空值类型形参 ⇒ 抛，
                    //   否则 CLR 拆箱成 default（0 / false），静默错值。
                    //   集合运算结果没有 JOIN 上下文可传（node 传 null），消息里因此没有「可空表别名」段。
                    OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                        null, i, _ctorParams[i].Name, _ctorParams[i].ParameterType, _context.Dialect.Name);

                    args[i] = null;
                    continue;
                }

                args[i] = EntityReader.CoerceScalar(reader.GetValue(i), _ctorParams[i].ParameterType);
            }

            return (T)_ctor.Invoke(args);
        }

        public long Count()
        {
            RenderedSql rendered = StatementCompiler.Compile(
                _context, BuildCountNode(), null, "集合运算 Count", StatementCompiler.GuardSet.CteOnly);

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            {
                object raw = command.ExecuteScalar();
                if (raw == null || raw == DBNull.Value)
                {
                    return 0L;
                }

                return Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// 装配 <c>COUNT(*)</c> 的语句（同步 / 异步共用，D166）。
        /// <para>
        /// ★ compound 不能直接 COUNT —— 这层派生表是**语义必需**的，
        /// 与 V84 去掉的「排序分页外层包装」不是同一层。
        /// </para>
        /// <para>
        /// ★ V86：compound 的 WITH 是**语句级**定义，必须提到最外层。
        /// 留在派生表内部会渲染成 <c>SELECT COUNT(*) FROM (WITH … SELECT …) sq</c>，
        /// 而子查询里不允许 WITH（只有 CTE 体里可以）⇒ 五方言全报语法错。
        /// 注意是「摘出来」：<see cref="BuildCompoundForCount(List{CteNode})"/> 会把它从 compound 上清掉。
        /// </para>
        /// </summary>
        private SelectNode BuildCountNode()
        {
            List<CteNode> hoisted = new List<CteNode>();
            SqlNodeBase compound = BuildCompoundForCount(hoisted);

            SelectNode countNode = new SelectNode();
            for (int i = 0; i < hoisted.Count; i++)
            {
                countNode.With.Add(hoisted[i]);
            }

            countNode.From = new FromNode(compound, "sq");
            countNode.Items.Add(new SelectItem(new CountStarNode(), null));
            return countNode;
        }

        public bool Any()
        {
            // 与 Count() 同一行集定义（BuildCompoundForCount），只换执行方式：命中第一行即返回。
            return ExistsProbe.ExecuteProbe(_context, null, BuildAnyProbe(), RouteOverride);
        }

        // ─────────────────────────── 异步终态（D166）───────────────────────────

        /// <summary>
        /// 异步物化。渲染仍是同步的（<see cref="Render"/> 不碰 I/O），只有执行走 async。
        /// </summary>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>结果列表。</returns>
        public async Task<List<T>> ToListAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            RenderedSql rendered = Render();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                List<T> list = new List<T>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    list.Add(ReadOne(reader));
                }

                return list;
            }
        }

        /// <summary>异步计数。与 <see cref="Count"/> 共用 <see cref="BuildCountNode"/> 的装配。</summary>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>行数。</returns>
        public async Task<long> CountAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            RenderedSql rendered = StatementCompiler.Compile(
                _context, BuildCountNode(), null, "集合运算 Count", StatementCompiler.GuardSet.CteOnly);

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            {
                object raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (raw == null || raw == DBNull.Value)
                {
                    return 0L;
                }

                return Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>异步存在性判断。与 <see cref="Any"/> 共用同一份探测子查询。</summary>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>存在返回 true。</returns>
        public Task<bool> AnyAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            return ExistsProbe.ExecuteProbeAsync(_context, null, BuildAnyProbe(), RouteOverride, cancellationToken);
        }

        /// <summary>只渲染 <see cref="Any"/> 的产物，不执行 —— 测试与诊断出口。</summary>
        internal RenderedSql RenderAnySql()
        {
            return ExistsProbe.RenderProbeSql(_context, null, BuildAnyProbe());
        }

        /// <summary>
        /// 装配集合运算的存在性探测子查询。
        /// <para>
        /// compound 不能直接当 <see cref="ExistsNode"/> 的子查询（那里要求 <see cref="SelectNode"/>），
        /// 所以包一层派生表：<c>EXISTS (SELECT 1 FROM (A UNION B) AS "sq")</c>。
        /// 派生表别名与 <see cref="Count"/> 一致（<c>"sq"</c>），两处产物形态对得上。
        /// </para>
        /// </summary>
        private SelectNode BuildAnyProbe()
        {
            // ★ V86：WITH 跟着 compound 一起搬到 probe（再由 ExistsProbe.RenderOuter 提到最外层）。
            //   此前调用方传 `null` 当 withClauseSource，于是「引用 CTE 的集合运算」做 Any()
            //   会渲染出一条外层没有 WITH 定义、内层却引用 CTE 名的 SQL（数据库报对象不存在）。
            SelectNode probe = new SelectNode();
            List<CteNode> hoisted = new List<CteNode>();
            SqlNodeBase compound = BuildCompoundForCount(hoisted);


            for (int i = 0; i < hoisted.Count; i++)
            {
                probe.With.Add(hoisted[i]);
            }

            probe.From = new FromNode(compound, "sq");
            probe.Items.Add(new SelectItem(new LiteralNode(1), null));
            return probe;
        }

        /// <summary>
        /// 为 <see cref="Count"/> / <see cref="Any"/> 装配 compound，并把它的 WITH 定义
        /// <b>摘出来</b>交到 <paramref name="hoisted"/>（V86）。
        /// <para>
        /// ★ <b>为什么必须「摘」而不是只「复制」</b>：WITH 是语句级定义，留在派生表内部会渲染成
        /// <c>SELECT COUNT(*) FROM (WITH … SELECT …) sq</c> 或
        /// <c>EXISTS (SELECT 1 FROM (WITH … SELECT …) sq)</c> ——
        /// 两种形态五方言都非法（子查询里不允许 WITH）。只复制不清空的话，
        /// 外层拿到了一份、内层还在原地再输出一份。
        /// </para>
        /// <para>
        /// 清空是安全的：这里的 compound 由 <see cref="BuildCompoundForCount()"/> <b>新建</b>，
        /// 不是用户持有的节点。
        /// </para>
        /// </summary>
        private SqlNodeBase BuildCompoundForCount(List<CteNode> hoisted)
        {
            SqlNodeBase compound = BuildCompoundForCount();
            SetOperationNode.CollectWithInto(compound, hoisted);

            SetOperationNode setNode = compound as SetOperationNode;
            if (setNode != null)
            {
                setNode.With.Clear();
            }

            return compound;
        }

        /// <summary>
        /// 为 <see cref="Count"/> 装配 compound。
        /// <para>
        /// <b>只保留集合运算本身</b>（排序与分页都不挂）：<see cref="Count"/> 回答的是
        /// 「这次集合运算一共多少行」，与 <c>ORDER BY</c>（不影响行数）和 <c>Skip/Take</c>
        /// （那是取子集，不是数子集）都无关。
        /// </para>
        /// <para>
        /// ★ <b>为什么不把分页带进去</b>：想让「前 N 行计数」生效只能写
        /// <c>SELECT COUNT(*) FROM (… ORDER BY … LIMIT n) t</c>，而 <b>SQL Server 会静默忽略
        /// 派生表里的 <c>OFFSET … FETCH</c></b>（真库实测：期望 1 实得 2）⇒
        /// 四家尊重、SS 不尊重，跨库语义不一致。
        /// 若把分页挂在派生表外，SS 又要求 <c>ORDER BY</c> 与之同行 ⇒ 语义更乱。
        /// 所以统一按「全量计数」实现，行为五库一致；要「前 N 行有几行」请
        /// <c>.Take(n).ToList().Count</c>。
        /// </para>
        /// </summary>
        private SqlNodeBase BuildCompoundForCount()
        {
            SqlNodeBase node = _setNode;
            SetOperationNode setNode = node as SetOperationNode;
            if (setNode == null)
            {
                return node;
            }

            // ★ 分页 + Count/Any：构建期否决（V90）。
            //
            //   语义上 `Union(...).Take(2).Count()` 应该是 2，做法是把分页放进派生表：
            //     SELECT COUNT(*) FROM (… UNION … ORDER BY … OFFSET 0 ROWS FETCH NEXT 2 ROWS ONLY) sq
            //
            //   但真库实测（SQL Server）：这条 SQL **返回全表行数**。原因是派生表里的
            //   ORDER BY / OFFSET / FETCH 在外层只做 COUNT(*) 时被优化器消除（T-SQL 的经典行为：
            //   子查询的排序除非有 TOP 阻止扁平化，否则不保证生效）。PG / MySQL / Oracle / SQLite
            //   四家都返回 2 —— 于是同一个 API 换库就一个对一个错。
            //
            //   穷举过的替代写法都不成立：TOP 表达不了 Skip；ROW_NUMBER() 改写会让 Count 变成
            //   一条又长又难诊断的 SQL；多查一次 COUNT 再算 min/max 则是两条往返。
            //
            //   按项目铁律「不静默降级、不给出跨库不一致的结果」⇒ 构建期否决 + 指路。
            if (_skip.HasValue || _take.HasValue)
            {
                throw new NotSupportedException(
                    "集合运算结果上的 Count() / Any() 不支持分页（Skip / Take）："
                    + "分页作用于整个 compound，而把它放进派生表再包 COUNT(*) 时，"
                    + "SQL Server 的优化器会消除子查询里的 ORDER BY / OFFSET / FETCH —— "
                    + "实测返回的是分页前的总行数，其余四家返回分页后的行数，无法收敛成一致行为。"
                    + "两条出路：① 分页后的行数通常很小，直接 .ToList().Count；"
                    + "② 改用投影链：db.From<T>().Select(...).Take(n).Count()（那里已正确处理分页）。",
                    "集合运算分页与计数",
                    _context.Dialect.Name,
                    null);
            }

            return CreateCompound(setNode.Left, setNode.Operation, setNode.Right);
        }

        /// <summary>
        /// 把本链上挂起的 <c>OrderBy/Skip/Take</c> 落到节点上，得到可直接渲染的语句。
        /// <para>
        /// <b>V84 起的挂载点</b>：这三个状态属于<b>整个 compound</b>，落在
        /// <see cref="SetOperationNode"/> 自身上，渲染成
        /// <c>… UNION … ORDER BY … LIMIT …</c>；
        /// 不再像以前那样外套一层 <c>SELECT * FROM (…) AS "sq"</c>。
        /// </para>
        /// <para>
        /// ★ <b>必须新建节点</b>：<see cref="ISetQuery{T}.ToRendered"/> 与
        /// <see cref="ISetQuery{T}.ToList"/> 可以在同一个 builder 上连调，
        /// 就地改写 <c>_setNode</c> 会让第二次渲染把排序追加两遍。
        /// </para>
        /// </summary>
        private SqlNodeBase ResolveTopNode()
        {
            SetOperationNode setNode = _setNode as SetOperationNode;
            if (setNode == null)
            {
                // 成员包装形态（SelectNode）：本链已退化为单条 SELECT，With 自带。
                return _setNode;
            }

            bool hasOrdering = _orderBy != null && _orderBy.Count > 0;
            bool hasLimiting = _skip.HasValue || _take.HasValue;

            // ★ V86：**总是**新建 —— 即使没有排序分页，也要借这次新建把 WITH 提升上来
            //   （节点构造函数不自动收集，见 SetOperationNode.With 的说明）。
            SetOperationNode applied = CreateCompound(setNode.Left, setNode.Operation, setNode.Right);

            if (hasOrdering)
            {
                for (int i = 0; i < _orderBy.Count; i++)
                {
                    applied.OrderBy.Add(_orderBy[i]);
                }
            }

            applied.Skip = _skip;
            applied.Take = _take;
            return applied;
        }

        /// <summary>
        /// 造一个 compound，并把两侧操作数上的 WITH 定义<b>按引用</b>提升进来（V86）。
        /// <para>
        /// ★ <b>提升是显式动作</b>，不做在 <see cref="SetOperationNode"/> 的构造函数里：
        /// 那个节点也被 <c>CteBody</c> 用来表达 <c>WITH RECURSIVE t AS (锚点 UNION 递归成员)</c>，
        /// 递归成员自己就挂着 <c>t</c> 的定义。构造时无条件收集会把定义推进定义体内部，
        /// 渲染成 <c>… UNION WITH t AS (…)</c> —— 体内部不允许再出现 WITH。
        /// 只有经过本 builder（即「将成为一条完整语句」）的 compound 才该提升。
        /// </para>
        /// </summary>
        private static SetOperationNode CreateCompound(SqlNodeBase left, SetOperation op, SqlNodeBase right)
        {
            SetOperationNode node = new SetOperationNode(left, op, right);
            SetOperationNode.CollectWithInto(left, node.With);
            SetOperationNode.CollectWithInto(right, node.With);
            return node;
        }

        /// <summary>
        /// 把挂起的状态封成一条**成员级** <c>SELECT</c>：<c>SELECT * FROM (compound) AS "sq" [ORDER BY …] [LIMIT …]</c>。
        /// <para>
        /// ★ <b>只服务「本链要当另一个集合运算的操作数」这一种场合</b>
        /// （见 <see cref="ResolveLeftOperand"/>）—— 那半截排序分页属于该成员自己的
        /// query block，必须封在成员内部，否则会作用到外层 compound 上。
        /// 渲染末端的主路径<b>不再</b>走这个包装，排序分页直接挂 <see cref="SetOperationNode"/>。
        /// </para>
        /// </summary>
        private SelectNode WrapSetOperation()
        {
            SelectNode wrapper = new SelectNode();
            wrapper.From = new FromNode(_setNode, "sq");

            // 集合运算结果默认 SELECT *（Items 留空即渲染 *）。
            for (int i = 0; i < _orderBy.Count; i++)
            {
                wrapper.OrderBy.Add(_orderBy[i]);
            }

            wrapper.Skip = _skip;
            wrapper.Take = _take;
            return wrapper;
        }

        private RenderedSql Render()
        {
            return StatementCompiler.Compile(
                _context, ResolveTopNode(), null, "集合运算链渲染", StatementCompiler.GuardSet.SetOperation);
        }

        /// <summary>美化渲染（读 <c>WaahDBLOptions.Format</c>；未配置则与单行渲染等价）。</summary>
        private RenderedSql RenderPretty()
        {
            return StatementCompiler.Compile(
                _context, ResolveTopNode(), _context.FormatOptions, "集合运算链渲染", StatementCompiler.GuardSet.SetOperation);
        }

    }
}

