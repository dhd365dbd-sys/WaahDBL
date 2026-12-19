using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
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
    /// 单表查询链的实现（阶段①捕获 → ③编译 → ④渲染 → ⑤执行 → ⑥物化）。
    /// <para>
    /// 对外只以 <see cref="IFrom{T}"/> 暴露，实现类型 internal——
    /// 用户拿不到、也就无法依赖其内部结构，后续换实现不构成破坏性变更。
    /// </para>
    /// </summary>
    /// <typeparam name="T">实体类型。</typeparam>
    internal sealed class QueryBuilder<T> : IFrom<T>, IGroupResult<T> where T : class
    {
        private readonly WaahDBLContext _context;
        private readonly TableInfo _table;

        /// <summary>
        /// 源表位是否<b>临时表</b>（D288）—— 决定这条语句必须走主库。
        /// <para>
        /// 临时表是会话级对象，只存在于创建它的连接上；走副本会 "object not found"，
        /// 或者更糟（MySQL 可能命中别的会话的同名表）。
        /// </para>
        /// <para>
        /// ⚠️ <b>这只是一个加速提示，不是正确性保障</b>（P38）：真正保证「碰临时表必走主库」的是
        /// <c>WaahDBLContext.CreateCommand</c> 里的扫描（按已登记临时表的映射名判 SQL 文本）。
        /// 这一位只在<b>顶层表位</b>可知，看不到 JOIN 右表 / 派生表 / WHERE 子查询 / CTE 体内 ——
        /// 而那几处已经漏过（P38 修的 4 条正是这类）。别再往这里补特例。
        /// </para>
        /// </summary>
        private bool _isTempSource;
        private readonly string _alias;
        private readonly SelectNode _node;
        private readonly ParameterCollector _parameters;

        /// <summary>
        /// 本链的表位是否「<b>投影类占位</b>」（V49）：类型上没有 <c>[Table]</c>，
        /// 它不是物理表，只能靠 <c>WithSubQuery</c> 后置绑定成派生表。
        /// <para>
        /// 与 <c>MultiTableQueryBuilder._isProjection</c> 同一判据（都是"无 [Table]"），
        /// 用于渲染前守卫：声明了占位却没绑定 ⇒ 构建期抛（不静默产出假表名）。
        /// </para>
        /// </summary>
        private readonly bool _isProjection;

        /// <summary>
        /// 已登记的<b>分组键</b>元素表达式（V37 门禁用）。
        /// <para>
        /// 只在 <c>Select</c> 时刻读取一次：校验「投影里裸露的列是否都落在 GROUP BY 里」
        /// （聚合调用内部除外）。判据在表达式层（V46 后排序门已退役，只剩这一道分组门）。
        /// </para>
        /// </summary>
        private readonly List<Expression> _groupKeyElements = new List<Expression>();

        /// <summary>底层 SELECT 节点（供 INSERT INTO SELECT 模式 B 取用）。</summary>
        internal SelectNode Node
        {
            get { return _node; }
        }

        /// <summary>源表元数据（供 INSERT INTO SELECT 模式 B 绑定 lambda 参数）。</summary>
        internal TableInfo Table
        {
            get { return _table; }
        }

        /// <summary>源表别名。</summary>
        internal string Alias
        {
            get { return _alias; }
        }

        /// <summary>
        /// 本条语句的路由覆盖（D288）：由 <c>db.UseMaster()</c> / <c>db.UseSlaver()</c> 设置。
        /// <para>
        /// <b>挂在 Builder 上而不是 Context 上</b>：语句执行完随对象丢弃，
        /// 不存在"调了 UseMaster 却没执行、残留到后续语句"的问题。
        /// </para>
        /// </summary>
        internal RouteOverride RouteOverride { get; set; }

        internal QueryBuilder(WaahDBLContext context, string alias)
        {
            _context = context;

            // ★ B19：`db.From<T>("a.b")` 这条入口不经 TableSlot，必须单独判一次。
            //   两处收口：本构造（字符串别名入口）+ TableSlot 全参构造（表位入口）。
            IdentifierGuard.EnsureAlias(alias, "alias", "db.From");

            // V49：与多表链同判据 —— 无 [Table] 的类型是「投影类占位」，
            // 它没有物理表名（TableName 只是类型名的兜底），必须靠 WithSubQuery 绑定成派生表。
            _isProjection = Attribute.GetCustomAttribute(typeof(T), typeof(TableAttribute), false) == null;
            _table = _isProjection ? TableInfo.ForProjection(typeof(T)) : MetadataCache.Get(typeof(T));

            _alias = alias;
            _parameters = new ParameterCollector();
            _node = new SelectNode();
            _node.From = new FromNode(_table.Schema, _table.TableName, alias);
            _node.From.IsProjectionPlaceholder = _isProjection;

            BuildDefaultProjection();
        }

        /// <summary>
        /// 表位构造（V29）：物理表位（<c>db["j"]</c>）或 CTE 表位（<c>db.Slot(…)</c> / <c>ctes[…]</c>）。
        /// <para>
        /// 这是<b>唯一</b>的 From 入口（P3 起）：旧的两条 From 路径（物理表 / CTE 引用载体）
        /// 已合并 —— CTE 与物理表走同一条路。
        /// </para>
        /// </summary>
        internal QueryBuilder(WaahDBLContext context, TableSlot slot)
            : this(context, slot, TableSlotResolver.Resolve(context, slot, typeof(T), "From"))
        {
        }

        private QueryBuilder(WaahDBLContext context, TableSlot slot, TableInfo table)
        {
            _isTempSource = slot != null && slot.IsTemp;
            _context = context;
            _table = table;
            _alias = slot.Alias;
            _parameters = new ParameterCollector();
            _node = new SelectNode();

            if (slot.IsCte)
            {
                // 走 FromNode 的 (cteName, alias) 构造 —— 表位就是「名字 + 别名」两件套。
                _node.From = new FromNode(slot.CteName, slot.Alias);
            }
            else
            {
                // 物理表名覆盖（分表，V78）：db.Table("order_202601","o") 造的表位带 PhysicalName，
                // 渲染时表名用它、schema 沿用 [Table] 默认，列结构照旧。
                _node.From = FromNode.ForSlot(
                    slot, slot.ResolveSchema(table), slot.ResolvePhysicalName(table), slot.Alias);
            }

            // 定义区随表位带入（V29 §5.2）：按名幂等并入 WITH。
            CteSet.MergeInto(slot.Set, _node.With);

            BuildDefaultProjection();
        }

        /// <summary>
        /// 把锁类型应用到某个表引用（主计划 §4.15 / V50B §4）。
        /// NoLock 落表级（FromNode.LockType）；ForUpdate 族落语句级（SelectNode.ForUpdateTargets + LockType）。
        /// <para>
        /// ★ V51：<b>不再按能力位抛错</b> —— 不支持的方言一律**不渲染**
        /// （省略方向恒为「锁得更紧或不变」，见 V50B §4 二态表）。
        /// 保留的校验只有一条：同一语句内 ForUpdate 族的等待策略必须一致
        /// （PG/MySQL/Oracle 的语法只允许一个等待修饰，混用会静默吞掉其中一个）。
        /// </para>
        /// </summary>
        private void ApplyLock(FromNode target, LockType lockType)
        {
            if (lockType == LockType.None)
            {
                return;
            }

            if (lockType == LockType.NoLock)
            {
                target.LockType = LockType.NoLock;
                return;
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

            // ★ V52 A3：单表链**不解析列名**（Column 传 null）。
            //   Oracle 的 OF 是为了在多表 JOIN 里指认"锁哪一张"，唯一表时
            //   「裸 FOR UPDATE」与「FOR UPDATE OF 该表」完全等价 —— Oracle 官方原文：
            //   "If your query references a single table then there is no difference between
            //    FOR UPDATE and FOR UPDATE OF ..."。传 null 后方言自然退化成裸子句。
            //   需要列名的是**多表链**（MultiTableQueryBuilder），那里构建期解析，且解析不出就抛。
            // ★ V53 修 P0-b⑥（原 ④）：**同别名重复 Lock 只加一次**。
            //   此前这里是无条件 Add ⇒
            //     db.From<Order>("o").Lock("o", LockType.ForUpdate).Lock("o", LockType.ForUpdate)
            //   在 PG / MySQL 上渲染出 `FOR UPDATE OF "o", "o"`（P55 探针实测）。
            //   重复别名本身不报错，但同一张表被点名两次纯属噪音，而且与**多表链**的行为不一致 ——
            //   MultiTableQueryBuilder.Lock 从 V52 起就有这道幂等去重，
            //   单表链漏了 ⇒ 同一个 `Lock` API 在两条链上语义分叉。这里补成同一份判据。
            //   ★ Oracle 单表链的 Column 传 null（退化成裸 FOR UPDATE），但别名字段仍要参与判重。
            if (!ContainsLockTarget(target.Alias))
            {
                _node.ForUpdateTargets.Add(new LockTarget(target.Alias, null));
            }
        }

        /// <summary>
        /// 该别名是否已在语句级锁目标列表里（幂等去重）。
        /// <para>判据与多表链的 <c>MultiTableQueryBuilder.ContainsLockTarget</c> 同款 ——
        /// 两条链必须问同一个问题，否则「连调两次 Lock」在两条链上行为不同。</para>
        /// </summary>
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
        /// 追加锁提示（主计划 §4.15）。单表链上，别名即主表别名。
        /// </summary>
        public IFrom<T> Lock(string alias, LockType lockType)
        {
            if (lockType == LockType.None)
            {
                return this;
            }

            if (!string.IsNullOrEmpty(alias) && alias != _alias)
            {
                throw new ArgumentException(
                    "锁别名 " + alias + " 不在当前查询的别名空间里（单表别名 = " + (_alias ?? "<无>") + "）。",
                    "alias");
            }

            ApplyLock(_node.From, lockType);
            return this;
        }

        /// <summary>
        /// 追加锁提示（批量形态，主计划 §4.15）。
        /// </summary>
        public IFrom<T> Lock(params LockSpec[] locks)
        {
            if (locks == null)
            {
                return this;
            }

            for (int i = 0; i < locks.Length; i++)
            {
                Lock(locks[i].Alias, locks[i].LockType);
            }

            return this;
        }

        // ─────────────────────────── 阶段①：捕获 ───────────────────────────

        /// <summary>
        /// 默认投影 = 元数据里的全部列（顺序与 <see cref="TableInfo.Columns"/> 一致）。
        /// <para>
        /// **这个顺序即物化时的列索引顺序**（<c>EntityReader</c> 按序号而非列名取值），
        /// 两处必须始终同源，否则会出现"字段串位"这种不报错的静默错乱。
        /// </para>
        /// </summary>
        private void BuildDefaultProjection()
        {
            for (int i = 0; i < _table.Columns.Count; i++)
            {
                ColumnInfo column = _table.Columns[i];
                _node.Items.Add(new SelectItem(new ColumnNode(_alias, column.ColumnName), null));
            }
        }

        /// <summary>
        /// 子查询数据源（V49）：把本链的<b>投影类占位</b>绑定为子查询派生表。
        /// <para>
        /// 与多表链的 <c>WithSubQuery</c> 同族（那儿别名指表池里的某一项，
        /// 这里只有一个表位 ⇒ 别名必须等于 <c>From</c> 声明的别名）。
        /// 绑定后渲染为 <c>FROM (SELECT …) AS 别名</c>，派生表列名 = 投影类属性名。
        /// </para>
        /// <para>
        /// 这是<b>单表场景表达「按窗口函数值过滤（每组前 N 条）」的标准写法</b> ——
        /// 窗口函数在 WHERE 阶段尚不可见，只能先投影、再包一层派生表过滤。
        /// </para>
        /// </summary>
        /// <typeparam name="TSub">子查询结果类型（必须 == 本链的 <typeparamref name="T"/>）。</typeparam>
        /// <param name="alias">派生表别名（必须等于 <c>From</c> 声明的别名）。</param>
        /// <param name="subquery">子查询（<c>db.From&lt;…&gt;().Select(…)</c> 产出的投影对象）。</param>
        public IFrom<T> WithSubQuery<TSub>(string alias, Expression<Func<IProjection<TSub>>> subquery)
            where TSub : class
        {
            if (subquery == null)
            {
                throw new ArgumentNullException("subquery");
            }

            if (!_isProjection)
            {
                throw new NotSupportedException(
                    "WithSubQuery 只能用于「投影类占位」（类型上没有 [Table]）；" + typeof(T).Name
                    + " 是物理表 " + _table.FullName + "，直接用它的表名即可。",
                    "WithSubQuery", _context.Dialect.Name, null);
            }

            if (!string.Equals(alias, _alias, StringComparison.Ordinal))
            {
                throw new NotSupportedException(
                    "WithSubQuery 的别名 \"" + alias + "\" 与本链 From 声明的别名 \""
                    + (_alias ?? "(null)") + "\" 不一致 —— 单表链只有一个表位，别名必须相同。",
                    "WithSubQuery", _context.Dialect.Name, null);
            }

            if (typeof(TSub) != typeof(T))
            {
                throw new NotSupportedException(
                    "WithSubQuery 的结果类型 " + typeof(TSub).Name + " 与 From 占位类型 "
                    + typeof(T).Name + " 不一致（铁律：外层内层类型必须一致）。",
                    "WithSubQuery", _context.Dialect.Name, null);
            }

            // 求值 lambda → 已构建的 IProjection<TSub> → 取底层 SelectNode。
            IProjection<TSub> projection = subquery.Compile()();
            IProjectionNode projectionNode = projection as IProjectionNode;
            if (projectionNode == null)
            {
                throw new NotSupportedException(
                    "WithSubQuery 的子查询必须是 db.From<...>().Select(...) 产出的投影对象。",
                    "WithSubQuery", _context.Dialect.Name, null);
            }

            // 后置绑定：只填 SubQuery，保留 From 上已有的 LockType 等设置。
            _node.From.SubQuery = projectionNode.Node;
            return this;
        }

        /// <summary>
        /// 追加 WHERE 条件（多次调用按 AND 叠加）。
        /// </summary>
        /// <param name="predicate">条件表达式。</param>
        /// <returns>链自身。</returns>
        public IFrom<T> Where(Expression<Func<T, bool>> predicate)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = TranslatePredicate(predicate);

            _node.Where = _node.Where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _node.Where, condition);

            return this;
        }

        /// <summary>
        /// 追加 WHERE 条件（V22 R1 显式泛型形态：单表链上 TJ1 只能是 T，构建期校验）。
        /// </summary>
        /// <typeparam name="TJ1">参与谓词的表（单表链恒为 <typeparamref name="T"/>）。</typeparam>
        /// <param name="predicate">条件表达式。</param>
        /// <returns>链自身。</returns>
        public IFrom<T> Where<TJ1>(Expression<Func<TJ1, bool>> predicate)
        {
            EnsureExplicitTable<TJ1>("Where");

            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = TranslatePredicate(predicate);

            _node.Where = _node.Where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _node.Where, condition);

            return this;
        }

        /// <summary>
        /// 动态 WHERE（V38 / D65）：<paramref name="condition"/> 为 false 时整条谓词不追加。
        /// <para>
        /// 与 <see cref="HavingIf(bool, Expression{Func{T, bool}})"/> 同型 ——
        /// 目的是把动态条件拼进同一条 SQL，而不是写死不产生的空条件。
        /// </para>
        /// </summary>
        /// <param name="condition">是否追加该谓词。</param>
        /// <param name="predicate">条件表达式。</param>
        /// <returns>链自身。</returns>
        public IFrom<T> WhereIf(bool condition, Expression<Func<T, bool>> predicate)
        {
            return condition ? AddWhere(predicate) : this;
        }

        /// <summary>
        /// 动态 WHERE（V22 R1 显式泛型形态：单表链上 TJ1 只能是 T，构建期校验）。
        /// </summary>
        /// <typeparam name="TJ1">参与谓词的表（单表链恒为 <typeparamref name="T"/>）。</typeparam>
        /// <param name="condition">是否追加该谓词。</param>
        /// <param name="predicate">条件表达式。</param>
        /// <returns>链自身。</returns>
        public IFrom<T> WhereIf<TJ1>(bool condition, Expression<Func<TJ1, bool>> predicate)
        {
            EnsureExplicitTable<TJ1>("WhereIf");
            return condition ? AddWhere(predicate) : this;
        }

        /// <summary>
        /// <c>WhereIf</c> 的公共实现：译谓词并 AND 叠加到 <c>_node.Where</c>。
        /// </summary>
        /// <param name="predicate">条件表达式。</param>
        /// <returns>链自身。</returns>
        private IFrom<T> AddWhere(LambdaExpression predicate)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = TranslatePredicate(predicate);

            _node.Where = _node.Where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _node.Where, condition);

            return this;
        }

        /// <summary>
        /// 分组（V19 §3.3 / V37）：进入分组阶段，返回 <see cref="IGroupResult{T}"/>（换接口视图，同一对象）。
        /// <para>
        /// 分组键按<b>数组</b>给出（<c>x =&gt; new object[]{ x.A, x.B }</c>），与排序族同一种插槽形态；
        /// 单列也必须写数组。显式泛型形态见下方 <c>GroupBy&lt;TJ1&gt;</c>（V22 R1：n=1 也要有显式形态）。
        /// </para>
        /// </summary>
        /// <param name="groupByColumns">分组键数组。</param>
        /// <returns>分组阶段的窄接口视图（同一对象）。</returns>
        public IGroupResult<T> GroupBy(Expression<Func<T, object[]>> groupByColumns)
        {
            if (groupByColumns == null)
            {
                throw new ArgumentNullException("groupByColumns");
            }

            AddGroupBy(groupByColumns);
            return this;
        }

        /// <summary>
        /// 分组（V19 §3.3 / V37 显式泛型形态：单表链上 TJ1 只能是 T，构建期校验）。
        /// </summary>
        /// <typeparam name="TJ1">参与分组的表（单表链恒为 <typeparamref name="T"/>）。</typeparam>
        /// <param name="groupByColumns">分组键数组。</param>
        /// <returns>分组阶段的窄接口视图（同一对象）。</returns>
        public IGroupResult<T> GroupBy<TJ1>(Expression<Func<TJ1, object[]>> groupByColumns)
        {
            EnsureExplicitTable<TJ1>("GroupBy");

            if (groupByColumns == null)
            {
                throw new ArgumentNullException("groupByColumns");
            }

            AddGroupBy(groupByColumns);
            return this;
        }

        /// <summary>分组键的落地：翻译成键节点 + 登记原始元素（V37 门禁用）。</summary>
        private void AddGroupBy(LambdaExpression groupByColumns)
        {
            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                _table, _alias, _parameters, _context.Dialect);
            translator.Context = ExprContext.Select;
            IList<SqlNodeBase> keys = translator.TranslateGroupByKey(groupByColumns.Body);
            for (int i = 0; i < keys.Count; i++)
            {
                _node.GroupBy.Add(keys[i]);
            }

            // V37 门禁：登记分组键元素，供 Select 时校验「投影裸列 ∈ GROUP BY」。
            IList<Expression> elements = KeyMemberCollector.ExtractKeyElements(groupByColumns);
            for (int i = 0; i < elements.Count; i++)
            {
                _groupKeyElements.Add(elements[i]);
            }
        }

        /// <summary>
        /// 追加 HAVING 条件（V19 §3.4，多次调用按 AND 叠加）。
        /// </summary>
        public IGroupResult<T> Having(Expression<Func<T, bool>> predicate)
        {
            return AddHaving(predicate);
        }

        /// <summary>
        /// 追加 HAVING 条件（V22 R1 显式泛型形态：单表链上 TJ1 只能是 T，构建期校验）。
        /// </summary>
        public IGroupResult<T> Having<TJ1>(Expression<Func<TJ1, bool>> predicate)
        {
            EnsureExplicitTable<TJ1>("Having");
            return AddHaving(predicate);
        }

        /// <summary>
        /// 动态 HAVING（V19 §3.4）：condition 为 false 时整条谓词不追加。
        /// </summary>
        public IGroupResult<T> HavingIf(bool condition, Expression<Func<T, bool>> predicate)
        {
            return condition ? AddHaving(predicate) : this;
        }

        /// <summary>
        /// 动态 HAVING（V22 R1 显式泛型形态：单表链上 TJ1 只能是 T，构建期校验）。
        /// </summary>
        public IGroupResult<T> HavingIf<TJ1>(bool condition, Expression<Func<TJ1, bool>> predicate)
        {
            EnsureExplicitTable<TJ1>("HavingIf");
            return condition ? AddHaving(predicate) : this;
        }

        private IGroupResult<T> AddHaving(LambdaExpression predicate)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = TranslatePredicate(predicate, ExprContext.Having);

            // ★ D226：HAVING 与投影列表受同一条 SQL 规则约束 —— 除分组键与聚合值外没有可用的列。
            //   缺这道守卫时，链上会静默生成 `GROUP BY persontype HAVING firstname = @p0`：
            //   四家报错（8120 / 42803 / ORA-00979 / 1054），SQLite 却**成功返回任意一行的值**。
            //   与投影位严格同序（先翻译、再校验），保证两条子句的报错优先级一致。
            GroupKeyProjectionGuard.RequireHaving(_groupKeyElements, predicate, _context.Dialect.Name);

            _node.Having = _node.Having == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _node.Having, condition);

            return this;
        }

        // ★ V46：表链（Select 之前）的 OrderBy 已**硬删** ——「没有 Select，哪来的 ORDER BY」。
        //   排序统一到投影链（IProjection.OrderBy / OrderBy<表>）。随之退役的还有：
        //   _orderKeyElements 字段 + AddOrderBy + SelectCore 里的排序键投影门禁（原 OrderKeyProjectionGuard.Require）
        //   （那道判据过宽：它援引的四条数据库错误全是 DISTINCT 专属，见 V46 提案 §判据复核）。

        /// <summary>
        /// V22 R1：单表链上"显式泛型指派参与表"形态的构建期校验（V-A 的单表版）。
        /// 单表链的表集合只有一个元素 T，所以 TJ1 必须 === T；不等则构建期抛，不静默降级。
        /// </summary>
        /// <typeparam name="TJ">调用处写下的泛型实参。</typeparam>
        /// <param name="operation">算子名，仅用于报错定位。</param>
        private void EnsureExplicitTable<TJ>(string operation)
        {
            if (typeof(TJ) != typeof(T))
            {
                throw new NotSupportedException(
                    operation + " 的泛型实参写的是 " + typeof(TJ).Name
                    + "，但本链声明的表是 " + typeof(T).Name + "。"
                    + "单表链的表集合只有一个元素 —— 只能指派 From<" + typeof(T).Name + ">() 声明的这张表。",
                    operation,
                    _context.Dialect.Name,
                    null);
            }
        }

        // ★ V46：Skip / Take / Page / Distinct 已**硬删**（与 OrderBy 同理）——
        //   它们是「结果集级操作」，统一到投影链：`IProjection<TResult>`。
        //   即使留着，同一件事也会有两个写法（`.Take(5).Select(…)` 与 `.Select(…).Take(5)`），
        //   且前者会被 SelectCore 拷到投影节点、随后被后者覆盖 ⇒ 语义重叠、静默取后者。
        //   分页糖 Page(k, n) 的换算（PageRange.ComputeSkip）随实现一起搬到 ProjectionBuilder。

        /// <summary>
        /// 投影（把 SELECT 列表替换为 lambda 给出的列/表达式，主计划 §4.5/Q5）。
        /// </summary>
        /// <typeparam name="TResult">投影结果类型。</typeparam>
        /// <param name="selector">投影选择器。</param>
        /// <returns>投影链。</returns>
        public IProjection<TResult> Select<TResult>(Expression<Func<T, TResult>> selector)
        {
            return SelectCore<TResult>(selector);
        }

        /// <summary>
        /// 投影（V22 R1 显式泛型形态：单表链上 TJ1 只能是 T，构建期校验）。
        /// </summary>
        /// <typeparam name="TJ1">参与投影的表（单表链恒为 <typeparamref name="T"/>）。</typeparam>
        /// <typeparam name="TResult">投影结果类型。</typeparam>
        /// <param name="selector">投影选择器。</param>
        /// <returns>投影链。</returns>
        public IProjection<TResult> Select<TJ1, TResult>(Expression<Func<TJ1, TResult>> selector)
        {
            EnsureExplicitTable<TJ1>("Select");
            return SelectCore<TResult>(selector);
        }

        private IProjection<TResult> SelectCore<TResult>(LambdaExpression selector)
        {
            if (selector == null)
            {
                throw new ArgumentNullException("selector");
            }

            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                _table, _alias, _parameters, _context.Dialect);

            translator.Context = ExprContext.Select;

            // P40：挂上外层上下文（FROM 节点 + 投影 lambda 首参名），供相关子查询回填别名。
            // 同形接线在 Translate / TranslateOrderByItems 都有，唯独投影这条漏了 ——
            // 于是「外层 From<T>() 无别名 + 投影里放相关子查询」会产出引用未声明别名的非法 SQL。
            translator.AttachOuterContext(
                _node.From,
                selector.Parameters.Count > 0 ? selector.Parameters[0].Name : null);

            IList<ProjectionBinding> projectionBindings;
            IList<SelectItem> projection = translator.TranslateProjection(selector.Body, true, out projectionBindings);

            // ★ V46：原 V36 的「排序键 ∈ 投影列表」门禁（原 OrderKeyProjectionGuard.Require，类已改名 KeyMemberCollector）已退役 ——
            //   表链 OrderBy 不存在了，投影链的排序要么按结果列（天然在投影里）、要么按源表列
            //   （普通 SELECT 允许引用 FROM 列）。该判据过宽：它援引的四条数据库错误全是 DISTINCT 专属。

            // V37 门禁：分组后投影里裸露的列必须落在 GROUP BY 里（聚合调用内部除外）。
            // PG / SQL Server / Oracle 强校验；MySQL 在 ONLY_FULL_GROUP_BY（默认开）下报 1055。
            GroupKeyProjectionGuard.Require(_groupKeyElements, selector, _context.Dialect.Name);

            // 构建投影后的 SelectNode：FROM/WHERE 延续，投影列表替换。
            // ★ V46：IsDistinct / Skip / Take / OrderBy **不再需要搬运** —— 本链（Select 之前）
            //   已无这四个入口，`_node` 上它们恒为空。新增的投影节点自己承载这些子句
            //   （`ProjectionBuilder` 直接写投影节点）。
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

            // ⚠️ CTE 定义延续（V22 补漏）：投影节点是**另一个** SelectNode，子句必须逐项搬运。
            // 此前这里漏了 With —— 于是「定义区随表位带入后立刻 Select」会把 CTE 定义丢掉，
            // 生成"引用一张并不存在的表"的 SQL（构建期不报、执行期才炸）。
            // 延续点共 3 处（本方法 / MultiTableQueryBuilder.Select / SubQueryJoinBuilder.Select），
            // 改一处必须同步其余 —— 复制体正是漏堵的温床。
            for (int i = 0; i < _node.With.Count; i++)
            {
                projectionNode.With.Add(_node.With[i]);
            }

            // ★ V52 A1（P0-b① 投影丢锁）：锁也必须延续 —— 此前清单里没有它，
            //   于是「.Lock(…) 之后再 .Select(…)」在 PG/MySQL/Oracle 上**一条锁都不输出**：
            //   不报错、不警告、Count 照旧。静默丢锁比"抛错"危险得多。
            //   ⚠️ LockType 与目标列表必须**同时**搬 —— 只搬一个会让等待策略落在另一个节点上。
            projectionNode.LockType = _node.LockType;

            for (int i = 0; i < _node.ForUpdateTargets.Count; i++)
            {
                projectionNode.ForUpdateTargets.Add(_node.ForUpdateTargets[i]);
            }

            // ★ V52 批次 B（构建期拦截）：FOR UPDATE 与 GROUP BY / HAVING / 聚合在 PG / Oracle 上互斥
            //   （官方明文：PG "cannot be used with aggregation"；Oracle ORA-02014）⇒ 构建期否决，
            //   而不是产出一条目标库才拒绝的 SQL。判据一律从 projectionNode 读 ——
            //   与另两条构建路径共用同一守卫类，写成某个 builder 的私有方法必然漏出口。
            LockAggregationGuard.EnsureNoLockOnGroupedProjection(projectionNode, _context.Dialect, selector);

            // 收集 TResult 的可写属性（用于物化时的按序映射）。
            // 标量投影（TResult 是 string/int/…）时属性为空，物化走"单列直接取值"。
            IList<System.Reflection.PropertyInfo> resultProperties = CollectWritableProperties(typeof(TResult));

            // ★ P27：采集「用户声明侧」的逐位类型（可空性以用户写的为准）。
            //   匿名类型的构造参数不保留可空标注，只靠它会丢掉 Select<T, decimal?> 的 decimal?。
            Type[] declaredTypes = CollectDeclaredTypes<TResult>(selector);

            // V46：把源表绑定（单表链 = 一条；参数名空串 ⇒ 任意参数名都落到该表）+ 查询级参数
            // 收集器交给投影链 —— 供 IProjection.OrderBy<表>(…) 按源表列排序。
            IList<SourceBinding> sources = new List<SourceBinding>(1);
            sources.Add(new SourceBinding(string.Empty, _table, _alias));

            return new ProjectionBuilder<TResult>(
                _context, projectionNode, resultProperties, declaredTypes, projectionBindings,
                sources, _parameters)
            {
                IsTempSource = _isTempSource,
                RouteOverride = RouteOverride,
            };
        }

        /// <summary>
        /// 采集投影结果类型里<b>逐位</b>的「用户声明类型」（P27）。
        /// <para>
        /// <b>匿名类型</b>（<c>new { A = o.X, B = (decimal?)o.Y }</c>）：按构造参数序取 <c>ParameterType</c>
        /// —— 与 <c>_ctorParams</c> 同序，但那里的类型是<b>表达式推断</b>出来的，
        /// 对 <c>new { Amount = o.Amount }</c> 这种「属性类型即表达式类型」的情况，
        /// 用户若有显式可空意图会写成 <c>(decimal?)o.Amount</c>，此时推断类型就是 <c>decimal?</c>，能拿到。
        /// </para>
        /// <para>
        /// <b>单值标量投影</b>（<c>Select&lt;T, decimal&gt;(o =&gt; o.Amount)</c>）：整个 lambda 的返回类型
        /// 就是用户声明的 <typeparamref name="TResult"/> —— 它就是「用户写的那个类型」，直接用。
        /// </para>
        /// <para>
        /// 都取不到时返回 <c>null</c>，物化层退回构造函数形参类型（与 P25 行为一致）。
        /// </para>
        /// </summary>
        private static Type[] CollectDeclaredTypes<TResult>(LambdaExpression selector)
        {
            Type resultType = typeof(TResult);

            // ① 单值标量：整个 TResult 就是用户声明的类型。
            if (resultType.IsPrimitive || resultType.IsEnum || resultType.IsValueType
                || resultType == typeof(string) || resultType == typeof(byte[]))
            {
                return new Type[] { resultType };
            }

            // ② 匿名类型 / 只读投影：按「参数个数 = 列数」找到构造，逐位取形参类型。
            //    （匿名类型的构造参数类型即属性类型，也就是用户声明侧的类型。）
            System.Reflection.ConstructorInfo[] ctors = resultType.GetConstructors(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            for (int i = 0; i < ctors.Length; i++)
            {
                System.Reflection.ParameterInfo[] parameters = ctors[i].GetParameters();
                if (parameters.Length == (selector == null ? -1 : CountOutermostItems(selector)))
                {
                    Type[] types = new Type[parameters.Length];
                    for (int j = 0; j < parameters.Length; j++)
                    {
                        types[j] = parameters[j].ParameterType;
                    }

                    return types;
                }
            }

            // ③ 具名类型 + 对象初始化器（MemberInit）：按绑定项顺序取成员类型。
            //    ★ 这一段是「集合运算列结构校验」的前提：此前返回值恒 null，
            //      于是 DTO 投影的列类型无从比较 —— 两边同列数、列名相同但类型不同的查询
            //      会当作「一致」放行，靠数据库隐式转换，可能静默截断。
            //    顺序必须按 Bindings（= SELECT 列序），不能按属性声明序。
            MemberInitExpression memberInitBody = selector == null ? null : selector.Body as MemberInitExpression;
            if (memberInitBody != null)
            {
                Type[] types = new Type[memberInitBody.Bindings.Count];
                for (int i = 0; i < memberInitBody.Bindings.Count; i++)
                {
                    MemberAssignment assignment = memberInitBody.Bindings[i] as MemberAssignment;
                    System.Reflection.PropertyInfo property =
                        assignment == null ? null : assignment.Member as System.Reflection.PropertyInfo;
                    types[i] = property == null ? null : property.PropertyType;
                }

                return types;
            }

            return null;
        }

        /// <summary>
        /// 估算投影的列数：<c>new { … }</c> 取成员数；否则（单值表达式）算 1。
        /// <para>仅用于给 <see cref="CollectDeclaredTypes{TResult}"/> 挑构造函数，不在翻译链路上。</para>
        /// </summary>
        private static int CountOutermostItems(LambdaExpression selector)
        {
            if (selector == null)
            {
                return -1;
            }

            Expression body = selector.Body;
            NewExpression newExpr = body as NewExpression;
            if (newExpr != null)
            {
                return newExpr.Arguments.Count;
            }

            MemberInitExpression memberInit = body as MemberInitExpression;
            if (memberInit != null)
            {
                return memberInit.Bindings.Count;
            }

            return 1;
        }

        /// <summary>
        /// LEFT JOIN 子查询（主计划 §4.3.4）：把已构建好的投影子查询作为 JOIN 右表派生表。
        /// <para>
        /// 左表实体 <typeparamref name="T"/>，右表子查询投影类型 <typeparamref name="TSub"/>
        /// （属性名即子查询列别名）。返回 <see cref="IFromWithSubQuery{T,TSub}"/>，
        /// 后续 <c>Where((t, sub) =&gt; …)</c> / <c>Select((t, sub) =&gt; …)</c>。
        /// </para>
        /// <para>
        /// ⚠️ 本方法是「非相关」子查询 JOIN（子查询不引用外层列）——
        /// 需要「每行取 top1」这类依赖外层的场景请用 §4.11 的 <c>Apply</c>。
        /// </para>
        /// </summary>
        /// <typeparam name="TSub">子查询投影类型。</typeparam>
        /// <param name="subquery">已构建的投影子查询（如 <c>db.From&lt;Refund&gt;().Where(…).Select(…)</c>）。</param>
        /// <param name="alias">子查询派生表别名（必填，SQL 派生表必须有别名）。</param>
        /// <param name="on">JOIN 条件。</param>
        /// <returns>单表 + 子查询 JOIN 链。</returns>
        public IFromWithSubQuery<T, TSub> LeftJoinSub<TSub>(
            IProjection<TSub> subquery,
            string alias,
            Expression<Func<T, TSub, bool>> on)
            where TSub : class
        {
            if (subquery == null)
            {
                throw new ArgumentNullException("subquery");
            }

            if (string.IsNullOrEmpty(alias))
            {
                throw new ArgumentNullException("alias");
            }

            if (on == null)
            {
                throw new ArgumentNullException("on");
            }

            IProjectionNode projectionNode = subquery as IProjectionNode;
            if (projectionNode == null)
            {
                throw new NotSupportedException(
                    "LeftJoinSub 的子查询必须是本库构建的投影查询（IProjection<T>），"
                    + "不能是外部实现。",
                    "子查询 JOIN",
                    _context.Dialect.Name,
                    null);
            }

            // ── 前置算子守卫（P4+）──────────────────────────────────────────────
            // SubQueryJoinBuilder 的构造是 _node = new SelectNode()：**全新节点**，
            // 它不收左链的 _node ⇒ 左链上已落地的算子会被**静默丢弃**。
            // 铁律「构建期否决、不静默降级」：这里不让它静默丢，直接抛。
            string applied = DescribeAppliedOperators();
            if (applied != null)
            {
                throw new NotSupportedException(
                    "LeftJoinSub 必须在 From 之后**立刻**调用，不能接在 " + applied + " 之后 ——"
                    + "左连接子查询会另起一个 SELECT 节点，左链上已经落地的算子会被丢掉"
                    + "（产出 SQL 里看不到它们）。"
                    + "要先过滤/排序再连第二张表，请改走多表表池："
                    + "db.From<T1, T2>(表位1, 表位2).InnerJoin<TJ1, TJ2>((a, b) => …)。",
                    "子查询 JOIN",
                    _context.Dialect.Name,
                    null);
            }

            // 回填左表别名：单表无别名时，用 lambda 第一个参数名作为左表别名，
            // 使「lambda 参数名 = SQL 别名」成立（主计划 §4.0），列引用带上前缀。
            string leftAlias = _alias;
            if (string.IsNullOrEmpty(leftAlias))
            {
                leftAlias = on.Parameters[0].Name;
                _node.From.Alias = leftAlias;
            }

            return new SubQueryJoinBuilder<T, TSub>(
                _context, leftAlias, projectionNode.Node, alias, on)
            {
                // ★ B46 / D324：覆盖与临时表来源必须随交接复制。
                //   本类此前根本没有这两个字段 ⇒ `UseMaster().From<T>().LeftJoinSub(...)` 静默落副本。
                RouteOverride = RouteOverride,
                IsTempSource = _isTempSource
            };
        }

        /// <summary>
        /// 探测左链上「已经落地的算子」，返回人读的名字列表（无则 null）。
        /// <para>
        /// 只服务于 <see cref="LeftJoinSub{TSub}"/> 的前置算子守卫 ——
        /// 左链的 <c>_node</c> 不会被 <c>SubQueryJoinBuilder</c> 接收，所以只要这里非空，
        /// 就一定有算子会被静默丢弃。
        /// </para>
        /// <para>
        /// 穷举而非抽查：<c>IFrom&lt;T&gt;</c> 上所有会改变 <c>SelectNode</c> 的成员
        /// （Lock / Where / GroupBy 系 / Having 系）都列在这里，
        /// 外加 GROUP BY / HAVING / 表位带入的 WITH —— 漏一个就留一个静默洞。
        /// </para>
        /// <para>
        /// ★ V46 起 <c>OrderBy</c> / <c>Skip</c> / <c>Take</c> / <c>Distinct</c> 已不在 <c>IFrom&lt;T&gt;</c>
        /// （统一到投影链），故这四条判据<b>在本链恒为假</b>。仍然保留：本方法的契约是
        /// 「穷举清单」而非「当前清单」—— 多一条恒假判据零成本，漏一条真判据就是一个静默丢子句。
        /// </para>
        /// </summary>
        private string DescribeAppliedOperators()
        {
            List<string> names = new List<string>();

            if (_node.Where != null)
            {
                names.Add("Where");
            }

            if (_node.GroupBy.Count > 0)
            {
                names.Add("GroupBy");
            }

            if (_node.Having != null)
            {
                names.Add("Having");
            }

            if (_node.OrderBy.Count > 0)
            {
                names.Add("OrderBy");
            }

            if (_node.Skip.HasValue)
            {
                names.Add("Skip");
            }

            if (_node.Take.HasValue)
            {
                names.Add("Take");
            }

            if (_node.IsDistinct)
            {
                names.Add("Distinct");
            }

            if (_node.From != null && _node.From.LockType != LockType.None)
            {
                names.Add("Lock");
            }

            if (_node.ForUpdateTargets.Count > 0)
            {
                names.Add("ForUpdate");
            }

            // 表位带入的定义区：LeftJoinSub 另起节点会把 WITH 整段丢下 → 渲染成悬空引用。
            if (_node.With.Count > 0)
            {
                names.Add("CteSet（表位带入的定义区）");
            }

            return names.Count == 0 ? null : string.Join(" / ", names);
        }

        // （原「INNER JOIN CTE 引用载体」重载已在 P3 退役 ——
        //   接入 CTE 表位请用多表形态：db.From<T1, T2>(db["c"], ctes["名", "t"])
        //                                      .InnerJoin<TJ1, TJ2>((c, t) => …)。）

        /// <summary>
        /// 收集类型上 public 可写（有 setter）的实例属性，按声明顺序（MetadataToken）。
        /// 投影物化时按此顺序逐列 set。
        /// </summary>
        private static IList<System.Reflection.PropertyInfo> CollectWritableProperties(Type type)
        {
            // 值类型 / 标量类型（string、int、decimal、DateTime 等）不是投影容器，返回空。
            // ⚠️ 可空值类型（decimal? / int?）同属标量出口 —— 它没有可写属性，
            //    GetProperties 会返回空表，自然落到空分支，无需特判。
            if (type.IsPrimitive || type.IsEnum || type.IsValueType
                || type == typeof(string) || type == typeof(byte[]))
            {
                return null;
            }

            System.Reflection.PropertyInfo[] all = type.GetProperties(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            // 按声明顺序（MetadataToken）排序，保证与投影顺序一致。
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

        // ─────────────────────────── 阶段④：渲染/执行 ───────────────────────────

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

        /// <summary>
        /// 执行并物化。
        /// </summary>
        /// <returns>实体列表。</returns>
        public List<T> ToList()
        {
            RenderedSql rendered = Render();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            using (DbDataReader reader = command.ExecuteReader())
            {
                return EntityReader.ReadList<T>(reader, _table);
            }
        }

        /// <summary>
        /// 流式读取（D236）—— 语义见 <see cref="ITerminal{T}.Stream"/>。
        /// <para>
        /// 与 <see cref="ToList"/> 共用同一份逐行物化（<see cref="EntityReader.ReadCurrent{T}"/>），
        /// 只差「攒成列表」那一步；不存在第二条映射规则。
        /// </para>
        /// </summary>
        public IEnumerable<T> Stream()
        {
            // ★ 渲染放在这里而不是迭代器里：构建期守卫要在调用点抛（见接口注释第 ③ 条）。
            RenderedSql rendered = Render();

            TableInfo table = _table;

            return QueryStream.Read<T>(
                _context,
                rendered,
                SqlStatementKind.Select,
                delegate(DbDataReader reader) { return EntityReader.ReadCurrent<T>(reader, table); },
                // ★ B32 / D315：流式出口也必须带上路由覆盖 —— 否则
                //   `db.UseMaster().From<T>().Stream()` 会静默落到副本（读到旧数据）。
                RouteOverride);
        }

        /// <summary>
        /// 异步流式读取（D237）—— 语义见 <see cref="ITerminal{T}.StreamAsync"/>。
        /// 与 <see cref="Stream"/> 共用同一份逐行物化，只差 <c>Read</c> / <c>ReadAsync</c>。
        /// </summary>
        public IAsyncEnumerable<T> StreamAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            RenderedSql rendered = Render();

            TableInfo table = _table;

            return new AsyncQueryStream<T>(
                _context,
                rendered,
                SqlStatementKind.Select,
                delegate(DbDataReader reader) { return EntityReader.ReadCurrent<T>(reader, table); },
                cancellationToken,
                // ★ B32 / D315：异步流式同样要带（同步修了异步没修是历史高频缺陷形态）。
                RouteOverride);
        }

        /// <summary>
        /// <b>只读 N 行</b> —— <c>First</c> / <c>Single</c> 族的执行核心。
        /// <para>
        /// <b>修的是什么</b>：这些终态此前一律 <c>ToList()</c> —— 只为拿第一行却把整表拉进内存，
        /// <c>Single</c> 为了判「是否多于一行」也只需要 <b>2</b> 行。现在两侧同时收窄：
        /// SQL 走 <c>CloneWithTake</c>（SQL Server 出 <c>TOP (n)</c>，其余出
        /// <c>LIMIT n</c> / <c>FETCH FIRST n ROWS ONLY</c>），读器按同一上限停读。
        /// </para>
        /// <para>
        /// ★ <b>不能复用 <c>ToList()</c> 再取 <c>[0]</c></b>：那样 SQL 里没有 <c>Take</c>，
        /// 数据库仍会把全部匹配行算完/传回，驱动缓存也照建。
        /// </para>
        /// </summary>
        /// <param name="take">最大行数（1 = First 族；2 = Single 族）。</param>
        private List<T> ReadRows(int take)
        {
            RenderedSql rendered = Render(_node.CloneWithTake(take));

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            using (DbDataReader reader = command.ExecuteReader())
            {
                return EntityReader.ReadRows<T>(reader, _table, take);
            }
        }

        /// <summary>异步版 <see cref="ReadRows"/>。</summary>
        private async Task<List<T>> ReadRowsAsync(int take, CancellationToken cancellationToken)
        {
            RenderedSql rendered = Render(_node.CloneWithTake(take));

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                return await EntityReader.ReadRowsAsync<T>(reader, _table, take, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 只渲染 <c>First</c> / <c>Single</c> 族会执行的 SQL，<b>不执行</b> —— 测试与诊断出口。
        /// <para>
        /// 这几个终态只回单值/单实体，没有 <c>ToRendered()</c>；没有这条出口就断言不到
        /// 「到底限了 1 行还是 2 行」，也看不出 SQL Server 是不是走了 <c>TOP (n)</c>。
        /// 与 <c>Any()</c> 的 <c>RenderAnySql</c> 同一 定位。
        /// </para>
        /// </summary>
        /// <param name="take">1 = First 族；2 = Single 族。</param>
        internal RenderedSql RenderFirstSql(int take)
        {
            return Render(_node.CloneWithTake(take));
        }

        /// <summary>
        /// 取第一行，无结果抛。
        /// </summary>
        /// <returns>第一个实体。</returns>
        public T First()
        {
            T value = FirstOrDefault();
            if (value == null)
            {
                throw new InvalidOperationException("查询没有返回任何行，First() 无法给出结果。若允许无结果，请改用 FirstOrDefault()。");
            }

            return value;
        }

        /// <summary>
        /// 取第一行，无结果返回 null。
        /// </summary>
        /// <returns>第一个实体或 null。</returns>
        public T FirstOrDefault()
        {
            // 只读 1 行（SQL 侧 Take(1)：SS 出 TOP (1)，其余 LIMIT 1 / FETCH FIRST 1）。
            List<T> list = ReadRows(1);
            return list.Count == 0 ? null : list[0];
        }

        /// <summary>
        /// 取唯一一行，非 0/1 行时抛。
        /// </summary>
        /// <returns>唯一实体。</returns>
        public T Single()
        {
            // 只读 2 行：足够判「0 / 1 / 多于 1」，不需要整表。
            List<T> list = ReadRows(2);
            if (list.Count == 0)
            {
                throw new InvalidOperationException("查询没有返回任何行，Single() 无法给出结果。");
            }

            if (list.Count > 1)
            {
                throw new InvalidOperationException("查询返回了多行，Single() 要求唯一结果。若允许多行请改用 First() 或 ToList()。");
            }

            return list[0];
        }

        /// <summary>
        /// 取唯一一行。0 行返回 null，多行抛。
        /// </summary>
        /// <returns>唯一实体或 null。</returns>
        public T SingleOrDefault()
        {
            List<T> list = ReadRows(2);
            if (list.Count == 0)
            {
                return null;
            }

            if (list.Count > 1)
            {
                throw new InvalidOperationException("查询返回了多行，SingleOrDefault() 要求唯一结果。若允许多行请改用 FirstOrDefault() 或 ToList()。");
            }

            return list[0];
        }

        /// <summary>
        /// 统计行数。
        /// <para>
        /// 走独立的 <see cref="CountStarNode"/> 节点而不是拉回数据再计数——
        /// 后者在大表上是灾难。返回 <c>long</c>：COUNT 在不同库上的上限不同，
        /// 统一向上取值到 long 避免在 SQL Server/PG 上溢出。
        /// </para>
        /// </summary>
        /// <returns>行数。</returns>
        public long Count()
        {
            RenderedSql rendered = RenderCountSql();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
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
        /// 构造 <c>COUNT(*)</c> 的语句节点。
        /// <para>
        /// <b>分组 / HAVING 时包一层派生表</b>（V89 B0）：<c>GroupBy(a).Count()</c> 的语义是
        /// <b>组的个数</b>，而「只复制 From/Where」的旧写法会把分组整个丢掉、返回<b>行数</b> ——
        /// 数字看着合理、含义完全错，是最难被发现的那类 bug。包成
        /// <c>SELECT COUNT(*) FROM (&lt;原查询&gt;) AS __cnt</c> 之后，派生表的行数就是组数；
        /// HAVING 同理（过滤后的组数）。
        /// </para>
        /// <para>
        /// <b>为什么 WITH 必须单独提升</b>：CTE 定义不能写在派生表里
        /// （<c>FROM (WITH … SELECT …)</c> 五家全非法），所以 <see cref="SelectNode.CloneForDerivedAggregate"/>
        /// 会把内层的 <c>With</c> 清空，由这里搬到最外层语句。
        /// </para>
        /// </summary>
        private SelectNode BuildCountStar()
        {
            // 实现在 ScalarQueryNodes —— 三条链（本类 / ProjectionBuilder / MultiTableQueryBuilder）
            // 共用同一份「分组要包派生表」的判据，避免再出现「某条链忘了 Distinct」这类分叉。
            return ScalarQueryNodes.BuildCount(_node);
        }

        /// <summary>
        /// 只渲染 <c>Count()</c> 会执行的 SQL，<b>不执行</b> —— 测试与诊断出口。
        /// <para>
        /// ★ 执行与这里的断言<b>共用同一个出口</b>：<c>Count()</c> 直接调本方法，
        /// 不再自己 <c>Render(BuildCountStar())</c> 一遍 —— 否则「金样断言诊断出口、
        /// 实跑走另一条路径」的老坑（D146 / M82）会原样复发。
        /// </para>
        /// </summary>
        internal RenderedSql RenderCountSql()
        {
            return Render(BuildCountStar());
        }

        /// <summary>
        /// <b>分组 / HAVING 查询上的单值聚合一律构建期否决</b>（V89 B0）。
        /// <para>
        /// 分组之后「每组各有一个值」，本来就<b>不是</b>一个标量 —— 硬按标量 API 走，
        /// 只有两种结局：丢掉分组返回全局值（数字错），或返回任意一组的首行（更错）。
        /// 所以这里不猜，直接否决并给出两条出路。
        /// </para>
        /// <para>
        /// <b>唯一的例外是 <c>Count()</c></b>：它的语义「有多少组」可以精确表达，
        /// 由 <see cref="BuildCountStar"/> 包派生表实现，故不走本守卫。
        /// </para>
        /// </summary>
        /// <param name="operation">被调用的聚合名（进报文）。</param>
        private void EnsureNoGroupingScalarAggregate(string operation)
        {
            if (_node.GroupBy.Count == 0 && _node.Having == null)
            {
                return;
            }

            throw new NotSupportedException(
                operation + " 不能用在本查询上：查询已带 GroupBy / Having，"
                + "而它是「整条语句收敛成一个值」的标量聚合 —— 分组后每组各有一个值，"
                + "语义上并不是单个标量。此前这里只复制 From/Where，会把分组整个丢掉、"
                + "静默返回全局值（数字看着合理、含义完全错）。"
                + "两条出路：① 想看每组的聚合值，用 Select(...).ToList()；"
                + "② 只想数「有多少组」，用 Count()（它会包派生表，语义正确）。",
                operation,
                _context.Dialect.Name,
                null);
        }

        /// <summary>
        /// 统计非 NULL 值个数（<c>COUNT(col)</c>，NULL 行不计数）。
        /// </summary>
        /// <param name="column">列选择器。</param>
        /// <returns>行数。</returns>
        public long Count(Expression<Func<T, object>> column)
        {
            return CountAggregate(column, false);
        }

        /// <summary>
        /// 统计 DISTINCT 值个数（<c>COUNT(DISTINCT col)</c>，NULL 不计数）。
        /// </summary>
        /// <param name="column">列选择器。</param>
        /// <returns>去重后行数。</returns>
        public long CountDistinct(Expression<Func<T, object>> column)
        {
            return CountAggregate(column, true);
        }

        private long CountAggregate(Expression<Func<T, object>> column, bool distinct)
        {
            EnsureNoGroupingScalarAggregate(distinct ? "CountDistinct" : "Count(column)");

            if (column == null)
            {
                throw new ArgumentNullException("column");
            }

            SqlNodeBase argument = Translate(column);
            AggregateNode aggregate = new AggregateNode(AggregateKind.Count, argument, distinct);

            SelectNode countNode = ScalarQueryNodes.BuildScalar(_node, aggregate, null);

            RenderedSql rendered = Render(countNode);

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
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
        /// 求和（<c>SUM(col)</c>，NULL 行跳过，全 NULL 返回 NULL）。
        /// <para>
        /// <b>返回类型是 <c>decimal</c>，库侧也按这个类型算</b>（P37）：<c>Sum(x =&gt; x.IntColumn)</c>
        /// 靠隐式转换就能编译，但 SQL Server 的 <c>SUM(int)</c> 返回 <b>int</b> ——
        /// 合计超过 21 亿会 <c>Arithmetic overflow</c>。故在整型源列上补一个 <c>* 1.0</c>
        /// （能力位 <c>SumOfIntegralOverflows</c>，仅 SQL Server 为真），让库侧按小数求和，
        /// 与签名一致。其余四家的 <c>SUM(整型列)</c> 本来就返回宽类型，SQL 逐字不变。
        /// </para>
        /// </summary>
        /// <param name="column">列选择器。</param>
        /// <returns>和。</returns>
        public decimal Sum(Expression<Func<T, decimal>> column)
        {
            return ScalarAggregate(AggregateKind.Sum, column, false);
        }

        /// <summary>
        /// 去重求和（<c>SUM(DISTINCT col)</c>，主计划 §4.4/Q37，五库语法一致）。
        /// <para>整型源列的加宽与 <see cref="Sum"/> 相同（<c>SUM(DISTINCT intcol)</c> 一样会溢出）。</para>
        /// </summary>
        /// <param name="column">列选择器。</param>
        /// <returns>去重后的和。</returns>
        public decimal SumDistinct(Expression<Func<T, decimal>> column)
        {
            return ScalarAggregate(AggregateKind.Sum, column, true);
        }

        /// <summary>
        /// 求均值（<c>AVG(col)</c>，NULL 行跳过）。
        /// </summary>
        /// <param name="column">列选择器。</param>
        /// <returns>均值。</returns>
        public decimal Average(Expression<Func<T, decimal>> column)
        {
            return ScalarAggregate(AggregateKind.Average, column, false);
        }

        /// <summary>
        /// 去重求均值（<c>AVG(DISTINCT col)</c>，主计划 §4.4/Q37，五库语法一致）。
        /// </summary>
        /// <param name="column">列选择器。</param>
        /// <returns>去重后的均值。</returns>
        public decimal AvgDistinct(Expression<Func<T, decimal>> column)
        {
            return ScalarAggregate(AggregateKind.Average, column, true);
        }

        /// <summary>
        /// 求最小（<c>MIN(col)</c>）。
        /// </summary>
        /// <param name="column">列选择器。</param>
        /// <returns>最小值。</returns>
        public decimal Min(Expression<Func<T, decimal>> column)
        {
            return ScalarAggregate(AggregateKind.Min, column, false);
        }

        /// <summary>
        /// 求最大（<c>MAX(col)</c>）。
        /// </summary>
        /// <param name="column">列选择器。</param>
        /// <returns>最大值。</returns>
        public decimal Max(Expression<Func<T, decimal>> column)
        {
            return ScalarAggregate(AggregateKind.Max, column, false);
        }

        private decimal ScalarAggregate(AggregateKind kind, LambdaExpression column, bool distinct)
        {
            EnsureNoGroupingScalarAggregate(kind.ToString());
            if (column == null)
            {
                throw new ArgumentNullException("column");
            }

            SqlNodeBase argument = Translate(column);

            // ★ V90：某些方言的 AVG(整型列) 返回整型 —— 实测 SQL Server 上 AVG(1,2) = 1。
            //   而 Average 的签名要求 (decimal) 转换，翻译器又把「数值族之间的 Convert」
            //   当成无操作丢掉（int→decimal 在 SQL 里通常确实无需转换），于是用户的意图传不到 SQL。
            //   这里在**聚合参数位置**补一个 * 1.0（字面量，不占参数编号），把整数提升为小数。
            //   只在声明的方言上做 —— 其余四家本来就返回小数，多乘一次只会让 SQL 变脏。
            if (kind == AggregateKind.Average
                && _context.Dialect.Capabilities.AverageOverIntegralTruncates)
            {
                ColumnInfo averageSource = ResolveAggregateSourceColumn(column);

                if (averageSource != null && IsIntegralType(averageSource.Property.PropertyType))
                {
                    argument = new BinaryNode(BinaryOperator.Multiply, argument, new LiteralNode(1.0m));
                }
            }

            // ★ P37：某些方言的 SUM(整型列) 返回整型 —— 实测 SQL Server 两行各 15 亿就 Arithmetic overflow。
            //   而 Sum 的签名是 decimal，用户会以为安全；Sum(x => x.IntColumn) 靠隐式转换编译通过，
            //   SQL 里发的仍是 SUM(intcol)。与上面 AVG 同一手法：参数位置乘 1.0，让库侧按小数求和。
            if (kind == AggregateKind.Sum
                && _context.Dialect.Capabilities.SumOfIntegralOverflows)
            {
                ColumnInfo sumSource = ResolveAggregateSourceColumn(column);

                if (sumSource != null && IsIntegralType(sumSource.Property.PropertyType))
                {
                    argument = new BinaryNode(BinaryOperator.Multiply, argument, new LiteralNode(1.0m));
                }
            }

            // ★ 终态聚合也要拦转换器列（P37）：`db.From<T>().Sum(x => x.Amount)` 走的是这条路，
            //   与表达式树里的 Sql.Sum 是**两个入口**—— 一处拦一漏就是"同一件事两个出口"。
            //   聚合在库侧按库侧单位算，结果不回转换器 ⇒ 静默差 N 倍。
            if (kind != AggregateKind.Count)
            {
                ColumnInfo aggregateSource = ResolveAggregateSourceColumn(column);

                if (aggregateSource != null && aggregateSource.Converter != null)
                {
                    throw new NotSupportedException(
                        kind + " 作用在列「" + aggregateSource.ColumnName + "」上，而该列声明了 [ValueConverter]："
                        + "聚合在库侧计算，结果**不会**再经过转换器。"
                        + "三条出路：① 用 Sql.Raw 在库侧按同一单位求和；② 该列不声明转换器；"
                        + "③ 把聚合挪到业务层（ToList 之后用 LINQ，那走的是模型侧值）。",
                        "转换器列聚合",
                        _context.Dialect.Name,
                        null);
                }
            }

            AggregateNode aggregate = new AggregateNode(kind, argument, distinct);

            SelectNode scalarNode = ScalarQueryNodes.BuildScalar(_node, aggregate, null);

            RenderedSql rendered = Render(scalarNode);

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            {
                object raw = command.ExecuteScalar();
                if (raw == null || raw == DBNull.Value)
                {
                    // ★ SUM 与 LINQ 对齐：空集 / 所选列全为 NULL 时返回 0。
                    //   （Enumerable.Sum 对空序列就是返回 0，不是抛。）
                    if (kind == AggregateKind.Sum)
                    {
                        return 0m;
                    }

                    // ★ MIN / MAX / AVG 必须抛（V89）。
                    //   SQL 里这三者在「没有值」时返回 NULL，而此前一律被转成 0m ——
                    //   「表是空的」于是被读成「最小值是 0」「均值是 0」，调用方无法区分。
                    //   LINQ 的 Enumerable.Min/Max/Average 对空序列抛 InvalidOperationException，
                    //   本库 P32 也立过同一条规矩（NULL 不得静默变成非空值类型的默认值，见
                    //   OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable），聚合路径此前漏接了。
                    throw new InvalidOperationException(
                        DescribeAggregateEmpty(kind) + " 没有可返回的值：查询结果为空集，"
                        + "或所选列的值全为 NULL（SQL 的 " + kind.ToString().ToUpperInvariant() + " 此时返回 NULL）。"
                        + "此前这里静默返回 0，会让「没有数据」被当成「结果是 0」——"
                        + "与 LINQ（空序列抛 InvalidOperationException）和本库对 NULL 的一贯处理都不一致。"
                        + "两条出路：① 先 db.From<…>().Any() 判空再聚合；"
                        + "② 需要「空集视为 0」时自己写三元：Any() ? Min(...) : 0m。");
                }

                return Convert.ToDecimal(raw, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// 取聚合选择器指向的源列（仅当它是「lambda 参数的成员访问」或「加了数值转换的成员访问」）。
        /// <para>
        /// 必须剥掉 <c>Convert</c>：<c>Average</c> 的签名要求 <c>(decimal)x.Qty</c>，
        /// 而翻译器会把数值族转换当无操作丢掉 —— 我们要看的是<b>转换前</b>那个列的真实 CLR 类型。
        /// </para>
        /// </summary>
        /// <param name="selector">聚合选择器。</param>
        /// <returns>列元数据；不是直接列引用时返回 null。</returns>
        private ColumnInfo ResolveAggregateSourceColumn(LambdaExpression selector)
        {
            if (selector == null || _table == null)
            {
                return null;
            }

            Expression body = selector.Body;

            while (body.NodeType == ExpressionType.Convert || body.NodeType == ExpressionType.ConvertChecked)
            {
                body = ((UnaryExpression)body).Operand;
            }

            MemberExpression member = body as MemberExpression;
            if (member == null)
            {
                return null;
            }

            return _table.FindColumn(member.Member.Name);
        }

        /// <summary>该 CLR 类型是否是整型（含可空）。用于判断 AVG 会不会被截断。</summary>
        private static bool IsIntegralType(Type type)
        {
            Type naked = Metadata.TypeRegistry.StripNullable(type);

            return naked == typeof(int) || naked == typeof(long) || naked == typeof(short)
                || naked == typeof(byte) || naked == typeof(uint) || naked == typeof(ulong)
                || naked == typeof(ushort) || naked == typeof(sbyte);
        }

        /// <summary>聚合空集报文里的算子名（<c>Min</c> 而不是 <c>MIN</c>，与调用方写法一致）。</summary>
        private static string DescribeAggregateEmpty(AggregateKind kind)
        {
            switch (kind)
            {
                case AggregateKind.Min:
                    return "Min";
                case AggregateKind.Max:
                    return "Max";
                case AggregateKind.Average:
                    return "Average";
                default:
                    return kind.ToString();
            }
        }

        /// <summary>
        /// 是否存在至少一行。
        /// <para>
        /// 渲染 <c>SELECT CASE WHEN EXISTS (SELECT 1 …) THEN 1 ELSE 0 END</c> ——
        /// 命中第一行即返回，不像 <c>COUNT(*)</c> 那样必须数完整个结果集。
        /// </para>
        /// </summary>
        /// <returns>存在返回 true。</returns>
        public bool Any()
        {
            return ExistsProbe.Execute(_context, _node, RouteOverride);
        }

        /// <summary>
        /// 只渲染 <see cref="Any"/> 的产物，不执行 —— 测试与诊断出口。
        /// <para><c>Any()</c> 只回 <c>bool</c>，没有这条出口就断言不到「到底渲染成 EXISTS 还是 COUNT」。</para>
        /// </summary>
        internal RenderedSql RenderAnySql()
        {
            return ExistsProbe.RenderSql(_context, _node);
        }

        /// <summary>
        /// 是否所有行都满足谓词。
        /// <para>
        /// 语义：<c>All(p)</c> ≡「不存在违反 p 的行」，且<b>谓词求值为 UNKNOWN（NULL）的行也算违反</b> ——
        /// 与 C# 的 <c>Enumerable.All</c> 完全一致（D218）。
        /// </para>
        /// <para>
        /// <b>译法</b>：<c>COUNT(*) - COUNT(CASE WHEN p THEN 1 END) = 0</c>，即「不为真的行数为 0」。
        /// 不是 <c>NOT EXISTS</c>（<see cref="Any"/> 才是 EXISTS），也<b>不能</b>写成
        /// <c>COUNT(*) … WHERE NOT p</c> —— 后者对 NULL 行<b>不计数</b>（<c>NOT UNKNOWN</c> 仍是 UNKNOWN），
        /// 会把「有 NULL 行」误判成「全部满足」。
        /// </para>
        /// <para>
        /// 那段错误写法就是 D218 修掉的行为：真库实测（五引擎，2026-11-09，行集 <c>n = 10 / NULL / 20</c>）
        /// 旧实现让 <c>All(x =&gt; x.N &gt; 5)</c> 返回 <b>true</b>，而同一批行在内存里跑 LINQ 是 <b>false</b>。
        /// <b>现在两侧一致</b>，不需要再自己加 <c>x.N != null &amp;&amp; …</c> 绕开。
        /// </para>
        /// <para>
        /// 空表恒为 <c>true</c>：减法形态在空集上天然是 <c>0 − 0 = 0</c>，与 C# 一致。
        /// </para>
        /// </summary>
        /// <param name="predicate">谓词。</param>
        /// <returns>全部满足返回 true（NULL 行算<b>不</b>满足）。</returns>
        public bool All(Expression<Func<T, bool>> predicate)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            // 分组后「所有组都满足」与「所有行都满足」是两件事，标量 API 无法区分 ⇒ 否决而不猜。
            EnsureNoGroupingScalarAggregate("All");

            // ★ D218：语义 = C# / LINQ —— <b>谓词不为真（含 UNKNOWN）的行都算违反</b>。
            //   旧实现是 `COUNT(*) WHERE NOT p = 0`：对 NULL 行 `NOT p` 是 UNKNOWN、不进 WHERE，
            //   于是「有 NULL 行」被当成「全部满足」，与内存里的 `rows.All(x => x.N > 5)` 相反。
            //   现在改成 `COUNT(*) - COUNT(CASE WHEN p THEN 1 END)`：
            //     · COUNT(*) 数全部行；COUNT(CASE…) 只数 p 为 TRUE 的行（CASE 省略 ELSE ⇒ 假/UNKNOWN 得 NULL，被 COUNT 跳过）；
            //     两者之差就是「不为真」的行数，为 0 才是 All。
            //   ⚠️ 不能写成 `SUM(CASE WHEN p THEN 0 ELSE 1 END)`：空集时 SUM 得 NULL，
            //   要多一步 NULL→0 的处理；减法形态在空集上天然是 0-0=0（= true，C# 语义）。
            SqlNodeBase condition = TranslatePredicate(predicate);

            CaseNode trueOnly = new CaseNode();
            trueOnly.Whens.Add(new CaseWhen(condition, new LiteralNode(1)));

            SqlNodeBase violations = new BinaryNode(
                BinaryOperator.Subtract,
                new CountStarNode(),
                new AggregateNode(AggregateKind.Count, trueOnly, false));

            SelectNode countNode = ScalarQueryNodes.BuildScalar(_node, violations, null);

            RenderedSql rendered = Render(countNode);

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            {
                object raw = command.ExecuteScalar();
                if (raw == null || raw == DBNull.Value)
                {
                    return true;
                }

                return Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture) == 0L;
            }
        }

        /// <summary>
        /// 执行并取单个标量值（投影必须收敛为单值）。
        /// <para>
        /// <b>只取一行</b>：SQL 上显式收敛（SQL Server <c>SELECT TOP (1)</c>、
        /// 其余四家 <c>LIMIT 1</c> / <c>FETCH FIRST 1 ROWS ONLY</c>），
        /// 保留查询自带的 <c>OrderBy</c> / <c>Skip</c> / <c>Distinct</c> ——
        /// 它们决定「取到的是哪一行」。所以 <c>q.OrderBy(…).Skip(3).ToScalar(x =&gt; x.Id)</c>
        /// 与 <c>q.ToList().Skip(3).First().Id</c> 是同一个值。
        /// </para>
        /// <para>
        /// ★ 语义是「这一行的值」，<b>不是</b>「断言结果只有一行」——
        /// 需要唯一性请用 <c>Single()</c> / <c>SingleOrDefault()</c>（它们会读 2 行并判断）。
        /// </para>
        /// </summary>
        /// <typeparam name="TValue">标量类型。</typeparam>
        /// <param name="selector">单值投影。</param>
        /// <returns>标量值。</returns>
        public TValue ToScalar<TValue>(Expression<Func<T, TValue>> selector)
        {
            EnsureNoGroupingScalarAggregate("ToScalar");
            if (selector == null)
            {
                throw new ArgumentNullException("selector");
            }

            SqlNodeBase projection = Translate(selector);

            // singleRow: true —— 行集收敛成一行，排序/分页/去重照搬（见 BuildScalar 注释）。
            SelectNode scalarNode = ScalarQueryNodes.BuildScalar(_node, projection, null, true);

            RenderedSql rendered = Render(scalarNode);

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            {
                object raw = command.ExecuteScalar();
                if (raw == null || raw == DBNull.Value)
                {
                    // ★ P27 守卫：ToScalar 读到 NULL 且目标是非空值类型 ⇒ 抛。
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        raw, typeof(TValue), "ToScalar", _context.Dialect.Name);

                    return default(TValue);
                }

                return (TValue)EntityReader.CoerceScalar(raw, typeof(TValue));
            }
        }

        // ─────────────────────────── 异步孪生（主计划 §4.18） ───────────────────────────

        /// <summary>异步执行并物化。</summary>
        public async Task<List<T>> ToListAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            RenderedSql rendered = Render();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                return EntityReader.ReadList<T>(reader, _table);
            }
        }

        /// <summary>异步取第一行，无结果抛。</summary>
        public async Task<T> FirstAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            T value = await FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (value == null)
            {
                throw new InvalidOperationException("查询没有返回任何行，FirstAsync() 无法给出结果。若允许无结果，请改用 FirstOrDefaultAsync()。");
            }

            return value;
        }

        /// <summary>异步取第一行，无结果返回 null。</summary>
        public async Task<T> FirstOrDefaultAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            List<T> list = await ReadRowsAsync(1, cancellationToken).ConfigureAwait(false);
            return list.Count == 0 ? null : list[0];
        }

        /// <summary>异步取唯一一行。0 行返回 null，多行抛。</summary>
        public async Task<T> SingleOrDefaultAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            List<T> list = await ReadRowsAsync(2, cancellationToken).ConfigureAwait(false);
            if (list.Count == 0)
            {
                return null;
            }

            if (list.Count > 1)
            {
                throw new InvalidOperationException("查询返回了多行，SingleOrDefaultAsync() 要求唯一结果。若允许多行请改用 FirstOrDefaultAsync() 或 ToListAsync()。");
            }

            return list[0];
        }

        /// <summary>异步统计行数（渲染 <c>SELECT COUNT(*)</c>）。</summary>
        public async Task<long> CountAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // 与同步版共用同一个渲染出口 —— 分组/HAVING 的派生表逻辑只写一次。
            RenderedSql rendered = RenderCountSql();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            {
                object raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (raw == null || raw == DBNull.Value)
                {
                    return 0L;
                }

                return Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>异步判断是否存在至少一行（与 <see cref="Any"/> 同一形态，命中即返回）。</summary>
        public Task<bool> AnyAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            return ExistsProbe.ExecuteAsync(_context, _node, RouteOverride, cancellationToken);
        }

        /// <summary>异步执行并按主键物化为字典（重复键抛 ArgumentException）。</summary>
        /// <summary>
        /// 按 <paramref name="keySelector"/> 建字典（重复键抛，与 LINQ 一致）。
        /// <para>
        /// 同步版此前缺失（只有异步），见 <see cref="ITerminal{T}.ToDictionary{TKey}"/> 的说明。
        /// 语义与 <see cref="ToDictionaryAsync{TKey}"/> 逐条对应，只是不 await。
        /// </para>
        /// </summary>
        public Dictionary<TKey, T> ToDictionary<TKey>(Expression<Func<T, TKey>> keySelector)
        {
            if (keySelector == null)
            {
                throw new ArgumentNullException("keySelector");
            }

            List<T> list = ToList();

            Func<T, TKey> keyGetter = keySelector.Compile();
            Dictionary<TKey, T> dictionary = new Dictionary<TKey, T>();
            for (int i = 0; i < list.Count; i++)
            {
                dictionary.Add(keyGetter(list[i]), list[i]);
            }

            return dictionary;
        }

        public async Task<Dictionary<TKey, T>> ToDictionaryAsync<TKey>(
            Expression<Func<T, TKey>> keySelector,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (keySelector == null)
            {
                throw new ArgumentNullException("keySelector");
            }

            // 键列必须落到投影里才能物化：临时给默认投影追加键列，若键列本就在默认全列中，
            // 直接复用整行实体并反射取键值即可（默认投影含全部列，键列必然在列序中）。
            List<T> list = await ToListAsync(cancellationToken).ConfigureAwait(false);

            Func<T, TKey> keyGetter = keySelector.Compile();
            Dictionary<TKey, T> dictionary = new Dictionary<TKey, T>();
            for (int i = 0; i < list.Count; i++)
            {
                TKey key = keyGetter(list[i]);
                dictionary.Add(key, list[i]);
            }

            return dictionary;
        }

        /// <summary>异步执行并取单个标量值。</summary>
        public async Task<TValue> ToScalarAsync<TValue>(
            Expression<Func<T, TValue>> selector,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (selector == null)
            {
                throw new ArgumentNullException("selector");
            }

            EnsureNoGroupingScalarAggregate("ToScalarAsync");

            SqlNodeBase projection = Translate(selector);

            // singleRow: true —— 与同步版同一份行集定义（只取一行，保留排序/分页/去重）。
            SelectNode scalarNode = ScalarQueryNodes.BuildScalar(_node, projection, null, true);

            RenderedSql rendered = Render(scalarNode);

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Select, RouteOverride, _isTempSource))
            {
                object raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (raw == null || raw == DBNull.Value)
                {
                    // ★ P27 守卫：与同步版一致。
                    OuterJoinNullGuard.ThrowIfScalarNullIntoNonNullable(
                        raw, typeof(TValue), "ToScalarAsync", _context.Dialect.Name);

                    return default(TValue);
                }

                return (TValue)EntityReader.CoerceScalar(raw, typeof(TValue));
            }
        }

        // ─────────────────────────── 内部 ───────────────────────────

        private SqlNodeBase Translate(System.Linq.Expressions.LambdaExpression lambda)
        {
            return Translate(lambda, ExprContext.Where);
        }

        /// <summary>
        /// 翻译一个<b>谓词</b> lambda（WHERE / HAVING / ALL 的<paramref name="lambda"/>）。
        /// <para>
        /// 与 <see cref="Translate(LambdaExpression)"/> 的区别只在语法位置：谓词位下裸布尔列
        /// 译成 <c>col = @p0</c>，而值位（<c>ToScalar</c> 投影等）保持裸列。
        /// </para>
        /// </summary>
        private SqlNodeBase TranslatePredicate(System.Linq.Expressions.LambdaExpression lambda)
        {
            return TranslatePredicate(lambda, ExprContext.Where);
        }

        private SqlNodeBase TranslatePredicate(System.Linq.Expressions.LambdaExpression lambda, ExprContext context)
        {
            SqlExpressionTranslator translator = NewTranslator(lambda);
            translator.Context = context;
            return translator.TranslatePredicate(lambda.Body);
        }

        private SqlExpressionTranslator NewTranslator(System.Linq.Expressions.LambdaExpression lambda)
        {
            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                _table,
                _alias,
                _parameters,
                _context.Dialect);

            // 挂上外层上下文（FROM 节点 + 外层参数名），供相关子查询回填别名。
            translator.AttachOuterContext(
                _node.From,
                lambda.Parameters.Count > 0 ? lambda.Parameters[0].Name : null);

            return translator;
        }

        private SqlNodeBase Translate(System.Linq.Expressions.LambdaExpression lambda, ExprContext context)
        {
            SqlExpressionTranslator translator = NewTranslator(lambda);
            translator.Context = context;

            return translator.Translate(lambda.Body);
        }

        private RenderedSql Render()
        {
            return StatementCompiler.Compile(
                _context, _node, null, "单表链渲染", StatementCompiler.GuardSet.SelectChain);
        }

        /// <summary>美化渲染（读 <c>WaahDBLOptions.Format</c>；未配置则与单行渲染等价）。</summary>
        private RenderedSql RenderPretty()
        {
            return StatementCompiler.Compile(
                _context, _node, _context.FormatOptions, "单表链渲染", StatementCompiler.GuardSet.SelectChain);
        }

        private RenderedSql Render(SelectNode node)
        {
            // 无额外守卫（调用方已跑过链级守卫）；仍走统一出口，保证「所有渲染都经过一处」。
            return StatementCompiler.Compile(
                _context, node, null, "单表链内部渲染", StatementCompiler.GuardSet.None);
        }

        // ─────────────────── IGroupResult<T> 显式实现（V46 后已无成员） ───────────────────
        // 曾经这里放 Skip / Take / Page 的显式实现 —— IFrom<T> 与 IGroupResult<T> 的返回类型
        // 不同（IFrom<T> vs IGroupResult<T>），无法隐式实现，故用显式实现复用公有方法。
        // ★ V46 硬删后，IGroupResult<T> 只剩 Having / HavingIf / Select 三族，
        //   而它们的返回类型各自唯一、可隐式实现（见下方 Having* 段），本段随之消失。
    }
}
