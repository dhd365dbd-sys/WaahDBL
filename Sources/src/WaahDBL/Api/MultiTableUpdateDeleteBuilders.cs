using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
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
    /// 多表 UPDATE 构建链（主计划 §5.2.2）。由 <c>db.From&lt;T1,…,Tn&gt;(…).Update&lt;TTarget&gt;()</c> 转向产生。
    /// </summary>
    /// <typeparam name="TTarget">目标表类型（须在 From(…) 的表集合里恰好出现一次；自连接请用带别名的入口）。</typeparam>
    public sealed class MultiTableUpdateBuilder<TTarget> where TTarget : class
    {
        private readonly WaahDBLContext _context;
        private readonly TableInfo[] _tables;
        private readonly string[] _aliases;
        private readonly TableInfo _targetTable;
        private readonly string _targetAlias;
        private readonly FromNode _from;
        private readonly IList<CteNode> _with;
        private readonly ParameterCollector _parameters;
        private IList<SetAssignment> _set;
        private SqlNodeBase _where;

        /// <summary>
        /// 是否显式允许「没有 WHERE 的多表 UPDATE」（<see cref="AllowAllRows"/>）。
        /// 默认 <c>false</c> ⇒ <see cref="DmlRowScopeGuard"/> 在构建期否决。
        /// </summary>
        private bool _allowAllRows;

        internal MultiTableUpdateBuilder(
            WaahDBLContext context,
            TableInfo[] tables,
            string[] aliases,
            TableSlot targetSlot,
            TableInfo targetTable,
            string targetAlias,
            FromNode from,
            SqlNodeBase where,
            ParameterCollector parameters,
            IList<CteNode> with)
        {
            _context = context;
            _tables = tables;
            _aliases = aliases;
            _targetSlot = targetSlot;
            _targetTable = targetTable;
            _targetAlias = targetAlias;
            _from = from;
            _where = where;
            _parameters = parameters;
            _with = with;
            _set = new List<SetAssignment>();
        }

        /// <summary>
        /// Set 常量值：<c>.Set(o =&gt; o.Status, "Refunded")</c>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember>(Expression<Func<TTarget, TMember>> column, TMember value)
        {
            ColumnInfo info = ResolveColumn(column);

            // ★ B24 / D312：常量值同样要过空串门禁（对照 `UpdateDeleteBuilders` 的单表版本，那里有）。
            //   表达式版（下面那个重载）走翻译器 ⇒ 有 `EmptyStringValueGuard`，
            //   所以只有「常量值」这一条漏了。
            //   当前不可达（Oracle 的 `SupportsMultiTableUpdate = false`，构建期就被
            //   `DmlCapabilityGuard` 否决），但一旦放开就是一处立刻生效的静默错值 —— 补一行的事。
            EmptyStringWriteGuard.RequireValue(
                _context.Dialect, "多表 UPDATE 的 SET", info.ColumnName, value);

            // ★ D340：<b>值审计同样要在这里</b>（此前只有单表 UPDATE 有）。
            //   与 `EmptyStringWriteGuard` 同一位置 —— 都是「这个值发出去之前必须做的事」。
            //   ★ 多表的 SET 是表达式、<b>没有实体行</b>，所以 `entity` 传 `null`：
            //     订阅者能拿到 `Kind` / `Table` / `Column` / `NewValue`，但拿不到实体对象
            //     （`AopAuditValueEventArgs.Entity` 为 null，已写进它的注释）。
            //   ★ 只审<b>常量值</b>这一条：自引用表达式（`Set(o => o.Amount, o => o.Amount - 10)`）
            //     的值是数据库算出来的，没有可审的"新值"。
            AuditValueBinder binder = AuditValueBinder.Create(
                _context, AopAuditKind.Update, _targetTable, _targetSlot);

            object auditedValue = binder.Apply(info, null, null, value);

            SetAssignment assignment = new SetAssignment(
                new ColumnNode(_targetAlias, info.ColumnName),
                _parameters.Add(auditedValue, info));
            AddAssignment(info, assignment);
            return this;
        }

        /// <summary>
        /// Set 自引用表达式：<c>.Set(o =&gt; o.Amount, o =&gt; o.Amount - 10)</c>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember>(Expression<Func<TTarget, TMember>> column, Expression<Func<TTarget, TMember>> valueExpression)
        {
            ColumnInfo info = ResolveColumn(column);
            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                _targetTable, null, _parameters, _context.Dialect);
            SqlNodeBase value = translator.Translate(valueExpression.Body);
            SetAssignment assignment = new SetAssignment(new ColumnNode(_targetAlias, info.ColumnName), value);
            AddAssignment(info, assignment);
            return this;
        }

        /// <summary>
        /// Set 跨表值表达式（V9 §4.2 / D6）：
        /// <c>.Set(o =&gt; o.Balance, (o, d) =&gt; o.Balance - d.Amount)</c>。
        /// <para>
        /// 值 lambda 的形参按位置对应「第 1 个恒为目标表 <typeparamref name="TTarget"/>，
        /// 其后依次为源表」，形参名即 <c>From(…)</c> 声明的别名 —— 与 <c>Where</c> 同一套规则。
        /// 第 1 个形参名解析出的表必须是目标表，否则构建期抛
        /// （堵住 <c>(d, o) =&gt; …</c> 这类把目标表与源表写反后静默改错列的路径）。
        /// </para>
        /// <para>
        /// 泛型实参顺序为 <c>&lt;TMember, T1…&gt;</c>：C# 不允许部分指定类型实参，
        /// 要么全写要么全不写；该顺序下 <c>.Set&lt;decimal, OrderDetail&gt;(…)</c> 与
        /// 零实参写法（值 lambda 形参全标注）均可读，且写错顺序时不会被既有
        /// <c>Set&lt;TMember&gt;</c> 抢走而报出指向无关方向的类型错。
        /// </para>
        /// <para>
        /// ★ <b>调用方责任：源行必须唯一</b>（D18 的构建期守卫<b>仍未落地</b>）。
        /// 本重载允许 <c>SET c.Col = o.Col</c>；若一个目标行匹配到<b>多个</b>源行
        /// （如 <c>ON c.Id = o.CustomerId</c> 而该客户有多张订单），
        /// <b>SQL Server / PostgreSQL / MySQL 都会任取一行且不报错</b> —— 静默错值。
        /// 真库实测见 <c>23-TempTable/04-MultiTableFanOutTests</c>：
        /// 结果确实来自某个匹配源行，但取哪个由引擎决定、不承诺稳定。
        /// <b>要么保证关联键唯一</b>（如 <c>ON o.Id = c.Id</c>，<c>o.Id</c> 是主键），
        /// <b>要么改用 EXISTS / 子查询</b>先把源收敛成一对一。
        /// </para>
        /// <para>
        /// 为什么不在构建期拦：判断「源行是否唯一」需要<b>数据分布</b>，
        /// SQL 层无法静态证明 —— 这也是 SQL 标准在此留白的地方。
        /// </para>
        /// </summary>
        /// <typeparam name="TMember">被赋值列的成员类型。</typeparam>
        /// <typeparam name="T1">值表达式引用的源表类型（须与形参名所指的别名一致）。</typeparam>
        /// <param name="column">目标表的列选择器，必须 <c>o.Col</c> 形态。</param>
        /// <param name="valueExpression">值表达式，可同时引用目标表与源表。</param>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, TMember>> valueExpression)
            where T1 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1) });
        }

        /// <summary>
        /// Set 跨表值表达式（3 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, TMember>> valueExpression)
            where T1 : class where T2 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2) });
        }

        /// <summary>
        /// Set 跨表值表达式（4 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3) });
        }

        /// <summary>
        /// Set 跨表值表达式（5 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4) });
        }

        /// <summary>
        /// Set 跨表值表达式（6 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5) });
        }

        /// <summary>
        /// Set 跨表值表达式（7 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5, T6>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, T6, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6) });
        }

        /// <summary>
        /// Set 跨表值表达式（8 张表参与，与 From 的表数上限一致）。
        /// 规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5, T6, T7>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, T6, T7, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7) });
        }

        /// <summary>
        /// Set 跨表值表达式（9 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5, T6, T7, T8>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, T6, T7, T8, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8) });
        }

        /// <summary>
        /// Set 跨表值表达式（10 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5, T6, T7, T8, T9>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, T6, T7, T8, T9, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9) });
        }

        /// <summary>
        /// Set 跨表值表达式（11 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10) });
        }

        /// <summary>
        /// Set 跨表值表达式（12 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11) });
        }

        /// <summary>
        /// Set 跨表值表达式（13 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11), typeof(T12) });
        }

        /// <summary>
        /// Set 跨表值表达式（14 张表参与）。规则同 <see cref="Set{TMember, T1}"/>。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Set<TMember, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(
            Expression<Func<TTarget, TMember>> column,
            Expression<Func<TTarget, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, TMember>> valueExpression)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class
        {
            return SetCore(column, valueExpression, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11), typeof(T12), typeof(T13) });
        }

        /// <summary>
        /// 跨表 Set 的统一落点：建绑定 → 翻译值表达式 → 落 <see cref="SetAssignment"/>。
        /// <para>
        /// 位置类型序列写死为「<c>[0] = 目标表，其后 = 源表</c>」：第 1 位是
        /// <typeparamref name="TTarget"/> ⇒「首个形参名必须解析到目标表」这条守卫
        /// 由 <c>BuildBindings</c> 的位置校验免费提供，无需另写一遍。
        /// </para>
        /// </summary>
        private MultiTableUpdateBuilder<TTarget> SetCore(
            LambdaExpression column, LambdaExpression valueExpression, Type[] sourceTypes)
        {
            if (valueExpression == null)
            {
                throw new ArgumentNullException("valueExpression");
            }

            ColumnInfo info = ResolveColumn(column);

            Type[] expected = new Type[sourceTypes.Length + 1];
            expected[0] = typeof(TTarget);
            for (int i = 0; i < sourceTypes.Length; i++)
            {
                expected[i + 1] = sourceTypes[i];
            }

            IList<SourceBinding> bindings = BuildBindings(valueExpression.Parameters, expected, "Set");
            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                bindings, _parameters, _context.Dialect);
            SqlNodeBase value = translator.Translate(valueExpression.Body);

            SetAssignment assignment = new SetAssignment(
                new ColumnNode(_targetAlias, info.ColumnName), value);
            AddAssignment(info, assignment);
            return this;
        }

        private ColumnInfo ResolveColumn(LambdaExpression column)
        {
            if (column == null)
            {
                throw new ArgumentNullException("column");
            }

            MemberExpression member = column.Body as MemberExpression;
            if (member == null)
            {
                throw new NotSupportedException(
                    "Set 的列选择器必须是 o.Col 形态。",
                    "多表 UPDATE",
                    _context.Dialect.Name,
                    null);
            }

            ColumnInfo info = _targetTable.FindColumn(member.Member.Name);
            if (info == null)
            {
                throw new NotSupportedException(
                    "实体 " + _targetTable.EntityType.Name + " 上不存在属性 " + member.Member.Name + "。",
                    "多表 UPDATE",
                    _context.Dialect.Name,
                    null);
            }

            return info;
        }

        private void AddAssignment(ColumnInfo info, SetAssignment assignment)
        {
            for (int i = 0; i < _set.Count; i++)
            {
                if (_set[i].Column.ColumnName == info.ColumnName)
                {
                    throw new InvalidOperationException(
                        "列 " + info.ColumnName + " 被 Set 了两次。请合并为一次赋值。");
                }
            }

            _set.Add(assignment);
        }

        /// <summary>
        /// 追加 WHERE 条件（1 张表，参数名 = 表别名，多次调用按 AND 叠加）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1>(Expression<Func<T1, bool>> predicate)
            where T1 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1) });
        }

        /// <summary>
        /// 追加 WHERE 条件（2 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2>(Expression<Func<T1, T2, bool>> predicate)
            where T1 : class where T2 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2) });
        }

        /// <summary>
        /// 追加 WHERE 条件（3 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3>(Expression<Func<T1, T2, T3, bool>> predicate)
            where T1 : class where T2 : class where T3 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3) });
        }

        /// <summary>
        /// 追加 WHERE 条件（4 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4>(Expression<Func<T1, T2, T3, T4, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4) });
        }

        /// <summary>
        /// 追加 WHERE 条件（5 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5>(Expression<Func<T1, T2, T3, T4, T5, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5) });
        }

        /// <summary>
        /// 追加 WHERE 条件（6 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6>(Expression<Func<T1, T2, T3, T4, T5, T6, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6) });
        }

        /// <summary>
        /// 追加 WHERE 条件（7 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7) });
        }

        /// <summary>
        /// 追加 WHERE 条件（8 参数 lambda，与 From 的表数上限一致）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8) });
        }

        /// <summary>
        /// 追加 WHERE 条件（9 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9) });
        }

        /// <summary>
        /// 追加 WHERE 条件（10 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10) });
        }

        /// <summary>
        /// 追加 WHERE 条件（11 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11) });
        }

        /// <summary>
        /// 追加 WHERE 条件（12 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11), typeof(T12) });
        }

        /// <summary>
        /// 追加 WHERE 条件（13 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11), typeof(T12), typeof(T13) });
        }

        /// <summary>
        /// 追加 WHERE 条件（14 参数 lambda）。
        /// </summary>
        public MultiTableUpdateBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class where T14 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11), typeof(T12), typeof(T13), typeof(T14) });
        }

        private MultiTableUpdateBuilder<TTarget> WhereCore(LambdaExpression predicate, Type[] expectedTypes)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = TranslateLambda(predicate, expectedTypes);

            _where = _where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _where, condition);

            return this;
        }

        /// <summary>
        /// 显式声明「这一条多表 UPDATE 就是作用于<b>所有命中的行</b>」。
        /// <para>
        /// 默认情况下没有 <c>.Where(...)</c> 的多表 UPDATE 会在<b>构建期</b>抛
        /// （见 <c>DmlRowScopeGuard</c>）。多表形态的危险面更大：FROM 已经带 JOIN 时，
        /// 一条没有 WHERE 的 UPDATE 会把<b>整条连接结果</b>对应的目标行全部改掉。
        /// </para>
        /// </summary>
        /// <returns>链自身。</returns>
        public MultiTableUpdateBuilder<TTarget> AllowAllRows()
        {
            _allowAllRows = true;
            return this;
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
        /// <b>OUTPUT / RETURNING</b>（联表 UPDATE，双参 = <c>inserted</c>, <c>deleted</c>）。
        /// <para>
        /// 与单表 <c>UpdateBuilder.Output</c> 完全同义，只是作用在联表形态上。
        /// SQL Server 的 <c>OUTPUT</c> 在联表 UPDATE 里的位置极讲究 ——
        /// 必须夹在 <c>SET</c> 与 <c>FROM</c> 之间（<c>UPDATE o SET … OUTPUT INSERTED.id FROM …</c>），
        /// 位置错一位就是语法错，故这里复用同一个 <see cref="UpdateNode.Output"/> 通道。
        /// </para>
        /// <para>
        /// 能力门禁与单表一致：MySQL / Oracle 无 <c>OUTPUT</c>/<c>RETURNING</c>，构建期抛。
        /// </para>
        /// </summary>
        public OutputQuery<TResult> Output<TResult>(Expression<Func<TTarget, TTarget, TResult>> projection)
        {
            if (projection == null)
            {
                throw new ArgumentNullException("projection");
            }

            OutputCapabilityGuard.EnsureOutputSupported(_context.Dialect, "UPDATE");

            OutputParseResult parsed = OutputProjectionParser.Parse(projection, _targetTable, false);
            UpdateNode node = BuildNode();
            node.Output = parsed.Columns;

            return new OutputQuery<TResult>(
                _context, node, parsed.ResultProperties, parsed.Constructor, parsed.ConstructorParameters);
        }

        /// <summary>执行并返回影响行数。</summary>
        public int Execute()
        {
            // ★ B25 / D312：操作级 AOP 作用域（与单表 Update / Delete 一致）。
            //   口径收窄（重要）：多表 DML 通常只有**一条**语句，而 `Aop` 在
            //   `snapshot.Count <= 1` 时**不发**操作级事件 —— 所以本条补的不是「OperationExecuted 会发」，
            //   而是**命令级事件的 OperationId / StatementIndex**（`AopDbCommand` 只在
            //   `CurrentScope != null` 时才 AttachToOperation）。
            //   审计侧按 OperationId 聚合、以及 D288 的「这条走了哪台」标记，都依赖它。
            using (_context.Aop.BeginOperation(SqlStatementKind.Update))
            {
                RenderedSql rendered = Render();

                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Update))
                {
                    return command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>异步执行并返回影响行数（主计划 §4.18）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞调用线程 —— 其驱动把 <c>*Async</c> 实现成「同步执行 + 已完成 Task」。详见 <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。</remarks>
        public async Task<int> ExecuteAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // ★ B25 / D312：与同步版同一处包裹（异步是独立实现，两处都得挂）。
            using (_context.Aop.BeginOperation(SqlStatementKind.Update))
            {
                RenderedSql rendered = Render();

                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Update))
                {
                    return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private readonly TableSlot _targetSlot;

        /// <summary>
        /// 目标表的 FROM 节点（DML 的「写目标」）。
        /// <para>
        /// 走表位的 schema/表名解析：临时表的 schema 是<b>覆盖过的</b>（SQL Server 为 null、MySQL 为库名），
        /// 直接用实体 schema 会渲染成 <c>[dbo].[#hot]</c> / <c>`dbo`.`#hot`</c>，运行期报表不存在。
        /// </para>
        /// </summary>
        private FromNode TargetFromNode()
        {
            // ★ B55 / D328：<b>CTE 目标位必须渲染 CTE 名，不能落到物理表名</b>。
            //   此前这里是手搓的 `new FromNode(schema, tableName, alias)`，绕过了
            //   `FromNode.ForSlot` 的 CTE 分支 ⇒ `ResolvePhysicalName(_targetTable)` 返回
            //   `_targetTable.TableName`，而 CTE 位的 `_targetTable` 是
            //   `TableInfo.ForProjection(...)`，其 TableName 是 **CLR 类型名**。
            //   后果：SQL Server（唯一支持 CTE 作写目标的方言）上渲染出
            //   `UPDATE [OrderSummary] …` 而不是 `UPDATE [c] …` —— 报「对象不存在」，
            //   更糟的是若库里恰有同名实体表，会**静默改错表**。
            if (_targetSlot != null && _targetSlot.IsCte)
            {
                return new FromNode(_targetSlot.CteName, _targetAlias);
            }

            FromNode node = new FromNode(
                _targetSlot != null ? _targetSlot.ResolveSchema(_targetTable) : _targetTable.Schema,
                _targetSlot != null ? _targetSlot.ResolvePhysicalName(_targetTable) : _targetTable.TableName,
                _targetAlias);

            // 显式物理表名（db.Table(名)）：失效临时表名的唯一例外，见 FromNode.ExplicitPhysicalName。
            if (_targetSlot != null && _targetSlot.DeclaresPhysicalName)
            {
                node.ExplicitPhysicalName = _targetSlot.PhysicalName;
            }

            return node;
        }

        private UpdateNode BuildNode()
        {
            if (_set.Count == 0)
            {
                throw new InvalidOperationException("多表 Update 需要至少一个 Set。");
            }

            // 行范围门禁：没有 Where 的多表 UPDATE 会改掉整条连接结果对应的行（见 DmlRowScopeGuard）。
            DmlRowScopeGuard.RequireExplicitScope(
                "UPDATE", _where != null, _allowAllRows, false, _context.Dialect.Name);

            // 关联校验（档位 2）：目标表至少与某一张其他表存在跨表关联谓词。
            EnsureCrossTablePredicate(_targetAlias, _where, _from);

            UpdateNode node = new UpdateNode(
                TargetFromNode(),
                _set,
                _where);
            node.From = _from;

            // 定义区随源表位带入（V29 §5.2）：多表链的源表位可能带 CTE（ctes["X", "x"]），
            // 而定义挂在**转向前的 SelectNode.With** 上 —— 不搬到 DML 语句节点就会渲染出
            // 「引用了 CTE 却没有 WITH」的错 SQL（静默产错，必须先消灭）。
            if (_with != null)
            {
                for (int i = 0; i < _with.Count; i++)
                {
                    node.With.Add(_with[i]);
                }
            }

            return node;
        }

        private RenderedSql Render()
        {
            UpdateNode node = BuildNode();

            return StatementCompiler.Compile(
                _context, node, null, "多表 Update/Delete 渲染", StatementCompiler.GuardSet.CteOnly);
        }

        /// <summary>
        /// 把多参数 lambda 翻译为 SqlNode（参数名 = 别名），并校验
        /// 「第 i 个参数名解析出的表」=== 「第 i 个泛型实参」（V-A 单轨校验）。
        /// </summary>
        private SqlNodeBase TranslateLambda(LambdaExpression lambda, Type[] expectedTypes)
        {
            IList<SourceBinding> bindings = BuildBindings(lambda.Parameters, expectedTypes, "Where");
            SqlExpressionTranslator translator = new SqlExpressionTranslator(bindings, _parameters, _context.Dialect);
            return translator.TranslatePredicate(lambda.Body);
        }

        private IList<SourceBinding> BuildBindings(IList<ParameterExpression> parameters, Type[] expectedTypes, string operation)
        {
            List<SourceBinding> bindings = new List<SourceBinding>(parameters.Count);
            for (int i = 0; i < parameters.Count; i++)
            {
                ParameterExpression parameter = parameters[i];
                int index = IndexOfAlias(parameter.Name);
                if (index < 0)
                {
                    throw new NotSupportedException(
                        operation + " 的 lambda 参数 " + parameter.Name + " 不在当前 From 的别名空间里（["
                        + string.Join(", ", _aliases) + "]）。"
                        + "多表查询的 lambda 参数名必须与 From(…) 声明的别名一致。",
                        "别名空间",
                        _context.Dialect.Name,
                        null);
                }

                // V-A：第 i 个形参名解析出的表，必须 === 第 i 个泛型实参。
                if (expectedTypes != null && i < expectedTypes.Length
                    && _tables[index].EntityType != expectedTypes[i])
                {
                    throw new NotSupportedException(
                        operation + " 的第 " + (i + 1) + " 个泛型实参写的是 " + expectedTypes[i].Name
                        + "，而第 " + (i + 1) + " 个参数 \"" + parameter.Name + "\" 对应的别名声明的是 "
                        + _tables[index].EntityType.Name + "。泛型实参按位置给类型、参数名给别名，两者必须指向同一张表。",
                        "别名空间",
                        _context.Dialect.Name,
                        null);
                }

                bindings.Add(new SourceBinding(parameter.Name, _tables[index], _aliases[index]));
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

        /// <summary>
        /// 关联校验（档位 2，SQL Server 标准）：目标表至少与某一张其他表存在跨表关联谓词。
        /// 扫描 Where 与 Join ON 合并后的条件树，找「两侧列分属两张不同表」的比较节点。
        /// </summary>
        private static void EnsureCrossTablePredicate(string targetAlias, SqlNodeBase where, FromNode from)
        {
            bool found = HasCrossTablePredicate(where, targetAlias);
            if (found)
            {
                return;
            }

            for (int i = 0; i < from.Joins.Count; i++)
            {
                if (HasCrossTablePredicate(from.Joins[i].On, targetAlias))
                {
                    return;
                }
            }

            throw new NotSupportedException(
                "多表 UPDATE 的目标表 " + targetAlias + " 未与任何其他表建立关联。"
                + "多表 UPDATE 必须至少存在一个跨表关联谓词（如 o.Id == d.OrderId），"
                + "否则会退化成危险的笛卡尔积交叉更新。请补上 Join 或在 Where 里写跨表关联条件。",
                "多表 UPDATE 关联校验",
                null,
                null);
        }

        /// <summary>
        /// 跨表关联判据 —— 逻辑在 <see cref="CrossTablePredicateGuard"/>（B26 / D313 收口）。
        /// <para>此处只转发：此前 UPDATE / DELETE 两侧各有一份相同实现。</para>
        /// </summary>
        private static bool HasCrossTablePredicate(SqlNodeBase node, string targetAlias)
        {
            return CrossTablePredicateGuard.Has(node, targetAlias);
        }
    }

    /// <summary>
    /// 多表 DELETE 构建链（主计划 §5.3.2）。由 <c>db.From&lt;T1,…,Tn&gt;(…).Delete&lt;TTarget&gt;()</c> 转向产生。
    /// </summary>
    /// <typeparam name="TTarget">目标表类型（须在 From(…) 的表集合里恰好出现一次；自连接请用带别名的入口）。</typeparam>
    public sealed class MultiTableDeleteBuilder<TTarget> where TTarget : class
    {
        private readonly WaahDBLContext _context;
        private readonly TableInfo[] _tables;
        private readonly string[] _aliases;
        private readonly TableInfo _targetTable;
        private readonly string _targetAlias;
        private readonly FromNode _from;
        private readonly IList<CteNode> _with;
        private readonly ParameterCollector _parameters;
        private SqlNodeBase _where;

        /// <summary>
        /// 是否显式允许「没有 WHERE 的多表 DELETE」（<see cref="AllowAllRows"/>）。
        /// 默认 <c>false</c> ⇒ <see cref="DmlRowScopeGuard"/> 在构建期否决。
        /// </summary>
        private bool _allowAllRows;

        internal MultiTableDeleteBuilder(
            WaahDBLContext context,
            TableInfo[] tables,
            string[] aliases,
            TableSlot targetSlot,
            TableInfo targetTable,
            string targetAlias,
            FromNode from,
            SqlNodeBase where,
            ParameterCollector parameters,
            IList<CteNode> with)
        {
            _context = context;
            _tables = tables;
            _aliases = aliases;
            _targetSlot = targetSlot;
            _targetTable = targetTable;
            _targetAlias = targetAlias;
            _from = from;
            _where = where;
            _parameters = parameters;
            _with = with;
        }

        /// <summary>
        /// 追加 WHERE 条件（1 张表，参数名 = 表别名，多次调用按 AND 叠加）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1>(Expression<Func<T1, bool>> predicate)
            where T1 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1) });
        }

        /// <summary>
        /// 追加 WHERE 条件（2 参数 lambda，参数名 = 表别名，多次调用按 AND 叠加）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2>(Expression<Func<T1, T2, bool>> predicate)
            where T1 : class where T2 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2) });
        }

        /// <summary>
        /// 追加 WHERE 条件（3 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3>(Expression<Func<T1, T2, T3, bool>> predicate)
            where T1 : class where T2 : class where T3 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3) });
        }

        /// <summary>
        /// 追加 WHERE 条件（4 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4>(Expression<Func<T1, T2, T3, T4, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4) });
        }

        /// <summary>
        /// 追加 WHERE 条件（5 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5>(Expression<Func<T1, T2, T3, T4, T5, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5) });
        }

        /// <summary>
        /// 追加 WHERE 条件（6 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6>(Expression<Func<T1, T2, T3, T4, T5, T6, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6) });
        }

        /// <summary>
        /// 追加 WHERE 条件（7 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7) });
        }

        /// <summary>
        /// 追加 WHERE 条件（8 参数 lambda，与 From 的表数上限一致）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8) });
        }

        /// <summary>
        /// 追加 WHERE 条件（9 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9) });
        }

        /// <summary>
        /// 追加 WHERE 条件（10 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10) });
        }

        /// <summary>
        /// 追加 WHERE 条件（11 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11) });
        }

        /// <summary>
        /// 追加 WHERE 条件（12 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11), typeof(T12) });
        }

        /// <summary>
        /// 追加 WHERE 条件（13 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11), typeof(T12), typeof(T13) });
        }

        /// <summary>
        /// 追加 WHERE 条件（14 参数 lambda）。
        /// </summary>
        public MultiTableDeleteBuilder<TTarget> Where<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(Expression<Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, bool>> predicate)
            where T1 : class where T2 : class where T3 : class where T4 : class where T5 : class where T6 : class where T7 : class where T8 : class where T9 : class where T10 : class where T11 : class where T12 : class where T13 : class where T14 : class
        {
            return WhereCore(predicate, new Type[] { typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9), typeof(T10), typeof(T11), typeof(T12), typeof(T13), typeof(T14) });
        }

        private MultiTableDeleteBuilder<TTarget> WhereCore(LambdaExpression predicate, Type[] expectedTypes)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlNodeBase condition = TranslateLambda(predicate, expectedTypes);

            _where = _where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _where, condition);

            return this;
        }

        /// <summary>
        /// 显式声明「这一条多表 DELETE 就是作用于<b>所有命中的行</b>」。
        /// <para>
        /// 默认情况下没有 <c>.Where(...)</c> 的多表 DELETE 会在<b>构建期</b>抛
        /// （见 <c>DmlRowScopeGuard</c>）。多表形态的危险面更大：FROM 已经带 JOIN 时，
        /// 一条没有 WHERE 的 DELETE 会把<b>整条连接结果</b>对应的目标行全部删掉。
        /// </para>
        /// </summary>
        /// <returns>链自身。</returns>
        public MultiTableDeleteBuilder<TTarget> AllowAllRows()
        {
            _allowAllRows = true;
            return this;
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
        /// <b>OUTPUT / RETURNING</b>（联表 DELETE，单参 = <c>deleted</c> 伪表）。
        /// <para>
        /// 与单表 <c>DeleteBuilder.Output</c> 同义，作用在联表形态上
        /// （<c>DELETE o OUTPUT DELETED.id FROM …</c>）。
        /// </para>
        /// </summary>
        public OutputQuery<TResult> Output<TResult>(Expression<Func<TTarget, TResult>> projection)
        {
            if (projection == null)
            {
                throw new ArgumentNullException("projection");
            }

            OutputCapabilityGuard.EnsureOutputSupported(_context.Dialect, "DELETE");

            OutputParseResult parsed = OutputProjectionParser.Parse(projection, _targetTable, true);
            DeleteNode node = BuildNode();
            node.Output = parsed.Columns;

            return new OutputQuery<TResult>(
                _context, node, parsed.ResultProperties, parsed.Constructor, parsed.ConstructorParameters);
        }

        /// <summary>执行并返回影响行数。</summary>
        public int Execute()
        {
            // ★ B25 / D312：操作级 AOP 作用域（口径同多表 UPDATE：只补命令级 id/序号）。
            using (_context.Aop.BeginOperation(SqlStatementKind.Delete))
            {
                RenderedSql rendered = Render();

                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Delete))
                {
                    return command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>异步执行并返回影响行数（主计划 §4.18）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞调用线程 —— 其驱动把 <c>*Async</c> 实现成「同步执行 + 已完成 Task」。详见 <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。</remarks>
        public async Task<int> ExecuteAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // ★ B25 / D312：与同步版同一处包裹。
            using (_context.Aop.BeginOperation(SqlStatementKind.Delete))
            {
                RenderedSql rendered = Render();

                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Delete))
                {
                    return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private readonly TableSlot _targetSlot;

        /// <summary>目标表的 FROM 节点（理由见 <c>MultiTableUpdateBuilder.TargetFromNode</c>）。</summary>
        private FromNode TargetFromNode()
        {
            // ★ B55 / D328：<b>CTE 目标位必须渲染 CTE 名，不能落到物理表名</b>。
            //   此前这里是手搓的 `new FromNode(schema, tableName, alias)`，绕过了
            //   `FromNode.ForSlot` 的 CTE 分支 ⇒ `ResolvePhysicalName(_targetTable)` 返回
            //   `_targetTable.TableName`，而 CTE 位的 `_targetTable` 是
            //   `TableInfo.ForProjection(...)`，其 TableName 是 **CLR 类型名**。
            //   后果：SQL Server（唯一支持 CTE 作写目标的方言）上渲染出
            //   `UPDATE [OrderSummary] …` 而不是 `UPDATE [c] …` —— 报「对象不存在」，
            //   更糟的是若库里恰有同名实体表，会**静默改错表**。
            if (_targetSlot != null && _targetSlot.IsCte)
            {
                return new FromNode(_targetSlot.CteName, _targetAlias);
            }

            FromNode node = new FromNode(
                _targetSlot != null ? _targetSlot.ResolveSchema(_targetTable) : _targetTable.Schema,
                _targetSlot != null ? _targetSlot.ResolvePhysicalName(_targetTable) : _targetTable.TableName,
                _targetAlias);

            // 显式物理表名（db.Table(名)）：失效临时表名的唯一例外，见 FromNode.ExplicitPhysicalName。
            if (_targetSlot != null && _targetSlot.DeclaresPhysicalName)
            {
                node.ExplicitPhysicalName = _targetSlot.PhysicalName;
            }

            return node;
        }

        private DeleteNode BuildNode()
        {
            // 行范围门禁：没有 Where 的多表 DELETE 会删掉整条连接结果对应的行（见 DmlRowScopeGuard）。
            DmlRowScopeGuard.RequireExplicitScope(
                "DELETE", _where != null, _allowAllRows, false, _context.Dialect.Name);

            // 关联校验（档位 2）。
            EnsureCrossTablePredicate(_targetAlias, _where, _from);

            DeleteNode node = new DeleteNode(
                TargetFromNode(),
                _where);
            node.From = _from;

            // 定义区随源表位带入（V29 §5.2）：理由同 MultiTableUpdateBuilder.BuildNode。
            if (_with != null)
            {
                for (int i = 0; i < _with.Count; i++)
                {
                    node.With.Add(_with[i]);
                }
            }

            return node;
        }

        private RenderedSql Render()
        {
            DeleteNode node = BuildNode();

            return StatementCompiler.Compile(
                _context, node, null, "多表 Update/Delete 渲染", StatementCompiler.GuardSet.CteOnly);
        }

        /// <summary>
        /// 把多参数 lambda 翻译为 SqlNode（参数名 = 别名），并校验
        /// 「第 i 个参数名解析出的表」=== 「第 i 个泛型实参」（V-A 单轨校验）。
        /// </summary>
        private SqlNodeBase TranslateLambda(LambdaExpression lambda, Type[] expectedTypes)
        {
            IList<SourceBinding> bindings = BuildBindings(lambda.Parameters, expectedTypes, "Where");
            SqlExpressionTranslator translator = new SqlExpressionTranslator(bindings, _parameters, _context.Dialect);
            return translator.TranslatePredicate(lambda.Body);
        }

        private IList<SourceBinding> BuildBindings(IList<ParameterExpression> parameters, Type[] expectedTypes, string operation)
        {
            List<SourceBinding> bindings = new List<SourceBinding>(parameters.Count);
            for (int i = 0; i < parameters.Count; i++)
            {
                ParameterExpression parameter = parameters[i];
                int index = IndexOfAlias(parameter.Name);
                if (index < 0)
                {
                    throw new NotSupportedException(
                        operation + " 的 lambda 参数 " + parameter.Name + " 不在当前 From 的别名空间里（["
                        + string.Join(", ", _aliases) + "]）。"
                        + "多表查询的 lambda 参数名必须与 From(…) 声明的别名一致。",
                        "别名空间",
                        _context.Dialect.Name,
                        null);
                }

                // V-A：第 i 个形参名解析出的表，必须 === 第 i 个泛型实参。
                if (expectedTypes != null && i < expectedTypes.Length
                    && _tables[index].EntityType != expectedTypes[i])
                {
                    throw new NotSupportedException(
                        operation + " 的第 " + (i + 1) + " 个泛型实参写的是 " + expectedTypes[i].Name
                        + "，而第 " + (i + 1) + " 个参数 \"" + parameter.Name + "\" 对应的别名声明的是 "
                        + _tables[index].EntityType.Name + "。泛型实参按位置给类型、参数名给别名，两者必须指向同一张表。",
                        "别名空间",
                        _context.Dialect.Name,
                        null);
                }

                bindings.Add(new SourceBinding(parameter.Name, _tables[index], _aliases[index]));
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

        private static void EnsureCrossTablePredicate(string targetAlias, SqlNodeBase where, FromNode from)
        {
            bool found = HasCrossTablePredicate(where, targetAlias);
            if (found)
            {
                return;
            }

            for (int i = 0; i < from.Joins.Count; i++)
            {
                if (HasCrossTablePredicate(from.Joins[i].On, targetAlias))
                {
                    return;
                }
            }

            throw new NotSupportedException(
                "多表 DELETE 的目标表 " + targetAlias + " 未与任何其他表建立关联。"
                + "多表 DELETE 必须至少存在一个跨表关联谓词（如 o.Id == d.OrderId），"
                + "否则会退化成危险的笛卡尔积交叉删除。请补上 Join 或在 Where 里写跨表关联条件。",
                "多表 DELETE 关联校验",
                null,
                null);
        }

        /// <summary>
        /// 跨表关联判据 —— <b>逻辑在 <see cref="CrossTablePredicateGuard"/></b>（B26 / D313）。
        /// <para>
        /// 此处只转发。此前 UPDATE 侧与 DELETE 侧各有一份<b>完全相同</b>的实现，
        /// B26 修了 UPDATE 侧、DELETE 侧原封不动 —— 正是 P-01 的形状。
        /// </para>
        /// </summary>
        private static bool HasCrossTablePredicate(SqlNodeBase node, string targetAlias)
        {
            return CrossTablePredicateGuard.Has(node, targetAlias);
        }
    }
}
