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
    /// INSERT 构建链（主计划 §5.1）。<c>Columns</c> 声明列 → <c>Values</c> 给实体 → <c>Execute</c>。
    /// <para>
    /// <b>值只有实体直传一种来源</b>（D194）：<c>Values(T)</c> / <c>Values(IEnumerable&lt;T&gt;)</c>。
    /// 位置式 <c>Values(params object[])</c> 已删除 —— 它要在 <c>Columns</c> 与 <c>Values</c> 两处各写一遍列序，
    /// 写反了同类型值在运行期也不报错。
    /// </para>
    /// </summary>
    /// <typeparam name="T">实体类型。</typeparam>
    public sealed class InsertBuilder<T> where T : class
    {
        private readonly WaahDBLContext _context;
        private readonly TableInfo _table;
        private readonly TableSlot _slot;
        private readonly ParameterCollector _parameters;
        private IList<ColumnNode> _columns;

        /// <summary>
        /// 与 <see cref="_columns"/> <b>同序</b>的列元数据。
        /// <para>
        /// 存在的理由：<see cref="_columns"/> 里装的是<b>渲染用的列名</b>（<c>ColumnNode.ColumnName</c>），
        /// 而 <see cref="TableInfo.FindColumn"/> 是<b>按属性名</b>匹配的 —— 两者在
        /// <c>[Column(Name = …)]</c> 与属性名不同时并不相等（工厂里的常态）。
        /// 早期 <c>Values</c> 拿列名去调 <c>FindColumn</c>，于是<b>恒得 null</b>：
        /// 多行插入 NRE（解引用 <c>column.Property</c>）、单行插入静默丢 Length/Precision/Scale
        /// （<c>ParameterCollector.Add</c> 容忍 null 列元数据）。
        /// 故在此并列保存一份元数据，按<b>位置</b>对应，不再用列名反查。
        /// </para>
        /// </summary>
        private IList<ColumnInfo> _columnInfos;

        /// <summary>
        /// 列清单是否由 <see cref="ValuesRaw"/> 给出（D197）。
        /// 用来区分「ValuesRaw 自己的列」与「用户显式 Columns(...)」—— 两者互斥。
        /// </summary>
        private bool _columnsFromRaw;

        /// <summary>VALUES 原始值行的翻译器（无表绑定 ⇒ 值位引用列会构建期抛）。</summary>
        private SqlExpressionTranslator _rawTranslator;

        private IList<IList<SqlNodeBase>> _rows;
        private SelectNode _selectSource;

        /// <summary>
        /// 是否「插入一行全默认值」（<c>.DefaultValues()</c>，D141）。
        /// <para>
        /// 为 true 时 <see cref="_columns"/> / <see cref="_rows"/> 的形态<b>取决于方言</b>
        /// （见 <see cref="_defaultValuesForm"/>）：省略列的两类形态两者皆空、由节点的
        /// <c>DefaultValues</c> 标志让渲染器自己写语法；Oracle 必须逐列列出的形态则由构建器补齐。
        /// </para>
        /// </summary>
        private bool _defaultValues;

        /// <summary>该方言采用哪种「省略列」写法（由能力位 <c>InsertDefaultValuesForm</c> 决定）。</summary>
        private InsertDefaultValuesForm _defaultValuesForm;

        /// <summary>
        /// 是否「冲突即跳过」（<c>.IgnoreConflicts()</c>，D392）。
        /// 与 <see cref="_defaultValues"/> 互斥，且不允许与 <c>ExecuteBulk*</c> 同用（见入口守卫）。
        /// </summary>
        private bool _ignoreConflicts;

        /// <summary>
        /// 实体引用（仅 <c>Values(IEnumerable&lt;T&gt;)</c> 批量路径填充），供驱动专有 bulk 通道
        /// （<see cref="ExecuteBulk"/>）读取原始实体。与 <c>_rows</c>（已物化的参数节点）并存：
        /// 前者给 SqlBulkCopy/COPY 等驱动 API 用，后者给常规 SQL 渲染用。
        /// </summary>
        private List<T> _entities;

        /// <summary>
        /// 分块大小（批量 <c>Values(IEnumerable&lt;T&gt;)</c> 执行时按此分块，默认 1000）。
        /// <para>
        /// 单行 <c>Values(T)</c> / <c>INSERT INTO SELECT</c> 不受分块影响。
        /// </para>
        /// </summary>
        private int _batchSize = 1000;

        /// <summary>
        /// 顶层 WITH 累积容器 —— 本 INSERT 语句<b>唯一</b>的 WITH 载体（V22）。
        /// 插入源自带的 WITH 一律被 hoisting 提升到这里，源上不再残留。
        /// </summary>
        private readonly CteSet _with;

        internal InsertBuilder(WaahDBLContext context)
        {
            _context = context;
            _table = MetadataCache.Get(typeof(T));
            // ★ B54 / D328：只读视图（[Table(ReadOnly = true)]）不得作 DML 目标 —— 构建期抛。
            WaahDBL.Dialect.ReadOnlyTargetGuard.EnsureWritable(_context.Dialect, _table, "INSERT");
            _slot = null;
            _parameters = new ParameterCollector();
            _rows = new List<IList<SqlNodeBase>>();
            _with = CteSet.Empty();
        }

        /// <summary>
        /// 表位构造（V78 分表）：插入目标由表位给出 —— 物理表（<c>db["t"]</c>）或
        /// 带物理表名覆盖的分表位（<c>db.Table("order_202601")</c>）。
        /// <para>
        /// 与无参构造的关系：无参构造沿用「<typeparamref name="T"/> 的 <c>[Table]</c> 决定表名」的旧语义；
        /// 表位构造则由<b>表位</b>决定表名，类型只负责列名映射。分表插入由此成立 ——
        /// 往 <c>db.Table("order_202601")</c> 插入时列结构仍从 <typeparamref name="T"/> 取，只换目标表名。
        /// </para>
        /// </summary>
        /// <param name="context">上下文。</param>
        /// <param name="slot">插入目标表位。</param>
        internal InsertBuilder(WaahDBLContext context, TableSlot slot)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            if (slot == null)
            {
                throw new ArgumentNullException("slot");
            }

            _context = context;
            _slot = slot;
            _table = TableSlotResolver.Resolve(context, slot, typeof(T), "Insert");
            _parameters = new ParameterCollector();
            _rows = new List<IList<SqlNodeBase>>();
            _with = CteSet.Empty();
        }

        /// <summary>
        /// 渲染用的目标表名：表位带物理表名覆盖则用它，否则用元数据默认表名（分表覆盖单一收口）。
        /// </summary>
        /// <summary>
        /// 本次 INSERT 的目标是否<b>临时表</b>。
        /// <para>
        /// 临时表不复制「自增列由数据库生成」的语义：它的列是从实体结构建出来的普通列，
        /// 写入带 Id 的数据是常态。故 G2 守卫（禁止显式写自增列）与列推断的「跳过自增列」都不适用。
        /// </para>
        /// </summary>
        private bool IsTempTarget
        {
            get { return _slot != null && _slot.IsTemp; }
        }

        /// <summary>
        /// 显式写自增列时是否需要方言的开关（SQL Server 的 <c>SET IDENTITY_INSERT ON/OFF</c>）。
        /// </summary>
        private bool NeedsIdentityInsertWrap()
        {
            if (!IsTempTarget)
            {
                return false;
            }

            ITempTableDialect tempDialect = _context.Dialect as ITempTableDialect;
            if (tempDialect == null || !tempDialect.NeedsIdentityInsertWrap)
            {
                return false;
            }

            for (int i = 0; i < _columnInfos.Count; i++)
            {
                if (_columnInfos[i].IsIdentity)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 包一层 <c>SET IDENTITY_INSERT &lt;表&gt; ON/OFF</c>（仅 SQL Server 的临时表需要）。
        /// <para>
        /// 实测：不包裹时显式插自增列会抛
        /// <c>Cannot insert explicit value for identity column … IDENTITY_INSERT is OFF</c>。
        /// OFF 放在 <c>finally</c>，保证异常时也复位（否则该会话后续插入会一直被拦住）。
        /// </para>
        /// </summary>
        private void ExecuteWithIdentityInsertWrap(Action body)
        {
            if (!NeedsIdentityInsertWrap())
            {
                body();
                return;
            }

            string tableRef = _context.Dialect.QuoteIdentifier(TargetTableName);
            _context.Ado.ExecuteSql("SET IDENTITY_INSERT " + tableRef + " ON");
            try
            {
                body();
            }
            finally
            {
                // ★ OFF 失败不能顶掉原始异常（D257）：连接已断时它自己会抛，
                //   用户看到的就成了「关闭失败」，真正的成因（约束冲突等）被顶掉。
                //   与 UpsertBuilder 的 Rollback 保护、ExecuteViaTempDb 的 catch when 同原则。
                try
                {
                    _context.Ado.ExecuteSql("SET IDENTITY_INSERT " + tableRef + " OFF");
                }
                catch
                {
                }
            }
        }

        /// <summary>目标表的 schema（临时表可能是 null，SQL Server 的 #t 不能带 schema）。</summary>
        private string TargetSchema
        {
            get
            {
                return _slot == null
                    ? _table.Schema
                    : _slot.ResolveSchema(_table);
            }
        }

        private string TargetTableName
        {
            get
            {
                return _slot == null
                    ? _table.TableName
                    : _slot.ResolvePhysicalName(_table);
            }
        }

        /// <summary>
        /// 声明要插入的列（匿名对象）。
        /// </summary>
        public InsertBuilder<T> Columns(Expression<Func<T, object>> columns)
        {
            if (columns == null)
            {
                throw new ArgumentNullException("columns");
            }

            EnsureNotDefaultValues("Columns");

            if (_columnsFromRaw)
            {
                throw new InvalidOperationException(
                    "列清单已由 ValuesRaw(...) 的对象给出（属性名即列名），不能再调用 Columns(...)。"
                    + "要改列清单请从构造链开头用 Columns + Values。");
            }

            if (_rows.Count > 0)
            {
                throw new InvalidOperationException(
                    "已经声明过值行，不能再改列清单 —— 列序必须唯一。"
                    + "正确顺序是 .Columns(...) 在前、.Values(...) 在后。");
            }

            // Columns 是 Expression<Func<T, object>>，匿名对象 body 会被装箱成
            // Convert(new { ... }, object)（UnaryExpression），先剥掉 Convert 再取 NewExpression。
            Expression body = columns.Body;
            if (body.NodeType == ExpressionType.Convert || body.NodeType == ExpressionType.ConvertChecked)
            {
                body = ((UnaryExpression)body).Operand;
            }

            NewExpression newExpr = body as NewExpression;
            if (newExpr == null)
            {
                throw new NotSupportedException(
                    "Insert 的 Columns 必须是匿名对象（new { o.Col1, o.Col2 }）。",
                    "INSERT",
                    _context.Dialect.Name,
                    null);
            }

            _columns = new List<ColumnNode>(newExpr.Arguments.Count);
            _columnInfos = new List<ColumnInfo>(newExpr.Arguments.Count);
            for (int i = 0; i < newExpr.Arguments.Count; i++)
            {
                MemberExpression member = newExpr.Arguments[i] as MemberExpression;
                if (member == null)
                {
                    throw new NotSupportedException(
                        "Insert 的 Columns 匿名对象里只支持列引用（o.Col）。",
                        "INSERT",
                        _context.Dialect.Name,
                        null);
                }

                ColumnInfo column = _table.FindColumn(member.Member.Name);
                if (column == null)
                {
                    throw new NotSupportedException(
                        "实体 " + _table.EntityType.Name + " 上不存在属性 " + member.Member.Name + "。",
                        "INSERT",
                        _context.Dialect.Name,
                        null);
                }

                // G2：显式列清单里出现自增列 → 构建期否决。
                //
                // 此前这里不检查，于是「显式 .Columns(...) 含自增列」会一路走到运行期：
                // SQL Server 报 "Cannot insert explicit value for identity column … IDENTITY_INSERT is OFF"
                // （实测），其余四库则静默成功 —— 同一份代码换库就一个成功一个失败，且失败点晚在运行期。
                // 按项目铁律「不支持就构建期抛」，这里直接拦下并给出路。
                if (column.IsIdentity && !IsTempTarget)
                {
                    // 否决理由（V90 定稿，经四家主流 ORM 调研）：
                    //   这是一个「半截功能」—— 开关只解决「能写进去」，不解决「写完之后表处于什么状态」。
                    //   手工写值不会推进自增计数器，后续自动生成的下一个值可能撞上你写过的值；
                    //   而推进计数器要么需要高权限 + 锁表（DBCC CHECKIDENT），要么（Oracle identity 序列）根本做不到。
                    //   调研结论：EF Core 至今让用户手写 SET IDENTITY_INSERT（官方 backlog 未做）；
                    //   FreeSql 的 InsertIdentity 明确「只让 SQL 里带值、不调 SET IDENTITY ON」；
                    //   SqlSugar 直接忽略；Hibernate 只能改用 ASSIGNED（那要求列本身不是自增列）。
                    //   没有一家处理计数器 —— 故本库不提供该开关，只把「怎么自己做」写进报文。
                    throw new NotSupportedException(
                        "INSERT 的列清单不能包含自增列 " + column.ColumnName
                        + "（实体 " + _table.EntityType.Name + " 的属性 " + member.Member.Name + "）。"
                        + "自增列由数据库生成；本库不提供「显式写自增值」的开关 —— 主流 ORM 也都不提供"
                        + "（EF Core 至今要用户手写 SET IDENTITY_INSERT，FreeSql 的 InsertIdentity 只管 SQL 里带值、不开开关）。"
                        + "原因是它只有半截：开关能让值写进去，但不会推进自增计数器，"
                        + "之后数据库自动生成的下一个值可能与你写过的值重复（主键冲突，或更糟——覆盖已有行）。"
                        + "两条出路：\n"
                        + "① 从 .Columns(...) 里去掉该列（推荐，让数据库生成）；\n"
                        + "② 确需指定值（数据迁移 / 补历史数据）时自己按方言处理，两件事都要做：\n"
                        + "   【开关】SQL Server：SET IDENTITY_INSERT <表> ON/OFF，且必须与 INSERT 在同一个事务里"
                        + "（它是会话级的）；PostgreSQL / Oracle：列为 GENERATED ALWAYS 时 SQL 要带 OVERRIDING SYSTEM VALUE"
                        + "（BY DEFAULT 直接写值即可）；MySQL / SQLite：直接写值。\n"
                        + "   【计数器】事后把自增推到「已用的最大值之上」："
                        + "SQL Server 用 DBCC CHECKIDENT('<表>', RESEED, <max>)；"
                        + "PostgreSQL 用 SELECT setval(pg_get_serial_sequence('<表>', '<列>'), <max>)；"
                        + "MySQL 用 ALTER TABLE <表> AUTO_INCREMENT = <max + 1>；"
                        + "SQLite 的 AUTOINCREMENT 会自动跟随最大值；Oracle 的 identity 序列需重建。",
                        "INSERT",
                        _context.Dialect.Name,
                        null);
                }

                _columns.Add(new ColumnNode(null, column.ColumnName));
                _columnInfos.Add(column);
            }

            return this;
        }

        /// <summary>
        /// 按<b>列名清单</b>声明要插入的列（内部入口）。
        /// <para>
        /// 给 <c>db.TempTable&lt;T&gt;().CreateFrom(source, mapping)</c> 用：模式 B 的 mapping 已经
        /// 用成员名表达了目标列（<c>(h, o) =&gt; new { h.Id, h.OrderNo }</c>），
        /// 若再要求用户写一遍 <c>.Columns(…)</c> 就是重复劳动；而此处拿到的正是同一份清单。
        /// </para>
        /// <para>
        /// 校验与 <see cref="Columns"/> 完全一致（列必须存在、自增守卫按临时表目标放行），
        /// 不另开一条宽松通道。
        /// </para>
        /// </summary>
        /// <param name="columnNames">目标列名（按插入顺序）。</param>
        /// <param name="caller">调用方名称（异常消息用）。</param>
        internal InsertBuilder<T> ColumnsByNames(IReadOnlyList<string> columnNames, string caller)
        {
            if (columnNames == null || columnNames.Count == 0)
            {
                throw new ArgumentNullException("columnNames", caller + " 没有解析出任何目标列。");
            }

            _columns = new List<ColumnNode>(columnNames.Count);
            _columnInfos = new List<ColumnInfo>(columnNames.Count);

            for (int i = 0; i < columnNames.Count; i++)
            {
                ColumnInfo column = _table.FindColumn(columnNames[i]);
                if (column == null)
                {
                    throw new NotSupportedException(
                        "实体 " + _table.EntityType.Name + " 上不存在属性 " + columnNames[i] + "。",
                        caller,
                        _context.Dialect.Name,
                        null);
                }

                if (column.IsIdentity && !IsTempTarget)
                {
                    throw new NotSupportedException(
                        caller + " 的列清单不能包含自增列 " + column.ColumnName
                        + "（实体 " + _table.EntityType.Name + "）。"
                        + "自增列由数据库生成，本库不代劳 —— 静默写入会让「同一份代码换库就成败不同」。",
                        caller,
                        _context.Dialect.Name,
                        null);
                }

                _columns.Add(new ColumnNode(null, column.ColumnName));
                _columnInfos.Add(column);
            }

            return this;
        }

        /// <summary>
        /// INSERT INTO SELECT（模式 A：列对齐，主计划 §5.1.3）。
        /// <para>
        /// <c>Columns</c> 声明的列数必须与 SELECT 投影列数一致，按位置对应。
        /// 不一致时抛 <see cref="InvalidOperationException"/>，提示改用模式 B。
        /// </para>
        /// </summary>
        /// <typeparam name="TResult">SELECT 投影类型。</typeparam>
        /// <param name="select">已构建的投影查询（<c>db.From&lt;Src&gt;().Where(…).Select(…)</c>）。</param>
        /// <returns>链自身。</returns>
        public InsertBuilder<T> From<TResult>(IProjection<TResult> select)
        {
            if (select == null)
            {
                throw new ArgumentNullException("select");
            }

            EnsureNotDefaultValues("From");

            if (_rows.Count > 0)
            {
                throw new InvalidOperationException(
                    "From(...)（INSERT INTO SELECT）与 Values / ValuesRaw 互斥：已经声明了值行，"
                    + "不能再把数据源改成查询 —— 否则值行会被静默丢弃。请二选一。");
            }

            // 未显式 Columns 时按「全部列」推断（临时表目标含自增列）；
            // 显式给了 Columns 则照旧，列数校验在后面。
            if (_columns == null)
            {
                EnsureColumnsResolved();
            }

            IProjectionNode projectionNode = select as IProjectionNode;
            if (projectionNode == null)
            {
                throw new NotSupportedException(
                    "INSERT INTO SELECT 的源必须是本库构建的投影查询（IProjection<T>）。",
                    "INSERT INTO SELECT",
                    _context.Dialect.Name,
                    null);
            }

            SelectNode selectNode = projectionNode.Node;

            // 构建期校验：INSERT 列数 == SELECT 投影列数（主计划 §5.1.3）。
            if (_columns.Count != selectNode.Items.Count)
            {
                throw new InvalidOperationException(
                    "INSERT INTO SELECT 列数不匹配：INSERT 定义 " + _columns.Count
                    + " 列，SELECT 投影 " + selectNode.Items.Count + " 列。"
                    + "如需列映射或列数不一致，请使用模式 B（.From(mapping, source)）。");
            }

            _selectSource = selectNode;
            HoistSourceWith();
            return this;
        }

        /// <summary>
        /// INSERT INTO SELECT（模式 B：显式列映射，主计划 §5.1.3）。
        /// <para>
        /// <c>mapping</c> 的 lambda 是 <c>(col, src) =&gt; new { col.A, col.B = src.X * src.Y, … }</c>：
        /// 每个成员的 value 表达式构成 SELECT 投影列表（与 <c>Columns</c> 按顺序对应）。
        /// <c>col.X</c> 单独出现表示「取源表的同名列 X」；<c>col.X = expr</c> 表示「该列的值为 expr」。
        /// </para>
        /// </summary>
        /// <typeparam name="TSrc">源表实体类型。</typeparam>
        /// <param name="mapping">列映射 lambda。</param>
        /// <param name="source">源查询（<c>db.From&lt;Src&gt;().Where(…)</c>，未投影）。</param>
        /// <returns>链自身。</returns>
        public InsertBuilder<T> From<TSrc>(
            Expression<Func<T, TSrc, object>> mapping,
            IFrom<TSrc> source)
            where TSrc : class
        {
            if (mapping == null)
            {
                throw new ArgumentNullException("mapping");
            }

            EnsureNotDefaultValues("From");

            if (_rows.Count > 0)
            {
                throw new InvalidOperationException(
                    "From(...)（INSERT INTO SELECT）与 Values / ValuesRaw 互斥：已经声明了值行，"
                    + "不能再把数据源改成查询 —— 否则值行会被静默丢弃。请二选一。");
            }

            if (source == null)
            {
                throw new ArgumentNullException("source");
            }

            if (_columns == null)
            {
                EnsureColumnsResolved();
            }

            QueryBuilder<TSrc> sourceBuilder = source as QueryBuilder<TSrc>;
            if (sourceBuilder == null)
            {
                throw new NotSupportedException(
                    "INSERT INTO SELECT 的源必须是本库构建的查询（IFrom<T>）。",
                    "INSERT INTO SELECT",
                    _context.Dialect.Name,
                    null);
            }

            // 源 SELECT 节点：复用源的 FROM/WHERE，但投影列表替换为 mapping 的 value 表达式。
            SelectNode sourceNode = sourceBuilder.Node;

            // 构造翻译器：col（目标列占位）与 src（源列）都绑定到源表，使 col.X 解析为源表 X 列。
            var bindings = new List<SourceBinding>();
            bindings.Add(new SourceBinding(mapping.Parameters[0].Name, sourceBuilder.Table, sourceBuilder.Alias));
            bindings.Add(new SourceBinding(mapping.Parameters[1].Name, sourceBuilder.Table, sourceBuilder.Alias));

            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                bindings, _parameters, _context.Dialect);

            // 剥离 Convert(object) 包装。
            Expression body = mapping.Body;
            if (body.NodeType == ExpressionType.Convert || body.NodeType == ExpressionType.ConvertChecked)
            {
                body = ((UnaryExpression)body).Operand;
            }

            SelectNode selectNode = new SelectNode();
            selectNode.From = sourceNode.From;
            selectNode.Where = sourceNode.Where;

            // ★ V46：不再搬运 `sourceNode.IsDistinct` —— 模式 B 的源形参是 `IFrom<TSrc>`（未投影），
            //   而 `IFrom` 的 `Distinct()` 已硬删 ⇒ 该位恒为 false。
            //   需要 `INSERT INTO … SELECT DISTINCT …` 请走模式 A：`From(db.From<Src>().Select(…).Distinct())`。

            // 匿名类型 new { A = src.X, B = src.Y } 编译成 NewExpression（带 Members 列表），
            // 而非 MemberInitExpression（后者是具名对象初始化器 new Dto { A = … }）。
            // 两种形态都要支持（主计划 §4.14 翻译器同款处理）。
            NewExpression newExpr = body as NewExpression;
            if (newExpr != null)
            {
                for (int i = 0; i < newExpr.Arguments.Count; i++)
                {
                    SqlNodeBase expression = translator.Translate(newExpr.Arguments[i]);
                    selectNode.Items.Add(new SelectItem(expression, null));
                }
            }
            else
            {
                MemberInitExpression memberInit = body as MemberInitExpression;
                if (memberInit == null)
                {
                    throw new NotSupportedException(
                        "INSERT INTO SELECT 模式 B 的 mapping 必须是 new { A = src.X, … } 匿名对象形态。",
                        "INSERT INTO SELECT",
                        _context.Dialect.Name,
                        null);
                }

                for (int i = 0; i < memberInit.Bindings.Count; i++)
                {
                    MemberAssignment assignment = memberInit.Bindings[i] as MemberAssignment;
                    if (assignment == null)
                    {
                        throw new NotSupportedException(
                            "INSERT INTO SELECT 模式 B 只支持「A = 表达式」形态。",
                            "INSERT INTO SELECT",
                            _context.Dialect.Name,
                            null);
                    }

                    SqlNodeBase expression = translator.Translate(assignment.Expression);
                    selectNode.Items.Add(new SelectItem(expression, null));
                }
            }

            // 校验：mapping 成员数 == INSERT 列数。
            if (_columns.Count != selectNode.Items.Count)
            {
                throw new InvalidOperationException(
                    "INSERT INTO SELECT 列数不匹配：INSERT 定义 " + _columns.Count
                    + " 列，mapping 给出 " + selectNode.Items.Count + " 个表达式。");
            }

            _selectSource = selectNode;
            HoistSourceWith();
            return this;
        }

        // V29（拍板 B 项）：公开的 `With(CteSet)` 已删除 —— CTE 定义区改由**源表位带入**
        // （db.From<Row>(ctes["名", "别名"])），用户侧不再手写 .Ctes() / .With(ctes)。
        // 定义仍然经 HoistSourceWith 提升到 InsertNode.With：WITH 恒在语句首，位置规则不变。

        /// <summary>
        /// 单行值：值从实体 <paramref name="row"/> 按列读取（D194）。
        /// <para>
        /// <b>只有实体直传这一种写法，没有「按位置传值」的重载</b>（原
        /// <c>Values(params object[] values)</c> 已删除）。位置对齐的写法是列错位的温床：
        /// <c>.Columns(o =&gt; new { o.LotNo, o.Seq, o.Qty })</c> 与 <c>.Values(lot, seq, 100)</c>
        /// 两处各写一遍列序，任何一处漏写/写反都会把值灌进错误的列 —— 类型相同时连运行期都不报错。
        /// 实体直传后列从属性读取，「值属于哪一列」由类型系统保证，不再有第二处列序。
        /// </para>
        /// <para>
        /// 只插部分列时照旧先 <see cref="Columns"/>：列清单以外的属性<b>不会被渲染</b>
        /// （不是「写 CLR 默认值」，那些列完全不进 INSERT 的列清单）。
        /// 未声明 <see cref="Columns"/> 时按全部非自增列推断。
        /// </para>
        /// </summary>
        /// <param name="row">提供值的实体（不得为 null）。</param>
        /// <returns>链自身。</returns>
        public InsertBuilder<T> Values(T row)
        {
            if (row == null)
            {
                throw new ArgumentNullException("row");
            }

            EnsureNotDefaultValues("Values");

            // ★ 与 From 互斥（D256）：与 Upsert 的 D250 缺陷 A 同形 ——
            //   <c>.From(q).Values(row)</c> 不报错，但执行时按 <c>_selectSource != null</c> 优先走
            //   INSERT…SELECT，<c>row</c> 一行也不会插。ValuesRaw 早就拦了，两个 Values 一直没拦。
            EnsureNoSelectSource("Values");

            // 未显式 Columns 时自动推断：取全部非自增列（列从实体属性推断，杜绝位置错位）。
            EnsureColumnsResolved();

            AppendRow(row);
            return this;
        }

        /// <summary>
        /// 多行值：每行的值都从实体按列读取。列语义与 <see cref="Values(T)"/> 相同。
        /// </summary>
        /// <param name="rows">实体集合（元素不得为 null；空集合 = 不发 SQL、影响 0 行）。</param>
        /// <returns>链自身。</returns>
        public InsertBuilder<T> Values(IEnumerable<T> rows)
        {
            if (rows == null)
            {
                throw new ArgumentNullException("rows");
            }

            EnsureNotDefaultValues("Values");

            // 同单条重载（D256）。
            EnsureNoSelectSource("Values");

            // 未显式 Columns 时自动推断：取全部非自增列（列从实体属性推断，杜绝位置错位）。
            EnsureColumnsResolved();

            foreach (T row in rows)
            {
                if (row == null)
                {
                    throw new ArgumentException("批量 Insert 的实体里不允许出现 null 元素。", "rows");
                }

                AppendRow(row);
            }

            return this;
        }

        /// <summary>
        /// 单行<b>原始值</b>：列由对象的属性名给出，值是<b>表达式</b>（D197）。
        /// <para>
        /// 与 <see cref="Values(T)"/> 的分工：那个读实体属性（只能传 CLR 值），本方法让值位可以是
        /// <c>NOW()</c>、序列、标量子查询、<c>CASE</c>、原生片段（<c>Sql.Raw</c>）与
        /// <c>Sql.Default&lt;T&gt;()</c> —— 实体表达不了的正是这些。
        /// </para>
        /// <code>
        /// db.InsertInto&lt;Order&gt;()
        ///   .ValuesRaw(() =&gt; new
        ///   {
        ///       CustomerId = 1,
        ///       CreatedAt  = Sql.Func.Now(),
        ///       Seq        = Sql.Raw&lt;long&gt;("NEXT VALUE FOR seq_order"),
        ///       Note       = Sql.Default&lt;string&gt;(),   // 也可直接把 Note 省掉
        ///   })
        ///   .Execute();
        /// </code>
        /// <para>
        /// <b>与 <see cref="Columns"/> 互斥</b>：列由对象属性给出，两处写列序正是本库要消灭的东西。
        /// 多行则连续调用（每行属性集合必须与首行一致，顺序可不同）。<b>不做字节与实体 bulk</b>：
        /// 没有实体，<see cref="ExecuteBulk"/> 会在构建期拒绝。
        /// </para>
        /// </summary>
        /// <param name="row">返回匿名对象（<c>new { 列 = 值 }</c>）或实体成员初始化器（<c>new T { 列 = 值 }</c>）的 lambda。</param>
        /// <returns>链自身。</returns>
        public InsertBuilder<T> ValuesRaw(Expression<Func<object>> row)
        {
            if (row == null)
            {
                throw new ArgumentNullException("row");
            }

            EnsureNotDefaultValues("ValuesRaw");

            if (_selectSource != null)
            {
                throw new InvalidOperationException(
                    "ValuesRaw 不能与 From(...)（INSERT INTO SELECT）同时使用：前者给值行，后者给查询源。");
            }

            if (_columns != null && !_columnsFromRaw)
            {
                throw new InvalidOperationException(
                    "ValuesRaw 自带列清单（对象的属性名即列名），不能与 Columns(...) 同时使用 —— "
                    + "两处各写一遍列序正是列错位的来源。要用实体值请改用 Values(...)。");
            }

            List<string> names;
            List<Expression> values;
            ParseRawRow(row.Body, out names, out values);

            if (_columns == null)
            {
                _columns = new List<ColumnNode>(names.Count);
                _columnInfos = new List<ColumnInfo>(names.Count);

                for (int i = 0; i < names.Count; i++)
                {
                    ColumnInfo column = _table.FindColumn(names[i]);
                    if (column == null)
                    {
                        throw new NotSupportedException(
                            "实体 " + _table.EntityType.Name + " 上不存在属性 " + names[i] + "。",
                            "INSERT",
                            _context.Dialect.Name,
                            null);
                    }

                    if (column.IsIdentity && !IsTempTarget)
                    {
                        throw new NotSupportedException(
                            "ValuesRaw 的列清单不能包含自增列 " + column.ColumnName
                            + "（实体 " + _table.EntityType.Name + " 的属性 " + names[i] + "）。"
                            + "自增列由数据库生成，本库不代劳 —— 静默写入会让「同一份代码换库就成败不同」。",
                            "INSERT",
                            _context.Dialect.Name,
                            null);
                    }

                    _columns.Add(new ColumnNode(null, column.ColumnName));
                    _columnInfos.Add(column);
                }

                _columnsFromRaw = true;
            }

            // 行 2..N：属性集合必须与首行一致；顺序可不同（按列名对准）。
            SqlNodeBase[] cells = new SqlNodeBase[_columnInfos.Count];
            bool[] filled = new bool[_columnInfos.Count];

            for (int i = 0; i < names.Count; i++)
            {
                int index = IndexOfRawColumn(names[i]);
                if (index < 0)
                {
                    throw new InvalidOperationException(
                        "ValuesRaw 的属性 " + names[i] + " 不在首行声明的列清单里。"
                        + "同一插入语句的每一行必须有相同的属性集合（顺序可不同）。");
                }

                if (filled[index])
                {
                    throw new InvalidOperationException("ValuesRaw 的对象里属性 " + names[i] + " 重复。");
                }

                filled[index] = true;
                cells[index] = TranslateRawValue(values[i], _columnInfos[index]);
            }

            for (int i = 0; i < filled.Length; i++)
            {
                if (!filled[i])
                {
                    throw new InvalidOperationException(
                        "ValuesRaw 的这一行缺少属性 " + _columnInfos[i].Property.Name
                        + "（首行声明了该列）。同一插入语句的每一行必须有相同的属性集合；"
                        + "要让数据库生成该列，请把属性从<b>每一行</b>里都省掉。");
                }
            }

            _rows.Add(cells);
            return this;
        }

        /// <summary>
        /// 把 <c>ValuesRaw</c> 的对象表达式拆成「属性名 + 值表达式」。
        /// <para>
        /// 支持 <c>new { A = … }</c>（匿名对象）与 <c>new T { A = … }</c>（成员初始化器）两种形态；
        /// 其余形态直接构建期否决，不做猜测。
        /// </para>
        /// </summary>
        private void ParseRawRow(Expression body, out List<string> names, out List<Expression> values)
        {
            while (body.NodeType == ExpressionType.Convert || body.NodeType == ExpressionType.ConvertChecked)
            {
                body = ((UnaryExpression)body).Operand;
            }

            names = new List<string>();
            values = new List<Expression>();

            NewExpression anonymous = body as NewExpression;
            if (anonymous != null && anonymous.Members != null)
            {
                for (int i = 0; i < anonymous.Arguments.Count; i++)
                {
                    names.Add(anonymous.Members[i].Name);
                    values.Add(anonymous.Arguments[i]);
                }
            }
            else
            {
                MemberInitExpression init = body as MemberInitExpression;
                if (init == null)
                {
                    throw new NotSupportedException(
                        "ValuesRaw 只接受 new { 列 = 值, … }（匿名对象）或 new T { 列 = 值, … }（成员初始化器）。",
                        "INSERT",
                        _context.Dialect.Name,
                        null);
                }

                for (int i = 0; i < init.Bindings.Count; i++)
                {
                    MemberAssignment assignment = init.Bindings[i] as MemberAssignment;
                    if (assignment == null)
                    {
                        throw new NotSupportedException(
                            "ValuesRaw 的对象初始化器只支持「属性 = 值」形态。",
                            "INSERT",
                            _context.Dialect.Name,
                            null);
                    }

                    names.Add(assignment.Member.Name);
                    values.Add(assignment.Expression);
                }
            }

            if (names.Count == 0)
            {
                throw new InvalidOperationException("ValuesRaw 的对象里没有任何列。");
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < names.Count; i++)
            {
                if (!seen.Add(names[i]))
                {
                    throw new InvalidOperationException("ValuesRaw 的对象里属性 " + names[i] + " 重复。");
                }
            }
        }

        /// <summary>按属性名在已声明的列里定位（-1 = 不在首行的列清单里）。</summary>
        private int IndexOfRawColumn(string propertyName)
        {
            for (int i = 0; i < _columnInfos.Count; i++)
            {
                if (string.Equals(_columnInfos[i].Property.Name, propertyName, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// 翻译 VALUES 原始值行的单格。
        /// <para>
        /// <c>Sql.Default&lt;T&gt;()</c> 只允许出现在<b>顶层</b>（这里直接产出 <c>DEFAULT</c> 节点）；
        /// 嵌在别的表达式里会由翻译器构建期否决 —— 保住 D141 那条「<c>DEFAULT</c> 只在
        /// VALUES / SET 的值位合法」的不变量。
        /// </para>
        /// </summary>
        private SqlNodeBase TranslateRawValue(Expression expression, ColumnInfo column)
        {
            if (SqlExpressionTranslator.IsDefaultValueCall(expression))
            {
                DefaultValueGuard.EnsureValuesDefaultSupported(_context.Dialect, column.ColumnName);
                return DefaultValueNode.Instance;
            }

            if (_rawTranslator == null)
            {
                _rawTranslator = new SqlExpressionTranslator(
                    new List<SourceBinding>(), _parameters, _context.Dialect);
            }

            return _rawTranslator.TranslateValue(expression, column);
        }

        /// <summary>
        /// 追加一行（单行与批量共用的唯一取值路径）。
        /// <para>
        /// 同时维护两份形态：<see cref="_entities"/>（驱动专有 bulk 通道读原始实体）与
        /// <see cref="_rows"/>（参数节点，常规 SQL 渲染）。两处都从这里进，避免单行/批量语义漂移。
        /// </para>
        /// </summary>
        private void AppendRow(T row)        {
            if (_entities == null)
            {
                _entities = new List<T>();
            }

            _entities.Add(row);

            List<SqlNodeBase> valueRow = new List<SqlNodeBase>(_columns.Count);
            for (int i = 0; i < _columns.Count; i++)
            {
                // 按位置取列元数据（列名反查会得 null，这里必须解引用 .Property）。
                ColumnInfo column = _columnInfos[i];
                object value = column.Property.GetValue(row, null);

                // ★ D187：Oracle 没有空字符串（'' 即 NULL）—— 写进去会静默变 NULL。
                //   只在**写入位置**拦（值 → 目标列），不碰 SELECT 里的字面量。
                EmptyStringWriteGuard.RequireValue(_context.Dialect, "插入", column.ColumnName, value);

                valueRow.Add(_parameters.Add(value, column));
            }

            _rows.Add(valueRow);
        }

        /// <summary>
        /// 分块大小（仅对批量 <c>Values(IEnumerable&lt;T&gt;)</c> 的执行生效，默认 1000 行/块）。
        /// <para>
        /// 超过该值的行会拆成多条 INSERT 依次执行，避免单条 SQL 参数过多/语句过长。
        /// </para>
        /// </summary>
        public InsertBuilder<T> BatchSize(int batchSize)
        {
            if (batchSize <= 0)
            {
                throw new ArgumentException("BatchSize 必须 > 0。", "batchSize");
            }

            _batchSize = batchSize;
            return this;
        }

        /// <summary>
        /// 插入<b>一行全默认值</b>：所有列都由数据库按 DEFAULT 约束/自增生成（D141）。
        /// <para>
        /// 与 <c>.Values(new T())</c> 的差别是本 API 存在的<b>全部理由</b>：后者会把每个属性
        /// 都渲染成<b>显式参数</b>（<c>VALUES (@p0, @p1)</c>），于是「CLR 默认值」被当成数据写进去，
        /// 列的 DEFAULT 约束<b>永远不生效</b>（<c>DEFAULT 7</c> 的列会被写成 0、<c>DEFAULT getdate()</c>
        /// 的列会被写成 0001-01-01）。本 API 让「交给数据库」这件事第一次成为可能。
        /// </para>
        /// <para>
        /// <b>方言形态（真库实测，五家三种）</b>：
        /// </para>
        /// <list type="bullet">
        /// <item>SQL Server / PostgreSQL / SQLite：<c>INSERT INTO t DEFAULT VALUES</c>；</item>
        /// <item>MySQL：<c>INSERT INTO t () VALUES ()</c>（它不认 <c>DEFAULT VALUES</c>）；</item>
        /// <item>Oracle：两种省略列写法都语法错，本库补出列清单渲染
        /// <c>INSERT INTO t (c1, c2) VALUES (DEFAULT, DEFAULT)</c>（<b>跳过自增列</b>）。</item>
        /// </list>
        /// <para>
        /// <b>与其它构建方法互斥</b>：已有 <c>Columns</c> / <c>Values</c> / <c>From</c> 或之后再加，
        /// 一律构建期抛 —— 「全默认」与「指定列值」是两件事，混着写没有可执行的含义。
        /// </para>
        /// <para>
        /// ⚠️ <b>表结构前提</b>：所有<b>非自增且 NOT NULL</b> 的列都必须有 DEFAULT，否则数据库会报
        /// 「不能插入 NULL」。这是 SQL 语义决定的，本库不做元数据预检（它看不见库里的真实 DDL）。
        /// </para>
        /// </summary>
        /// <returns>自身（链式）。</returns>
        public InsertBuilder<T> DefaultValues()
        {
            if (_defaultValues)
            {
                throw new InvalidOperationException("DefaultValues() 已经调用过，不能重复调用。");
            }

            if (_ignoreConflicts)
            {
                throw new InvalidOperationException(
                    "DefaultValues() 与 IgnoreConflicts() 互斥：本链已声明「冲突即跳过」，"
                    + "而「插入一行全默认值」在 MySQL / SQLite 上无法与冲突跳过子句合法共存"
                    + "（各家的省略列写法位置不同），本库不做因方言而异的分支。请二选一。");
            }

            // 构建期能力门禁 + 取方言写法（None ⇒ 抛，fail-closed）。
            InsertDefaultValuesForm form = WaahDBL.Dialect.DefaultValueGuard
                .ResolveInsertDefaultValuesForm(_context.Dialect);

            if (_columns != null || _rows.Count > 0 || _selectSource != null)
            {
                throw new InvalidOperationException(
                    "DefaultValues() 与 Columns()/Values()/From() 互斥："
                    + "「插入一行全默认值」表示所有列都交给数据库 DEFAULT 生成，"
                    + "不能再指定列清单或行数据。若要写具体值，请改用 Columns(...) + Values(...)。");
            }

            _defaultValues = true;
            _defaultValuesForm = form;

            // Oracle 形态：必须把列逐列写出来（渲染器拿不到元数据）。
            if (form == InsertDefaultValuesForm.EnumerateColumns)
            {
                BuildEnumeratedDefaultColumns();
            }

            return this;
        }

        /// <summary>
        /// 冲突即跳过（D392）：撞上<b>唯一约束冲突</b>的行不插入、不报错，其余行照常插入。
        /// <para>
        /// <b>与 <see cref="UpsertBuilder{T}.DoNothing"/> 的区别</b>：本方法不给冲突键 ——
        /// 任何唯一约束（主键、唯一索引）冲突都跳过，不需要知道哪列是键；
        /// 也没有「冲突时更新」语义。<c>Upsert.DoNothing()</c> 则是「按指定键合并」，
        /// 两者互补：只想把一批数据里「库里还没有的」补进去就用本方法。
        /// </para>
        /// <para>
        /// <b>方言范围（能力位 <c>SupportsKeylessConflictSkip</c>）</b>：
        /// </para>
        /// <list type="bullet">
        /// <item>PostgreSQL / SQLite：原生 <c>ON CONFLICT DO NOTHING</c>（无冲突目标 =
        /// 任意唯一/排他约束冲突都跳过；真库实测 SQLite 2026-12-19：主键与二级唯一均跳过，
        /// NOT NULL 违反仍报错，<c>RETURNING</c> 只返回真正插入成功的行）。</item>
        /// <item>MySQL：<c>ON DUPLICATE KEY UPDATE 首列 = 表.首列</c>（同值空操作）。
        /// 值一个字节不变，但语句形态仍是 UPDATE（UPDATE 触发器会触发、自增照耗）——
        /// 这是 MySQL 方言限制，与 <c>UpsertBuilder.DoNothing</c> 同一取舍（D136：
        /// 不用 <c>INSERT IGNORE</c>，它会把截断等错误降级成警告并写入坏值）。</item>
        /// <item>SQL Server / Oracle：<b>构建期抛</b> <see cref="WaahDBL.NotSupportedException"/>
        /// （能力位 false）。它们只能靠 <c>MERGE … ON &lt;键&gt;</c> 跳过冲突，无键表达不了；
        /// 按主键/唯一键跳过请改用 <c>db.Upsert&lt;T&gt;().Values(...).DoNothing()</c>（可 <c>.On(...)</c>）。</item>
        /// </list>
        /// <para>
        /// <b>约束</b>：与 <see cref="DefaultValues"/> 互斥（两个顺序都构建期抛）；
        /// <b>不能与 <c>ExecuteBulk</c> / <c>ExecuteBulkAsync</c> / <c>ExecuteBulkInTransaction</c>
        /// 同用</b>（驱动原生批量通道不解析 SQL，冲突子句会被静默忽略）——
        /// 批量分块请走 <see cref="Execute"/> / <see cref="ExecuteAsync"/>。
        /// 支持与 <c>From(...)</c>（INSERT…SELECT）、<c>ValuesRaw</c>、<c>BatchSize</c> 分块、
        /// PG/SQLite 的 <c>Output</c>（<c>… ON CONFLICT DO NOTHING RETURNING …</c>）组合。
        /// </para>
        /// </summary>
        /// <returns>自身（链式）。</returns>
        public InsertBuilder<T> IgnoreConflicts()
        {
            // 构建期能力门禁：SS / Oracle 无键表达不了 ⇒ 抛（fail-closed）。
            InsertConflictGuard.EnsureKeylessSupported(_context.Dialect);

            if (_defaultValues)
            {
                throw new InvalidOperationException(
                    "IgnoreConflicts() 与 DefaultValues() 互斥：本链已声明「插入一行全默认值」，"
                    + "再加「冲突即跳过」在 MySQL / SQLite 上没有统一的合法写法（省略列形态各异），"
                    + "本库不做因方言而异的分支。请二选一。");
            }

            if (_ignoreConflicts)
            {
                throw new InvalidOperationException("IgnoreConflicts() 已经调用过，不能重复调用。");
            }

            _ignoreConflicts = true;
            return this;
        }

        /// <summary>
        /// 为 <see cref="InsertDefaultValuesForm.EnumerateColumns"/> 形态补齐列清单与一行 <c>DEFAULT</c>。
        /// <para>
        /// <b>跳过自增列</b>：真库实测 Oracle 的 <c>GENERATED BY DEFAULT AS IDENTITY</c> 虽接受
        /// <c>VALUES (DEFAULT)</c>，但 SQL Server 对自增列显式给 DEFAULT 直接报
        /// <c>DEFAULT or NULL are not allowed as explicit identity values</c> ——
        /// 「自增列由数据库生成、不出现在列清单里」是本库一贯语义（见 <see cref="EnsureColumnsResolved"/>），
        /// 这里保持一致。
        /// </para>
        /// <para>
        /// 极端情况：表上<b>只有自增列</b>（如纯计数表）。此时列清单会空 ⇒ Oracle 的
        /// <c>INSERT INTO t () VALUES ()</c> 非法。退而枚举自增列给 <c>DEFAULT</c>（Oracle 接受，
        /// 语义仍是「让数据库生成」）；这比抛错更贴近用户意图。
        /// </para>
        /// </summary>
        private void BuildEnumeratedDefaultColumns()
        {
            _columns = new List<ColumnNode>();
            _columnInfos = new List<ColumnInfo>();

            for (int i = 0; i < _table.Columns.Count; i++)
            {
                ColumnInfo column = _table.Columns[i];
                if (column.IsIdentity && !IsTempTarget)
                {
                    continue;
                }

                _columns.Add(new ColumnNode(null, column.ColumnName));
                _columnInfos.Add(column);
            }

            if (_columns.Count == 0)
            {
                // 只有自增列的表：DEFAULT 对自增列仍表示「生成」，Oracle 接受。
                for (int i = 0; i < _table.Columns.Count; i++)
                {
                    ColumnInfo column = _table.Columns[i];
                    _columns.Add(new ColumnNode(null, column.ColumnName));
                    _columnInfos.Add(column);
                }
            }

            IList<SqlNodeBase> row = new List<SqlNodeBase>(_columns.Count);
            for (int i = 0; i < _columns.Count; i++)
            {
                row.Add(DefaultValueNode.Instance);
            }

            _rows.Add(row);
        }

        /// <summary>
        /// 互斥守卫：<see cref="DefaultValues"/> 之后不允许再声明列或值。
        /// <para>
        /// 每个入口单独调用（而不是只在 <c>DefaultValues</c> 里检查一次）：调用顺序两种都要拦 ——
        /// 先 <c>DefaultValues()</c> 后 <c>Values(...)</c>、以及反过来，任一顺序都会让
        /// 「全默认」与「指定值」两套意图并存，渲染器只能挑一个听。
        /// </para>
        /// </summary>
        /// <param name="member">调用的方法名（只用于报文）。</param>
        private void EnsureNotDefaultValues(string member)
        {
            if (!_defaultValues)
            {
                return;
            }

            throw new InvalidOperationException(
                member + "() 与 DefaultValues() 互斥：已经声明「插入一行全默认值」，"
                + "不能再指定列清单或行数据。若要写具体值，请去掉 DefaultValues() 并改用 Columns(...) + Values(...)。");
        }

        /// <summary>
        /// 互斥守卫（D392）：<c>IgnoreConflicts()</c> 不能与驱动原生批量通道同用 ——
        /// 原生通道（SqlBulkCopy / COPY / LOAD DATA / OracleBulkCopy）不解析本库渲染的 SQL，
        /// 冲突跳过子句会被静默忽略（要么整批插入报唯一键冲突、要么根本走不到渲染）。
        /// <para>
        /// 三个入口各自调用一次（同 <c>EnsureNotDefaultValues</c>）：任何一个漏了，
        /// 那条批量路径就会绕过能力位安静跑下去。
        /// </para>
        /// </summary>
        /// <param name="member">调用的方法名（只用于报文）。</param>
        private void EnsureNotIgnoreConflicts(string member)
        {
            if (!_ignoreConflicts)
            {
                return;
            }

            throw new InvalidOperationException(
                member + "() 不能与 IgnoreConflicts() 同用：驱动原生批量通道不解析 SQL 冲突子句，"
                + "「冲突即跳过」会被静默忽略。请改用 Execute() / ExecuteAsync()"
                + "（多行 VALUES + ON CONFLICT / ON DUPLICATE KEY UPDATE，按 BatchSize 自动分块）。");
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
            // 空集：不发 SQL，返回空 SQL + 空参数集合（与 Execute 的「不发 SQL 返回 0」对齐）。
            // ⚠️ DefaultValues 是**有**语句形态的（列与行都空是它的正常形态）⇒ 不能落进空集分支。
            if (_selectSource == null && _rows.Count == 0 && !_defaultValues)
            {
                return new RenderedSql(string.Empty, new List<ParameterSpec>());
            }

            // 渲染第一块（对齐批量分块语义：只交付首块 SQL 与参数）。
            // ★ D201：首块的**行数**必须与 Execute() 同源 —— Execute 走
            //   ResolveRowsPerBatch(_batchSize)（再按「方言单语句参数上限 ÷ 列数」封顶），
            //   这里若直接用 _batchSize，预览出来的就是一条**比真实首块更大、甚至越限**的 SQL
            //   （SQL Server 5 列 × 1000 行 = 5000 参数 > 2098；SQLite > 999）。
            //   预览与执行对不上时，用户看到的"将要执行的语句"从一开始就是假的。
            return RenderChunk(0, ResolveRowsPerBatch(_batchSize));
        }

        /// <summary>
        /// <b>OUTPUT 要求「一条 INSERT」，因此不能与分块共存</b>（构建期否决）。
        /// <para>
        /// <c>Output()</c> 用 <c>BuildNode(0, _rows.Count)</c> 把<b>全部行</b>塞进同一条 SQL：
        /// 行数一旦超过单块容量，参数数就越过方言硬限（SQL Server 2100 / SQLite 999），
        /// 执行期才在驱动里报错，离成因很远。更隐蔽的是显式 <c>.BatchSize(2)</c> 会被
        /// <b>静默忽略</b> —— 5 行仍只发 1 条 SQL，用户以为分了批。
        /// </para>
        /// <para>
        /// 空集合同理必须否决：没有任何行可插，<c>OUTPUT inserted</c> 拿不到任何值，
        /// 而渲染会产出没有 VALUES 的非法语句（空集合的常规路径是「不发 SQL 返回 0」，
        /// 那条语义无法承载 OUTPUT）。
        /// </para>
        /// </summary>
        private void EnsureOutputFitsSingleStatement()
        {
            // INSERT…SELECT 与全默认行本来就是一条语句，不涉及按行分块。
            if (_selectSource != null || _defaultValues || _rows == null)
            {
                return;
            }

            if (_rows.Count == 0)
            {
                throw new NotSupportedException(
                    "INSERT 的 .Values(rows) 是空集合，不能与 .Output(...) 组合："
                    + "没有任何行要插入，OUTPUT inserted 拿不到任何值，渲染出来会是一条缺 VALUES 的语句。"
                    + "请先确认集合非空；若集合可能为空，改用 .Values(rows).Execute()"
                    + "（空集返回 0 且不发 SQL），需要返回行时再按业务键查一次。",
                    "INSERT 批量与 OUTPUT",
                    _context.Dialect.Name,
                    null);
            }

            EnsureColumnsResolved();
            int capacity = ResolveRowsPerBatch(_batchSize);
            if (_rows.Count <= capacity)
            {
                return;
            }

            throw new NotSupportedException(
                "INSERT 的 .Values(rows) 共 " + _rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " 行，超过 .Output(...) 单条语句的容量 " + capacity.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " 行：OUTPUT 要求「一条 INSERT」才能把 inserted 值与行对应回来，"
                + "而这么多行必须分多条执行，.BatchSize(...) 在这里也会被忽略（它管的是分块，Output 管的是单条）。"
                + "两条出路：① 自己分批调用，每批不超过上面这个容量；"
                + "② 不要 Output，改用 .Values(rows).Execute() 或 ExecuteBulk(...)，需要回读行就按业务键再查一次。",
                "INSERT 批量与 OUTPUT",
                _context.Dialect.Name,
                null);
        }

        /// <summary>
        /// 追加 OUTPUT/RETURNING（INSERT 单参 = inserted，主计划 §5.4）。
        /// </summary>
        public OutputQuery<TResult> Output<TResult>(Expression<Func<T, TResult>> projection)
        {
            if (projection == null)
            {
                throw new ArgumentNullException("projection");
            }

            // V32 构建期门禁：MySQL / Oracle 没有 OUTPUT/RETURNING 语法，
            // 在这里（拿到 lambda 的那一刻）就否决，不拖到 ToRendered()。
            OutputCapabilityGuard.EnsureOutputSupported(_context.Dialect, "INSERT");

            // ★ OUTPUT 要求「一条 INSERT」，而 Values(rows) 默认是按批分成多条执行。
            //   下面 BuildNode(0, _rows.Count) 把**全部行**塞进同一条 SQL —— 行数一旦超过
            //   单块容量，参数数就会越过方言硬限（SQL Server 2100、SQLite 999），
            //   执行期才炸，而报错点在驱动里、离成因（Output 与分块互斥）很远。
            //   更隐蔽的是：显式 .BatchSize(2) 会被静默忽略，5 行仍只发 1 条 SQL。
            EnsureOutputFitsSingleStatement();

            OutputParseResult parsed = OutputProjectionParser.Parse(projection, _table, false);
            InsertNode node = BuildNode(0, _rows.Count);
            node.Output = parsed.Columns;

            return new OutputQuery<TResult>(
                _context, node, parsed.ResultProperties, parsed.Constructor, parsed.ConstructorParameters);
        }

        /// <summary>
        /// 执行并返回影响行数。
        /// <para>
        /// 批量 <c>Values(IEnumerable&lt;T&gt;)</c> 按 <see cref="BatchSize"/> 分块执行；
        /// 单行 <c>Values(T)</c> / <c>INSERT INTO SELECT</c> 一次性执行。
        /// </para>
        /// </summary>
        /// <summary>同步分块循环：每块一条多行 INSERT，返回总影响行数（D257 抽出，供事务与无事务两条路复用）。</summary>
        private int ExecuteChunksCore(int rowsPerBatch)
        {
            int total = 0;
            for (int start = 0; start < RenderBatchCount(); start += rowsPerBatch)
            {
                RenderedSql rendered = RenderChunk(start, rowsPerBatch);

                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Insert))
                {
                    total += command.ExecuteNonQuery();
                }
            }

            return total;
        }

        /// <summary>
        /// 执行并返回影响行数。
        /// <para>
        /// 批量 <c>Values(IEnumerable&lt;T&gt;)</c> 按 <see cref="BatchSize"/> 分块执行；
        /// 单行 <c>Values(T)</c> / <c>INSERT INTO SELECT</c> 一次性执行。
        /// </para>
        /// </summary>
        public int Execute()
        {
            int total = 0;

            // 操作级 AOP：多块插只发一次汇总（单块时 OperationScope 自己不发，避免与命令级重复）。
            using (_context.Aop.BeginOperation(SqlStatementKind.Insert))
            {
                ExecuteWithIdentityInsertWrap(delegate
                {
                    int rowsPerBatch = ResolveRowsPerBatch(_batchSize);

                    // ★ 单块不需要事务（一条 INSERT 天生原子）；分块才需要（D257）。
                    if (RenderBatchCount() <= rowsPerBatch)
                    {
                        total = ExecuteChunksCore(rowsPerBatch);
                        return;
                    }

                    using (Execution.WaahDBLTransaction transaction = _context.BeginTransaction())
                    {
                        try
                        {
                            total = ExecuteChunksCore(rowsPerBatch);
                            transaction.Commit();
                        }
                        catch
                        {
                            try
                            {
                                transaction.Rollback();
                            }
                            catch
                            {
                                // 回滚失败不覆盖原始异常（同 Upsert）。
                            }

                            throw;
                        }
                    }
                });
            }

            return total;
        }

        /// <summary>异步执行并返回影响行数（主计划 §4.18）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞调用线程 —— 其驱动把 <c>*Async</c> 实现成「同步执行 + 已完成 Task」。详见 <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task<int> ExecuteAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // ★ 操作级 AOP（D257）：与同步版对称 —— 此前异步没有这一层，
            //   多块插入只发每块一条语句级审计，那条「本次操作共 N 行」的汇总缺失。
            using (_context.Aop.BeginOperation(SqlStatementKind.Insert))
            {
                return await ExecuteAsyncCore(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary><see cref="ExecuteAsync"/> 的执行主体（操作级作用域已由调用方开启）。</summary>
        private async Task<int> ExecuteAsyncCore(CancellationToken cancellationToken)
        {
            int rowsPerBatch = ResolveRowsPerBatch(_batchSize);
            bool wrap = NeedsIdentityInsertWrap();

            if (wrap)
            {
                string tableRef = _context.Dialect.QuoteIdentifier(TargetTableName);
                await _context.Ado.ExecuteSqlAsync("SET IDENTITY_INSERT " + tableRef + " ON", null, cancellationToken)
                    .ConfigureAwait(false);
            }

            try
            {
                // ★ 单块不需要事务；分块才需要（D257，与同步版对称）。
                if (RenderBatchCount() <= rowsPerBatch)
                {
                    return await ExecuteChunksAsyncCore(rowsPerBatch, cancellationToken).ConfigureAwait(false);
                }

                using (Execution.WaahDBLTransaction transaction = _context.BeginTransaction())
                {
                    try
                    {
                        int total = await ExecuteChunksAsyncCore(rowsPerBatch, cancellationToken).ConfigureAwait(false);
                        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                        return total;
                    }
                    catch
                    {
                        try
                        {
                            // ★ 收尾用 <c>CancellationToken.None</c>（D258）：取消时回滚也必须完成 ——
                            //   用已取消的 token，RollbackAsync 第一句守卫就会抛，回滚根本不做，
                            //   而异常又被本 catch 吞掉，等于「取消成功、回滚静默跳过」。
                            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                        }
                        catch
                        {
                            // 回滚失败不覆盖原始异常（同 Upsert）。
                        }

                        throw;
                    }
                }
            }
            finally
            {
                if (wrap)
                {
                    string tableRef = _context.Dialect.QuoteIdentifier(TargetTableName);

                    // OFF 用 <c>CancellationToken.None</c>（D256）且**失败不覆盖原始异常**（D257）。
                    try
                    {
                        await _context.Ado.ExecuteSqlAsync("SET IDENTITY_INSERT " + tableRef + " OFF", null, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }
            }
        }

        /// <summary>异步分块循环（与 <see cref="ExecuteChunksCore"/> 逐句对称，只差 <c>await</c>）。</summary>
        private async Task<int> ExecuteChunksAsyncCore(int rowsPerBatch, CancellationToken cancellationToken)
        {
            int total = 0;
            for (int start = 0; start < RenderBatchCount(); start += rowsPerBatch)
            {
                RenderedSql rendered = RenderChunk(start, rowsPerBatch);

                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Insert))
                {
                    total += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            return total;
        }

        /// <summary>
        /// 校验「还没指定查询源」（D256）—— 供 <see cref="Values(T)"/> / <see cref="Values(IEnumerable{T})"/>
        /// 使用，与 <see cref="ValuesRaw"/> 里那段检查对称。
        /// <para>
        /// 只拦一半比完全不拦更危险：用户从 ValuesRaw 收到过明确报错，
        /// 会以为 Values 也安全，而那个实体是<b>静默丢弃</b>的。
        /// </para>
        /// </summary>
        private void EnsureNoSelectSource(string operation)
        {
            if (_selectSource != null)
            {
                throw new InvalidOperationException(
                    "Insert." + operation + " 不能与 From(...) 同时使用："
                    + "From 走 INSERT…SELECT（源是一整条查询），Values 给的是值行，两者无法共存"
                    + "（执行时 From 优先，值行会被静默丢弃）。二选一。");
            }
        }

        /// <summary>渲染一段行为一条 INSERT 语句（[start, start+count)）。</summary>
        private RenderedSql RenderChunk(int start, int count)
        {
            InsertNode node = BuildNode(start, count);

            return StatementCompiler.Compile(
                _context, node, null, "INSERT 分块渲染", StatementCompiler.GuardSet.CteOnly);
        }

        /// <summary>
        /// 执行分块总段数：INSERT INTO SELECT 恒 1 段；值插入按行数分块。
        /// </summary>
        private int RenderBatchCount()
        {
            if (_selectSource != null)
            {
                return 1;
            }

            // 全默认行恒一条语句（省略列形态没有行集合；Oracle 的枚举形态也只有那一行）。
            if (_defaultValues)
            {
                return 1;
            }

            return _rows.Count;
        }

        /// <summary>
        /// 计算每批可容纳的<b>行数</b>：受「配置的批大小」与方言「单条语句绑定参数上限」双限。
        /// <para>
        /// <b>为什么不能只按行数切</b>：多行 VALUES 的单批参数数 ≈ <c>行数 × 列数</c>。
        /// 只按 <c>_batchSize = 1000</c> 切，在宽表上会直接越过方言硬限 ——
        /// 实测 SQL Server 上 1000 行 × 4 列 = 4000 参数，抛
        /// <c>The incoming request has too many parameters … maximum of 2100</c>。
        /// 故按 <c>上限 / 列数</c> 再封顶一次（下限 1 行，避免除零或死循环）。
        /// </para>
        /// <para>
        /// 参数上限经 <see cref="IStatementParameterLimitDialect"/> 取；方言不实现（或返回 0）
        /// 视为无限制，行为与改动前一致。INSERT…SELECT 不分块，本方法不参与。
        /// </para>
        /// </summary>
        /// <param name="configuredBatchSize">调用方配置的批大小（&gt; 0）。</param>
        private int ResolveRowsPerBatch(int configuredBatchSize)
        {
            int rows = configuredBatchSize;

            IStatementParameterLimitDialect limit = _context.Dialect as IStatementParameterLimitDialect;
            if (limit == null || limit.MaxStatementParameterCount <= 0)
            {
                return rows;
            }

            int columnCount = _columns == null ? 0 : _columns.Count;
            if (columnCount <= 0)
            {
                return rows;
            }

            // 预留 1 个参数余量（D191）：SQL Server 的方言值已经改成**实测边界 2098**
            //（2098 通过、2099 与 2100 都被拒；sp_executesql 自占 2 个参数）。
            // 这里再留 1 个，是因为「边界值」只在「单列表 IN」这一种形状上量过，
            // 而宽表多行 INSERT 的参数拼装路径不同 —— 贴着上限撞运气的收益（每批多 1 行）
            // 远小于「构建期放行、执行时炸」的代价。
            int budget = limit.MaxStatementParameterCount;
            if (budget > 1)
            {
                budget -= 1;
            }

            int capped = budget / columnCount;
            if (capped < 1)
            {
                capped = 1;
            }

            return Math.Min(rows, capped);
        }

        /// <summary>
        /// <b>值审计</b>：对 [start, end) 每行的每个值回调 <c>db.Aop.AuditValue</c>，把结果写回参数节点。
        /// <para>
        /// <b>为什么改 <see cref="ParamNode.Value"/> 而不是重建节点</b>：渲染器是「访问到节点那一刻
        /// 才读 <c>Value</c>」，所以就地改值 = 改真正发出去的参数；而重建节点会留下一批
        /// 永远不会被访问的孤儿节点（虽然渲染器只收集访问到的节点、不会误发，但没必要）。
        /// </para>
        /// <para>
        /// 无订阅者时 <see cref="AuditValueBinder.IsActive"/> 为 false，这里<b>一次性返回</b>：
        /// 不读属性、不建对象、不改节点。
        /// </para>
        /// </summary>
        /// <param name="start">起始行（含）。</param>
        /// <param name="end">结束行（不含）。</param>
        private void ApplyAuditValues(int start, int end)
        {
            AuditValueBinder binder = AuditValueBinder.Create(_context, AopAuditKind.Insert, _table, _slot);
            if (!binder.IsActive)
            {
                return;
            }

            for (int i = start; i < end; i++)
            {
                IList<SqlNodeBase> row = _rows[i];
                object entity = _entities == null || i >= _entities.Count ? null : _entities[i];

                for (int c = 0; c < row.Count && c < _columnInfos.Count; c++)
                {
                    ParamNode node = row[c] as ParamNode;
                    if (node == null)
                    {
                        continue;   // 非参数形态（理论上不该出现）⇒ 不改，交给渲染器
                    }

                    node.Value = binder.Apply(_columnInfos[c], entity, i, node.Value);
                }
            }
        }

        private InsertNode BuildNode(int start, int count)
        {
            // 兜底：无论走哪条构造路径，都在此保证「定义只落在顶层」。
            // With / From 已各自调用过，这里是幂等的第三次机会 —— 将来新增构造入口不会漏。
            HoistSourceWith();

            // INSERT INTO SELECT：列 + SELECT 源（不分块）。
            if (_selectSource != null)
            {
                InsertNode insertSelect = new InsertNode(
                    FromNode.ForTarget(TargetSchema, TargetTableName, _slot),
                    _columns,
                    _rows);
                insertSelect.SelectSource = _selectSource;
                insertSelect.IgnoreConflicts = _ignoreConflicts;
                ApplyWith(insertSelect);
                return insertSelect;
            }

            // 全默认行（省略列形态）：列与行都是空的，由节点的 DefaultValues 标志让渲染器自己写语法。
            // Oracle 的 EnumerateColumns 形态不走这里 —— 它在 DefaultValues() 里已补齐列与一行 DEFAULT。
            if (_defaultValues && _defaultValuesForm != InsertDefaultValuesForm.EnumerateColumns)
            {
                InsertNode defaults = new InsertNode(
                    FromNode.ForTarget(TargetSchema, TargetTableName, _slot),
                    new List<ColumnNode>(),
                    new List<IList<SqlNodeBase>>());
                defaults.DefaultValues = true;
                ApplyWith(defaults);
                return defaults;
            }

            if (_columns == null || _rows.Count == 0)
            {
                throw new InvalidOperationException("Insert 需要 Columns（或可自动推断） + 至少一行 Values。");
            }

            // 取 [start, start+count) 一段行。
            int end = Math.Min(start + count, _rows.Count);
            IList<IList<SqlNodeBase>> chunk = new List<IList<SqlNodeBase>>(end - start);
            for (int i = start; i < end; i++)
            {
                chunk.Add(_rows[i]);
            }

            // 值审计：只遍历本块的行（分块执行时每块各审一次，时间戳各块独立）。
            ApplyAuditValues(start, end);

            InsertNode node = new InsertNode(
                FromNode.ForTarget(TargetSchema, TargetTableName, _slot),
                _columns,
                chunk);
            node.IgnoreConflicts = _ignoreConflicts;
            ApplyWith(node);
            return node;
        }

        /// <summary>
        /// 未显式 <see cref="Columns"/> 时，自动推断插入列 = 全部<b>非自增</b>列
        /// （自增列含自增主键由数据库生成，不参与插入）。与 <see cref="UpsertBuilder{T}"/>
        /// 的列推断同源（V71 收敛批量插入时把该能力下放到普通 INSERT）。
        /// </summary>
        private void EnsureColumnsResolved()
        {
            if (_columns != null)
            {
                return;
            }

            _columns = new List<ColumnNode>();
            _columnInfos = new List<ColumnInfo>();

            for (int i = 0; i < _table.Columns.Count; i++)
            {
                ColumnInfo column = _table.Columns[i];

                // ★ 临时表目标：自增列也参与插入。
                //   临时表的主要用途是「把一批带 Id 的数据搬进来」，跳过自增列会让行全部变成
                //   数据库生成的序号 —— 数据能写进去，但全是错的。
                //   （临时表的 DDL 保留了自增属性；SQL Server 上由 IDENTITY_INSERT 包裹放行 ——
                //    ⚠️ <b>这句话目前只对多行 VALUES 通道成立</b>。ExecuteBulk 那条链有没有包，
                //    我试过加外层包裹，结果把「临时表_批量灌数」两条真库用例弄红了（bulk 反而失败），
                //    说明这条链的 identity 处理与多行 VALUES 不同（可能是 DDL 建表时就没带 / 或包裹要放在更里层）。
                //    <b>未查清，标为待复现</b> —— 见 D256 的「未完成」小节。）
                if (column.IsIdentity && !IsTempTarget)
                {
                    continue;
                }

                _columns.Add(new ColumnNode(null, column.ColumnName));
                _columnInfos.Add(column);
            }

            if (_columns.Count == 0)
            {
                throw new InvalidOperationException(
                    "实体 " + _table.EntityType.Name + " 无可插入列：未显式 .Columns(...) 时自动排除自增列后为空。"
                    + "请显式 .Columns(new { t.X }) 声明要插入的列。");
            }
        }

        /// <summary>
        /// 驱动专有批量通道的前置守卫：必须有过 <c>Values(...)</c> 实体直传（D197）。
        /// <para>
        /// <c>ValuesRaw</c> 与 <c>From(INSERT INTO SELECT)</c> 都没有实体行，而 bulk 通道
        /// 直接读实体对象 —— 让它们走到执行期才炸（甚至先报「未配置连接工厂」）属于远距离报错，
        /// 这里在构造期口径上提前拒绝。
        /// </para>
        /// </summary>
        private void EnsureEntitiesForBulk(string operation)
        {
            if (_entities != null)
            {
                return;
            }

            throw new InvalidOperationException(
                operation + " 要求 .Values(...) 实体直传：驱动专有通道直接读实体对象，"
                + "而 ValuesRaw / From(INSERT INTO SELECT) 没有实体行。"
                + "请改用 .Values(rows).Execute()，或把数据装成实体后走 .Values(rows)." + operation + "(...)。");
        }

        /// <summary>
        /// <b>批量插入的驱动专有通道（V71/V72）</b>：走方言专属的批量灌入 API —— SQL Server 的
        /// SqlBulkCopy、PostgreSQL 的 COPY、MySQL 的 MySqlBulkCopy、Oracle 的数组绑定。
        /// <para>
        /// 实现经 <see cref="IBulkInsertDialect"/> 由 provider 提供（核心层 0 驱动依赖，D37）。
        /// 通道选择与降级由 <see cref="BulkConfig.Strategy"/> 决定（V72 三段策略）：
        /// </para>
        /// <list type="bullet">
        /// <item><see cref="BulkStrategy.ForceBulkCopy"/>（默认）：只用原生通道，失败即抛
        /// <see cref="WaahDBLBulkException"/>，绝不降级。</item>
        /// <item><see cref="BulkStrategy.ForceMultiRow"/>：只用多行 VALUES，永不碰原生通道。</item>
        /// <item><see cref="BulkStrategy.Auto"/>：优先原生通道，仅在「零数据写入前的启动期失败」才降级，
        /// 降级结果经 <see cref="BulkResult.WasFallback"/> 可观测。</item>
        /// </list>
        /// <para>
        /// <b>降级成立的充要条件只有一条</b>：失败发生在零数据写入之前（<see cref="BulkPhase.Handshake"/>）。
        /// 零数据 → 降级安全（重插不重复）；有数据 → 降级 = 重复插入 = 脏数据 → 必须抛。
        /// </para>
        /// <para>
        /// 要求 <c>.Values(...)</c> 实体直传（实体是驱动 API 的唯一取值来源）。列未显式声明时自动排除自增列。
        /// </para>
        /// </summary>
        /// <param name="config">批量配置（策略 / 分块大小 / 降级判定钩子）。null 时取默认（ForceBulkCopy）。</param>
        /// <returns>含受影响行数、实际通道、降级原因的 <see cref="BulkResult"/>。</returns>
        public BulkResult ExecuteBulk(BulkConfig config)
        {
            EnsureNotDefaultValues("ExecuteBulk");
            EnsureNotIgnoreConflicts("ExecuteBulk");

            if (config == null)
            {
                config = new BulkConfig();
            }

            // 批量通道要求列清晰（显式或自动推断）、且不含自增列。
            EnsureColumnsResolved();
            EnsureHasRows();
            EnsureEntitiesForBulk("ExecuteBulk");

            // ★ G3：无活动事务时自开一层，保证「整批要么全插、要么全不插」。
            //
            // 此前本方法只 _context.GetOpenTransaction()（取已有事务，可能为 null）就直接灌数据，
            // 而 SQL Server 的原生通道用 SqlBulkCopyOptions.Default（**不带** UseInternalTransaction，
            // 注释里的初衷是「能加入外层事务」）—— 于是没有外层事务时，中途失败会留下部分行且不可回滚。
            // BatchUpdate / BatchDelete 早就是「无事务则自开、全成或全滚」，这里对齐。
            //
            // 注意：自开后调的是 ExecuteBulkCore（纯执行主体），**不能**调 ExecuteBulkInTransaction ——
            // 后者会按能力位强制改写通道（SQLite/MySQL 一律走多行 VALUES），把「无原生通道」
            // 「ForceBulkCopy 该抛」等策略语义吞掉（实测会让 3 条策略用例失效）。
            // ★ B21 / D311：<b>操作级 AOP 作用域</b>。这三个批量入口此前一个都没包，
            //   于是批量插入在审计链上是「瞎」的：
            //   · 命令级事件的 <c>OperationId</c> 恒为 null（<c>AopDbCommand</c> 从 <c>CurrentScope</c> 取）；
            //   · 操作级 <c>OperationExecuted</c> 一次都不发（<c>Aop</c> 在 <c>snapshot.Count <= 1</c> 时直接 return）；
            //   · <c>AuditValue</c> 的「行 × 列」回调没有 id ⇒ 恰恰在最需要聚合的地方失效。
            //   与 <c>Execute()</c>（本文件 :1224）同一个包裹位置；原生通道本就不发语句级事件
            //   （<c>Aop</c> 有明文声明），这一处只补「作用域」。
            using (_context.Aop.BeginOperation(SqlStatementKind.Insert))
            {
                // ★ 非事务性原生通道（MySQL 的 LOAD DATA）**不能**自开事务：
                //   它一遇事务就在握手期拒绝，而 BulkConfig 默认策略是 ForceBulkCopy（不降级）
                //   ⇒ 自开事务会把这个 API 变成「必然抛异常」。
                //   物理上也确实无法原子（LOAD DATA 自身隐式提交），所以这里如实执行、不假装能原子。
                if (_context.GetOpenTransaction() != null || UsesNonTransactionalNativeChannel(config))
                {
                    return ExecuteBulkCore(config);
                }

                using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
                {
                    try
                    {
                        BulkResult result = ExecuteBulkCore(config);
                        tx.Commit();
                        return result;
                    }
                    catch
                    {
                        try
                        {
                            tx.Rollback();
                        }
                        catch
                        {
                            // 回滚失败不覆盖原始异常（D258）。
                        }
                        throw;
                    }
                }
            }
        }

        /// <summary>
        /// 本次调用是否会走「<b>非事务性</b>原生批量通道」（当前只有 MySQL 的 LOAD DATA）。
        /// <para>
        /// 怎么判：方言实现了 <see cref="IBulkInsertDialect"/>（有原生通道），
        /// 但能力位 <c>SupportsTransactionalBulk</c> 为 false（通道在事务内会隐式提交、故拒绝参与事务）。
        /// </para>
        /// <para>
        /// <b>为什么入口层要看它</b>：入口会在「无活动事务」时自开一层以保证整批原子（G3）。
        /// 但对这类通道，自开事务的结果是<b>必然失败</b>（握手期拒绝），
        /// 而默认策略 <c>ForceBulkCopy</c> 又不允许降级 ⇒ 整个 API 不可用。
        /// 故此类方言不自开事务，直接执行 —— 它本来也无法原子，
        /// 要原子请用 <c>Execute()</c>（多行 VALUES，自带事务）。
        /// </para>
        /// </summary>
        private bool UsesNonTransactionalNativeChannel(BulkConfig config)
        {
            // 明确要求多行 VALUES 时，本次根本不会碰原生通道。
            if (config.Strategy == BulkStrategy.ForceMultiRow)
            {
                return false;
            }

            return _context.Dialect is IBulkInsertDialect
                && !_context.Dialect.Capabilities.SupportsTransactionalBulk;
        }

        /// <summary>
        /// <see cref="ExecuteBulk"/> 的<b>执行主体</b>（假定事务决策已由调用方完成）。
        /// <para>
        /// 拆出来是为了让「事务决策」与「通道执行」分离：<see cref="ExecuteBulkInTransaction"/>
        /// 自开事务后会回调 <see cref="ExecuteBulk"/>，此时已有活动事务 ⇒ 直接落到本方法，不会递归。
        /// </para>
        /// </summary>
        private BulkResult ExecuteBulkCore(BulkConfig config)
        {
            IBulkInsertDialect bulkDialect = _context.Dialect as IBulkInsertDialect;

            // ★ D352：<b>回写自增 Id 走独立路径</b>，必须放在最前面 ——
            //   两个理由：
            //   ① 它<b>不依赖原生通道</b>（走多行 VALUES + RETURNING），
            //      放后面会被「方言没有原生通道」的检查直接拦掉（SQLite 就是这么红的第一版）；
            //   ② 它必须<b>优先于 ForceMultiRow</b> —— 两者都走多行 VALUES，但只有这条带返回子句。
            //   ★ 守卫（转换器 / 空串 / 长度）在那个方法内部跑，与主路径同口径。
            if (config.ReturnIdentity)
            {
                return ExecuteBulkWithIdentity(config);
            }

            // 强制多行 VALUES：不走原生通道。
            if (config.Strategy == BulkStrategy.ForceMultiRow)
            {
                return ExecuteBulkViaValues(config);
            }

            // 方言压根没有原生通道（如 SQLite）。
            if (bulkDialect == null)
            {
                return HandleNoChannel(config);
            }

            // ★ D187：批量通道不经过 ParameterBinder，只在上面那处堵会漏掉这半个缺口。
            //   ⚠️ BulkRows() 会跑审计/值改写（每格恰一次），只能求值一遍 —— 下面直接复用它，
            //   否则审计回调会被触发两次（AuditBulkChannelTests 会当场判红）。
            // ★ D358：<b>值转换器不再在这里否决</b>。原生通道的取值已收口到
            //   <c>BulkValueNormalizer.Normalize(column, value)</c>（五家 provider 全走它），
            //   转换器按列应用、列类型取 <c>ProviderType</c> —— 与参数通道逐字同口径。
            //   原先的 <c>ConverterBulkGuard</c> 是「通道不应用转换器」时的否决；
            //   前提消失后它只会误伤（例如 <c>string → byte[]</c>）。

            IList<object> bulkRows = BulkRows();
            EmptyStringWriteGuard.RequireRows(_context.Dialect, "批量插入", _columnInfos, bulkRows);

            // ★ <b>长度在原生通道上还要再判一次</b>（P43 / B10）：参数收集器那道守卫判的是
            //   <c>Values()</c> 那一刻的<b>值快照</b>，而这里交给驱动的是 <c>_entities</c> 里的
            //   <b>对象引用</b>（无 AOP 时 <c>BulkRows()</c> 直接返回原对象）。
            //   调用方在 <c>Values()</c> 之后改同一个对象（复用实体 / 循环里改同一实例 / 先挂链后填值），
            //   于是「守卫看旧值、驱动发新值」—— 真库上静默截断落库，API 报成功。
            //   ★ 与上一行 <see cref="EmptyStringWriteGuard"/> 是同一层次的两条：它判空串、
            //   这里判长度，两者都必须落在「最终交给驱动的那份行集合」上。
            //   ★ 不要因为「参数收集器已经判过」就删掉本行 —— 那是另一个时刻、另一份数据。
            ColumnLengthGuard.RequireRows(_columnInfos, bulkRows, "批量插入");

            // 有原生通道：尝试执行，捕获失败后按策略+阶段裁决。
            try
            {
                System.Data.Common.DbTransaction transaction = _context.GetOpenTransaction();

                // ★ MySQL 的 MySqlBulkCopy 走 LOAD DATA LOCAL INFILE，在事务内会隐式提交
                // （绕过外层事务的原子性）。故 MySQL + 活动事务时禁用原生通道：
                // ForceBulkCopy 抛（握手期，Auto 可降级回多行 VALUES）。
                if (transaction != null && !_context.Dialect.Capabilities.SupportsTransactionalBulk)
                {
                    throw new BulkHandshakeException(
                        "方言 " + _context.Dialect.Name + " 的原生批量通道（LOAD DATA LOCAL INFILE）在事务内会隐式提交，"
                        + "无法参与外层事务的原子性，故禁用。请用 BulkStrategy.Auto 降级回多行 VALUES，"
                        + "或改用 .ExecuteBulkInTransaction(...) 走多行 VALUES 通道。",
                        null);
                }

                int rows = bulkDialect.BulkInsert(
                    _context.GetOpenConnection(IsTempTarget),
                    transaction,
                    TargetSchema,
                    TargetTableName,
                    _columnInfos,
                    bulkRows);

                return new BulkResult
                {
                    AffectedRows = rows,
                    PathUsed = BulkPath.NativeBulk,
                    FallbackReason = null
                };
            }
            catch (Exception ex)
            {
                return HandleBulkFailure(config, ex);
            }
        }

        /// <summary>
        /// <b>批量插入并回写自增 Id</b>（<see cref="BulkConfig.ReturnIdentity"/>，D351）。
        /// <para>
        /// <b>三个构建期前提</b>（任一不满足就抛，不降级）：
        /// </para>
        /// <list type="number">
        /// <item>方言实现了 <see cref="Dialect.IBulkInsertIdentityDialect"/>；</item>
        /// <item>目标表<b>恰好一个</b>自增列（复合主键没有 identity，无从回写）；</item>
        /// <item>该列的载体是整型（<c>Convert.ChangeType</c> 能转过去）。</item>
        /// </list>
        /// <para>
        /// ★ <b>回填只按位置</b>：不比较任何业务值 —— 库端把 <c>1.23456</c> 存成 <c>1.23</c>
        /// 完全不影响结果（见 <see cref="Execution.IdentityMatcher"/> 的类注释）。
        /// </para>
        /// </summary>
        private BulkResult ExecuteBulkWithIdentity(BulkConfig config)
        {
            // ★ 守卫与主路径<b>同口径</b>（顺序也一致：空串 → 长度）。
            //   转换器不再需要否决 —— 方言各自的取值入口都调
            //   <c>BulkValueNormalizer.Normalize(column, value)</c>（D358）。

            IList<object> bulkRows = BulkRows();
            EmptyStringWriteGuard.RequireRows(_context.Dialect, "批量插入", _columnInfos, bulkRows);
            ColumnLengthGuard.RequireRows(_columnInfos, bulkRows, "批量插入");

            Dialect.IBulkInsertIdentityDialect identityDialect =
                _context.Dialect as Dialect.IBulkInsertIdentityDialect;

            if (identityDialect == null)
            {
                throw new NotSupportedException(
                    "方言 " + _context.Dialect.Name + " 不支持在批量插入时回写自增 Id"
                    + "（BulkConfig.ReturnIdentity = true）。"
                    + "支持该能力的方言：" + "PostgreSQL / Oracle / SQL Server / MySQL / SQLite"
                    + "（各自的返回机制不同，见文档）。"
                    + "若只想拿 Id 而不必一次批量，可改用 .Output(...) 的单条路径。");
            }

            if (_table.IdentityColumns == null || _table.IdentityColumns.Count != 1)
            {
                throw new NotSupportedException(
                    "实体 " + _table.EntityType.Name + " 的自增列数为 "
                    + (_table.IdentityColumns == null
                        ? "0"
                        : _table.IdentityColumns.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    + "，BulkConfig.ReturnIdentity 要求<b>恰好一个</b>自增列。"
                    + "复合主键没有 identity 列，无从回写。");
            }

            Metadata.ColumnInfo identityColumn = _table.IdentityColumns[0];

            IReadOnlyList<long> ids = identityDialect.BulkInsertReturningIdentity(
                _context.GetOpenConnection(IsTempTarget),
                _context.GetOpenTransaction(),
                TargetSchema,
                TargetTableName,
                _columnInfos,
                bulkRows,
                identityColumn);

            Execution.IdentityMatcher.ApplyByIndex(bulkRows, identityColumn, ids);

            return new BulkResult
            {
                AffectedRows = ids.Count,
                // ★ D356：<b>由方言声明</b>走了哪条通道，不在这里写死 MultiRowValues ——
                //   SQL Server 是「SqlBulkCopy 灌 staging + MERGE」，写死会让调用方误判吞吐。
                PathUsed = identityDialect.PathUsed,
                FallbackReason = null,
                IdentitySource = identityDialect.IdentitySource,
                Identities = ids
            };
        }

        /// <summary>
        /// 批量插入驱动专有通道的<b>异步版</b>（G4）。
        /// <para>
        /// <b>此前是假异步</b>：一行 <c>Task.FromResult(ExecuteBulk(config))</c> ——
        /// 整个批量插入在<b>调用线程</b>上同步跑完才返回 Task，<c>await</c> 时什么都没让出。
        /// </para>
        /// <para>
        /// <b>现在的行为</b>：
        /// <list type="bullet">
        /// <item>多行 VALUES 路径（ForceMultiRow / 无原生通道 / Auto 降级）⇒ 逐批
        /// <c>ExecuteNonQueryAsync</c>，<b>真异步</b>，与方言无关；</item>
        /// <item>原生通道 ⇒ 方言实现 <see cref="IBulkInsertAsyncDialect"/> 时走真异步
        /// （SQL Server 的 <c>WriteToServerAsync</c>）；未实现的方言（MySQL LOAD DATA /
        /// Oracle 数组绑定 —— 驱动本身没有异步 API）<b>如实回退同步</b>，不是「假装异步」。</item>
        /// <item>事务：无活动事务时自开一层（与同步版 <see cref="ExecuteBulk"/> 对齐），
        /// 失败自动回滚。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="config">批量配置。null 时取默认。</param>
        /// <param name="cancellationToken">取消令牌（透传给驱动异步 API）。</param>
        /// <returns>批量结果。</returns>
        /// <remarks>★ SQLite 上会同步阻塞调用线程 —— 其驱动把 <c>*Async</c> 实现成「同步执行 + 已完成 Task」。详见 <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。</remarks>
        public async Task<BulkResult> ExecuteBulkAsync(BulkConfig config, CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureNotDefaultValues("ExecuteBulkAsync");
            EnsureNotIgnoreConflicts("ExecuteBulkAsync");

            if (config == null)
            {
                config = new BulkConfig();
            }

            EnsureColumnsResolved();
            EnsureHasRows();
            EnsureEntitiesForBulk("ExecuteBulkAsync");

            // ★ B21 / D311：操作级 AOP 作用域（与 ExecuteBulk / Execute 同一处包裹）。
            //   `using` 在 async 方法里会编译成 try/finally，作用域覆盖到 await 之后，
            //   所以批量通道的整批语句共用同一个 OperationId。
            using (_context.Aop.BeginOperation(SqlStatementKind.Insert))
            {
                // 无活动事务 → 自开一层，保证整批原子（与同步版 ExecuteBulk 一致）。
                // 例外：非事务性原生通道（MySQL LOAD DATA）自开事务只会让它拒绝执行，见同步版注释。
                if (_context.GetOpenTransaction() == null && !UsesNonTransactionalNativeChannel(config))
                {
                    using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
                    {
                        try
                        {
                            BulkResult result = await ExecuteBulkCoreAsync(config, cancellationToken).ConfigureAwait(false);

                            // ★ B35 / D316：<b>异步方法里不能做同步阻塞提交</b>（D230 的原文是
                            //   「签名是 async、行为是 sync」）。这里原本是同步 `tx.Commit()`：
                            //   在一个 async 方法里同步等数据库往返 —— 线程被占着，取消也传递不进去。
                            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                            return result;
                        }
                        catch
                        {
                            try
                            {
                                // ★ B33 同口径：回滚用 None（取消时也必须真的回滚）。
                                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                            }
                            catch
                            {
                                // 回滚失败不覆盖原始异常（D258）。
                            }
                            throw;
                        }
                    }
                }

                return await ExecuteBulkCoreAsync(config, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// <see cref="ExecuteBulkAsync"/> 的执行主体（事务决策已由调用方完成）。
        /// 与 <see cref="ExecuteBulkCore"/> 一一对应，区别只在「能异步的地方真的异步」。
        /// </summary>
        private async Task<BulkResult> ExecuteBulkCoreAsync(BulkConfig config, CancellationToken cancellationToken)
        {
            IBulkInsertDialect bulkDialect = _context.Dialect as IBulkInsertDialect;

            // ★ D356：<b>回写自增 Id 的异步入口</b>。此前<b>只有同步版</b>有这条分支 ——
            //   异步调用会静默走原生通道 / 多行 VALUES，返回 IdentitySource = None、
            //   Identities = null、实体 Id 仍是 0。**用户以为拿到了 Id，实际什么都没有**
            //   （P-01「多出口只修一处」的经典形状，与 B54/B55 同形）。
            //   ★ 位置与同步版一致：在 ForceMultiRow 与「无原生通道」两处判断<b>之前</b>。
            //   ★ 这里<b>同步执行</b>：5 家的 IdentityBulk 实现都建立在同步 ADO 之上
            //   （RETURNING / OUTPUT 的读法是同步的），没有可用的异步等价物。
            //   与 <c>SqlBulkCopy</c> 无异步 API 的处置一致（D305）：同步执行，但在<b>写库之前</b>查取消。
            //   ★ 写完<b>不再</b>查取消：同步通道无法中途打断，此时若抛取消，
            //   调用方既丢掉了已经拿到的 Id、又不知道数据到底写没写 —— 比不抛更危险。
            if (config.ReturnIdentity)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ExecuteBulkWithIdentity(config);
            }

            // 强制多行 VALUES：真异步。
            if (config.Strategy == BulkStrategy.ForceMultiRow)
            {
                return await ExecuteBulkViaValuesAsync(config, cancellationToken).ConfigureAwait(false);
            }

            // 方言没有原生通道（如 SQLite）：多行 VALUES 真异步。
            if (bulkDialect == null)
            {
                return await ExecuteBulkViaValuesAsync(config, cancellationToken).ConfigureAwait(false);
            }

            // ★ D187：与同步版一致 —— 原生通道不经过参数绑定，空串要在这里挡。
            //   BulkRows() 只求值一遍（审计回调每格恰一次），下面复用同一份集合。
            //   ⚠️ 转换器<b>不再</b>否决（D358）：五家 provider 的取值都收口到
            //   <c>BulkValueNormalizer.Normalize(column, value)</c>。

            IList<object> bulkRows = BulkRows();
            EmptyStringWriteGuard.RequireRows(_context.Dialect, "批量插入", _columnInfos, bulkRows);

            // ★ 长度守卫的第二个落点（P43 / B10）：与同步版同一处、同一判据。
            //   <c>ExecuteBulkAsync</c> 是**独立实现**（不是对 <c>ExecuteBulk</c> 的包装），
            //   只在同步版加就等于把异步版留成缺口 —— 本仓库 P-01 的经典形状。
            ColumnLengthGuard.RequireRows(_columnInfos, bulkRows, "批量插入");

            try
            {
                System.Data.Common.DbTransaction transaction = _context.GetOpenTransaction();

                if (transaction != null && !_context.Dialect.Capabilities.SupportsTransactionalBulk)
                {
                    throw new BulkHandshakeException(
                        "方言 " + _context.Dialect.Name + " 的原生批量通道（LOAD DATA LOCAL INFILE）在事务内会隐式提交，"
                        + "无法参与外层事务的原子性，故禁用。请用 BulkStrategy.Auto 降级回多行 VALUES，"
                        + "或改用 .ExecuteBulkInTransaction(...) 走多行 VALUES 通道。",
                        null);
                }

                int rows;
                IBulkInsertAsyncDialect asyncDialect = _context.Dialect as IBulkInsertAsyncDialect;
                if (asyncDialect != null)
                {
                    rows = await asyncDialect.BulkInsertAsync(
                        _context.GetOpenConnection(IsTempTarget),
                        transaction,
                        TargetSchema,
                        TargetTableName,
                        _columnInfos,
                        bulkRows,
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // 驱动没有原生异步 API（MySQL MySqlBulkCopy / Oracle 数组绑定）。
                    // 这是驱动能力限制：核心层无法在此伪造异步，如实同步执行。
                    //
                    // ★ B36 / D316：<b>但至少要尊重取消</b>。此前这里一句取消检查都没有 ——
                    //   调用方 `cts.Cancel()` 之后 `ExecuteBulkAsync` 照常成功返回，
                    //   下面那句 `catch (OperationCanceledException)` 永远接不到东西。
                    //   也就是说：**签名承诺可取消，行为是不可取消**（与 D230 同一类）。
                    cancellationToken.ThrowIfCancellationRequested();

                    rows = bulkDialect.BulkInsert(
                        _context.GetOpenConnection(IsTempTarget),
                        transaction,
                        TargetSchema,
                        TargetTableName,
                        _columnInfos,
                        bulkRows);

                    // 执行完再补一次：同步通道<b>无法中途打断</b>（驱动不提供），
                    // 但「数据已写入 + 调用方已取消」必须<b>如实报取消</b>，
                    // 不能假装成功让调用方拿一份它已经放弃的结果继续往下走。
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return new BulkResult
                {
                    AffectedRows = rows,
                    PathUsed = BulkPath.NativeBulk,
                    FallbackReason = null
                };
            }
            catch (System.OperationCanceledException)
            {
                // 取消不是「通道故障」——不降级、不包装，原样抛给调用方。
                // （若在这里包成 WaahDBLBulkException，调用方就无法用 catch OperationCanceledException 收口。）
                throw;
            }
            catch (Exception ex)
            {
                return await HandleBulkFailureAsync(config, ex, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary><see cref="HandleBulkFailure"/> 的异步版：降级回多行 VALUES 时走 <c>ExecuteNonQueryAsync</c>。</summary>
        private async Task<BulkResult> HandleBulkFailureAsync(
            BulkConfig config, Exception ex, CancellationToken cancellationToken)
        {
            if (config.Strategy == BulkStrategy.ForceBulkCopy)
            {
                throw new WaahDBLBulkException(
                    "批量插入原生通道失败（方言 " + _context.Dialect.Name + "）：" + ex.Message,
                    ClassifyPhase(ex),
                    _context.Dialect.Name,
                    ex);
            }

            BulkPhase phase = ClassifyPhase(ex);
            if (IsSafeToFallback(config, ex, phase))
            {
                // ★ <b>与同步版逐字对齐</b>（P43）：同步版走
                //   <c>ExecuteBulkViaValuesInOwnTransactionIfNeeded</c>（无事务就自开一层），
                //   异步版原先直接调 <c>ExecuteBulkViaValuesCoreAsync</c>。
                //   差别只在「入口层有没有自开事务」这一种情形 —— 而那恰恰是 MySQL 的常态：
                //   <c>SupportsTransactionalBulk=false</c> ⇒ <see cref="ExecuteBulkAsync"/> 故意不自开
                //   （否则 LOAD DATA 自己会隐式提交、白开一层）。于是「原生通道在可降级阶段失败 ⇒
                //   降级回多行 VALUES」就变成了<b>每块独立自动提交</b>：第 3 块炸掉时，前 2 块
                //   已经落库且无法回滚 —— 半批脏数据，而调用方看到的只是一条异常。
                //   这正是 AGENTS §1.1「同一不变式、多出口只修一处」记过 16 次的那个形态。
                int rows = await ExecuteBulkViaValuesInOwnTransactionIfNeededAsync(config, cancellationToken)
                    .ConfigureAwait(false);
                return new BulkResult
                {
                    AffectedRows = rows,
                    PathUsed = BulkPath.MultiRowValues,
                    FallbackReason = phase == BulkPhase.Handshake
                        ? ex.Message
                        : "原生通道执行期失败，已按用户 IsSafeToFallback 钩子降级：" + ex.Message
                };
            }

            throw new WaahDBLBulkException(
                "批量插入原生通道在数据写入后失败（方言 " + _context.Dialect.Name + "），"
                + "降级回多行 VALUES 会造成重复插入，故拒绝降级：" + ex.Message,
                phase,
                _context.Dialect.Name,
                ex);
        }

        /// <summary>
        /// <b>批量插入的事务版</b>（V73）：自开一层事务 → 批量插入 → 提交，失败自动回滚，
        /// 保证整批数据<b>要么全插入、要么全不插入</b>的原子性。
        /// <para>
        /// 与「先 <c>db.BeginTransaction()</c> 再 <see cref="ExecuteBulk"/>」的差别：
        /// 本方法把「开事务 / 提交 / 回滚」三件事收拢成一个原子单元，调用方无需手管事务生命周期。
        /// </para>
        /// <para>
        /// <b>实现策略</b>：按方言能力位 <c>Dialect.Capabilities.SupportsTransactionalBulk</c> 选择通道 ——
        /// 能力位为 true 时（SQL Server 三参 SqlBulkCopy / Oracle 命令绑事务 / PostgreSQL COPY 并入当前事务）
        /// 走<b>原生 bulk 通道</b>保吞吐，且已随本方法开的事务原子化；能力位为 false 时
        /// （MySQL 的 LOAD DATA LOCAL INFILE 隐式提交、SQLite 无原生通道）则<b>强制走多行 VALUES</b>
        /// 通道（<see cref="BulkPath.MultiRowValues"/>）——多行 VALUES 经内部命令工厂自动挂到本方法开的事务上，
        /// 原子性由 ADO.NET 保证。无论哪条路径，失败都自动 <c>Rollback</c>、成功才 <c>Commit</c>。
        /// </para>
        /// </summary>
        /// <param name="config">批量配置（分块大小生效；策略项在本方法内被覆盖为事务安全路径）。null 时取默认。</param>
        /// <returns>含受影响行数、实际通道（能力位为真时为 <see cref="BulkPath.NativeBulk"/>，否则 <see cref="BulkPath.MultiRowValues"/>）的 <see cref="BulkResult"/>。</returns>
        public BulkResult ExecuteBulkInTransaction(BulkConfig config)
        {
            EnsureNotDefaultValues("ExecuteBulkInTransaction");
            EnsureNotIgnoreConflicts("ExecuteBulkInTransaction");

            if (config == null)
            {
                config = new BulkConfig();
            }

            EnsureColumnsResolved();
            EnsureHasRows();
            EnsureEntitiesForBulk("ExecuteBulkInTransaction");

            // ★ B21 / D311：操作级 AOP 作用域（与 ExecuteBulk / Execute 同一处包裹）。
            using (_context.Aop.BeginOperation(SqlStatementKind.Insert))
            {
                using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
                {
                    try
                    {
                        // ★ D356：<b>ReturnIdentity 必须优先于「能力分支」</b>。
                        //   否则 MySQL / SQLite（SupportsTransactionalBulk = false）会落到下面的 else，
                        //   走 ExecuteBulkViaValuesCore —— 那条不带返回子句 ⇒ ReturnIdentity 被<b>静默忽略</b>，
                        //   结果里 IdentitySource = None、Identities = null，而调用方以为拿到了 Id。
                        //   ★ <b>提前返回</b>（而不是把 Id 字段一路搬到下面那个 BulkResult）：
                        //   回写通道的返回值本身就带齐了 AffectedRows / PathUsed / IdentitySource / Identities，
                        //   再搬一遍就是「同一份结论写两处」—— 那正是 P-01 长出来的地方。
                        if (config.ReturnIdentity)
                        {
                            BulkResult identityResult = ExecuteBulkWithIdentity(config);
                            tx.Commit();
                            return identityResult;
                        }

                        int rows;
                        BulkPath pathUsed;
                        if (_context.Dialect.Capabilities.SupportsTransactionalBulk)
                        {
                            // 原生通道已可在事务内原子化（SQL Server 三参 SqlBulkCopy / Oracle 命令绑事务 /
                            // PostgreSQL COPY 并入连接当前事务），走原生通道保吞吐。
                            // ★ 必须调 ExecuteBulkCore 而不是 ExecuteBulk：后者在「无活动事务」时会
                            //   委托回本方法，两者互调就是无限递归（实测直接 StackOverflow）。
                            //   Core 是纯执行主体，不再做事务决策。
                            BulkResult native = ExecuteBulkCore(config);
                            rows = native.AffectedRows;
                            pathUsed = native.PathUsed;
                        }
                        else
                        {
                            // 事务不安全方言（MySQL LOAD DATA 隐式提交）或 SQLite 无原生通道 → 强制多行 VALUES。
                            rows = ExecuteBulkViaValuesCore(config);
                            pathUsed = BulkPath.MultiRowValues;
                        }

                        tx.Commit();
                        return new BulkResult
                        {
                            AffectedRows = rows,
                            PathUsed = pathUsed,
                            FallbackReason = null
                        };
                    }
                    catch
                    {
                        try
                        {
                            tx.Rollback();
                        }
                        catch
                        {
                            // 回滚失败不覆盖原始异常（D258）。
                        }
                        throw;
                    }
                }
            }
        }

        /// <summary>方言无原生通道（bulkDialect == null）时的处置。</summary>
        private BulkResult HandleNoChannel(BulkConfig config)
        {
            // Auto 策略：无通道 → 直接安全降级（连探测都不需要，因为根本没通道可探测）。
            if (config.Strategy == BulkStrategy.Auto)
            {
                int rows = ExecuteBulkViaValuesCore(config);
                return new BulkResult
                {
                    AffectedRows = rows,
                    PathUsed = BulkPath.MultiRowValues,
                    FallbackReason = "方言 " + _context.Dialect.Name + " 未实现原生批量通道（IBulkInsertDialect）"
                };
            }

            // ForceBulkCopy：无通道 → 抛（能力门禁，不静默降级）。
            throw new WaahDBLBulkException(
                "方言 " + _context.Dialect.Name + " 未实现原生批量通道（IBulkInsertDialect）。"
                + "如需降级回多行 VALUES，请用 BulkConfig { Strategy = BulkStrategy.Auto } 或 ForceMultiRow。",
                BulkPhase.Handshake,
                _context.Dialect.Name,
                null);
        }

        /// <summary>原生通道失败后的裁决：ForceBulkCopy 抛；Auto 视阶段降级或抛。</summary>
        private BulkResult HandleBulkFailure(BulkConfig config, Exception ex)
        {
            // ForceBulkCopy：任何失败都抛，不降级。
            if (config.Strategy == BulkStrategy.ForceBulkCopy)
            {
                throw new WaahDBLBulkException(
                    "批量插入原生通道失败（方言 " + _context.Dialect.Name + "）：" + ex.Message,
                    ClassifyPhase(ex),
                    _context.Dialect.Name,
                    ex);
            }

            // Auto：仅「零数据写入前的启动期失败」可安全降级。
            BulkPhase phase = ClassifyPhase(ex);
            if (IsSafeToFallback(config, ex, phase))
            {
                int rows = ExecuteBulkViaValuesInOwnTransactionIfNeeded(config);
                return new BulkResult
                {
                    AffectedRows = rows,
                    PathUsed = BulkPath.MultiRowValues,
                    FallbackReason = phase == BulkPhase.Handshake
                        ? ex.Message
                        : "原生通道执行期失败，已按用户 IsSafeToFallback 钩子降级：" + ex.Message
                };
            }

            // 执行期失败（已可能写入数据）→ 降级会重复插入，必须抛。
            throw new WaahDBLBulkException(
                "批量插入原生通道在数据写入后失败（方言 " + _context.Dialect.Name + "），"
                + "降级回多行 VALUES 会造成重复插入，故拒绝降级：" + ex.Message,
                phase,
                _context.Dialect.Name,
                ex);
        }

        /// <summary>
        /// 降级回多行 VALUES 时，若当前没有活动事务就补一层 —— 否则降级路径失去整批原子性
        /// （入口层可能因为「非事务性原生通道」而没有自开事务）。
        /// </summary>
        private int ExecuteBulkViaValuesInOwnTransactionIfNeeded(BulkConfig config)
        {
            if (_context.GetOpenTransaction() != null)
            {
                return ExecuteBulkViaValuesCore(config);
            }

            using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
            {
                try
                {
                    int rows = ExecuteBulkViaValuesCore(config);
                    tx.Commit();
                    return rows;
                }
                catch
                {
                    try
                    {
                        tx.Rollback();
                    }
                    catch
                    {
                        // 回滚失败不覆盖原始异常（D258）。
                    }
                    throw;
                }
            }
        }

        /// <summary>
        /// <see cref="ExecuteBulkViaValuesInOwnTransactionIfNeeded"/> 的异步版 —— 语义逐条相同，
        /// 只是把 <c>BeginTransaction/Commit/Rollback</c> 换成 <c>*Async</c>。
        /// <para>
        /// 存在的理由：降级回多行 VALUES 时必须保住<b>整批原子性</b>。入口层在
        /// 「非事务性原生通道」情形下故意不自开事务（见 <see cref="ExecuteBulkAsync"/>），
        /// 而降级路径如果不再补一层，每块就是一次独立自动提交 —— 中途失败留下半批脏数据。
        /// </para>
        /// </summary>
        private async Task<int> ExecuteBulkViaValuesInOwnTransactionIfNeededAsync(
            BulkConfig config, CancellationToken cancellationToken)
        {
            if (_context.GetOpenTransaction() != null)
            {
                return await ExecuteBulkViaValuesCoreAsync(config, cancellationToken).ConfigureAwait(false);
            }

            using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
            {
                try
                {
                    int rows = await ExecuteBulkViaValuesCoreAsync(config, cancellationToken).ConfigureAwait(false);
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return rows;
                }
                catch
                {
                    try
                    {
                        // ★ B33 / D316：<b>回滚必须用 <c>CancellationToken.None</c></b>（与 D258 同一判定）。
                        //   用调用方的 token：一旦它是「已取消」状态，`RollbackAsync` 第一句守卫
                        //   （`ThrowIfCancellationRequested`）就直接抛 —— 回滚<b>一步都没做</b>，
                        //   而异常又被下面这个 catch 吞掉 ⇒ 「取消成功、回滚静默跳过」，
                        //   事务留在打开状态、未提交的数据还在库里。
                        //   这正是用户取消批量导入时最需要回滚的那一瞬间。
                        await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 回滚失败不覆盖原始异常（D258）。
                    }
                    throw;
                }
            }
        }

        /// <summary>是否可安全降级：用户钩子优先，未提供则按阶段（Handshake 可、Executing 不可）。</summary>
        private bool IsSafeToFallback(BulkConfig config, Exception ex, BulkPhase phase)
        {
            if (config.IsSafeToFallback != null)
            {
                return config.IsSafeToFallback(ex, phase);
            }

            return phase == BulkPhase.Handshake;
        }

        /// <summary>异常归类：包装成 <see cref="BulkHandshakeException"/> 的是启动期，其余视为执行期。</summary>
        private static BulkPhase ClassifyPhase(Exception ex)
        {
            return ex is BulkHandshakeException ? BulkPhase.Handshake : BulkPhase.Executing;
        }

        // ★ V73 重构：原 RequiresNonTransactionalBulk（按方言名字符串比较）已删除 —— 违反项目能力位原则
        //   （DialectCapabilities.cs:94 明令禁止散落字符串比较）。事务内是否禁用原生通道现统一由
        //   Dialect.Capabilities.SupportsTransactionalBulk 裁决（见 ExecuteBulk 守卫与 ExecuteBulkInTransaction）。

        /// <summary>用多行 VALUES 执行，返回 <see cref="BulkResult"/>（强制/降级两条路径共用）。</summary>
        private BulkResult ExecuteBulkViaValues(BulkConfig config)
        {
            int rows = ExecuteBulkViaValuesCore(config);
            return new BulkResult
            {
                AffectedRows = rows,
                PathUsed = BulkPath.MultiRowValues,
                FallbackReason = null
            };
        }

        /// <summary><see cref="ExecuteBulkViaValues"/> 的异步版：逐批走 <c>ExecuteNonQueryAsync</c>。</summary>
        private async Task<BulkResult> ExecuteBulkViaValuesAsync(BulkConfig config, CancellationToken cancellationToken)
        {
            int rows = await ExecuteBulkViaValuesCoreAsync(config, cancellationToken).ConfigureAwait(false);
            return new BulkResult
            {
                AffectedRows = rows,
                PathUsed = BulkPath.MultiRowValues,
                FallbackReason = null
            };
        }

        /// <summary>
        /// 多行 VALUES 的<b>异步核心</b>：分块规则与同步版完全一致（含参数上限封顶），
        /// 只是把 <c>ExecuteNonQuery</c> 换成 <c>ExecuteNonQueryAsync</c>。
        /// </summary>
        private async Task<int> ExecuteBulkViaValuesCoreAsync(BulkConfig config, CancellationToken cancellationToken)
        {
            int total = 0;
            int rowsPerBatch = ResolveRowsPerBatch(config.BatchSize > 0 ? config.BatchSize : _batchSize);
            for (int start = 0; start < _rows.Count; start += rowsPerBatch)
            {
                RenderedSql rendered = RenderChunk(start, rowsPerBatch);
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Insert))
                {
                    total += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            return total;
        }

        /// <summary>多行 VALUES 核心：按 <see cref="BulkConfig.BatchSize"/> 分块执行，返回总行数。</summary>
        private int ExecuteBulkViaValuesCore(BulkConfig config)
        {
            int total = 0;
            int rowsPerBatch = ResolveRowsPerBatch(config.BatchSize > 0 ? config.BatchSize : _batchSize);
            for (int start = 0; start < _rows.Count; start += rowsPerBatch)
            {
                RenderedSql rendered = RenderChunk(start, rowsPerBatch);
                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Insert))
                {
                    total += command.ExecuteNonQuery();
                }
            }

            return total;
        }

        private void EnsureHasRows()
        {
            if (_rows.Count == 0)
            {
                throw new InvalidOperationException("批量插入需要至少一行 Values。");
            }
        }

        /// <summary>
        /// 原生批量通道要的行：<b>值审计后的克隆</b>；无 <c>AuditValue</c> 订阅者时回落到裸实体。
        /// <para>
        /// <b>为什么原生通道需要单独处理</b>：<c>SqlBulkCopy</c> / <c>LOAD DATA</c> / <c>INSERT ALL</c>
        /// 不产生参数节点，<see cref="ApplyAuditValues"/>（改参数节点）根本覆盖不到它 ——
        /// 实测「走原生批量 ⇒ 审计回调 0 次、改写值不落库」，而同样的数据走多行 <c>VALUES</c> 就是正常的。
        /// </para>
        /// <para>
        /// ★ 与 <c>ExecuteBulkViaValues</c>（多行 VALUES 通道）<b>互斥</b>：那条路走
        /// <see cref="ApplyAuditValues"/>，本方法只服务原生通道，所以一次执行里每格仍只审一次。
        /// 唯一例外是「原生握手失败 → 降级到多行 VALUES」：那是<b>两次真实尝试</b>，
        /// 与 D124 已写明的「每次渲染都会重新触发」一致。
        /// </para>
        /// </summary>
        /// <returns>交给方言批量钩子的行集合。</returns>
        private IList<object> BulkRows()
        {
            IList<object> audited = DmlAuditProjection.CloneWithAudit(
                _context, AopAuditKind.Insert, _table, _slot, _columnInfos, _entities);

            if (audited != null)
            {
                return audited;
            }

            return ToObjectList();
        }

        private List<object> ToObjectList()
        {
            if (_entities == null)
            {
                throw new InvalidOperationException(
                    "批量插入的驱动专有通道（ExecuteBulk）要求 .Values(...) 实体直传 —— "
                    + "本构建器没有实体行（可能来自 .From(...) 的 INSERT INTO SELECT）。");
            }

            List<object> objects = new List<object>(_entities.Count);
            for (int i = 0; i < _entities.Count; i++)
            {
                objects.Add(_entities[i]);
            }

            return objects;
        }

        /// <summary>
        /// WITH 提升（hoisting）：把插入源自带的 WITH 并入本语句的顶层容器，并清空源上的列表。
        /// <para>
        /// <b>幂等</b>：重复调用无副作用（<c>CteSet.Union</c> 按名去重），故 <c>From</c> /
        /// <c>BuildNode</c> 两处都可直接调用，无需关心调用顺序。
        /// </para>
        /// </summary>
        private void HoistSourceWith()
        {
            if (_selectSource == null || _selectSource.With.Count == 0)
            {
                return;
            }

            // 先拷一份再合并：Union 会往自己的列表追加，不能边遍历边改源列表。
            List<CteNode> inherited = new List<CteNode>(_selectSource.With);
            _with.Union(inherited);
            _selectSource.With.Clear();
        }

        /// <summary>把顶层 WITH 容器写入语句节点（<c>IWithStatement.With</c>）。</summary>
        private void ApplyWith(InsertNode node)
        {
            IList<CteNode> definitions = _with.Definitions;
            for (int i = 0; i < definitions.Count; i++)
            {
                node.With.Add(definitions[i]);
            }
        }
    }
}
