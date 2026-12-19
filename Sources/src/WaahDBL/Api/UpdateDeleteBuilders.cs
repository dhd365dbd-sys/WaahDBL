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
    /// UPDATE 构建链（主计划 §5.2）。Set 支持常量值 + 自引用表达式两种重载。
    /// </summary>
    /// <typeparam name="T">实体类型。</typeparam>
    public sealed class UpdateBuilder<T> where T : class
    {
        private readonly WaahDBLContext _context;
        private readonly TableInfo _table;
        private readonly TableSlot _slot;
        private readonly ParameterCollector _parameters;
        private IList<SetAssignment> _set;
        private IList<ColumnInfo> _setColumns;
        private SqlNodeBase _where;
        private IList<T> _rows;

        /// <summary>
        /// 是否显式允许「没有 WHERE 的单语句 UPDATE」（<see cref="AllowAllRows"/>）。
        /// 默认 <c>false</c> ⇒ <see cref="DmlRowScopeGuard"/> 在构建期否决。
        /// </summary>
        private bool _allowAllRows;

        /// <summary>
        /// 从 Set / Where 的子查询里冒出来的 CTE 定义（见 <c>SqlExpressionTranslator.HoistedWith</c>）。
        /// <para>
        /// 构建节点时并入<b>语句级 WITH</b>：SQL Server 不接受子查询内 WITH（实测
        /// <c>Incorrect syntax near the keyword 'WITH'</c>），其余方言虽支持，但统一上提能让
        /// 五方言渲染形态一致、不随方言漂移。
        /// </para>
        /// </summary>
        private readonly List<CteNode> _hoistedWith = new List<CteNode>();
        private int _batchSize = 100;
        private DmlBulkStrategy _strategy = DmlBulkStrategy.Auto;
        private int _bulkThreshold = 1000;

        /// <summary>
        /// 目标表的显式别名（无表位或表位无别名时为 <c>null</c>）。
        /// <para>
        /// 传给翻译器作「相关子查询外层限定符」：有别名时用别名（与 <c>UPDATE d SET … FROM t AS d</c>
        /// 的渲染一致）；无别名时翻译器回落到<b>表名</b>（SQL 标准 <c>UPDATE t SET … WHERE t.col …</c>）。
        /// </para>
        /// </summary>
        private string SlotAlias
        {
            get { return _slot == null ? null : _slot.Alias; }
        }

        internal UpdateBuilder(WaahDBLContext context)
        {
            _context = context;
            _table = MetadataCache.Get(typeof(T));
            // ★ B54 / D328：只读视图不得作 UPDATE 目标。
            Dialect.ReadOnlyTargetGuard.EnsureWritable(_context.Dialect, _table, "UPDATE");
            _slot = null;
            _parameters = new ParameterCollector();
            _set = new List<SetAssignment>();
        }

        /// <summary>
        /// 表位构造（V29）：写目标由表位给出 —— 物理表（<c>db["t"]</c>）或 CTE（<c>ctes["X", "c"]</c>）。
        /// <para>
        /// 与无参构造的关系：无参构造沿用「<typeparamref name="T"/> 的 <c>[Table]</c> 决定表名」的旧语义
        /// （既有调用点依赖它）；表位构造则由<b>表位</b>决定表名，类型只负责列名映射。
        /// 两形态并存，旧路径在后续批次评估退役。
        /// </para>
        /// <para>
        /// CTE 表位在此做<b>构建期方言门禁</b>（<c>SupportsDmlOnCte</c>，仅 SQL Server）——
        /// 与锁 / OUTPUT / SAVEPOINT 三域一致，不把否决推迟到渲染期。
        /// </para>
        /// </summary>
        /// <param name="context">上下文。</param>
        /// <param name="slot">写目标表位。</param>
        internal UpdateBuilder(WaahDBLContext context, TableSlot slot)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            DmlCapabilityGuard.EnsureDmlTargetSupported(context.Dialect, slot, "UPDATE");

            _context = context;
            _slot = slot;
            _table = TableSlotResolver.Resolve(context, slot, typeof(T), "Update");
            _parameters = new ParameterCollector();
            _set = new List<SetAssignment>();
        }

        /// <summary>
        /// Set 常量值：<c>.Set(o =&gt; o.Status, "Paid")</c>。
        /// </summary>
        public UpdateBuilder<T> Set<TMember>(Expression<Func<T, TMember>> column, TMember value)
        {
            ColumnInfo info = ResolveColumn(column);

            // ★ D187：Oracle 没有空字符串（'' 即 NULL）—— 写成空串会静默变 NULL。
            EmptyStringWriteGuard.RequireValue(_context.Dialect, "更新", info.ColumnName, value);

            SetAssignment assignment = new SetAssignment(
                new ColumnNode(null, info.ColumnName),
                _parameters.Add(value, info));
            AddAssignment(info, assignment);
            return this;
        }

        /// <summary>
        /// Set 自引用表达式：<c>.Set(o =&gt; o.Amount, o =&gt; o.Amount - 10)</c>。
        /// </summary>
        public UpdateBuilder<T> Set<TMember>(Expression<Func<T, TMember>> column, Expression<Func<T, TMember>> valueExpression)
        {
            ColumnInfo info = ResolveColumn(column);
            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                _table, SlotAlias, _parameters, _context.Dialect, true);
            SqlNodeBase value = translator.Translate(valueExpression.Body);
            CteSet.MergeNodes(translator.HoistedWith, _hoistedWith);
            SetAssignment assignment = new SetAssignment(new ColumnNode(null, info.ColumnName), value);
            AddAssignment(info, assignment);
            return this;
        }

        /// <summary>
        /// Set 批量列声明：<c>.Set(o =&gt; o.Status)</c>，仅声明「要更新的列」，值从
        /// <see cref="Values(IEnumerable{T})"/> 的<b>每一行对象</b>读取（每行值可不同）。
        /// <para>
        /// 仅配合实体直传 <see cref="Values(T)"/> / <see cref="Values(IEnumerable{T})"/> 使用；
        /// 若随后走常规 <c>Where</c> 单语句更新，因无行对象可取值，会在执行期抛错。
        /// </para>
        /// </summary>
        public UpdateBuilder<T> Set<TMember>(Expression<Func<T, TMember>> column)
        {
            ColumnInfo info = ResolveColumn(column);
            // 批量列声明：值延迟到逐行渲染时从行对象读取。这里放一个占位（不会用于渲染）。
            SetAssignment assignment = new SetAssignment(
                new ColumnNode(null, info.ColumnName),
                null);
            AddAssignment(info, assignment);
            return this;
        }

        /// <summary>
        /// 把列<b>恢复为它的 DEFAULT 约束值</b>：<c>.SetDefault(o =&gt; o.Status)</c> →
        /// <c>SET "status" = DEFAULT</c>（D141）。
        /// <para>
        /// <b>为什么需要独立 API</b>：C# 侧没有任何值能表达「交给列的 DEFAULT」——
        /// 传 <c>null</c> 是「写成 NULL」、传 <c>0</c> / <c>""</c> 是「写成那个常量」，
        /// 三者与 <c>DEFAULT</c> 在库里的语义完全不同（尤其列有 <c>DEFAULT 7</c> 且 <c>NOT NULL</c> 时，
        /// 传 <c>null</c> 直接报约束冲突）。
        /// </para>
        /// <para>
        /// <b>也没有逃生舱可用</b>：<c>Sql.Raw&lt;T&gt;("DEFAULT")</c> 会给片段加一层括号，
        /// 产出 <c>SET col = (DEFAULT)</c> —— 真库实测只有 PostgreSQL 接受，其余四家全语法错。
        /// 所以这一项必须有真入口，而不是「差个便利方法」。
        /// </para>
        /// <para>
        /// <b>方言门禁</b>：SQLite 不支持（<c>near "DEFAULT": syntax error</c>），
        /// 由 <see cref="WaahDBL.Dialect.DefaultValueGuard"/> 在调用本方法时构建期否决并给出路。
        /// </para>
        /// </summary>
        /// <typeparam name="TMember">列类型。</typeparam>
        /// <param name="column">列选择器（<c>o.Col</c> 形态）。</param>
        /// <returns>自身（链式）。</returns>
        public UpdateBuilder<T> SetDefault<TMember>(Expression<Func<T, TMember>> column)
        {
            ColumnInfo info = ResolveColumn(column);

            // 构建期门禁：能力位为 false 的方言（SQLite）在这里就抛，不发任何 SQL。
            WaahDBL.Dialect.DefaultValueGuard.EnsureSetDefaultSupported(_context.Dialect, info.ColumnName);

            SetAssignment assignment = new SetAssignment(
                new ColumnNode(null, info.ColumnName),
                DefaultValueNode.Instance);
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
                    "UPDATE",
                    _context.Dialect.Name,
                    null);
            }

            ColumnInfo info = _table.FindColumn(member.Member.Name);
            if (info == null)
            {
                throw new NotSupportedException(
                    "实体 " + _table.EntityType.Name + " 上不存在属性 " + member.Member.Name + "。",
                    "UPDATE",
                    _context.Dialect.Name,
                    null);
            }

            return info;
        }

        private void AddAssignment(ColumnInfo info, SetAssignment assignment)
        {
            // 同一列被 Set 两次 → 抛（主计划 §5.2.1.1 构建期校验）。
            for (int i = 0; i < _set.Count; i++)
            {
                if (_set[i].Column.ColumnName == info.ColumnName)
                {
                    throw new InvalidOperationException(
                        "列 " + info.ColumnName + " 被 Set 了两次。请合并为一次赋值。");
                }
            }

            _set.Add(assignment);

            if (_setColumns == null)
            {
                _setColumns = new List<ColumnInfo>();
            }

            _setColumns.Add(info);
        }

        /// <summary>
        /// <b>实体直传批量 ≠ .Where</b>（V89 B0 的构建期否决）。
        /// <para>
        /// 批量路径（<c>_rows != null</c>）的 WHERE <b>只由主键构造</b>
        /// （<c>RenderChunk → BuildKeyPredicate</c>），从不读取 <c>_where</c>。
        /// 若放行「<c>.Where(o =&gt; o.Status == "Open").Values(list).Execute()</c>」，
        /// 用户会以为只改了 Open 的行，实际 list 里每一行都被按主键改写 ——
        /// 这是<b>静默越权写</b>，比抛异常危险得多。
        /// </para>
        /// <para>
        /// <b>为什么不选择「把 Where 合并进批量 WHERE」</b>：合并后的语义确实是
        /// <c>WHERE 主键 IN (…) AND 原条件</c>，但它要求 <c>_where</c> 里的参数编号与每个
        /// 分块新建的 <c>ParameterCollector</c>（从 <c>p0</c> 重新计数）对齐，否则同一条语句里
        /// 会出现两个 <c>p0</c>。对齐属于参数作用域重构（V89 P1），不在本轮止血范围内；
        /// 先否决 + 给替代方案，比给一个「看起来对、参数可能串位」的合并安全。
        /// </para>
        /// </summary>
        /// <summary>
        /// <b>实体直传批量 ≠ OUTPUT/RETURNING</b>（数据毁灭级守卫）。
        /// <para>
        /// 批量路径的 <c>WHERE</c> 只在 <c>RenderChunk</c> 里按主键拼装，而 <c>Output()</c>
        /// 走的 <c>BuildNode()</c> <b>不经过那里</b> —— 于是 <c>.Values(rows).Output(…)</c>
        /// 会渲染出<b>没有 WHERE</b> 的语句：<c>DELETE FROM "t" OUTPUT deleted.Id</c>，
        /// 传两行进去却删掉整张表。
        /// </para>
        /// <para>
        /// 这不是「功能未实现」，是<b>实现了一条意思不同的 SQL</b>，所以必须在构建期拦死，
        /// 绝不能留到运行期（那时表已经空了）。真正的支持要求 <c>OutputQuery</c> 支持
        /// 多块执行 + 结果聚合，属于独立改造，不在止血范围内。
        /// </para>
        /// </summary>
        /// <param name="operation">算子名（进报文）。</param>
        private void EnsureNoBulkOutputConflict(string operation)
        {
            if (_rows == null || _rows.Count == 0)
            {
                return;
            }

            // 报文用「删」还是「改」跟着算子走 —— 说「改动整张表」在 DELETE 上会让人以为只是改了几列。
            string verb = operation == "DELETE" ? "删除" : "改动";

            throw new NotSupportedException(
                operation + " 的实体直传批量（.Values(...)）不能与 .Output(...) 组合："
                + "批量路径的主键 WHERE 只存在于分块渲染里，Output 走的是单语句节点构造，"
                + "两者拼出来的是没有 WHERE 的语句 —— 也就是「只" + verb + "传入的那几行」"
                + "会变成「" + verb + "整张表」。本库宁可构建期否决，也不发一条意思不同的 SQL。"
                + "两条出路：① 用单语句形态显式带主键条件，"
                + "例：Where(o => ids.Contains(o.Id)) 后再 Output(...)；"
                + "② 不要 Output，改用 .Values(rows).Execute() 拿影响行数，需要行数据就按主键再查一次。",
                "批量 " + operation + " 与 OUTPUT",
                _context.Dialect.Name,
                null);
        }

        /// <param name="operation">算子名（进报文，便于定位是 Update 还是 Delete）。</param>
        private void EnsureNoBulkWhereConflict(string operation)
        {
            if (_rows == null || _rows.Count == 0 || _where == null)
            {
                return;
            }

            throw new NotSupportedException(
                operation + " 的实体直传批量（.Values(...)）不能与 .Where(...) 组合："
                + "批量路径的 WHERE 只由主键构造，额外的 Where 不会被渲染 —— "
                + "若放行，你会以为「只改动过滤命中的行」，实际却把传入集合里每一行都按主键改了。"
                + "两条出路：① 把过滤做在传入的集合上（只传该更新的行，"
                + "例：list.Where(o => o.Status == \"Open\")）；"
                + "② 放弃实体直传，用 Where(...).Set(...).Execute() 的单语句形态。",
                "批量 " + operation + " 与 Where",
                _context.Dialect.Name,
                null);
        }

        /// <summary>
        /// 追加 WHERE 条件（多次调用按 AND 叠加）。
        /// </summary>
        public UpdateBuilder<T> Where(Expression<Func<T, bool>> predicate)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                _table, SlotAlias, _parameters, _context.Dialect, true);
            SqlNodeBase condition = translator.TranslatePredicate(predicate.Body);
            CteSet.MergeNodes(translator.HoistedWith, _hoistedWith);

            _where = _where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _where, condition);

            EnsureNoBulkWhereConflict("Update");

            return this;
        }

        /// <summary>
        /// 显式声明「这一条 UPDATE 就是作用于<b>所有行</b>」。
        /// <para>
        /// 默认情况下没有 <c>.Where(...)</c> 的单语句 UPDATE 会在<b>构建期</b>抛
        /// （理由见 <c>DmlRowScopeGuard</c>：没有 WHERE 的 UPDATE 会真的改整张表，而且不报错）。
        /// 真要做全表更新时必须写这一个方法 —— 它的存在本身就是意图声明，
        /// 代码评审时一眼能看出「这里是有意改全部行」，而不是漏了 Where。
        /// </para>
        /// <para>
        /// ★ 只影响单语句路径（<c>Where(...).Set(...).Execute()</c>）；实体直传批量
        /// <c>.Values(rows)</c> 按主键定位，本来就不需要它。
        /// </para>
        /// </summary>
        /// <returns>链自身。</returns>
        public UpdateBuilder<T> AllowAllRows()
        {
            _allowAllRows = true;
            return this;
        }

        /// <summary>
        /// 单条记录的实体直传更新（V74）：按主键定位这一行，用已 <see cref="Set{TMember}(Expression{Func{T, TMember}}, TMember)"/>
        /// 声明的列做逐列赋值。等价于「主键 = 该实体主键值」的常规 UPDATE，但主键与值都从实体对象读取，
        /// 免去手写 <c>Where(o =&gt; o.Id == x)</c>。
        /// </summary>
        /// <param name="row">要更新的实体（主键列值用于定位，其余列值由 Set 声明决定）。</param>
        public UpdateBuilder<T> Values(T row)
        {
            if (row == null)
            {
                throw new ArgumentNullException("row");
            }

            if (_rows == null)
            {
                _rows = new List<T>();
            }

            _rows.Add(row);

            EnsureNoBulkWhereConflict("Update");

            return this;
        }

        /// <summary>
        /// 多条记录的实体直传更新（V74）：按主键逐行 UPDATE，多条时自动包在一层事务里
        /// （已有活动事务则复用，否则自开自提交、失败回滚），保证整批原子性。
        /// <para>
        /// 主键从实体元数据（<c>[Column(IsPrimary = true)]</c>）自动识别，无需显式指定；
        /// 无主键或主键值缺省时抛错，防止「定位不到行」的全表事故。
        /// </para>
        /// </summary>
        /// <param name="rows">要更新的实体集合（每行按主键定位）。</param>
        public UpdateBuilder<T> Values(IEnumerable<T> rows)
        {
            if (rows == null)
            {
                throw new ArgumentNullException("rows");
            }

            if (_rows == null)
            {
                _rows = new List<T>();
            }

            foreach (T row in rows)
            {
                if (row == null)
                {
                    throw new ArgumentException("批量 Update 的实体里不允许出现 null 元素。", "rows");
                }

                _rows.Add(row);
            }

            EnsureNoBulkWhereConflict("Update");

            return this;
        }

        /// <summary>
        /// 分块大小（仅对实体直传 <see cref="Values(IEnumerable{T})"/> 的批量执行生效，默认 100 行/块）。
        /// <para>
        /// 超过该值的行会按块合并成多条 UPDATE（每块一条 SQL：同值走 <c>WHERE 主键 IN</c>，
        /// 不同值走 <c>CASE</c>），避免单条 SQL 过长 / 参数过多；同时受<b>单条语句的参数上限</b>
        /// （<see cref="WaahDBL.Dialect.IStatementParameterLimitDialect"/>）硬约束，超限会自动再拆。
        /// <para>
        /// ⚠️ 是<b>语句上限</b>，不是 <see cref="IDialect.MaxInParameterCount"/>（那是 IN 列表元素上限）——
        /// 两者是不同约束，混用会过度切块（Oracle 1000 vs 65535、SQLite 999 vs 32766）。
        /// 方言未声明语句上限时视为不限制，只按本参数切块。
        /// </para>
        /// </para>
        /// </summary>
        public UpdateBuilder<T> BatchSize(int batchSize)
        {
            if (batchSize <= 0)
            {
                throw new ArgumentException("BatchSize 必须 > 0。", "batchSize");
            }

            _batchSize = batchSize;
            return this;
        }

        /// <summary>
        /// 批量实体直传（<see cref="Values(IEnumerable{T})"/>）的<b>内部通道选择策略</b>（V75，默认
        /// <see cref="DmlBulkStrategy.Auto"/>）。
        /// <para>
        /// <see cref="DmlBulkStrategy.Auto"/>：按 <see cref="BulkThreshold"/> 自动切换 ——
        /// 行数 &lt; 阈值走 L2（分块合并 SQL，零临时表开销），行数 ≥ 阈值且方言支持时走
        /// L3（临时表 + 单次 JOIN/MERGE，海量友好）；方言无 L3 通道则回退 L2。
        /// </para>
        /// <para>
        /// <see cref="DmlBulkStrategy.ForceChunked"/>：恒走 L2，永不尝试临时表。
        /// <see cref="DmlBulkStrategy.ForceTempTable"/>：恒走 L3，方言不支持则抛（不静默回退）。
        /// </para>
        /// </summary>
        public UpdateBuilder<T> BulkStrategy(DmlBulkStrategy strategy)
        {
            _strategy = strategy;
            return this;
        }

        /// <summary>
        /// 批量实体直传的<b>L2 ↔ L3 切换阈值</b>（默认 1000 行）。
        /// <para>
        /// 仅在 <see cref="DmlBulkStrategy.Auto"/> 下生效：行数达到该值且方言支持 L3 时，
        /// 从「分块合并 SQL（L2）」切换为「临时表 + 单次 JOIN/MERGE（L3）」。
        /// </para>
        /// </summary>
        public UpdateBuilder<T> BulkThreshold(int threshold)
        {
            if (threshold <= 0)
            {
                throw new ArgumentException("BulkThreshold 必须 > 0。", "threshold");
            }

            _bulkThreshold = threshold;
            return this;
        }

        /// <summary>
        /// 渲染完整产物：单行 SQL 加参数清单（不执行）。
        /// <para>
        /// <b>P31 起这是渲染的唯一出口</b>：单行 SQL 与参数清单一次交齐，
        /// 不再有只交付文本的方法（只要文本写 <c>ToRendered().Sql</c>）。
        /// </para>
        /// <para>
        /// 实体直传（<see cref="Values(T)"/> / <see cref="Values(IEnumerable{T})"/>）时只交付第一块的渲染。
        /// </para>
        /// </summary>
        /// <returns>SQL 文本与参数清单的二元组。</returns>
        public RenderedSql ToRendered()
        {
            // 调用过 Values 但为空集合：不发 SQL，返回空 SQL + 空参数集合（与 Execute 的「不发 SQL 返回 0」对齐）。
            if (_rows != null && _rows.Count == 0)
            {
                return new RenderedSql(string.Empty, new List<ParameterSpec>());
            }

            if (_rows != null && _rows.Count > 0)
            {
                if (_setColumns == null || _setColumns.Count == 0)
                {
                    throw new InvalidOperationException("Update 需要至少一个 Set。");
                }

                IList<ColumnInfo> keys = ResolvePrimaryKeys();
                return RenderChunk(0, ComputeChunkSize(0, keys.Count, _setColumns.Count), keys);
            }

            return Render();
        }

        /// <summary>
        /// OUTPUT/RETURNING（UPDATE 双参 = inserted, deleted，主计划 §5.4）。
        /// </summary>
        public OutputQuery<TResult> Output<TResult>(Expression<Func<T, T, TResult>> projection)
        {
            if (projection == null)
            {
                throw new ArgumentNullException("projection");
            }

            // V32 构建期门禁：MySQL / Oracle 没有 OUTPUT/RETURNING 语法。
            OutputCapabilityGuard.EnsureOutputSupported(_context.Dialect, "UPDATE");

            // ★ 同 DELETE：批量直传的主键 WHERE 不在 BuildNode() 里 —— 放行会渲染出
            //   「UPDATE t SET … OUTPUT …（无 WHERE，改全表）」。报文与 DELETE 共用一份。
            EnsureNoBulkOutputConflict("UPDATE");

            OutputParseResult parsed = OutputProjectionParser.Parse(projection, _table, false);
            UpdateNode node = BuildNode();
            node.Output = parsed.Columns;

            return new OutputQuery<TResult>(
                _context, node, parsed.ResultProperties, parsed.Constructor, parsed.ConstructorParameters);
        }

        /// <summary>
        /// 执行并返回影响行数。
        /// <para>
        /// 实体直传（<see cref="Values(IEnumerable{T})"/>）时按主键逐行 UPDATE，多条自动包一层事务
        /// （复用活动事务，否则自开自提交、失败回滚）；未用 <see cref="Values(IEnumerable{T})"/> 时
        /// 走常规的 <c>Where</c> 单语句 UPDATE。
        /// </para>
        /// </summary>
        public int Execute()
        {
            // 批量实体路径：按主键逐行更新（空集合内部早退返回 0）。
            if (_rows != null)
            {
                // 操作级 AOP：整批只发一次 OperationExecuted（无订阅者时 BeginOperation 返回 null，
                // using(null) 是安全的，零开销）。
                using (_context.Aop.BeginOperation(SqlStatementKind.Update))
                {
                    return ExecuteRows();
                }
            }

            RenderedSql rendered = Render();

            // ★ B34 / D316：<b>单语句分支也要有操作级作用域</b>。
            //   它发的不是 OperationExecuted（单条语句 <c>snapshot.Count &lt;= 1</c>，按设计不发），
            //   而是<b>命令级事件的 OperationId / StatementIndex</b> —— `AopDbCommand` 只在
            //   `CurrentScope != null` 时 AttachToOperation。审计侧按 id 聚合、D288 的「这条走了哪台」
            //   标记都依赖它。
            //   ★ 此前只有 `_rows != null` 的批量分支挂了作用域，单语句分支漏了 ——
            //   而多表 DML 的注释（D312）还写着「与单表 Update / Delete 一致」，属 P-09。
            using (_context.Aop.BeginOperation(SqlStatementKind.Update))
            {
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Update))
                {
                    return command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>异步执行并返回影响行数（主计划 §4.18）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞调用线程 —— 其驱动把 <c>*Async</c> 实现成「同步执行 + 已完成 Task」。详见 <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task<int> ExecuteAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // 批量实体路径：与同步版同策略（分块 / L3 + 自动事务），但执行真的异步（V89）。
            if (_rows != null)
            {
                using (_context.Aop.BeginOperation(SqlStatementKind.Update))
                {
                    return await ExecuteRowsAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            RenderedSql rendered = Render();

            // ★ B34 / D316：单语句分支同样要作用域（异步是独立实现，两处都得挂）。
            using (_context.Aop.BeginOperation(SqlStatementKind.Update))
            {
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Update))
                {
                    return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// 实体直传的多行更新核心：按主键定位更新；已有活动事务则复用，否则自开一层事务。
        /// <para>
        /// V75 起按 <see cref="DmlBulkStrategy"/> + <see cref="BulkThreshold"/> 裁决通道：
        /// 小批量走 L2 分块合并 SQL，海量走 L3 临时表 + 单次 JOIN/MERGE。
        /// </para>
        /// </summary>
        private int ExecuteRows()
        {
            if (_rows.Count == 0)
            {
                return 0;
            }

            if (_setColumns == null || _setColumns.Count == 0)
            {
                throw new InvalidOperationException("Update 需要至少一个 Set。");
            }

            IList<ColumnInfo> keys = ResolvePrimaryKeys();

            // V75：先在「无活动事务」这一前提下裁决通道，再把事务决策叠加上去。
            // 通道裁决只看策略/阈值/方言能力，事务状态单独处理（见下）。
            bool useTempTable = ShouldUseTempTable();

            // 已有活动事务：复用（调用方控制提交/回滚）。
            // ★ 隐式提交 DDL 方言（Oracle）在活动事务里走 L3 会破坏外层原子性 → 强制回退 L2。
            if (_context.GetOpenTransaction() != null)
            {
                if (useTempTable && StagingImplicitCommit())
                {
                    useTempTable = false;
                }

                return ExecuteRowsCore(keys, useTempTable);
            }

            // 无活动事务：
            // ★ 隐式提交 DDL 方言（Oracle）的 L3 不自开事务 —— 落目标是一条 MERGE/JOIN，
            //   自身原子；若自开事务，建临时表 DDL 会把它提交掉，等于白开。
            if (useTempTable && StagingImplicitCommit())
            {
                return ExecuteRowsCore(keys, true);
            }

            // 其余路径：自开一层事务，整批要么全成、要么全滚。
            using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
            {
                try
                {
                    int total = ExecuteRowsCore(keys, useTempTable);
                    tx.Commit();
                    return total;
                }
                catch
                {
                    // ★ 显式回滚（与异步版 ExecuteRowsAsync 逐条对齐）。
                    //   不多写这一层时，只靠 using → Dispose 尽力回滚：语义目前等价，
                    //   但"同一不变式两种写法"正是 AGENTS.md §1 点名防范的多出口漂移。
                    //   回滚失败不覆盖原始异常（D258）：Rollback 第一句是 EnsureNoOpenReader 守卫 ——
                    //   它抛的时候连回滚都没做，用户看到的会是「有读器开着，不能回滚」。
                    try
                    {
                        tx.Rollback();
                    }
                    catch
                    {
                    }

                    throw;
                }
            }
        }

        /// <summary>
        /// 实体直传的<b>异步</b>多行更新核心（V89）。事务决策与 <see cref="ExecuteRows"/> 逐条对应，
        /// 差别只在「真的异步」：分块用 <c>ExecuteNonQueryAsync</c>、事务用 <c>CommitAsync</c>/<c>RollbackAsync</c>。
        /// <para>
        /// <b>此前为什么退化</b>：<c>ExecuteAsync</c> 的批量分支直接 <c>return ExecuteRows();</c> ——
        /// 一个同步方法在 async 方法里完整跑完才返回 Task，<c>await</c> 时一个线程都没让出，
        /// 传进来的 <see cref="CancellationToken"/> 也完全无效（底层全是同步 API）。
        /// </para>
        /// </summary>
        private async Task<int> ExecuteRowsAsync(CancellationToken cancellationToken)
        {
            if (_rows.Count == 0)
            {
                return 0;
            }

            if (_setColumns == null || _setColumns.Count == 0)
            {
                throw new InvalidOperationException("Update 需要至少一个 Set。");
            }

            IList<ColumnInfo> keys = ResolvePrimaryKeys();
            bool useTempTable = ShouldUseTempTable();

            // 已有活动事务：复用（调用方控制提交/回滚），与同步版同规。
            if (_context.GetOpenTransaction() != null)
            {
                if (useTempTable && StagingImplicitCommit())
                {
                    useTempTable = false;
                }

                return await ExecuteRowsCoreAsync(keys, useTempTable, cancellationToken).ConfigureAwait(false);
            }

            // 隐式提交 DDL 方言的 L3 不自开事务（开了也会被 DDL 提交），与同步版同规。
            if (useTempTable && StagingImplicitCommit())
            {
                return await ExecuteRowsCoreAsync(keys, true, cancellationToken).ConfigureAwait(false);
            }

            using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
            {
                try
                {
                    int total = await ExecuteRowsCoreAsync(keys, useTempTable, cancellationToken).ConfigureAwait(false);
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return total;
                }
                catch
                {
                    // 回滚用 None：调用方已取消时也必须把事务收掉，否则活动事务状态会留给下一次调用。
                    try
                    {
                        await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 回滚失败不覆盖原始异常（D258）。RollbackAsync 第一句就是
                        // EnsureNoOpenReader 守卫 —— 它抛的时候连回滚都没做，
                        // 用户看到的会是「有读器开着，不能回滚」，真正成因被彻底丢掉。
                    }
                    throw;
                }
            }
        }

        /// <summary><see cref="ExecuteRowsCore"/> 的异步版（事务决策已由调用方完成）。</summary>
        private async Task<int> ExecuteRowsCoreAsync(
            IList<ColumnInfo> keys, bool useTempTable, CancellationToken cancellationToken)
        {
            // ★ D187：与同步版一致。
            EmptyStringWriteGuard.RequireRows(_context.Dialect, "批量更新", _setColumns, _rows);

            if (useTempTable)
            {
                // ★ E1：与同步版同一份审计投影（异步只改变「谁在等」，不改变「写什么」）。
                return await DmlBulkExecutor.UpdateViaStagingAsync(
                    _context, _table, _slot, keys, _setColumns, StagingRows(),
                    _strategy == DmlBulkStrategy.ForceTempTableLoadData, cancellationToken).ConfigureAwait(false);
            }

            int total = 0;
            int start = 0;
            while (start < _rows.Count)
            {
                // 分块是循环：取消只在块与块之间才有机会生效，故每块开始前显式检查一次。
                cancellationToken.ThrowIfCancellationRequested();

                int count = ComputeChunkSize(start, keys.Count, _setColumns.Count);
                RenderedSql rendered = RenderChunk(start, count, keys);
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Update))
                {
                    total += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                start += count;
            }

            return total;
        }

        /// <summary>
        /// L3（临时表）通道要的行：<b>值审计后的克隆</b>；无 <c>AuditValue</c> 订阅者时回落到裸实体。
        /// <para>
        /// <b>为什么必须克隆</b>：审计可以改写值（加密 / 脱敏 / 时间戳），而 staging 表的值来自
        /// <b>行对象的属性</b>，不是参数节点 —— 不改行就没地方落审计结果。
        /// 但 D124 明确「<b>不回写调用方实体</b>」（改用户的 POCO 是隐藏副作用），所以改的是克隆。
        /// </para>
        /// </summary>
        /// <returns>交给 <c>DmlBulkExecutor</c> 的行集合。</returns>
        private IList<object> StagingRows()
        {
            IList<object> audited = DmlAuditProjection.CloneWithAudit(
                _context, AopAuditKind.Update, _table, _slot, _setColumns, _rows);

            if (audited != null)
            {
                return audited;
            }

            List<object> entities = new List<object>(_rows.Count);
            for (int i = 0; i < _rows.Count; i++)
            {
                entities.Add(_rows[i]);
            }

            return entities;
        }

        private int ExecuteRowsCore(IList<ColumnInfo> keys, bool useTempTable)
        {
            // ★ D187：批量更新不经过单行 Set 的参数绑定（L2 分块渲染 / L3 灌 staging 各自成路），
            //   空串要在这里统一挡一次 —— L3 那条路本来就不产生参数节点。
            EmptyStringWriteGuard.RequireRows(_context.Dialect, "批量更新", _setColumns, _rows);

            // V75 通道裁决：L3（临时表）一次性，L2（分块）按块循环。
            if (useTempTable)
            {
                // ★ E1：L3 没有参数节点，值审计必须自己落到「交给通道的那批行」上
                //   （见 DmlAuditProjection）。无订阅者时返回 null ⇒ 回落到裸实体，零开销。
                return DmlBulkExecutor.UpdateViaStaging(_context, _table, _slot, keys, _setColumns, StagingRows(),
                    _strategy == DmlBulkStrategy.ForceTempTableLoadData);
            }

            int total = 0;
            int start = 0;
            while (start < _rows.Count)
            {
                int count = ComputeChunkSize(start, keys.Count, _setColumns.Count);
                RenderedSql rendered = RenderChunk(start, count, keys);
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Update))
                {
                    total += command.ExecuteNonQuery();
                }

                start += count;
            }

            return total;
        }

        /// <summary>该方言 L3 的「建临时表 DDL」是否隐式提交（仅 Oracle）。</summary>
        private bool StagingImplicitCommit()
        {
            // ForceTempTableLoadData 只在「灌数真的走驱动通道」时才隐式提交 ——
            // 判断依据是方言实现了 IStagingBulkLoadDialect（当前仅 MySQL，其 LOAD DATA 必然隐式提交）。
            // SS / PG / Oracle 不实现该接口 ⇒ 这条策略对它们等价于 ForceTempTable，
            // 仍走 BulkLoad（SqlBulkCopy / COPY / 数组绑定），**不**隐式提交，照常自开事务。
            if (_strategy == DmlBulkStrategy.ForceTempTableLoadData
                && _context.Dialect is IStagingBulkLoadDialect)
            {
                return true;
            }

            IUpdateDeleteBulkDialect bulkDialect = _context.Dialect as IUpdateDeleteBulkDialect;
            return bulkDialect != null && bulkDialect.StagingDdlImplicitCommit;
        }

        /// <summary>
        /// 裁决是否走 L3 临时表通道（V75），<b>不含事务状态判断</b>（事务由 <see cref="ExecuteRows"/> 叠加处理）。
        /// <para>
        /// <see cref="DmlBulkStrategy.ForceChunked"/> → 恒 false；
        /// <see cref="DmlBulkStrategy.ForceTempTable"/> → 恒 true（方言不支持时由执行器抛）；
        /// <see cref="DmlBulkStrategy.Auto"/> → 行数 ≥ 阈值 且 方言实现 L3 钩子。
        /// </para>
        /// </summary>
        private bool ShouldUseTempTable()
        {
            if (_strategy == DmlBulkStrategy.ForceChunked)
            {
                return false;
            }

            if (_strategy == DmlBulkStrategy.ForceTempTable
                || _strategy == DmlBulkStrategy.ForceTempTableLoadData)
            {
                return true;
            }

            if (_rows.Count < _bulkThreshold)
            {
                return false;
            }

            IUpdateDeleteBulkDialect bulkDialect = _context.Dialect as IUpdateDeleteBulkDialect;
            return bulkDialect != null;
        }

        /// <summary>
        /// 计算一块能容纳的行数：受 <see cref="_batchSize"/> 与方言参数上限双限。
        /// 单块参数数 ≈ 行数 ×（主键列数 × 2 + Set 列数），超过<b>单条语句的参数上限</b>
        /// （值 0 视为无上限）就按比例缩行。
        /// <para>
        /// ★ <b>必须用语句上限，不是 IN 列表上限</b>（P37）：<c>IDialect.MaxInParameterCount</c>
        /// 是「一个 <c>IN</c> 列表能装多少元素」（Oracle 1000），与「整条语句能带多少绑定参数」
        /// 是两个约束 —— 见 <see cref="WaahDBL.Dialect.IStatementParameterLimitDialect"/> 的逐条理由。
        /// 拿 IN 上限切分块在 Oracle 上会**过度切块**（1000 而不是 65535），
        /// SQLite 上同样（999 而不是 32766）；Insert / Upsert 早就是用语句上限，
        /// 只有 Update / Delete 这两处漏了。
        /// </para>
        /// </summary>
        private int ComputeChunkSize(int start, int keyCount, int setCount)
        {
            int remaining = _rows.Count - start;
            int maxRows = Math.Min(_batchSize, remaining);

            int maxParams = WaahDBL.Execution.ParameterCountBudget.StatementLimit(_context.Dialect);
            if (maxParams <= 0)
            {
                return maxRows;
            }

            // ★ 每行参数 = WHERE 的主键 + CASE 分支里的 WHEN 主键 + THEN 值 = 2×key + set。
            //   此前按 key + set 估，只在「整块同值」时正确；逐行不同值（CASE 分支，也是批量更新的
            //   常态）时低估算将近一半 —— 估算通过、执行期却被 EnsureParameterCountWithinStatement
            //   拒掉，报错点离真正的成因（分块大小）很远。SQLite（999 变量）最容易撞。
            //   宁可保守少装几行（多跑几条 SQL），也不要到执行期才炸。
            int paramsPerRow = (2 * keyCount) + setCount;
            if (paramsPerRow <= 0)
            {
                return maxRows;
            }

            int paramCapped = maxParams / paramsPerRow;
            if (paramCapped <= 0)
            {
                paramCapped = 1;
            }

            return Math.Min(maxRows, paramCapped);
        }

        /// <summary>解析主键列（实体直传定位用）；无主键时抛，防止全表更新事故。</summary>
        private IList<ColumnInfo> ResolvePrimaryKeys()
        {
            if (_table.PrimaryKeys == null || _table.PrimaryKeys.Count == 0)
            {
                throw new InvalidOperationException(
                    "实体 " + _table.EntityType.Name + " 未声明主键（[Column(IsPrimary = true)]）。"
                    + "多条记录更新按主键定位，无主键会退化成全表更新，故禁止。"
                    + "请改用带 .Where(...) 的常规 Update。");
            }

            return _table.PrimaryKeys;
        }

        /// <summary>渲染单行实体的 UPDATE：Set 列取值来自当前行对象，WHERE 按主键定位。</summary>
        /// <summary>
        /// 渲染一块（[start, start+count)）多行的 UPDATE，合并成一条 SQL：
        /// <list type="bullet">
        /// <item>主键定位：单主键 → <c>WHERE pk IN (...)</c>；复合主键 → <c>WHERE (a=.. AND b=..) OR ...</c>。</item>
        /// <item>Set 值：该块内所有行同值 → <c>SET c = @v</c>；不同值 → <c>SET c = CASE ... END</c>。</item>
        /// </list>
        /// </summary>
        private RenderedSql RenderChunk(int start, int count, IList<ColumnInfo> keys)
        {
            if (_setColumns == null || _setColumns.Count == 0)
            {
                throw new InvalidOperationException("Update 需要至少一个 Set。");
            }

            var parameters = new ParameterCollector();
            IList<SetAssignment> set = new List<SetAssignment>(_setColumns.Count);
            bool singleKey = keys.Count == 1;

            // ★ 值审计必须在这一步之前完成：判断「整块同值」用的必须是**审计后**的值。
            //   若在 AllSameValue 之后才改，审计给每行打了不同时间戳也不会被看见 ——
            //   语句会渲染成一条常量 SET，第 2..N 行静默拿到第 1 行的时间。
            object[][] audited = BuildAuditedCellValues(start, count);

            // ① SET 段：逐列判断「整块同值」→ 常量，否则 → CASE。
            for (int s = 0; s < _setColumns.Count; s++)
            {
                ColumnInfo column = _setColumns[s];
                SqlNodeBase value;

                if (AllSameValue(s, audited, start, count))
                {
                    value = parameters.Add(CellValue(audited, s, start, start, _rows[start], column), column);
                }
                else
                {
                    value = BuildCase(column, s, audited, keys, start, count, singleKey, parameters);
                }

                set.Add(new SetAssignment(new ColumnNode(null, column.ColumnName), value));
            }

            // ② WHERE 段：主键定位（IN 或 OR 拼接）。
            SqlNodeBase where = BuildKeyPredicate(keys, start, count, singleKey, parameters);

            UpdateNode node = _slot == null
                ? new UpdateNode(new FromNode(_table.Schema, _table.TableName, null), set, where)
                : new UpdateNode(
                    FromNode.ForSlot(_slot, _slot.ResolveSchema(_table), _slot.ResolvePhysicalName(_table), _slot.Alias),
                    set,
                    where);

            if (_slot != null)
            {
                CteSet.MergeInto(_slot.Set, node.With);
            }

            // 守卫从「仅 CTE 表位」放宽到「总是跑」：CteSet 对无引用的节点是 no-op，
            // 但它对「分块里漏搬 With」这类回归是唯一的报警点，不该有条件地跳过。
            return StatementCompiler.Compile(
                _context, node, null, "批量 Update/Delete 分块渲染", StatementCompiler.GuardSet.CteOnly);
        }

        /// <summary>
        /// <b>值审计</b>（实体直传批量）：把本块每行每列的 SET 值预先算出来，逐格回调
        /// <c>db.Aop.AuditValue</c>。
        /// <para>
        /// <b>为什么要先落成一个二维数组</b>：后续「整块同值判断」与「CASE 构建」都要用同一批值，
        /// 而审计<b>每格只能触发一次</b>（触发两次 = 日志里一条 UPDATE 出现两倍的行）。
        /// 预先算一遍既保证一致性，也让属性只读一次。
        /// </para>
        /// <para>无订阅者时返回 <c>null</c>（<see cref="CellValue"/> 据此回落到直接读属性，零开销）。</para>
        /// </summary>
        /// <param name="start">起始行（含）。</param>
        /// <param name="count">行数。</param>
        /// <returns>[行偏移][<c>_setColumns</c> 下标] 的值；无订阅者时 null。</returns>
        private object[][] BuildAuditedCellValues(int start, int count)
        {
            AuditValueBinder binder = AuditValueBinder.Create(_context, AopAuditKind.Update, _table, _slot);
            if (!binder.IsActive)
            {
                return null;
            }

            object[][] cells = new object[count][];
            for (int i = start; i < start + count; i++)
            {
                T row = _rows[i];
                object[] rowCells = new object[_setColumns.Count];
                for (int c = 0; c < _setColumns.Count; c++)
                {
                    ColumnInfo column = _setColumns[c];
                    rowCells[c] = binder.Apply(column, row, i, column.Property.GetValue(row, null));
                }

                cells[i - start] = rowCells;
            }

            return cells;
        }

        /// <summary>
        /// 取「第几行、第几列」的 SET 值：有审计缓冲就取缓冲，否则直接读实体属性。
        /// <para>一个方法收口两条路，避免「有审计/没审计」长成两套渲染逻辑（迟早漂移）。</para>
        /// </summary>
        /// <param name="audited">审计缓冲（可为 null）。</param>
        /// <param name="columnIndex"><c>_setColumns</c> 下标。</param>
        /// <param name="blockStart">本块起始行（缓冲用的是块内偏移）。</param>
        /// <param name="rowIndex">绝对行号。</param>
        /// <param name="row">该行实体。</param>
        /// <param name="column">列元数据。</param>
        /// <returns>该格的值。</returns>
        private object CellValue(
            object[][] audited, int columnIndex, int blockStart, int rowIndex, T row, ColumnInfo column)
        {
            if (audited == null)
            {
                return column.Property.GetValue(row, null);
            }

            return audited[rowIndex - blockStart][columnIndex];
        }

        /// <summary>判断一块内所有行的某列值是否完全相同（按<b>审计后</b>的值判断）。</summary>
        private bool AllSameValue(int columnIndex, object[][] audited, int start, int count)
        {
            ColumnInfo column = _setColumns[columnIndex];
            object first = CellValue(audited, columnIndex, start, start, _rows[start], column);
            for (int i = start + 1; i < start + count; i++)
            {
                object cur = CellValue(audited, columnIndex, start, i, _rows[i], column);
                if (!Equals(first, cur))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 构建 CASE 表达式：单主键 → 简单式 <c>CASE pk WHEN @k THEN @v … END</c>；
        /// 复合主键 → 搜索式 <c>CASE WHEN (a=@a AND b=@b) THEN @v … END</c>。ELSE 回填原列值，防 NULL 陷阱。
        /// </summary>
        private SqlNodeBase BuildCase(
            ColumnInfo column,
            int columnIndex,
            object[][] audited,
            IList<ColumnInfo> keys,
            int start,
            int count,
            bool singleKey,
            ParameterCollector parameters)
        {
            CaseNode caseNode = new CaseNode();
            if (singleKey)
            {
                caseNode.Operand = new ColumnNode(null, keys[0].ColumnName);
            }

            for (int i = start; i < start + count; i++)
            {
                T row = _rows[i];
                SqlNodeBase whenCond;
                if (singleKey)
                {
                    whenCond = parameters.Add(keys[0].Property.GetValue(row, null), keys[0]);
                }
                else
                {
                    whenCond = BuildCompositeKeyEquality(keys, row, parameters);
                }

                caseNode.Whens.Add(new CaseWhen(
                    whenCond,
                    parameters.Add(CellValue(audited, columnIndex, start, i, row, column), column)));
            }

            // ELSE 回填原列值，避免未命中行被置 NULL。
            caseNode.Else = new ColumnNode(null, column.ColumnName);

            return caseNode;
        }

        /// <summary>构建「(a=@a AND b=@b)」的复合主键等值条件（供 CASE 搜索式 WHEN 与 OR 定位共用）。</summary>
        private SqlNodeBase BuildCompositeKeyEquality(
            IList<ColumnInfo> keys,
            T row,
            ParameterCollector parameters)
        {
            SqlNodeBase cond = null;
            for (int i = 0; i < keys.Count; i++)
            {
                ColumnInfo key = keys[i];
                SqlNodeBase eq = new BinaryNode(
                    BinaryOperator.Equal,
                    new ColumnNode(null, key.ColumnName),
                    parameters.Add(key.Property.GetValue(row, null), key));

                cond = cond == null ? eq : new BinaryNode(BinaryOperator.And, cond, eq);
            }

            return cond;
        }

        /// <summary>
        /// 构建 WHERE 主键定位：单主键 → <c>pk IN (@k0, @k1, …)</c>；复合主键 → <c>(a=.. AND b=..) OR (…) OR …</c>。
        /// </summary>
        private SqlNodeBase BuildKeyPredicate(
            IList<ColumnInfo> keys,
            int start,
            int count,
            bool singleKey,
            ParameterCollector parameters)
        {
            if (singleKey)
            {
                IList<SqlNodeBase> values = new List<SqlNodeBase>(count);
                for (int i = start; i < start + count; i++)
                {
                    values.Add(parameters.Add(keys[0].Property.GetValue(_rows[i], null), keys[0]));
                }

                return new InNode(new ColumnNode(null, keys[0].ColumnName), values, false);
            }

            SqlNodeBase where = null;
            for (int i = start; i < start + count; i++)
            {
                SqlNodeBase rowCond = BuildCompositeKeyEquality(keys, _rows[i], parameters);
                where = where == null ? rowCond : new BinaryNode(BinaryOperator.Or, where, rowCond);
            }

            return where;
        }

        private UpdateNode BuildNode()
        {
            if (_set.Count == 0)
            {
                throw new InvalidOperationException("Update 需要至少一个 Set。");
            }

            // 行范围门禁：没有 Where 的 UPDATE 会真的改整张表，且不报错（见 DmlRowScopeGuard）。
            // ★ 放在 Set 检查之后：缺 Set 是更基础的错误，先报它。
            DmlRowScopeGuard.RequireExplicitScope(
                "UPDATE", _where != null, _allowAllRows, _rows != null, _context.Dialect.Name);

            // 守卫：单参 Set（批量列声明，值为 null 占位）只能配 Values(rows) 使用；
            // 走到常规 Where 路径说明用了单参 Set 却无行对象可取值。
            for (int i = 0; i < _set.Count; i++)
            {
                if (_set[i].Value == null)
                {
                    throw new InvalidOperationException(
                        "Set 只声明了列（.Set(o => o.X)）却未提供值，且未配合 .Values(rows) 使用。"
                        + "单参 Set 仅用于实体直传批量更新（.Values(rows)），值从每行对象读取；"
                        + "常规更新请用 .Set(o => o.X, 值) 或 .Set(o => o.X, o => o.X + 1)。");
                }
            }

            // 值审计必须在这里跑（而不是 .Set() 那一刻）：渲染前最后一刻改值，
            // 才能保证「不渲染就不触发」，且时间戳是真正要执行的那一刻。
            ApplyAuditToSet();

            if (_slot == null)
            {
                UpdateNode plainNode = new UpdateNode(
                    new FromNode(_table.Schema, _table.TableName, null),
                    _set,
                    _where);

                // Where / Set 的子查询里引用的 CTE（翻译期收进 _hoistedWith）→ 上提到语句级 WITH。
                CteSet.MergeNodes(_hoistedWith, plainNode.With);
                return plainNode;
            }

            // 表位形态：CTE 位 → FromNode(cteName, alias)；物理位 → 带别名的物理表引用。
            // 别名必须保留 —— SQL Server 的目标位写不了 `UPDATE t AS a`，只能写别名、真实表引用交给
            // 紧随其后的 FROM 段（见 SqlServerRenderer.RenderUpdate 的单表带别名分支）。
            UpdateNode slotNode = new UpdateNode(
                FromNode.ForSlot(_slot, _slot.ResolveSchema(_table), _slot.ResolvePhysicalName(_table), _slot.Alias),
                _set,
                _where);

            // 定义区随表位带入（V29 §5.2）：按名幂等并入语句 WITH。
            CteSet.MergeInto(_slot.Set, slotNode.With);
            // 子查询里引用的 CTE（翻译期收进 _hoistedWith）也一并上提。
            CteSet.MergeNodes(_hoistedWith, slotNode.With);

            return slotNode;
        }

        /// <summary>
        /// <b>值审计</b>（单语句 UPDATE）：逐条 <c>Set</c> 回调 <c>db.Aop.AuditValue</c>。
        /// <para>
        /// 两种情况分开处理：
        /// <list type="bullet">
        /// <item><b>常量值</b>（<c>Set(o =&gt; o.X, 1)</c>）→ 参数节点就地改值；</item>
        /// <item><b>表达式值</b>（<c>Set(o =&gt; o.X, o =&gt; o.X + 1)</c>）→ 事件里只报
        /// <c>IsComputed = true</c>（新值要数据库执行时才算得出来）。处理器<b>写了</b> NewValue
        /// 才把整个表达式换成一个常量参数 —— 这是「我要覆盖掉这条自增逻辑」的唯一表达方式。</item>
        /// </list>
        /// </para>
        /// </summary>
        private void ApplyAuditToSet()
        {
            AuditValueBinder binder = AuditValueBinder.Create(_context, AopAuditKind.Update, _table, _slot);
            if (!binder.IsActive)
            {
                return;
            }

            for (int i = 0; i < _set.Count; i++)
            {
                ColumnInfo column = _setColumns[i];

                ParamNode node = _set[i].Value as ParamNode;
                if (node != null)
                {
                    node.Value = binder.Apply(column, null, null, node.Value);
                    continue;
                }

                object replacement;
                if (binder.TryApplyComputed(column, null, null, out replacement))
                {
                    // 丢弃表达式、改用常量：新参数节点只被这条赋值引用，
                    // 原表达式里的参数节点不会出现在 SQL 里（渲染器只收集访问到的节点）。
                    _set[i] = new SetAssignment(_set[i].Column, _parameters.Add(replacement, column));
                }
            }
        }

        private RenderedSql Render()
        {
            UpdateNode node = BuildNode();

            return StatementCompiler.Compile(
                _context, node, null, "Update/Delete 渲染", StatementCompiler.GuardSet.CteOnly);
        }
    }

    /// <summary>
    /// DELETE 构建链（主计划 §5.3）。
    /// </summary>
    /// <typeparam name="T">实体类型。</typeparam>
    public sealed class DeleteBuilder<T> where T : class
    {
        private readonly WaahDBLContext _context;
        private readonly TableInfo _table;
        private readonly TableSlot _slot;
        private readonly ParameterCollector _parameters;
        private SqlNodeBase _where;
        private IList<T> _rows;

        /// <summary>
        /// 是否显式允许「没有 WHERE 的单语句 DELETE」（<see cref="AllowAllRows"/>）。
        /// 默认 <c>false</c> ⇒ <see cref="DmlRowScopeGuard"/> 在构建期否决。
        /// </summary>
        private bool _allowAllRows;

        /// <summary>
        /// 从 Set / Where 的子查询里冒出来的 CTE 定义（见 <c>SqlExpressionTranslator.HoistedWith</c>）。
        /// <para>
        /// 构建节点时并入<b>语句级 WITH</b>：SQL Server 不接受子查询内 WITH（实测
        /// <c>Incorrect syntax near the keyword 'WITH'</c>），其余方言虽支持，但统一上提能让
        /// 五方言渲染形态一致、不随方言漂移。
        /// </para>
        /// </summary>
        private readonly List<CteNode> _hoistedWith = new List<CteNode>();
        private int _batchSize = 100;
        private DmlBulkStrategy _strategy = DmlBulkStrategy.Auto;
        private int _bulkThreshold = 1000;

        /// <summary>
        /// 目标表的显式别名（无表位或表位无别名时为 <c>null</c>）。
        /// <para>
        /// 传给翻译器作「相关子查询外层限定符」：有别名时用别名（与 <c>DELETE d FROM t AS d</c>
        /// 的渲染一致）；无别名时翻译器回落到<b>表名</b>（SQL 标准 <c>DELETE FROM t WHERE t.col …</c>）。
        /// </para>
        /// </summary>
        private string SlotAlias
        {
            get { return _slot == null ? null : _slot.Alias; }
        }

        internal DeleteBuilder(WaahDBLContext context)
        {
            _context = context;
            _table = MetadataCache.Get(typeof(T));
            // ★ B54 / D328：只读视图不得作 DELETE 目标。
            Dialect.ReadOnlyTargetGuard.EnsureWritable(_context.Dialect, _table, "DELETE");
            _slot = null;
            _parameters = new ParameterCollector();
        }

        /// <summary>
        /// 表位构造（V29）：删除目标由表位给出 —— 物理表（<c>db["t"]</c>）或 CTE（<c>ctes["X", "c"]</c>）。
        /// <para>
        /// 语义与限制同 <see cref="UpdateBuilder{T}.UpdateBuilder(WaahDBLContext, TableSlot)"/>：
        /// 表位给表名 + 别名、类型给列名映射，CTE 作写目标<b>仅 SQL Server</b>（其余四家构建期抛）。
        /// </para>
        /// </summary>
        /// <param name="context">上下文。</param>
        /// <param name="slot">删除目标表位。</param>
        internal DeleteBuilder(WaahDBLContext context, TableSlot slot)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            DmlCapabilityGuard.EnsureDmlTargetSupported(context.Dialect, slot, "DELETE");

            _context = context;
            _slot = slot;
            _table = TableSlotResolver.Resolve(context, slot, typeof(T), "Delete");
            _parameters = new ParameterCollector();
        }

        /// <summary>
        /// <b>实体直传批量 ≠ .Where</b>（V89 B0 的构建期否决）。理由与 Update 版逐条相同：
        /// 批量路径的 WHERE 只由主键构造，<c>_where</c> 从未参与渲染 ⇒
        /// 放行就是「以为只删过滤命中的行，实际按主键删光整个集合」。
        /// </summary>
        /// <summary>
        /// <b>实体直传批量 ≠ OUTPUT/RETURNING</b>（数据毁灭级守卫）。
        /// <para>
        /// 批量路径的 <c>WHERE</c> 只在 <c>RenderChunk</c> 里按主键拼装，而 <c>Output()</c>
        /// 走的 <c>BuildNode()</c> <b>不经过那里</b> —— 于是 <c>.Values(rows).Output(…)</c>
        /// 会渲染出<b>没有 WHERE</b> 的语句：<c>DELETE FROM "t" OUTPUT deleted.Id</c>，
        /// 传两行进去却删掉整张表。
        /// </para>
        /// <para>
        /// 这不是「功能未实现」，是<b>实现了一条意思不同的 SQL</b>，所以必须在构建期拦死，
        /// 绝不能留到运行期（那时表已经空了）。真正的支持要求 <c>OutputQuery</c> 支持
        /// 多块执行 + 结果聚合，属于独立改造，不在止血范围内。
        /// </para>
        /// </summary>
        /// <param name="operation">算子名（进报文）。</param>
        private void EnsureNoBulkOutputConflict(string operation)
        {
            if (_rows == null || _rows.Count == 0)
            {
                return;
            }

            // 报文用「删」还是「改」跟着算子走 —— 说「改动整张表」在 DELETE 上会让人以为只是改了几列。
            string verb = operation == "DELETE" ? "删除" : "改动";

            throw new NotSupportedException(
                operation + " 的实体直传批量（.Values(...)）不能与 .Output(...) 组合："
                + "批量路径的主键 WHERE 只存在于分块渲染里，Output 走的是单语句节点构造，"
                + "两者拼出来的是没有 WHERE 的语句 —— 也就是「只" + verb + "传入的那几行」"
                + "会变成「" + verb + "整张表」。本库宁可构建期否决，也不发一条意思不同的 SQL。"
                + "两条出路：① 用单语句形态显式带主键条件，"
                + "例：Where(o => ids.Contains(o.Id)) 后再 Output(...)；"
                + "② 不要 Output，改用 .Values(rows).Execute() 拿影响行数，需要行数据就按主键再查一次。",
                "批量 " + operation + " 与 OUTPUT",
                _context.Dialect.Name,
                null);
        }

        /// <param name="operation">算子名（进报文）。</param>
        private void EnsureNoBulkWhereConflict(string operation)
        {
            if (_rows == null || _rows.Count == 0 || _where == null)
            {
                return;
            }

            throw new NotSupportedException(
                operation + " 的实体直传批量（.Values(...)）不能与 .Where(...) 组合："
                + "批量路径的 WHERE 只由主键构造，额外的 Where 不会被渲染 —— "
                + "若放行，你会以为「只删除过滤命中的行」，实际却把传入集合里每一行都按主键删了。"
                + "两条出路：① 把过滤做在传入的集合上（只传该删除的行）；"
                + "② 放弃实体直传，用 Where(...).Execute() 的单语句形态。",
                "批量 " + operation + " 与 Where",
                _context.Dialect.Name,
                null);
        }

        /// <summary>追加 WHERE 条件。</summary>
        public DeleteBuilder<T> Where(Expression<Func<T, bool>> predicate)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                _table, SlotAlias, _parameters, _context.Dialect, true);
            SqlNodeBase condition = translator.TranslatePredicate(predicate.Body);
            CteSet.MergeNodes(translator.HoistedWith, _hoistedWith);

            _where = _where == null
                ? condition
                : new BinaryNode(BinaryOperator.And, _where, condition);

            EnsureNoBulkWhereConflict("Delete");

            return this;
        }

        /// <summary>
        /// 显式声明「这一条 DELETE 就是作用于<b>所有行</b>」。
        /// <para>
        /// 默认情况下没有 <c>.Where(...)</c> 的单语句 DELETE 会在<b>构建期</b>抛
        /// （理由见 <c>DmlRowScopeGuard</c>：没有 WHERE 的 DELETE 会真的清空整张表，而且不报错）。
        /// 真要做全表删除时必须写这一个方法 —— 它的存在本身就是意图声明，
        /// 代码评审时一眼能看出「这里是有意删全部行」，而不是漏了 Where。
        /// </para>
        /// <para>
        /// ★ 只影响单语句路径（<c>Where(...).Execute()</c>）；实体直传批量
        /// <c>.Values(rows)</c> 按主键定位，本来就不需要它。
        /// </para>
        /// </summary>
        /// <returns>链自身。</returns>
        public DeleteBuilder<T> AllowAllRows()
        {
            _allowAllRows = true;
            return this;
        }

        /// <summary>
        /// 单条记录的实体直传删除（V74）：按主键定位这一行删除。
        /// </summary>
        /// <param name="row">要删除的实体（主键列值用于定位）。</param>
        public DeleteBuilder<T> Values(T row)
        {
            if (row == null)
            {
                throw new ArgumentNullException("row");
            }

            if (_rows == null)
            {
                _rows = new List<T>();
            }

            _rows.Add(row);

            EnsureNoBulkWhereConflict("Delete");

            return this;
        }

        /// <summary>
        /// 多条记录的实体直传删除（V74）：按主键逐行 DELETE，多条时自动包在一层事务里
        /// （已有活动事务则复用，否则自开自提交、失败回滚），保证整批原子性。
        /// <para>
        /// 主键从实体元数据自动识别；无主键时抛错，防止「定位不到行」的全表删除事故。
        /// </para>
        /// </summary>
        /// <param name="rows">要删除的实体集合（每行按主键定位）。</param>
        public DeleteBuilder<T> Values(IEnumerable<T> rows)
        {
            if (rows == null)
            {
                throw new ArgumentNullException("rows");
            }

            if (_rows == null)
            {
                _rows = new List<T>();
            }

            foreach (T row in rows)
            {
                if (row == null)
                {
                    throw new ArgumentException("批量 Delete 的实体里不允许出现 null 元素。", "rows");
                }

                _rows.Add(row);
            }

            EnsureNoBulkWhereConflict("Delete");

            return this;
        }

        /// <summary>
        /// 分块大小（仅对实体直传 <see cref="Values(IEnumerable{T})"/> 的批量执行生效，默认 100 行/块）。
        /// <para>
        /// 超过该值的行会按块合并成多条 DELETE（每块一条：单主键 <c>WHERE pk IN (...)</c>、
        /// 复合主键 <c>WHERE (a=.. AND b=..) OR ...</c>），同时受<b>单条语句的参数上限</b>
        /// （<see cref="WaahDBL.Dialect.IStatementParameterLimitDialect"/>）硬约束，超限会自动再拆。
        /// <para>
        /// ⚠️ 同 <c>UpdateBuilder.BatchSize</c>：是语句上限，不是 IN 列表上限
        /// （<see cref="IDialect.MaxInParameterCount"/>）。
        /// </para>
        /// </para>
        /// </summary>
        public DeleteBuilder<T> BatchSize(int batchSize)
        {
            if (batchSize <= 0)
            {
                throw new ArgumentException("BatchSize 必须 > 0。", "batchSize");
            }

            _batchSize = batchSize;
            return this;
        }

        /// <summary>
        /// 批量实体直传（<see cref="Values(IEnumerable{T})"/>）的<b>内部通道选择策略</b>（V75，默认
        /// <see cref="DmlBulkStrategy.Auto"/>）。语义与 <see cref="UpdateBuilder{T}.BulkStrategy"/> 一致。
        /// </summary>
        public DeleteBuilder<T> BulkStrategy(DmlBulkStrategy strategy)
        {
            _strategy = strategy;
            return this;
        }

        /// <summary>
        /// 批量实体直传的<b>L2 ↔ L3 切换阈值</b>（默认 1000 行）。语义与
        /// <see cref="UpdateBuilder{T}.BulkThreshold"/> 一致。
        /// </summary>
        public DeleteBuilder<T> BulkThreshold(int threshold)
        {
            if (threshold <= 0)
            {
                throw new ArgumentException("BulkThreshold 必须 > 0。", "threshold");
            }

            _bulkThreshold = threshold;
            return this;
        }

        /// <summary>
        /// 渲染完整产物：单行 SQL 加参数清单（不执行）。
        /// <para>
        /// <b>P31 起这是渲染的唯一出口</b>：单行 SQL 与参数清单一次交齐，
        /// 不再有只交付文本的方法（只要文本写 <c>ToRendered().Sql</c>）。
        /// </para>
        /// <para>
        /// 实体直传（<see cref="Values(T)"/> / <see cref="Values(IEnumerable{T})"/>）时只交付第一块的渲染。
        /// </para>
        /// </summary>
        /// <returns>SQL 文本与参数清单的二元组。</returns>
        public RenderedSql ToRendered()
        {
            // 调用过 Values 但为空集合：不发 SQL，返回空 SQL + 空参数集合（与 Execute 的「不发 SQL 返回 0」对齐）。
            if (_rows != null && _rows.Count == 0)
            {
                return new RenderedSql(string.Empty, new List<ParameterSpec>());
            }

            if (_rows != null && _rows.Count > 0)
            {
                IList<ColumnInfo> keys = ResolvePrimaryKeys();
                return RenderChunk(0, ComputeChunkSize(0, keys.Count), keys);
            }

            return Render();
        }

        /// <summary>
        /// OUTPUT/RETURNING（DELETE 单参 = deleted，主计划 §5.4）。
        /// </summary>
        public OutputQuery<TResult> Output<TResult>(Expression<Func<T, TResult>> projection)
        {
            if (projection == null)
            {
                throw new ArgumentNullException("projection");
            }

            // V32 构建期门禁：MySQL / Oracle 没有 OUTPUT/RETURNING 语法。
            OutputCapabilityGuard.EnsureOutputSupported(_context.Dialect, "DELETE");

            // ★ 数据毁灭级守卫（V89 B3 前哨）：实体直传批量 + OUTPUT 必须否决。
            //   批量路径的 WHERE 只在 RenderChunk 里按主键拼装，而下面 BuildNode() 不经过它 ——
            //   放行就是「传 2 行进来说删这 2 行，实际发出 DELETE FROM t OUTPUT …（无 WHERE，删全表）」。
            //   这不是「功能未实现」，是「实现了一条意思不同的 SQL」，所以必须在构建期拦死。
            EnsureNoBulkOutputConflict("DELETE");

            OutputParseResult parsed = OutputProjectionParser.Parse(projection, _table, true);
            DeleteNode node = BuildNode();
            node.Output = parsed.Columns;

            return new OutputQuery<TResult>(
                _context, node, parsed.ResultProperties, parsed.Constructor, parsed.ConstructorParameters);
        }

        /// <summary>
        /// 执行并返回影响行数。
        /// <para>
        /// 实体直传（<see cref="Values(IEnumerable{T})"/>）时按主键逐行 DELETE，多条自动包一层事务
        /// （复用活动事务，否则自开自提交、失败回滚）；未用 <see cref="Values(IEnumerable{T})"/> 时
        /// 走常规的 <c>Where</c> 单语句 DELETE。
        /// </para>
        /// </summary>
        public int Execute()
        {
            if (_rows != null)
            {
                using (_context.Aop.BeginOperation(SqlStatementKind.Delete))
                {
                    return ExecuteRows();
                }
            }

            RenderedSql rendered = Render();

            // ★ B34 / D316：单语句分支同样要作用域。
            using (_context.Aop.BeginOperation(SqlStatementKind.Delete))
            {
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Delete))
                {
                    return command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>异步执行并返回影响行数（主计划 §4.18）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞调用线程 —— 其驱动把 <c>*Async</c> 实现成「同步执行 + 已完成 Task」。详见 <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task<int> ExecuteAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // 批量实体路径：与同步版同策略（分块 / L3 + 自动事务），但执行真的异步（V89）。
            if (_rows != null)
            {
                using (_context.Aop.BeginOperation(SqlStatementKind.Delete))
                {
                    return await ExecuteRowsAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            RenderedSql rendered = Render();

            // ★ B34 / D316：单语句分支同样要作用域（异步独立实现）。
            using (_context.Aop.BeginOperation(SqlStatementKind.Delete))
            {
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Delete))
                {
                    return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// 实体直传的多行删除核心：按主键定位删除；已有活动事务则复用，否则自开一层事务。
        /// <para>
        /// V75 起按 <see cref="DmlBulkStrategy"/> + <see cref="BulkThreshold"/> 裁决通道：
        /// 小批量走 L2 分块合并 SQL，海量走 L3 临时表 + 单次 JOIN/MERGE。
        /// </para>
        /// </summary>
        private int ExecuteRows()
        {
            if (_rows.Count == 0)
            {
                return 0;
            }

            IList<ColumnInfo> keys = ResolvePrimaryKeys();

            // V75：先在「无活动事务」这一前提下裁决通道，再把事务决策叠加上去。
            // 通道裁决只看策略/阈值/方言能力，事务状态单独处理（见下）。
            bool useTempTable = ShouldUseTempTable();

            // 已有活动事务：复用（调用方控制提交/回滚）。
            // ★ 隐式提交 DDL 方言（Oracle）在活动事务里走 L3 会破坏外层原子性 → 强制回退 L2。
            if (_context.GetOpenTransaction() != null)
            {
                if (useTempTable && StagingImplicitCommit())
                {
                    useTempTable = false;
                }

                return ExecuteRowsCore(keys, useTempTable);
            }

            // 无活动事务：
            // ★ 隐式提交 DDL 方言（Oracle）的 L3 不自开事务 —— 落目标是一条 MERGE/JOIN，
            //   自身原子；若自开事务，建临时表 DDL 会把它提交掉，等于白开。
            if (useTempTable && StagingImplicitCommit())
            {
                return ExecuteRowsCore(keys, true);
            }

            // 其余路径：自开一层事务，整批要么全成、要么全滚。
            using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
            {
                try
                {
                    int total = ExecuteRowsCore(keys, useTempTable);
                    tx.Commit();
                    return total;
                }
                catch
                {
                    // ★ 显式回滚（与异步版 ExecuteRowsAsync 逐条对齐）。
                    //   不多写这一层时，只靠 using → Dispose 尽力回滚：语义目前等价，
                    //   但"同一不变式两种写法"正是 AGENTS.md §1 点名防范的多出口漂移。
                    //   回滚失败不覆盖原始异常（D258）：Rollback 第一句是 EnsureNoOpenReader 守卫 ——
                    //   它抛的时候连回滚都没做，用户看到的会是「有读器开着，不能回滚」。
                    try
                    {
                        tx.Rollback();
                    }
                    catch
                    {
                    }

                    throw;
                }
            }
        }

        /// <summary>
        /// 实体直传的<b>异步</b>多行删除核心（V89）。语义与 <see cref="ExecuteRows"/> 逐条对应，
        /// 差别只在「真的异步」：分块用 <c>ExecuteNonQueryAsync</c>、事务用 <c>CommitAsync</c>/<c>RollbackAsync</c>。
        /// </summary>
        private async Task<int> ExecuteRowsAsync(CancellationToken cancellationToken)
        {
            if (_rows.Count == 0)
            {
                return 0;
            }

            IList<ColumnInfo> keys = ResolvePrimaryKeys();
            bool useTempTable = ShouldUseTempTable();

            if (_context.GetOpenTransaction() != null)
            {
                if (useTempTable && StagingImplicitCommit())
                {
                    useTempTable = false;
                }

                return await ExecuteRowsCoreAsync(keys, useTempTable, cancellationToken).ConfigureAwait(false);
            }

            if (useTempTable && StagingImplicitCommit())
            {
                return await ExecuteRowsCoreAsync(keys, true, cancellationToken).ConfigureAwait(false);
            }

            using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
            {
                try
                {
                    int total = await ExecuteRowsCoreAsync(keys, useTempTable, cancellationToken).ConfigureAwait(false);
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return total;
                }
                catch
                {
                    try
                    {
                        await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 回滚失败不覆盖原始异常（D258）。RollbackAsync 第一句就是
                        // EnsureNoOpenReader 守卫 —— 它抛的时候连回滚都没做，
                        // 用户看到的会是「有读器开着，不能回滚」，真正成因被彻底丢掉。
                    }
                    throw;
                }
            }
        }

        /// <summary><see cref="ExecuteRowsCore"/> 的异步版（事务决策已由调用方完成）。</summary>
        private async Task<int> ExecuteRowsCoreAsync(
            IList<ColumnInfo> keys, bool useTempTable, CancellationToken cancellationToken)
        {
            if (useTempTable)
            {
                List<object> entities = new List<object>(_rows.Count);
                for (int i = 0; i < _rows.Count; i++)
                {
                    entities.Add(_rows[i]);
                }

                return await DmlBulkExecutor.DeleteViaStagingAsync(
                    _context, _table, _slot, keys, entities,
                    _strategy == DmlBulkStrategy.ForceTempTableLoadData, cancellationToken).ConfigureAwait(false);
            }

            int total = 0;
            int start = 0;
            while (start < _rows.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int count = ComputeChunkSize(start, keys.Count);
                RenderedSql rendered = RenderChunk(start, count, keys);
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Delete))
                {
                    total += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                start += count;
            }

            return total;
        }

        private int ExecuteRowsCore(IList<ColumnInfo> keys, bool useTempTable)
        {
            // V75 通道裁决：L3（临时表）一次性，L2（分块）按块循环。
            if (useTempTable)
            {
                List<object> entities = new List<object>(_rows.Count);
                for (int i = 0; i < _rows.Count; i++)
                {
                    entities.Add(_rows[i]);
                }

                return DmlBulkExecutor.DeleteViaStaging(_context, _table, _slot, keys, entities,
                    _strategy == DmlBulkStrategy.ForceTempTableLoadData);
            }

            int total = 0;
            int start = 0;
            while (start < _rows.Count)
            {
                int count = ComputeChunkSize(start, keys.Count);
                RenderedSql rendered = RenderChunk(start, count, keys);
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Delete))
                {
                    total += command.ExecuteNonQuery();
                }

                start += count;
            }

            return total;
        }

        /// <summary>
        /// 裁决是否走 L3 临时表通道（V75），<b>不含事务状态判断</b>（事务由 <see cref="ExecuteRows"/> 叠加处理）。
        /// <para>
        /// <see cref="DmlBulkStrategy.ForceChunked"/> → 恒 false；
        /// <see cref="DmlBulkStrategy.ForceTempTable"/> → 恒 true（方言不支持时由执行器抛）；
        /// <see cref="DmlBulkStrategy.Auto"/> → 行数 ≥ 阈值 且 方言实现 L3 钩子。
        /// </para>
        /// </summary>
        private bool ShouldUseTempTable()
        {
            if (_strategy == DmlBulkStrategy.ForceChunked)
            {
                return false;
            }

            if (_strategy == DmlBulkStrategy.ForceTempTable
                || _strategy == DmlBulkStrategy.ForceTempTableLoadData)
            {
                return true;
            }

            if (_rows.Count < _bulkThreshold)
            {
                return false;
            }

            IUpdateDeleteBulkDialect bulkDialect = _context.Dialect as IUpdateDeleteBulkDialect;
            return bulkDialect != null;
        }

        /// <summary>该方言 L3 的「建临时表 DDL」是否隐式提交（仅 Oracle）。</summary>
        private bool StagingImplicitCommit()
        {
            // ForceTempTableLoadData 只在「灌数真的走驱动通道」时才隐式提交 ——
            // 判断依据是方言实现了 IStagingBulkLoadDialect（当前仅 MySQL，其 LOAD DATA 必然隐式提交）。
            // SS / PG / Oracle 不实现该接口 ⇒ 这条策略对它们等价于 ForceTempTable，
            // 仍走 BulkLoad（SqlBulkCopy / COPY / 数组绑定），**不**隐式提交，照常自开事务。
            if (_strategy == DmlBulkStrategy.ForceTempTableLoadData
                && _context.Dialect is IStagingBulkLoadDialect)
            {
                return true;
            }

            IUpdateDeleteBulkDialect bulkDialect = _context.Dialect as IUpdateDeleteBulkDialect;
            return bulkDialect != null && bulkDialect.StagingDdlImplicitCommit;
        }

        /// <summary>
        /// 计算一块能容纳的行数：受 <see cref="_batchSize"/> 与方言参数上限双限。
        /// 单块参数数 ≈ 行数 × 主键列数，超过<b>单条语句的参数上限</b>
        /// （值 0 视为无上限）就按比例缩行。
        /// <para>
        /// ★ 同 Update 版：必须用语句上限而非 <c>IDialect.MaxInParameterCount</c>（IN 列表上限），
        /// 理由见 <see cref="WaahDBL.Dialect.IStatementParameterLimitDialect"/>。
        /// </para>
        /// </summary>
        private int ComputeChunkSize(int start, int keyCount)
        {
            int remaining = _rows.Count - start;
            int maxRows = Math.Min(_batchSize, remaining);

            int maxParams = WaahDBL.Execution.ParameterCountBudget.StatementLimit(_context.Dialect);
            if (maxParams <= 0)
            {
                return maxRows;
            }

            if (keyCount <= 0)
            {
                return maxRows;
            }

            int paramCapped = maxParams / keyCount;
            if (paramCapped <= 0)
            {
                paramCapped = 1;
            }

            return Math.Min(maxRows, paramCapped);
        }

        /// <summary>解析主键列（实体直传定位用）；无主键时抛，防止全表删除事故。</summary>
        private IList<ColumnInfo> ResolvePrimaryKeys()
        {
            if (_table.PrimaryKeys == null || _table.PrimaryKeys.Count == 0)
            {
                throw new InvalidOperationException(
                    "实体 " + _table.EntityType.Name + " 未声明主键（[Column(IsPrimary = true)]）。"
                    + "多条记录删除按主键定位，无主键会退化成全表删除，故禁止。"
                    + "请改用带 .Where(...) 的常规 Delete。");
            }

            return _table.PrimaryKeys;
        }

        /// <summary>
        /// 渲染一块（[start, start+count)）多行的 DELETE，合并成一条：
        /// 单主键 → <c>WHERE pk IN (...)</c>；复合主键 → <c>WHERE (a=.. AND b=..) OR ...</c>。
        /// </summary>
        private RenderedSql RenderChunk(int start, int count, IList<ColumnInfo> keys)
        {
            var parameters = new ParameterCollector();
            bool singleKey = keys.Count == 1;

            SqlNodeBase where;
            if (singleKey)
            {
                IList<SqlNodeBase> values = new List<SqlNodeBase>(count);
                for (int i = start; i < start + count; i++)
                {
                    values.Add(parameters.Add(keys[0].Property.GetValue(_rows[i], null), keys[0]));
                }

                where = new InNode(new ColumnNode(null, keys[0].ColumnName), values, false);
            }
            else
            {
                where = null;
                for (int i = start; i < start + count; i++)
                {
                    SqlNodeBase rowCond = null;
                    for (int k = 0; k < keys.Count; k++)
                    {
                        ColumnInfo key = keys[k];
                        SqlNodeBase eq = new BinaryNode(
                            BinaryOperator.Equal,
                            new ColumnNode(null, key.ColumnName),
                            parameters.Add(key.Property.GetValue(_rows[i], null), key));

                        rowCond = rowCond == null ? eq : new BinaryNode(BinaryOperator.And, rowCond, eq);
                    }

                    where = where == null ? rowCond : new BinaryNode(BinaryOperator.Or, where, rowCond);
                }
            }

            DeleteNode node = _slot == null
                ? new DeleteNode(new FromNode(_table.Schema, _table.TableName, null), where)
                : new DeleteNode(
                    FromNode.ForSlot(_slot, _slot.ResolveSchema(_table), _slot.ResolvePhysicalName(_table), _slot.Alias),
                    where);

            if (_slot != null)
            {
                CteSet.MergeInto(_slot.Set, node.With);
            }

            // 守卫从「仅 CTE 表位」放宽到「总是跑」：CteSet 对无引用的节点是 no-op，
            // 但它对「分块里漏搬 With」这类回归是唯一的报警点，不该有条件地跳过。
            return StatementCompiler.Compile(
                _context, node, null, "批量 Update/Delete 分块渲染", StatementCompiler.GuardSet.CteOnly);
        }

        private DeleteNode BuildNode()
        {
            // 行范围门禁：没有 Where 的 DELETE 会真的清空整张表，且不报错（见 DmlRowScopeGuard）。
            DmlRowScopeGuard.RequireExplicitScope(
                "DELETE", _where != null, _allowAllRows, _rows != null, _context.Dialect.Name);

            if (_slot == null)
            {
                DeleteNode plainNode = new DeleteNode(
                    new FromNode(_table.Schema, _table.TableName, null),
                    _where);

                // Where 的子查询里引用的 CTE（翻译期收进 _hoistedWith）→ 上提到语句级 WITH。
                CteSet.MergeNodes(_hoistedWith, plainNode.With);
                return plainNode;
            }

            // 表位形态：CTE 位 → FromNode(cteName, alias)；物理位 → 带别名的物理表引用。
            DeleteNode slotNode = new DeleteNode(
                FromNode.ForSlot(_slot, _slot.ResolveSchema(_table), _slot.ResolvePhysicalName(_table), _slot.Alias),
                _where);

            // 定义区随表位带入（V29 §5.2）：按名幂等并入语句 WITH。
            CteSet.MergeInto(_slot.Set, slotNode.With);
            // 子查询里引用的 CTE（翻译期收进 _hoistedWith）也一并上提。
            CteSet.MergeNodes(_hoistedWith, slotNode.With);

            return slotNode;
        }

        private RenderedSql Render()
        {
            DeleteNode node = BuildNode();

            return StatementCompiler.Compile(
                _context, node, null, "Update/Delete 渲染", StatementCompiler.GuardSet.CteOnly);
        }
    }
}
