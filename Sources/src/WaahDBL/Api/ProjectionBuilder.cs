using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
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
    /// 投影查询链实现（阶段①捕获投影 → ④渲染 → ⑤执行 → ⑥物化）。
    /// <para>
    /// 物化策略三选一（按 <c>TResult</c> 的形状自动判定）：
    /// ① 标量（string/int/decimal/DateTime…）→ 读第 0 列；
    /// ② DTO（有 public 无参构造 + 可写属性）→ 逐属性 set；
    /// ③ 匿名类型 / 只读投影（只读属性 + 带参构造）→ 构造函数参数按列序匹配。
    /// </para>
    /// </summary>
    /// <typeparam name="TResult">投影结果类型。</typeparam>
    internal sealed class ProjectionBuilder<TResult> : IProjection<TResult>, IProjectionNode
    {
        private readonly WaahDBLContext _context;

        /// <summary>
        /// 源表是否为临时表（D288）—— 投影查询同样要强制主库。
        /// <para>
        /// ⚠️ <b>这只是一个加速提示，不是正确性保障</b>（P38）：真正保证「碰临时表必走主库」的是
        /// <c>WaahDBLContext.CreateCommand</c> 里的扫描（按已登记临时表的映射名判 SQL 文本）。
        /// 这一位只在<b>顶层表位</b>可知，看不到 JOIN 右表 / 派生表 / WHERE 子查询 / CTE 体内 ——
        /// 而那几处已经漏过（P38 修的 4 条正是这类）。别再往这里补特例。
        /// </para>
        /// </summary>
        internal bool IsTempSource { get; set; }

        /// <summary>本条投影链的路由覆盖（D288）—— 由 UseMaster / UseSlaver 传下来。</summary>
        internal RouteOverride RouteOverride { get; set; }
        private readonly SelectNode _node;
        private readonly IList<PropertyInfo> _writableProperties;
        private readonly ConstructorInfo _ctor;
        private readonly ParameterInfo[] _ctorParams;

        /// <summary>
        /// <see cref="ResultColumns"/> 的缓存（首次访问时由 <c>_bindings</c> 算出）。
        /// <para>
        /// 结果列在构造后<b>不可变</b>（投影已定稿），所以缓存安全；
        /// 不缓存则会因 <c>Union</c> 成链时反复遍历绑定树。
        /// </para>
        /// </summary>
        private IList<ResultColumn> _resultColumnsCache;

        /// <summary>
        /// 本查询的 SELECT 节点（供集合运算追加成员时取右操作数）。
        /// <para>
        /// 只要节点本身，不做任何包装 —— 包装（成员自带排序/分页时套派生表）由
        /// <see cref="SetOperationMemberWrapper"/> 在集合运算那一侧统一做，
        /// 避免「取节点」和「按规则改写节点」两件事耦合在这里。
        /// </para>
        /// </summary>
        internal SqlNodeBase SetNode
        {
            get { return _node; }
        }

        /// <summary>
        /// 本查询的结果列（有序，按位置物化）。供集合运算做列结构校验。
        /// </summary>
        internal IList<PropertyInfo> ResultProperties
        {
            get { return _writableProperties; }
        }

        /// <summary>
        /// <b>本查询真实渲染的列</b>（列名 + CLR 类型，按列序）—— 集合运算列结构校验的判据。
        /// <para>
        /// <b>★ 与 <see cref="ResultProperties"/> 的区别（这是一处曾经的错）</b>：
        /// <see cref="ResultProperties"/> 是<b>类型级</b>的可写属性集
        /// （<c>TinyProbe</c> 恒为 <c>[Id, LotNo]</c>），它服务物化（逐属性 SetValue）；
        /// 本属性是<b>投影级</b>的真实列集（<c>new TinyProbe { Id = x.Id }</c> 只有 1 列）。
        /// </para>
        /// <para>
        /// 拿错那个去校验后果很具体（均有实测）：
        /// ① 左侧 1 列、右侧 2 列时，两边属性集都是 <c>[Id, LotNo]</c> ⇒ 判"一致"放行
        /// ⇒ 产出 <c>SELECT a.Id UNION SELECT b.Id, b.lot_no</c>，数据库必报列数不等；
        /// ② 两边各 1 列但一个是 <c>Id</c>、一个是 <c>lot_no</c> 时，属性集仍相同 ⇒ 放行
        /// ⇒ 物化按属性序 <c>SetValue</c>，<c>lot_no</c> 的值被写进 <c>Id</c>（静默错值）。
        /// </para>
        /// <para>
        /// 数据源是投影翻译期的绑定表（<c>_bindings</c>）—— 它逐列记录了
        /// <c>ColumnIndex</c> / <c>SqlAlias</c> / <c>TargetType</c>，与渲染结果一致。
        /// </para>
        /// </summary>
        internal IList<ResultColumn> ResultColumns
        {
            get
            {
                if (_resultColumnsCache == null)
                {
                    _resultColumnsCache = BuildResultColumns();
                }

                return _resultColumnsCache;
            }
        }

        /// <summary>
        /// 由<b>投影本身</b>算出结果列清单（**不与结果类型的属性集挂钩**）。
        /// <para>
        /// 两条来源，覆盖全部投影形态：
        /// </para>
        /// <list type="number">
        /// <item><b>有绑定表</b>（整实体展开 / 同源列去重）：绑定表的叶子节点逐列记了
        ///   <c>ColumnIndex</c> / <c>SqlAlias</c> / <c>TargetType</c>，按列序去重即成列清单。
        ///   这条路要认真去重 —— 一列可以喂多个属性（同源列复用），列数会少于属性数。</item>
        /// <item><b>无绑定表</b>（纯逐列投影，含匿名与具名初始化器）：<c>TranslateProjection</c>
        ///   只在「含整实体」时才生成绑定表，其余一律留 <c>null</c>。此时 SELECT 项列表本身就是列列表，
        ///   类型取 <c>_declaredTypes</c>（逐位，用户声明侧）。</item>
        /// </list>
        /// <para>
        /// <b>★ 为什么不能退回「结果类型的可写属性集」</b>：那是类型级的。
        /// <c>new TinyProbe { Id = x.Id }</c> 属性集仍是 <c>[Id, LotNo]</c>（2 个），
        /// 而实际只渲染 1 列 —— 校验因此判「2 == 2 一致」，放行一条列数不等的非法 SQL。
        /// </para>
        /// </summary>
        private IList<ResultColumn> BuildResultColumns()
        {
            List<ResultColumn> columns = new List<ResultColumn>();

            // ① 有绑定表：按列序从叶子里收集。
            if (_bindings != null && _bindings.Count > 0)
            {
                Dictionary<int, ResultColumn> byIndex = new Dictionary<int, ResultColumn>();
                CollectLeafColumns(_bindings, byIndex);

                if (byIndex.Count > 0)
                {
                    int maxIndex = -1;
                    foreach (KeyValuePair<int, ResultColumn> pair in byIndex)
                    {
                        if (pair.Key > maxIndex)
                        {
                            maxIndex = pair.Key;
                        }
                    }

                    for (int i = 0; i <= maxIndex; i++)
                    {
                        ResultColumn column;
                        if (byIndex.TryGetValue(i, out column))
                        {
                            columns.Add(column);
                        }
                    }

                    return columns;
                }
            }

            // ② 无绑定表：SELECT 项列表即列列表。
            if (_node == null || _node.Items == null || _node.Items.Count == 0)
            {
                return columns;
            }

            for (int i = 0; i < _node.Items.Count; i++)
            {
                Type clrType = null;
                if (_declaredTypes != null && i < _declaredTypes.Length)
                {
                    clrType = _declaredTypes[i];
                }

                columns.Add(new ResultColumn(_node.Items[i].Alias, clrType, i));
            }

            return columns;
        }

        private static void CollectLeafColumns(
            IList<ProjectionBinding> bindings,
            Dictionary<int, ResultColumn> into)
        {
            for (int i = 0; i < bindings.Count; i++)
            {
                ProjectionBinding binding = bindings[i];
                if (binding == null)
                {
                    continue;
                }

                if (binding.Children != null && binding.Children.Count > 0)
                {
                    CollectLeafColumns(binding.Children, into);
                    continue;
                }

                if (binding.ColumnIndex < 0)
                {
                    continue;
                }

                if (!into.ContainsKey(binding.ColumnIndex))
                {
                    into.Add(
                        binding.ColumnIndex,
                        new ResultColumn(binding.SqlAlias, binding.TargetType, binding.ColumnIndex));
                }
            }
        }

        /// <summary>
        /// 每个投影位置在 <b>用户声明侧</b>的类型（可空性以这里为准）。
        /// <para>
        /// <b>★ 为什么不能直接用 <see cref="_ctorParams"/> 的类型（P27 修正）</b>：
        /// 匿名类型由编译器生成，它的构造参数类型是<b>表达式推断出来的最小类型</b>，
        /// <b>不保留</b>用户显式写的可空标注。于是
        /// <c>Select&lt;T, decimal?&gt;(o =&gt; o.Amount)</c> 里 <c>o.Amount</c>（<c>decimal</c>）
        /// 会被隐式转换成 <c>decimal?</c>，但构造参数收到的仍是 <c>decimal</c>
        /// ⇒ 守卫按「非空值类型」拦下，<b>用户写的 <c>decimal?</c> 完全失效</b>。
        /// <br/>
        /// 故这里显式带上「用户声明侧」的类型：在 <c>TranslateProjection</c> 时从 lambda 的
        /// 返回类型逐位取出（见 <c>SelectCore</c> 的传入）。为 <c>null</c> 时退回
        /// <see cref="_ctorParams"/> 的类型（其它调用点无需改）。
        /// </para>
        /// </summary>
        private readonly Type[] _declaredTypes;

        /// <summary>
        /// 投影绑定表（P28）：<c>null</c> 表示走老路径（属性序 ↔ 列序）；非 <c>null</c> 时
        /// 物化按「列 → 属性」绑定回填（支持整实体二级回填与同列复用）。
        /// </summary>
        private readonly IList<ProjectionBinding> _bindings;

        /// <summary>
        /// 本链声明过的源表绑定（V46）：用于 <c>OrderBy&lt;表&gt;</c> 按<b>源表列</b>排序时
        /// 定位表元数据与表别名。单表链 = 一条（参数名为空串 ⇒ 任意参数名都落到该表）；
        /// 多表链 = <c>Select</c> 时的全部绑定（参数名 = lambda 参数名 = 表别名）。
        /// </summary>
        private readonly IList<SourceBinding> _sources;

        /// <summary>查询级参数收集器（V46）：排序键若含参数，必须落进同一个收集器。</summary>
        private readonly ParameterCollector _parameters;

        /// <summary>
        /// <b>按「源表列」排序的那几次调用产出的排序项</b>（P48）—— 供 <c>Distinct()</c> 回扫时区分
        /// 「结果列键」与「源表列键」。
        /// <para>
        /// <b>为什么需要记录来源</b>：两种键渲染出来<b>都是</b> <see cref="ColumnNode"/>
        /// （结果列键带 <c>Alias = null</c>，源表列键带表别名），光看节点类型分不开；
        /// 而 <c>Distinct()</c> 的两个守卫（"不能是表达式" vs "不能是源表列"）给的改法不同，
        /// 报文必须说对。用<b>对象标识</b>（<c>OrderByItem</c> 是 sealed 类，默认引用相等）
        /// 而不是索引：索引会在后续 <c>OrderBy</c> 追加 / <c>Last()</c> 反转时错位。
        /// </para>
        /// </summary>
        private readonly HashSet<OrderByItem> _sourceTableKeys = new HashSet<OrderByItem>();

        /// <summary>底层 SELECT 语句节点（供 LeftJoinSub / Apply 取用）。</summary>
        public SelectNode Node
        {
            get { return _node; }
        }

        /// <summary>投影行类型（供 CTE 装载时做构建期比对，见 <see cref="IProjectionNode.RowType"/>）。</summary>
        public Type RowType
        {
            get { return typeof(TResult); }
        }

        internal ProjectionBuilder(
            WaahDBLContext context,
            SelectNode node,
            IList<PropertyInfo> writableProperties)
            : this(context, node, writableProperties, null, null)
        {
        }

        internal ProjectionBuilder(
            WaahDBLContext context,
            SelectNode node,
            IList<PropertyInfo> writableProperties,
            Type[] declaredTypes)
            : this(context, node, writableProperties, declaredTypes, null)
        {
        }

        internal ProjectionBuilder(
            WaahDBLContext context,
            SelectNode node,
            IList<PropertyInfo> writableProperties,
            Type[] declaredTypes,
            IList<ProjectionBinding> bindings)
            : this(context, node, writableProperties, declaredTypes, bindings, null, null)
        {
        }

        /// <summary>
        /// 完整构造（V46 起）：额外带上<b>源表绑定</b>与<b>查询级参数收集器</b>，
        /// 供投影链的 <c>OrderBy&lt;表&gt;</c> 按源表列排序使用。
        /// </summary>
        internal ProjectionBuilder(
            WaahDBLContext context,
            SelectNode node,
            IList<PropertyInfo> writableProperties,
            Type[] declaredTypes,
            IList<ProjectionBinding> bindings,
            IList<SourceBinding> sources,
            ParameterCollector parameterCollector)
        {
            _context = context;
            _node = node;
            _writableProperties = writableProperties;
            _declaredTypes = declaredTypes;
            _bindings = bindings;
            _sources = sources;
            _parameters = parameterCollector;

            // 匿名类型 / 只读投影：找「参数个数 = 成员数」的构造函数做参数匹配。
            // ★ P28：成员数用绑定表条目数（去重后可能与 SELECT 列数不同），否则
            //   「整实体展开 + 去重」会让匿名类型的 ctor 匹配落空（Items.Count 变小）。
            Type type = typeof(TResult);
            int memberCount = bindings != null ? bindings.Count : _node.Items.Count;

            // ★ P27：值类型 TResult 一律是**标量出口**，绝不走「构造函数参数序」分支。
            //   ⚠️ 这一判必须在这里、不能只靠 writableProperties 为空来间接得到 ——
            //   反例（探针实测）：TResult = decimal? 时
            //     · 它有 1 个公开构造 `Decimal(decimal value)`，参数个数刚好 = 列数 1
            //     · 它还有 2 个可写属性 HasValue / Value ⇒ writableProperties 不为空
            //   于是它被当 DTO 走「ctor.Invoke」：那条路在匿名类型分支里
            //   （`_ctor != null` 优先），NULL 被 args[0] = null 传进 decimal 形参
            //   ⇒ CLR 拆箱成 0m ⇒ **用户写 decimal? 却拿到 HasValue=true、Value=0**。
            //   同理 `Select<T, decimal?>(o => (decimal?)o.Amount)` 也中招。
            //   ⇒ 判据只能是「它是不是值类型」，不能靠「有没有构造/属性」猜。
            if (!type.IsValueType)
            {
                if (writableProperties == null || writableProperties.Count == 0)
                {
                    // 标量（非值类型，如 string / byte[]）或匿名类型。
                    // ★ 只有**匿名类型**才该走「构造函数参数序」匹配：它的构造参数与只读属性
                    //   一一对应、由编译器生成。标量引用类型（string / byte[] / Guid…）虽也可能
                    //   有「参数个数 == memberCount」的巧合构造器（如 string(char[])，参数个数
                    //   恰好 = 单列投影的 1），但那是**标量出口**，绝不能当匿名类型构造器去 Invoke
                    //   —— 否则 Select(s => s.Name) 物化期抛 InvalidCastException('String' → 'Char[]')。
                    if (IsAnonymousType(type))
                    {
                        ConstructorInfo[] ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
                        for (int i = 0; i < ctors.Length; i++)
                        {
                            ParameterInfo[] parameters = ctors[i].GetParameters();
                            if (parameters.Length == memberCount)
                            {
                                _ctor = ctors[i];
                                _ctorParams = parameters;
                                break;
                            }
                        }
                    }
                }
            }

            // ⚠️ P25 外连接 NULL 守卫**不在**这里（构建期），而在 ReadOne（物化期）。
            //    原因：构建期只能靠「JOIN 类型 + 成员类型」预测哪一列会为 NULL，
            //    会误伤只调 ToRendered() 的渲染金样测试（实测 28 条）；改成物化期
            //    「真读到 DBNull 才抛」既零误伤，又给出的是确凿事实而非预测。
            //    详见 OuterJoinNullGuard 的类注释。
        }

        /// <summary>
        /// 判断 <paramref name="type"/> 是否为 C# 编译器生成的匿名类型。
        /// <para>
        /// 判据已收口到 <see cref="AnonymousTypes.Is"/>：集合运算链（<c>SetOperationBuilder</c>）
        /// 走<b>同一条</b>物化规则，两处各写一份迟早判得不一样 —— 而判错的后果一边是
        /// <c>MissingMethodException</c>、一边是把 <c>string</c> 的巧合构造器当匿名构造器 <c>Invoke</c>。
        /// </para>
        /// </summary>
        private static bool IsAnonymousType(Type type)
        {
            return AnonymousTypes.Is(type);
        }

        /// <summary>
        /// 取第 <paramref name="i"/> 个投影位置在<b>用户声明侧</b>的类型；
        /// 用户没有显式声明（或不是匿名类型场景）时退回构造函数形参类型。
        /// </summary>
        private Type DeclaredTypeAt(int i)
        {
            if (_declaredTypes != null && i >= 0 && i < _declaredTypes.Length
                && _declaredTypes[i] != null)
            {
                return _declaredTypes[i];
            }

            return _ctorParams == null || i < 0 || i >= _ctorParams.Length
                ? null
                : _ctorParams[i].ParameterType;
        }

        public IProjection<TResult> Distinct()
        {
            _node.IsDistinct = true;

            // ★ V52 批次 B：DISTINCT 挂在 `Select` **之后**（V46 的分水岭）⇒ 这是「乙档」
            //   多出来的**第二个落点**。只在 Select 出口判，`.Lock(…).Select(…).Distinct()` 会漏。
            //   本链由三条构建路径（QueryBuilder / MultiTableQueryBuilder / SubQueryJoinBuilder）
            //   共享，故这一处即覆盖全部。
            LockAggregationGuard.EnsureNoLockOnDistinct(_node, _context.Dialect);

            // ★ <b>回扫已有的排序项</b>（P48）。上面那道只管 FOR UPDATE，而「DISTINCT 的 ORDER BY
            //   只能引用结果列」这条不变式原先只挂在 <c>OrderBy</c> <b>入口</b>上 ——
            //   于是调用顺序一反过来（先 <c>OrderBy(…)</c> 再 <c>Distinct()</c>）就整条漏掉：
            //     .OrderBy(r =&gt; new object[]{ Sql.CaseWhen(…).End() }).Distinct()
            //       ⇒ SELECT DISTINCT … ORDER BY CASE WHEN … END   （四家报错 / 只有 SQLite 放行）
            //     .OrderBy&lt;T&gt;(x =&gt; new object[]{ x.Id }).Distinct()
            //       ⇒ SELECT DISTINCT … ORDER BY "t"."Id"          （同上）
            //   守卫挂在"入口"上就会漏"入口之后才出现的条件"，所以这里必须再扫一遍<b>全部</b>排序项。
            RequirePortableDistinctKeys();

            return this;
        }

        /// <summary>
        /// 跳过 N 行（V46 起在本链）。<b>必须与 <c>Take</c> 配对</b>，单用会在渲染期抛（Feature「分页」）。
        /// <para>
        /// 写在 <c>Select</c> 之后 = 与 SQL 文本同序（<c>ORDER BY … LIMIT/OFFSET</c>）；
        /// V46 起 <c>IFrom</c> / <c>IGroupResult</c> 上的分页入口已硬删。
        /// </para>
        /// </summary>
        public IProjection<TResult> Skip(int count)
        {
            PageRange.RequireNonNegative("count", count);

            // Skip(0) 是 no-op：置 null 而不是写 OFFSET 0。
            // 语义上等价，但省掉一条无意义的子句，也让「只 Skip 不 Take」的守卫
            // 不会因为 Skip(0) 而误伤（那本来就是「从头取到结尾」）。
            _node.Skip = count == 0 ? (int?)null : count;
            return this;
        }

        /// <summary>取前 N 行（V46 起在本链）。</summary>
        public IProjection<TResult> Take(int count)
        {
            PageRange.RequireNonNegative("count", count);
            _node.Take = count;
            return this;
        }

        /// <summary>
        /// 分页糖（V38 / D48，V46 起在本链）：等价 <c>Page(1, n) ≡ Take(n)</c>、
        /// <c>Page(k, n) ≡ Skip((k-1)*n).Take(n)</c>。
        /// <para>
        /// <b>1-based</b>；<c>pageNumber</c> 或 <c>pageSize</c> 小于 1 时抛。
        /// 第 1 页<b>不设置 Skip</b> ⇒ 退化成 take-only 的干净形态（不出现多余的 <c>OFFSET 0</c>）。
        /// 与已调的 <c>Skip</c>/<c>Take</c> 是<b>覆盖</b>关系（后写生效）。
        /// </para>
        /// <para>
        /// ★ <b>D210：覆盖是双向的</b>。第 1 页不只是「不设置 Skip」，而是<b>把已设置的 Skip 清掉</b> ——
        /// 此前写成 `if (skip &gt; 0) Skip = skip`，于是 <c>.Skip(50).Page(1, 10)</c> 会渲染成
        /// <c>LIMIT 10 OFFSET 50</c>：调用方要第 1 页，拿到的是第 51–60 行，且没有任何异常。
        /// 这与本方法自己的「覆盖 / 后写生效」承诺直接矛盾，也与 <c>Skip(0)</c> 的「清零」口径不一致。
        /// </para>
        /// </summary>
        public IProjection<TResult> Page(int pageNumber, int pageSize)
        {
            int skip = PageRange.ComputeSkip(pageNumber, pageSize);

            // 无条件赋值（0 ⇒ null）：Page 是「设置分页」而不是「若页码大于 1 则设置偏移」。
            _node.Skip = skip > 0 ? (int?)skip : null;
            _node.Take = pageSize;
            return this;
        }

        /// <summary>
        /// 按<b>结果列</b>排序：排序键是结果集自身的列（<typeparamref name="TResult"/> 的属性），
        /// 渲染成 SELECT 列表里的<b>真实别名</b> —— 投影列在 SELECT 列表里已有 <c>AS</c> 别名，
        /// 同层 ORDER BY 直接引用它。
        /// <para>
        /// ★ <b>V46 修正</b>：别名取自<b>投影绑定表</b>（<c>ProjectionBinding.SqlAlias</c>）而不是属性名。
        /// 整实体投影（<c>Select(o =&gt; o)</c>）的真实别名是 <c>源别名_属性名</c>（如 <c>t_Qty</c>）——
        /// 按属性名拼 <c>ORDER BY [Qty]</c> 会引用一个<b>不存在的列</b>（SQL Server 报 Invalid column name）。
        /// 绑定表为 <c>null</c>（纯逐列投影）时属性名即别名，行为与修正前一致。
        /// </para>
        /// <para>
        /// 连调即拼接；方向与 NULL 排位由元素上的 <c>.Asc()</c> / <c>.Desc(NullPosition)</c> 给出。
        /// 这里没有泛型实参（<typeparamref name="TResult"/> 由接收者给出；结果常是匿名类型）。
        /// </para>
        /// </summary>
        public IProjection<TResult> OrderBy(Expression<Func<TResult, object[]>> columns)
        {
            if (columns == null)
            {
                throw new ArgumentNullException("columns");
            }

            TableInfo resultTable = ResultTableMetadata.Build(typeof(TResult), BuildAliasOverrides());
            if (resultTable.Columns.Count == 0)
            {
                throw new NotSupportedException(
                    "投影链的 OrderBy 要求投影结果类型有可读属性（即结果列）；"
                    + typeof(TResult).Name + " 没有属性（标量投影没有可排序的列）。"
                    + "若要按源表列排序，请改用 OrderBy<表>(x => new object[]{ … })。",
                    "投影排序",
                    _context.Dialect.Name,
                    null);
            }

            // 别名传 null ⇒ 输出裸列名（= SELECT 列表里的 AS 别名），5 方言均认可这种写法。
            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                resultTable, null, ParametersOrNew(), _context.Dialect);

            // ★ D181：复合键里的结果列别名要展开成投影表达式。
            //   裸键（r.Qty）仍渲染成别名（五家都接受独立成项的别名）；
            //   但别名一旦进表达式就不可移植 —— PG 明文禁止（实测 42703），
            //   SQL Server 只在别名恰好等于源列名时侥幸能解析。
            translator.ResultColumnExpansion = BuildResultColumnExpansion();

            // W32：走 TranslateOrderByItems 而非 Translate —— 通用管道不认 .Asc(…) / .Desc(…) 标记。
            translator.TranslateOrderByItems(columns, _node.OrderBy, "OrderBy");

            // 守卫扫**全部**排序项，不是只看本次新增的（P48）。
            // 原先传 `before` 只看新增项 —— 那本身是多余的优化：本方法里 Distinct 早已确定，
            // 而已有项此前必已通过同一条判据（多扫几项不过几条比较），
            // 而「只看新增」这个参数化范围正是反向顺序漏检的成因。
            RequirePortableDistinctKeys();
            return this;
        }

        /// <summary>
        /// <b>结果列 → 投影表达式</b>的展开表（D181），供 <see cref="SqlExpressionTranslator"/> 用。
        /// <para>
        /// 键 = SELECT 列表里的<b>真实别名</b>（与 <see cref="ResultTableMetadata"/> 造出的列名同源，
        /// 都取自 <c>ProjectionBinding.SqlAlias</c>），值 = 该列在 SELECT 里的表达式节点。
        /// 返回 <c>null</c> 表示「无从展开」——没有绑定表（纯逐列投影的老构造）时保持旧行为。
        /// </para>
        /// </summary>
        private IDictionary<string, SqlNodeBase> BuildResultColumnExpansion()
        {
            // ⚠️ 不能因为 `_bindings` 为空就退出 —— 纯逐列投影根本没有绑定表（见下方别名兜底）。
            if (_node == null)
            {
                return null;
            }

            Dictionary<string, SqlNodeBase> map =
                new Dictionary<string, SqlNodeBase>(StringComparer.Ordinal);

            AddResultColumnExpansion(_bindings, map);

            // ⚠️ <b>纯逐列投影没有绑定表</b>（<c>TranslateProjection</c> 明确把 <c>bindings</c> 置 null：
            //   「既无整实体、也无去重」时物化按属性序 ↔ 列序对齐即可）。此时结果列名就是
            //   SELECT 列表里的 <c>AS</c> 别名 —— 直接按别名字段对齐，不必依赖绑定表。
            for (int i = 0; i < _node.Items.Count; i++)
            {
                string alias = _node.Items[i].Alias;
                if (!string.IsNullOrEmpty(alias) && !map.ContainsKey(alias))
                {
                    map[alias] = _node.Items[i].Expression;
                }
            }

            return map.Count == 0 ? null : map;
        }

        /// <summary>
        /// 递归收集展开表。<b>必须递归</b>：匿名类型在绑定表里是一棵「根容器 + 逐列子节点」的树
        /// （根节点 <c>Member == null / ColumnIndex == -1</c>），只扫顶层会得到空的映射表，
        /// 于是展开静默失效 —— 而失效的表现正是「SQL Server 报无效列名」。
        /// </summary>
        private void AddResultColumnExpansion(
            IList<ProjectionBinding> bindings, IDictionary<string, SqlNodeBase> map)
        {
            if (bindings == null)
            {
                return;
            }

            for (int i = 0; i < bindings.Count; i++)
            {
                ProjectionBinding binding = bindings[i];
                if (binding == null)
                {
                    continue;
                }

                if (binding.Children != null)
                {
                    AddResultColumnExpansion(binding.Children, map);
                    continue;
                }

                if (binding.Member == null || binding.ColumnIndex < 0
                    || binding.ColumnIndex >= _node.Items.Count)
                {
                    continue;
                }

                string alias = string.IsNullOrEmpty(binding.SqlAlias) ? binding.Member.Name : binding.SqlAlias;
                if (!map.ContainsKey(alias))
                {
                    map[alias] = _node.Items[binding.ColumnIndex].Expression;
                }
            }
        }

        /// <summary>
        /// <c>Distinct()</c> 生效时，<b>每一个</b>排序键都必须是裸结果列（D181 / P48）。
        /// <para>
        /// <b>为什么</b>：四家都要求 <c>SELECT DISTINCT</c> 的 <c>ORDER BY</c> 项出现在结果集里 ——
        /// SQL Server 错误 145、Oracle <c>ORA-01791</c>、PostgreSQL
        /// <c>for SELECT DISTINCT, ORDER BY expressions must appear in select list</c>、
        /// MySQL 错误 3065。而 <c>CASE WHEN …</c> / 算术 / 函数这类表达式不是结果列，
        /// 就算展开成源列也一样：它仍然不是投影项。只有 SQLite 会放行。
        /// </para>
        /// <para>
        /// 按本库铁律：<b>构建期否决并给出改法</b>，而不是生成一条「四家报错、SQLite 侥幸能跑」的 SQL。
        /// </para>
        /// <para>
        /// ★ <b>为什么扫全部而不是「本次新增」</b>：这条不变式有<b>两个</b>触发时机 ——
        /// ① <c>OrderBy</c> 追加时（已有 Distinct）；② <c>Distinct()</c> 调用时（已有 OrderBy）。
        /// 原先判据只挂在 ① 上，且只扫本次新增项，于是 ② 完全没被检查：
        /// <c>.OrderBy(表达式).Distinct()</c> 与 <c>.OrderBy&lt;T&gt;(源表列).Distinct()</c>
        /// 都静默产出四家跑不起来的 SQL。<b>守卫挂在「入口」上就会漏掉「入口之后才出现的条件」</b>，
        /// 所以两处都调这里、且都扫全部。
        /// </para>
        /// </summary>
        private void RequirePortableDistinctKeys()
        {
            if (!_node.IsDistinct)
            {
                return;
            }

            for (int i = 0; i < _node.OrderBy.Count; i++)
            {
                OrderByItem item = _node.OrderBy[i];

                // ① 按「源表列」排的键：走的是 `OrderBy<TTable>`，节点同样是 ColumnNode（带表别名），
                //    光看类型分不出来 ⇒ 靠登记表判定。报文说「不能按源表列排」（改法是改成结果列）。
                if (_sourceTableKeys.Contains(item))
                {
                    throw SourceTableKeyUnderDistinct();
                }

                // ② 裸结果列（别名独立成项）—— 五家都接受。
                if (item.Expression is ColumnNode)
                {
                    continue;
                }

                throw new NotSupportedException(
                    "Distinct() 之后的 ORDER BY 只能用结果列本身，不能用表达式"
                    + "（CASE WHEN / 算术 / 函数都算表达式）。四家数据库都要求 SELECT DISTINCT 的"
                    + " ORDER BY 项出现在结果集里 —— SQL Server 报 145、Oracle 报 ORA-01791、"
                    + " PostgreSQL 报「must appear in select list」、MySQL 报 3065；只有 SQLite 放行。"
                    + "两条出路：① 把该表达式作为一列投影出来（Select 里起个别名），再按那个结果列排序；"
                    + "② 把 Distinct() 去掉。"
                    + "★ 注意顺序不影响结论：.OrderBy(…).Distinct() 与 .Distinct().OrderBy(…) 同样被拒。",
                    "投影排序",
                    _context.Dialect.Name,
                    null);
            }
        }

        /// <summary>
        /// 「按源表列排序」与 <c>Distinct()</c> 冲突的异常（<b>两个入口共用同一份报文</b>，P48）。
        /// <para>
        /// 原文案写的是「链上<b>已</b>调用 Distinct()」，而反向顺序（先 OrderBy 后 Distinct）下
        /// 这句话是错的 —— 所以改成与顺序无关的表述：**两者不能共存**。
        /// </para>
        /// </summary>
        /// <returns>待抛的异常（调用点 <c>throw</c>，不要在方法里抛：报文要能被两处复用）。</returns>
        private NotSupportedException SourceTableKeyUnderDistinct()
        {
            return new NotSupportedException(
                "Distinct() 与「按源表列排序」不能共存：去重后的结果集里只有投影列，没有源表列"
                + "（ORDER BY 只能引用结果列，五家数据库一致）。"
                + "请改用 OrderBy(r => new object[]{ … }) 按结果列排，或把 Distinct() 去掉。"
                + "★ 顺序不影响结论：.OrderBy<T>(…).Distinct() 与 .Distinct().OrderBy<T>(…) 同样被拒。",
                "投影排序",
                _context.Dialect.Name,
                null);
        }

        /// <summary>
        /// 按<b>源表列</b>排序（V46）：泛型实参 = 源表实体（须是本链 <c>From</c> 声明过的表之一），
        /// 渲染成 <c>表别名.列</c>。
        /// <para>
        /// 与 <see cref="OrderBy(Expression{Func{TResult, object[]}})"/> 的关系：两者可混用、可连调，
        /// 按调用顺序拼接。C# 不允许从匿名 lambda 反推泛型方法的类型参数 ⇒ 本重载<b>永不与它歧义</b>
        /// （不写 <c>&lt;表&gt;</c> 时类型推断失败、候选自动退出，只剩「按结果列」那一个）。
        /// </para>
        /// <para>
        /// ⚠️ <c>Distinct()</c> 之后不得按源表列排序：结果集里没有源表列 —— 五家数据库一致如此。
        /// 构建期直接否决，不静默生成跑不起来的 SQL。
        /// </para>
        /// </summary>
        /// <typeparam name="TTable">源表实体类型（须是 <c>From</c> 声明过的表之一）。</typeparam>
        public IProjection<TResult> OrderBy<TTable>(Expression<Func<TTable, object[]>> columns)
        {
            if (columns == null)
            {
                throw new ArgumentNullException("columns");
            }

            if (_node.IsDistinct)
            {
                // 报文与 Distinct() 的回扫共用一份（P48）—— 两处各写一遍就会出现
                // 「同一约束、两套说法」，反向顺序下原本文案（"链上已调用 Distinct()"）还会说错。
                throw SourceTableKeyUnderDistinct();
            }

            if (_sources == null || _sources.Count == 0)
            {
                throw new NotSupportedException(
                    "本链没有源表信息，无法按源表列排序 —— 这在「集合运算结果再投影」之后是正常状态"
                    + "（结果集来自一层派生表，已经没有源表了）。"
                    + "请改用按结果列排序：.OrderBy(r => new object[]{ r.X })。",
                    "投影排序",
                    _context.Dialect.Name,
                    null);
            }

            // 定位「按哪一张 TTable 排」。三步走，任何一步不定就往下走，末尾仍不定则抛：
            //   ① 参数名命中：多表链的 lambda 形参名 = 表别名（本库既有约定）——
            //      这是**自连接**（同一实体类型出现两次）唯一能区分两张表的依据；
            //   ② 按类型唯一命中：链上恰好只有一张该类型的表 ⇒ 无需参数名（单表链参数名常是任意名）；
            //   ③ 同类型 ≥2 张且参数名没命中 ⇒ **构建期抛**，绝不静默取第一张
            //      （取错别名会生成一条"看起来对、实际按另一张表排"的 SQL，属静默降级）。
            string parameterName = columns.Parameters.Count > 0 ? columns.Parameters[0].Name : null;
            int index = -1;

            if (!string.IsNullOrEmpty(parameterName))
            {
                for (int i = 0; i < _sources.Count; i++)
                {
                    if (_sources[i].Table.EntityType == typeof(TTable)
                        && string.Equals(_sources[i].Alias, parameterName, StringComparison.Ordinal))
                    {
                        index = i;
                        break;
                    }
                }
            }

            if (index < 0)
            {
                int typeMatch = -1;
                int typeCount = 0;
                for (int i = 0; i < _sources.Count; i++)
                {
                    if (_sources[i].Table.EntityType == typeof(TTable))
                    {
                        typeMatch = i;
                        typeCount++;
                    }
                }

                if (typeCount == 1)
                {
                    index = typeMatch;
                }
                else if (typeCount > 1)
                {
                    throw new NotSupportedException(
                        "本链里 " + typeof(TTable).Name + " 出现了 " + typeCount + " 次（自连接 / 重复表位）⇒ "
                        + "OrderBy<" + typeof(TTable).Name + "> 无法判断按哪一张排。"
                        + "把 lambda 形参名写成目标表的别名即可指定（当前形参名是「"
                        + (parameterName ?? "(无)") + "」）；本链可用别名：" + DescribeSourceAliases() + "。",
                        "投影排序",
                        _context.Dialect.Name,
                        null);
                }
            }

            if (index < 0)
            {
                throw new NotSupportedException(
                    "OrderBy<" + typeof(TTable).Name + "> 的泛型实参不是本链 From 声明过的表。"
                    + "可用的表：" + DescribeSourceTypes() + "。",
                    "投影排序",
                    _context.Dialect.Name,
                    null);
            }

            // 单表链用「单表构造」以保留「任意参数名都落到该表」的语义；
            // 多表链用「多表构造」按参数名精确匹配（参数名 = 表别名）。
            SqlExpressionTranslator translator = _sources.Count == 1
                ? new SqlExpressionTranslator(
                    _sources[0].Table, _sources[0].Alias, ParametersOrNew(), _context.Dialect)
                : new SqlExpressionTranslator(_sources, ParametersOrNew(), _context.Dialect);

            translator.Context = ExprContext.OrderBy;
            translator.AttachOuterContext(
                _node.From,
                columns.Parameters.Count > 0 ? columns.Parameters[0].Name : null);

            int before = _node.OrderBy.Count;
            translator.TranslateOrderByItems(columns, _node.OrderBy, "OrderBy");

            // ★ 登记「这批排序项来自源表列」（P48）：它们渲染成带表别名的 ColumnNode，
            //   与结果列键（Alias = null）在节点类型上分不开，而 Distinct() 回扫时要给出
            //   「不能按源表列排」这条**正确的**改法。用对象标识而非索引 —— 索引会被后续追加错位。
            for (int i = before; i < _node.OrderBy.Count; i++)
            {
                _sourceTableKeys.Add(_node.OrderBy[i]);
            }

            return this;
        }

        /// <summary>
        /// 投影绑定表里的「属性名 → SELECT 真实别名」映射（V46）。
        /// <para>
        /// 只为<b>根级标量</b>绑定建映射（容器绑定要到具体属性路径才能定别名）。绑定表为
        /// <c>null</c>（纯逐列投影）时返回 <c>null</c> —— 此时属性名即别名，无需覆盖。
        /// </para>
        /// </summary>
        private IDictionary<string, string> BuildAliasOverrides()
        {
            if (_bindings == null)
            {
                return null;
            }

            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < _bindings.Count; i++)
            {
                ProjectionBinding binding = _bindings[i];
                if (binding.Children != null || binding.Member == null
                    || string.IsNullOrEmpty(binding.SqlAlias))
                {
                    continue;
                }

                map[binding.Member.Name] = binding.SqlAlias;
            }

            return map.Count == 0 ? null : map;
        }

        /// <summary>查询级参数收集器；未接线时（旧调用点）退回新建 —— 保证不 NRE。</summary>
        private ParameterCollector ParametersOrNew()
        {
            return _parameters ?? new ParameterCollector();
        }

        /// <summary>本链声明的源表类型清单（报错文案用）。</summary>
        private string DescribeSourceTypes()
        {
            if (_sources == null || _sources.Count == 0)
            {
                return "（无）";
            }

            string text = string.Empty;
            for (int i = 0; i < _sources.Count; i++)
            {
                if (i > 0)
                {
                    text += "、";
                }

                Type type = _sources[i].Table.EntityType;
                text += type == null ? "?" : type.Name;
            }

            return text;
        }

        /// <summary>本链声明的「类型.别名」清单（报错文案用，自连接时靠它列出可选别名）。</summary>
        private string DescribeSourceAliases()
        {
            if (_sources == null || _sources.Count == 0)
            {
                return "（无）";
            }

            string text = string.Empty;
            for (int i = 0; i < _sources.Count; i++)
            {
                if (i > 0)
                {
                    text += "、";
                }

                Type type = _sources[i].Table.EntityType;
                string alias = string.IsNullOrEmpty(_sources[i].Alias) ? "(无别名)" : _sources[i].Alias;
                text += alias + "(" + (type == null ? "?" : type.Name) + ")";
            }

            return text;
        }

        public ISetQuery<TResult> Union(IProjection<TResult> other)
        {
            return Combine(SetOperation.Union, other);
        }

        public ISetQuery<TResult> UnionAll(IProjection<TResult> other)
        {
            return Combine(SetOperation.UnionAll, other);
        }

        public ISetQuery<TResult> Intersect(IProjection<TResult> other)
        {
            return Combine(SetOperation.Intersect, other);
        }

        public ISetQuery<TResult> Except(IProjection<TResult> other)
        {
            return Combine(SetOperation.Except, other);
        }

        // ─────────── 第三条边：叶 × 链（D165） ───────────

        public ISetQuery<TResult> Union(ISetQuery<TResult> other)
        {
            return CombineWithChain(SetOperation.Union, other);
        }

        public ISetQuery<TResult> UnionAll(ISetQuery<TResult> other)
        {
            return CombineWithChain(SetOperation.UnionAll, other);
        }

        public ISetQuery<TResult> Intersect(ISetQuery<TResult> other)
        {
            return CombineWithChain(SetOperation.Intersect, other);
        }

        public ISetQuery<TResult> Except(ISetQuery<TResult> other)
        {
            return CombineWithChain(SetOperation.Except, other);
        }

        /// <summary>
        /// 「叶 × 链」的接线：门禁与成员包裹全部在
        /// <see cref="SetOperationBuilder{T}.CombineLeafWithChain"/> 里 ——
        /// 三条边（叶×叶 / 链×链 / 叶×链）必须共用同一条判据链，
        /// 否则会出现「一条边放行、另一条拦住」的不一致。
        /// </summary>
        private ISetQuery<TResult> CombineWithChain(SetOperation op, ISetQuery<TResult> other)
        {
            SetOperationBuilder<TResult> right = other as SetOperationBuilder<TResult>;
            if (right == null)
            {
                throw new NotSupportedException(
                    "集合运算的右操作数必须是同类型的集合查询。",
                    "集合运算",
                    _context.Dialect.Name,
                    null);
            }

            return SetOperationBuilder<TResult>.CombineLeafWithChain(
                _context, _node, ResultColumns, op, right,
                // ★ B46 / D324：叶 × 链 这条边也要把覆盖交出去
                //   （修前 CombineLeafWithChain 是静态方法、拿不到实例属性，覆盖在这里断掉）。
                RouteOverride, IsTempSource);
        }

        private ISetQuery<TResult> Combine(SetOperation op, IProjection<TResult> other)        {
            ProjectionBuilder<TResult> right = other as ProjectionBuilder<TResult>;
            if (right == null)
            {
                throw new NotSupportedException(
                    "集合运算的右操作数必须是同类型的投影查询。",
                    "集合运算",
                    _context.Dialect.Name,
                    null);
            }

            // ★ V53（甲档 · 集合运算轴的**首次成链**落点）：语句级锁与集合运算在不支持的方言上互斥。
            //   判据只在 LockScopeGuard 里（从 SelectNode 读），不在这里就地判 ——
            //   否则「首次成链」与「追加」两条路径会各写一份判据，迟早走偏。
            LockScopeGuard.EnsureNoLockInSetOperation(_node, right._node, _context.Dialect);

            // ★ D-2：方法层泛型不强制两边同型（C# 无类型参数相等约束）⇒ 列结构必须构建期校验。
            //   放在「造节点」之前：校验不过就不该产生任何节点，报文也早于任何渲染。
            //   ★ 判据是「投影的真实列」，不是「结果类型的可写属性集」—— 后者是类型级的
            //   （TinyProbe 恒有 [Id, LotNo]），与实际渲染的 1 列不等价，会让列数/列义错误静默通过。
            SetOperationColumnGuard.Require(ResultColumns, right.ResultColumns, _context.Dialect);

            // ★ D-4：成员自带排序/分页 ⇒ 包成派生表。
            //   不包的话 `SELECT … UNION SELECT … LIMIT n` 里的 LIMIT 会按 SQL 标准作用于【整体】，
            //   语义从「该成员取 n 行」静默变成「合并后取 n 行」——语法合法、结果错。
            SqlNodeBase leftNode = SetOperationMemberWrapper.Wrap(_node, _context.Dialect);
            SqlNodeBase rightNode = SetOperationMemberWrapper.Wrap(right._node, _context.Dialect);

            SetOperationNode setNode = new SetOperationNode(leftNode, op, rightNode);

            // 结果列用 **TResult（右侧）的**：返回的 ISetQuery<TResult> 按它物化。
            // （此前误传了左侧的 _writableProperties —— 两侧类型不同但列结构相同时会用错属性集。）
            return new SetOperationBuilder<TResult>(
                _context, setNode, right._writableProperties, right.ResultColumns)
            {
                RouteOverride = RouteOverride,
                IsTempSource = IsTempSource,
            };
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

        public List<TResult> ToList()
        {
            RenderedSql rendered = Render();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            using (DbDataReader reader = command.ExecuteReader())
            {
                return ReadList(reader);
            }
        }

        /// <summary>
        /// 流式读取（D236）—— 语义见 <see cref="ITerminal{TResult}.Stream"/>。
        /// <para>
        /// 逐行物化复用 <see cref="ReadOne"/>：匿名类型 / DTO / 标量三条分支、
        /// 以及 P25/P27/P28/P29 的空值与嵌套对象守卫，流式路径一个字都没少。
        /// </para>
        /// </summary>
        public IEnumerable<TResult> Stream()
        {
            // ★ 渲染在调用点（构建期否决），不推迟到枚举（D236）。
            RenderedSql rendered = Render();

            return QueryStream.Read<TResult>(
                _context,
                rendered,
                SqlStatementKind.Select,
                delegate(DbDataReader reader) { return ReadOne(reader); },
                // ★ B32 / D315：投影链的流式出口同样要带路由覆盖。
                RouteOverride);
        }

        /// <summary>
        /// 异步流式读取（D237）—— 语义见 <see cref="ITerminal{TResult}.StreamAsync"/>。
        /// </summary>
        public IAsyncEnumerable<TResult> StreamAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            RenderedSql rendered = Render();

            return new AsyncQueryStream<TResult>(
                _context,
                rendered,
                SqlStatementKind.Select,
                delegate(DbDataReader reader) { return ReadOne(reader); },
                cancellationToken,
                // ★ B32 / D315：异步同样要带。
                RouteOverride);
        }

        /// <summary>
        /// <b>只读 N 行</b> —— <c>First</c> / <c>Single</c> 族的执行核心。
        /// <para>
        /// 修前这些终态都走 <c>ToList()</c>：取一行却把整个结果集拉进内存
        /// （<c>Single</c> 判「是否多于一行」也只需要 <b>2</b> 行）。
        /// 现在 SQL 侧用 <see cref="SelectNode.CloneWithTake"/> 收窄
        /// （SQL Server 出 <c>TOP (n)</c>，其余 <c>LIMIT n</c> / <c>FETCH FIRST n ROWS ONLY</c>），
        /// 读器再按同一上限停读 —— 不依赖驱动是否提前收尾。
        /// </para>
        /// </summary>
        /// <param name="take">最大行数（1 = First 族；2 = Single 族）。</param>
        private List<TResult> ReadRows(int take)
        {
            RenderedSql rendered = Render(_node.CloneWithTake(take));

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            using (DbDataReader reader = command.ExecuteReader())
            {
                List<TResult> list = new List<TResult>();
                while (list.Count < take && reader.Read())
                {
                    list.Add(ReadOne(reader));
                }

                return list;
            }
        }

        /// <summary>异步版 <see cref="ReadRows"/>。</summary>
        private async Task<List<TResult>> ReadRowsAsync(int take, CancellationToken cancellationToken)
        {
            RenderedSql rendered = Render(_node.CloneWithTake(take));

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                List<TResult> list = new List<TResult>();
                while (list.Count < take
                    && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    list.Add(ReadOne(reader));
                }

                return list;
            }
        }

        /// <summary>
        /// 只渲染 <c>First</c> / <c>Single</c> 族会执行的 SQL，<b>不执行</b> —— 测试与诊断出口。
        /// 与 <see cref="RenderAnySql"/> 同一 定位。
        /// </summary>
        /// <param name="take">1 = First 族；2 = Single 族。</param>
        internal RenderedSql RenderFirstSql(int take)
        {
            return Render(_node.CloneWithTake(take));
        }

        public TResult First()
        {
            // 只读 1 行（SQL 侧 Take(1)）。
            List<TResult> list = ReadRows(1);
            if (list.Count == 0)
            {
                throw new InvalidOperationException("查询没有返回任何行，First() 无法给出结果。");
            }

            return list[0];
        }

        public TResult FirstOrDefault()
        {
            List<TResult> list = ReadRows(1);
            return list.Count == 0 ? default(TResult) : list[0];
        }

        public TResult Single()
        {
            // 只读 2 行：足够判「0 / 1 / 多于 1」。
            List<TResult> list = ReadRows(2);
            if (list.Count == 0)
            {
                throw new InvalidOperationException("查询没有返回任何行，Single() 无法给出结果。");
            }

            if (list.Count > 1)
            {
                throw new InvalidOperationException("查询返回了多行，Single() 要求唯一结果。");
            }

            return list[0];
        }

        public TResult SingleOrDefault()
        {
            List<TResult> list = ReadRows(2);
            if (list.Count == 0)
            {
                return default(TResult);
            }

            if (list.Count > 1)
            {
                throw new InvalidOperationException("查询返回了多行，SingleOrDefault() 要求唯一结果。");
            }

            return list[0];
        }

        /// <summary>
        /// 只渲染 <c>Last</c> 族会执行的 SQL，<b>不执行</b> —— 测试与诊断出口。
        /// <para>
        /// 与 <see cref="RenderFirstSql"/> 同一 定位；产物应当与 <c>ToRendered()</c> 只差两处：
        /// <c>ORDER BY</c> 每一项换了方向（含 NULL 排位），限行子句变成 1 行。
        /// </para>
        /// </summary>
        internal RenderedSql RenderLastSql()
        {
            LastGuard.Require(_node, _context.Dialect.Name);

            return Render(_node.CloneForLast());
        }

        /// <summary>
        /// <b>只读 1 行（结果集的最后一行）</b> —— <c>Last</c> 族的执行核心。
        /// <para>
        /// 与 <see cref="ReadRows"/> 的差别不在「读几行」，而在<b>排序方向</b>：
        /// SQL 没有通用的取尾子句，所以把 <c>ORDER BY</c> 整条反转后取第一行。
        /// </para>
        /// <para>
        /// ★ 执行与诊断出口共用 <see cref="RenderLastSql"/>，不是两份各自克隆 ——
        /// <c>First</c> 族曾因「金样断言诊断出口、终态走另一个实参」漏掉过一个变异（M82），
        /// 这里从结构上不给它复发的位置。
        /// </para>
        /// </summary>
        private List<TResult> ReadLastRows()
        {
            RenderedSql rendered = RenderLastSql();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            using (DbDataReader reader = command.ExecuteReader())
            {
                List<TResult> list = new List<TResult>();
                if (reader.Read())
                {
                    list.Add(ReadOne(reader));
                }

                return list;
            }
        }

        /// <summary>异步版 <see cref="ReadLastRows"/>。</summary>
        private async Task<List<TResult>> ReadLastRowsAsync(CancellationToken cancellationToken)
        {
            RenderedSql rendered = RenderLastSql();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                List<TResult> list = new List<TResult>();
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    list.Add(ReadOne(reader));
                }

                return list;
            }
        }

        public TResult Last()
        {
            // 投影的结果类型无 class 约束（可以是值类型），所以判空只能看行数，
            // 不能写 value == null —— 那对无约束的 TResult 编译不过。
            List<TResult> list = ReadLastRows();
            if (list.Count == 0)
            {
                throw new InvalidOperationException("查询没有返回任何行，Last() 无法给出结果。若允许无结果，请改用 LastOrDefault()。");
            }

            return list[0];
        }

        public TResult LastOrDefault()
        {
            List<TResult> list = ReadLastRows();
            return list.Count == 0 ? default(TResult) : list[0];
        }

        /// <summary>
        /// 构造 <c>COUNT(*)</c> 的语句节点（V89 B0）。
        /// <para>
        /// <b>投影链要处理的是 <c>DISTINCT</c> 与分组</b>：<c>Select(x =&gt; x.Status).Distinct().Count()</c>
        /// 的语义是<b>去重后的行数</b>，而「只复制 From/Where」的旧写法把 DISTINCT 丢掉、
        /// 返回总行数 —— 数字看着合理、含义完全错。分组（<c>Select</c> 之前的
        /// <c>GroupBy</c>/<c>Having</c> 会被搬进投影节点）同理，数的是组数。
        /// </para>
        /// <para>
        /// 判据内聚在这里：只要「结果集不是简单的 FROM+WHERE」就包派生表，让数据库自己算行数，
        /// 而不是在客户端重现 DISTINCT/分组语义。
        /// </para>
        /// </summary>
        private SelectNode BuildCountStar()
        {
            // 与表链 / 多表链共用同一份判据（Distinct / GroupBy / Having ⇒ 包派生表）。
            return ScalarQueryNodes.BuildCount(_node);
        }

        /// <summary>
        /// 只渲染 <c>Count()</c> 会执行的 SQL，<b>不执行</b> —— 测试与诊断出口。
        /// 执行与断言共用同一出口，避免「金样断言一处、实跑走另一处」。
        /// </summary>
        internal RenderedSql RenderCountSql()
        {
            return Render(BuildCountStar());
        }

        public long Count()
        {
            RenderedSql rendered = RenderCountSql();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            {
                object raw = command.ExecuteScalar();
                if (raw == null || raw == DBNull.Value)
                {
                    return 0L;
                }

                return Convert.ToInt64(raw, CultureInfo.InvariantCulture);
            }
        }

        public long Count(Expression<Func<TResult, object>> column)
        {
            throw UnsupportedProjectionAggregate("Count");
        }

        public long CountDistinct(Expression<Func<TResult, object>> column)
        {
            throw UnsupportedProjectionAggregate("CountDistinct");
        }

        public decimal Sum(Expression<Func<TResult, decimal>> column)
        {
            throw UnsupportedProjectionAggregate("Sum");
        }

        public decimal SumDistinct(Expression<Func<TResult, decimal>> column)
        {
            throw UnsupportedProjectionAggregate("SumDistinct");
        }

        public decimal Average(Expression<Func<TResult, decimal>> column)
        {
            throw UnsupportedProjectionAggregate("Average");
        }

        public decimal AvgDistinct(Expression<Func<TResult, decimal>> column)
        {
            throw UnsupportedProjectionAggregate("AvgDistinct");
        }

        public decimal Min(Expression<Func<TResult, decimal>> column)
        {
            throw UnsupportedProjectionAggregate("Min");
        }

        public decimal Max(Expression<Func<TResult, decimal>> column)
        {
            throw UnsupportedProjectionAggregate("Max");
        }

        public bool Any()
        {
            // 与 Count() 同一行集定义（From + Where），只换执行方式：命中第一行即返回。
            return ExistsProbe.Execute(_context, _node, RouteOverride);
        }

        /// <summary>只渲染 <see cref="Any"/> 的产物，不执行 —— 测试与诊断出口。</summary>
        internal RenderedSql RenderAnySql()
        {
            return ExistsProbe.RenderSql(_context, _node);
        }

        public bool All(Expression<Func<TResult, bool>> predicate)
        {
            throw UnsupportedProjectionAggregate("All");
        }

        public TValue ToScalar<TValue>(Expression<Func<TResult, TValue>> selector)
        {
            throw UnsupportedProjectionAggregate("ToScalar");
        }

        // ─────────────────────────── 异步孪生（主计划 §4.18） ───────────────────────────
        // 投影链只镜像「高频 + 语义成立」的终态：ToListAsync / FirstAsync / FirstOrDefaultAsync /
        // SingleOrDefaultAsync / LastAsync / LastOrDefaultAsync / CountAsync / AnyAsync /
        // ToDictionaryAsync / ToScalarAsync。
        // 聚合族（Sum/Average/…）在投影链上本就抛（见 UnsupportedProjectionAggregate），不同步镜像。

        public async Task<List<TResult>> ToListAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            RenderedSql rendered = Render();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                return await ReadListAsync(reader).ConfigureAwait(false);
            }
        }

        public async Task<TResult> FirstAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // 只读 1 行（SQL 侧 Take(1)）。
            List<TResult> list = await ReadRowsAsync(1, cancellationToken).ConfigureAwait(false);
            if (list.Count == 0)
            {
                throw new InvalidOperationException("查询没有返回任何行，FirstAsync() 无法给出结果。");
            }

            return list[0];
        }

        public async Task<TResult> FirstOrDefaultAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            List<TResult> list = await ReadRowsAsync(1, cancellationToken).ConfigureAwait(false);
            return list.Count == 0 ? default(TResult) : list[0];
        }

        public async Task<TResult> SingleOrDefaultAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            List<TResult> list = await ReadRowsAsync(2, cancellationToken).ConfigureAwait(false);
            if (list.Count == 0)
            {
                return default(TResult);
            }

            if (list.Count > 1)
            {
                throw new InvalidOperationException("查询返回了多行，SingleOrDefaultAsync() 要求唯一结果。");
            }

            return list[0];
        }

        public async Task<TResult> LastAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            List<TResult> list = await ReadLastRowsAsync(cancellationToken).ConfigureAwait(false);
            if (list.Count == 0)
            {
                throw new InvalidOperationException("查询没有返回任何行，LastAsync() 无法给出结果。若允许无结果，请改用 LastOrDefaultAsync()。");
            }

            return list[0];
        }

        public async Task<TResult> LastOrDefaultAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            List<TResult> list = await ReadLastRowsAsync(cancellationToken).ConfigureAwait(false);
            return list.Count == 0 ? default(TResult) : list[0];
        }

        public async Task<long> CountAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // 与同步版共用同一个渲染出口 —— Distinct / 分组的派生表逻辑只写一次。
            RenderedSql rendered = RenderCountSql();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, IsTempSource))
            {
                object raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (raw == null || raw == DBNull.Value)
                {
                    return 0L;
                }

                return Convert.ToInt64(raw, CultureInfo.InvariantCulture);
            }
        }

        public Task<bool> AnyAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            return ExistsProbe.ExecuteAsync(_context, _node, RouteOverride, cancellationToken);
        }

        /// <summary>
        /// 按 <paramref name="keySelector"/> 建字典（同步版，重复键抛）。
        /// 语义与 <see cref="ToDictionaryAsync{TKey}"/> 逐条对应。
        /// </summary>
        public Dictionary<TKey, TResult> ToDictionary<TKey>(Expression<Func<TResult, TKey>> keySelector)
        {
            if (keySelector == null)
            {
                throw new ArgumentNullException("keySelector");
            }

            List<TResult> list = ToList();

            Func<TResult, TKey> keyGetter = keySelector.Compile();
            Dictionary<TKey, TResult> dictionary = new Dictionary<TKey, TResult>();
            for (int i = 0; i < list.Count; i++)
            {
                dictionary.Add(keyGetter(list[i]), list[i]);
            }

            return dictionary;
        }

        public async Task<Dictionary<TKey, TResult>> ToDictionaryAsync<TKey>(
            Expression<Func<TResult, TKey>> keySelector,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (keySelector == null)
            {
                throw new ArgumentNullException("keySelector");
            }

            List<TResult> list = await ToListAsync(cancellationToken).ConfigureAwait(false);

            Func<TResult, TKey> keyGetter = keySelector.Compile();
            Dictionary<TKey, TResult> dictionary = new Dictionary<TKey, TResult>();
            for (int i = 0; i < list.Count; i++)
            {
                dictionary.Add(keyGetter(list[i]), list[i]);
            }

            return dictionary;
        }

        public Task<TValue> ToScalarAsync<TValue>(
            Expression<Func<TResult, TValue>> selector,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            // 投影链上 ToScalar 概念错位（与同步版一致），同步抛出（无需真正异步）。
            throw UnsupportedProjectionAggregate("ToScalarAsync");
        }

        private NotSupportedException UnsupportedProjectionAggregate(string method)
        {
            return new NotSupportedException(
                "投影链上不支持 " + method + "()。聚合（Sum/Count/…）应写在 Select 之前、作用于源实体列，"
                + "例如 db.From<T>().Where(…).Sum(x => x.Qty)。投影已是结果形态，其上聚合是概念错位。",
                "投影聚合",
                _context.Dialect.Name,
                null);
        }

        // ─────────────────────────── 物化 ───────────────────────────

        private List<TResult> ReadList(DbDataReader reader)
        {
            List<TResult> list = new List<TResult>();
            while (reader.Read())
            {
                list.Add(ReadOne(reader));
            }

            return list;
        }

        private async Task<List<TResult>> ReadListAsync(DbDataReader reader)
        {
            List<TResult> list = new List<TResult>();
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                list.Add(ReadOne(reader));
            }

            return list;
        }

        private TResult ReadOne(DbDataReader reader)
        {
            // ★ P28：有绑定表时一律按「列 → 属性」绑定回填（整实体二级回填 / 同列复用）。
            if (_bindings != null)
            {
                return ReadOneBound(reader);
            }

            // ① 标量 / 匿名类型：都从第 0 列起按序读。
            //    ★ P27：进入条件 = `_ctor != null`（匿名类型，由构造函数定序）
            //    **或** `_writableProperties` 为空（标量 / string / byte[]）。
            //    ⚠️ 这里**还有一条**必须加：TResult 是值类型时也算标量 —— 反例是 decimal?，
            //    它有 2 个可写属性（HasValue / Value），只看属性会误判成 DTO（详见构造函数说明）。
            //    ⚠️ 同时**不能**只看值类型：匿名类型 TResult 是引用类型，收窄会让它掉进
            //    DTO 分支 → Activator.CreateInstance 抛 MissingMethodException（实测踩到）。
            if (_ctor != null
                || typeof(TResult).IsValueType
                || _writableProperties == null || _writableProperties.Count == 0)
            {
                if (_ctor != null)
                {
                    // ③ 匿名类型：构造函数参数按列序匹配。
                    object[] args = new object[_ctorParams.Length];
                    for (int i = 0; i < args.Length; i++)
                    {
                        if (reader.IsDBNull(i))
                        {
                            // ★ P25 守卫：NULL 装进非空值类型构造参数 ⇒ 抛（否则被拆箱成 default）。
                            //   ⚠️ P27：判据用**用户声明侧**的类型（DeclaredTypeAt）而不是构造参数类型 ——
                            //   匿名类型的构造参数不保留可空标注，否则 Select<T, decimal?> 会失效。
                            OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                                _node,
                                i,
                                _ctorParams[i].Name,
                                DeclaredTypeAt(i),
                                _context.Dialect.Name);

                            args[i] = null;
                            continue;
                        }

                        args[i] = Coerce(reader.GetValue(i), _ctorParams[i].ParameterType);
                    }

                    return (TResult)_ctor.Invoke(args);
                }

                if (reader.IsDBNull(0))
                {
                    // ★ P27 守卫：标量出口同样不许静默返回 default(TResult)。
                    //   单列投影 Select(x => x.Amount) 读到 NULL 时静默给 0，
                    //   与 DTO 成员的情况是同一个缺陷。
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        DBNull.Value, typeof(TResult), "投影标量", _context.Dialect.Name);

                    return default(TResult);
                }

                object scalar = reader.GetValue(0);
                return (TResult)EntityReader.CoerceScalar(scalar, typeof(TResult));
            }

            // ② DTO：逐属性 set。
            // ★ D306：结果集少列时**不许静默留 default** —— 此前循环写作
            //   `i < _writableProperties.Count && i < reader.FieldCount`，少的那几个属性
            //   会静默保持 0 / null / 0001-01-01，而 API 报「查到了」。
            //   同一件事在匿名类型物化器（SetOperationBuilder.ReadAnonymous）里是**抛**的。
            ResultShapeGuard.RequireEnoughColumns(
                _node.Items.Count, reader.FieldCount, "投影", _context.Dialect.Name);

            TResult result = Activator.CreateInstance<TResult>();

            for (int i = 0; i < _writableProperties.Count && i < reader.FieldCount; i++)
            {
                if (reader.IsDBNull(i))
                {
                    // ★ P25 守卫：NULL 装进非空值类型属性 ⇒ 抛（否则保留 default）。
                    PropertyInfo property = _writableProperties[i];
                    OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                        _node,
                        i,
                        property.Name,
                        property.PropertyType,
                        _context.Dialect.Name);

                    continue;
                }

                object raw = reader.GetValue(i);
                _writableProperties[i].SetValue(
                    result, EntityReader.CoerceScalar(raw, _writableProperties[i].PropertyType), null);
            }

            return result;
        }

        /// <summary>
        /// 按投影绑定表回填一行（P28/P29）。三类槽位：
        /// ① 标量列 → Coerce 后写入属性；② 同列多属性（去重）→ 同一列值写多处；
        /// ③ 属性 = 对象（<see cref="ProjectionBinding.Children"/>）→ 递归造子对象再写入
        /// （<b>层数不限</b>，匿名子对象按构造函数实参造）。
        /// </summary>
        private TResult ReadOneBound(DbDataReader reader)
        {
            // ★ D306：绑定表驱动的物化器。少列时 <c>reader.IsDBNull(binding.ColumnIndex)</c>
            //   会抛 <c>ArgumentOutOfRangeException: 'ordinal' argument is out of range</c> ——
            //   不是静默错值，但报文完全指不出「哪条 SQL、缺了哪几列」。
            //   用同一个判据先拦：需要的列数 = 投影项数（<c>_node.Items.Count</c>）。
            ResultShapeGuard.RequireEnoughColumns(
                _node.Items.Count, reader.FieldCount, "投影", _context.Dialect.Name);

            // 匿名 / 只读类型：先物化每个成员的值，再交给构造函数（参数序 = 成员序）。
            if (_ctor != null)
            {
                object[] args = new object[_ctorParams.Length];
                for (int i = 0; i < args.Length && i < _bindings.Count; i++)
                {
                    args[i] = MaterializeSlot(reader, _bindings[i]);
                }

                return (TResult)_ctor.Invoke(args);
            }

            TResult result = Activator.CreateInstance<TResult>();
            for (int i = 0; i < _bindings.Count; i++)
            {
                ProjectionBinding binding = _bindings[i];
                object value = MaterializeSlot(reader, binding);
                SetMember(binding.Member, result, value, binding.TargetType);
            }

            return result;
        }

        /// <summary>
        /// 物化绑定表里的一个槽位：标量列直接读 + Coerce；容器节点递归造子对象（P29：层数不限）。
        /// </summary>
        private object MaterializeSlot(DbDataReader reader, ProjectionBinding binding)
        {
            if (binding.Children == null)
            {
                if (reader.IsDBNull(binding.ColumnIndex))
                {
                    // ★ 沿用 P25/P27 守卫：NULL 装进非空值类型目标 ⇒ 抛。
                    OuterJoinNullGuard.ThrowIfNullIntoNonNullable(
                        _node,
                        binding.ColumnIndex,
                        binding.Member == null ? "?" : binding.Member.Name,
                        binding.TargetType,
                        _context.Dialect.Name);

                    return null;
                }

                object rawValue = reader.GetValue(binding.ColumnIndex);

                // ★ 读路径的值转换（D289）：与实体物化走**同一处**逻辑。
                //   投影的成员不是实体列（没有 TableInfo），但它的 [ValueConverter] 一样要生效 ——
                //   ColumnInfo.ForProjection 会解析特性，ToModelValue 负责"归一 + 转换"。
                PropertyInfo asProperty = binding.Member as PropertyInfo;

                if (asProperty != null)
                {
                    ColumnInfo projected = ColumnInfo.ForProjection(asProperty);

                    if (projected.Converter != null)
                    {
                        if (rawValue == null || rawValue == DBNull.Value)
                        {
                            return null;
                        }

                        return projected.ToModelValue(rawValue);
                    }
                }

                return Coerce(rawValue, binding.TargetType);
            }

            // ★ P29：容器没有无参构造时（匿名类型必属此类），按子槽位顺序作构造实参 Invoke。
            //   二者互斥：Ctor 非空 ⇒ 目标类型没有公开无参构造（构建期已定，见 AttachNestedCtor）。
            if (binding.Ctor != null)
            {
                object[] ctorArgs = new object[binding.Children.Count];
                for (int i = 0; i < binding.Children.Count; i++)
                {
                    ctorArgs[i] = MaterializeSlot(reader, binding.Children[i]);
                }

                return binding.Ctor.Invoke(ctorArgs);
            }

            object sub = Activator.CreateInstance(binding.TargetType);
            for (int i = 0; i < binding.Children.Count; i++)
            {
                ProjectionBinding child = binding.Children[i];
                object childValue = MaterializeSlot(reader, child);
                SetMember(child.Member, sub, childValue, child.TargetType);
            }

            return sub;
        }

        /// <summary>把已 Coerce 的值写进属性 / 字段。</summary>
        private static void SetMember(MemberInfo member, object target, object value, Type targetType)
        {
            if (member == null)
            {
                return;
            }

            // 非空值类型 + null：守卫已在 MaterializeSlot 抛出，这里只是防御性跳过。
            // （值转换已在 MaterializeSlot 的 Coerce 之前完成，见那里的注释。）
            if (value == null && targetType != null && targetType.IsValueType
                && Nullable.GetUnderlyingType(targetType) == null)
            {
                return;
            }

            PropertyInfo property = member as PropertyInfo;
            if (property != null)
            {
                property.SetValue(target, value, null);
                return;
            }

            FieldInfo field = member as FieldInfo;
            if (field != null)
            {
                field.SetValue(target, value);
            }
        }

        private static object Coerce(object raw, Type target)
        {
            if (raw == null || raw == DBNull.Value)
            {
                return null;
            }

            return EntityReader.CoerceScalar(raw, target);
        }

        private RenderedSql Render()
        {
            RenderedSql rendered = StatementCompiler.Compile(
                _context, _node, null, "投影链渲染", StatementCompiler.GuardSet.SelectChain);
            AttachProjectionBindings(rendered);
            return rendered;
        }

        /// <summary>美化渲染（读 <c>WaahDBLOptions.Format</c>；未配置则与单行渲染等价）。</summary>
        private RenderedSql RenderPretty()
        {
            RenderedSql rendered = StatementCompiler.Compile(
                _context, _node, _context.FormatOptions, "投影链渲染", StatementCompiler.GuardSet.SelectChain);
            AttachProjectionBindings(rendered);
            return rendered;
        }

        /// <summary>
        /// P28：把投影绑定表挂到渲染产物上（仅在有绑定表时）。
        /// <para>
        /// 物化用的仍是实例字段 <see cref="_bindings"/>；这里把同一份绑定交出去，
        /// 让 <c>ToRendered()</c> 的消费方拿到自包含产物。DML / 无投影查询不经过本方法，
        /// <c>ProjectionBindings</c> 恒为空列表。
        /// </para>
        /// </summary>
        private void AttachProjectionBindings(RenderedSql rendered)
        {
            if (_bindings == null)
            {
                return;
            }

            for (int i = 0; i < _bindings.Count; i++)
            {
                rendered.ProjectionBindings.Add(_bindings[i]);
            }
        }

        private RenderedSql Render(SelectNode node)
        {
            return StatementCompiler.Compile(
                _context, node, null, "投影链内部渲染", StatementCompiler.GuardSet.None);
        }
    }
}
