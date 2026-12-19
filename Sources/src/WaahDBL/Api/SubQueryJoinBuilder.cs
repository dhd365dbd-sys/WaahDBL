using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using WaahDBL.Dialect;
using WaahDBL.Expressions;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// 「单表 + 子查询 JOIN」查询链的实现（主计划 §4.3.4）。
    /// <para>
    /// 左表实体 <typeparamref name="T"/> + 右表子查询投影 <typeparamref name="TSub"/>。
    /// 子查询的 <c>SelectNode</c> 被包成 <c>FromNode(subQuery, alias)</c> 作为 JOIN 右表，
    /// 投影类型 <typeparamref name="TSub"/> 的列绑定走 <see cref="TableInfo.ForProjection"/>。
    /// </para>
    /// </summary>
    internal sealed class SubQueryJoinBuilder<T, TSub> : IFromWithSubQuery<T, TSub>
        where T : class
        where TSub : class
    {
        private readonly WaahDBLContext _context;
        private readonly TableInfo _leftTable;
        private readonly string _leftAlias;
        private readonly TableInfo _subTable;
        private readonly string _subAlias;
        private readonly SelectNode _node;
        private readonly ParameterCollector _parameters;

        /// <summary>
        /// 路由覆盖（<c>UseMaster()</c> / <c>UseSlaver(名)</c>）—— <b>B46 / D324</b>。
        /// <para>
        /// 本类此前<b>一个都没有</b>这两个字段，于是 <c>LeftJoinSub</c> / <c>Apply</c> 链
        /// 在交接时把覆盖永久丢掉：<c>db.UseMaster().From&lt;T&gt;().LeftJoinSub(...)</c>
        /// 读到的仍是副本（旧数据）。
        /// </para>
        /// </summary>
        internal RouteOverride RouteOverride { get; set; }

        /// <summary>
        /// 左链是否来自临时表（<b>B46 / D324</b>）—— 与 <c>ProjectionBuilder.IsTempSource</c> 同一语义。
        /// <para>
        /// ★ 丢这个比丢覆盖轻：<c>CreateCommand</c> 还有一道「按 SQL 文本扫已登记临时表名」的兜底
        /// （<c>ReferencesTempTable</c>）。但两道都靠下游兜底不是设计，只是运气。
        /// </para>
        /// </summary>
        internal bool IsTempSource { get; set; }

        internal SubQueryJoinBuilder(
            WaahDBLContext context,
            string leftAlias,
            SelectNode subQueryNode,
            string subAlias,
            Expression<Func<T, TSub, bool>> on)
            : this(context, leftAlias, subQueryNode, subAlias,
                  TableInfo.ForProjection(typeof(TSub)), JoinType.Left, on)
        {
        }

        internal SubQueryJoinBuilder(
            WaahDBLContext context,
            string leftAlias,
            SelectNode subQueryNode,
            string subAlias,
            JoinType joinType)
            : this(context, leftAlias, subQueryNode, subAlias,
                  MetadataCache.Get(typeof(TSub)), joinType, null)
        {
        }

        internal SubQueryJoinBuilder(
            WaahDBLContext context,
            string leftAlias,
            SelectNode subQueryNode,
            string subAlias,
            TableInfo subTable,
            JoinType joinType,
            Expression<Func<T, TSub, bool>> on)
        {
            _context = context;

            // ★ V53（甲档 · 非顶层轴的**派生表**落点）：LeftJoinSub / Apply 的子查询体会被渲染成
            //   派生表（PG 上还会改写成 LATERAL），属**非顶层**位置 —— Oracle 官方
            //   「You can specify this clause only in a top-level SELECT statement, not in subqueries.」
            //   ★ 挂在这里而不是各重载：三个重载全部委托到本构造，挂一处即全覆盖。
            LockScopeGuard.EnsureNoLockInSubquery(
                subQueryNode,
                context.Dialect,
                "LeftJoinSub / Apply 的连接子查询（派生表）");

            _leftTable = MetadataCache.Get(typeof(T));
            _leftAlias = leftAlias;
            _subTable = subTable;
            _subAlias = subAlias;
            _parameters = new ParameterCollector();

            _node = new SelectNode();
            _node.From = new FromNode(_leftTable.Schema, _leftTable.TableName, leftAlias);

            FromNode subFrom = new FromNode(subQueryNode, subAlias);

            // Left 类 JOIN 翻译 ON 条件；APPLY（CrossApply/OuterApply）无 ON（相关列已在子查询内部）。
            SqlNodeBase onCondition = on != null ? Translate(on) : null;
            _node.From.Joins.Add(new JoinNode(joinType, subFrom, onCondition));
        }

        /// <summary>暴露底层 SelectNode（供 Select 构建投影节点）。</summary>
        internal SelectNode Node
        {
            get { return _node; }
        }

        public IFromWithSubQuery<T, TSub> Where(Expression<Func<T, TSub, bool>> predicate)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = Translate(predicate);

            _node.Where = _node.Where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _node.Where, condition);

            return this;
        }

        public IProjection<TResult> Select<TResult>(Expression<Func<T, TSub, TResult>> selector)
        {
            if (selector == null)
            {
                throw new ArgumentNullException("selector");
            }

            // ★ B13 / D309：必须把**投影绑定表**接上。
            //   此前这里调 1 参重载，绑定表在 TranslateProjection 内部被算出来后**丢掉** ——
            //   于是 ProjectionBuilder 的 _bindings == null，物化落回「第 i 列喂第 i 个属性」。
            //   两种静默失效：① DTO 属性数 > 投影列数 ⇒ 多出的保持 default；
            //   ② DTO 属性序 ≠ 投影列序 ⇒ 同类型时**值被互换且不报错**。
            //   而单表链 / 多表链 / 集合运算链都传了绑定表（按名绑定）⇒ 同一份 DTO 写法换条链就错。
            IList<ProjectionBinding> projectionBindings;
            IList<SelectItem> projection = TranslateProjection(selector, out projectionBindings);

            // ★ V46：IsDistinct / Skip / Take / OrderBy 不再搬运 —— `IFromWithSubQuery`
            //   从未提供这四个入口，本链的 `_node` 上它们恒为空；投影节点自己承载这些子句。
            SelectNode projectionNode = new SelectNode();
            projectionNode.From = _node.From;
            projectionNode.Where = _node.Where;

            for (int i = 0; i < projection.Count; i++)
            {
                projectionNode.Items.Add(projection[i]);
            }

            // CTE 定义延续（V22 补漏；延续点共 3 处，同步要求见 QueryBuilder.SelectCore 的注释）。
            // ★ V52 小项①：此处原写「4 处」，订正为 3。
            for (int i = 0; i < _node.With.Count; i++)
            {
                projectionNode.With.Add(_node.With[i]);
            }

            // ★ V52 A1（P0-b①）：锁同样要延续。本链（IFromWithSubQuery）当前没有 Lock 入口，
            //   故恒为空 —— 但三处延续点必须是**同一份清单**，否则将来给它开入口时又会漏。
            projectionNode.LockType = _node.LockType;

            for (int i = 0; i < _node.ForUpdateTargets.Count; i++)
            {
                projectionNode.ForUpdateTargets.Add(_node.ForUpdateTargets[i]);
            }

            IList<System.Reflection.PropertyInfo> writable = CollectWritableProperties(typeof(TResult));

            // ★ 与另外三条投影链对齐（B13 / D309）：
            //   · projectionBindings —— 按名绑定；缺它就只能按位置，属性序一换就错位；
            //   · sources —— 本链是有源表的（左表 T + 子查询 TSub）。此前没传，
            //     于是 IProjection.OrderBy<表>(…) 在这条链上必抛
            //     「本链没有源表信息」（ProjectionBuilder.cs 的 _sources == null 分支）。
            return new ProjectionBuilder<TResult>(
                _context, projectionNode, writable, null, projectionBindings,
                BuildSources(selector.Parameters), _parameters)
            {
                // ★ B46 / D324：本链的覆盖与临时表来源必须继续往下传
                //   （SubQueryJoinBuilder → ProjectionBuilder 是这条链的第二个交接点）。
                RouteOverride = RouteOverride,
                IsTempSource = IsTempSource
            };
        }

        private SqlNodeBase Translate(LambdaExpression lambda)
        {
            SqlExpressionTranslator translator = NewTranslator(lambda.Parameters);
            return translator.TranslatePredicate(lambda.Body);
        }

        /// <summary>
        /// 翻译投影，并<b>交出绑定表</b>（B13 / D309）。
        /// <para>
        /// 走 3 参重载 <c>TranslateProjection(body, allowDeduplication: false, out bindings)</c> ——
        /// 1 参重载内部就是「调 3 参、把 bindings 扔进 <c>ignored</c>」，本项目里唯一的丢弃点。
        /// </para>
        /// </summary>
        private IList<SelectItem> TranslateProjection(
            LambdaExpression lambda, out IList<ProjectionBinding> bindings)
        {
            SqlExpressionTranslator translator = NewTranslator(lambda.Parameters);
            return translator.TranslateProjection(lambda.Body, false, out bindings);
        }

        /// <summary>
        /// 按 lambda 参数名构造绑定：第一个参数（实体 T）→ 左表，第二个参数（投影 TSub）→ 子查询右表。
        /// 别名 = 参数名（主计划 §4.0「lambda 参数名即别名」）。
        /// </summary>
        private SqlExpressionTranslator NewTranslator(IList<ParameterExpression> parameters)
        {
            if (parameters.Count != 2)
            {
                throw new NotSupportedException(
                    "子查询 JOIN 的 lambda 必须恰好两个参数：(左表, 子查询)。",
                    "子查询 JOIN",
                    _context.Dialect.Name,
                    null);
            }

            // 左表别名：构造时已回填为参数名（QueryBuilder 里处理），此处直接用参数名兜底。
            return new SqlExpressionTranslator(BuildSources(parameters), _parameters, _context.Dialect);
        }

        /// <summary>
        /// 源表绑定：<b>左表 T</b>（参数名 → <c>_leftAlias</c>）+ <b>子查询 TSub</b>（→ <c>_subAlias</c>）。
        /// <para>
        /// 翻译器（表达式翻译）与投影链（<c>OrderBy&lt;表&gt;</c>）共用**同一份** ——
        /// 两边各算一遍必然漂（这正是「同一个东西两份实现」的老形状）。
        /// </para>
        /// </summary>
        private IList<SourceBinding> BuildSources(IList<ParameterExpression> parameters)
        {
            string leftAlias = string.IsNullOrEmpty(_leftAlias) ? parameters[0].Name : _leftAlias;
            string subAlias = string.IsNullOrEmpty(_subAlias) ? parameters[1].Name : _subAlias;

            List<SourceBinding> sources = new List<SourceBinding>(2);
            sources.Add(new SourceBinding(parameters[0].Name, _leftTable, leftAlias));
            sources.Add(new SourceBinding(parameters[1].Name, _subTable, subAlias));
            return sources;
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
    }
}
