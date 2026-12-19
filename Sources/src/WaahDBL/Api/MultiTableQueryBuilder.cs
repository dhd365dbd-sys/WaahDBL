using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
using WaahDBL.Dialect;
using WaahDBL.Expressions;
using WaahDBL.Materialize;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// 多表查询链的实现核心（不泛型，通过 <c>Type[]</c> + <c>string[]</c> 表达 N 张表）。
    /// 对外由 <c>IFrom&lt;T1,…,T14&gt;</c> 接口族薄封装（接口方法只做类型擦除后的转发）。
    /// </summary>
    internal sealed class MultiTableQueryBuilder : IMultiTerminal
    {
        private readonly WaahDBLContext _context;
        private readonly Type[] _types;
        private readonly string[] _aliases;
        private readonly TableSlot[] _slots;

        /// <summary>本条语句的路由覆盖（D288）—— 由 <c>db.UseMaster().From&lt;T1,T2&gt;()</c> 设置。</summary>
        internal RouteOverride RouteOverride { get; set; }

        /// <summary>
        /// 任一表位是临时表 → 整条语句必须走主库（D288）。
        /// <para>
        /// ⚠️ <b>这只是一个加速提示，不是正确性保障</b>（P38）：真正保证「碰临时表必走主库」的是
        /// <c>WaahDBLContext.CreateCommand</c> 里的扫描（按已登记临时表的映射名判 SQL 文本）。
        /// 这一位只在<b>顶层表位</b>可知，看不到 JOIN 右表 / 派生表 / WHERE 子查询 / CTE 体内 ——
        /// 而那几处已经漏过（P38 修的 4 条正是这类）。别再往这里补特例。
        /// </para>
        /// </summary>
        private bool _hasTempSource;
        private readonly TableInfo[] _tables;
        private readonly bool[] _isProjection;
        private readonly SelectNode _node;
        private readonly ParameterCollector _parameters;

        /// <summary>
        /// 本次已登记的<b>分组键</b>元素（V37 闸门用）：GroupBy 写在 Select 之前，
        /// 到 Select 时校验「投影里裸露的列都在 GROUP BY 里」（聚合调用内部除外）。
        /// </summary>
        private readonly List<Expression> _groupKeyElements = new List<Expression>();

        /// <summary>
        /// 与 <c>_node.From.Joins</c> 等长的标记（V55）：第 i 跳 JOIN 的 ON 条件是否引用了<b>目标表</b>（主表）。
        /// <para>
        /// <b>为什么要提前记</b>：PG / SQLite 的多表 DML 里目标表不能进 FROM，
        /// 后续跳的 ON 一旦引用目标表就写不出来（ON 只能引用 FROM 中已出现的表）。
        /// 判这个事实需要"ON 里出现了哪些别名"，而 <c>Join</c> 解析 lambda 形参时
        /// 已经算出了参与表的索引（<c>indices</c>）—— 在这里顺手记下，
        /// 比事后去遍历 SqlNode 树找列别名更准也更省。
        /// </para>
        /// <para>
        /// <b>与实际 JOIN 链一一对应</b>：<c>Join</c> 每次调用恰好向 <c>Joins</c> 追加一个节点，
        /// 两条分支（CROSS / 普通）都追加，故此列表与 JOIN 链同长同序。
        /// </para>
        /// </summary>
        private readonly List<bool> _joinOnReferencesTarget = new List<bool>();

        /// <summary>
        /// 字符串形态构造（旧路径）：把别名原样转成物理表位。
        /// </summary>
        internal MultiTableQueryBuilder(WaahDBLContext context, Type[] types, string[] aliases)
            : this(context, types, TableSlot.PhysicalArray(aliases))
        {
        }

        /// <summary>
        /// 表位构造（V29）：每一位可以是物理表位，也可以是 CTE 表位。
        /// <para>
        /// 字符串构造是它的特例（全部物理表位），两者行为完全等价 ——
        /// 旧路径的 120 处调用因此一行都不用改。
        /// </para>
        /// </summary>
        internal MultiTableQueryBuilder(WaahDBLContext context, Type[] types, TableSlot[] slots)
        {
            if (types == null || types.Length < 2)
            {
                throw new ArgumentException("多表查询至少需要 2 张表。");
            }

            if (slots == null || slots.Length != types.Length)
            {
                throw new ArgumentException("表位数量必须与表数量一致（多表 From 强制每个表位都给别名）。");
            }

            for (int i = 0; i < slots.Length; i++)
            {
                // ★ 表位为 null 必须构建期拦下（D288）：否则会渲染出 "FROM a, " 这种残缺 SQL，
                //   或者到驱动层才炸（报错点离成因很远）。
                if (slots[i] == null)
                {
                    throw new ArgumentNullException(
                        "slots[" + i + "]",
                        "多表查询的表位不能为 null（第 " + (i + 1) + " 张表）。"
                        + "字符串形态 From<T1,T2>(\"a\", \"b\") 的每个别名都必须非空。");
                }

                if (slots[i].IsTemp)
                {
                    _hasTempSource = true;
                }
            }

            // ★ 消费"待用的多表路由覆盖"（与 Ado 的槽位分开，见 PendingMultiRouteOverride 的注释）。
            RouteOverride = context.PendingMultiRouteOverride;
            context.PendingMultiRouteOverride = null;

            // ★ 临时表存活检查：多表链不走 TableSlotResolver，必须在这里逐个问一遍。
            //   漏了就会出现「释放后仍能拼 SQL」—— 而 SQLite/Oracle 的实体表名被折叠成 dbo_xxx 掩盖了问题，
            //   在 PG 上则直接落到同名实体表（42P01 还是好的，最坏是静默读到业务表）。
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] != null)
                {
                    slots[i].EnsureUsable(context);
                }
            }

            _context = context;
            _types = types;
            _parameters = new ParameterCollector();

            _aliases = new string[slots.Length];
            _slots = new TableSlot[slots.Length];
            _tables = new TableInfo[types.Length];
            _isProjection = new bool[types.Length];

            // 表池：From<T1,…,Tn>(表位…) 声明的全部表（含主表）。
            // 它只描述"用户声明了哪些表"，与"哪些表真的进了 FROM"（_node.From.Joins）是两件事。
            // 形态判定（全 JOIN / 全逗号）在渲染期由这份表池驱动。
            List<FromTableRef> pool = new List<FromTableRef>(types.Length);
            for (int i = 0; i < types.Length; i++)
            {
                TableSlot slot = slots[i];
                if (slot == null)
                {
                    throw new ArgumentNullException(
                        "slots",
                        "第 " + (i + 1) + " 个表位为 null：物理表位写 db[\"别名\"]，"
                        + "CTE 表位写 ctes[\"名\", \"别名\"]。");
                }

                _aliases[i] = slot.Alias;
                _slots[i] = slot;

                if (slot.IsCte)
                {
                    // CTE 表位：行类型没有 [Table]（它压根不是表），列名 = 属性名。
                    _isProjection[i] = true;
                    _tables[i] = TableInfo.ForProjection(types[i]);

                    FromTableRef cteRef = new FromTableRef(null, null, slot.Alias);
                    cteRef.CteName = slot.CteName;
                    pool.Add(cteRef);
                    continue;
                }

                // 投影类（无 [Table]）走 ForProjection：它没有物理表名，靠 WithSubQuery/WithApply
                // 后置绑定成派生表；物理表走 MetadataCache.Get。
                bool isProjection = Attribute.GetCustomAttribute(
                    types[i], typeof(TableAttribute), false) == null;
                _isProjection[i] = isProjection;

                _tables[i] = isProjection
                    ? TableInfo.ForProjection(types[i])
                    : MetadataCache.Get(types[i]);

                // V49：把「投影类占位」标到表池成员上 —— 守卫要能从**节点**判定
                //（渲染出口不止一个：Select 之后会转到 ProjectionBuilder）。
                // 物理表名覆盖（分表，V78）：slot.PhysicalName 非空时表名用它，schema 沿用默认。
                FromTableRef tableRef = new FromTableRef(
                    slot.ResolveSchema(_tables[i]), slot.ResolvePhysicalName(_tables[i]), slot.Alias);
                tableRef.IsProjectionPlaceholder = isProjection;
                if (slot.DeclaresPhysicalName)
                {
                    tableRef.ExplicitPhysicalName = slot.PhysicalName;
                }

                pool.Add(tableRef);
            }

            _node = new SelectNode();

            // 主表：CTE 表位走 (cteName, alias) 构造，物理表位走 (schema, table, alias)。
            if (slots[0].IsCte)
            {
                _node.From = new FromNode(slots[0].CteName, slots[0].Alias);
            }
            else
            {
                // 物理表名覆盖（分表，V78）：主表位带 PhysicalName 时表名用它，schema 沿用默认。
                _node.From = FromNode.ForSlot(
                    slots[0], slots[0].ResolveSchema(_tables[0]), slots[0].ResolvePhysicalName(_tables[0]), slots[0].Alias);
            }

            _node.From.DeclaredTables = pool;

            // 定义区随表位带入（V29 §5.2）：按名幂等并入 WITH。
            for (int i = 0; i < slots.Length; i++)
            {
                CteSet.MergeInto(slots[i].Set, _node.With);
            }
        }

        // ─────────────────────────── JOIN ───────────────────────────

        /// <summary>
        /// 接入一次 JOIN（V22 R1：arity 任意）。
        /// <para>
        /// <paramref name="on"/> 的形参个数 = 本次 ON 条件参与引用的表数（1..n）。
        /// <b>最后一个形参 = 本次接入的表（右表）</b>，前面的都是已声明表的引用，
        /// 与既有 2 参形态语义完全一致（参数 0 左、参数 1 右）。
        /// </para>
        /// <para>
        /// arity 1 是合法签名位但语义不成立（没有"接入哪张表"），按项目铁律构建期否决、不静默降级。
        /// </para>
        /// </summary>
        internal MultiTableQueryBuilder Join(JoinType type, LambdaExpression on, Type[] expectedTypes)
        {
            if (on == null)
            {
                throw new ArgumentNullException("on");
            }

            if (expectedTypes == null)
            {
                throw new ArgumentNullException("expectedTypes");
            }

            // 能力门禁：RIGHT / FULL JOIN 若当前方言不支持（MySQL 语法层面无 FULL，
            // SQLite < 3.39.0 无 RIGHT/FULL），在此构建期否决。
            // 内层（子查询 / WithApply 内层）不经过本方法，由各渲染器的 GetJoinKeyword 兜底，
            // 两处共用 JoinCapabilityGuard 保证判定与文案一致。
            JoinCapabilityGuard.EnsureSupported(_context.Dialect, type);

            int count = on.Parameters.Count;
            if (count != expectedTypes.Length)
            {
                throw new NotSupportedException(
                    "JOIN 的 ON 谓词有 " + count + " 个参数，但只声明了 " + expectedTypes.Length + " 个泛型实参。",
                    "JOIN",
                    _context.Dialect.Name,
                    null);
            }

            if (count < 2)
            {
                throw new NotSupportedException(
                    "JOIN 的 ON 至少需要 2 张表（本次只声明了 " + count + " 张）。"
                    + "第一个形参是已声明表、最后一个形参是本次接入的表。",
                    "JOIN",
                    _context.Dialect.Name,
                    null);
            }

            // 逐位解析：形参名 → 别名 → 表位，并校验该位的表模型类型 === 该位泛型实参（V-A）。
            // 按别名而非按类型查索引，是自连接成立的前提 —— 同类型的两张表只能靠别名区分。
            int[] indices = new int[count];
            for (int i = 0; i < count; i++)
            {
                string side = i == count - 1
                    ? "右表（本次接入的表）"
                    : "第 " + (i + 1) + " 张表";
                indices[i] = ResolveJoinSide(on.Parameters[i], expectedTypes[i], side);
            }

            int rightIndex = indices[count - 1];

            // JOIN 右表不能是主表（主表是 JOIN 树的根，不能作为右表重复接入）。
            if (rightIndex == 0)
            {
                throw new NotSupportedException(
                    "JOIN 的右表不能是 FROM 主表（" + _tables[rightIndex].EntityType.Name + "）。"
                    + "主表是 JOIN 树的根，请把主表放在前面的位置、把本次接入的表放在最后一个泛型实参。",
                    "JOIN",
                    _context.Dialect.Name,
                    null);
            }

            if (type == JoinType.Cross)
            {
                // CROSS JOIN 无 ON。但主计划里 CrossJoin 也传了 predicate（用于一致性），此处忽略谓词。
                _node.From.Joins.Add(new JoinNode(
                    JoinType.Cross,
                    BuildJoinTarget(rightIndex),
                    null));
                MarkConsumed(rightIndex);
                _joinOnReferencesTarget.Add(false);
                return this;
            }

            // 翻译 ON 条件：绑定全部 count 个参数（参数名 = 别名）。
            List<SourceBinding> bindings = new List<SourceBinding>(count);
            for (int i = 0; i < count; i++)
            {
                int index = indices[i];
                bindings.Add(new SourceBinding(
                    on.Parameters[i].Name, _tables[index], _aliases[index]));
            }

            SqlExpressionTranslator translator = new SqlExpressionTranslator(bindings, _parameters, _context.Dialect);
            SqlNodeBase condition = translator.TranslatePredicate(on.Body);

            _node.From.Joins.Add(new JoinNode(
                type,
                BuildJoinTarget(rightIndex),
                condition));

            MarkConsumed(rightIndex);

            // V55：记下本跳的 ON 有没有引用目标表（主表 = 表池第 0 位）。
            // 右表已在上面被排除（rightIndex == 0 直接抛），故只需看前面的形参。
            bool referencesTarget = false;
            for (int i = 0; i < count - 1; i++)
            {
                if (indices[i] == 0)
                {
                    referencesTarget = true;
                    break;
                }
            }

            _joinOnReferencesTarget.Add(referencesTarget);

            return this;
        }

        /// <summary>
        /// 解析 JOIN 一侧的操作数：lambda 形参名 → 别名 → 表位，
        /// 并校验该表位声明的表模型类型 === 泛型实参（V-A：把"类型"与"参数名"两条轨道焊成一条）。
        /// </summary>
        /// <param name="parameter">ON 谓词对应位置的形参。</param>
        /// <param name="declared">该位置写下的泛型实参（TLeft / TRight）。</param>
        /// <param name="side">"左表" / "右表"，仅用于报错定位。</param>
        private int ResolveJoinSide(ParameterExpression parameter, Type declared, string side)
        {
            int index = IndexOfAlias(parameter.Name);
            if (index < 0)
            {
                // 参数名不在别名空间。若泛型实参本身在表池里，说明写的是类型而非别名 —— 给出可操作的提示。
                int declaredIndex = TryIndexOfType(declared);
                if (declaredIndex >= 0)
                {
                    throw new NotSupportedException(
                        "JOIN " + side + "的 ON 参数名 " + parameter.Name + " 不是已声明的别名。"
                        + "类型 " + declared.Name + " 在 From 里对应的别名是 \"" + _aliases[declaredIndex] + "\"，"
                        + "ON 谓词的两个参数请写成左表、右表的别名（当前别名空间：["
                        + string.Join(", ", _aliases) + "]）。",
                        "JOIN",
                        _context.Dialect.Name,
                        null);
                }

                throw new NotSupportedException(
                    "JOIN " + side + "的类型 " + declared.Name + " 不在当前 From 声明的表集合里。"
                    + "多表查询的 JOIN 只能连接 From<T1,…,Tn>() 已声明的表。",
                    "JOIN",
                    _context.Dialect.Name,
                    null);
            }

            if (_types[index] != declared)
            {
                throw new NotSupportedException(
                    "JOIN " + side + "的类型不一致：泛型实参写的是 " + declared.Name
                    + "，而 ON 参数 \"" + parameter.Name + "\" 对应的别名声明的是 " + _types[index].Name + "。"
                    + "泛型实参按位置给类型、参数名给别名，两者必须指向同一张表。",
                    "JOIN",
                    _context.Dialect.Name,
                    null);
            }

            return index;
        }

        /// <summary>
        /// 构建 JOIN 右表数据源（三种表位形态）：
        /// 投影类占位（已被 WithSubQuery 填充派生表）→ 派生表源；
        /// <b>CTE 表位 → CTE 名</b>；物理表 → 普通表源。
        /// <para>
        /// ⚠️ CTE 分支必须在这里补上：表池（<c>DeclaredTables</c>）的 <c>CteName</c> 是 P1a 加的，
        /// 但当时只接到<b>主表位</b>（<c>_node.From</c>）与逗号形态渲染，<b>漏了 JOIN 右表</b> ——
        /// 结果是自引用 / CTE 作右表时静默退化成行类型的<b>类名</b>（<c>"BomTreeView"</c> 而非
        /// <c>"bom_tree"</c>）：构建期毫无察觉，数据库才报「对象不存在」。P3 补上。
        /// </para>
        /// </summary>
        private FromNode BuildJoinTarget(int index)
        {
            FromTableRef slot = _node.From.DeclaredTables[index];
            if (slot.DerivedSource != null)
            {
                return new FromNode(slot.DerivedSource, _aliases[index]);
            }

            if (slot.CteName != null)
            {
                return new FromNode(slot.CteName, _aliases[index]);
            }

            // 用表池成员的表名（已含分表覆盖，V78）—— 而非元数据默认表名。
            // 否则 db.Table("tiny_202602","i") 作 JOIN 右表时会被打回默认 tiny。
            FromNode target = new FromNode(slot.Schema, slot.TableName, _aliases[index]);
            target.ExplicitPhysicalName = slot.ExplicitPhysicalName;
            return target;
        }

        /// <summary>把表池某位标记为「已被 JOIN/APPLY 消费」，不再作为逗号表重复渲染。</summary>
        private void MarkConsumed(int index)
        {
            _node.From.DeclaredTables[index].IsConsumed = true;
        }

        // ───────────────── WithSubQuery / WithApply（V21 多层嵌套；U4 扩载 1..8 元）─────────────────
        // 0 元 = 不相关：只声明结果集，不决定连接（后续 Join 才接线）。
        // ≥1 元 = 相关：lambda 形参引用外层表 ⇒ SQL 必须写成横向连接（自身即连接）。
        //     A 方案：WithSubQuery 不写 ApplyKind ⇒ 默认 CROSS 语义；要 OUTER 请用 WithApply。
        //     泛型实参按位置给类型（TJ 前缀，避免与外层 T1..Tn 遮蔽 → CS0693）、
        //     形参名给别名、结果类型固定放最后（与 Where<TJ1,TJ2> 同规矩）。

        /// <summary>
        /// 把某投影类占位位替换为子查询派生表（只声明结果集，不决定连接）。
        /// 后面没跟 <c>Join(...)</c> → 逗号格式；跟了 → JOIN 派生表。
        /// </summary>
        /// <typeparam name="TSub">子查询结果类型（必须 == From 占位类型）。</typeparam>
        internal MultiTableQueryBuilder WithSubQuery<TSub>(string alias,
            Expression<Func<IProjection<TSub>>> subquery)
            where TSub : class
        {
            if (subquery == null)
            {
                throw new ArgumentNullException("subquery");
            }

            int index = IndexOfAlias(alias);
            if (index < 0)
            {
                throw new NotSupportedException(
                    "WithSubQuery 的别名 " + alias + " 不在当前 From 声明的表集合里。",
                    "WithSubQuery",
                    _context.Dialect.Name,
                    null);
            }

            if (!_isProjection[index])
            {
                throw new NotSupportedException(
                    "WithSubQuery 只能替换投影类占位（无 [Table] 的类型），别名 " + alias
                    + " 对应的是物理表 " + _tables[index].FullName + "。",
                    "WithSubQuery",
                    _context.Dialect.Name,
                    null);
            }

            if (_types[index] != typeof(TSub))
            {
                throw new NotSupportedException(
                    "WithSubQuery 的结果类型 " + typeof(TSub).Name + " 与 From 占位类型 "
                    + _types[index].Name + " 不一致（铁律：外层内层类型必须一致）。",
                    "WithSubQuery",
                    _context.Dialect.Name,
                    null);
            }

            // 求值 lambda → 已构建的 IProjection<TSub> → 取底层 SelectNode。
            IProjection<TSub> projection = subquery.Compile()();
            IProjectionNode projectionNode = projection as IProjectionNode;
            if (projectionNode == null)
            {
                throw new NotSupportedException(
                    "WithSubQuery 的子查询必须是 db.From<...>().Select(...) 产出的投影对象。",
                    "WithSubQuery",
                    _context.Dialect.Name,
                    null);
            }

            SelectNode innerNode = projectionNode.Node;

            // 把该占位位替换为派生表源。
            FromTableRef slot = _node.From.DeclaredTables[index];
            slot.DerivedSource = innerNode;

            return this;
        }

        /// <summary>
        /// WithSubQuery 相关形态（≥1 个外层表）的统一入口。
        /// <para>
        /// <b>A 方案</b>：不写 ApplyKind ⇒ 按 <c>CROSS</c> 语义落，直接复用 <see cref="WithApplyCore"/>；
        /// 即「内层引用外层表」在 SQL 里只能写成横向连接，与 <c>WithApply(..., ApplyKind.Cross, ...)</c> 同路。
        /// </para>
        /// </summary>
        private MultiTableQueryBuilder WithSubQueryCore(
            string alias, LambdaExpression subquery, Type resultType, Type[] outerTypes)
        {
            if (subquery == null)
            {
                throw new ArgumentNullException("subquery");
            }

            // 与 0 元形态同为一条铁律：WithSubQuery 只能替换投影类占位。
            // （别名不存在的情况交给 WithApplyCore 抛，消息按 operation 显示为 WithSubQuery。）
            int index = IndexOfAlias(alias);
            if (index >= 0 && !_isProjection[index])
            {
                throw new NotSupportedException(
                    "WithSubQuery 只能替换投影类占位（无 [Table] 的类型），别名 " + alias
                    + " 对应的是物理表 " + _tables[index].FullName + "。",
                    "WithSubQuery",
                    _context.Dialect.Name,
                    null);
            }

            return WithApplyCore(alias, ApplyKind.Cross, subquery, resultType, outerTypes, "WithSubQuery");
        }

        /// <summary>
        /// 子查询数据源（相关，1 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TSub>(string alias,
            Expression<Func<TJ1, IProjection<TSub>>> subquery)
            where TJ1 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1) });
        }

        /// <summary>
        /// 子查询数据源（相关，2 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TSub>(string alias,
            Expression<Func<TJ1, TJ2, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2) });
        }

        /// <summary>
        /// 子查询数据源（相关，3 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3) });
        }

        /// <summary>
        /// 子查询数据源（相关，4 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4) });
        }

        /// <summary>
        /// 子查询数据源（相关，5 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5) });
        }

        /// <summary>
        /// 子查询数据源（相关，6 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6) });
        }

        /// <summary>
        /// 子查询数据源（相关，7 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7) });
        }

        /// <summary>
        /// 子查询数据源（相关，8 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8) });
        }

        /// <summary>
        /// 子查询数据源（相关，9 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9) });
        }

        /// <summary>
        /// 子查询数据源（相关，10 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10) });
        }

        /// <summary>
        /// 子查询数据源（相关，11 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TJ11 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10), typeof(TJ11) });
        }

        /// <summary>
        /// 子查询数据源（相关，12 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TJ11 : class where TJ12 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10), typeof(TJ11), typeof(TJ12) });
        }

        /// <summary>
        /// 子查询数据源（相关，13 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TJ13, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TJ13, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TJ11 : class where TJ12 : class where TJ13 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10), typeof(TJ11), typeof(TJ12), typeof(TJ13) });
        }

        /// <summary>
        /// 子查询数据源（相关，14 个外层表）：lambda 形参名 = 外层表别名；
        /// 内层引用外层表 ⇒ SQL 必须写成横向连接，按 <b>CROSS 语义</b>渲染（A 方案）——
        /// SS → <c>CROSS APPLY</c>；PG / MySQL / Oracle → <c>INNER JOIN LATERAL</c>；
        /// SQLite 无横向连接 ⇒ 渲染期显式抛（不静默降级）。
        /// </summary>
        internal MultiTableQueryBuilder WithSubQuery<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TJ13, TJ14, TSub>(string alias,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TJ13, TJ14, IProjection<TSub>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TJ11 : class where TJ12 : class where TJ13 : class where TJ14 : class where TSub : class
        {
            return WithSubQueryCore(alias, subquery, typeof(TSub), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10), typeof(TJ11), typeof(TJ12), typeof(TJ13), typeof(TJ14) });
        }

        /// <summary>非相关 WithApply 重载（内层不引用外层）。</summary>
        internal MultiTableQueryBuilder WithApply<TResult>(string alias, ApplyKind kind,
            Expression<Func<IProjection<TResult>>> subquery)
            where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), null, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，1 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, IProjection<TResult>>> subquery)
            where TJ1 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，2 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，3 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，4 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，5 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，6 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，7 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，8 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，9 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，10 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，11 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TJ11 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10), typeof(TJ11) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，12 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TJ11 : class where TJ12 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10), typeof(TJ11), typeof(TJ12) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，13 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TJ13, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TJ13, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TJ11 : class where TJ12 : class where TJ13 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10), typeof(TJ11), typeof(TJ12), typeof(TJ13) }, "WithApply");
        }

        /// <summary>
        /// 横向连接（相关，14 个外层表）：lambda 形参名 = 外层表别名；
        /// <c>ApplyKind</c> 由调用方给（CROSS 还是 OUTER 是语义要求，不默认）。
        /// </summary>
        internal MultiTableQueryBuilder WithApply<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TJ13, TJ14, TResult>(string alias, ApplyKind kind,
            Expression<Func<TJ1, TJ2, TJ3, TJ4, TJ5, TJ6, TJ7, TJ8, TJ9, TJ10, TJ11, TJ12, TJ13, TJ14, IProjection<TResult>>> subquery)
            where TJ1 : class where TJ2 : class where TJ3 : class where TJ4 : class where TJ5 : class where TJ6 : class where TJ7 : class where TJ8 : class where TJ9 : class where TJ10 : class where TJ11 : class where TJ12 : class where TJ13 : class where TJ14 : class where TResult : class
        {
            return WithApplyCore(alias, kind, subquery, typeof(TResult), new Type[] { typeof(TJ1), typeof(TJ2), typeof(TJ3), typeof(TJ4), typeof(TJ5), typeof(TJ6), typeof(TJ7), typeof(TJ8), typeof(TJ9), typeof(TJ10), typeof(TJ11), typeof(TJ12), typeof(TJ13), typeof(TJ14) }, "WithApply");
        }

        private MultiTableQueryBuilder WithApplyCore(
            string alias, ApplyKind kind, LambdaExpression subquery, Type resultType, Type[] outerTypes,
            string operation)
        {
            if (subquery == null)
            {
                throw new ArgumentNullException("subquery");
            }

            // 构建期能力门禁（P6）：横向连接至少要能写出 APPLY 或 LATERAL 之一 ——
            // 判定读能力位 SupportsApply / SupportsLateral，两者皆 false（如 SQLite）当场否决。
            // 抛点必须落在调用算子的当下、而不是等 ToRendered()：否则 AST 会先被搭出来，
            // 「能力位」就只是文档而不是门禁（这正是本批要修的既有缺陷）。
            JoinType applyJoinType = kind == ApplyKind.Cross ? JoinType.CrossApply : JoinType.OuterApply;
            JoinCapabilityGuard.EnsureApplySupported(_context.Dialect, applyJoinType);

            int index = IndexOfAlias(alias);
            if (index < 0)
            {
                throw new NotSupportedException(
                    operation + " 的结果别名 " + alias + " 不在当前 From 声明的表集合里。",
                    operation,
                    _context.Dialect.Name,
                    null);
            }

            // 铁律 3：内层 Select 返回类型必须 == From 占位类型。
            if (_types[index] != resultType)
            {
                throw new NotSupportedException(
                    operation + " 内层 .Select 返回类型 " + resultType.Name + " 与 From 占位类型 "
                    + _types[index].Name + " 不一致（铁律：外层内层类型必须一致）。",
                    operation,
                    _context.Dialect.Name,
                    null);
            }

            // 内层 lambda body 必须是 .Select(...) 链尾（MethodCallExpression）。
            // 相关引用（o.Id）在此表达式树里是 MemberExpression，必须交给 BuildApplySubquery
            // 解析成列引用，不能 Compile() 求值（求值需要真实实例，而这里没有）。
            MethodCallExpression chainTail = subquery.Body as MethodCallExpression;
            if (chainTail == null)
            {
                throw new NotSupportedException(
                    operation + " 内层必须是 db.From<...>().Where(…).Select(…) 方法链，且以 .Select(...) 收尾。",
                    operation,
                    _context.Dialect.Name,
                    null);
            }

            // 构造翻译器：按 subquery 参数绑定外层表（相关时参数名 = 外层别名）。
            IList<SourceBinding> outerBindings = BuildBindings(subquery.Parameters, outerTypes, operation);
            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                outerBindings, _parameters, _context.Dialect);
            translator.AttachOuterContext(
                _node.From,
                subquery.Parameters.Count > 0 ? subquery.Parameters[0].Name : null);

            SelectNode innerNode = translator.BuildApplySubquery(chainTail);

            // 强制 Select 收尾：内层必须有投影项（不允许"默认全列投影"，铁律）。
            if (innerNode.Items.Count == 0)
            {
                throw new NotSupportedException(
                    operation + " 内层必须以 .Select(...) 收尾（不允许省略投影）。",
                    operation,
                    _context.Dialect.Name,
                    null);
            }

            // ★ V89 B0：把派生表的列别名对齐到目标实体的**物理列名**。
            //   外层对这张表的列引用是按物理列名生成的（"o"."orderno"），而投影别名默认是
            //   属性名（"OrderNo"）。实体带 [Column(Name=…)] 重命名时，两者在大小写敏感的库
            //   （PG / Oracle）上不匹配 ⇒ 42703 / ORA-00904；SS / MySQL 因大小写不敏感而侥幸通过。
            AlignDerivedColumnNames(innerNode, _tables[index]);

            // 造 APPLY 派生表：FromNode(子查询, 别名) → JoinNode(CrossApply/OuterApply, subFrom, null)。
            // 类型在方法入口已算好（连同能力门禁一起），此处复用，避免两处各算一次。
            FromNode subFrom = new FromNode(innerNode, alias);
            _node.From.Joins.Add(new JoinNode(applyJoinType, subFrom, null));

            // 从表池剔除该占位位（已被 APPLY 消费，不再作为逗号表渲染）。
            _node.From.DeclaredTables[index].IsConsumed = true;

            return this;
        }

        /// <summary>
        /// 把派生表（<c>WithApply</c> / <c>WithSubQuery</c> 的产物）的列别名，
        /// 对齐到目标实体的<b>物理列名</b>（V89 B0）。
        /// <para>
        /// <b>修的是什么</b>：派生表暴露的列名来自投影别名（属性名），而外层对该表的引用
        /// 走 <see cref="ColumnInfo.ColumnName"/>（物理列名）。<c>[Column(Name = "orderno")]</c>
        /// 这类重命名会让两者不一致 —— 在 PG / Oracle 上直接 <c>列不存在</c>，
        /// 在 SQL Server / MySQL 上因标识符大小写不敏感而侥幸通过，属于「一半方言能跑」的静默缺陷。
        /// </para>
        /// <para>
        /// <b>为什么按属性名反查而不是按位置</b>：投影项的顺序由用户 lambda 的对象初始化器决定，
        /// 与实体列序不保证一致（用户可以只投影部分列、也可以用表达式）。按属性名匹配是唯一
        /// 不会张冠李戴的判据；匹配不到的项（表达式列、别名不是属性名）保持原样。
        /// </para>
        /// </summary>
        /// <param name="innerNode">内层投影查询（即将被包成派生表）。</param>
        /// <param name="target">目标实体的元数据（物理表走 <c>MetadataCache</c>，投影类走 <c>ForProjection</c>）。</param>
        private static void AlignDerivedColumnNames(SelectNode innerNode, TableInfo target)
        {
            if (target == null || innerNode == null)
            {
                return;
            }

            for (int i = 0; i < innerNode.Items.Count; i++)
            {
                SelectItem item = innerNode.Items[i];
                if (string.IsNullOrEmpty(item.Alias))
                {
                    continue;
                }

                for (int c = 0; c < target.Columns.Count; c++)
                {
                    ColumnInfo column = target.Columns[c];
                    if (column.PropertyName != item.Alias)
                    {
                        continue;
                    }

                    if (column.ColumnName != item.Alias)
                    {
                        item.RenameAlias(column.ColumnName);
                    }

                    break;
                }
            }
        }

        /// <summary>
        /// 按表类型在表池里查位次，未命中返回 -1（不抛）。
        /// 仅用于构造更精准的报错消息；绑定的权威依据是<b>别名</b>，不是类型。
        /// </summary>
        private int TryIndexOfType(Type type)
        {
            for (int i = 0; i < _types.Length; i++)
            {
                if (_types[i] == type)
                {
                    return i;
                }
            }

            return -1;
        }

        // ─────────────────────────── 捕获（Where/OrderBy/Skip/Take/Distinct） ───────────────────────────

        internal MultiTableQueryBuilder Where(LambdaExpression predicate, Type[] expectedTypes)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = TranslateLambda(predicate, ExprContext.Where, expectedTypes, "Where");

            _node.Where = _node.Where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _node.Where, condition);

            return this;
        }

        /// <summary>
        /// 动态 WHERE（V38 / D65）：condition 为 false 时整条谓词不追加（与 <c>HavingIf</c> 同型）。
        /// </summary>
        internal MultiTableQueryBuilder WhereIf(bool condition, LambdaExpression predicate, Type[] expectedTypes)
        {
            return condition ? Where(predicate, expectedTypes) : this;
        }

        /// <summary>
        /// 分组（V19 §3.3 / V37）：展开键选择器（编译期数组字面量 → 多列）并写入 <c>_node.GroupBy</c>。
        /// </summary>
        internal MultiTableQueryBuilder GroupBy(LambdaExpression keySelector, Type[] expectedTypes)
        {
            if (keySelector == null)
            {
                throw new ArgumentNullException("keySelector");
            }

            IList<SourceBinding> bindings = BuildBindings(keySelector.Parameters, expectedTypes, "GroupBy");
            SqlExpressionTranslator translator = new SqlExpressionTranslator(bindings, _parameters, _context.Dialect);
            translator.Context = ExprContext.Select;
            IList<SqlNodeBase> keys = translator.TranslateGroupByKey(keySelector.Body);
            for (int i = 0; i < keys.Count; i++)
            {
                _node.GroupBy.Add(keys[i]);
            }

            // V37 闸门：登记分组键元素，供 Select 时校验「投影裸列 ∈ GROUP BY」。
            IList<Expression> elements = KeyMemberCollector.ExtractKeyElements(keySelector);
            for (int i = 0; i < elements.Count; i++)
            {
                _groupKeyElements.Add(elements[i]);
            }

            return this;
        }

        /// <summary>
        /// 追加 HAVING 条件（V19 §3.4，多次调用按 AND 叠加）。
        /// </summary>
        internal MultiTableQueryBuilder Having(LambdaExpression predicate, Type[] expectedTypes)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = TranslateLambda(predicate, ExprContext.Having, expectedTypes, "Having");

            // ★ D226：与单表链同一道判据（HAVING 只允许分组键的列与聚合值）。
            //   两条链必须都接，否则「多表链能跑、单表链报错」—— 同一语义两套口径。
            GroupKeyProjectionGuard.RequireHaving(_groupKeyElements, predicate, _context.Dialect.Name);

            _node.Having = _node.Having == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _node.Having, condition);

            return this;
        }

        /// <summary>
        /// 动态 HAVING（V19 §3.4）：condition 为 false 时整条谓词不追加。
        /// </summary>
        internal MultiTableQueryBuilder HavingIf(bool condition, LambdaExpression predicate, Type[] expectedTypes)
        {
            return condition ? Having(predicate, expectedTypes) : this;
        }

        // ★ V46：表链 / 分组链（Select 之前）的 OrderBy / Skip / Take / Page / Distinct 已**硬删**
        //   ——「没有 Select，哪来的 ORDER BY」。它们都是「结果集级操作」，统一到投影链：
        //   `…Select(…).OrderBy(…).Take(5)`（IProjection<TResult>）。
        //   分组结果的排序写 `.Select(…).OrderBy(r => new object[]{ r.聚合别名 })` 或 `.OrderBy<表>(…)`。
        //   分页糖 Page(k, n) 的换算（PageRange.ComputeSkip）随实现一起搬到 ProjectionBuilder。

        /// <summary>
        /// 追加锁提示（主计划 §4.15 / V50B §4）。按别名定位表引用，NoLock 落表级、ForUpdate 族落语句级。
        /// <para>
        /// ★ V51：<b>不再按能力位抛错</b> —— 不支持的方言一律**不渲染**
        /// （省略方向恒为「锁得更紧或不变」，见 V50B §4 二态表）。
        /// 保留的校验：① 别名必须在 From 声明集合内；② 同一语句内 ForUpdate 等待策略必须一致。
        /// </para>
        /// <para>
        /// ★ V52 A3：ForUpdate 族还要在<b>构建期解析列名</b>（Oracle 的 <c>OF</c> 要真实列名）。
        /// 多表链上解析不出 ⇒ <b>构建期抛</b>：那里省掉 <c>OF</c> 的语义是「锁全部表」。
        /// </para>
        /// </summary>
        internal MultiTableQueryBuilder Lock(string alias, LockType lockType)
        {
            if (lockType == LockType.None)
            {
                return this;
            }

            FromNode target = FindFromByAlias(alias);
            if (target == null)
            {
                throw new ArgumentException(
                    "锁别名 " + alias + " 不在当前 From 声明的表集合里"
                        + "（搜索范围 = From 主表 + 已建立 JOIN 节点的右表；"
                        + "只写 From<T1,T2>(\"a\",\"b\") 而没 .InnerJoin(…) 的表找不到）。",
                    "alias");
            }

            if (lockType == LockType.NoLock)
            {
                target.LockType = LockType.NoLock;
                return this;
            }

            // ForUpdate 族（ForUpdate / ForUpdateNoWait / ForUpdateSkipLocked）
            if (_node.LockType != LockType.None && _node.LockType != lockType)
            {
                throw new NotSupportedException(
                    "同一查询内的 FOR UPDATE 等待策略必须一致：已声明 " + _node.LockType
                        + "，又传入 " + lockType
                        + "（PG/MySQL/Oracle 的 FOR UPDATE 只允许一个等待修饰）。",
                    "锁提示",
                    _context.Dialect.Name,
                    null);
            }

            target.LockType = lockType;
            _node.LockType = lockType;

            if (!ContainsLockTarget(alias))
            {
                _node.ForUpdateTargets.Add(new LockTarget(alias, ResolveLockColumn(alias)));
            }

            return this;
        }

        /// <summary>
        /// 解析某个别名对应的表上、用于 Oracle <c>FOR UPDATE OF</c> 的真实列名（V52 A3）。
        /// <para>
        /// ★ 多表链上解析不出必须<b>构建期抛</b>，不能退化成裸 <c>FOR UPDATE</c> ——
        /// 多表查询里省掉 <c>OF</c> 的语义是「锁<b>全部</b>表」，与用户点名锁哪张表的意图不符，
        /// 且会带来没预期的死锁。这与「降级只许往更紧方向」那条铁律不冲突：
        /// 那条管的是「丢」锁，这里是「扩」锁。
        /// </para>
        /// </summary>
        private string ResolveLockColumn(string alias)
        {
            int index = Array.IndexOf(_aliases, alias);

            if (index < 0 || index >= _tables.Length)
            {
                throw new ArgumentException(
                    "锁别名 " + alias + " 不在当前 From 声明的表集合里。", "alias");
            }

            if (_isProjection[index])
            {
                throw new NotSupportedException(
                    "锁别名 " + alias + " 指向的不是物理表（CTE 表位或投影类占位），"
                        + "它的列名要到运行期才由子查询决定、构建期解析不出 —— "
                        + "Oracle 的 FOR UPDATE OF 需要真实列名，无法精确锁这张表。",
                    "锁提示",
                    _context.Dialect.Name,
                    null);
            }

            TableInfo table = _tables[index];

            if (table.PrimaryKeys.Count > 0)
            {
                return table.PrimaryKeys[0].ColumnName;
            }

            if (table.Columns.Count > 0)
            {
                return table.Columns[0].ColumnName;
            }

            throw new NotSupportedException(
                "锁别名 " + alias + " 对应的表没有任何列（元数据为空），"
                    + "无法为 Oracle 的 FOR UPDATE OF 取列名。",
                "锁提示",
                _context.Dialect.Name,
                null);
        }

        /// <summary>该别名是否已在语句级锁目标列表里（幂等去重）。</summary>
        private bool ContainsLockTarget(string alias)
        {
            for (int i = 0; i < _node.ForUpdateTargets.Count; i++)
            {
                if (_node.ForUpdateTargets[i].Alias == alias)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 按别名定位表引用。★ V52 小项②：搜索范围是 <b>From 主表 + 已建立 JOIN 节点的右表</b>
        /// （只声明 <c>From&lt;T1,T2&gt;("a","b")</c> 而没有 <c>.InnerJoin(…)</c> 的表不在其中），
        /// 报错消息据此写明 —— 此前消息说「当前 From 声明的表集合」与实际不符。
        /// </summary>
        private FromNode FindFromByAlias(string alias)
        {
            if (_node.From.Alias == alias)
            {
                return _node.From;
            }

            for (int i = 0; i < _node.From.Joins.Count; i++)
            {
                if (_node.From.Joins[i].Target.Alias == alias)
                {
                    return _node.From.Joins[i].Target;
                }
            }

            return null;
        }

        /// <summary>
        /// 把任意多参数 lambda 翻译为 SqlNode。lambda 参数名必须与别名一致，
        /// 且第 i 个参数名解析出的表必须 === 第 i 个泛型实参（V-A）。
        /// </summary>
        /// <param name="lambda">条件/键选择器表达式。</param>
        /// <param name="context">表达式上下文（Where / Having / OrderBy …）。</param>
        /// <param name="expectedTypes">该 lambda 每个形参应具有的表模型类型（按位置对应）。</param>
        /// <param name="operation">算子名，仅用于报错定位。</param>
        private SqlNodeBase TranslateLambda(
            LambdaExpression lambda, ExprContext context, Type[] expectedTypes, string operation)
        {
            IList<SourceBinding> bindings = BuildBindings(lambda.Parameters, expectedTypes, operation);
            SqlExpressionTranslator translator = new SqlExpressionTranslator(bindings, _parameters, _context.Dialect);
            translator.Context = context;

            // WHERE / HAVING / ON 是谓词位，其余（投影 / 排序键 / 分组键）是值位。
            // 同一句 LINQ 在单表链与多表链上必须出同一种写法，否则「换个写法就报错」。
            if (context == ExprContext.Where || context == ExprContext.Having)
            {
                return translator.TranslatePredicate(lambda.Body);
            }

            return translator.Translate(lambda.Body);
        }

        /// <summary>
        /// 把 lambda 的参数列表映射为 SourceBinding 列表（参数名 → 别名），
        /// 并校验「参数名解析出的表」与「泛型实参声明的表」逐个一致。
        /// <para>
        /// 这是双轨焊成单轨的那道焊点：<b>参数名</b>决定怎么渲染（输出哪个别名），
        /// <b>泛型实参</b>决定是不是对的表；两者不一致就当场抛，不再静默生成错列。
        /// </para>
        /// </summary>
        /// <param name="parameters">lambda 形参。</param>
        /// <param name="expectedTypes">每个形参应具有的表模型类型（按位置对应）；null 表示该算子无泛型实参可校验。</param>
        /// <param name="operation">算子名，仅用于报错定位。</param>
        private IList<SourceBinding> BuildBindings(
            IList<ParameterExpression> parameters, Type[] expectedTypes, string operation)
        {
            List<SourceBinding> bindings = new List<SourceBinding>(parameters.Count);
            for (int i = 0; i < parameters.Count; i++)
            {
                ParameterExpression parameter = parameters[i];
                int index = IndexOfAlias(parameter.Name);
                if (index < 0)
                {
                    throw new NotSupportedException(
                        operation + " 的 lambda 参数 " + parameter.Name + " 不在当前查询的别名空间里（["
                        + string.Join(", ", _aliases) + "]）。"
                        + "多表查询的 lambda 参数名必须与 From(…) 声明的别名一致。",
                        "别名空间",
                        _context.Dialect.Name,
                        null);
                }

                // V-A：第 i 个形参名解析出的表，必须 === 第 i 个泛型实参。
                if (expectedTypes != null && i < expectedTypes.Length && _types[index] != expectedTypes[i])
                {
                    throw new NotSupportedException(
                        operation + " 的第 " + (i + 1) + " 个泛型实参写的是 " + expectedTypes[i].Name
                        + "，而第 " + (i + 1) + " 个参数 \"" + parameter.Name + "\" 对应的别名声明的是 "
                        + _types[index].Name + "。泛型实参按位置给类型、参数名给别名，两者必须指向同一张表。",
                        "别名空间",
                        _context.Dialect.Name,
                        null);
                }

                bindings.Add(new SourceBinding(
                    parameter.Name,
                    _tables[index],
                    _aliases[index]));
            }

            return bindings;
        }

        private int IndexOfAlias(string alias)
        {
            for (int i = 0; i < _aliases.Length; i++)
            {
                if (_aliases[i] == alias)
                {
                    return i;
                }
            }

            return -1;
        }

        // ─────────────────────────── 投影 ───────────────────────────

        /// <summary>
        /// 投影（lambda 可以是任意参数组合）。返回 ProjectionBuilder 走终态。
        /// </summary>
        internal IProjection<TResult> Select<TResult>(LambdaExpression selector, Type[] expectedTypes)
        {
            if (selector == null)
            {
                throw new ArgumentNullException("selector");
            }

            IList<SourceBinding> bindings = BuildBindings(selector.Parameters, expectedTypes, "Select");
            SqlExpressionTranslator translator = new SqlExpressionTranslator(bindings, _parameters, _context.Dialect);
            translator.Context = ExprContext.Select;
            IList<ProjectionBinding> projectionBindings;
            IList<SelectItem> projection = translator.TranslateProjection(selector.Body, true, out projectionBindings);

            // ★ V46：原 γ 闸门（「排序键 ∈ 投影列表」）已退役 —— 表链 OrderBy 不存在了，
            //   投影链的排序要么按结果列（天然在投影里），要么按源表列（普通 SELECT 允许）。

            // V37 闸门：分组后投影里裸露的列必须落在 GROUP BY 里（聚合调用内部除外）。
            GroupKeyProjectionGuard.Require(_groupKeyElements, selector, _context.Dialect.Name);

            // 构建投影后的 SelectNode。
            // ★ V46：IsDistinct / Skip / Take / OrderBy **不再需要搬运** —— 本链（Select 之前）
            //   已无入口，`_node` 上它们恒为空；投影节点自己承载这些子句。
            SelectNode projectionNode = new SelectNode();
            projectionNode.From = _node.From;
            projectionNode.Where = _node.Where;

            for (int i = 0; i < projection.Count; i++)
            {
                projectionNode.Items.Add(projection[i]);
            }

            // V19：分组信息延续到投影节点（否则 GROUP BY / HAVING 会丢）。
            for (int i = 0; i < _node.GroupBy.Count; i++)
            {
                projectionNode.GroupBy.Add(_node.GroupBy[i]);
            }

            projectionNode.Having = _node.Having;

            // CTE 定义延续（V22 补漏；延续点共 3 处，同步要求见 QueryBuilder.SelectCore 的注释）。
            // ★ V52 小项①：此处原写「4 处」，与 QueryBuilder 的「3 处」互相矛盾 —— 实为 3 处
            //   （QueryBuilder.SelectCore / 本方法 / SubQueryJoinBuilder.Select）。
            for (int i = 0; i < _node.With.Count; i++)
            {
                projectionNode.With.Add(_node.With[i]);
            }

            // ★ V52 A1（P0-b① 投影丢锁）：锁必须延续 —— 此前清单里没有它，
            //   多表链 `.Lock(…).Select(…)` 在 PG/MySQL/Oracle 上会**一条锁都不输出**（静默）。
            projectionNode.LockType = _node.LockType;

            for (int i = 0; i < _node.ForUpdateTargets.Count; i++)
            {
                projectionNode.ForUpdateTargets.Add(_node.ForUpdateTargets[i]);
            }

            // ★ V52 批次 B（构建期拦截）：与单表链同一判据（GroupBy / Having / 投影内聚合 ⇒ 抛）。
            LockAggregationGuard.EnsureNoLockOnGroupedProjection(projectionNode, _context.Dialect, selector);

            IList<System.Reflection.PropertyInfo> resultProperties = CollectWritableProperties(typeof(TResult));

            // V46：把源表绑定（全部表；参数名 = lambda 参数名 = 表别名）+ 查询级参数收集器
            // 交给投影链 —— 供 IProjection.OrderBy<表>(…) 按源表列排序。
            return new ProjectionBuilder<TResult>(
                _context, projectionNode, resultProperties, null, projectionBindings,
                bindings, _parameters)
            {
                IsTempSource = _hasTempSource,
                RouteOverride = RouteOverride,
            };
        }

        // ─────────────────────────── 多表 UPDATE / DELETE（主计划 §5.2.2 / §5.3.2）───────────────────────────

        /// <summary>
        /// 多表 UPDATE 转向：目标表按<b>类型唯一性</b>解析（P66）—— <c>TTarget</c> 必须在表集合里恰好出现一次。
        /// </summary>
        internal MultiTableUpdateBuilder<TTarget> Update<TTarget>() where TTarget : class
        {
            return UpdateCore<TTarget>(ResolveTargetByType(typeof(TTarget), "UPDATE"));
        }

        /// <summary>
        /// 多表 UPDATE 转向（显式别名）：目标表按<b>别名</b>解析（P66）—— 自连接只能走这个入口。
        /// </summary>
        internal MultiTableUpdateBuilder<TTarget> Update<TTarget>(string alias) where TTarget : class
        {
            return UpdateCore<TTarget>(ResolveTargetByAlias(typeof(TTarget), alias, "UPDATE"));
        }

        /// <summary>
        /// 多表 DELETE 转向：目标表按<b>类型唯一性</b>解析（P66）。
        /// </summary>
        internal MultiTableDeleteBuilder<TTarget> Delete<TTarget>() where TTarget : class
        {
            return DeleteCore<TTarget>(ResolveTargetByType(typeof(TTarget), "DELETE"));
        }

        /// <summary>
        /// 多表 DELETE 转向（显式别名）：目标表按<b>别名</b>解析（P66）—— 自连接只能走这个入口。
        /// </summary>
        internal MultiTableDeleteBuilder<TTarget> Delete<TTarget>(string alias) where TTarget : class
        {
            return DeleteCore<TTarget>(ResolveTargetByAlias(typeof(TTarget), alias, "DELETE"));
        }

        private MultiTableUpdateBuilder<TTarget> UpdateCore<TTarget>(int targetIndex) where TTarget : class
        {
            // 多表 DML 的构建期方言门禁（P21）：表池多于一张表时查 SupportsMultiTableUpdate。
            DmlCapabilityGuard.EnsureMultiTableDmlSupported(_context.Dialect, _tables.Length, "UPDATE");

            // V55 / P65 / P66：连接类型门禁 + 第 1 跳归一化（PG / SQLite 专属）。
            MultiTableDmlJoinGuard.EnsureJoinTypesSupported(
                _context.Dialect,
                _node.From.Joins,
                _joinOnReferencesTarget,
                _context.Options.AllowNonInnerJoinInMultiTableDml,
                _context.Options.CoerceFirstHopJoinToInnerInMultiTableDml,
                "UPDATE");

            // P66：目标表不是链根时，JOIN 树形态在 PG / SQLite 上写不出来（目标表不能进 FROM / USING）。
            MultiTableDmlJoinGuard.EnsureTargetIsChainRootForJoinTree(
                _context.Dialect, _node.From, _aliases[targetIndex], "UPDATE");

            // ★ B55 / D328：<b>CTE 作写目标的门禁</b>（单表路径的 UpdateDeleteBuilders 早有这一条，
            //   多表路径从来没查过）。`SupportsDmlOnCte` 只对 SQL Server 为 true ⇒
            //   PG / MySQL / Oracle / SQLite 上多表 UPDATE 指向 CTE 本该构建期抛，此前一路放行。
            DmlCapabilityGuard.EnsureDmlTargetSupported(_context.Dialect, _slots[targetIndex], "UPDATE");

            return new MultiTableUpdateBuilder<TTarget>(
                _context,
                _tables,
                _aliases,
                _slots[targetIndex],
                _tables[targetIndex],
                _aliases[targetIndex],
                _node.From,
                _node.Where,
                _parameters,
                _node.With);
        }

        private MultiTableDeleteBuilder<TTarget> DeleteCore<TTarget>(int targetIndex) where TTarget : class
        {
            // 多表 DML 的构建期方言门禁（P21）：表池多于一张表时查 SupportsMultiTableDelete。
            DmlCapabilityGuard.EnsureMultiTableDmlSupported(_context.Dialect, _tables.Length, "DELETE");

            // V55 / P65 / P66：连接类型门禁（与 UPDATE 同一条，理由见 MultiTableDmlJoinGuard）。
            MultiTableDmlJoinGuard.EnsureJoinTypesSupported(
                _context.Dialect,
                _node.From.Joins,
                _joinOnReferencesTarget,
                _context.Options.AllowNonInnerJoinInMultiTableDml,
                _context.Options.CoerceFirstHopJoinToInnerInMultiTableDml,
                "DELETE");

            MultiTableDmlJoinGuard.EnsureTargetIsChainRootForJoinTree(
                _context.Dialect, _node.From, _aliases[targetIndex], "DELETE");

            // ★ B55 / D328：CTE 作写目标的门禁（与 UPDATE 同一条，理由见上）。
            DmlCapabilityGuard.EnsureDmlTargetSupported(_context.Dialect, _slots[targetIndex], "DELETE");

            return new MultiTableDeleteBuilder<TTarget>(
                _context,
                _tables,
                _aliases,
                _slots[targetIndex],
                _tables[targetIndex],
                _aliases[targetIndex],
                _node.From,
                _node.Where,
                _parameters,
                _node.With);
        }

        /// <summary>
        /// 解析目标表的下标（按<b>类型唯一性</b>，P66）：<paramref name="targetType"/> 必须在本链声明的
        /// 表集合里<b>恰好出现一次</b>。0 次 ⇒ 这张表没声明；≥2 次（自连接）⇒ 按类型无从区分，须改走别名入口。
        /// <para>
        /// ★ 为什么不能用「首表」当日标（旧行为）：自连接里两张表同类型，
        /// 「取首张」是<b>静默选择</b> —— 用户想改第二张时无路可走（P58 探针 T1）。
        /// 「恰好一次」把含糊情形转成显式报错，正是「构建期否决、不静默降级」。
        /// </para>
        /// </summary>
        private int ResolveTargetByType(Type targetType, string operation)
        {
            int found = -1;
            for (int i = 0; i < _types.Length; i++)
            {
                if (_types[i] != targetType)
                {
                    continue;
                }

                if (found >= 0)
                {
                    throw new NotSupportedException(
                        "多表 " + operation + " 的目标表 " + targetType.Name
                        + " 在 From(…) 里出现了多次（别名 [" + string.Join(", ", _aliases) + "]），"
                        + "按类型无法确定该操作哪一张。请改用 " + EntryNameOf(operation) + "<"
                        + targetType.Name + ">(别名) 显式指定目标别名。",
                        "多表 " + operation + " 目标表",
                        _context.Dialect.Name,
                        null);
                }

                found = i;
            }

            if (found < 0)
            {
                throw new NotSupportedException(
                    "多表 " + operation + " 的目标表 " + targetType.Name
                    + " 不在 From(…) 声明的表集合里（[" + string.Join(", ", TypeNames()) + "]）。",
                    "多表 " + operation + " 目标表",
                    _context.Dialect.Name,
                    null);
            }

            return found;
        }

        /// <summary>
        /// 解析目标表的下标（按<b>别名</b>，P66）：别名必须在本链的别名空间里，且它声明的类型就是
        /// <paramref name="targetType"/>（类型给类型、别名给别名，两者必须指向同一张表）。
        /// </summary>
        private int ResolveTargetByAlias(Type targetType, string alias, string operation)
        {
            if (string.IsNullOrEmpty(alias))
            {
                throw new NotSupportedException(
                    "多表 " + operation + " 的目标别名不能为 null 或空串。两种写法："
                    + "① 按类型唯一性自动解析 —— " + EntryNameOf(operation) + "<T>()"
                    + "（要求 T 在 From(…) 里恰好出现一次）；"
                    + "② 显式指定别名 —— " + EntryNameOf(operation) + "<T>(\"别名\")。",
                    "多表 " + operation + " 目标表",
                    _context.Dialect.Name,
                    null);
            }

            int index = IndexOfAlias(alias);
            if (index < 0)
            {
                throw new NotSupportedException(
                    "别名 \"" + alias + "\" 不在当前 From 的别名空间里（["
                    + string.Join(", ", _aliases) + "]）。多表 DML 的目标别名必须与 From(…) 声明的别名一致。",
                    "多表 " + operation + " 目标表",
                    _context.Dialect.Name,
                    null);
            }

            if (_types[index] != targetType)
            {
                throw new NotSupportedException(
                    "别名 \"" + alias + "\" 声明的是 " + _types[index].Name
                    + "，与目标表类型 " + targetType.Name + " 不符。"
                    + "泛型实参按类型给、别名参数按表给，两者必须指向同一张表。",
                    "多表 " + operation + " 目标表",
                    _context.Dialect.Name,
                    null);
            }

            return index;
        }

        /// <summary>本链声明的表类型名列表（仅用于错误消息）。</summary>
        private string[] TypeNames()
        {
            string[] names = new string[_types.Length];
            for (int i = 0; i < _types.Length; i++)
            {
                names[i] = _types[i].Name;
            }

            return names;
        }

        /// <summary>DML 入口名（仅用于错误消息）：<c>.Update</c> / <c>.Delete</c>。</summary>
        private static string EntryNameOf(string operation)
        {
            return operation == "DELETE" ? ".Delete" : ".Update";
        }

        private static IList<System.Reflection.PropertyInfo> CollectWritableProperties(Type type)
        {
            if (type.IsPrimitive || type.IsEnum || type == typeof(string)
                || type == typeof(decimal) || type == typeof(DateTime)
                || type == typeof(Guid) || type == typeof(byte[]))
            {
                return null;
            }

            System.Reflection.PropertyInfo[] all = type.GetProperties(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            Array.Sort(all, delegate(System.Reflection.PropertyInfo a, System.Reflection.PropertyInfo b)
            {
                return a.MetadataToken.CompareTo(b.MetadataToken);
            });

            List<System.Reflection.PropertyInfo> writable = new List<System.Reflection.PropertyInfo>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].CanWrite && all[i].GetSetMethod() != null)
                {
                    writable.Add(all[i]);
                }
            }

            return writable;
        }

        // ─────────────────────────── 标量终态 ───────────────────────────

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

        public long Count()
        {
            // 分组/HAVING 时由 ScalarQueryNodes 包派生表（否则会把组数算成行数）。
            SelectNode countNode = ScalarQueryNodes.BuildCount(_node);

            RenderedSql rendered = Render(countNode);

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _hasTempSource))
            {
                object raw = command.ExecuteScalar();
                if (raw == null || raw == DBNull.Value)
                {
                    return 0L;
                }

                return Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture);
            }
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

        // ─────────────────────────── 渲染 ───────────────────────────

        private RenderedSql Render()
        {
            return StatementCompiler.Compile(
                _context, _node, null, "多表链渲染", StatementCompiler.GuardSet.SelectChain);
        }

        /// <summary>美化渲染（读 <c>WaahDBLOptions.Format</c>；未配置则与单行渲染等价）。</summary>
        private RenderedSql RenderPretty()
        {
            return StatementCompiler.Compile(
                _context, _node, _context.FormatOptions, "多表链渲染", StatementCompiler.GuardSet.SelectChain);
        }

        private RenderedSql Render(SelectNode node)
        {
            return StatementCompiler.Compile(
                _context, node, null, "多表链内部渲染", StatementCompiler.GuardSet.None);
        }
    }
}
