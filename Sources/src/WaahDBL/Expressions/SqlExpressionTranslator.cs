using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// lambda 表达式 → SqlNode 树。
    /// <para>
    /// 不用 <see cref="ExpressionVisitor"/> 基类：那个基类的契约是"改写表达式树、返回 Expression"，
    /// 而这里的目标是"生成 SqlNode 树"，两者类型域不同，套用只会多一层无意义的包装转换。
    /// 因此采用自己的递归下降 + <see cref="ExpressionType"/> 分派。
    /// </para>
    /// <para>
    /// <b>翻译期不执行任何数据库动作、不查任何连接</b>——纯函数式转换，
    /// 这也是 Golden 测试能做到零依赖的原因。
    /// </para>
    /// </summary>
    internal sealed class SqlExpressionTranslator
    {
        private readonly List<SourceBinding> _sources;
        private readonly ParameterCollector _parameters;
        private readonly IDialect _dialect;

        /// <summary>方言名（诊断信息用；恒等于 <c>_dialect.Name</c>）。</summary>
        private readonly string _dialectName;

        /// <summary>
        /// 列别名的长度预算（P29/P30）：方言声明的标识符上限，<c>0</c> = 不限制。
        /// <para>
        /// 消费点唯一：<b>任何带别名的投影列</b>（整实体展开列、嵌套路径列，以及
        /// <b>用户显式写的成员名</b>）超长时改用 <c>C01/C02/C03…</c>
        /// （见 <see cref="IIdentifierDialect"/> 与
        /// <c>MyOrmDocs/02-Proposals/MyOrm-V34-Whole-Entity-Projection-MultiLevel.md</c>）。
        /// ★ <b>P30 起用户显式别名也一并兜底</b>（原 P29 约定「用户命名长度由用户负责」已撤销）：
        /// 超长在 Oracle 是硬报错、在 PostgreSQL 是静默截断，用户无法自行规避。
        /// </para>
        /// </summary>
        private readonly int _maxAliasLength;

        /// <summary>
        /// 相关子查询里引用「外层表列」时，限定符是否用<b>表名</b>而非 lambda 形参名。
        /// <para>
        /// <b>为什么需要这个开关</b>：SELECT 的 FROM 会把形参名回填成表别名
        /// （<c>FROM t AS p</c>，见 <c>DetectCorrelation</c>），所以用形参名限定是自洽的。
        /// 但 DML（<c>DELETE</c> / <c>UPDATE</c>）的目标表<b>不</b>回填别名 —— SQL 标准形态是
        /// <c>DELETE FROM t WHERE … t.col …</c>（表名限定，五库一致；SQL Server 官方示例即此形）。
        /// 若 DML 仍用形参名，就会吐出「引用一个未声明的别名」的非法 SQL，且构建期不报错。
        /// </para>
        /// <para>
        /// 为 true 且外层没有显式别名时，限定符取 <see cref="TableQualifier"/>（表名，
        /// 折叠方言下为 <c>schema_table</c>）。SELECT 路径恒为 false，行为不变。
        /// </para>
        /// </summary>
        private readonly bool _correlationQualifierUsesTableName;

        // V19 上下文校验：标识当前翻译的表达式属于哪个 SQL 子句，
        // 用于三条硬校验（WHERE 聚合 / WHERE·HAVING 窗口函数 / 聚合套聚合）。
        private ExprContext _context;
        private int _aggregateDepth;

        // 布尔列的「语法位置」：决定一个裸布尔列怎么出 SQL。
        //   谓词位（WHERE / HAVING / ON / CASE WHEN）→ `col = @p0`（bool 参数）；
        //   值位（SELECT 投影 / ORDER BY 键 / SET 值 / 函数实参）→ 裸列，取反才包 BooleanValueNode。
        // 默认 **值位**：绝大多数翻译入口（DML 的 SET / INSERT 值）都是值位，
        // 谓词位由 TranslatePredicate 显式圈定，避免「默认谓词」把 `SET flag = true` 译成 `1 = 1`。
        private BooleanPosition _boolPosition = BooleanPosition.Value;

        /// <summary>
        /// 当前是否在翻译<b>字符串拼接</b>的操作数（D202）。
        /// <para>
        /// 只为放行「拼接里的空串」而存在：Oracle 的 <c>||</c> 把 <c>NULL</c> 当空串，
        /// 所以 <c>x.S || ''</c> 等价于 <c>x.S</c>（真库实测返回 <c>"abc"</c>），
        /// 拦它属于过度限制。除此之外的值位空串一律由
        /// <see cref="EmptyStringValueGuard"/> 构建期否决。
        /// </para>
        /// <para>
        /// 用嵌套安全的方式维护（进入 <c>VisitAdd</c> / <c>Sql.Func.Concat</c> 的参数翻译前置 true，
        /// 退出时恢复原值）：<c>a + b + c</c> 会递归进两次拼接，不恢复就会把外层状态带错。
        /// </para>
        /// </summary>
        private bool _insideStringConcat;

        // 外层查询的 FROM 节点 + 外层 lambda 参数名：用于相关子查询时回填别名。
        // 相关子查询要求内外两表都可区分，故检测到相关引用时，把外层 FROM 的别名
        // 设为外层 lambda 参数名（主计划 §4.0「lambda 参数名即别名」）。
        private FromNode _outerFrom;
        private string _outerParameterName;
        private bool _correlated;
        private string _innerParameterName;

        /// <summary>
        /// <b>子查询里冒出来的 CTE 定义</b>（翻译期收集，由外层语句统一上提）。
        /// <para>
        /// 来源：子查询里写 <c>db.From&lt;T&gt;(ctes["c","a"])</c> —— 表位携带定义区。
        /// <b>不能挂在子查询自己的 <c>With</c> 上</b>：SQL Server 不接受子查询内 WITH
        /// （实测 <c>Incorrect syntax near the keyword 'WITH'</c>），而 PG / MySQL / Oracle / SQLite
        /// 虽支持，但「同一 CTE 在子查询与语句级各一份」会让渲染结果随方言漂移。
        /// 故<b>所有方言一律上提到语句级</b>，语义等价、形态统一。
        /// </para>
        /// <para>
        /// 消费方：<c>UpdateBuilder</c> / <c>DeleteBuilder</c> 在 Where / Set 翻译后取走，
        /// 并入 DML 节点的 <c>With</c>（见 <see cref="HoistedWith"/>）。
        /// </para>
        /// </summary>
        private readonly System.Collections.Generic.List<CteNode> _hoistedWith
            = new System.Collections.Generic.List<CteNode>();

        // 静态方法引用：用于识别 Sql.* 标记方法（不执行它们，只看方法身份）。
        private static readonly MethodInfo FuncLength = MethodOf(() => Sql.Func.Length(null));
        private static readonly MethodInfo FuncLower = MethodOf(() => Sql.Func.Lower(null));
        private static readonly MethodInfo FuncUpper = MethodOf(() => Sql.Func.Upper(null));
        private static readonly MethodInfo FuncTrimEnd = MethodOf(() => Sql.Func.TrimEnd(null));
        private static readonly MethodInfo FuncTrimStart = MethodOf(() => Sql.Func.TrimStart(null));
        private static readonly MethodInfo FuncTrim = MethodOf(() => Sql.Func.Trim(null));
        private static readonly MethodInfo FuncSubstring = MethodOf(() => Sql.Func.Substring(null, 0, 0));
        private static readonly MethodInfo FuncLeft = MethodOf(() => Sql.Func.Left(null, 0));
        private static readonly MethodInfo FuncRight = MethodOf(() => Sql.Func.Right(null, 0));
        private static readonly MethodInfo FuncCharIndex = MethodOf(() => Sql.Func.CharIndex(null, null));
        private static readonly MethodInfo FuncReplace = MethodOf(() => Sql.Func.Replace(null, null, null));
        private static readonly MethodInfo FuncReverse = MethodOf(() => Sql.Func.Reverse(null));
        private static readonly MethodInfo FuncLpad = MethodOf(() => Sql.Func.Lpad(null, 0, null));
        private static readonly MethodInfo FuncRpad = MethodOf(() => Sql.Func.Rpad(null, 0, null));
        private static readonly MethodInfo FuncRound = MethodOf(() => Sql.Func.Round(0m, 0));
        private static readonly MethodInfo FuncAbs = MethodOf(() => Sql.Func.Abs(0m));
        private static readonly MethodInfo FuncCeiling = MethodOf(() => Sql.Func.Ceiling(0m));
        private static readonly MethodInfo FuncFloor = MethodOf(() => Sql.Func.Floor(0m));
        private static readonly MethodInfo FuncPower = MethodOf(() => Sql.Func.Power(0m, 0m));
        private static readonly MethodInfo FuncSqrt = MethodOf(() => Sql.Func.Sqrt(0m));
        private static readonly MethodInfo FuncExp = MethodOf(() => Sql.Func.Exp(0m));
        private static readonly MethodInfo FuncLog = MethodOf(() => Sql.Func.Log(0m));
        private static readonly MethodInfo FuncSign = MethodOf(() => Sql.Func.Sign(0m));
        private static readonly MethodInfo FuncTrunc1 = MethodOf(() => Sql.Func.Trunc(0m));
        private static readonly MethodInfo FuncTrunc2 = MethodOf(() => Sql.Func.Trunc(0m, 0));
        private static readonly MethodInfo FuncMod = MethodOf(() => Sql.Func.Mod(0m, 0m));
        private static readonly MethodInfo FuncConcat = MethodOf(() => Sql.Func.Concat(null, null));
        private static readonly MethodInfo FuncFormatDate = MethodOf(() => Sql.Func.FormatDate(DateTime.MinValue, ""));
        private static readonly MethodInfo FuncNow = MethodOf(() => Sql.Func.Now());
        private static readonly MethodInfo FuncUtcNow = MethodOf(() => Sql.Func.UtcNow());
        private static readonly MethodInfo FuncDateAdd = MethodOf(() => Sql.Func.DateAdd(DateTime.MinValue, 0, DateUnit.Day));
        private static readonly MethodInfo FuncDateDiff = MethodOf(() => Sql.Func.DateDiff(ElapsedUnit.Day, DateTime.MinValue, DateTime.MinValue));
        private static readonly MethodInfo FuncDatePart = MethodOf(() => Sql.Func.DatePart(DateUnit.Year, DateTime.MinValue));
        private static readonly MethodInfo FuncDateTrunc = MethodOf(() => Sql.Func.DateTrunc(DateUnit.Day, DateTime.MinValue));
        private static readonly MethodInfo FuncEoMonth = MethodOf(() => Sql.Func.EoMonth(DateTime.MinValue));
        private static readonly MethodInfo SqlGt = MethodOf(() => Sql.Gt(0, 0)).GetGenericMethodDefinition();
        private static readonly MethodInfo SqlGte = MethodOf(() => Sql.Gte(0, 0)).GetGenericMethodDefinition();
        private static readonly MethodInfo SqlLt = MethodOf(() => Sql.Lt(0, 0)).GetGenericMethodDefinition();
        private static readonly MethodInfo SqlLte = MethodOf(() => Sql.Lte(0, 0)).GetGenericMethodDefinition();

        private static readonly MethodInfo FuncCoalesceDef = MethodOf(() => Sql.Func.Coalesce("", "")).GetGenericMethodDefinition();
        private static readonly MethodInfo FuncNullIfDef = MethodOf(() => Sql.Func.NullIf("", "")).GetGenericMethodDefinition();

        // D214：行内极值。`params T[] rest` 由下面参数循环里的 NewArrayInit 展开，与 Coalesce 同一套。
        private static readonly MethodInfo FuncGreatestDef = MethodOf(() => Sql.Func.Greatest("", "")).GetGenericMethodDefinition();
        private static readonly MethodInfo FuncLeastDef = MethodOf(() => Sql.Func.Least("", "")).GetGenericMethodDefinition();

        // D222：分组元素标记与 GROUPING() —— 只有部分方言支持，由 GroupingElementGuard 构建期把关。
        private static readonly MethodInfo SqlRollupDef = MethodOf(() => Sql.Rollup());
        private static readonly MethodInfo SqlCubeDef = MethodOf(() => Sql.Cube());
        private static readonly MethodInfo SqlGroupingSetDef = MethodOf(() => Sql.GroupingSet());
        private static readonly MethodInfo FuncGroupingDef = MethodOf(() => Sql.Func.Grouping(0)).GetGenericMethodDefinition();

        private static readonly MethodInfo FuncSafeDivideDef = MethodOf(() => Sql.Func.SafeDivide<decimal>(0m, 0m)).GetGenericMethodDefinition();
        private static readonly MethodInfo FuncSafeDivideFallbackDef = MethodOf(() => Sql.Func.SafeDivide<decimal>(0m, 0m, 0m)).GetGenericMethodDefinition();

        // ── CASE 双形态（V39 §2）──
        // 两个入口各自是链的**最内层**：简单式从 Sql.Case(操作数) 起、搜索式从 Sql.CaseWhen(条件, 结果) 起。
        // 后续 When/Else/End 声明在两个**互相独立**的 Builder 上 ⇒ 「混用」在编译期就过不去（CS1503），
        // 翻译器只需认出「哪些调用属于 CASE 链」，不必做形态兼容层。
        private static readonly MethodInfo CaseMethod = MethodOf(() => Sql.Case("")).GetGenericMethodDefinition();
        private static readonly MethodInfo SqlDefaultMethod = MethodOf(() => Sql.Default<object>()).GetGenericMethodDefinition();

        // ── Sql.Func.Like（V39 §4）：映射到裸 BinaryOperator.Like ──
        private static readonly MethodInfo FuncLikeMethod = MethodOf(() => Sql.Func.Like("", ""));

        // ── 表达式内聚合（V19 §3.1）──
        // Count() 无参走 Func<long>；其余带参走泛型定义（T Count<T>(T) 等），归一化后比对。
        private static readonly MethodInfo AggCountStar = MethodOf(() => Sql.Count());
        private static readonly MethodInfo AggCount = MethodOf(() => Sql.Count(0)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggCountDistinct = MethodOf(() => Sql.CountDistinct(0)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggSum = MethodOf(() => Sql.Sum(0)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggSumDistinct = MethodOf(() => Sql.SumDistinct(0)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggAvg = MethodOf(() => Sql.Avg(0)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggAvgDistinct = MethodOf(() => Sql.AvgDistinct(0)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggMin = MethodOf(() => Sql.Min(0)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggMax = MethodOf(() => Sql.Max(0)).GetGenericMethodDefinition();

        // ── 条件聚合（D204）：对应 SQL 标准的 agg(x) FILTER (WHERE c) ──
        private static readonly MethodInfo AggCountIf = MethodOf(() => Sql.CountIf(true));
        private static readonly MethodInfo AggSumIf = MethodOf(() => Sql.SumIf(0, true)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggAvgIf = MethodOf(() => Sql.AvgIf(0, true)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggMinIf = MethodOf(() => Sql.MinIf(0, true)).GetGenericMethodDefinition();
        private static readonly MethodInfo AggMaxIf = MethodOf(() => Sql.MaxIf(0, true)).GetGenericMethodDefinition();

        // ── 字符串聚合（V63）──
        // 两个重载（无排序 / 带排序），泛型 T 只表达「被聚合值的类型」，归一化到泛型定义后比对。
        private static readonly MethodInfo AggStringAgg = MethodOf(() => Sql.StringAgg("", "")).GetGenericMethodDefinition();
        private static readonly MethodInfo AggStringAggOrdered = MethodOf(() => Sql.StringAgg("", "", null)).GetGenericMethodDefinition();

        private static readonly MethodInfo ExtInMethod = MethodOf(() => SqlExpressionExtensions.In(0, (IEnumerable<int>)null)).GetGenericMethodDefinition();
        private static readonly MethodInfo ExtBetweenMethod = MethodOf(() => SqlExpressionExtensions.Between(0, 0, 0)).GetGenericMethodDefinition();
        private static readonly MethodInfo FuncBetweenDef = MethodOf(() => Sql.Func.Between(0, 0, 0)).GetGenericMethodDefinition();

        // ── Sql.Raw 片段级逃生舱（P82：单泛型入口）──
        // 泛型定义归一化后比对（与 SqlGt 同款）：T 只表达「这段片段的值类型」、不是实参类型，
        // 故任何实例化都归一到同一个定义。
        private static readonly MethodInfo SqlRawDef = MethodOf(() => Sql.Raw<object>(null)).GetGenericMethodDefinition();

        // ── ORDER BY 排序（W32；V36 定版重做）──
        /// <summary>构建期否决的 Feature 名：排序键不是「编译期数组字面量」（空数组同属此列）。</summary>
        private const string FeatureOrderByShape = "排序键形态";
        private const string FeatureGroupByShape = "分组键形态";

        /// <summary>构建期否决的 Feature 名：分组元素（ROLLUP / CUBE / GROUPING SETS）的形态或方言支持（D222）。</summary>
        private const string FeatureGroupingElement = "分组元素";

        /// <summary>构建期否决的 Feature 名：NULL 排位不是编译期常量。</summary>
        private const string FeatureOrderByNullsPosition = "排序 NULL 排位";

        // ── Sql.Raw 片段的构建期否决（P80 五条 + P82 一条 = 六条）──
        // 六条串必须互不相同：负向验证要能分辨是哪一层拦下的。
        /// <summary>构建期否决的 Feature 名：片段文本不是编译期常量字符串。</summary>
        private const string FeatureRawShape = "Raw 片段形态";

        /// <summary>构建期否决的 Feature 名：实参引用了列 / 不是参数载体（求值得到 null 或别的类型）。</summary>
        private const string FeatureRawArgument = "Raw 参数值";

        /// <summary>构建期否决的 Feature 名：载体名本身不合法（空 / 撞常规参数空间 / 同次调用重名）。</summary>
        private const string FeatureRawParameterName = "Raw 参数名";

        /// <summary>构建期否决的 Feature 名：片段里的占位符与载体对不上（漏给或多给）。</summary>
        private const string FeatureRawPlaceholder = "Raw 占位符";

        /// <summary>构建期否决的 Feature 名：引号/注释区内出现与载体同名的 <c>@名字</c>（会被朴素替换误伤）。</summary>
        private const string FeatureRawLiteral = "Raw 片段字面量";

        /// <summary>构建期否决的 Feature 名：泛型实参 <c>T</c> 不在受支持的值类型白名单内。</summary>
        private const string FeatureRawValueType = "Raw 值类型";

        /// <summary>构建期否决的 Feature 名：<c>Sql.StringAgg</c> 的分隔符不是编译期字符串常量（含 null）。</summary>
        private const string FeatureStringAggSeparator = "StringAgg 分隔符";

        internal SqlExpressionTranslator(
            TableInfo table,
            string alias,
            ParameterCollector parameters,
            IDialect dialect)
            : this(table, alias, parameters, dialect, false)
        {
        }

        /// <summary>
        /// 单表构造（可指定相关子查询的限定符来源）。
        /// </summary>
        /// <param name="table">目标表元数据。</param>
        /// <param name="alias">目标表的显式别名；为 <c>null</c> 表示「无别名」。</param>
        /// <param name="parameters">参数收集器。</param>
        /// <param name="dialect">目标方言。</param>
        /// <param name="correlationQualifierUsesTableName">
        /// 相关子查询引用外层列时是否用<b>表名</b>作限定符（DML 传 true；SELECT 传 false，
        /// 走「形参名 + DetectCorrelation 回填」的自洽路径）。详见字段注释。
        /// </param>
        internal SqlExpressionTranslator(
            TableInfo table,
            string alias,
            ParameterCollector parameters,
            IDialect dialect,
            bool correlationQualifierUsesTableName)
        {
            _sources = new List<SourceBinding>();
            _parameters = parameters;
            _dialect = dialect;
            _dialectName = dialect.Name;
            _maxAliasLength = AliasLengthLimitOf(dialect);
            _correlationQualifierUsesTableName = correlationQualifierUsesTableName;

            // 单表便捷构造：lambda 参数名未绑定（参数名不参与匹配），
            // 用一个特殊标记 "" 表示「任意参数都落到这张表」。
            _sources.Add(new SourceBinding(string.Empty, table, alias));
        }

        /// <summary>
        /// 多表构造：按参数名精确匹配。lambda 参数名必须与绑定的 <c>Parameter</c> 一致。
        /// </summary>
        internal SqlExpressionTranslator(
            IList<SourceBinding> sources,
            ParameterCollector parameters,
            IDialect dialect)
            : this(sources, parameters, dialect, false)
        {
        }

        /// <summary>
        /// 多表构造（可继承相关子查询限定符来源）。
        /// </summary>
        /// <param name="sources">别名空间（内层表 + 外层表的绑定）。</param>
        /// <param name="parameters">参数收集器。</param>
        /// <param name="dialect">目标方言。</param>
        /// <param name="correlationQualifierUsesTableName">
        /// 见单表重载的同名参数 —— <b>子查询嵌套时必须逐层继承</b>，否则 DML 的外层改为
        /// 表名限定后，一层子查询进去就退回形参名，仍然产出无法绑定的 SQL。
        /// </param>
        internal SqlExpressionTranslator(
            IList<SourceBinding> sources,
            ParameterCollector parameters,
            IDialect dialect,
            bool correlationQualifierUsesTableName)
        {
            _sources = new List<SourceBinding>(sources);
            _parameters = parameters;
            _dialect = dialect;
            _dialectName = dialect.Name;
            _maxAliasLength = AliasLengthLimitOf(dialect);
            _correlationQualifierUsesTableName = correlationQualifierUsesTableName;
        }

        /// <summary>
        /// 取方言声明的标识符长度上限（P29）。未实现 <see cref="IIdentifierDialect"/>
        /// ⇒ 不限制（返回 <c>0</c>）—— 沿用「转型取用」惯例。
        /// </summary>
        private static int AliasLengthLimitOf(IDialect dialect)
        {
            IIdentifierDialect limited = dialect as IIdentifierDialect;
            return limited == null ? 0 : limited.MaxIdentifierLength;
        }

        internal SqlNodeBase Translate(Expression expression)
        {
            if (expression == null)
            {
                throw new ArgumentNullException("expression");
            }

            return Visit(expression, null);
        }

        /// <summary>
        /// 翻译一个<b>谓词表达式</b>（WHERE / HAVING / ON / DML 的 WHERE）。
        /// <para>
        /// 与 <see cref="Translate"/> 的唯一区别是把语法位置钉成「谓词位」，
        /// 于是裸布尔列译成 <c>col = @p0</c> 而不是裸列 ——
        /// SQL Server 的 <c>bit</c> 与 Oracle 的 <c>NUMBER(1)</c> 都不是布尔类型，
        /// <c>WHERE [flag]</c> 在 T-SQL 直接报 4145。
        /// </para>
        /// <para>
        /// 极性折叠（<c>!x</c> / <c>!!x</c> / <c>!!!x</c> …）交给 <see cref="VisitNot"/>，
        /// 因为 <c>!</c> 也可能出现在值位（<c>Select(x =&gt; !x.Flag)</c>），
        /// 那里要保留取反、不能在这里折掉。
        /// </para>
        /// </summary>
        internal SqlNodeBase TranslatePredicate(Expression expression)
        {
            if (expression == null)
            {
                throw new ArgumentNullException("expression");
            }

            BooleanPosition saved = _boolPosition;
            _boolPosition = BooleanPosition.Predicate;

            try
            {
                return Visit(expression, null);
            }
            finally
            {
                _boolPosition = saved;
            }
        }

        /// <summary>
        /// 翻译一个<b>值位</b>表达式，并带上目标列的元数据（D197）。
        /// <para>
        /// 与 <see cref="Translate"/> 的唯一区别：<paramref name="typeHint"/> 会把列的
        /// <c>Length</c>/<c>Precision</c>/<c>Scale</c>/显式 <c>DbType</c> 带进参数声明，
        /// 这正是 <c>InsertBuilder.ValuesRaw</c> 需要的（裸 <c>Translate</c> 会退回白名单兜底）。
        /// </para>
        /// </summary>
        /// <param name="expression">值位表达式。</param>
        /// <param name="typeHint">目标列元数据（可空：无对应列时交白名单）。</param>
        internal SqlNodeBase TranslateValue(Expression expression, ColumnInfo typeHint)
        {
            if (expression == null)
            {
                throw new ArgumentNullException("expression");
            }

            return VisitAsValue(expression, typeHint);
        }

        /// <summary>
        /// 该表达式是不是「<c>Sql.Default&lt;T&gt;()</c>」本身（已剥 Convert）。
        /// <para>
        /// 供 <c>InsertBuilder.ValuesRaw</c> 在翻译前判定：只有<b>值行顶层</b>的 DEFAULT
        /// 才合法（翻译成 <c>DEFAULT</c> 关键字）；嵌在别的表达式里由
        /// <see cref="VisitMethodCall"/> 构建期否决。
        /// </para>
        /// </summary>
        internal static bool IsDefaultValueCall(Expression expression)
        {
            MethodCallExpression call = StripConvert(expression) as MethodCallExpression;
            return call != null && SameGenericMethod(call.Method, SqlDefaultMethod);
        }

        /// <summary>
        /// <b>结果列 → 投影表达式</b>的展开表（D181）：键 = 结果列别名，值 = 该列在 SELECT 里的表达式节点。
        /// <para>
        /// <b>为什么需要</b>：投影链的 <c>OrderBy(r =&gt; …)</c> 把 <c>r.Status</c> 翻成
        /// <b>裸列别名</b>（<c>ORDER BY "Status"</c>）—— 这在五家都合法。<b>但别名一旦被包进表达式</b>
        /// （<c>ORDER BY CASE WHEN "Status" = @p0 …</c>）就不再可移植：<b>PostgreSQL 明文规定
        /// 输出列名必须独立成项</b>（实测 <c>42703: 字段 "Status" 不存在</c>），SQL Server 只在
        /// 别名恰好等于某个源列名时侥幸能解析（改名别名 <c>Kind</c> 就 <c>Invalid column name</c>）。
        /// </para>
        /// <para>
        /// 由 <c>ProjectionBuilder</c> 只对「按结果列」那条路注入；「按源表列」与集合运算链不注入
        /// （它们的键本来就渲染成 <c>表别名.列</c> / 裸结果列，没有别名参与表达式的问题）。
        /// 只在排序键<b>不是裸列引用</b>时生效：裸键保持别名形态，产物与展开前逐字相同
        /// （老 SQL 不变，Golden 测试不受影响）。
        /// </para>
        /// </summary>
        internal IDictionary<string, SqlNodeBase> ResultColumnExpansion
        {
            set { _resultColumnExpansion = value; }
        }

        /// <summary>
        /// 当前是否处于「需要把结果列展开成投影表达式」的排序键里。
        /// 由 <see cref="BuildSortKeyNode"/> 按<b>单个键</b>开关 —— 同一个 <c>OrderBy</c> 调用里
        /// 可能既有裸键（<c>r.Id</c>）又有复合键（<c>CASE WHEN r.Status …</c>），两者处理必须不同。
        /// </summary>
        private bool _expandResultColumns;

        /// <summary>见 <see cref="ResultColumnExpansion"/>；null = 本翻译器不做展开。</summary>
        private IDictionary<string, SqlNodeBase> _resultColumnExpansion;

        /// <summary>
        /// V19：设置当前翻译的表达式上下文（WHERE / HAVING / SELECT / ORDER BY），
        /// 供三条硬校验使用。默认 Where（最严格，禁聚合禁窗口）。
        /// </summary>
        internal ExprContext Context
        {
            set { _context = value; }
        }

        /// <summary>
        /// 记录外层查询上下文（FROM 节点 + 外层 lambda 参数名），供相关子查询回填别名。
        /// </summary>
        internal void AttachOuterContext(FromNode outerFrom, string outerParameterName)
        {
            _outerFrom = outerFrom;
            _outerParameterName = outerParameterName;
        }

        /// <summary>本次翻译是否引用了外层源（相关子查询）。</summary>
        internal bool IsCorrelated
        {
            get { return _correlated; }
        }

        /// <summary>外层 FROM 节点（相关子查询时回填别名用）。</summary>
        internal FromNode OuterFrom
        {
            get { return _outerFrom; }
        }

        /// <summary>外层 lambda 参数名。</summary>
        internal string OuterParameterName
        {
            get { return _outerParameterName; }
        }

        /// <summary>内层 lambda 参数名（子查询里回填内层 FROM 别名用）。</summary>
        /// <summary>
        /// 本次翻译过程中收集到的 CTE 定义（子查询里的表位带来的）。
        /// <para>
        /// 由语句构建方（<c>UpdateBuilder</c> / <c>DeleteBuilder</c>）取走并并入语句级 WITH。
        /// 翻译器实例通常一次 <c>Where(...)</c> 就丢，故不需要清空。
        /// </para>
        /// </summary>
        internal IList<CteNode> HoistedWith
        {
            get { return _hoistedWith; }
        }

        internal string InnerParameterName
        {
            get { return _innerParameterName; }
        }

        /// <summary>
        /// 把投影 lambda 的 body 拆解成 SELECT 列表（主计划 §4.5 / Q5）。
        /// <para>
        /// 支持四种形态：
        /// ① 标量成员 <c>o.LotNo</c> → 单列，别名 = 属性名；
        /// ② 匿名 / 具名对象 <c>o =&gt; new { o.Id, Name = o.LotNo }</c> → 多列，别名 = 成员名；
        /// ③ 任意表达式 <c>o.Qty * 2</c> / <c>Sql.Func.Upper(o.LotNo)</c> → 单列，无别名；
        /// ④ <b>整实体（P28/P29）</b> <c>o =&gt; o</c> / <c>new { Order = o }</c> /
        ///    <c>new { L = new { Order = o, o.Qty } }</c> → 展开该实体全部映射列，可任意层嵌套。
        /// </para>
        /// </summary>
        internal IList<SelectItem> TranslateProjection(Expression body)
        {
            IList<ProjectionBinding> ignored;
            return TranslateProjection(body, false, out ignored);
        }

        /// <summary>
        /// <see cref="TranslateProjection(Expression)"/> 的重载，一并交出投影绑定表（P28）。
        /// </summary>
        internal IList<SelectItem> TranslateProjection(Expression body, out IList<ProjectionBinding> bindings)
        {
            return TranslateProjection(body, false, out bindings);
        }

        /// <summary>
        /// 完整重载：<paramref name="allowDeduplication"/> 控制「同源列去重」是否启用。
        /// <para>
        /// <paramref name="bindings"/> 为 <c>null</c> 表示「无需绑定表」（纯逐列投影：既无整实体、
        /// 也无去重），物化层按老路径（属性序 ↔ 列序）对齐即可，行为与 P28 之前完全一致。
        /// </para>
        /// <para>
        /// <b>P28 增量</b>：成员表达式若是整个 lambda 参数（<c>new Whole { Order = o }</c>），
        /// 则把该实体的映射列<b>整体展开</b>，列别名 = <c>物理别名_CLR属性名</c>；
        /// 同源物理列（<c>o.Id</c> 与 <c>BackupId = o.Id</c>）在 <paramref name="allowDeduplication"/>
        /// 为真时按列签名<b>去重</b>，只发一列却喂多个目标属性。
        /// </para>
        /// <para>
        /// <b>P29 增量</b>：① 嵌套<b>层数不限</b>（<c>new { L = new { Order = o } }</c>）；
        /// ② 嵌套对象的标量成员加<b>路径前缀</b>（<c>A_Id</c>），避免不同分支同名相撞；
        /// ③ 列别名超过方言标识符上限时改用 <c>C01/C02/…</c>（见 <see cref="IIdentifierDialect"/>；
        /// <b>P30</b> 起用户显式成员名也一并兜底）。
        /// 整实体列<b>不叠路径</b>，仍是 <c>源别名_属性名</c> ⇒ 层数不会让别名越来越长。
        /// </para>
        /// <para>
        /// ⚠️ 去重会<b>改变列数</b>，故只允许「投影链」启用（那里物化按绑定表回填，列数变化不影响
        /// 正确性）。<b>CTE 体 / 子查询投影一律不得去重</b>：递归 CTE 的 UNION ALL 两侧要求列数逐位
        /// 对齐（<c>CteBody.RequireColumnAlignment</c>），去重会让两侧列数不等而误报「体列数不一致」。
        /// </para>
        /// </summary>
        internal IList<SelectItem> TranslateProjection(
            Expression body, bool allowDeduplication, out IList<ProjectionBinding> bindings)
        {
            bindings = null;

            // P28/P29：同源列去重会**改变列数**，故仅当本次投影确有「整实体展开」（任意层）时才
            // 启用 —— 整实体是本特性自身的形态，物化必走绑定表（列数变化可控）。而 CTE 体 / 子查询
            // 的纯逐列投影若去重，会与递归 CTE 的 UNION ALL「两侧列数逐位对齐」契约冲突
            // （实测 3 条 CteTests 变红）。故这里以「含整实体」为去重的必要条件。
            bool hasWholeEntity = ContainsWholeEntity(body);
            bool dedup = allowDeduplication && hasWholeEntity;

            // P30：短名兜底要避开「用户显式写过的成员名」—— 它们自己超长时也会被改写，
            // 但**不超长的**会原样保留，兜底生成的 C01/C02… 不得与它们撞名。
            HashSet<string> explicitAliases = new HashSet<string>(StringComparer.Ordinal);
            CollectExplicitAliases(body, explicitAliases);

            ProjectionBuffer buffer = new ProjectionBuffer(dedup, _maxAliasLength, explicitAliases);

            // ⓪ 整体实体投影：投影体本身就是 lambda 参数（`o => o`）——结果类型就是该实体，
            //    列绑定直接落在它的属性上（无需外层容器）。
            ParameterExpression singleEntity = body as ParameterExpression;
            if (singleEntity != null)
            {
                SourceBinding singleSource = ResolveSource(singleEntity);
                ProjectionBinding singleContainer = ExpandWholeEntity(
                    null, singleSource, buffer, string.Empty);
                bindings = singleContainer.Children;
                return buffer.Items;
            }

            // ① 对象形态（匿名 / 具名，可任意层嵌套）：递归装配 SELECT 项与绑定树。
            if (IsObjectShape(body))
            {
                ProjectionBinding root = TranslateShape(null, body, buffer, string.Empty, 0);

                // ★ 何时交出绑定表 —— 凡是「属性序 ↔ 列序」不成立的形态都必须交：
                //   ① 含整实体展开（列数可能被去重改变）；
                //   ② 含**嵌套对象**（一个成员对应多列）—— P29 实测：无绑定表时匿名类型的
                //      构造参数个数 ≠ 列数 ⇒ 匹配不到构造 ⇒ 运行时崩；
                //   ③ **根是具名类型的成员赋值**（`new Dto { A = o.Id, B = o.LotNo }`，P31 补）——
                //      用户只写他关心的成员，成员集与类型属性集不再一致，老路径必然错位
                //      （实测：只写 Id/LotNo 时第 2 列 "LOT-A" 被喂给了 int 型 CustId ⇒ FormatException）。
                //   ⚠️ 匿名类型根不受影响：它的构造参数序就是成员序，与列序天然一致
                //      （由 ProjectionBuilder 的 ctor 分支处理，不需要绑定表）。
                bool rootIsNamedShape = (body as MemberInitExpression) != null
                    || (StripConvert(body) as MemberInitExpression) != null;

                if (hasWholeEntity || buffer.HasNestedObject || rootIsNamedShape)
                {
                    EnsureUniqueColumnAliases(buffer.Items);
                    bindings = root.Children;
                }

                return buffer.Items;
            }

            // 标量成员投影：o.LotNo → 单列。不加别名（主计划 §4.5：Select(o => o.CustomerId)
            // → SELECT customer_id，无冗余 AS）。
            MemberExpression member = body as MemberExpression;
            if (member != null && member.Expression is ParameterExpression)
            {
                SourceBinding binding = ResolveSource((ParameterExpression)member.Expression);
                ColumnInfo column = binding.Table.FindColumn(member.Member.Name);
                if (column != null)
                {
                    buffer.Items.Add(new SelectItem(
                        new ColumnNode(binding.Alias, column.ColumnName),
                        null));
                    return buffer.Items;
                }
            }

            // 任意表达式投影：单列，无别名。
            // N2：值位不接受谓词节点（SS / Oracle 没有 boolean 值类型，SELECT EXISTS(…) 运行期语法错）。
            SqlNodeBase projected = Visit(body, null);
            EnsureNotPredicateInValuePosition(projected, null);
            buffer.Items.Add(new SelectItem(projected, null));
            return buffer.Items;
        }

        /// <summary>
        /// 是否「对象形态」的投影体：<c>new { … }</c>（匿名对象）或 <c>new T { … }</c>（成员赋值）。
        /// <para>
        /// ⚠️ <c>NewExpression.Members</c> <b>只有匿名类型才有</b>（编译器填的），
        /// 所以「<c>new SomeDto(a, b)</c>」不会命中这里 —— 那是「具名类型无成员名」的形态，
        /// 走的是末尾的「任意表达式投影」分支。
        /// </para>
        /// </summary>
        private static bool IsObjectShape(Expression expression)
        {
            if (expression is MemberInitExpression)
            {
                return true;
            }

            NewExpression newExpr = expression as NewExpression;
            return newExpr != null && newExpr.Members != null && newExpr.Members.Count > 0;
        }

        /// <summary>
        /// 递归装配一个「对象形态」投影（P28/P29，<b>层数不限</b>）：把对象的每个成员
        /// 翻译成列（标量）或子对象（容器）。
        /// <para>
        /// 返回该对象的<b>容器绑定</b>；根调用传 <paramref name="member"/> = <c>null</c>
        /// （结果对象本身不占列，其 <c>Children</c> 就是 <see cref="RenderedSql.ProjectionBindings"/>）。
        /// </para>
        /// </summary>
        /// <param name="member">该对象在父对象上的成员；根对象为 <c>null</c>。</param>
        /// <param name="shape">对象构造表达式（<c>MemberInitExpression</c> 或匿名 <c>NewExpression</c>）。</param>
        /// <param name="buffer">投影装配缓冲（SELECT 项 + 签名表 + 别名预算）。</param>
        /// <param name="aliasPrefix">列别名前缀：根为空串，每进一层叠「成员名_」。</param>
        /// <param name="depth">嵌套深度（根 = 0，仅用于诊断信息）。</param>
        private ProjectionBinding TranslateShape(
            MemberInfo member, Expression shape, ProjectionBuffer buffer,
            string aliasPrefix, int depth)
        {
            MemberInitExpression memberInit = shape as MemberInitExpression;
            NewExpression newExpr = shape as NewExpression;

            // ⚠️ `new Dto(x) { A = y }` 这类「带构造实参 + 成员赋值」我们只能看到成员赋值那一半，
            //    构造实参会被静默丢掉 ⇒ 构建期否决（不静默降级）。
            if (memberInit != null && memberInit.NewExpression != null
                && memberInit.NewExpression.Arguments.Count > 0)
            {
                throw new NotSupportedException(
                    "投影不支持「带构造实参 + 成员赋值」的对象形态（" + shape.Type.Name + "）。"
                    + "成员赋值只覆盖属性，构造实参无处安放；请改用无参构造 + 成员赋值，"
                    + "或直接写「成员 = 实体 / new { … }」的匿名形态。",
                    "投影",
                    _dialectName,
                    null);
            }

            int count = memberInit != null ? memberInit.Bindings.Count : newExpr.Arguments.Count;
            List<ProjectionBinding> children = new List<ProjectionBinding>();

            for (int i = 0; i < count; i++)
            {
                MemberInfo target;
                Expression memberValue;

                if (memberInit != null)
                {
                    // new T { Id = o.Id, Name = o.LotNo } → Bindings 每个是 MemberAssignment。
                    MemberAssignment assignment = memberInit.Bindings[i] as MemberAssignment;
                    if (assignment == null)
                    {
                        throw new NotSupportedException(
                            "投影的对象里出现了非赋值成员（" + memberInit.Bindings[i].Member.Name + "）。"
                            + "投影只支持「属性 = 表达式」的形态。",
                            "投影",
                            _dialectName,
                            null);
                    }

                    target = assignment.Member;
                    memberValue = assignment.Expression;
                }
                else
                {
                    // 匿名对象：Members 给出属性名，Arguments 给出表达式（顺序一致）。
                    target = newExpr.Members[i];
                    memberValue = newExpr.Arguments[i];
                }

                children.Add(TranslateShapeMember(target, memberValue, buffer, aliasPrefix, depth));
            }

            ProjectionBinding container = new ProjectionBinding();
            container.Member = member;
            container.TargetType = shape.Type;
            container.ColumnIndex = -1;
            container.Children = children;

            if (member != null)
            {
                // 嵌套对象：一个成员对应多列 ⇒ 必须交出绑定表（老路径的「属性序 ↔ 列序」不成立）。
                buffer.HasNestedObject = true;
                AttachNestedCtor(container, depth);
            }

            return container;
        }

        /// <summary>
        /// 翻译对象形态里的一个成员，返回它的绑定（标量 / 整实体容器 / 嵌套容器）。
        /// <para>
        /// 三种形态：① 成员 = 实体参数 ⇒ 整实体展开（任意深度都走这条）；
        /// ② 成员 = 另一个对象形态 ⇒ 递归装配；③ 其它 ⇒ 交给 <c>Visit</c> 当列 / 表达式。
        /// </para>
        /// </summary>
        private ProjectionBinding TranslateShapeMember(
            MemberInfo member, Expression value, ProjectionBuffer buffer,
            string aliasPrefix, int depth)
        {
            Expression stripped = StripConvert(value);

            // ① 整实体：展开该 lambda 参数对应实体的全部映射列（同一份签名表 ⇒ 双向去重）。
            ParameterExpression wholeEntity = stripped as ParameterExpression;
            if (wholeEntity != null)
            {
                SourceBinding source = ResolveSource(wholeEntity);
                return ExpandWholeEntity(member, source, buffer, aliasPrefix);
            }

            // ② 嵌套对象：递归装配。别名前缀叠上本层成员名（`A_B_Id`），
            //    这样不同分支的同名成员不会互撞（`From.Id` / `To.Id`）。
            if (IsObjectShape(stripped))
            {
                return TranslateShape(
                    member, stripped, buffer, aliasPrefix + member.Name + "_", depth + 1);
            }

            // 整实体出现在我们认不出的形态里（如函数实参）⇒ 构建期否决，不静默当成列。
            if (ContainsWholeEntity(stripped))
            {
                throw new NotSupportedException(
                    "成员「" + member.Name + "」的表达式里出现了整实体引用，但该形态无法展开。"
                    + "整实体只能出现在「成员 = 实体参数」或「成员 = new { … }」这两类位置上。",
                    "整体实体投影",
                    _dialectName,
                    null);
            }

            // ③ 普通列 / 表达式。别名 = 前缀 + 成员名（根层前缀为空 ⇒ 别名就是成员名）。
            SqlNodeBase expression = Visit(value, null);

            // N2：成员值也是值位 —— 谓词落在这里同样是 SELECT (a = b) / SELECT EXISTS(…)。
            EnsureNotPredicateInValuePosition(expression, member.Name);

            // 同源列去重（仅投影链启用）：同一物理列只发一列，多个目标属性共用它。
            ColumnNode column = expression as ColumnNode;
            if (buffer.Deduplicate && column != null)
            {
                string signature = BuildColumnSignature(column.Alias, column.ColumnName);
                int existingIndex = buffer.FindSignature(signature);
                if (existingIndex >= 0)
                {
                    return NewScalarBinding(member, existingIndex, buffer.AliasAt(existingIndex));
                }

                int index = buffer.Add(column, aliasPrefix + member.Name);
                buffer.RegisterSignature(signature, index);
                return NewScalarBinding(member, index, buffer.AliasAt(index));
            }

            int itemIndex = buffer.Add(expression, aliasPrefix + member.Name);
            return NewScalarBinding(member, itemIndex, buffer.AliasAt(itemIndex));
        }

        /// <summary>
        /// 决定嵌套对象的造法（P29）：有公开无参构造 ⇒ 逐成员赋值（<see cref="ProjectionBinding.Ctor"/>
        /// 留空）；否则用<b>唯一</b>公开构造按成员序 <c>Invoke</c>（匿名类型必属此类）。
        /// <para>两者都不成立 ⇒ 构建期否决：宁可报错，也不产出一个半成品对象。</para>
        /// </summary>
        private void AttachNestedCtor(ProjectionBinding container, int depth)
        {
            Type type = container.TargetType;
            if (type == null || type.GetConstructor(Type.EmptyTypes) != null)
            {
                return;
            }

            ConstructorInfo[] ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            if (ctors.Length == 1 && ctors[0].GetParameters().Length == container.Children.Count)
            {
                container.Ctor = ctors[0];
                return;
            }

            throw new NotSupportedException(
                "嵌套投影的类型 " + type.Name + "（第 " + depth + " 层）没有可用的构造："
                + "既没有公开无参构造，也没有「参数个数 = 成员个数」的唯一公开构造。"
                + "请给它补一个公开无参构造，或改用匿名类型。",
                "整体实体投影",
                _dialectName,
                null);
        }

        /// <summary>
        /// 收集投影里<b>用户显式写的</b>成员名（任意层）。它们自己超长时也会被改写（P30），
        /// 但<b>不超长的</b>会原样保留，所以 <c>C01/C02…</c> 兜底短名必须避开它们 ——
        /// 用实际占用保证「不会撞上用户的名字」。
        /// </summary>
        private static void CollectExplicitAliases(Expression shape, HashSet<string> into)
        {
            if (!IsObjectShape(shape))
            {
                return;
            }

            MemberInitExpression memberInit = shape as MemberInitExpression;
            NewExpression newExpr = shape as NewExpression;
            int count = memberInit != null ? memberInit.Bindings.Count : newExpr.Arguments.Count;

            for (int i = 0; i < count; i++)
            {
                Expression value;
                if (memberInit != null)
                {
                    MemberAssignment assignment = memberInit.Bindings[i] as MemberAssignment;
                    if (assignment == null)
                    {
                        continue;
                    }

                    into.Add(assignment.Member.Name);
                    value = assignment.Expression;
                }
                else
                {
                    into.Add(newExpr.Members[i].Name);
                    value = newExpr.Arguments[i];
                }

                CollectExplicitAliases(StripConvert(value), into);
            }
        }

        /// <summary>
        /// 整实体展开（P28）：把 <paramref name="source"/> 对应实体的全部映射列追加进投影，
        /// 列别名 = <c>物理别名_CLR属性名</c>（别名缺失时退回属性名），返回「容器绑定」。
        /// <para>
        /// ⚠️ 列的取舍以 <see cref="TableInfo.Columns"/> 为<b>唯一权威</b>（已剔除 IsIgnore /
        /// 计算属性 / 索引器），不在这里另写一套筛选。
        /// </para>
        /// <para>
        /// ⚠️ 展开时必须把每列的签名登记进表、并优先复用已存在的列 —— 否则
        /// <c>new { Order = o, Id2 = o.Id }</c> 里显式写的 <c>o.Id</c> 找不到同源列，
        /// 会重复发一列（P28 实测踩到）。<b>去重与书写顺序无关</b>（双向登记）。
        /// </para>
        /// <para>
        /// ★ <b>别名不叠成员路径</b>（恒为 <c>源别名_属性名</c>）：源别名已区分不同表，
        /// 同一实体出现在多层靠去重共享列，所以层数不会让别名越来越长。
        /// </para>
        /// </summary>
        private ProjectionBinding ExpandWholeEntity(
            MemberInfo member, SourceBinding source, ProjectionBuffer buffer, string aliasPrefix)
        {
            Type memberType = member == null ? null : GetMemberType(member);
            Type entityType = source.Table.EntityType;

            if (member != null && memberType != null && entityType != null && memberType != entityType)
            {
                throw new NotSupportedException(
                    "整实体投影的成员「" + member.Name + "」声明为 " + memberType.Name
                    + "，但对应参数「" + source.Parameter + "」实际是 " + entityType.Name
                    + "。请把该成员声明为对应实体类型。",
                    "整体实体投影",
                    _dialectName,
                    null);
            }

            List<ProjectionBinding> children = new List<ProjectionBinding>();
            for (int i = 0; i < source.Table.Columns.Count; i++)
            {
                ColumnInfo column = source.Table.Columns[i];
                string signature = BuildColumnSignature(source.Alias, column.ColumnName);

                int existingIndex = buffer.FindSignature(signature);
                if (existingIndex >= 0)
                {
                    // 该物理列已在先前的成员里发过 ⇒ 复用那一列，别名沿用先出现的那个。
                    children.Add(NewWholeChildBinding(
                        column, existingIndex, buffer.AliasAt(existingIndex)));
                    continue;
                }

                int index = buffer.Add(
                    new ColumnNode(source.Alias, column.ColumnName),
                    BuildWholeColumnAlias(source.Alias, column.PropertyName));
                buffer.RegisterSignature(signature, index);
                children.Add(NewWholeChildBinding(column, index, buffer.AliasAt(index)));
            }

            ProjectionBinding container = new ProjectionBinding();
            container.Member = member;
            container.TargetType = entityType;
            container.ColumnIndex = -1;
            container.Children = children;
            return container;
        }

        /// <summary>整实体展开出的子列绑定（<see cref="ProjectionBinding.ColumnIndex"/> 指向共享列）。</summary>
        private static ProjectionBinding NewWholeChildBinding(ColumnInfo column, int columnIndex, string alias)
        {
            ProjectionBinding child = new ProjectionBinding();
            child.Member = column.Property;
            child.TargetType = column.ClrType;
            child.ColumnIndex = columnIndex;
            child.SqlAlias = alias;
            return child;
        }

        /// <summary>
        /// 同源列签名：<c>物理别名 + \0 + 物理列名</c>。两个 SELECT 项签名相同即同一物理列，
        /// 可只发一列喂多个属性。
        /// </summary>
        private static string BuildColumnSignature(string tableAlias, string columnName)
        {
            return (tableAlias == null ? string.Empty : tableAlias) + "\u0000" + columnName;
        }

        private static ProjectionBinding NewScalarBinding(MemberInfo member, int columnIndex, string alias)
        {
            ProjectionBinding binding = new ProjectionBinding();
            binding.Member = member;
            binding.TargetType = GetMemberType(member);
            binding.ColumnIndex = columnIndex;
            binding.SqlAlias = alias;
            return binding;
        }

        /// <summary>整实体展开的列别名：<c>物理别名_CLR属性名</c>；别名缺失时退回属性名。</summary>
        private static string BuildWholeColumnAlias(string tableAlias, string propertyName)
        {
            return string.IsNullOrEmpty(tableAlias)
                ? propertyName
                : tableAlias + "_" + propertyName;
        }

        /// <summary>
        /// 投影装配缓冲（P28/P29/P30）：SELECT 项 + 同源列签名表 + 列别名长度预算。
        /// <para>
        /// 把「同一物理列只发一次」与「超长列别名改短名」两件事收在一处，
        /// 保证绑定表记的别名与 SELECT 项<b>逐字一致</b> —— 去重时直接取
        /// <see cref="AliasAt"/>，绝不会读到改写前的旧名。
        /// </para>
        /// </summary>
        private sealed class ProjectionBuffer
        {
            /// <summary>同源列签名 → SELECT 列序号；<c>null</c> = 本次投影不去重。</summary>
            private readonly Dictionary<string, int> _signatures;

            /// <summary>用户显式写的成员名（短名兜底要避开它们）。</summary>
            private readonly HashSet<string> _reservedAliases;

            /// <summary>自动别名的长度上限（UTF-8 字节）；0 = 不限。</summary>
            private readonly int _maxAliasLength;

            /// <summary><c>C01/C02/…</c> 的序号游标（每次投影从 1 起）。</summary>
            private int _fallbackSeq;

            /// <summary>SELECT 列表（顺序即输出列序）。</summary>
            public readonly List<SelectItem> Items = new List<SelectItem>();

            public ProjectionBuffer(bool deduplicate, int maxAliasLength, HashSet<string> reservedAliases)
            {
                _signatures = deduplicate
                    ? new Dictionary<string, int>(StringComparer.Ordinal)
                    : null;
                _maxAliasLength = maxAliasLength;
                _reservedAliases = reservedAliases;
            }

            /// <summary>本次投影是否启用同源列去重。</summary>
            public bool Deduplicate
            {
                get { return _signatures != null; }
            }

            /// <summary>
            /// 本次投影是否出现过<b>嵌套对象</b>（一个成员对应多列）。由
            /// <see cref="TranslateShape"/> 在造嵌套容器时置位。
            /// </summary>
            public bool HasNestedObject { get; set; }

            /// <summary>
            /// 追加一个投影项，返回它的列序号。
            /// <para>
            /// ★ <b>P30：只要该列带别名</b>（自动拼的 <c>表别名_属性名</c> / 嵌套路径列，
            /// 或<b>用户显式写的成员名</b>）且超过方言上限，就改用 <c>C01/C02/…</c> 短名。
            /// 用户显式命名也由我们内部兜底（用户拍板：「内部给他优化」）—— 超长别名在
            /// Oracle 是硬报错、在 PostgreSQL 是<b>静默截断</b>，都不是用户能自己解决的。
            /// </para>
            /// </summary>
            public int Add(SqlNodeBase expression, string alias)
            {
                if (alias != null && _maxAliasLength > 0
                    && Utf8ByteCount(alias) > _maxAliasLength)
                {
                    alias = NextFallbackAlias();
                }

                Items.Add(new SelectItem(expression, alias));
                return Items.Count - 1;
            }

            /// <summary>取某列的最终别名（可能已被短名兜底改写）。</summary>
            public string AliasAt(int index)
            {
                return Items[index].Alias;
            }

            /// <summary>按同源列签名反查列序号；未登记或本次不去重时返回 -1。</summary>
            public int FindSignature(string signature)
            {
                int index;
                if (_signatures != null && _signatures.TryGetValue(signature, out index))
                {
                    return index;
                }

                return -1;
            }

            /// <summary>登记「同源列签名 → 列序号」（本次不去重时为空操作）。</summary>
            public void RegisterSignature(string signature, int index)
            {
                if (_signatures != null)
                {
                    _signatures[signature] = index;
                }
            }

            /// <summary>
            /// 取下一个可用的 <c>C&lt;nn&gt;</c> 短名（P30：两位补零，<c>C01</c> 起）：
            /// 跳过用户已占用的名字与已发出的列名
            /// （用户假定「C01/C02 绝对不会出现」，这里用实际占用来保证）。
            /// </summary>
            private string NextFallbackAlias()
            {
                while (true)
                {
                    _fallbackSeq++;
                    string candidate = "C" + _fallbackSeq.ToString("00");
                    if (_reservedAliases != null && _reservedAliases.Contains(candidate))
                    {
                        continue;
                    }

                    bool used = false;
                    for (int i = 0; i < Items.Count; i++)
                    {
                        if (string.Equals(Items[i].Alias, candidate, StringComparison.Ordinal))
                        {
                            used = true;
                            break;
                        }
                    }

                    if (!used)
                    {
                        return candidate;
                    }
                }
            }
        }

        /// <summary>
        /// 别名的长度口径：<b>UTF-8 字节数</b>。
        /// <para>
        /// 各库按字符集字节数判长度（Oracle 的 30 就是 30 字节），非 ASCII 属性名
        /// （如中文）会按 3 字节/字算 —— 用字节数是更保守的一侧。
        /// </para>
        /// </summary>
        private static int Utf8ByteCount(string text)
        {
            return System.Text.Encoding.UTF8.GetByteCount(text);
        }

        /// <summary>探测表达式里是否（递归）出现整实体引用（lambda 参数）。</summary>
        private static bool ContainsWholeEntity(Expression expression)
        {
            expression = StripConvert(expression);

            if (expression is ParameterExpression)
            {
                return true;
            }

            MemberInitExpression memberInit = expression as MemberInitExpression;
            if (memberInit != null)
            {
                for (int i = 0; i < memberInit.Bindings.Count; i++)
                {
                    MemberAssignment assignment = memberInit.Bindings[i] as MemberAssignment;
                    if (assignment != null && ContainsWholeEntity(assignment.Expression))
                    {
                        return true;
                    }
                }

                return false;
            }

            NewExpression newExpr = expression as NewExpression;
            if (newExpr != null && newExpr.Arguments != null)
            {
                for (int i = 0; i < newExpr.Arguments.Count; i++)
                {
                    if (ContainsWholeEntity(newExpr.Arguments[i]))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static Type GetMemberType(MemberInfo member)
        {
            PropertyInfo property = member as PropertyInfo;
            if (property != null)
            {
                return property.PropertyType;
            }

            FieldInfo field = member as FieldInfo;
            return field == null ? null : field.FieldType;
        }

        /// <summary>
        /// 构建期别名唯一性校验（P28）：整实体展开产出的 <c>别名_属性名</c>（以及 P29 嵌套成员的
        /// <c>路径_成员名</c>）可能与用户显式写的成员别名相撞；撞了就抛（而不是交给数据库报错）。
        /// <para>
        /// ⚠️ 这是<b>兜底</b>：超长别名（自动拼名与用户显式名，P30）已先被 <c>C01/C02…</c> 改写
        /// （<see cref="ProjectionBuffer"/>），能走到这里的只有「本来就撞上」的情况 —— 用户改个名即可。
        /// </para>
        /// </summary>
        private void EnsureUniqueColumnAliases(List<SelectItem> items)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < items.Count; i++)
            {
                string alias = items[i].Alias;
                if (alias == null)
                {
                    continue;
                }

                if (!seen.Add(alias))
                {
                    throw new NotSupportedException(
                        "投影列别名「" + alias + "」重复。自动列名为「别名_属性名」（嵌套成员为"
                        + "「路径_成员名」），请为产生冲突的显式成员改用其它别名。",
                        "整体实体投影",
                        _dialectName,
                        null);
                }
            }
        }

        /// <summary>
        /// 把 GroupBy 的分组键 body 展开成列列表（V19 §3.3；V37 起只认数组形态）。
        /// <para>
        /// 与 <see cref="TranslateProjection(Expression)"/> 的差别：不产生别名、只产出表达式列表。
        /// </para>
        /// <para>
        /// <b>V37 定版</b>：键一律写成编译期数组字面量 <c>x =&gt; new object[]{ b.LotNo, d.DefectCode }</c>，
        /// 与排序族同一种插槽形态。<b>单列也必须写数组</b>（<c>x =&gt; new object[]{ b.LotNo }</c>）。
        /// 旧的两条宽容分支（匿名对象 <c>new {{ … }}</c>、裸标量回落）<b>已删除</b>：
        /// 公共 API 只收 <c>object[]</c>，它们已是死代码；留着就等于留一条与口径相冲的第二语义。
        /// </para>
        /// </summary>
        internal IList<SqlNodeBase> TranslateGroupByKey(Expression body)
        {
            List<SqlNodeBase> keys = new List<SqlNodeBase>();

            NewArrayExpression array = StripConvert(body) as NewArrayExpression;
            if (array == null || array.NodeType != ExpressionType.NewArrayInit)
            {
                throw new NotSupportedException(
                    "GroupBy 的分组键必须写成编译期数组字面量，例如 x => new object[]{ x.A, x.B }。"
                    + "（单列也要写数组：x => new object[]{ x.A }）",
                    FeatureGroupByShape,
                    _dialectName,
                    null);
            }

            if (array.Expressions.Count == 0)
            {
                throw new NotSupportedException(
                    "GroupBy 的分组键数组不能为空：空数组不产生任何 GROUP BY 键。",
                    FeatureGroupByShape,
                    _dialectName,
                    null);
            }

            // ── D222：分组元素（ROLLUP / CUBE / GROUPING SETS）──
            // 规则：分组元素只能出现在数组**尾部的一段连续位置**，且普通列必须在它们之前。
            //   ① 只有一个 ROLLUP/CUBE，且必须是最后一个；
            //   ② GROUPING SETS 由连续的多个 Sql.GroupingSet(...) 组成，合并成一个元素；
            //   ③ 两者**不得混用**（SQL 也没这种写法）。
            // 为什么要求「放尾部」：MySQL 的 `WITH ROLLUP` 是 GROUP BY 列表的**后缀**，
            // 只能作用在末尾；而分组元素之间的先后不影响产生的分组集，所以这条限制不损失语义。
            int firstElement = -1;
            for (int i = 0; i < array.Expressions.Count; i++)
            {
                if (GroupingElementKindOf(StripConvert(array.Expressions[i]) as MethodCallExpression) != null)
                {
                    firstElement = i;
                    break;
                }
            }

            if (firstElement >= 0)
            {
                keys.AddRange(BuildGroupingElements(array, firstElement));
            }
            else
            {
                for (int i = 0; i < array.Expressions.Count; i++)
                {
                    keys.Add(Visit(array.Expressions[i], null));
                }
            }

            return keys;
        }

        /// <summary>D222：识别分组元素标记（Rollup / Cube / GroupingSet）；不是标记返回 null。</summary>
        private static GroupingElementKind? GroupingElementKindOf(MethodCallExpression call)
        {
            if (call == null)
            {
                return null;
            }

            MethodInfo method = call.Method;
            if (SameGenericMethod(method, SqlRollupDef))
            {
                return GroupingElementKind.Rollup;
            }

            if (SameGenericMethod(method, SqlCubeDef))
            {
                return GroupingElementKind.Cube;
            }

            if (SameGenericMethod(method, SqlGroupingSetDef))
            {
                return GroupingElementKind.GroupingSets;
            }

            return null;
        }

        /// <summary>
        /// D222：把尾部连续的分组元素标记构建成一个 <see cref="GroupingElementNode"/>。
        /// <para>普通列先逐个翻译并登记（供 <c>GROUPING()</c> 校验实参），再处理元素。</para>
        /// </summary>
        /// <param name="array">GroupBy 的数组字面量。</param>
        /// <param name="firstElement">第一个分组元素的下标。</param>
        private List<SqlNodeBase> BuildGroupingElements(NewArrayExpression array, int firstElement)
        {
            List<SqlNodeBase> keys = new List<SqlNodeBase>();

            // ① 元素之前的部分必须是普通列
            for (int i = 0; i < firstElement; i++)
            {
                keys.Add(Visit(array.Expressions[i], null));
            }

            // ② 尾部连续的分组元素
            List<GroupingElementKind> kinds = new List<GroupingElementKind>();
            List<MethodCallExpression> calls = new List<MethodCallExpression>();
            for (int i = firstElement; i < array.Expressions.Count; i++)
            {
                MethodCallExpression call = StripConvert(array.Expressions[i]) as MethodCallExpression;
                GroupingElementKind? kind = GroupingElementKindOf(call);
                if (kind == null)
                {
                    throw new NotSupportedException(
                        "分组元素（Sql.Rollup / Sql.Cube / Sql.GroupingSet）必须是 GroupBy 数组的**最后一段**，"
                        + "后面不能再跟普通列。当前第 " + (i + 1) + " 个元素是普通列「"
                        + array.Expressions[i].ToString() + "」。"
                        + "原因：MySQL 的 WITH ROLLUP 是整条 GROUP BY 子句的**后缀**，只能作用在末尾；"
                        + "而分组元素之间的先后不影响产生的分组集，所以「放最后」不损失语义，五家可以共用一个位置约束。",
                        FeatureGroupingElement,
                        _dialectName,
                        null);
                }

                kinds.Add(kind.Value);
                calls.Add(call);
            }

            // ③ 不得混用
            bool hasSet = kinds.Contains(GroupingElementKind.GroupingSets);
            bool hasRollupOrCube = kinds.Contains(GroupingElementKind.Rollup)
                || kinds.Contains(GroupingElementKind.Cube);
            if (hasSet && hasRollupOrCube)
            {
                throw new NotSupportedException(
                    "Sql.GroupingSet(...) 不能与 Sql.Rollup(...) / Sql.Cube(...) 混用："
                    + "两者是并列的两种分组元素，SQL 也没有组合写法。"
                    + "请二选一：① 用 Sql.Rollup / Sql.Cube 表达「按前缀逐级」或「全组合」；"
                    + "② 用若干个 Sql.GroupingSet(...) 把需要的分组集逐个列出（含 Sql.GroupingSet() 表示空集）。",
                    FeatureGroupingElement,
                    _dialectName,
                    null);
            }

            // ④ ROLLUP / CUBE 至多一个
            if (hasRollupOrCube && kinds.Count > 1)
            {
                throw new NotSupportedException(
                    "Sql.Rollup / Sql.Cube 一次只能用一个：它们各自已经表达了「一组」分组集，"
                    + "叠加没有 SQL 语义（MySQL 的 WITH ROLLUP 也只能出现一次）。"
                    + "要表达任意分组集组合，请改用若干个 Sql.GroupingSet(...)。",
                    FeatureGroupingElement,
                    _dialectName,
                    null);
            }

            // ⑤ 能力位检查（★ 只有部分数据库支持）
            GroupingElementKind primary = kinds[0];
            EnsureGroupingElementSupported(primary);

            // ⑤b 部分 ROLLUP：`GROUP BY <普通列>, ROLLUP(...)` 在 MySQL 上**表达不出来**。
            //    MySQL 的 WITH ROLLUP 是整条子句的后缀，只作用于全部列 ⇒ 会多出一行总计。
            //    真库实测（2026-11-10）：三行数据下多出 (NULL, NULL, 22)。这不是写法差异，是语义不同。
            if (primary == GroupingElementKind.Rollup && firstElement > 0)
            {
                DialectCapabilities capabilities = _dialect == null ? null : _dialect.Capabilities;
                if (capabilities == null || !capabilities.SupportsRollupWithPlainColumns)
                {
                    throw new NotSupportedException(
                        "方言 " + _dialectName + " 不支持「部分 ROLLUP」，即 "
                        + "GroupBy(x => new object[] { x.Region, Sql.Rollup(x.Year, x.Month) }) 这种写法。"
                        + "原因：该方言的 ROLLUP 只能作用在**全部**分组列上 —— "
                        + "它会把 region 也一起卷进去，结果比你要的**多一行总计**（真库实测确认），"
                        + "属语义不同而不是写法不同，所以本库不替你猜、也不偷偷补 HAVING 过滤。"
                        + "三条出路：① 用 Sql.Raw 手写这条 GROUP BY（并自己过滤多余的总计行）；"
                        + "② 改成「全部卷」的 Sql.Rollup(x.Region, x.Year, x.Month)（多了总计行，但没有多余层级）；"
                        + "③ 换用支持部分 ROLLUP 的方言（SQL Server / PostgreSQL / Oracle）。",
                        FeatureGroupingElement,
                        _dialectName,
                        null);
                }
            }

            // ⑥ 构建节点
            if (primary == GroupingElementKind.GroupingSets)
            {
                List<IList<SqlNodeBase>> sets = new List<IList<SqlNodeBase>>();
                for (int i = 0; i < calls.Count; i++)
                {
                    sets.Add(TranslateGroupingSetColumns(calls[i]));
                }

                keys.Add(new GroupingElementNode(GroupingElementKind.GroupingSets, null, sets));
                return keys;
            }

            List<SqlNodeBase> columns = TranslateGroupingElementColumns(calls[0], primary);
            keys.Add(new GroupingElementNode(primary, columns, null));
            return keys;
        }

        /// <summary>D222：抽取 <c>Sql.Rollup(...)</c> / <c>Sql.Cube(...)</c> 的列（至少一列）。</summary>
        private List<SqlNodeBase> TranslateGroupingElementColumns(MethodCallExpression call, GroupingElementKind kind)
        {
            List<SqlNodeBase> columns = TranslateGroupingSetColumns(call);
            if (columns.Count == 0)
            {
                string name = kind == GroupingElementKind.Rollup ? "Rollup" : "Cube";
                throw new NotSupportedException(
                    "Sql." + name + "(...) 至少要一列。"
                    + "原因：ROLLUP/CUBE 是对「若干列」逐级/全组合地产生分组集，零列没有任何语义"
                    + "（要「只有总计行」请用单个 Sql.GroupingSet()）。",
                    FeatureGroupingElement,
                    _dialectName,
                    null);
            }

            return columns;
        }

        /// <summary>D222：把一个 <c>GroupingSet(...)</c> / <c>Rollup(...)</c> / <c>Cube(...)</c> 的实参展开成列。</summary>
        private List<SqlNodeBase> TranslateGroupingSetColumns(MethodCallExpression call)
        {
            List<SqlNodeBase> columns = new List<SqlNodeBase>();

            // params object[] ⇒ 编译器生成 NewArrayInit；零参时是空数组
            if (call.Arguments.Count == 0)
            {
                return columns;
            }

            NewArrayExpression array = StripConvert(call.Arguments[0]) as NewArrayExpression;
            if (array == null || array.NodeType != ExpressionType.NewArrayInit)
            {
                throw new NotSupportedException(
                    "分组元素的实参必须是编译期写出的列清单，例如 Sql.Rollup(x.Year, x.Month)。"
                    + "不接受运行期拼出来的数组（列名必须能在构建期确定）。",
                    FeatureGroupingElement,
                    _dialectName,
                    null);
            }

            for (int i = 0; i < array.Expressions.Count; i++)
            {
                columns.Add(Visit(StripConvert(array.Expressions[i]), null));
            }

            return columns;
        }

        /// <summary>
        /// D222：<b>★ 只有部分数据库支持</b> —— 方言缺该语法时构建期否决（不做 UNION ALL 模拟）。
        /// </summary>
        /// <param name="kind">分组元素种类。</param>
        private void EnsureGroupingElementSupported(GroupingElementKind kind)
        {
            DialectCapabilities capabilities = _dialect == null ? null : _dialect.Capabilities;
            bool supported;
            string name;
            string detail;

            if (kind == GroupingElementKind.Rollup)
            {
                supported = capabilities != null && capabilities.SupportsRollup;
                name = "Sql.Rollup(...)";
                detail = "ROLLUP（GROUP BY ROLLUP(a, b) / MySQL 的 GROUP BY a, b WITH ROLLUP）";
            }
            else if (kind == GroupingElementKind.Cube)
            {
                supported = capabilities != null && capabilities.SupportsCube;
                name = "Sql.Cube(...)";
                detail = "CUBE（GROUP BY CUBE(a, b)）";
            }
            else
            {
                supported = capabilities != null && capabilities.SupportsGroupingSets;
                name = "Sql.GroupingSet(...)";
                detail = "GROUPING SETS（GROUP BY GROUPING SETS ((a),(b),())）";
            }

            if (supported)
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + _dialectName + " 不支持 " + name + "。"
                + "原因：" + detail + " 只有部分数据库提供 —— "
                + "实测：ROLLUP 为 SQL Server / PostgreSQL / MySQL / Oracle 支持、SQLite 没有；"
                + "CUBE 与 GROUPING SETS 为 SQL Server / PostgreSQL / Oracle 支持、MySQL 与 SQLite 都没有。"
                + "本库**不做 UNION ALL 模拟**：模拟要把 GROUP BY 改成多条查询的并集，"
                + "会与 HAVING / ORDER BY / 分页 / 嵌套派生表交叉，还要为 GROUPING() 在每一支替换成字面量，"
                + "属于无法保证等价的可控范围之外。"
                + "三条出路：① 换用支持该语法的方言；"
                + "② 用 Sql.Raw 手写多个分组查询的 UNION ALL（分组集个数 × 一份 SQL，由你负责 ORDER BY 与 GROUPING 标记）；"
                + "③ 在应用层分几次查询再合并。",
                FeatureGroupingElement,
                _dialectName,
                null);
        }

        /// <summary>
        /// 递归翻译。
        /// </summary>
        /// <param name="node">当前表达式节点。</param>
        /// <param name="typeHint">
        /// 对面操作数的列信息。当本侧是常量或闭包变量时，用它推导参数的声明类型
        /// （否则 <c>[Column(Length=50)]</c> 这类声明就白写了，参数会按 nvarchar(max) 发出去）。
        /// </param>
        private SqlNodeBase Visit(Expression node, ColumnInfo typeHint)
        {
            switch (node.NodeType)
            {
                case ExpressionType.AndAlso:
                    return VisitBinary(BinaryOperator.And, (BinaryExpression)node);

                case ExpressionType.OrElse:
                    return VisitBinary(BinaryOperator.Or, (BinaryExpression)node);

                // D189：`&` / `|` 在 C# 里既是「逻辑（非短路）」也是「按位」——
                //   布尔操作数走逻辑 And/Or（语义等价，短路与否对纯表达式无差别）；
                //   整型操作数才是按位运算，单独两个节点交给渲染器出方言写法。
                //   （此前一律落到「不支持的表达式形态：And」，且文案把 `&` 说成 And，用户对不上号。）
                case ExpressionType.And:
                    return VisitBinary(
                        IsIntegralType(((BinaryExpression)node).Left.Type)
                            ? BinaryOperator.BitwiseAnd
                            : BinaryOperator.And,
                        (BinaryExpression)node);

                case ExpressionType.Or:
                    return VisitBinary(
                        IsIntegralType(((BinaryExpression)node).Left.Type)
                            ? BinaryOperator.BitwiseOr
                            : BinaryOperator.Or,
                        (BinaryExpression)node);

                case ExpressionType.Equal:
                    return VisitComparison(BinaryOperator.Equal, (BinaryExpression)node);

                case ExpressionType.NotEqual:
                    return VisitComparison(BinaryOperator.NotEqual, (BinaryExpression)node);

                case ExpressionType.LessThan:
                    return VisitComparison(BinaryOperator.LessThan, (BinaryExpression)node);

                case ExpressionType.LessThanOrEqual:
                    return VisitComparison(BinaryOperator.LessThanOrEqual, (BinaryExpression)node);

                case ExpressionType.GreaterThan:
                    return VisitComparison(BinaryOperator.GreaterThan, (BinaryExpression)node);

                case ExpressionType.GreaterThanOrEqual:
                    return VisitComparison(BinaryOperator.GreaterThanOrEqual, (BinaryExpression)node);

                case ExpressionType.Add:
                    return VisitAdd((BinaryExpression)node);

                case ExpressionType.Subtract:
                    return VisitBinary(BinaryOperator.Subtract, (BinaryExpression)node);

                case ExpressionType.Multiply:
                    return VisitBinary(BinaryOperator.Multiply, (BinaryExpression)node);

                case ExpressionType.Divide:
                    return VisitBinary(BinaryOperator.Divide, (BinaryExpression)node);

                case ExpressionType.Modulo:
                    return VisitBinary(BinaryOperator.Modulo, (BinaryExpression)node);

                case ExpressionType.Not:
                    return VisitNot((UnaryExpression)node);

                case ExpressionType.Negate:
                    return new UnaryNode(UnaryOperator.Negate, Visit(((UnaryExpression)node).Operand, null));

                case ExpressionType.Constant:
                    return VisitConstant((ConstantExpression)node, typeHint);

                case ExpressionType.MemberAccess:
                    return VisitMember((MemberExpression)node, typeHint);

                case ExpressionType.Call:
                    return VisitMethodCall((MethodCallExpression)node, typeHint);

                case ExpressionType.Conditional:
                    return VisitConditional((ConditionalExpression)node, typeHint);

                case ExpressionType.New:
                    return VisitNew((NewExpression)node, typeHint);

                case ExpressionType.Convert:
                case ExpressionType.ConvertChecked:
                    return VisitConvert((UnaryExpression)node, typeHint);

                default:
                    throw Unsupported(node);
            }
        }

        // ─────────────────────── 布尔列（V67） ───────────────────────

        /// <summary>该 CLR 类型是否承载布尔（<c>bool</c> / <c>bool?</c>）。</summary>
        private static bool IsBooleanType(Type type)
        {
            return type == typeof(bool) || type == typeof(bool?);
        }

        /// <summary>该 CLR 类型是可空布尔。</summary>
        private static bool IsNullableBoolean(Type type)
        {
            return type == typeof(bool?);
        }

        /// <summary>逻辑组合运算符（两侧操作数仍是谓词）。</summary>
        private static bool IsLogicalOperator(BinaryOperator op)
        {
            return op == BinaryOperator.And || op == BinaryOperator.Or;
        }

        /// <summary>在「谓词位」下求值一个子表达式，返回后复原位置。</summary>
        private SqlNodeBase VisitAsPredicate(Expression node, ColumnInfo typeHint)
        {
            BooleanPosition saved = _boolPosition;
            _boolPosition = BooleanPosition.Predicate;

            try
            {
                return Visit(node, typeHint);
            }
            finally
            {
                _boolPosition = saved;
            }
        }

        /// <summary>在「值位」下求值一个子表达式，返回后复原位置。</summary>
        private SqlNodeBase VisitAsValue(Expression node, ColumnInfo typeHint)
        {
            BooleanPosition saved = _boolPosition;
            _boolPosition = BooleanPosition.Value;

            try
            {
                return Visit(node, typeHint);
            }
            finally
            {
                _boolPosition = saved;
            }
        }

        /// <summary>
        /// 常量。
        /// <para>
        /// <b>布尔常量在谓词位不能直译成参数</b>：<c>WHERE @p0</c> 在 T-SQL 与 Oracle 都是
        /// 「条件位置出现非布尔表达式」的语法错（MySQL / PG / SQLite 恰好能跑），
        /// 直译就成了「三库能跑、两库报错」。这里退化成恒真 / 恒假谓词，五方言逐字相同。
        /// </para>
        /// </summary>
        private SqlNodeBase VisitConstant(ConstantExpression node, ColumnInfo typeHint)
        {
            if (_boolPosition == BooleanPosition.Predicate && IsBooleanType(node.Type))
            {
                return ConstantPredicate(node.Value is bool && (bool)node.Value);
            }

            // ★ D202：Oracle 把 '' 当作 NULL ⇒ 值位空串会静默变 NULL。
            //   拼接操作数除外（那一条在 Oracle 上幂等，见 _insideStringConcat）。
            if (!_insideStringConcat)
            {
                EmptyStringValueGuard.Require(_dialect, _dialectName, node.Value);
            }

            // D214：带上表达式自身的静态类型 —— 空值常量没有别的类型线索。
            return _parameters.Add(node.Value, typeHint, node.Type);
        }

        /// <summary>恒真 / 恒假谓词：<c>1 = 1</c> / <c>1 = 0</c>（五方言逐字相同）。</summary>
        private static SqlNodeBase ConstantPredicate(bool value)
        {
            return new BinaryNode(
                BinaryOperator.Equal,
                new LiteralNode(1),
                new LiteralNode(value ? 1 : 0));
        }

        /// <summary>
        /// 取反。
        /// <para>
        /// <b>极性折叠用迭代、不用递归</b>：<c>!!x</c> / <c>!!!x</c> 的层数事先不可知，
        /// 而语义只取决于奇偶 —— 一次 while 剥完所有 <c>!</c>、只留一个奇偶位，
        /// 与 EF Core 的折叠方式一致（递归展开既无必要，还会让栈深跟着表达式深度增长）。
        /// </para>
        /// <para>
        /// 剥完之后按<b>语法位置</b>分两条路：
        /// <list type="bullet">
        /// <item>谓词位：布尔列直接出 <c>col = @p0</c>（参数值由奇偶决定），不生成 <c>NOT</c>；</item>
        /// <item>值位：布尔列出 <see cref="BooleanValueNode"/>，把「怎么写」交给渲染器按方言选。</item>
        /// </list>
        /// 其余形态（<c>!(a &gt; 1)</c>、<c>!(a &amp;&amp; b)</c>）保持原路：偶数层还原操作数，
        /// 奇数层包 <see cref="UnaryNode"/>。
        /// </para>
        /// </summary>
        private SqlNodeBase VisitNot(UnaryExpression node)
        {
            bool negated = false;
            Expression operand = node;

            while (operand.NodeType == ExpressionType.Not)
            {
                negated = !negated;
                operand = ((UnaryExpression)operand).Operand;
            }

            ColumnInfo column = TryResolveColumn(operand);
            if (column != null && IsBooleanType(column.ClrType))
            {
                ColumnNode reference = ResolveColumnReference(operand, column);

                return _boolPosition == BooleanPosition.Predicate
                    ? BooleanPredicate(reference, !negated, false, column)
                    : new BooleanValueNode(reference, negated);
            }

            SqlNodeBase inner = Visit(operand, null);

            // ── 极性折叠：IN 子查询 ──
            // `!col.In(子查询)` 走 `BuildInSubquery` 得到 InSubqueryNode(Negated=false)，
            // 再到这里被外层 `!` 包成 `NOT (col IN (SELECT …))`。语义虽然逐行等价，
            // 但字面上不是 SQL 惯用的 `NOT IN`。这里识别 InSubqueryNode 并翻转其 Negated 位，
            // 直接产出 `col NOT IN (SELECT …)` —— 与 EXISTS / IN 集合那两族保持一致的折叠策略。
            if (negated)
            {
                InSubqueryNode inSubquery = inner as InSubqueryNode;
                if (inSubquery != null)
                {
                    return new InSubqueryNode(inSubquery.Operand, inSubquery.SubQuery, !inSubquery.Negated);
                }
            }

            // 偶数层：!!x 与 x 逐行等价（含 NULL），直接还原，不留冗余括号。
            return negated ? new UnaryNode(UnaryOperator.Not, inner) : inner;
        }

        /// <summary>
        /// 把「lambda 参数的布尔属性访问」落成列引用。
        /// 前提：<see cref="TryResolveColumn"/> 已确认 <paramref name="operand"/> 是
        /// 「参数.属性」形态且列存在。
        /// </summary>
        private ColumnNode ResolveColumnReference(Expression operand, ColumnInfo column)
        {
            MemberExpression member = (MemberExpression)operand;
            SourceBinding binding = ResolveSource((ParameterExpression)member.Expression);

            // 带上列元数据（D289）：比较时另一侧的常量要按这一列的转换器转。
            return new ColumnNode(binding.Alias, column.ColumnName) { Column = column };
        }

        /// <summary>
        /// 命中「结果列展开」时返回投影里的真实表达式节点，否则 null（D181）。
        /// <para>
        /// 只在 <see cref="BuildSortKeyNode"/> 打开的复合键区间内生效：裸键（<c>r.Id</c>）必须
        /// 保持别名形态（五家都接受独立成项的别名，且产物与展开前逐字相同）。
        /// </para>
        /// <para>
        /// <b>谓词位的布尔列要补谓词形态</b>：展开出来的若是布尔列（<c>Select(o =&gt; new { F = o.Flag })</c>
        /// 后写 <c>CASE WHEN r.F …</c>），直译会得到 <c>CASE WHEN [flag]</c> —— T-SQL 4145 /
        /// Oracle 同样不合法。故此处复用 <see cref="BooleanPredicate"/> 改成 <c>[flag] = @p0</c>。
        /// </para>
        /// </summary>
        private SqlNodeBase TryExpandResultColumn(ColumnInfo column)
        {
            if (!_expandResultColumns || _resultColumnExpansion == null || column == null)
            {
                return null;
            }

            SqlNodeBase replacement;
            if (!_resultColumnExpansion.TryGetValue(column.ColumnName, out replacement) || replacement == null)
            {
                return null;
            }

            if (_boolPosition == BooleanPosition.Predicate && IsBooleanType(column.ClrType))
            {
                return BooleanPredicate(replacement, true, false, column);
            }

            return replacement;
        }

        /// <summary>
        /// 布尔列的谓词形态：<c>col = @p0</c>，参数值就是期望的真假。
        /// <para>
        /// <b>为什么用参数不用字面量</b>：参数化后五方言逐字相同（<c>col = @p0</c>），
        /// 而字面量各有各的拼法（PG 要 <c>true</c>、SS 要 <c>1</c>、Oracle 要 <c>1</c>，
        /// PG 上 <c>col = 1</c> 还是类型错）。
        /// </para>
        /// <para>
        /// <b>为什么不用 <c>&lt;&gt;</c></b>：多数库无法用它走索引（实测 SQLite 上
        /// <c>&lt;&gt;</c> 与 <c>NOT</c> 全部退化为 SCAN，只有 <c>=</c> 走 SEARCH），
        /// 且它在 NULL 上的行为需要额外推理 —— 取反只是把期望值翻过来，用 <c>=</c> 表达最直接。
        /// </para>
        /// <para>
        /// <paramref name="matchNull"/> 为 true 时补 <c>OR col IS NULL</c>，
        /// 专供 C# <c>bool?</c> 的 <c>!=</c>：lifted 语义里 <c>null != false</c> 是 <c>true</c>，
        /// 而 SQL 的 <c>col = @p0</c> 遇 NULL 是 UNKNOWN、不命中，直译会漏行。
        /// </para>
        /// </summary>
        /// <param name="column">作为谓词的节点（裸布尔列，或展开后的投影表达式）。</param>
        /// <param name="expected">期望的真假值（<c>col = @p0</c> 里的 <c>@p0</c>）。</param>
        /// <param name="matchNull">是否补 <c>OR col IS NULL</c>（<c>bool?</c> 的 <c>!=</c> 语义）。</param>
        /// <param name="sourceColumn">
        /// 该谓词对应的<b>实体列</b>（可为 null）。<b>必须传</b>，否则列上的
        /// <c>[ValueConverter]</c> 不会应用：<c>bool ↔ "Y"/"N"</c> 的列会绑定 <c>@p0 = false</c>，
        /// 而库里存的是 <c>'N'</c> —— 查不到、还不报错（D289 缺陷 ①）。
        /// </param>
        private SqlNodeBase BooleanPredicate(SqlNodeBase column, bool expected, bool matchNull, ColumnInfo sourceColumn)
        {
            // 节点自己带的列信息最准（VisitMember 填的）；投影展开出来的节点没有，就用调用方给的。
            ColumnNode asColumnNode = column as ColumnNode;

            ColumnInfo converterColumn = asColumnNode == null ? null : asColumnNode.Column;
            if (converterColumn == null)
            {
                converterColumn = sourceColumn;
            }

            SqlNodeBase comparison = new BinaryNode(
                BinaryOperator.Equal,
                column,
                _parameters.Add(expected, converterColumn));

            if (!matchNull)
            {
                return comparison;
            }

            return new BinaryNode(
                BinaryOperator.Or,
                comparison,
                new UnaryNode(UnaryOperator.IsNull, column));
        }

        /// <summary>
        /// 可求值的布尔常量（剥掉装箱 / 提升转换之后是 <c>true</c> / <c>false</c> 常量）。
        /// </summary>
        private static bool TryBooleanConstant(Expression node, out bool value)
        {
            value = false;

            if (!IsBooleanType(node.Type))
            {
                return false;
            }

            Expression bare = node;
            while (bare.NodeType == ExpressionType.Convert || bare.NodeType == ExpressionType.ConvertChecked)
            {
                bare = ((UnaryExpression)bare).Operand;
            }

            if (!(bare is ConstantExpression) || !(((ConstantExpression)bare).Value is bool))
            {
                return false;
            }

            value = (bool)((ConstantExpression)bare).Value;
            return true;
        }

        /// <summary>
        /// 折叠「布尔列 与 布尔常量」的比较：<c>x.Flag == true</c> → <c>col = @p0(true)</c>。
        /// <para>
        /// 不折叠其实也能跑（<c>bit = bit</c> / <c>bool = bool</c>），但 <c>!=</c> 那半边会漏 NULL 行
        /// （见 <see cref="BooleanPredicate"/> 的 <c>matchNull</c>）—— 折叠之后才有地方补。
        /// </para>
        /// <para>
        /// 只认「一侧是布尔列、另一侧是可求值的布尔常量」；两侧都是列（<c>a.Flag == b.Flag</c>）
        /// 原样落到 <see cref="VisitBinary"/>，出 <c>col = col</c>（五方言合法）。
        /// </para>
        /// </summary>
        private SqlNodeBase TryFoldBooleanComparison(BinaryOperator op, BinaryExpression node)
        {
            if (op != BinaryOperator.Equal && op != BinaryOperator.NotEqual)
            {
                return null;
            }

            if (!IsBooleanType(node.Left.Type) || !IsBooleanType(node.Right.Type))
            {
                return null;
            }

            ColumnInfo leftColumn = TryResolveColumn(node.Left);
            ColumnInfo rightColumn = TryResolveColumn(node.Right);

            // 两侧同为列 / 同为非列：不是「列 vs 常量」，不折。
            if ((leftColumn != null) == (rightColumn != null))
            {
                return null;
            }

            ColumnInfo info = leftColumn ?? rightColumn;
            Expression columnSide = leftColumn != null ? node.Left : node.Right;
            Expression constSide = leftColumn != null ? node.Right : node.Left;

            bool constant;
            if (!TryBooleanConstant(constSide, out constant))
            {
                return null;
            }

            // == 期望列等于常量；!= 期望列等于常量的反面。
            bool expected = op == BinaryOperator.Equal ? constant : !constant;
            bool matchNull = op == BinaryOperator.NotEqual && IsNullableBoolean(info.ClrType);

            ColumnNode reference = ResolveColumnReference(columnSide, info);

            if (_boolPosition == BooleanPosition.Predicate)
            {
                return BooleanPredicate(reference, expected, matchNull, info);
            }

            // 值位：`col = 参数` 本身就是合法值表达式，不比谓词位更需要特殊处理。
            // ★ 但常量同样要按该列的转换器转（D289 缺陷 ①）：bool↔"Y"/"N" 时这里必须绑 "Y"/"N"。
            return new BinaryNode(op, reference, _parameters.Add(expected, info));
        }

        /// <summary>
        /// Convert 节点：数值↔数值的 CLR 提升透明消解；装箱（→ object）透明消解
        /// （主计划 §4.16.3）；跨类型族（如数值↔字符串）暂不支持（显式 CAST 需 <c>Sql.Func</c> 承接）。
        /// </summary>
        private SqlNodeBase VisitConvert(UnaryExpression node, ColumnInfo typeHint)
        {
            Type source = node.Operand.Type;
            Type target = node.Type;

            // 装箱 / 转 object：透明消解（例如 Expression<Func<T, object>> 里的自动装箱）。
            if (target == typeof(object))
            {
                return Visit(node.Operand, typeHint);
            }

            if (IsNumeric(source) && IsNumeric(target))
            {
                // D186：小数 → 整数的显式转换是**向零截断**（C# 语义），
                // 而 SQL 的 CAST 在 PG / Oracle 上是四舍五入（实测 CAST(1.5 AS int) = 2）——
                // 透明消解会让 `(int)x.Amt` 静默变成「按库的规则取整」，
                // 读回时还会再被 Convert 按银行家舍入一次。改为显式截断节点，写法交给渲染器。
                if (IsIntegralType(target) && IsFractionalType(source))
                {
                    return new TruncateNode(Visit(node.Operand, typeHint));
                }

                // D186：小数 → 整数的显式转换是**向零截断**（C# 语义），
                // 而 SQL 的 CAST 在 PG / Oracle 上是四舍五入（实测 CAST(1.5 AS int) = 2）——
                // 透明消解会让 `(int)x.Amt` 静默变成「按库的规则取整」，
                // 读回时还会再被 Convert 按银行家舍入一次。改为显式截断节点，写法交给渲染器。
                return Visit(node.Operand, typeHint);
            }

            // 可空提升：剥掉。
            Type sourceNaked = TypeRegistry.StripNullable(source);
            Type targetNaked = TypeRegistry.StripNullable(target);
            if (sourceNaked == targetNaked)
            {
                return Visit(node.Operand, typeHint);
            }

            // ★ <b>枚举 → 整数的 Convert 透明消解</b>（D289）：
            //   编译器为「枚举与整数比较」「枚举 switch」等场景会插入这层 Convert，
            //   而它的语义就是"取底层数值" —— 与枚举本身的落库形状一致，不需要任何 SQL。
            //   <b>必须放行</b>：拦下来会让 `Where(x => x.Status == S.A)` 直接抛
            //   "不支持的显式类型转换"，而那条比较本该走列的 [ValueConverter]。
            //   消解后枚举值原样流到 VisitConstant → ParameterCollector.Add(column) → 转换。
            if (sourceNaked.IsEnum && IsIntegralType(targetNaked))
            {
                return Visit(node.Operand, typeHint);
            }

            throw new NotSupportedException(
                "不支持的显式类型转换：" + source.Name + " → " + target.Name + "。"
                + "跨类型族转换（数值↔字符串/日期）在五库上写法不同，不能靠猜 Convert 意图。"
                + "出路：先用变量做转换再参与表达式（闭包变量会参数化）。",
                "类型转换",
                _dialectName,
                null);
        }

        private static bool IsNumeric(Type type)
        {
            Type naked = TypeRegistry.StripNullable(type);
            return naked == typeof(int) || naked == typeof(long) || naked == typeof(short)
                || naked == typeof(byte) || naked == typeof(decimal) || naked == typeof(double)
                || naked == typeof(float) || naked == typeof(uint) || naked == typeof(ulong)
                || naked == typeof(ushort) || naked == typeof(sbyte);
        }

        /// <summary>
        /// 是否<b>整型</b>（无小数部分的数值族）。
        /// <para>
        /// 用于两处判定（D186）：<c>int / int</c> 是整数除法（C# 向零截断）；
        /// <c>(int)小数</c> 是截断转换。故意不含 <c>char</c>（它不是数值族）。
        /// </para>
        /// </summary>
        private static bool IsIntegralType(Type type)
        {
            Type naked = TypeRegistry.StripNullable(type);
            return naked == typeof(int) || naked == typeof(long) || naked == typeof(short)
                || naked == typeof(byte) || naked == typeof(uint) || naked == typeof(ulong)
                || naked == typeof(ushort) || naked == typeof(sbyte);
        }

        /// <summary>是否<b>带小数的</b>数值类型（decimal / double / float）—— 转换为整型时要截断。</summary>
        private static bool IsFractionalType(Type type)
        {
            Type naked = TypeRegistry.StripNullable(type);
            return naked == typeof(decimal) || naked == typeof(double) || naked == typeof(float);
        }

        /// <summary>
        /// <c>new</c> 表达式（D182）：<b>只接受「值类型的常量构造」</b>，例如
        /// <c>new DateOnly(2024, 6, 1)</c> / <c>new DateTime(2024, 1, 1)</c> / <c>new Guid("…")</c>。
        /// <para>
        /// <b>为什么需要它</b>：这是写「日期字面量」最自然的方式 ——
        /// <c>Where(x =&gt; x.D &gt;= new DateOnly(2024, 6, 1))</c> 此前直接抛
        /// 「不支持的表达式形态：New」，用户只能先在外部建个变量再引用（多一行、且丢失意图）。
        /// </para>
        /// <para>
        /// <b>判据</b>：① 是<b>值类型</b>（构造函数不可能有副作用、也不可能去查库）；
        /// ② <b>不含 lambda 参数引用</b>（含 <c>new DateOnly(x.Year, x.Month, x.Day)</c> 这种
        /// 「按列拼值」的形态仍不支持 —— 那不是常量，直译成参数会把一行算错成全场一个值）。
        /// 满足即整体求值成一个参数节点，与「在外部先算好变量再引用」产物逐字相同。
        /// </para>
        /// </summary>
        private SqlNodeBase VisitNew(NewExpression node, ColumnInfo typeHint)
        {
            if (!node.Type.IsValueType || ContainsParameterReference(node))
            {
                throw new NotSupportedException(
                    "不支持的 new 表达式：只有「值类型的常量构造」能出现在查询里"
                    + "（如 new DateOnly(2024, 6, 1)、new DateTime(2024, 1, 1)、new Guid(\"…\")）。"
                    + "当前形态是 " + node.Type.Name + (ContainsParameterReference(node)
                        ? "，且引用了 lambda 参数（按列拼值不是常量，会退化成全场一个值）"
                        : "，它不是值类型（引用类型对象的构造可能带副作用）")
                    + "。两条出路：① 在查询外先算好再引用这个变量；② 走逃生舱（Db）手写这一段。",
                    "成员访问",
                    _dialectName,
                    null);
            }

            return _parameters.Add(Evaluate(node), typeHint, node.Type);
        }

        /// <summary>
        /// 三元 <c>?:</c> → CASE（主计划 §4.13.7）。复用 CaseNode 渲染器。
        /// </summary>
        private SqlNodeBase VisitConditional(ConditionalExpression node, ColumnInfo typeHint)
        {
            CaseNode caseNode = new CaseNode();

            // 三元 ?: 里三个子表达式的位置各不相同：条件是谓词位，两个分支是值位。
            // 传错就会出 `CASE WHEN [flag] THEN …`（T-SQL 4145）。
            caseNode.Whens.Add(new CaseWhen(
                VisitAsPredicate(node.Test, null),
                VisitAsValue(node.IfTrue, typeHint)));
            caseNode.Else = VisitAsValue(node.IfFalse, typeHint);
            return caseNode;
        }

        /// <summary>
        /// <c>+</c> 的语义分派：C# 里<b>同一个 <see cref="ExpressionType.Add"/> 节点</b>
        /// 既表示数值加法，也表示字符串拼接，而 SQL 的 <c>+</c> 在五家里<b>只有 SQL Server</b>
        /// 恰好也当拼接。
        /// <para>
        /// 直译成 <c>+</c> 的后果（五库真库实测）：PostgreSQL 报
        /// <c>42883: operator does not exist: text + unknown</c>、Oracle 报 <c>ORA-01722</c>，
        /// 而 <b>MySQL / SQLite 静默按数值加法算出 0</b>（不报错、结果错）——
        /// 这是全库唯一一处会静默产出<b>错误结果</b>的翻译路径，所以必须在翻译期分流。
        /// </para>
        /// <para>
        /// 字符串拼接一律译成 <see cref="SqlFunction.Concat"/>，五方言由各自的
        /// <see cref="IFunctionDialect"/> 翻（SQL Server / MySQL / PostgreSQL / Oracle 出
        /// <c>CONCAT(...)</c>，SQLite 出 <c>(a || b)</c>）。多段拼接 <c>a + b + c</c>
        /// 自然形成嵌套 <c>Concat(Concat(a, b), c)</c> —— Oracle 的 <c>CONCAT</c> 只收两个实参，
        /// 嵌套是那里唯一的合法形态。
        /// </para>
        /// <para>
        /// ⚠️ <b>NULL 口径与 C# 不同</b>（SQL 侧事实，不是本库的取舍）：C# 里
        /// <c>null + "x"</c> 得 <c>"x"</c>；而 <c>CONCAT</c> 在 MySQL / SQLite 上<b>遇 NULL 返回 NULL</b>
        /// （SQL Server / Oracle / PostgreSQL 会忽略 NULL）。要在五库统一成「NULL 当空串」，
        /// 需显式 <c>Sql.Func.Coalesce(x.Col, "")</c> 包一层。
        /// </para>
        /// </summary>
        /// <param name="node">表达式树里的 <c>Add</c> 节点。</param>
        /// <returns>数值加法出 <see cref="BinaryNode"/>，字符串拼接出 <see cref="FunctionNode"/>。</returns>
        private SqlNodeBase VisitAdd(BinaryExpression node)
        {
            if (!IsStringConcat(node))
            {
                return VisitBinary(BinaryOperator.Add, node);
            }

            ColumnInfo leftColumn = TryResolveColumn(node.Left);
            ColumnInfo rightColumn = TryResolveColumn(node.Right);

            // 拼接两侧是「值」不是「谓词」：裸布尔列在这里必须保持裸列，
            // 否则会翻成 `col = @p0` 塞进 CONCAT。
            BooleanPosition saved = _boolPosition;
            _boolPosition = BooleanPosition.Value;

            // ★ D202：拼接里的空串放行 —— Oracle 的 `||` 把 NULL 当空串，
            //   `x.S || ''` 等价于 `x.S`（真库实测），拦它属于过度限制。
            bool savedConcat = _insideStringConcat;
            _insideStringConcat = true;

            try
            {
                SqlNodeBase left = Visit(node.Left, rightColumn);
                SqlNodeBase right = Visit(node.Right, leftColumn);

                return new FunctionNode(SqlFunction.Concat, new[] { left, right });
            }
            finally
            {
                _insideStringConcat = savedConcat;
                _boolPosition = saved;
            }
        }

        /// <summary>
        /// 这个 <c>Add</c> 节点是不是<b>字符串拼接</b>。
        /// <para>
        /// ① 正常情况：C# 编译器给字符串拼接的节点带 <c>Method</c> ——
        /// <c>string + string</c> 是 <c>String.Concat(string, string)</c>，
        /// <c>string + 数字</c> 是 <c>String.Concat(object, object)</c>，两者 <c>DeclaringType</c>
        /// 都是 <see cref="string"/>；数值加法的 <c>Method</c> 是 <c>null</c>
        /// （用户自定义 <c>operator +</c> 也不会是 <see cref="string"/>）。
        /// </para>
        /// <para>
        /// ② 兜底：手工 <see cref="Expression.Add(Expression, Expression)"/> 构造的树没有
        /// <c>Method</c>，此时看结果的静态类型 —— <c>+</c> 的结果是 <see cref="string"/> 时
        /// 只可能是拼接（数值加法永远不产出 string）。
        /// </para>
        /// </summary>
        private static bool IsStringConcat(BinaryExpression node)
        {
            MethodInfo method = node.Method;
            if (method != null)
            {
                return method.DeclaringType == typeof(string);
            }

            return node.Type == typeof(string);
        }

        private SqlNodeBase VisitBinary(BinaryOperator op, BinaryExpression node)
        {
            // ★ D203：除数为构建期可求出的 0 ⇒ 构建期否决。
            //   五家行为分裂（真库实测）：SQL Server / PostgreSQL / Oracle 抛异常，
            //   MySQL / SQLite 返回 NULL —— 后者落到非空成员时报的是「NULL 装不进 decimal」，
            //   指不到「你除零了」。两条路都是「这份 SQL 不可能对」。
            if (op == BinaryOperator.Divide && IsZeroConstant(node.Right))
            {
                throw new NotSupportedException(
                    "除数是 0：这条 SQL 在 SQL Server / PostgreSQL / Oracle 上会抛「除零」错误，"
                    + "在 MySQL / SQLite 上会返回 NULL —— 五家行为不一致，且没有一家给出你要的结果。"
                    + "两条出路：① 除数是常量 0 说明表达式写错了，换成实际除数；"
                    + "② 除数可能为 0（列 / 参数 / 计算结果）时改用 Sql.Func.SafeDivide(a, b)"
                    + "（返回可空，除零得 NULL），或 Sql.Func.SafeDivide(a, b, fallback)（除零给兜底值）。",
                    "除法",
                    _dialectName,
                    null);
            }

            ColumnInfo leftColumn = TryResolveColumn(node.Left);
            ColumnInfo rightColumn = TryResolveColumn(node.Right);

            // ★ 转换器列不能参与**算术**（P37，D289 缺陷 ③ 的收口）。
            //   转换只发生在「值的进出」：SQL 里用的是库侧形状（如 decimal 元 → int 分），
            //   算式在库侧按**库侧单位**算，结果不会再乘回 100 ⇒ 静默差 100 倍。
            //   FreeSql 文档里写着同一句限制（"MapType 仅支持 == 比较，无法实现 + - * /"），
            //   但它是"悄悄算错"，本库按「构建期否决、绝不静默降级」改为抛。
            if (IsArithmeticOperator(op))
            {
                EnsureNoConverterColumnInArithmetic(leftColumn, node.Left);
                EnsureNoConverterColumnInArithmetic(rightColumn, node.Right);
            }

            // 位置逐层传递：`&&` / `||` 的两侧仍是条件，比较/算术的两侧是值。
            // 传错就会出 `col = @p0 = @p1` 这种废 SQL —— 裸布尔列在谓词位要变成
            // `col = @p0`，在值位必须保持裸列。
            BooleanPosition saved = _boolPosition;
            _boolPosition = IsLogicalOperator(op) ? BooleanPosition.Predicate : BooleanPosition.Value;

            try
            {
                SqlNodeBase left = Visit(node.Left, rightColumn);
                SqlNodeBase right = Visit(node.Right, leftColumn);

                // D186：整数除法必须让渲染器知道 —— `a / b` 在 int/int 下 C# 向零截断，
                // 而 MySQL / Oracle 的 `/` 是精确除法（真库实测 7/2 → 3.5）。渲染器看不到
                // C# 静态类型，只能在翻译期把这个事实标在节点上。
                bool integerDivision = op == BinaryOperator.Divide
                    && IsIntegralType(node.Left.Type)
                    && IsIntegralType(node.Right.Type);

                return new BinaryNode(op, left, right, integerDivision);
            }
            finally
            {
                _boolPosition = saved;
            }
        }

        /// <summary>
        /// 比较运算。**与 null 的比较单独处理**——SQL 里 <c>= NULL</c> 恒为 UNKNOWN，
        /// 直译会让"查无此人"变成"永远查不到"，是结果层面的静默错误。
        /// <para>
        /// ★ <b>V90 补漏</b>：null 的判定此前只看<b>字面量</b>（<c>x.Status == null</c>），
        /// 于是最常见的那种写法漏了过去 ——
        /// <c>string s = null; ...Where(x =&gt; x.Status == s)</c> 会渲染成
        /// <c>"status" = @p0</c>（参数值 NULL），<b>恒不匹配任何行</b>。
        /// C# 语义里 <c>null == null</c> 是 true，所以「按可选筛选项查询」会静默返回空集 ——
        /// 与本段开头那句注释要防的正是同一个错误。现在两侧都按<b>构建期可求出的值</b>判定。
        /// </para>
        /// </summary>
        private SqlNodeBase VisitComparison(BinaryOperator op, BinaryExpression node)
        {
            // CompareTo 折叠：col.CompareTo(v) OP 0 → col OP @p（主计划 §4.16.2 形态 B）。
            SqlNodeBase folded = TryFoldCompareTo(op, node);
            if (folded != null)
            {
                return folded;
            }

            // 注：二进制列的比较门禁（D178）在本方法**末尾**触发 —— 必须等 null 分支先返回，
            //     否则 `x.Payload == null` 会被误判成「按值比较」而否决掉一个完全合法的判空。

            bool leftIsNull = IsNullOrEvaluatesToNull(node.Left);
            bool rightIsNull = IsNullOrEvaluatesToNull(node.Right);

            // ★ 只有**恰好一侧**为 null 才改写：两侧都是 null（`nullVar == otherNullVar`）在 SQL 里
            //   没有可表达的对应形态，保持原样（渲染成 @p0 = @p1），不假装等价。
            if (leftIsNull != rightIsNull)
            {
                Expression operand = leftIsNull ? node.Right : node.Left;
                ColumnInfo counterpart = TryResolveColumn(operand);
                SqlNodeBase rendered = Visit(operand, counterpart);

                if (op == BinaryOperator.Equal)
                {
                    return new UnaryNode(UnaryOperator.IsNull, rendered);
                }

                if (op == BinaryOperator.NotEqual)
                {
                    return new UnaryNode(UnaryOperator.IsNotNull, rendered);
                }

                throw new NotSupportedException(
                    "与 null 做大小比较（< / <= / > / >=）在 SQL 里恒为 UNKNOWN，没有意义。"
                    + "两条出路：① 改用 == null 或 != null；② 若想表达「非空且满足条件」，"
                    + "写成 x.Col != null && x.Col > 值。",
                    "null 比较",
                    _dialectName,
                    null);
            }

            SqlNodeBase foldedBoolean = TryFoldBooleanComparison(op, node);
            if (foldedBoolean != null)
            {
                return foldedBoolean;
            }

            // null 判定已在上方返回（改写成 IS NULL），到这里剩下的都是「真按值比较」。
            BinaryComparisonGuard.Require(_dialect, _dialectName, node.Left, node.Right);

            // ★ D186：Oracle 把 '' 当作 NULL ⇒ 与空串比较恒不匹配（= 与 <> 都是 0 行）。
            //   与上面两条门禁同口径：构建期否决 + 给出路，不发一条「看着对、永远查不到」的 SQL。
            EmptyStringComparisonGuard.Require(
                _dialect,
                _dialectName,
                IsEmptyStringConstant(node.Left),
                IsEmptyStringConstant(node.Right));

            return VisitBinary(op, node);
        }

        /// <summary>
        /// CompareTo 折叠：命中「<c>col.CompareTo(v) OP 0</c>」模式时直接产出 <c>col OP @p</c>。
        /// 未命中（如阈值≠0、CompareTo 相互嵌套）返回 null，交给上层按规则抛。
        /// </summary>
        private SqlNodeBase TryFoldCompareTo(BinaryOperator op, BinaryExpression node)
        {
            bool leftIsCompareTo = IsCompareToCall(node.Left);
            bool rightIsCompareTo = IsCompareToCall(node.Right);

            if (leftIsCompareTo && rightIsCompareTo)
            {
                throw new NotSupportedException(
                    "不支持两个 CompareTo 结果互相比较（符号不可移植）。"
                    + "C# 的 string.CompareTo 只保证「小于零/零/大于零」，实际可返回 -5、3；"
                    + "SQL 侧 CASE 恒返回 -1/0/1，两边符号对不齐。请改用 Sql.Gt / Sql.Lt。",
                    "CompareTo 嵌套",
                    _dialectName,
                    null);
            }

            if (!leftIsCompareTo && !rightIsCompareTo)
            {
                return null;
            }

            MethodCallExpression compareTo = leftIsCompareTo ? (MethodCallExpression)node.Left : (MethodCallExpression)node.Right;
            Expression threshold = leftIsCompareTo ? node.Right : node.Left;
            bool compareOnLeft = leftIsCompareTo;

            // 阈值必须是常量 0。
            ConstantExpression thresholdConstant = StripConvert(threshold) as ConstantExpression;
            if (thresholdConstant == null || !IsZero(thresholdConstant.Value))
            {
                throw new NotSupportedException(
                    "CompareTo 只能与 0 比较（SQL 比较返回布尔，无阈值偏移语义）。"
                    + "C# 的 CompareTo 返回值只保证符号，阈值 ≠ 0 时两边结果会相反。请改用 Sql.Gt / Sql.Lt。",
                    "CompareTo 阈值",
                    _dialectName,
                    null);
            }

            // col.CompareTo(v) OP 0 → col OP v。
            Expression column = compareTo.Object;                 // o.Sn
            Expression value = compareTo.Arguments[0];            // v

            ColumnInfo columnInfo = TryResolveColumn(column);
            SqlNodeBase columnNode = Visit(column, columnInfo);
            SqlNodeBase valueNode = Visit(value, columnInfo);

            // 方向：compare 在左 → op 保持；compare 在右（0 OP col.CompareTo(v)）→ 反向。
            BinaryOperator effectiveOp = compareOnLeft ? op : ReverseComparison(op);

            return new BinaryNode(effectiveOp, columnNode, valueNode);
        }

        private static BinaryOperator ReverseComparison(BinaryOperator op)
        {
            switch (op)
            {
                case BinaryOperator.GreaterThan: return BinaryOperator.LessThan;
                case BinaryOperator.GreaterThanOrEqual: return BinaryOperator.LessThanOrEqual;
                case BinaryOperator.LessThan: return BinaryOperator.GreaterThan;
                case BinaryOperator.LessThanOrEqual: return BinaryOperator.GreaterThanOrEqual;
                default: return op; // == / != 对称，无需反向
            }
        }

        private static bool IsCompareToCall(Expression node)
        {
            MethodCallExpression call = node as MethodCallExpression;
            if (call == null)
            {
                return false;
            }

            return call.Method.Name == "CompareTo" && call.Method.DeclaringType == typeof(string);
        }

        private static bool IsZero(object value)
        {
            if (value == null)
            {
                return false;
            }

            if (value is int) return (int)value == 0;
            if (value is long) return (long)value == 0L;
            if (value is short) return (short)value == 0;
            if (value is byte) return (byte)value == 0;
            return false;
        }

        private static Expression StripConvert(Expression node)
        {
            while (node.NodeType == ExpressionType.Convert || node.NodeType == ExpressionType.ConvertChecked)
            {
                node = ((UnaryExpression)node).Operand;
            }

            return node;
        }

        /// <summary>
        /// 方法调用分派：LIKE（string.Contains/StartsWith/EndsWith）、IN（Enumerable.Contains）、
        /// CompareTo 折叠已在比较层处理、Sql.* 标记方法。
        /// </summary>
        private SqlNodeBase VisitMethodCall(MethodCallExpression node, ColumnInfo typeHint)
        {
            // ── Sql.Default<T>()：语句级关键字，只允许作 INSERT 值行顶层（D197）──
            // 走到这里说明它被嵌进了别的表达式（COALESCE(DEFAULT, …) / 算术 / 谓词），
            // 渲染出来必然是非法 SQL ⇒ 构建期否决，不交给数据库。
            if (SameGenericMethod(node.Method, SqlDefaultMethod))
            {
                throw new NotSupportedException(
                    "Sql.Default<T>() 只能作为 Insert().ValuesRaw(...) 值行的顶层值"
                    + "（如 new { CreatedAt = Sql.Default<DateTime>() }）。"
                    + "它是语句级关键字（CASE 之外的表达式里没有 DEFAULT 这个位置），"
                    + "嵌在 COALESCE / 算术 / 谓词里会渲染出非法 SQL。"
                    + "若要「让数据库生成这一列」，直接把该属性从 ValuesRaw 的对象里省掉即可。",
                    "DEFAULT",
                    _dialectName,
                    null);
            }

            // ── string.Contains / StartsWith / EndsWith → LIKE ──
            if (node.Method.DeclaringType == typeof(string))
            {
                switch (node.Method.Name)
                {
                    case "Contains":
                        return BuildLike(node, "%", "%");
                    case "StartsWith":
                        return BuildLike(node, "", "%");
                    case "EndsWith":
                        return BuildLike(node, "%", "");
                }
            }

            // ── Enumerable.Contains(source, item) → IN ──
            // 静态扩展方法：DeclaringType 是 System.Linq.Enumerable，
            // 表达式树里 Object=null，Arguments=[source, item]。
            if (node.Method.Name == "Contains"
                && node.Method.DeclaringType == typeof(System.Linq.Enumerable)
                && node.Arguments.Count == 2)
            {
                return BuildIn(node.Arguments[0], node.Arguments[1], false);
            }

            // ── 集合实例的 Contains（List<T> / HashSet<T> / ICollection<T>…）→ IN ──
            // `arr.Contains(x)` / `seq.Contains(x)`（seq 声明成 IEnumerable<T>）走的是上面的
            // **静态扩展方法**；而 `List<T>.Contains` 是**实例方法**（DeclaringType = List<T>，
            // Object = 集合本身），走不到上面那条分支 —— 而 List<T> 恰恰是最常用的集合类型，
            // `list.Contains(x.Id)` 也最自然。两条分支共用 BuildIn，产物完全同形（参数化 IN）。
            if (node.Method.Name == "Contains"
                && node.Object != null
                && node.Arguments.Count == 1
                && IsCollectionInstanceContains(node.Method))
            {
                return BuildIn(node.Object, node.Arguments[0], false);
            }

            // ── col.In(collection) → IN（静态扩展方法：Object=null，Arguments=[value, collection]）──
            if (SameGenericMethod(node.Method, ExtInMethod))
            {
                return BuildIn(node.Arguments[1], node.Arguments[0], false);
            }

            // ── col.Between(low, high) → BETWEEN（Arguments=[value, low, high]）──
            if (SameGenericMethod(node.Method, ExtBetweenMethod))
            {
                ColumnInfo columnInfo = TryResolveColumn(node.Arguments[0]);
                SqlNodeBase operand = Visit(node.Arguments[0], columnInfo);
                SqlNodeBase low = Visit(node.Arguments[1], columnInfo);
                SqlNodeBase high = Visit(node.Arguments[2], columnInfo);
                return new BetweenNode(operand, low, high, false);
            }

            // ── Sql.Func.* ──
            // ★ 用 typeof 比较而不是 DeclaringType.Name == "Func"：后者是「靠类型名字符串判定」，
            //   任何叫 Func 的类型都会命中。typeof 是编译期绑定，重命名/重构时编译器会报错。
            if (node.Method.DeclaringType == typeof(Sql.Func))
            {
                // Sql.Func.Between 是谓词（返回 BetweenNode），不是标量函数。
                if (SameGenericMethod(node.Method, FuncBetweenDef))
                {
                    SqlNodeBase operand = Visit(node.Arguments[0], null);
                    SqlNodeBase low = Visit(node.Arguments[1], null);
                    SqlNodeBase high = Visit(node.Arguments[2], null);
                    return new BetweenNode(operand, low, high, false);
                }

                // Sql.Func.Like（V39 §4）：**裸 LIKE** —— 模式原样参数化，不转义、无 ESCAPE。
                // 与 Contains/StartsWith/EndsWith（走 LikeNode：转义 + ESCAPE）刻意区分：
                // 本方法把通配符控制权交还程序员，用来写 %A_C% / SN%1__ 这类模式。
                if (node.Method == FuncLikeMethod)
                {
                    return new BinaryNode(
                        BinaryOperator.Like,
                        Visit(node.Arguments[0], null),
                        Visit(node.Arguments[1], null));
                }

                return BuildFunction(node);
            }

            // ── CASE 双形态（V39 §2）──
            // 简单式 Sql.Case(操作数)… 与搜索式 Sql.CaseWhen(条件, 结果)… 都以本链的**最内层**为根，
            // 外层是 When/Else/End。形态由根决定（见 BuildCase），这里只做「是否属于 CASE 链」的识别。
            if (IsCaseChainCall(node))
            {
                return BuildCase(node, typeHint);
            }

            // ── Sql.Count / Sum / Avg / Min / Max（表达式内聚合，V19 §3.1）──
            // 识别成 AggregateNode；参数递归 Visit（可套 CASE / 标量函数，见 §6 嵌套）。
            if (node.Method == AggCountStar)
            {
                return BuildAggregate(AggregateKind.Count, null, false, node);
            }
            if (SameGenericMethod(node.Method, AggCount))
            {
                return BuildAggregate(AggregateKind.Count, node.Arguments[0], false, node);
            }
            if (SameGenericMethod(node.Method, AggCountDistinct))
            {
                return BuildAggregate(AggregateKind.Count, node.Arguments[0], true, node);
            }
            if (SameGenericMethod(node.Method, AggSum))
            {
                return BuildAggregate(AggregateKind.Sum, node.Arguments[0], false, node);
            }
            if (SameGenericMethod(node.Method, AggSumDistinct))
            {
                return BuildAggregate(AggregateKind.Sum, node.Arguments[0], true, node);
            }
            if (SameGenericMethod(node.Method, AggAvg))
            {
                return BuildAggregate(AggregateKind.Average, node.Arguments[0], false, node);
            }
            if (SameGenericMethod(node.Method, AggAvgDistinct))
            {
                return BuildAggregate(AggregateKind.Average, node.Arguments[0], true, node);
            }
            if (SameGenericMethod(node.Method, AggMin))
            {
                return BuildAggregate(AggregateKind.Min, node.Arguments[0], false, node);
            }
            if (SameGenericMethod(node.Method, AggMax))
            {
                return BuildAggregate(AggregateKind.Max, node.Arguments[0], false, node);
            }

            // ── 条件聚合（D204）：agg(x) FILTER (WHERE c) 的等价 API ──
            // 统一在渲染期改写成 AGG(CASE WHEN c THEN x END)（五方言实测等价）。
            if (node.Method == AggCountIf)
            {
                return BuildAggregate(AggregateKind.Count, null, false, node, node.Arguments[0]);
            }
            if (SameGenericMethod(node.Method, AggSumIf))
            {
                return BuildAggregate(AggregateKind.Sum, node.Arguments[0], false, node, node.Arguments[1]);
            }
            if (SameGenericMethod(node.Method, AggAvgIf))
            {
                return BuildAggregate(AggregateKind.Average, node.Arguments[0], false, node, node.Arguments[1]);
            }
            if (SameGenericMethod(node.Method, AggMinIf))
            {
                return BuildAggregate(AggregateKind.Min, node.Arguments[0], false, node, node.Arguments[1]);
            }
            if (SameGenericMethod(node.Method, AggMaxIf))
            {
                return BuildAggregate(AggregateKind.Max, node.Arguments[0], false, node, node.Arguments[1]);
            }

            // ── Sql.StringAgg（字符串聚合，V63）──
            // 与上面那批同属「聚合类」，共用位置校验（WHERE 里抛 / 聚合套聚合抛）与参数递归 Visit。
            if (SameGenericMethod(node.Method, AggStringAgg))
            {
                return BuildStringAgg(node, false);
            }
            if (SameGenericMethod(node.Method, AggStringAggOrdered))
            {
                return BuildStringAgg(node, true);
            }

            // ── Sql.Func.Cast 的终端 .As<T>()（主计划 §4.14.2）──
            // 目标类型 T 从泛型实参还原，作为 MetaArguments 交给 provider 映射为 SQL 类型关键词。
            if (node.Method.Name == "As" && node.Method.DeclaringType == typeof(SqlCastExpr))
            {
                return BuildCast(node, typeHint);
            }

            // Sql.Window.Xxx(...)：按方法名识别函数族，构造 WindowNode。
            if (node.Method.DeclaringType == typeof(Sql.Window))
            {
                if (_context == ExprContext.Where || _context == ExprContext.Having)
                {
                    throw new NotSupportedException(
                        "窗口函数只能出现在 SELECT / ORDER BY 子句，不能出现在 "
                        + (_context == ExprContext.Where ? "WHERE" : "HAVING")
                        + "（SQL Server 原话：Windowed functions can only appear in the SELECT or ORDER BY clauses）。"
                        + "若需按窗口值过滤，请把窗口函数放进 SELECT 投影，"
                        + "再用子查询作数据源（db.From<T>(\"别名\").WithSubQuery(\"别名\", () => 子查询)）在外层过滤。",
                        "窗口函数",
                        _dialectName,
                        null);
                }

                return BuildWindow(node);
            }

            // ── Sql.Gt / Gte / Lt / Lte ──
            if (SameGenericMethod(node.Method, SqlGt)) return new BinaryNode(BinaryOperator.GreaterThan, Visit(node.Arguments[0], null), Visit(node.Arguments[1], null));
            if (SameGenericMethod(node.Method, SqlGte)) return new BinaryNode(BinaryOperator.GreaterThanOrEqual, Visit(node.Arguments[0], null), Visit(node.Arguments[1], null));
            if (SameGenericMethod(node.Method, SqlLt)) return new BinaryNode(BinaryOperator.LessThan, Visit(node.Arguments[0], null), Visit(node.Arguments[1], null));
            if (SameGenericMethod(node.Method, SqlLte)) return new BinaryNode(BinaryOperator.LessThanOrEqual, Visit(node.Arguments[0], null), Visit(node.Arguments[1], null));

            // ── 子查询终态（EXISTS / scalar / IN subquery，主计划 §4.3）──
            // db.From<U>().Where(...).Any() / .Count() 出现在外层 lambda 里时，
            // 是一个 MethodCall 链：根 = Call(Constant(db), From<U>)，中间 = Where/Select，
            // 终态 = Any/Count。这里识别终态并重建子查询 AST。
            if (IsSubqueryTerminal(node))
            {
                return BuildSubquery(node);
            }

            // ── col.In(IProjection<T>) → IN (SELECT …)（子查询 IN，§4.3.2）──
            if (node.Method.Name == "In"
                && node.Method.DeclaringType == typeof(SqlExpressionExtensions)
                && node.Arguments.Count == 2
                && IsProjectionSubquery(node.Arguments[1]))
            {
                return BuildInSubquery(node.Arguments[0], node.Arguments[1]);
            }

            // ── col.Eq(IProjection<T>) → col = (SELECT …)（标量子查询等值比较）──
            if (node.Method.Name == "Eq"
                && node.Method.DeclaringType == typeof(SqlExpressionExtensions)
                && node.Arguments.Count == 2
                && IsProjectionSubquery(node.Arguments[1]))
            {
                return BuildEqSubquery(node.Arguments[0], node.Arguments[1]);
            }

            // ── subquery.Value() → (SELECT …)（标量子查询降级为普通值）──
            // 让投影子查询成为「一等值」，可放二元运算的任意一侧（==/!=/>/</>=/<=）。
            // 该调用本身只产出 ScalarSubqueryNode，由外层的 VisitBinary 与另一侧组合成 BinaryNode。
            if (node.Method.Name == "Value"
                && node.Method.DeclaringType == typeof(SqlExpressionExtensions)
                && node.Arguments.Count == 1
                && IsProjectionSubquery(node.Arguments[0]))
            {
                return BuildScalarSubquery(node.Arguments[0]);
            }

            // ── Sql.Raw 片段级逃生舱（P82：单泛型入口，方法挂在 Sql 本体上）──
            // 必须排在下面的兜底**之前**：兜底文案的出路② 正是「走 Sql.Raw<T>」，
            // 若把它放在兜底之后，用户照着文案写的 Sql.Raw<T> 会被同一条兜底拦下 —— 自指死循环。
            //
            // 判定必须**同时**用 DeclaringType 与 Name：Sql 上还挂着 Case / CaseWhen / Count / Sum /
            // Gt / Lt / Param 一大批成员，只判声明类型会把它们全部误判成 Raw。
            if (node.Method.DeclaringType == typeof(Sql)
                && node.Method.Name == "Raw"
                && SameGenericMethod(node.Method, SqlRawDef))
            {
                return BuildRaw(node, "Sql.Raw<T>");
            }

            throw new NotSupportedException(
                "不支持的方法调用 " + node.Method.Name + "()。"
                + "两条出路：① 改用受支持的能力 —— 字符串匹配 LIKE（Contains / StartsWith / EndsWith）、"
                + "集合 IN（ids.Contains(x.Col) 或 x.Col.In(ids)，数组 / List / HashSet / 任意 ICollection 均可）、"
                + "BETWEEN（x.Col.Between(a, b)）、标量函数 Sql.Func、条件 Sql.Case / Sql.CaseWhen、"
                + "比较 Sql.Gt / Lt；"
                + "② 若确需该形态，走 Sql.Raw<T> 逃生舱手写这一段 SQL"
                + "（T = 该片段的值类型：谓词位写 bool，值位写它实际返回的标量类型），"
                + "片段里的占位符写成 @名字，并给每个名字配一个 Sql.Param(\"名字\", 值)。"
                + "注意片段是方言专有文本：引用外层列要自带该方言的引号。",
                "方法调用",
                _dialectName,
                null);
        }

        /// <summary>
        /// <c>Sql.Raw&lt;T&gt;</c> → <see cref="RawNode"/>（P82 片段级逃生舱，单泛型入口）。
        /// <para>
        /// <b>六条构建期否决，次序不可换</b>：
        /// ⓪ 泛型实参 <c>T</c> 必须在受支持的值类型白名单内（<c>Raw 值类型</c>）—— 纯类型判断，最便宜，放最前；
        /// ① 片段文本必须是编译期常量字符串（<c>Raw 片段形态</c>）；
        /// ② 实参必须是 <c>Sql.Param(...)</c> 造出来的载体，<b>不能引用列</b>（<c>Raw 参数值</c>）——
        /// 裸值 / 混装写法已在<b>编译期</b>被 <c>params ParamNode[]</c> 挡掉，这里兜的是「引用列」与「运行期为 null」；
        /// ③ 载体名本身要合法：非空、不撞渲染期常规参数空间、同一次调用内不重名（<c>Raw 参数名</c>）；
        /// ④ 片段里的 <c>@名字</c> 与载体名必须<b>双向</b>对得上（<c>Raw 占位符</c>）；
        /// ⑤ 引号 / 注释<b>区内</b>不得出现与载体同名的 <c>@名字</c>（<c>Raw 片段字面量</c>）。
        /// </para>
        /// <para>
        /// ② 必须在<b>求值之前</b>判：把含 lambda 参数的子树直接交给 <see cref="Evaluate"/>，
        /// <c>Expression.Lambda</c> 会抛 "variable 'x' … referenced from scope … but it is not defined"，
        /// 用户的用法错误会被报成库内部错误。
        /// </para>
        /// </summary>
        /// <param name="node"><c>Sql.Raw&lt;T&gt;</c> 的调用节点。</param>
        /// <param name="operation">报错文案里用的通道名（恒为 <c>Sql.Raw&lt;T&gt;</c>）。</param>
        private SqlNodeBase BuildRaw(MethodCallExpression node, string operation)
        {
            // ── ⓪ 值类型白名单：纯类型判断，最便宜，放最前 ──
            // 白名单 = TypeRegistry（V15 §2.4 的 CLR 标量白名单）+ DateTimeOffset / TimeSpan。
            // char / 容器（IEnumerable<T> 等）/ 自定义类 / uint / ulong / byte 一律构建期否决 ——
            // 它们不是本库认可的值位标量，放进来只会渲染出「看着对、实际取不到值」的 SQL
            //（P82 实测：这些类型的渲染产出与合法格**逐字相同**）。
            Type rawValueType = node.Method.IsGenericMethod
                ? node.Method.GetGenericArguments()[0]
                : null;
            if (rawValueType == null || !IsRawValueType(rawValueType))
            {
                throw new NotSupportedException(
                    operation + " 的泛型实参 "
                    + (rawValueType == null ? "<无法读取>" : "\"" + rawValueType.Name + "\"")
                    + " 不是受支持的值类型。"
                    + "出路：① 若片段返回的是标量，把 T 写成它的真实类型（受支持：string / int / long / short /"
                    + " decimal / double / float / bool / DateTime / DateTimeOffset / TimeSpan / Guid / byte[] / 枚举）；"
                    + "② 若这段片段返回的不是标量（数组 / 容器 / 自定义类型），那它不该走值位，"
                    + "请整条语句走 db.Ado.SqlQuery。",
                    FeatureRawValueType,
                    _dialectName,
                    null);
            }

            // ── ① 片段文本：必须编译期常量 ──
            ConstantExpression sqlConstant = StripConvert(node.Arguments[0]) as ConstantExpression;
            string sql = sqlConstant == null ? null : sqlConstant.Value as string;
            if (sql == null)
            {
                throw new NotSupportedException(
                    operation + " 的片段文本必须是编译期常量字符串（不能是变量、字符串拼接或内插）。"
                    + "两条出路：① 把片段写成字面量；"
                    + "② 若这段 SQL 本来就要按运行期拼，那它不该走 Raw，请整条语句走 db.Ado.SqlQuery。",
                    FeatureRawShape,
                    _dialectName,
                    null);
            }

            // ── ② 实参：params 形态 + 不得引用列（引用列就先拒，不等求值炸）──
            List<Expression> arguments = RawArguments(node, operation);
            for (int i = 0; i < arguments.Count; i++)
            {
                if (ContainsParameterReference(arguments[i]))
                {
                    throw new NotSupportedException(
                        operation + " 的第 " + Ordinal(i) + " 个实参引用了表的列——片段里的值只能是常量或闭包变量。"
                        + "两条出路：① 把它换成常量/闭包变量，写成 Sql.Param(\"名字\", 值)；"
                        + "② 要引用列就直接把它写进片段文本本身（如 \"LEN(x.Name) > @n\"）。",
                        FeatureRawArgument,
                        _dialectName,
                        null);
                }
            }

            // ── ②' 求值成载体：params ParamNode[] 已保证编译期类型，这里兜 null 元素与空数组实参 ──
            IList<ParamNode> parameters = new List<ParamNode>();
            for (int i = 0; i < arguments.Count; i++)
            {
                object evaluated = Evaluate(arguments[i]);
                ParamNode carrier = evaluated as ParamNode;
                if (carrier == null)
                {
                    throw new NotSupportedException(
                        operation + " 的第 " + Ordinal(i) + " 个实参不是参数载体（求值得到 "
                        + (evaluated == null ? "null" : evaluated.GetType().Name) + "）。"
                        + "两条出路：① 用 Sql.Param(\"名字\", 值) 逐个写实参；"
                        + "② 若那是一个 null 字面量，请把它删掉。",
                        FeatureRawArgument,
                        _dialectName,
                        null);
                }

                parameters.Add(_parameters.AddRaw(carrier));
            }

            // ── ③④⑤ 载体名 · 占位符双向核对 · 字面量区保护 ──
            ValidateRawParameterNames(parameters, operation);
            ValidateRawPlaceholders(sql, parameters, operation);

            return new RawNode(sql, parameters, rawValueType);
        }

        /// <summary>
        /// <c>Sql.Raw&lt;T&gt;</c> 的值类型白名单（P82）：<c>TypeRegistry</c> 的 CLR 标量白名单
        /// 另加 <c>DateTimeOffset</c> / <c>TimeSpan</c>。
        /// <para>
        /// 与 <c>TypeRegistry</c> 同口径（含 <c>enum</c>、剥 <c>Nullable</c>），另加两个 SQL 标准标量 ——
        /// 它们出现在<b>值位</b>，不参与参数绑定，因此不受「能否映射出 <c>DbType</c>」的限制。
        /// </para>
        /// <para>
        /// <b>刻意排除 <c>char</c></b>：<c>Number&lt;char&gt;</c> 曾因 <c>char : INumber&lt;char&gt;</c>
        /// 混进数字通道（P80 判词 a / P82 实测 H9）。
        /// </para>
        /// </summary>
        /// <param name="valueType">泛型实参 <c>T</c>。</param>
        private static bool IsRawValueType(Type valueType)
        {
            if (valueType == typeof(DateTimeOffset) || valueType == typeof(TimeSpan))
            {
                return true;
            }

            return Metadata.TypeRegistry.IsSupported(valueType);
        }

        /// <summary>
        /// 取 <c>Sql.Raw&lt;T&gt;</c> 的参数载体表达式（<c>params ParamNode[]</c> 展开后的每一项）。无实参返回空列表。
        /// </summary>
        /// <param name="node"><c>Sql.Raw&lt;T&gt;</c> 的调用节点。</param>
        /// <param name="operation">报错文案里用的通道名。</param>
        private List<Expression> RawArguments(MethodCallExpression node, string operation)
        {
            List<Expression> result = new List<Expression>();
            if (node.Arguments.Count <= 1)
            {
                return result;
            }

            NewArrayExpression array = StripConvert(node.Arguments[1]) as NewArrayExpression;
            if (array == null || array.NodeType != ExpressionType.NewArrayInit)
            {
                // params 展开在表达式树里恒为 NewArrayInit；形态变了就构建期否决，不猜。
                //
                // 最常见的成因是「把 null 当成整个载体数组」：`Cond("片段", null)` 里 null 可转 ParamNode[]，
                // 于是 Arguments[1] 退化成 Constant(null) 而不是数组字面量 —— 报出来必须点名这个成因，
                // 否则用户看到的是「期望 params 数组字面量」这种对不上号的消息（P79 实测的误导文案）。
                throw new NotSupportedException(
                    operation + " 的实参形态不受支持（期望 params 数组字面量）。"
                    + "最常见的成因：把 null 当成了整个载体数组（" + operation + "(\"片段\", null)）——"
                    + "请删掉这个 null（零实参 = 纯文本片段），或用 Sql.Param(\"名字\", 值) 逐个写。"
                    + "另一条出路：若这些值来自运行期集合，请先把它拆成一个个标量再传。",
                    FeatureRawArgument,
                    _dialectName,
                    null);
            }

            for (int i = 0; i < array.Expressions.Count; i++)
            {
                result.Add(array.Expressions[i]);
            }

            return result;
        }

        /// <summary>
        /// ③ 载体名的合法性（P80）：非空 · 不撞渲染期常规参数空间 · 同一次调用内不重名。
        /// </summary>
        private void ValidateRawParameterNames(IList<ParamNode> parameters, string operation)
        {
            for (int i = 0; i < parameters.Count; i++)
            {
                string name = parameters[i].Name;

                if (string.IsNullOrEmpty(name))
                {
                    throw new NotSupportedException(
                        operation + " 的第 " + Ordinal(i) + " 个载体没有名字。"
                        + "出路：写成 Sql.Param(\"名字\", 值)，片段里用 @名字 引用它。",
                        FeatureRawParameterName,
                        _dialectName,
                        null);
                }

                if (IsReservedParameterName(name))
                {
                    throw new NotSupportedException(
                        operation + " 的载体名 \"" + name + "\" 落在渲染期自动编号的常规参数空间里"
                        + "（p0 / p1 / p2 … 由渲染器按出现顺序分配），两者同名不同值。"
                        + "出路：换一个名字（如 qty / status / n1）。",
                        FeatureRawParameterName,
                        _dialectName,
                        null);
                }

                for (int j = 0; j < i; j++)
                {
                    if (string.Equals(parameters[j].Name, name, StringComparison.Ordinal))
                    {
                        throw new NotSupportedException(
                            operation + " 里登记了两条同名载体 \"" + name + "\"（第 " + Ordinal(j)
                            + " 条与第 " + Ordinal(i) + " 条），值会互相覆盖。"
                            + "出路：只留一条。若片段里要把同一个值用在多处，"
                            + "登记一条载体、让片段引用 @" + name + " 多次即可。",
                            FeatureRawParameterName,
                            _dialectName,
                            null);
                    }
                }
            }
        }

        /// <summary>
        /// 载体名是否落在渲染期常规参数的编号空间里（<c>^p[0-9]+$</c>）。
        /// <para>
        /// 那个空间由各家 <c>RenderParameter</c> 在渲染期按出现顺序分配（<c>@p0</c>/<c>@p1</c>…）。
        /// 载体若取 <c>p0</c>，渲染出来的 <c>@p0</c> 会与常规参数<b>同名不同值</b> —— 静默串值，故构建期否决。
        /// </para>
        /// </summary>
        private static bool IsReservedParameterName(string name)
        {
            if (name.Length < 2 || name[0] != 'p')
            {
                return false;
            }

            for (int i = 1; i < name.Length; i++)
            {
                if (name[i] < '0' || name[i] > '9')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// ④ 片段里的 <c>@名字</c> 与载体名<b>双向</b>核对；⑤ 引号/注释区内不得出现与载体同名的命中。
        /// <para>
        /// 双向的含义：片段里写了 <c>@名字</c> 却没有该载体 ⇒ 会原样渲染成裸文本（执行期才炸）；
        /// 有载体却没有对应的 <c>@名字</c> ⇒ 这个值永远不会被用到。两个方向都是静默错误，都在构建期挡。
        /// </para>
        /// <para>
        /// ⑤ 单列一条：渲染期的替换是朴素 <c>string.Replace</c>，看不见上下文，
        /// 会把字面量里的 <c>@名字</c> 一并改写成参数前缀（Oracle 下 <c>'…@x…'</c> 静默变 <c>'…:x…'</c>）。
        /// </para>
        /// </summary>
        private void ValidateRawPlaceholders(string sql, IList<ParamNode> parameters, string operation)
        {
            List<RawPlaceholderHit> hits = RawPlaceholderScanner.Scan(sql);

            List<string> inCode = new List<string>();
            for (int i = 0; i < hits.Count; i++)
            {
                if (!hits[i].InsideLiteral)
                {
                    AddDistinct(inCode, hits[i].Name);
                }
            }

            // ── ⑤ 字面量区保护（先判：它比「漏给载体」更凶，改的是用户的字符串内容）──
            for (int i = 0; i < hits.Count; i++)
            {
                if (!hits[i].InsideLiteral)
                {
                    continue;
                }

                for (int j = 0; j < parameters.Count; j++)
                {
                    if (string.Equals(hits[i].Name, parameters[j].Name, StringComparison.Ordinal))
                    {
                        throw new NotSupportedException(
                            operation + " 的片段里，字符串/注释内出现了与载体同名的 @"
                            + hits[i].Name + " —— 渲染期的占位符替换看不见上下文，会把它一起改写成参数前缀"
                            + "（如 Oracle 下 '…@" + hits[i].Name + "…' 会静默变成 '…:" + hits[i].Name + "…'）。"
                            + "出路：给载体改名，或把片段里那处文本改掉（两边不一致即可）。",
                            FeatureRawLiteral,
                            _dialectName,
                            null);
                    }
                }
            }

            // ── ④a 片段 → 载体：写了占位符却没登记载体 ──
            for (int i = 0; i < inCode.Count; i++)
            {
                bool found = false;
                for (int j = 0; j < parameters.Count; j++)
                {
                    if (string.Equals(inCode[i], parameters[j].Name, StringComparison.Ordinal))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    throw new NotSupportedException(
                        operation + " 的片段里用到了 @" + inCode[i] + "，但没有登记这个名字的载体。"
                        + "两条出路：① 补一个 Sql.Param(\"" + inCode[i] + "\", 值)；"
                        + "② 若那处 @ 本来就不是参数占位（如方言专有的用户变量写法），"
                        + "请把它从片段里去掉，或改写成不触发参数化的写法。",
                        FeatureRawPlaceholder,
                        _dialectName,
                        null);
                }
            }

            // ── ④b 载体 → 片段：登记了载体却没在片段里出现（这个值不会被用到）──
            for (int j = 0; j < parameters.Count; j++)
            {
                bool found = false;
                for (int i = 0; i < inCode.Count; i++)
                {
                    if (string.Equals(inCode[i], parameters[j].Name, StringComparison.Ordinal))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    throw new NotSupportedException(
                        operation + " 登记了载体 \"" + parameters[j].Name + "\"，但片段里没有对应的 @"
                        + parameters[j].Name + " 占位符——这个值不会被用到。"
                        + "两条出路：① 在片段里补上 @" + parameters[j].Name + "；② 去掉这个载体。",
                        FeatureRawPlaceholder,
                        _dialectName,
                        null);
                }
            }
        }

        /// <summary>按序去重追加（保留首次出现顺序，报错点名更稳定）。</summary>
        private static void AddDistinct(List<string> target, string name)
        {
            for (int i = 0; i < target.Count; i++)
            {
                if (string.Equals(target[i], name, StringComparison.Ordinal))
                {
                    return;
                }
            }

            target.Add(name);
        }

        /// <summary>把 0 起的下标翻成 1 起的中文序数（<c>"1"</c> / <c>"2"</c>…），供报错点名。</summary>
        private static string Ordinal(int index)
        {
            return Convert.ToString(index + 1, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 子树里是否引用了 lambda 参数（= 表的列）。
        /// <para>
        /// 用 <see cref="ExpressionVisitor"/> 而不是手写递归下降：手写<b>必然漏节点类型</b>，
        /// 而这里「漏」= 判据失效（消息退化成库内部异常），且是静默的。
        /// 完整性优先于与本文件其余手写分派的风格一致。
        /// </para>
        /// </summary>
        private static bool ContainsParameterReference(Expression expression)
        {
            ParameterReferenceFinder finder = new ParameterReferenceFinder();
            finder.Visit(expression);
            return finder.Found;
        }

        /// <summary>
        /// 子树里是否含 <c>Sql.Raw</c> 调用（D217）。用于「实参可能被重复求值」的位置。
        /// </summary>
        /// <param name="expression">待扫描的表达式。</param>
        /// <returns>含 Raw 返回 true。</returns>
        private static bool ContainsRawFragment(Expression expression)
        {
            if (expression == null)
            {
                return false;
            }

            RawFragmentFinder finder = new RawFragmentFinder();
            finder.Visit(expression);
            return finder.Found;
        }

        /// <summary>扫出子树里的 <c>Sql.Raw</c> 调用（<c>params</c> 数组也会被遍历到）。</summary>
        private sealed class RawFragmentFinder : ExpressionVisitor
        {
            internal bool Found;

            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                if (node.Method.IsGenericMethod
                    && SameGenericMethod(node.Method, SqlRawDef))
                {
                    Found = true;
                    return node;
                }

                return base.VisitMethodCall(node);
            }
        }

        /// <summary>扫出子树里的 <see cref="ParameterExpression"/>（lambda 参数）。</summary>
        private sealed class ParameterReferenceFinder : ExpressionVisitor
        {
            internal bool Found;

            protected override Expression VisitParameter(ParameterExpression node)
            {
                Found = true;
                return node;
            }
        }

        /// <summary>
        /// 聚合类函数的<b>位置</b>硬校验（V19 §5 / V63，五库一致）：
        /// ① WHERE 里出现聚合 → 抛（五库全拒，SQL Server 报 "aggregate may not appear in WHERE"）；
        /// ② 聚合套聚合（<c>SUM(COUNT(x))</c>）→ 抛（数据库必拒）。
        /// <para>
        /// <b>为什么抽成一处</b>：<c>Sql.Count/Sum/Avg/Min/Max</c> 与 <c>Sql.StringAgg</c>
        /// 都要过这两道门，复制两份必然各自漂移。唯一差异是「报错里点名的 API 列表」，
        /// 故由 <paramref name="apiList"/> 参数化，逻辑与文案骨架共用一份。
        /// </para>
        /// <para>
        /// 注意：<c>Sql.Window.Sum(Sql.Count())</c> 是「窗口包聚合」（WindowNode 包 AggregateNode），
        /// 在 SQL 里合法且是分组查询拿总行数的唯一正解，**不**在此拦截——本校验只拦聚合内嵌聚合。
        /// </para>
        /// </summary>
        /// <param name="apiList">报错文案里点名的 API 列表（如 <c>Sql.Count/Sum/Avg/Min/Max</c>）。</param>
        private void EnsureAggregateAllowed(string apiList)
        {
            if (_context == ExprContext.Where)
            {
                throw new NotSupportedException(
                    "聚合函数（" + apiList + "）不能出现在 WHERE 子句。"
                    + "SQL 标准不允许在 WHERE 里过滤聚合结果（SQL Server 报 \"An aggregate may not appear in the WHERE clause\"）。"
                    + "两条出路：① 若想过滤聚合结果，改用 Having；② 若只是过滤原始行，把条件里的列换成普通列。",
                    "聚合函数",
                    _dialectName,
                    null);
            }

            if (_aggregateDepth > 0)
            {
                throw new NotSupportedException(
                    "不允许聚合套聚合（如 SUM(COUNT(x))）。"
                    + "聚合函数只能作用于列、标量函数或 CASE 表达式，不能套在另一个聚合上。",
                    "聚合函数",
                    _dialectName,
                    null);
            }
        }

        /// <summary>
        /// 构造聚合节点（V19 §5）。位置校验见 <see cref="EnsureAggregateAllowed"/>。
        /// </summary>
        private AggregateNode BuildAggregate(AggregateKind kind, Expression argument, bool isDistinct, MethodCallExpression node)
        {
            return BuildAggregate(kind, argument, isDistinct, node, null);
        }

        /// <summary>
        /// 构造聚合节点；<paramref name="filter"/> 非 null 时是<b>条件聚合</b>（D204）。
        /// <para>
        /// 过滤条件必须在<b>谓词位</b>翻译（<c>x.Status == "A"</c> 要出 <c>= @p</c>，
        /// 不能出裸布尔列），并且与参数位一样计入聚合深度 ——
        /// <c>Sql.SumIf(x.Qty, x.Qty > Sql.Avg(x.Qty))</c> 这种「聚合套聚合」由
        /// <see cref="EnsureAggregateAllowed"/> 在构建期否决（SQL 本来也不允许无子查询的嵌套聚合）。
        /// </para>
        /// </summary>
        /// <param name="kind">聚合函数。</param>
        /// <param name="argument">聚合对象；null = <c>COUNT(*)</c>。</param>
        /// <param name="isDistinct">是否 DISTINCT。</param>
        /// <param name="node">原始调用节点（用于诊断）。</param>
        /// <param name="filter">过滤条件；null = 普通聚合。</param>
        /// <returns>聚合节点。</returns>
        private AggregateNode BuildAggregate(
            AggregateKind kind, Expression argument, bool isDistinct, MethodCallExpression node, Expression filter)
        {
            EnsureAggregateAllowed("Sql.Count/Sum/Avg/Min/Max");

            // ★ 聚合在库侧算，结果**不会**再经过转换器（P37）：`Sum(元列存分)` 返回的是"分"，
            //   而属性类型是 decimal「元」—— 静默差 100 倍。Avg / Min / Max 同理。
            EnsureNoConverterColumnInAggregate(TryResolveColumn(argument), kind.ToString());

            SqlNodeBase arg;
            if (argument == null)
            {
                arg = null;
            }
            else
            {
                _aggregateDepth++;
                try
                {
                    arg = Visit(argument, null);
                }
                finally
                {
                    _aggregateDepth--;
                }
            }

            // ★ D208：**整数列的 AVG 不能截断**。
            //
            //   SQL Server 的 AVG(int) 返回 int（真库实测：AVG(1,2) = 1），其余四家返回小数。
            //   QueryBuilder 的终态 Average(...) 早就用能力位补了 `* 1.0`，但**表达式树形态**
            //   （`Sql.Avg(x.IntCol)` / `Sql.AvgIf(...)`）走的是这条构造路径，一直漏了同一步：
            //   金样只钉文本（`AVG("Seq")` 在五家都「看着对」），值级的差异只能靠真库用例发现。
            //
            //   为什么乘 1.0 而不是 CAST：与终态路径同一手法（复用同一个能力位、不引入参数、
            //   只在声明的方言上生效），且不会改变 decimal 列的结果类型。
            //   对 AvgIf 也成立 —— 参数被包进 CASE 的 THEN 分支，`THEN x * 1.0` 同样是小数。
            if (kind == AggregateKind.Average
                && arg != null
                && argument != null
                && _dialect.Capabilities.AverageOverIntegralTruncates
                && IsIntegralType(argument.Type))
            {
                arg = new BinaryNode(BinaryOperator.Multiply, arg, new LiteralNode(1.0m));
            }

            // ★ P37：与 AVG 同一手法 —— 某些方言 SUM(整型列) 返回整型并可能溢出
            //   （SQL Server：两行各 15 亿就 Arithmetic overflow），而 Sum 的签名是 decimal。
            if (kind == AggregateKind.Sum
                && arg != null
                && _dialect.Capabilities.SumOfIntegralOverflows
                && IsIntegralType(argument.Type))
            {
                arg = new BinaryNode(BinaryOperator.Multiply, arg, new LiteralNode(1.0m));
            }

            SqlNodeBase filterNode = null;
            if (filter != null)
            {
                _aggregateDepth++;
                try
                {
                    filterNode = TranslatePredicate(filter);
                }
                finally
                {
                    _aggregateDepth--;
                }
            }

            return new AggregateNode(kind, arg, isDistinct, filterNode);
        }

        /// <summary>
        /// 构造字符串聚合节点（V63）：<c>Sql.StringAgg(值, 分隔符[, 排序键])</c>。
        /// <para>
        /// 两道位置校验复用 <see cref="EnsureAggregateAllowed"/>；另有<b>分隔符守卫</b>：
        /// 分隔符必须是编译期字符串常量、且不能为 null —— 前者因 MySQL 的 <c>SEPARATOR</c>
        /// 只吃字面量（本库统一内联为字面量），后者因 Oracle 的 <c>LISTAGG</c> 省略分隔符时默认 <c>NULL</c>
        /// （与 MySQL 默认逗号静默不同），故都必须在构建期钉死。
        /// </para>
        /// <para>
        /// 参数位递归 <c>Visit</c>（可套 <c>Sql.Func.*</c> / <c>CASE</c> / 跨表拼接，与普通聚合参数位等价）。
        /// </para>
        /// </summary>
        private StringAggNode BuildStringAgg(MethodCallExpression node, bool ordered)
        {
            EnsureAggregateAllowed("Sql.StringAgg");

            ConstantExpression separator = StripConvert(node.Arguments[1]) as ConstantExpression;
            if (separator == null)
            {
                throw new NotSupportedException(
                    "Sql.StringAgg 的分隔符必须是**编译期字符串常量**（如 \",\" 或 \"|\"）。"
                    + "原因：MySQL 的 SEPARATOR 语法只接受字符串字面量，本库统一把分隔符内联为 SQL 字面量"
                    + "（转义后无注入面），以保证同一份链在五方言上语义一致。"
                    + "两条出路：① 直接写字面量（const 局部变量也算编译期常量）；"
                    + "② 若分隔符需由运行期决定，那不是「一个 SQL」，请在调用处按分支分别构造。",
                    FeatureStringAggSeparator,
                    _dialectName,
                    null);
            }

            if (!(separator.Value is string))
            {
                throw new NotSupportedException(
                    "Sql.StringAgg 的分隔符不能为 null：必须显式给出字符串常量。"
                    + "原因：Oracle 的 LISTAGG 在省略分隔符时默认用 NULL（不是逗号），"
                    + "若允许 null 就会让同一份链在 SQL Server / MySQL 上「静默不同」。"
                    + "请显式写分隔符，如 Sql.StringAgg(x.Name, \",\")。",
                    FeatureStringAggSeparator,
                    _dialectName,
                    null);
            }

            IList<OrderByItem> sortKeys = new List<OrderByItem>();
            if (ordered)
            {
                TranslateOrderKeyArray(
                    node.Arguments[2], sortKeys, "Sql.StringAgg", "new object[]{ x.Seq, x.Barcode.Desc() }");
            }

            _aggregateDepth++;
            SqlNodeBase argument;
            try
            {
                argument = Visit(node.Arguments[0], null);
            }
            finally
            {
                _aggregateDepth--;
            }

            return new StringAggNode(argument, (string)separator.Value, sortKeys);
        }

        /// <summary>
        /// 泛型方法比对：把两边都归一化到泛型方法定义再比较，
        /// 因为 <c>Sql.Gt(x.LotNo, "A")</c> 与 <c>Sql.Gt(0, 0)</c> 的 MethodInfo
        /// 是 <c>Gt&lt;string&gt;</c> 与 <c>Gt&lt;int&gt;</c>，不归一化永远不等。
        /// </summary>
        private static bool SameGenericMethod(MethodInfo left, MethodInfo right)
        {
            if (left.IsGenericMethod)
            {
                left = left.GetGenericMethodDefinition();
            }

            return left == right;
        }

        /// <summary>
        /// string.Contains/StartsWith/EndsWith → LIKE。通配符转义后参数化（主计划 §4.17.1）。
        /// </summary>
        private SqlNodeBase BuildLike(MethodCallExpression node, string prefix, string suffix)
        {
            ColumnInfo columnInfo = TryResolveColumn(node.Object);
            SqlNodeBase operand = Visit(node.Object, columnInfo);

            object raw = Evaluate(node.Arguments[0]);
            if (raw == null)
            {
                throw new NotSupportedException(
                    "LIKE 的模式不能为 null（LIKE NULL 恒不匹配）。"
                    + "请先判空：x.Col != null && x.Col.Contains(kw)。",
                    "LIKE",
                    _dialectName,
                    null);
            }

            string keyword = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture);
            string escaped = EscapeLike(keyword);
            string pattern = prefix + escaped + suffix;

            ParamNode patternParam = _parameters.Add(pattern, columnInfo);
            return new LikeNode(operand, patternParam, false, '\\');
        }

        /// <summary>
        /// 通配符转义：<c>% _ [ ] \</c> 前置 <c>\</c>（主计划 §4.17.1）。
        /// </summary>
        private static string EscapeLike(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            System.Text.StringBuilder sb = new System.Text.StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '%' || c == '_' || c == '[' || c == ']' || c == '\\')
                {
                    sb.Append('\\');
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        /// <summary>
        /// 这个 <c>Contains</c> 是不是「<b>集合实例</b>上的 Contains」
        /// （<c>List&lt;T&gt;.Contains</c> / <c>HashSet&lt;T&gt;.Contains</c> /
        /// <c>ICollection&lt;T&gt;.Contains</c> / 自定义 <c>ICollection&lt;T&gt;</c> 实现）。
        /// <para>
        /// <b>判据是「实现了 <see cref="ICollection{T}"/>」，不是类型名白名单</b>：
        /// 白名单（<c>List&lt;T&gt;</c> / <c>HashSet&lt;T&gt;</c> / <c>Collection&lt;T&gt;</c>…）
        /// 永远漏一个 —— 而 <c>ICollection&lt;T&gt;.Contains</c> 的语义就是「成员判定」，
        /// 凡实现它的类型，翻成 <c>IN</c> 都不会错。
        /// </para>
        /// <para>
        /// ⚠️ <b>必须排掉 <c>string.Contains</c></b>（<c>string</c> 也实现
        /// <c>ICollection&lt;char&gt;</c>）：那个语义是 LIKE，若落到这里会被翻成
        /// <c>IN (字符列表)</c> —— 语法合法、语义全错。
        /// </para>
        /// <para>
        /// <b>这条排除今天是「防御性」的，不是活路径</b>：调用点前面那条
        /// <c>DeclaringType == typeof(string)</c> 的 LIKE 分支已经把 <c>string.Contains</c>
        /// 全部截走（含 <c>Contains(char)</c>），所以本判断当前<b>不可达</b>
        /// —— 变异掉它测试不会红，这点如实记录，不假装它有覆盖。
        /// 保留它的唯一理由是：<b>守卫不该依赖分支顺序</b>。将来有人为了性能调换两条分支，
        /// 没有这句就会静默变成 <c>IN (字符列表)</c>，而那种错只在真库上看得出来。
        /// </para>
        /// </summary>
        private static bool IsCollectionInstanceContains(MethodInfo method)
        {
            Type declaring = method.DeclaringType;
            if (declaring == null || declaring == typeof(string))
            {
                return false;
            }

            if (declaring.IsGenericType
                && declaring.GetGenericTypeDefinition() == typeof(ICollection<>))
            {
                return true;
            }

            Type[] interfaces = declaring.GetInterfaces();
            for (int i = 0; i < interfaces.Length; i++)
            {
                if (interfaces[i].IsGenericType
                    && interfaces[i].GetGenericTypeDefinition() == typeof(ICollection<>))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 本地集合 Contains → IN（主计划 §4.17.3）。
        /// </summary>
        private SqlNodeBase BuildIn(Expression collection, Expression element, bool negated)
        {
            // ★ <b>二进制列的门禁也要在这里拦一次</b>（P43）。
            //   此前它只挂在比较运算（VisitComparison）那一处 —— 于是
            //   `Where(x => x.Payload == bytes)` 构建期就被拒绝（并给出 DBMS_LOB.COMPARE 的绕法），
            //   而 `Where(x => x.Payload.In(list))` 一路渲染成 `"payload" IN (:p0, :p1)`，
            //   到 Oracle 才报 ORA-00932 —— 明明是**同一类**「BLOB 没有可比较的值语义」，
            //   却被两个入口判成两件事。构建期否决的铁律不认「换个写法就漏」。
            BinaryComparisonGuard.Require(_dialect, _dialectName, element, null);

            ColumnInfo columnInfo = TryResolveColumn(element);
            SqlNodeBase operand = Visit(element, columnInfo);

            // ★ 引用 lambda 参数的集合（如 x.Tags.Contains(...)）必须在求值**之前**拦住：
            //   直接丢给 Evaluate，Expression.Lambda 会抛
            //   "variable 'x' … referenced from scope '' but it is not defined" ——
            //   用户的用法错误被报成库内部错误，完全看不出该怎么改。
            if (ContainsParameterReference(collection))
            {
                throw new NotSupportedException(
                    "IN 的集合不能引用实体成员（如 x.Tags.Contains(...)）：SQL 的 IN 列表必须是"
                    + "客户端已确定的值集合，不能是「每行不同的一列」。"
                    + "两条出路：① 把集合取到内存再传（先查出来，再 ids.Contains(x.Col) / x.Col.In(ids)）；"
                    + "② 想按「另一张表里有哪些值」筛选，改用相关子查询 / EXISTS / JOIN。",
                    "IN",
                    _dialectName,
                    null);
            }

            object collectionValue = Evaluate(collection);
            if (collectionValue == null)
            {
                throw new NotSupportedException(
                    "IN 的集合不能为 null。请先判空。",
                    "IN",
                    _dialectName,
                    null);
            }

            IEnumerable enumerable = collectionValue as IEnumerable;
            if (enumerable == null)
            {
                throw new NotSupportedException(
                    "IN 的右值必须是一个集合（数组/List/IEnumerable），当前类型是 "
                    + collectionValue.GetType().Name + "。",
                    "IN",
                    _dialectName,
                    null);
            }

            List<SqlNodeBase> values = new List<SqlNodeBase>();
            foreach (object item in enumerable)
            {
                if (item == null)
                {
                    throw new NotSupportedException(
                        "IN 集合里不能含 null（IN (NULL) 恒不匹配，静默丢数据）。"
                        + "请先过滤掉 null 元素。",
                        "IN",
                        _dialectName,
                        null);
                }

                // ★ B31 / D314：<b>空串也要拦</b>。维护者知道「IN 列表里的 NULL 会毒化谓词」，
                //   却只处理了 null —— 而在 Oracle 上 <c>""</c> <b>就是</b> NULL，
                //   同一类陷阱的第二条腿。后果比"静默丢数据"更狠：
                //   正面形式 col IN (NULL,'A') 侥幸正确（UNKNOWN OR TRUE = TRUE），
                //   <b>否定形式 NOT IN / !list.Contains(x) 对每一行都得 UNKNOWN ⇒ 整表 0 行</b>。
                //   ⇒ `!names.Contains(x.Name)` 这种「排除名单」的典型写法直接拿不到任何行。
                EmptyStringValueGuard.RequireInList(_dialect, _dialectName, item);

                values.Add(_parameters.Add(item, columnInfo));
            }

            if (values.Count == 0)
            {
                // 空集合 → 1 = 0（主计划 §4.17.3）：不生成 IN ()，也不生成 IN (NULL)。
                return new FalseNode();
            }

            // ★ 超限怎么办，取决于上限的**种类**（D192）—— 这两件事以前被合成了「IN 上限」一个数字：
            //
            //   ① Oracle 限的是「**单个 IN 列表里的表达式个数**」（1000，ORA-01795），
            //      而整条语句的绑定参数可以到 65535。真库实测：1001 个元素直接抛，
            //      拆成「500+501 两段 OR」（参数总数仍 1001）**通过**，10×100 也通过。
            //      ⇒ 这种上限可以靠拆段解决，且**语义完全不变**：仍是同一条 SQL、一次往返、
            //      一个结果集，Count / All / 排序 / 分页都不受影响（见 InListLimitIsPerList）。
            //
            //   ② SQL Server 限的是「**整条语句的绑定参数总数**」（实测 2098：2099 就 too many，
            //      sp_executesql 自占 2 个参数）。真库实测：2099 个元素拆成「1049+1050」仍然失败 ——
            //      参数还是那么多，拆了完全无效。SQLite / MySQL / PG 同理（语句变量总数）。
            //      ⇒ 这种上限只能靠**多条语句**绕（分批查询 / 子查询 / 临时表），本库不替用户改语义。
            //
            // 所以：per-list 方言自动拆段；其余方言保持「构建期否决 + 三条出路」。
            int maxInList = Execution.ParameterCountBudget.InListLimit(_dialect);
            bool perList = Execution.ParameterCountBudget.InListLimitIsPerList(_dialect);
            int capacity = Execution.ParameterCountBudget.InListCapacity(_dialect);

            if (capacity > 0 && values.Count > capacity)
            {
                throw new NotSupportedException(
                    "IN 列表有 " + values.Count + " 个元素，超过本方言单条语句能承载的 IN 元素总数 "
                    + capacity + "。"
                    + (perList
                        ? "（" + _dialectName + " 的单列表上限是 " + maxInList + " 个表达式，本库已按此"
                          + "自动拆成 " + ((values.Count + maxInList - 1) / maxInList) + " 段 `IN (…) OR IN (…)`，"
                          + "但拆段不减少参数总数 —— 参数总数仍受语句上限 " + capacity + " 约束。）"
                        : "（本方言的上限就是**整条语句的参数总数**：拆成多个 IN 用 OR 连起来也救不了，"
                          + "参数个数一个不少。）")
                    + "三条出路：① 分多批查询（每批元素数 ≤ " + (perList ? maxInList : maxInList)
                    + "，结果在内存里合并）；"
                    + "② 改为子查询 / EXISTS（值来自另一张表时最自然：x.Id.In(db.From<U>()...Select(u => u.Id))）；"
                    + "③ 值很多且要复用：先落到临时表，再 JOIN。",
                    "IN",
                    _dialectName,
                    null);
            }

            if (perList && maxInList > 0 && values.Count > maxInList)
            {
                // 拆段：`x IN (A) OR x IN (B) …`；`NOT IN` 用 AND（德摩根）。
                // ⚠️ 左值若含参数（如 `ids.Contains(x.Id + offset)`），同一个占位符会被渲染多次
                //    ⇒ 参数清单里出现重名，驱动直接拒。这种形态不拆，退回「构建期否决」。
                if (ContainsParameterNode(operand))
                {
                    throw new NotSupportedException(
                        "IN 列表有 " + values.Count + " 个元素，超过 " + _dialectName + " 的单列表上限 "
                        + maxInList + "，本该自动拆成多段 `IN (…) OR IN (…)`；"
                        + "但 IN 的**左值里含参数**（如 `ids.Contains(x.Id + offset)`），拆段会让同一个占位符"
                        + "在 SQL 里出现多次，参数清单重名、驱动会拒绝执行。"
                        + "两条出路：① 把偏移量写进集合（先 `ids.Select(i => i + offset)` 再传）；"
                        + "② 改为子查询 / 临时表 JOIN。",
                        "IN",
                        _dialectName,
                        null);
                }

                return BuildChunkedIn(operand, values, negated, maxInList);
            }

            return new InNode(operand, values, negated);
        }

        /// <summary>
        /// 把超长的 <c>IN</c> 拆成多段（D192）：<c>x IN (A) OR x IN (B) …</c>。
        /// <para>
        /// <c>negated = true</c> 时用 <c>AND</c> 连接（<c>¬(A∨B) = ¬A∧¬B</c>）。
        /// 注意常规的否定写法 <c>!ids.Contains(x.Id)</c> 不经过这里 —— 它由
        /// <c>VisitNot</c> 在拆段结果外面包一层带括号的 <c>NOT (…)</c>，语义等价。
        /// </para>
        /// <para>
        /// <b>为什么这不是「改变语义」</b>：拆出来的是**同一条 SQL 里的多个子句**，
        /// 一次往返、一个结果集；与「多批查询 + 内存合并」是两件事（后者才会改 <c>Count</c>/<c>All</c>）。
        /// 三值逻辑也一致：<c>NULL IN (a)</c> 与 <c>NULL IN (a,b)</c> 都是 UNKNOWN，
        /// <c>UNKNOWN OR UNKNOWN = UNKNOWN</c>、<c>UNKNOWN AND UNKNOWN = UNKNOWN</c>。
        /// </para>
        /// <para>
        /// 左值在所有段里复用**同一个节点实例**：它已确认不含参数（纯列/表达式），
        /// 重复渲染只产生相同文本，参数清单不会重复。
        /// </para>
        /// </summary>
        private SqlNodeBase BuildChunkedIn(
            SqlNodeBase operand, List<SqlNodeBase> values, bool negated, int chunkSize)
        {
            SqlNodeBase result = null;

            for (int start = 0; start < values.Count; start += chunkSize)
            {
                int end = Math.Min(start + chunkSize, values.Count);
                List<SqlNodeBase> slice = values.GetRange(start, end - start);
                InNode part = new InNode(operand, slice, negated);

                result = result == null
                    ? (SqlNodeBase)part
                    : new BinaryNode(negated ? BinaryOperator.And : BinaryOperator.Or, result, part);
            }

            return result;
        }

        /// <summary>该子树里是否出现过参数占位节点（拆段前必须确认「左值不含参数」）。</summary>
        private static bool ContainsParameterNode(SqlNodeBase node)
        {
            if (node == null)
            {
                return false;
            }

            if (node is ParamNode)
            {
                return true;
            }

            foreach (SqlNodeBase child in node.GetChildren())
            {
                if (ContainsParameterNode(child))
                {
                    return true;
                }
            }

            return false;
        }

        // ─────────────────────────── 子查询（主计划 §4.3）───────────────────────────

        /// <summary>
        /// 判断一个方法调用是否是「子查询终态」——即 <c>db.From&lt;U&gt;().Where(…).Any()</c>
        /// 里的 <c>Any()</c> / <c>Count()</c> / <c>Select(…)</c>。
        /// <para>
        /// 判据一：方法声明在 <see cref="ITerminal{T}"/> / <see cref="IProjection{T}"/> 接口上。
        /// </para>
        /// <para>
        /// 判据二（V39 补）：声明在 <see cref="IFrom{T}"/> 族上的 <c>Select(…)</c>。
        /// <c>Take(1).Select(col)</c> 这类「值位标量子查询」以 <c>Select</c> 收尾，
        /// 而 <c>Select</c> 声明在 <c>IFrom</c> 族上、不在上面两个接口里 ⇒ 光靠判据一会漏掉。
        /// 由 <see cref="IsSubqueryChain"/> 兜底：链根必须是 <c>db.From&lt;U&gt;()</c>，
        /// 因此不会误伤普通方法调用。P37 探针实证：补之前这条链抛「不支持的方法调用 Select()」。
        /// </para>
        /// </summary>
        private static bool IsSubqueryTerminal(MethodCallExpression node)
        {
            Type declaring = node.Method.DeclaringType;
            if (declaring == null || !declaring.IsGenericType)
            {
                return false;
            }

            Type def = declaring.GetGenericTypeDefinition();
            if (def == typeof(ITerminal<>) || def == typeof(IProjection<>))
            {
                return true;
            }

            return IsFromInterface(def) && IsSubqueryChain(node);
        }

        /// <summary>
        /// 是否是表链接口（<c>IFrom&lt;T&gt;</c> / <c>IFrom2…IFrom8</c>）的泛型类型定义。
        /// </summary>
        private static bool IsFromInterface(Type genericDefinition)
        {
            for (int i = 0; i < FromInterfaceDefinitions.Length; i++)
            {
                if (FromInterfaceDefinitions[i] == genericDefinition)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>表链接口的泛型类型定义（<c>IFrom</c> 族，V39 用于识别值位标量子查询）。</summary>
        private static readonly Type[] FromInterfaceDefinitions = new Type[]
        {
            typeof(IFrom<>),
            typeof(IFrom<,>),
            typeof(IFrom<,,>),
            typeof(IFrom<,,,>),
            typeof(IFrom<,,,,>),
            typeof(IFrom<,,,,,>),
            typeof(IFrom<,,,,,,>),
            typeof(IFrom<,,,,,,,>)
        };

        /// <summary>
        /// 判断表达式是否是一个「投影子查询」（<c>db.From&lt;U&gt;().Select(…)</c> 的产物），
        /// 用于 <c>col.In(IProjection&lt;T&gt;)</c> 的右值识别。
        /// </summary>
        private static bool IsProjectionSubquery(Expression node)
        {
            MethodCallExpression call = node as MethodCallExpression;
            if (call == null)
            {
                return false;
            }

            // Select(...) 返回 IProjection<T>；或者更深层的 Where(...).Select(...)。
            // 只要链的根是 db.From<U>() 即可——由 BuildSubquery 进一步校验。
            return IsSubqueryChain(call);
        }

        /// <summary>
        /// 判断一个 MethodCall 链的根是否是 <c>db.From&lt;U&gt;()</c>（闭合捕获的上下文）。
        /// </summary>
        private static bool IsSubqueryChain(MethodCallExpression node)
        {
            // 从终态往下走到根，找到 db.From<U>()。
            Expression current = node;
            while (current is MethodCallExpression)
            {
                MethodCallExpression call = (MethodCallExpression)current;
                if (IsFromCall(call))
                {
                    return true;
                }

                current = call.Object;
            }

            return false;
        }

        /// <summary>
        /// 判断 MethodCall 是否是 <c>db.From&lt;U&gt;(alias)</c>（声明在 WaahDBLContext 上、名为 From）。
        /// </summary>
        private static bool IsFromCall(MethodCallExpression node)
        {
            return node.Method.Name == "From"
                && node.Method.DeclaringType == typeof(WaahDBLContext);
        }

        /// <summary>结果集级操作的方法名（V46：只改结果集形状，不改变「链是什么形状」）。</summary>
        private static readonly string[] ResultSetModifierNames =
            new string[] { "Distinct", "OrderBy", "Skip", "Take", "Page" };

        /// <summary>
        /// 是否是「结果集级操作」—— 声明在 <see cref="IProjection{T}"/> 上的
        /// <c>Distinct</c> / <c>OrderBy</c>（两个重载同名）/ <c>Skip</c> / <c>Take</c> / <c>Page</c>。
        /// <para>
        /// ★ <b>为什么必须按 DeclaringType 而不是只按方法名判</b>：<c>OrderBy</c> 这个名字在表链
        /// （<c>IFrom</c> 族）与分组链（<c>IGroupResult</c>）上也曾存在；只看名字会把「链中段的
        /// OrderBy」也当成链尾修饰剥下来，那会改变子查询的收集范围（漏掉一个真正的中间步骤）。
        /// 「声明在 <c>IProjection&lt;T&gt;</c> 上」=「写在 <c>Select</c> 之后」，这才是 V46 的判据。
        /// </para>
        /// <para>
        /// <c>ITerminal&lt;T&gt;</c> 上的终态方法（如 <c>Any</c> / <c>Count</c>）声明类型不同 ⇒
        /// 不会被误判 —— 这是刻意的：终态必须留在 <c>shape</c> 上，不能被剥掉。
        /// </para>
        /// </summary>
        private static bool IsResultSetModifier(MethodCallExpression node)
        {
            Type declaring = node.Method.DeclaringType;
            if (declaring == null || !declaring.IsGenericType
                || declaring.GetGenericTypeDefinition() != typeof(IProjection<>))
            {
                return false;
            }

            for (int i = 0; i < ResultSetModifierNames.Length; i++)
            {
                if (ResultSetModifierNames[i] == node.Method.Name)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 重建子查询：从终态 MethodCall 往下走到根 <c>db.From&lt;U&gt;()</c>，
        /// 逐层翻译 Where/Select lambda，构造出子查询的 SelectNode，再按终态类型
        /// 包装成 EXISTS / 标量 / IN 子查询节点。
        /// <para>
        /// ★ <b>V46：链尾不再必然是「形状终态」</b>。排序、分页、DISTINCT 已统一写在 <c>Select</c>
        /// <b>之后</b> ⇒ 它们会落在这条链的<b>最外层</b>。若不先剥下来，<c>…Select(…).OrderBy(…).Take(1)</c>
        /// 会被判成「终态 = Take」而抛 —— 一个原本可表达的能力被无声取消。
        /// 故先把最外层的<b>结果集修饰</b>逐个剥下，找到真正的形状终态（<c>Select</c>/<c>Any</c>/<c>Count</c>），
        /// 待子查询节点建好后再按原链序补上（见 <see cref="IsResultSetModifier"/>）。
        /// </para>
        /// </summary>
        private SqlNodeBase BuildSubquery(MethodCallExpression terminal)
        {
            // 0. 从外向内剥下「结果集修饰」，找到形状终态。
            List<MethodCallExpression> tailModifiers = new List<MethodCallExpression>();
            MethodCallExpression shape = terminal;
            while (IsResultSetModifier(shape) && shape.Object is MethodCallExpression)
            {
                tailModifiers.Add(shape);
                shape = (MethodCallExpression)shape.Object;
            }

            // 1. 收集链（根 → 终态），反转得到根优先顺序。
            List<MethodCallExpression> chain = new List<MethodCallExpression>();
            Expression current = shape;
            while (current is MethodCallExpression)
            {
                MethodCallExpression call = (MethodCallExpression)current;
                chain.Add(call);
                current = call.Object;
            }

            chain.Reverse();

            // 根必须是 From<U>()。
            if (chain.Count == 0 || !IsFromCall(chain[0]))
            {
                throw new NotSupportedException(
                    "子查询必须以 db.From<U>() 开头。",
                    "子查询",
                    _dialectName,
                    null);
            }

            MethodCallExpression fromCall = chain[0];
            Type entityType = fromCall.Method.GetGenericArguments()[0];
            string alias = null;
            TableSlot fromSlot = null;

            if (fromCall.Arguments.Count > 0)
            {
                // ★ 不能直接 (string) 强转：db.From<T>(...) 除了字符串别名，还能收 TableSlot
                //   （db["a"] / ctes["c","a"]）。历史上这里硬转会抛 InvalidCastException ——
                //   一个未分类的崩溃，用户完全看不出「是表位不支持」还是「库有 bug」。
                //
                // 三种情形：
                //   ① 显式 (string)null  —— 合法，表示「不生成 AS」，alias 保持 null；
                //   ② 字符串别名         —— 直接用；
                //   ③ 表位（TableSlot）  —— 取别名；若是 CTE 表位，定义收进 _hoistedWith
                //                          （由外层语句上提，见字段注释）。
                object target = Evaluate(fromCall.Arguments[0]);
                if (target == null)
                {
                    alias = null;
                }
                else
                {
                    fromSlot = target as TableSlot;

                    if (fromSlot != null)
                    {
                        alias = fromSlot.Alias;
                    }
                    else
                    {
                        alias = target as string;

                        if (alias == null)
                        {
                            throw new NotSupportedException(
                                "子查询里的 db.From<T>(...) 只接受字符串别名或表位（db[\"a\"] / ctes[\"c\",\"a\"]），"
                                + "实际传入的是 " + target.GetType().FullName + "。",
                                "子查询表位",
                                _dialectName,
                                null);
                        }
                    }
                }
            }

            TableInfo table = MetadataCache.Get(entityType);

            // 2. 构造子查询 SelectNode。别名初始为 From<T>(alias) 实参，若为 null 则由
            //    内层 lambda 参数名回填（相关子查询必须可区分内外表）。
            SelectNode subQuery = new SelectNode();

            if (fromSlot != null && fromSlot.IsCte)
            {
                // CTE 表位：FROM 写 CTE 名（无 schema），定义**不挂子查询**，收进 _hoistedWith。
                subQuery.From = new FromNode(fromSlot.CteName, fromSlot.Alias);
                CteSet.MergeInto(fromSlot.Set, _hoistedWith);
            }
            else
            {
                // 物理表位（可能带 PhysicalName 分表覆盖）或纯字符串别名。
                string physicalName = fromSlot != null
                    ? fromSlot.ResolvePhysicalName(table)
                    : table.TableName;

                // ★ 用表位的 schema 解析（临时表可能是 null 或库名），不能直接用实体 schema：
                //   否则临时表进子查询会被渲染成 "dbo"."#hot" / "dbo"."hot"，运行期报表不存在。
                subQuery.From = new FromNode(
                    fromSlot != null ? fromSlot.ResolveSchema(table) : table.Schema, physicalName, alias);
            }

            // 3. 逐层翻译中间步骤（不含终态）。每个 lambda 用自己的参数名做内层源
            //    （参数名即内层别名），外层源（_sources）追加在后，供相关子查询引用外层列。
            for (int i = 1; i < chain.Count - 1; i++)
            {
                MethodCallExpression call = chain[i];
                switch (call.Method.Name)
                {
                    case "Where":
                    {
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateSubqueryLambda(lambda, table, alias);
                        SqlNodeBase condition = nested.Translate(lambda.Body);
                        subQuery.Where = subQuery.Where == null
                            ? condition
                            : new BinaryNode(BinaryOperator.And, subQuery.Where, condition);
                        DetectCorrelation(nested, subQuery);
                        break;
                    }

                    case "Select":
                    {
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateSubqueryLambda(lambda, table, alias);
                        IList<SelectItem> items = nested.TranslateProjection(lambda.Body);
                        subQuery.Items.Clear();
                        for (int k = 0; k < items.Count; k++)
                        {
                            subQuery.Items.Add(items[k]);
                        }
                        DetectCorrelation(nested, subQuery);
                        break;
                    }

                    case "Distinct":
                        subQuery.IsDistinct = true;
                        break;

                    case "OrderBy":
                    {
                        // V36 定版：标量子查询里的 OrderBy 同样是数组形，走同一个 TranslateOrderByItems。
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateSubqueryLambda(lambda, table, alias);
                        nested.Context = ExprContext.OrderBy;
                        nested.TranslateOrderByItems(lambda, subQuery.OrderBy, "OrderBy");
                        DetectCorrelation(nested, subQuery);
                        break;
                    }

                    case "Take":
                        subQuery.Take = RequireNonNegativePaging("Take", Convert.ToInt32(Evaluate(call.Arguments[0])));
                        break;

                    case "Skip":
                        subQuery.Skip = RequireNonNegativePaging("Skip", Convert.ToInt32(Evaluate(call.Arguments[0])));
                        break;

                    default:
                        throw new NotSupportedException(
                            "子查询链里不支持的方法 " + call.Method.Name + "()。"
                            + "子查询只支持 Where/Select/Distinct/OrderBy/Take/Skip/Page + 终态 Any/Count/In。",
                            "子查询",
                            _dialectName,
                            null);
                }
            }

            // 4. 按「形状终态」包装（★ V46：用 shape，不是 terminal —— 链尾的排序/分页/DISTINCT
            //    已在第 0 步剥下，terminal 可能是个修饰而不是终态）。
            string terminalName = shape.Method.Name;
            SqlNodeBase built;

            // C# 6：out 变量必须预声明（不能用 7.0 的内联声明）。
            AggregateKind subqueryAggregateKind;
            bool subqueryAggregateDistinct;

            if (terminalName == "Any")
            {
                // EXISTS：SELECT 1。
                subQuery.Items.Clear();
                subQuery.Items.Add(new SelectItem(new LiteralNode(1), null));
                built = new ExistsNode(subQuery, false);
            }
            else if (terminalName == "Count" || terminalName == "CountDistinct")
            {
                // 标量子查询的计数终态（P84）：
                //   Count()            → COUNT(*)
                //   Count(col)         → COUNT(col)
                //   CountDistinct(col) → COUNT(DISTINCT col)
                // 此前这一支恒发 COUNT(*)、把列参数整个丢掉 —— Count(col) / CountDistinct(col)
                // 在子查询里静默退化成 COUNT(*)，语义（非 NULL 计数 / 去重计数）全丢，且不报错。
                bool countDistinct = terminalName == "CountDistinct";
                AggregateNode countNode;

                if (shape.Arguments.Count > 0)
                {
                    LambdaExpression selector = GetLambda(shape.Arguments[0]);
                    SqlExpressionTranslator nested = TranslateSubqueryLambda(selector, table, alias);
                    nested._context = ExprContext.Select;

                    // 移除 object 装箱的 Convert：COUNT(CAST(col AS …)) 不是想要的形态。
                    Expression counted = StripConvert(selector.Body);
                    Type countedType = counted.Type;

                    // 值类型列可直接计数；引用类型 / 匿名类型走整实体展开会得到多列，
                    // 那在 COUNT 里没有意义 —— 构建期否决，比渲染出非法 SQL 好。
                    if (countedType != typeof(string) && !countedType.IsValueType)
                    {
                        throw new NotSupportedException(
                            "COUNT 的列参数必须是标量列（数值 / 日期 / 字符串），不能是整实体或复合对象。"
                            + "两条出路：① 写具体列，如 Count(x => x.Id)；② 若想数「非 NULL 的行」，"
                            + "用 Count() 并在 Where 里排除 NULL。",
                            "聚合函数",
                            _dialectName,
                            null);
                    }

                    countNode = nested.BuildAggregate(
                        AggregateKind.Count, counted, countDistinct, shape);

                    subQuery.Items.Clear();
                    subQuery.Items.Add(new SelectItem(countNode, null));
                    DetectCorrelation(nested, subQuery);
                }
                else
                {
                    // 无参 Count() → COUNT(*)；AggregateNode 的 Argument 为 null 即渲染成 *。
                    countNode = new AggregateNode(AggregateKind.Count, null, false);
                    subQuery.Items.Clear();
                    subQuery.Items.Add(new SelectItem(countNode, null));
                }

                built = new ScalarSubqueryNode(subQuery);
            }
            else if (TryGetSubqueryAggregate(terminalName, out subqueryAggregateKind, out subqueryAggregateDistinct))
            {
                // 标量子查询的聚合终态（P83）：SELECT SUM(…) / AVG(…) / MIN(…) / MAX(…)。
                // 典型用法：UPDATE t SET x = (SELECT SUM(…) FROM u WHERE u.k = t.k) ——
                // SET 值位的标量子查询取聚合。此前白名单只有 Any/Count/Select，这里构建期就抛
                //（EF Core 10 支持该写法，本库补上）。
                LambdaExpression selector = GetLambda(shape.Arguments[0]);

                // 聚合参数位用**子查询自己的** translator（列引用要落到子查询表的别名上），
                // 且必须把它标成 SELECT 上下文 —— translator 的 _context 默认值是 Where
                // （ExprContext 第一项），不切换会被「聚合不能出现在 WHERE」误拦。
                SqlExpressionTranslator nested = TranslateSubqueryLambda(selector, table, alias);
                nested._context = ExprContext.Select;

                AggregateNode aggregate = nested.BuildAggregate(
                    subqueryAggregateKind, selector.Body, subqueryAggregateDistinct, shape);

                subQuery.Items.Clear();
                subQuery.Items.Add(new SelectItem(aggregate, null));
                DetectCorrelation(nested, subQuery);
                built = new ScalarSubqueryNode(subQuery);
            }
            else if (terminalName == "Select")
            {
                // Select 作为终态（IN 子查询的右值，§4.3.2）：应用投影后作为普通子查询返回。
                LambdaExpression selector = GetLambda(shape.Arguments[0]);
                SqlExpressionTranslator nested = TranslateSubqueryLambda(selector, table, alias);
                IList<SelectItem> items = nested.TranslateProjection(selector.Body);
                subQuery.Items.Clear();
                for (int k = 0; k < items.Count; k++)
                {
                    subQuery.Items.Add(items[k]);
                }
                DetectCorrelation(nested, subQuery);
                built = new ScalarSubqueryNode(subQuery);
            }
            else
            {
                throw new NotSupportedException(
                    "子查询终态不支持 " + terminalName + "()。支持 Any/Count/Select"
                    + "/Sum/SumDistinct/Average/AvgDistinct/Min/Max。",
                    "子查询",
                    _dialectName,
                    null);
            }

            // 5. 把第 0 步剥下的结果集修饰按原链序补回子查询节点。
            ApplyResultSetModifiers(subQuery, tailModifiers, table, alias, terminal);
            return built;
        }

        /// <summary>
        /// 判断子查询终态是否是「聚合终态」（<c>Sum</c> / <c>SumDistinct</c> / <c>Average</c> /
        /// <c>AvgDistinct</c> / <c>Min</c> / <c>Max</c>），并给出对应的 <see cref="AggregateKind"/>
        /// 与 DISTINCT 标记。
        /// <para>
        /// <b>为什么集中成一处</b>：这三个信息（是不是聚合 / 哪一种 / 要不要 DISTINCT）在
        /// <c>BuildSubquery</c> 里是同一处分发，散成多条 <c>if (terminalName == "…")</c> 会让
        /// 「新增一个聚合终态要改几处」变得不可数。也避免把 <c>Sum</c> 与 <c>SumDistinct</c>
        /// 的差别（仅一个 bool）复制两遍。
        /// </para>
        /// </summary>
        private static bool TryGetSubqueryAggregate(
            string terminalName, out AggregateKind kind, out bool isDistinct)
        {
            isDistinct = false;

            switch (terminalName)
            {
                case "Sum":
                    kind = AggregateKind.Sum;
                    return true;

                case "SumDistinct":
                    kind = AggregateKind.Sum;
                    isDistinct = true;
                    return true;

                case "Average":
                    kind = AggregateKind.Average;
                    return true;

                case "AvgDistinct":
                    kind = AggregateKind.Average;
                    isDistinct = true;
                    return true;

                case "Min":
                    kind = AggregateKind.Min;
                    return true;

                case "Max":
                    kind = AggregateKind.Max;
                    return true;

                default:
                    kind = AggregateKind.Count;
                    return false;
            }
        }

        /// <summary>
        /// 把链尾剥下的<b>结果集修饰</b>（<see cref="IsResultSetModifier"/>）按原链序补回子查询节点。
        /// <para>
        /// <paramref name="tailModifiers"/> 的收集顺序是<b>外→内</b>（从链尾往链根走），
        /// 故必须<b>反向遍历</b>才能还原成 SQL 文本序：<c>…Select(…).OrderBy(…).Take(1)</c>
        /// 收集到 <c>[Take, OrderBy]</c>，反向应用即先 ORDER BY 后 LIMIT。
        /// </para>
        /// <para>
        /// ★ 语义与链中段的同名步骤（第 3 步的 <c>case</c>）逐条对齐 —— 同一能力不该因为
        /// 「写在 Select 前还是后」而翻译成不同结果。
        /// </para>
        /// </summary>
        private void ApplyResultSetModifiers(
            SelectNode subQuery,
            List<MethodCallExpression> tailModifiers,
            TableInfo table,
            string alias,
            MethodCallExpression whole)
        {
            for (int i = tailModifiers.Count - 1; i >= 0; i--)
            {
                MethodCallExpression call = tailModifiers[i];
                switch (call.Method.Name)
                {
                    case "Distinct":
                        subQuery.IsDistinct = true;
                        break;

                    case "OrderBy":
                    {
                        // V36 定版：标量子查询里的 OrderBy 同样是数组形，走同一个 TranslateOrderByItems。
                        // 两个重载（按结果列 / 按源表列）在表达式树里都是「一个 lambda」，
                        // 列解析由 lambda 参数名 → 内层源完成。
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateSubqueryLambda(lambda, table, alias);
                        nested.Context = ExprContext.OrderBy;
                        nested.TranslateOrderByItems(lambda, subQuery.OrderBy, "OrderBy");
                        DetectCorrelation(nested, subQuery);
                        break;
                    }

                    case "Take":
                        subQuery.Take = RequireNonNegativePaging("Take", Convert.ToInt32(Evaluate(call.Arguments[0])));
                        break;

                    case "Skip":
                        subQuery.Skip = RequireNonNegativePaging("Skip", Convert.ToInt32(Evaluate(call.Arguments[0])));
                        break;

                    case "Page":
                    {
                        int pageNumber = Convert.ToInt32(Evaluate(call.Arguments[0]));
                        int pageSize = Convert.ToInt32(Evaluate(call.Arguments[1]));
                        int skip = PageRange.ComputeSkip(pageNumber, pageSize);
                        if (skip > 0)
                        {
                            subQuery.Skip = skip;
                        }

                        subQuery.Take = pageSize;
                        break;
                    }

                    default:
                        throw new NotSupportedException(
                            "子查询链里不支持的方法 " + call.Method.Name + "()。"
                            + "子查询只支持 Where/Select/Distinct/OrderBy/Take/Skip/Page + 终态 Any/Count/In。",
                            "子查询",
                            _dialectName,
                            null);
                }
            }
        }

        /// <summary>
        /// 构建 APPLY 右侧的相关子查询（主计划 §4.11 / V21 跨层相关）。
        /// <para>
        /// 与 <see cref="BuildSubquery"/> 的区别：APPLY 子查询是<b>完整 SELECT 语句</b>，
        /// 没有 Any/Count 终态包装——链尾就是 <c>Take</c> / <c>Select</c> / <c>Where</c> 等，
        /// 直接作为派生表源渲染。支持 OrderBy/Take/Skip（「每行取 top1」的关键）。
        /// </para>
        /// <para>
        /// V21 起升级为<b>递归解释器</b>：内层 From 可以是多表（<c>From&lt;T1,T2&gt;(…)</c>）、
        /// 可以 Join、可以再嵌 <c>WithSubQuery</c>/<c>WithApply</c>（L2/L5/L6），
        /// 相关引用靠 <see cref="_sources"/> 一路下传穿透命中（跨层）。
        /// </para>
        /// </summary>
        /// <param name="terminal">APPLY lambda body 的链尾方法调用（如 <c>.Take(1)</c>）。</param>
        /// <returns>完整的子查询 SelectNode（未包装终态）。</returns>
        internal SelectNode BuildApplySubquery(MethodCallExpression terminal)
        {
            return BuildInnerSelect(terminal);
        }

        /// <summary>
        /// 递归解释器：把「db.From&lt;T1…Tn&gt;(别名…) + 方法链」的表达式树翻译成 SelectNode
        /// （含多表 From + Join + 嵌套 WithSubQuery/WithApply）。<c>this._sources</c> 视为祖先作用域。
        /// </summary>
        private SelectNode BuildInnerSelect(MethodCallExpression terminal)
        {
            // 1. 收集链（根 → 终态），反转得到根优先顺序。
            List<MethodCallExpression> chain = new List<MethodCallExpression>();
            Expression current = terminal;
            while (current is MethodCallExpression)
            {
                MethodCallExpression call = (MethodCallExpression)current;
                chain.Add(call);
                current = call.Object;
            }

            chain.Reverse();

            if (chain.Count == 0 || !IsFromCall(chain[0]))
            {
                throw new NotSupportedException(
                    "APPLY / 子查询必须以 db.From<T…>() 开头。",
                    "APPLY",
                    _dialectName,
                    null);
            }

            // 2. 解析 From<T1…Tn>(别名…) → 表池 + TableInfo[]（物理表 / 投影类分派）。
            MethodCallExpression fromCall = chain[0];
            Type[] entityTypes = fromCall.Method.GetGenericArguments();
            string[] aliases = new string[entityTypes.Length];
            for (int i = 0; i < entityTypes.Length; i++)
            {
                aliases[i] = fromCall.Arguments.Count > i ? (string)Evaluate(fromCall.Arguments[i]) : null;
            }

            TableInfo[] tables = new TableInfo[entityTypes.Length];
            bool[] isProjection = new bool[entityTypes.Length];
            List<FromTableRef> pool = new List<FromTableRef>(entityTypes.Length);
            for (int i = 0; i < entityTypes.Length; i++)
            {
                isProjection[i] = Attribute.GetCustomAttribute(entityTypes[i], typeof(TableAttribute), false) == null;
                tables[i] = isProjection[i]
                    ? TableInfo.ForProjection(entityTypes[i])
                    : MetadataCache.Get(entityTypes[i]);
                pool.Add(new FromTableRef(tables[i].Schema, tables[i].TableName, aliases[i]));
            }

            SelectNode subQuery = new SelectNode();
            FromNode from = new FromNode(tables[0].Schema, tables[0].TableName, aliases[0]);
            from.DeclaredTables = pool;
            subQuery.From = from;

            // 3. 逐层翻译中间步骤（含链尾）。
            for (int i = 1; i < chain.Count; i++)
            {
                MethodCallExpression call = chain[i];
                switch (call.Method.Name)
                {
                    case "WithSubQuery":
                        HandleInnerWithSubQuery(call, subQuery, tables, aliases, isProjection);
                        break;

                    case "WithApply":
                        HandleInnerWithApply(call, subQuery, tables, aliases, isProjection);
                        break;

                    case "InnerJoin":
                    case "LeftJoin":
                    case "RightJoin":
                    case "FullJoin":
                    case "CrossJoin":
                        HandleInnerJoin(call, subQuery, tables, aliases, isProjection);
                        break;

                    case "Where":
                    {
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateInnerLambda(lambda, tables, aliases);
                        SqlNodeBase condition = nested.Translate(lambda.Body);
                        subQuery.Where = subQuery.Where == null
                            ? condition
                            : new BinaryNode(BinaryOperator.And, subQuery.Where, condition);
                        break;
                    }

                    case "GroupBy":
                    {
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateInnerLambda(lambda, tables, aliases);
                        nested.Context = ExprContext.Select;
                        IList<SqlNodeBase> keys = nested.TranslateGroupByKey(lambda.Body);
                        for (int k = 0; k < keys.Count; k++)
                        {
                            subQuery.GroupBy.Add(keys[k]);
                        }
                        break;
                    }

                    case "Having":
                    {
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateInnerLambda(lambda, tables, aliases);
                        nested.Context = ExprContext.Having;
                        SqlNodeBase having = nested.Translate(lambda.Body);
                        subQuery.Having = subQuery.Having == null
                            ? having
                            : new BinaryNode(BinaryOperator.And, subQuery.Having, having);
                        break;
                    }

                    case "Select":
                    {
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateInnerLambda(lambda, tables, aliases);
                        nested.Context = ExprContext.Select;
                        IList<SelectItem> items = nested.TranslateProjection(lambda.Body);
                        subQuery.Items.Clear();
                        for (int k = 0; k < items.Count; k++)
                        {
                            subQuery.Items.Add(items[k]);
                        }
                        break;
                    }

                    case "OrderBy":
                    {
                        // V36 定版：内层子查询里的 OrderBy 也是数组形（元素带 .Asc()/.Desc() 标记），
                        // 走与查询级同一条 TranslateOrderByItems —— 通用 Translate 不认标记，
                        // 也不认 new object[]{ … } 这个容器。
                        LambdaExpression lambda = GetLambda(call.Arguments[0]);
                        SqlExpressionTranslator nested = TranslateInnerLambda(lambda, tables, aliases);
                        nested.Context = ExprContext.OrderBy;
                        nested.TranslateOrderByItems(lambda, subQuery.OrderBy, "OrderBy");
                        break;
                    }

                    case "Take":
                        subQuery.Take = RequireNonNegativePaging("Take", Convert.ToInt32(Evaluate(call.Arguments[0])));
                        break;

                    case "Skip":
                        subQuery.Skip = RequireNonNegativePaging("Skip", Convert.ToInt32(Evaluate(call.Arguments[0])));
                        break;

                    case "Distinct":
                        subQuery.IsDistinct = true;
                        break;

                    default:
                        throw new NotSupportedException(
                            "APPLY 子查询链里不支持的方法 " + call.Method.Name + "()。"
                            + "支持 From/WithSubQuery/WithApply/Join*/Where/GroupBy/Having/Select/OrderBy/Take/Skip/Distinct。",
                            "APPLY",
                            _dialectName,
                            null);
                }
            }

            // V21 §阶段二：APPLY 子查询必须显式 .Select(...) 收尾（铁律），
            // 不再默认投影全列。未 Select 时 Items 为空，由调用方（WithApply）构建期抛。

            return subQuery;
        }

        /// <summary>内层 <c>WithSubQuery(alias, () =&gt; …)</c>：递归构建子查询体，回填占位位派生源。</summary>
        private void HandleInnerWithSubQuery(MethodCallExpression call, SelectNode subQuery,
            TableInfo[] tables, string[] aliases, bool[] isProjection)
        {
            string alias = (string)Evaluate(call.Arguments[0]);
            LambdaExpression lambda = GetLambda(call.Arguments[1]);

            int slotIdx = IndexOfAliasIn(aliases, alias);
            if (slotIdx < 0)
            {
                throw new NotSupportedException(
                    "WithSubQuery 的别名 " + alias + " 不在内层 From 声明的表集合里。",
                    "WithSubQuery",
                    _dialectName,
                    null);
            }

            if (!isProjection[slotIdx])
            {
                throw new NotSupportedException(
                    "WithSubQuery 只能替换投影类占位（无 [Table] 的类型），别名 " + alias
                    + " 对应的是物理表。",
                    "WithSubQuery",
                    _dialectName,
                    null);
            }

            Type subType = call.Method.GetGenericArguments()[call.Method.GetGenericArguments().Length - 1];
            if (entityTypeOf(tables, aliases, slotIdx) != subType)
            {
                throw new NotSupportedException(
                    "WithSubQuery 的结果类型与 From 占位类型不一致（铁律：外层内层类型必须一致）。",
                    "WithSubQuery",
                    _dialectName,
                    null);
            }

            // WithSubQuery 是普通派生表（非横向），内层只能引用祖先作用域，不能引用本层兄弟表。
            MethodCallExpression tail = lambda.Body as MethodCallExpression;
            if (tail == null)
            {
                throw new NotSupportedException(
                    "WithSubQuery 内层必须是 db.From<...>().Select(…) 方法链。",
                    "WithSubQuery",
                    _dialectName,
                    null);
            }

            SqlExpressionTranslator nested = MakeNestedTranslator(null);
            SelectNode innerNode = nested.BuildInnerSelect(tail);
            subQuery.From.DeclaredTables[slotIdx].DerivedSource = innerNode;
        }

        /// <summary>内层 <c>WithApply(alias, kind, outer =&gt; …)</c>：递归构建 APPLY 体，挂横向 JoinNode。</summary>
        private void HandleInnerWithApply(MethodCallExpression call, SelectNode subQuery,
            TableInfo[] tables, string[] aliases, bool[] isProjection)
        {
            string alias = (string)Evaluate(call.Arguments[0]);
            ApplyKind kind = (ApplyKind)Evaluate(call.Arguments[1]);
            LambdaExpression lambda = GetLambda(call.Arguments[2]);

            int slotIdx = IndexOfAliasIn(aliases, alias);
            if (slotIdx < 0)
            {
                throw new NotSupportedException(
                    "WithApply 的结果别名 " + alias + " 不在内层 From 声明的表集合里。",
                    "WithApply",
                    _dialectName,
                    null);
            }

            Type resultType = call.Method.GetGenericArguments()[call.Method.GetGenericArguments().Length - 1];
            if (entityTypeOf(tables, aliases, slotIdx) != resultType)
            {
                throw new NotSupportedException(
                    "WithApply 内层 .Select 返回类型与 From 占位类型不一致（铁律：外层内层类型必须一致）。",
                    "WithApply",
                    _dialectName,
                    null);
            }

            // 绑定 outer lambda 参数到可见源（本层表优先，其次祖先），作为内层可引用的外层。
            List<SourceBinding> outerBindings = new List<SourceBinding>();
            for (int p = 0; p < lambda.Parameters.Count; p++)
            {
                string name = lambda.Parameters[p].Name;
                int idx = IndexOfAliasIn(aliases, name);
                if (idx >= 0)
                {
                    outerBindings.Add(new SourceBinding(name, tables[idx], aliases[idx]));
                }
                else
                {
                    SourceBinding ancestor = FindVisibleSource(name);
                    if (ancestor == null)
                    {
                        throw new NotSupportedException(
                            "WithApply 的外层 lambda 参数 " + name + " 不在可见作用域里。",
                            "WithApply",
                            _dialectName,
                            null);
                    }
                    outerBindings.Add(ancestor);
                }
            }

            MethodCallExpression tail = lambda.Body as MethodCallExpression;
            if (tail == null)
            {
                throw new NotSupportedException(
                    "WithApply 内层必须是 db.From<...>().Where(…).Select(…) 方法链，且以 .Select(...) 收尾。",
                    "WithApply",
                    _dialectName,
                    null);
            }

            // Apply 是横向连接：内层可见「本层全部表 + 祖先」。把本层表 + outerBindings 都传给内层。
            SqlExpressionTranslator nested = MakeNestedTranslator(AllCurrentTables(tables, aliases));
            SelectNode innerNode = nested.BuildInnerSelect(tail);

            if (innerNode.Items.Count == 0)
            {
                throw new NotSupportedException(
                    "WithApply 内层必须以 .Select(...) 收尾（不允许省略投影）。",
                    "WithApply",
                    _dialectName,
                    null);
            }

            FromNode subFrom = new FromNode(innerNode, alias);
            JoinType joinType = kind == ApplyKind.Cross ? JoinType.CrossApply : JoinType.OuterApply;
            subQuery.From.Joins.Add(new JoinNode(joinType, subFrom, null));
            subQuery.From.DeclaredTables[slotIdx].IsConsumed = true;
        }

        /// <summary>内层 <c>Join*(on)</c>：把右表接入 From 的 Joins（右表类型 = 第二泛型参数）。</summary>
        private void HandleInnerJoin(MethodCallExpression call, SelectNode subQuery,
            TableInfo[] tables, string[] aliases, bool[] isProjection)
        {
            JoinType type;
            switch (call.Method.Name)
            {
                case "InnerJoin": type = JoinType.Inner; break;
                case "LeftJoin": type = JoinType.Left; break;
                case "RightJoin": type = JoinType.Right; break;
                case "FullJoin": type = JoinType.Full; break;
                default: type = JoinType.Cross; break;
            }

            Type[] genArgs = call.Method.GetGenericArguments();
            Type rightType = genArgs[genArgs.Length - 1];
            int rightIdx = IndexOfTypeIn(tables, aliases, rightType);
            if (rightIdx < 0 || rightIdx == 0)
            {
                throw new NotSupportedException(
                    "JOIN 的右表类型 " + rightType.Name + " 不在内层 From 声明的表集合里（或不能是主表）。",
                    "JOIN",
                    _dialectName,
                    null);
            }

            FromTableRef slot = subQuery.From.DeclaredTables[rightIdx];
            FromNode target = slot.DerivedSource != null
                ? new FromNode(slot.DerivedSource, aliases[rightIdx])
                : new FromNode(tables[rightIdx].Schema, tables[rightIdx].TableName, aliases[rightIdx]);

            if (type == JoinType.Cross)
            {
                subQuery.From.Joins.Add(new JoinNode(type, target, null));
                slot.IsConsumed = true;
                return;
            }

            LambdaExpression on = GetLambda(call.Arguments[0]);
            SqlExpressionTranslator nested = TranslateInnerLambda(on, tables, aliases);
            SqlNodeBase condition = nested.Translate(on.Body);
            subQuery.From.Joins.Add(new JoinNode(type, target, condition));
            slot.IsConsumed = true;
        }

        /// <summary>
        /// 为内层查询的某个 lambda 构造翻译器：单表内层「任意参数 → 该表」（别名取 From 别名，
        /// 空则回退参数名）；多表内层按「名字 = 别名」匹配，未命中则匹配祖先源；
        /// 最后追加祖先源，供自由变量（如相关引用 o）穿透命中。
        /// </summary>
        private SqlExpressionTranslator TranslateInnerLambda(
            LambdaExpression lambda, TableInfo[] tables, string[] aliases)
        {
            List<SourceBinding> combined = new List<SourceBinding>();

            if (tables.Length == 1)
            {
                // 单表内层：lambda 参数名只是局部变量，真正的别名是 From 显式别名（空则回退参数名）。
                string innerParam = lambda.Parameters.Count > 0 ? lambda.Parameters[0].Name : string.Empty;
                string effectiveAlias = string.IsNullOrEmpty(aliases[0]) ? innerParam : aliases[0];
                combined.Add(new SourceBinding(innerParam, tables[0], effectiveAlias));
            }
            else
            {
                // 多表内层：参数名必须命中本层别名（或祖先源）。
                for (int p = 0; p < lambda.Parameters.Count; p++)
                {
                    string name = lambda.Parameters[p].Name;
                    int idx = IndexOfAliasIn(aliases, name);
                    if (idx >= 0)
                    {
                        combined.Add(new SourceBinding(name, tables[idx], aliases[idx]));
                    }
                    else
                    {
                        SourceBinding ancestor = FindVisibleSource(name);
                        if (ancestor != null)
                        {
                            combined.Add(ancestor);
                        }
                    }
                }
            }

            for (int i = 0; i < _sources.Count; i++)
            {
                combined.Add(_sources[i]);
            }

            return new SqlExpressionTranslator(combined, _parameters, _dialect);
        }

        /// <summary>构造嵌套翻译器：<c>extra</c> 前置 + 祖先作用域（<c>_sources</c>）后置。</summary>
        private SqlExpressionTranslator MakeNestedTranslator(IList<SourceBinding> extra)
        {
            List<SourceBinding> combined = new List<SourceBinding>();
            if (extra != null)
            {
                for (int i = 0; i < extra.Count; i++)
                {
                    combined.Add(extra[i]);
                }
            }

            for (int i = 0; i < _sources.Count; i++)
            {
                combined.Add(_sources[i]);
            }

            return new SqlExpressionTranslator(combined, _parameters, _dialect);
        }

        /// <summary>本层全部表转为 SourceBinding（供横向 Apply 内层引用左表）。</summary>
        private static List<SourceBinding> AllCurrentTables(TableInfo[] tables, string[] aliases)
        {
            List<SourceBinding> list = new List<SourceBinding>(tables.Length);
            for (int i = 0; i < tables.Length; i++)
            {
                list.Add(new SourceBinding(aliases[i], tables[i], aliases[i]));
            }
            return list;
        }

        /// <summary>在祖先作用域里按名查源（本层之外的可引用表）。</summary>
        private SourceBinding FindVisibleSource(string name)
        {
            for (int i = 0; i < _sources.Count; i++)
            {
                if (_sources[i].Parameter == name)
                {
                    return _sources[i];
                }
            }
            return null;
        }

        private static int IndexOfAliasIn(string[] aliases, string name)
        {
            for (int i = 0; i < aliases.Length; i++)
            {
                if (aliases[i] == name)
                {
                    return i;
                }
            }
            return -1;
        }

        private static int IndexOfTypeIn(TableInfo[] tables, string[] aliases, Type type)
        {
            for (int i = 0; i < tables.Length; i++)
            {
                if (tables[i].EntityType == type)
                {
                    return i;
                }
            }
            return -1;
        }

        private static Type entityTypeOf(TableInfo[] tables, string[] aliases, int slotIdx)
        {
            return tables[slotIdx].EntityType;
        }

        /// <summary>
        /// 检测相关子查询：若内层翻译引用了外层源，则回填内外两表的 FROM 别名
        /// （内层 = 内层 lambda 参数名，外层 = 外层 lambda 参数名，主计划 §4.0）。
        /// </summary>
        private void DetectCorrelation(SqlExpressionTranslator nested, SelectNode subQuery)
        {
            if (!nested.IsCorrelated)
            {
                return;
            }

            // 内层 FROM 别名 = 内层 lambda 参数名。
            if (string.IsNullOrEmpty(subQuery.From.Alias))
            {
                string innerName = nested.InnerParameterName;
                if (!string.IsNullOrEmpty(innerName))
                {
                    subQuery.From.Alias = innerName;
                }
            }

            // 外层 FROM 别名 = 外层 lambda 参数名（外层上下文已通过 AttachOuterContext 挂上）。
            if (_outerFrom != null && string.IsNullOrEmpty(_outerFrom.Alias) && !string.IsNullOrEmpty(_outerParameterName))
            {
                _outerFrom.Alias = _outerParameterName;
            }
        }

        /// <summary>
        /// 为子查询的某个 lambda 构造一个「内层源 + 外层源」混合的翻译器。
        /// 内层源用 lambda 自己的参数名（<c>r</c>/<c>o</c>/…）做键和别名，这样相关子查询里
        /// 外层参数仍能命中外层源（空标记兜底 / 精确名匹配）。
        /// </summary>
        private SqlExpressionTranslator TranslateSubqueryLambda(LambdaExpression lambda, TableInfo table, string alias)
        {
            string innerParam = lambda.Parameters.Count > 0 ? lambda.Parameters[0].Name : string.Empty;

            // 内层列限定别名：优先用显式 From<T>(别名) 的别名（如 db.From<RefundProbe>("r0")
            // → 列引用带 "r0" 前缀，与 FROM AS "r0" 一致）；未显式声明别名时才回退到
            // lambda 参数名（由 DetectCorrelation 回填 subQuery.From.Alias）。
            string effectiveAlias = string.IsNullOrEmpty(alias) ? innerParam : alias;

            List<SourceBinding> combined = new List<SourceBinding>();
            combined.Add(new SourceBinding(innerParam, table, effectiveAlias));
            for (int i = 0; i < _sources.Count; i++)
            {
                combined.Add(_sources[i]);
            }

            SqlExpressionTranslator nested = new SqlExpressionTranslator(
                combined, _parameters, _dialect, _correlationQualifierUsesTableName);
            nested._innerParameterName = innerParam;
            return nested;
        }

        /// <summary>
        /// 构造 <c>col IN (SELECT …)</c>（子查询 IN，主计划 §4.3.2）。
        /// <paramref name="subqueryExpression"/> 是 <c>db.From&lt;U&gt;().Select(…)</c> 链。
        /// </summary>
        private SqlNodeBase BuildInSubquery(Expression operandExpression, Expression subqueryExpression)
        {
            MethodCallExpression subqueryCall = subqueryExpression as MethodCallExpression;
            if (subqueryCall == null)
            {
                throw new NotSupportedException(
                    "IN 子查询的右值必须是 db.From<U>().Select(…) 链。",
                    "子查询",
                    _dialectName,
                    null);
            }

            // 复用 BuildSubquery：把 .Select(...) 当作终态，重建出子查询 SelectNode。
            SqlNodeBase built = BuildSubquery(subqueryCall);
            SelectNode subQuery = ExtractSubquerySelect(built);

            ColumnInfo columnInfo = TryResolveColumn(operandExpression);
            SqlNodeBase operand = Visit(operandExpression, columnInfo);

            return new InSubqueryNode(operand, subQuery, false);
        }

        /// <summary>
        /// 构造 <c>col = (SELECT …)</c>（标量子查询等值比较）。
        /// <paramref name="subqueryExpression"/> 是 <c>db.From&lt;U&gt;().Select(…)</c> 链。
        /// <para>
        /// 与 <see cref="BuildInSubquery"/> 对称：<c>In</c> 产出 <see cref="InSubqueryNode"/>，
        /// 这里产出 <see cref="ScalarSubqueryNode"/> 作为 <c>BinaryNode(Equal, …)</c> 的右值。
        /// </para>
        /// </summary>
        private SqlNodeBase BuildEqSubquery(Expression operandExpression, Expression subqueryExpression)
        {
            ScalarSubqueryNode scalar = BuildScalarSubquery(subqueryExpression);

            ColumnInfo columnInfo = TryResolveColumn(operandExpression);
            SqlNodeBase operand = Visit(operandExpression, columnInfo);

            return new BinaryNode(BinaryOperator.Equal, operand, scalar);
        }

        /// <summary>
        /// 把 <c>db.From&lt;U&gt;().Select(…)</c> 投影链翻译成 <see cref="ScalarSubqueryNode"/>。
        /// <para>
        /// 供 <see cref="BuildEqSubquery"/>（<c>Eq</c> 的右值）与 <c>Value()</c>（<see cref="SqlExpressionExtensions.Value{T}"/>）
        /// 共用 —— 二者都是「把投影子查询降级成标量子查询节点」，区别只在产出后如何与另一侧组合。
        /// </para>
        /// </summary>
        private ScalarSubqueryNode BuildScalarSubquery(Expression subqueryExpression)
        {
            MethodCallExpression subqueryCall = subqueryExpression as MethodCallExpression;
            if (subqueryCall == null)
            {
                throw new NotSupportedException(
                    "标量子查询必须是 db.From<U>().Select(…) 链。",
                    "子查询",
                    _dialectName,
                    null);
            }

            // 复用 BuildSubquery：Select 终态产出 ScalarSubqueryNode。
            SqlNodeBase built = BuildSubquery(subqueryCall);
            ScalarSubqueryNode scalar = built as ScalarSubqueryNode;
            if (scalar == null)
            {
                throw new NotSupportedException(
                    "标量子查询必须是投影单列的 Select(…) 链。",
                    "子查询",
                    _dialectName,
                    null);
            }

            return scalar;
        }

        /// <summary>
        /// 从 BuildSubquery 产出的节点里抽出子查询 SelectNode。
        /// </summary>
        private static SelectNode ExtractSubquerySelect(SqlNodeBase node)
        {
            ScalarSubqueryNode scalar = node as ScalarSubqueryNode;
            if (scalar != null)
            {
                return scalar.SubQuery;
            }

            ExistsNode exists = node as ExistsNode;
            if (exists != null)
            {
                return exists.SubQuery;
            }

            throw new System.InvalidOperationException("子查询节点形态异常。");
        }

        /// <summary>
        /// Sql.Func.* → FunctionNode。按方法身份映射到函数族。
        /// 日期时间函数里的枚举参数（DateUnit/ElapsedUnit）进 MetaArguments，不进 Arguments。
        /// </summary>
        private SqlNodeBase BuildFunction(MethodCallExpression node)
        {
            SqlFunction function;
            MethodInfo method = node.Method;

            if (method == FuncLength) function = SqlFunction.Length;
            else if (method == FuncLower) function = SqlFunction.Lower;
            else if (method == FuncUpper) function = SqlFunction.Upper;
            else if (method == FuncTrimEnd) function = SqlFunction.TrimEnd;
            else if (method == FuncTrimStart) function = SqlFunction.TrimStart;
            else if (method == FuncTrim) function = SqlFunction.Trim;
            else if (method == FuncSubstring)
            {
                // D211：起点/长度是 1 起算；小于 1 在五家给出**不同结果**（不是差一位），构建期否决。
                EnsureSubstringIndices(node);
                function = SqlFunction.Substring;
            }
            else if (method == FuncLeft) function = SqlFunction.Left;
            else if (method == FuncRight) function = SqlFunction.Right;
            else if (method == FuncCharIndex) function = SqlFunction.CharIndex;
            else if (method == FuncReplace) function = SqlFunction.Replace;
            else if (method == FuncReverse)
            {
                // D363：Oracle / SQLite 没有「按字符反转」的原生函数，展开式里同一个实参出现两次
                // （一次量长度、一次逐字符取），SQLite 的递归项还会**每行再求值一次**。
                // 判据与 ExactEquals / Greatest 同源：Raw 片段内容不可知（里面可能就是 RANDOM()），
                // 重复求值会得到不同结果，而这种错不报错、只算错。
                RequireSingleEvaluation(
                    node.Arguments[0],
                    "Sql.Func.Reverse",
                    "原因：Oracle 与 SQLite 的展开要把<b>同一个实参</b>写两次以上"
                    + "（<c>LENGTH(x)</c> 一次、<c>SUBSTR(x, …)</c> 一次，SQLite 的递归成员每行还会再求值）——",
                    "为什么五个方言统一否决：PostgreSQL / MySQL / SQL Server 是原生单次求值，"
                    + "只在展开的两家拦会让同一份代码换库才失败。");
                function = SqlFunction.Reverse;
            }
            else if (method == FuncLpad) function = SqlFunction.Lpad;
            else if (method == FuncRpad) function = SqlFunction.Rpad;
            else if (method == FuncRound) function = SqlFunction.Round;
            else if (method == FuncAbs) function = SqlFunction.Abs;
            else if (method == FuncCeiling) function = SqlFunction.Ceiling;
            else if (method == FuncFloor) function = SqlFunction.Floor;
        else if (method == FuncSqrt) function = SqlFunction.Sqrt;
        else if (method == FuncExp) function = SqlFunction.Exp;
        else if (method == FuncLog) function = SqlFunction.Log;
        else if (method == FuncSign) function = SqlFunction.Sign;
        else if (method == FuncTrunc1 || method == FuncTrunc2) function = SqlFunction.Trunc;
            else if (method == FuncPower) function = SqlFunction.Power;
            else if (method == FuncMod) function = SqlFunction.Mod;
            else if (method == FuncConcat) function = SqlFunction.Concat;
            else if (method == FuncFormatDate) function = SqlFunction.FormatDate;
            else if (method == FuncNow) function = SqlFunction.Now;
            else if (method == FuncUtcNow) function = SqlFunction.UtcNow;
            else if (method == FuncDateAdd) function = SqlFunction.DateAdd;
            else if (method == FuncDateDiff) function = SqlFunction.DateDiff;
            else if (method == FuncDatePart) function = SqlFunction.DatePart;
            else if (method == FuncDateTrunc) function = SqlFunction.DateTrunc;
            else if (method == FuncEoMonth) function = SqlFunction.EoMonth;
            else if (method.DeclaringType == typeof(Sql.Func) && method.Name == "ExactEquals")
            {
                // D190：精确字符串相等不是标量函数（不是 `NAME(args)` 形态），直接出专用节点。
                // D219：SQL Server 上两侧各出现两次（比较 + 量长度）⇒ 实参必须可重复求值。
                EnsureExactEqualsArguments(node);
                return new ExactStringEqualsNode(
                    Visit(node.Arguments[0], null),
                    Visit(node.Arguments[1], null));
            }
            else if (SameGenericMethod(method, FuncCoalesceDef)) function = SqlFunction.Coalesce;
            else if (SameGenericMethod(method, FuncSafeDivideDef))
            {
                // D203：安全除法 → a / NULLIF(b, 0)，五方言都返回 NULL 而不是报错。
                EnsureSafeDivideArguments(node);   // D219：分母会被重复引用
                return BuildSafeDivide(node, false);
            }
            else if (SameGenericMethod(method, FuncSafeDivideFallbackDef))
            {
                // D203：带兜底 → COALESCE(a / NULLIF(b, 0), fallback)。
                EnsureSafeDivideArguments(node);   // D219：分母会被重复引用
                return BuildSafeDivide(node, true);
            }
            else if (SameGenericMethod(method, FuncNullIfDef)) function = SqlFunction.NullIf;
            else if (SameGenericMethod(method, FuncGroupingDef))
            {
                // D222：GROUPING(col) —— ★ 只有部分数据库支持（SQLite 没有）。
                // 位置与实参不在这里查：翻译器是「一个子句一个实例」，拿不到整条语句的分组上下文，
                // 统一由 GroupingFunctionGuard 在 StatementCompiler 出口检查（覆盖 WHERE/SELECT/HAVING/ORDER BY）。
                function = SqlFunction.Grouping;
            }
            else if (SameGenericMethod(method, FuncGreatestDef))
            {
                EnsureExtremumArguments(node, "Greatest");
                function = SqlFunction.Greatest;
            }
            else if (SameGenericMethod(method, FuncLeastDef))
            {
                EnsureExtremumArguments(node, "Least");
                function = SqlFunction.Least;
            }
            else
            {
                throw new NotSupportedException(
                    "未识别的 Sql.Func 方法 " + node.Method.Name + "。",
                    "标量函数",
                    _dialectName,
                    null);
            }

            List<SqlNodeBase> arguments = new List<SqlNodeBase>(node.Arguments.Count);
            List<object> metaArguments = new List<object>();

            for (int i = 0; i < node.Arguments.Count; i++)
            {
                Expression argument = node.Arguments[i];

                // params 数组（如 Coalesce 的第三个 params T[] rest）在表达式树里是
                // NewArrayInit。空数组直接跳过（没传额外实参）；非空则展开每个元素。
                if (argument.NodeType == ExpressionType.NewArrayInit)
                {
                    NewArrayExpression array = (NewArrayExpression)argument;
                    for (int j = 0; j < array.Expressions.Count; j++)
                    {
                        arguments.Add(Visit(array.Expressions[j], null));
                    }

                    continue;
                }

                // 枚举常量实参（DateUnit / ElapsedUnit）→ 进 MetaArguments，不参数化。
                ConstantExpression constant = StripConvert(argument) as ConstantExpression;
                if (constant != null && constant.Value is Enum)
                {
                    metaArguments.Add(constant.Value);
                    continue;
                }

                // FormatDate 的格式串（string 常量）→ 进 MetaArguments（非数据值，是"如何格式化"的语义标记）。
                // ★ token 校验与翻译都在**渲染期由 provider 做**（CSharpDateFormat，P37）：
                //   支持 yyyy / MM / dd / HH / mm / ss，其余 ASCII 字母序列构建期否决（毫秒另有专门报错）。
                //   这里只负责"必须是编译期常量"——它决定生成哪条方言格式化语句。
                if (function == SqlFunction.FormatDate && constant != null && constant.Value is string)
                {
                    metaArguments.Add(constant.Value);
                    continue;
                }

                // ── 语义标记实参的「非字面量」形态（D177）──
                // 典型写法：var unit = DateUnit.Day; … Sql.Func.DateAdd(x.Dt, 7, unit)。
                // 表达式树里它是「闭包字段访问」而不是 ConstantExpression，旧实现会把它当**数据参数**，
                // 于是 provider 拿到的 metaArguments 是 null —— 深层 NullReferenceException
                // （报文既不说哪个函数、也不说该怎么改）。这里补两步：
                //   ① 只读变量（闭包字段/属性 + 类型转换）按「编译期常量」求值 —— 读一个局部量
                //      不会碰数据库、也不会调用户代码，与 D169 的「只对常量/成员链求值」口径一致；
                //   ② 求不出来（如方法调用的结果）⇒ 构建期显式否决，而不是让它在渲染器里炸。
                Type declared = GetParameterType(node.Method, i);
                bool wantsEnum = declared != null && declared.IsEnum;
                bool wantsFormat = function == SqlFunction.FormatDate && declared == typeof(string);

                if (wantsEnum || wantsFormat)
                {
                    object evaluated;
                    if (argument.NodeType != ExpressionType.NewArrayInit
                        && TryEvaluateReadOnlyValue(argument, out evaluated))
                    {
                        metaArguments.Add(evaluated);
                        continue;
                    }

                    throw new NotSupportedException(
                        wantsEnum
                            ? "Sql.Func." + node.Method.Name + " 的单位实参必须是编译期常量"
                              + "（枚举字面量，或运行期不再变化的局部变量/只读字段）—— "
                              + "它决定生成哪个方言关键词，不能在执行期才确定。"
                            : "Sql.Func.FormatDate 的格式串必须是编译期常量"
                              + "（字符串字面量，或运行期不再变化的局部变量/只读字段）—— "
                              + "它决定生成哪条方言格式化语句，不能在执行期才确定。",
                        wantsEnum ? "日期函数单位" : "FormatDate",
                        _dialectName,
                        null);
                }

                // ★ D202：只有「空串在 Oracle 上等价于原意」的实参才放行（见 AllowsEmptyStringArgument）；
                //   其余函数（Coalesce / NullIf / CharIndex …）的空串实参
                //   在 Oracle 上都会让结果变 NULL 或让函数失效，照常拦截。
                arguments.Add(VisitFunctionArgument(argument, function, i));
            }

            return new FunctionNode(function, arguments, metaArguments.Count == 0 ? null : metaArguments);
        }

        /// <summary>
        /// 翻译一个标量函数实参；「空串在该位置等价于原意」的实参在拼接上下文里翻译（D202）。
        /// <para>
        /// 单独抽出来只为一件事：把 <see cref="_insideStringConcat"/> 的作用域压到<b>这一个实参</b>，
        /// 不去给那个几百行的参数循环整体加缩进（那种改动既吵又容易挪错 <c>continue</c>）。
        /// </para>
        /// </summary>
        /// <param name="argument">实参表达式。</param>
        /// <param name="function">所属标量函数。</param>
        /// <param name="index">实参序号（0 起）。</param>
        /// <returns>翻译出的节点。</returns>
        private SqlNodeBase VisitFunctionArgument(Expression argument, SqlFunction function, int index)
        {
            if (!AllowsEmptyStringArgument(function, index))
            {
                return Visit(argument, null);
            }

            bool saved = _insideStringConcat;
            _insideStringConcat = true;

            try
            {
                return Visit(argument, null);
            }
            finally
            {
                _insideStringConcat = saved;
            }
        }

        /// <summary>
        /// 该函数的这个实参位置，空串在 Oracle 上是否<b>等价于原意</b>（D202）。
        /// <para>
        /// <b>放行的两类</b>（真库实测支持）：
        /// </para>
        /// <list type="bullet">
        /// <item><c>Concat(a, b)</c> 全部实参 —— Oracle 的 <c>||</c> 把 NULL 当空串，
        /// <c>'abc' || ''</c> 仍是 <c>'abc'</c>；</item>
        /// <item><c>Replace(s, from, '')</c> 的<b>第三个</b>实参 —— Oracle 在替换串为 NULL 时
        /// 语义正是「删除 from」（<c>REPLACE('a-b','-','')</c> = <c>'ab'</c>），
        /// 与其余四家「替换成空串」结果一致。</item>
        /// </list>
        /// <para>
        /// 其余位置一律拦：<c>COALESCE(x, '')</c> 兜底失效（仍得 NULL）、
        /// <c>LENGTH('')</c> 得 NULL 而不是 0、<c>NULLIF(s, '')</c> 恒等于 <c>s</c>、
        /// <c>CHARINDEX('', s)</c> 得 NULL —— 都是「看着有值、实际没有」。
        /// </para>
        /// </summary>
        /// <param name="function">标量函数。</param>
        /// <param name="index">实参序号（0 起）。</param>
        /// <returns>放行返回 true。</returns>
        private static bool AllowsEmptyStringArgument(SqlFunction function, int index)
        {
            if (function == SqlFunction.Concat)
            {
                return true;
            }

            // Replace(value, oldValue, newValue)：只有 newValue（删除语义）放行。
            return function == SqlFunction.Replace && index == 2;
        }

        /// <summary>
        /// 构造 <c>Sql.Func.SafeDivide</c> 的节点（D203）：<c>a / NULLIF(b, 0)</c>，
        /// 带兜底时再包一层 <c>COALESCE(…, fallback)</c>。
        /// <para>
        /// <b>为什么是 <c>NULLIF</c> 而不是 <c>CASE WHEN b = 0</c></b>：真库实测五家的
        /// <c>a / NULLIF(b, 0)</c> 都返回 NULL（SQL Server / PostgreSQL / Oracle 不再抛
        /// <c>Divide by zero</c> / <c>22012</c> / <c>ORA-01476</c>，MySQL / SQLite 本来返回 NULL），
        /// 一个形态统一五家；而 <c>CASE</c> 要重复写除数、且除法仍可能被优化器提前求值。
        /// </para>
        /// <para>
        /// <b>整数整除</b>仍按 D186 打标记（MySQL / Oracle 渲染时包 <c>TRUNC</c>）——
        /// <c>SafeDivide(int, int)</c> 的 C# 语义是「向零截断」，与普通 <c>/</c> 一致。
        /// </para>
        /// </summary>
        /// <param name="node">对 <c>Sql.Func.SafeDivide</c> 的调用。</param>
        /// <param name="hasFallback">是否是三参重载（带兜底值）。</param>
        /// <returns>除法节点（或 COALESCE 包裹后的节点）。</returns>
        private SqlNodeBase BuildSafeDivide(MethodCallExpression node, bool hasFallback)
        {
            ColumnInfo numeratorColumn = TryResolveColumn(node.Arguments[0]);
            ColumnInfo denominatorColumn = TryResolveColumn(node.Arguments[1]);

            SqlNodeBase numerator = VisitAsValue(node.Arguments[0], denominatorColumn);
            SqlNodeBase denominator = VisitAsValue(node.Arguments[1], numeratorColumn);

            // 0 走参数化（与「值位置一律参数化」一致），类型与被除数对齐 ——
            // 直接写 int 0 去比 decimal 列，Oracle / PostgreSQL 上会多一层隐式转换。
            object zero = ZeroOf(node.Arguments[1].Type);
            SqlNodeBase guarded = new FunctionNode(
                SqlFunction.NullIf,
                new[] { denominator, _parameters.Add(zero, denominatorColumn) });

            bool integerDivision = IsIntegralType(node.Arguments[0].Type)
                && IsIntegralType(node.Arguments[1].Type);

            SqlNodeBase divide = new BinaryNode(BinaryOperator.Divide, numerator, guarded, integerDivision);

            if (!hasFallback)
            {
                return divide;
            }

            SqlNodeBase fallback = VisitAsValue(node.Arguments[2], numeratorColumn);
            return new FunctionNode(SqlFunction.Coalesce, new[] { divide, fallback });
        }

        /// <summary>
        /// <c>Sql.Func.Substring</c> 的起点 / 长度校验（D211）。
        /// <para>
        /// <b>为什么必须拦而不是只写文档</b>：真库实测 <c>start = 0</c> 在五家给出**三种不同结果**
        /// （MySQL <c>''</c>、Oracle <c>'ABC'</c>、SQLite / PG <c>'AB'</c>），负数在四家之间也分裂
        /// （<c>'F'</c> vs <c>'A'</c>），<c>length = 0</c> 是 Oracle <c>NULL</c> / 其余 <c>''</c>。
        /// 也就是说：越界下标<b>不是</b>「差一位」，而是「同一句代码在不同库得到不同字符串」——
        /// 这正是本库用构建期否决兜住的那类静默偏差。
        /// </para>
        /// <para>
        /// 只拦<b>构建期可求出的值</b>（常量 / 闭包变量 / 只读字段；<b>方法调用一律不求值</b>，
        /// 与 D186 / D202 / D203 同一口径）。起点是列或参数时无从得知，照常放行 ——
        /// 此时调用方自己承担「运行期可能出现 0」的后果。
        /// </para>
        /// </summary>
        /// <param name="node">对 <c>Sql.Func.Substring</c> 的调用。</param>
        private void EnsureSubstringIndices(MethodCallExpression node)
        {
            RequirePositiveConstant(node.Arguments[1], "startOneBased", "起点");
            RequirePositiveConstant(node.Arguments[2], "length", "长度");
        }

        /// <summary>
        /// 若该表达式能在构建期求成整数且小于 1，则抛；否则放行（D211）。
        /// </summary>
        /// <param name="expression">待判定的实参。</param>
        /// <param name="parameterName">形参名（用于报文）。</param>
        /// <param name="role">中文角色名（起点 / 长度）。</param>
        private void RequirePositiveConstant(Expression expression, string parameterName, string role)
        {
            if (expression == null || ContainsParameterReference(expression) || !IsSafelyEvaluable(expression))
            {
                return;
            }

            object value;
            try
            {
                value = Evaluate(expression);
            }
            catch
            {
                // 求不出来（自定义成员抛异常等）就当作「不知道」，交给数据库 —— 保守放行。
                return;
            }

            int number;
            try
            {
                number = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return;
            }

            if (number >= 1)
            {
                return;
            }

            throw new NotSupportedException(
                "Sql.Func.Substring 的 " + role + "（" + parameterName + "）是 " + number
                + "，必须是 1 起算的正整数。"
                + "真库实测下标越界时五家**给出不同结果**（不是差一位）：start = 0 → MySQL ''、"
                + "Oracle 'ABC'、SQLite / PostgreSQL 'AB'；负数 → 三家 'F'、PostgreSQL 'A'；"
                + "length = 0 → Oracle NULL、其余 ''。"
                + "三条出路：① 起点改成 1 起算（C# 的 Substring(1,3) 对应本方法的 Substring(2,3)）；"
                + "② 要空串直接写 \"\"；③ 起点/长度确实来自运行期时，先用变量算好再传（本库只校验能求出的常量）。",
                "Sql.Func.Substring",
                _dialectName,
                null);
        }

        /// <summary>
        /// <b>渲染期会重复引用实参</b>的位置：实参必须是「求值多次也同值」的表达式（D217 / D219）。
        /// <para>
        /// <b>本库现有四处重复引用</b>（逐个都经代码核对，不是猜的）：
        /// </para>
        /// <list type="bullet">
        /// <item><c>Sql.Func.Greatest</c> / <c>Least</c>：PostgreSQL 的 NULL 守卫（每个实参 2 次）、
        /// SQL Server 的比较链（首个实参 3 次）；</item>
        /// <item><c>Sql.Func.SafeDivide</c>：<b>分母</b> 2 次（<c>a / NULLIF(b, 0)</c>）；</item>
        /// <item><c>Sql.Func.ExactEquals</c>：SQL Server 上<b>左右各 2 次</b>
        /// （<c>x COLLATE … = y COLLATE … AND DATALENGTH(x) = DATALENGTH(y)</c>）；</item>
        /// <item>布尔值位（SQL Server / Oracle 的三支 CASE）：操作数恒为列引用，无副作用 —— 不需要守卫。</item>
        /// </list>
        /// <para>
        /// 为什么要统一判五个方言：只在重复的那两家拦，会造成「同一份代码在 MySQL 上跑通、
        /// 换到 PG 才被拒」的部署陷阱。
        /// </para>
        /// </summary>
        /// <param name="argument">可能被重复引用的实参表达式。</param>
        /// <param name="feature">报错里的 Feature（如 <c>Sql.Func.SafeDivide</c>）。</param>
        /// <param name="why">为什么这个位置会重复求值。</param>
        /// <param name="whyCrossDialect">为什么五个方言统一判。</param>
        private void RequireSingleEvaluation(
            Expression argument, string feature, string why, string whyCrossDialect)
        {
            if (!ContainsRawFragment(argument))
            {
                return;
            }

            throw new NotSupportedException(
                feature + " 的实参里不能包含 Sql.Raw 片段。" + why
                + "列与常量重复求值没有区别，但 Raw 片段的内容不可知（里面可能就是 RANDOM()），"
                + "重复求值会得到两个不同结果 —— 这种错不会报错、只会算错。"
                + whyCrossDialect
                + "三条出路：① 把随机的部分先在 C# 侧算好再传进来；"
                + "② 需要的若是「数据库内随机」，把整个表达式用 Sql.Raw 手写（由你负责语义）；"
                + "③ 若 Raw 里确定是列/常量，直接用普通表达式表达。",
                feature,
                _dialectName,
                null);
        }

        /// <summary>
        /// <c>Sql.Func.SafeDivide</c> 的实参守卫（D219）：<b>分母</b>在 <c>a / NULLIF(b, 0)</c> 里出现两次。
        /// <para>
        /// 这是三处重复引用里后果最重的一处：除零检查看到的是第一个 <c>b</c>、实际除的是第二个。
        /// 若 <c>b</c> 含 <c>RANDOM()</c>，可能出现「检查时非 0、实际除到 0」——
        /// 不是算错值，而是<b>直接抛除零异常</b>（SQL Server / PG / Oracle）。
        /// </para>
        /// </summary>
        /// <param name="node">对 <c>SafeDivide</c> 的调用。</param>
        private void EnsureSafeDivideArguments(MethodCallExpression node)
        {
            RequireSingleEvaluation(
                node.Arguments[1],
                "Sql.Func.SafeDivide",
                "原因：<b>分母</b>在渲染结果里出现两次（<c>a / NULLIF(b, 0)</c>）—— 一次在除号右边、一次在 NULLIF 里。"
                + "所以除零检查与实际除法看到的是两个独立的求值结果，",
                "为什么五个方言统一否决：这个形态五家都用，不是某个方言的专利 —— "
                + "只在个别方言拦会让同一份代码在别处悄悄出错。");
        }

        /// <summary>
        /// <c>Sql.Func.ExactEquals</c> 的实参守卫（D219）：SQL Server 上两侧各出现两次。
        /// <para>
        /// <c>x COLLATE … = y COLLATE … AND DATALENGTH(x) = DATALENGTH(y)</c>：
        /// 左值一次用于比较、一次用于量长度；右值同理。Raw 两侧若都是随机串，
        /// 「比较」与「长度相等」会基于不同的值判断，结果不可预测。
        /// </para>
        /// </summary>
        /// <param name="node">对 <c>ExactEquals</c> 的调用。</param>
        private void EnsureExactEqualsArguments(MethodCallExpression node)
        {
            for (int i = 0; i < 2; i++)
            {
                RequireSingleEvaluation(
                    node.Arguments[i],
                    "Sql.Func.ExactEquals",
                    "原因：SQL Server 的精确相等渲染成 <c>x COLLATE … = y COLLATE … AND DATALENGTH(x) = DATALENGTH(y)</c> —— "
                    + "<b>两侧各出现两次</b>（一次比较、一次量长度），",
                    "为什么五个方言统一否决：只有 SQL Server 重复引用，但只在它拦会让同一份代码换库才失败。");
            }
        }

        /// <summary>
        /// 校验 <c>Sql.Func.Greatest</c> / <c>Least</c> 的实参类型（D214）。
        /// <para>
        /// <b>实参必须同类型</b>：泛型 <c>T</c> 一般已经保证（<c>Greatest(1, "2")</c> 会因
        /// 类型推断失败而编译不过），唯一的缺口是**显式写死** <c>Greatest&lt;object&gt;(1, "2")</c>。
        /// 混合类型在五家的比较规则不同（真库实测 <c>GREATEST(2, '10')</c>：MySQL / SQLite
        /// 按字符串比得 <c>'2'</c>，其余按数值比得 <c>10</c>），属于「同一份代码换库就换结果」，
        /// 在这里显式否决。
        /// </para>
        /// <para>
        /// 「至少两个实参」不在这里校验：方法签名 <c>(T, T, params T[])</c> 已经保证，
        /// 再写一条检查是永远不会命中的死代码。
        /// </para>
        /// </summary>
        /// <param name="node">方法调用。</param>
        /// <param name="methodName">方法名（Greatest / Least）。</param>
        private void EnsureExtremumArguments(MethodCallExpression node, string methodName)
        {
            // D217/D219：实参在部分方言会被**重复引用**（PG 的 NULL 守卫、SQL Server 的比较链）。
            for (int i = 0; i < node.Arguments.Count; i++)
            {
                RequireSingleEvaluation(
                    node.Arguments[i],
                    "Sql.Func." + methodName,
                    "为了统一 NULL 语义（任一实参为 NULL ⇒ 结果 NULL，SQL 标准），"
                    + "PostgreSQL 要套一层 NULL 守卫、SQL Server 要用比较链 —— 两家的渲染都会**把实参写两次以上**。"
                    + "列与常量重复求值没有区别，但 Raw 片段的内容不可知（里面可能就是 RANDOM()），"
                    + "重复求值会得到两个不同结果，而这种错不会报错、只会算错。",
                    "为什么五个方言统一否决而不是只在 PG/SS 拦：否则同一份代码在 MySQL 上能跑、"
                    + "换到 PG 就报错，正是本库最不想要的部署陷阱。");
            }

            Type declared = node.Method.GetGenericArguments()[0];
            if (declared != typeof(object))
            {
                return;
            }

            throw new NotSupportedException(
                "Sql.Func." + methodName + " 的所有实参必须是**同一个类型**，当前被显式指定成了 object。"
                + "原因：混合类型在五家的比较规则不同 —— 真库实测 GREATEST(2, '10') 在 "
                + "MySQL / SQLite 按**字符串**比得 '2'，在 SQL Server / PostgreSQL / Oracle 按**数值**比得 10。"
                + "三条出路：① 去掉显式的 <object>，让编译器推断出同一个类型；"
                + "② 在 C# 侧先统一类型（如全都转 decimal）；"
                + "③ 确实要按字符串比，就把每一列显式转成 string 后再传。",
                "Sql.Func." + methodName,
                _dialectName,
                null);
        }

        /// <summary>某个数值类型的「零」值（保持 CLR 类型，供参数绑定用）。</summary>
        /// <param name="type">操作数类型。</param>
        /// <returns>该类型的 0。</returns>
        private static object ZeroOf(Type type)
        {
            Type naked = TypeRegistry.StripNullable(type);

            if (naked == typeof(decimal)) { return 0m; }
            if (naked == typeof(double)) { return 0d; }
            if (naked == typeof(float)) { return 0f; }
            if (naked == typeof(long)) { return 0L; }
            if (naked == typeof(short)) { return (short)0; }
            if (naked == typeof(byte)) { return (byte)0; }
            if (naked == typeof(uint)) { return 0u; }
            if (naked == typeof(ulong)) { return 0ul; }
            if (naked == typeof(ushort)) { return (ushort)0; }
            if (naked == typeof(sbyte)) { return (sbyte)0; }

            return 0;
        }

        /// <summary>
        /// 某个表达式是否是<b>构建期可求出的数值 0</b>（D203）。
        /// <para>
        /// 与 D186 / D202 同一条口径：常量、闭包变量、只读字段算；<b>方法调用一律不求值</b>
        /// （<c>x.Qty / GetDivisor()</c> 不会在构建期真的调一次）。
        /// </para>
        /// </summary>
        /// <param name="node">待判定表达式。</param>
        /// <returns>恒为 0 时返回 true。</returns>
        private static bool IsZeroConstant(Expression node)
        {
            if (node == null)
            {
                return false;
            }

            Type naked = TypeRegistry.StripNullable(node.Type);
            bool numeric = naked == typeof(decimal) || naked == typeof(double) || naked == typeof(float)
                || naked == typeof(int) || naked == typeof(long) || naked == typeof(short)
                || naked == typeof(byte) || naked == typeof(uint) || naked == typeof(ulong)
                || naked == typeof(ushort) || naked == typeof(sbyte);

            if (!numeric || ContainsParameterReference(node) || !IsSafelyEvaluable(node))
            {
                return false;
            }

            try
            {
                object value = Evaluate(node);
                return value != null
                    && Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture) == 0m;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 取被调方法的第 <paramref name="index"/> 个形参类型；越界（params 展开等）返回 null。
        /// </summary>
        private static Type GetParameterType(MethodInfo method, int index)
        {
            ParameterInfo[] parameters = method.GetParameters();

            // params 数组的展开实参可能多于形参个数：返回「元素类型」之外的 null（不当作语义标记）。
            if (index < 0 || index >= parameters.Length)
            {
                return null;
            }

            return parameters[index].ParameterType;
        }

        /// <summary>
        /// 求值「运行期不会再变」的表达式：常量、闭包字段/属性、以及包在外面的类型转换。
        /// <para>
        /// <b>刻意不求值方法调用</b>（与 D169 的 NULL 判定同一条口径）：查询链本身也是方法调用，
        /// 在这里求值等于「悄悄去查一次库」。求不出来就返回 false，由调用方转成构建期否决。
        /// </para>
        /// </summary>
        private static bool TryEvaluateReadOnlyValue(Expression expression, out object value)
        {
            value = null;

            Expression current = StripConvert(expression);

            ConstantExpression constant = current as ConstantExpression;
            if (constant != null)
            {
                value = constant.Value;
                return true;
            }

            MemberExpression member = current as MemberExpression;
            if (member == null)
            {
                return false;
            }

            object target = null;
            if (member.Expression != null && !TryEvaluateReadOnlyValue(member.Expression, out target))
            {
                return false;
            }

            FieldInfo field = member.Member as FieldInfo;
            if (field != null)
            {
                value = field.GetValue(target);
                return true;
            }

            PropertyInfo property = member.Member as PropertyInfo;
            if (property != null && property.GetIndexParameters().Length == 0)
            {
                value = property.GetValue(target, null);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Sql.Func.Cast(x).As&lt;T&gt;() / As&lt;T&gt;(len) / As&lt;T&gt;(prec, scale) → FunctionNode(Cast)。
        /// <para>
        /// MetaArguments 布局：<c>[0]</c> = 目标 CLR Type（provider 据此选方言关键词）；
        /// <c>[1]</c> = 长度或精度（选填）；<c>[2]</c> = 小数位数（选填，仅 decimal）。
        /// 「哪一类目标」由 <see cref="Metadata.CastTypeMap"/> 管，「用哪个关键词」由各 provider 管。
        /// </para>
        /// <para>
        /// 长度/精度必须是编译期字面量，且只有 string 与 decimal 接受——其余组合构建期抛，
        /// 因为「假装接受了」等于静默降级（项目铁律）。
        /// </para>
        /// 源表达式是 Object（即 Sql.Func.Cast(x) 调用）的第一个实参。
        /// </summary>
        private SqlNodeBase BuildCast(MethodCallExpression asCall, ColumnInfo typeHint)
        {
            // 目标类型 = .As<T>() 的泛型实参 T。
            Type targetType = asCall.Method.GetGenericArguments()[0];

            // 源 = Sql.Func.Cast(x) 调用的第一个实参 x。
            MethodCallExpression castCall = asCall.Object as MethodCallExpression;
            if (castCall == null || castCall.Arguments.Count != 1)
            {
                throw new NotSupportedException(
                    "Sql.Func.Cast 必须紧跟 .As<T>() 且带一个源实参。",
                    "CAST",
                    _dialectName,
                    null);
            }

            SqlNodeBase source = Visit(castCall.Arguments[0], typeHint);

            List<SqlNodeBase> arguments = new List<SqlNodeBase>(1);
            arguments.Add(source);

            // 目标类型作为 MetaArguments[0]（非数据值，provider 据此翻译 CAST(x AS INT) 等）。
            List<object> meta = new List<object>(3);
            meta.Add(targetType);


            int extra = asCall.Arguments.Count;
            if (extra > 2)
            {
                throw new NotSupportedException(
                    "Sql.Func.Cast(x).As<T>() 最多接受两个尺寸实参（精度、小数位数）。实际收到 "
                    + extra + " 个。",
                    "CAST",
                    _dialectName,
                    null);
            }

            // ★ D232：源类型必须用「剥掉 Convert 之后」的 Type。
            //   Sql.Func.Cast(object value) 的形参是 object，编译器会给每个实参插一层
            //   Convert(x, object) —— 直接取 Arguments[0].Type 拿到的是 System.Object，
            //   下游（Oracle 的日期→字符串改写）就识别不出源其实是 DateTime。
            //   首版正是栽在这里：meta 里躺着一个 System.Object，渲染静默退回 CAST。
            if (extra == 0)
            {
                // 无尺寸：string 落为各家的「不限长字符串」，其余类型的关键词与尺寸无关。
                return BuildCastNode(arguments, meta, StripConvert(castCall.Arguments[0]).Type);
            }

            Metadata.CastTargetKind kind;
            if (!Metadata.CastTypeMap.TryResolve(targetType, out kind))
            {
                throw new NotSupportedException(
                    "CAST 的目标类型不支持或未识别。仅支持白名单："
                    + Metadata.CastTypeMap.WhitelistText
                    + "。白名单外的类型（如 JSON / GEOGRAPHY / UUID）请走 Sql.Raw<T> 逃生舱（T = 该值应有的类型）。",
                    "CAST",
                    _dialectName,
                    null);
            }

            string typeName = CastTypeDisplayName(targetType);

            if (extra == 1)
            {
                if (kind != Metadata.CastTargetKind.String && kind != Metadata.CastTargetKind.Decimal)
                {
                    throw new NotSupportedException(
                        "只有 string 与 decimal 接受长度/精度实参，"
                        + typeName + " 不接受。裸写 As<" + typeName + ">() 即可。",
                        "CAST",
                        _dialectName,
                        null);
                }

                string label = kind == Metadata.CastTargetKind.String ? "长度" : "精度";
                int size = ReadCastSize(asCall.Arguments[0], label);

                if (size <= 0)
                {
                    throw new NotSupportedException(
                        "CAST 的" + label + "必须为正整数，实际是 " + size + "。",
                        "CAST",
                        _dialectName,
                        null);
                }

                meta.Add(size);
                return BuildCastNode(arguments, meta, StripConvert(castCall.Arguments[0]).Type);
            }

            // extra == 2 → 只可能是 decimal 的 (精度, 小数位数)。
            if (kind != Metadata.CastTargetKind.Decimal)
            {
                throw new NotSupportedException(
                    "只有 decimal 接受「精度 + 小数位数」两个实参，" + typeName + " 不接受。",
                    "CAST",
                    _dialectName,
                    null);
            }

            int precision = ReadCastSize(asCall.Arguments[0], "精度");
            int scale = ReadCastSize(asCall.Arguments[1], "小数位数");

            if (precision <= 0)
            {
                throw new NotSupportedException(
                    "CAST 的精度必须为正整数，实际是 " + precision + "。",
                    "CAST",
                    _dialectName,
                    null);
            }

            if (scale < 0 || scale > precision)
            {
                throw new NotSupportedException(
                    "CAST 的小数位数必须在 0 与精度之间（0 ≤ scale ≤ precision），实际是 "
                    + scale + "，精度是 " + precision + "。",
                    "CAST",
                    _dialectName,
                    null);
            }

            meta.Add(precision);
            meta.Add(scale);

            return BuildCastNode(arguments, meta, StripConvert(castCall.Arguments[0]).Type);
        }

        /// <summary>
        /// 把白名单类型还原成 C# 关键字写法，用于异常消息——用户看到 <c>As&lt;int&gt;()</c>
        /// 比看到 <c>As&lt;Int32&gt;()</c> 亲切（DateTime 这类没有别名的就退回类型名）。
        /// </summary>
        /// <param name="type">目标类型。</param>
        /// <returns>面向用户的类型写法。</returns>
        private static string CastTypeDisplayName(Type type)
        {
            if (type == typeof(int))
            {
                return "int";
            }
            if (type == typeof(long))
            {
                return "long";
            }
            if (type == typeof(short))
            {
                return "short";
            }
            if (type == typeof(float))
            {
                return "float";
            }
            if (type == typeof(double))
            {
                return "double";
            }
            if (type == typeof(bool))
            {
                return "bool";
            }
            if (type == typeof(decimal))
            {
                return "decimal";
            }
            if (type == typeof(string))
            {
                return "string";
            }

            return type.Name;
        }

        /// <summary>
        /// 读取 <c>As&lt;T&gt;(size)</c> 的尺寸实参。必须是编译期字面量——
        /// 变量/表达式在构建期读不出数值，此时抛而不是猜（项目铁律：不静默降级）。
        /// </summary>
        /// <param name="expression">尺寸实参表达式。</param>
        /// <param name="label">参数语义名（长度 / 精度 / 小数位数），用于异常消息。</param>
        /// <returns>尺寸数值。</returns>
        private int ReadCastSize(Expression expression, string label)
        {
            ConstantExpression constant = expression as ConstantExpression;
            if (constant == null || !(constant.Value is int))
            {
                throw new NotSupportedException(
                    "CAST 的" + label + "必须是编译期字面量（如 As<string>(1000)），"
                    + "不能是变量或表达式——构建期读不出数值就无法生成 SQL。",
                    "CAST",
                    _dialectName,
                    null);
            }

            return (int)constant.Value;
        }

        /// <summary>
        /// 构造 CAST 的函数节点，并把<b>源表达式的静态 CLR 类型</b>追加到
        /// <c>metaArguments</c> 的<b>末位</b>（D232）。
        /// <para>
        /// ★ <b>为什么是末位而不是固定下标</b>：<c>metaArguments</c> 的结构是
        /// 「[目标类型] / [目标类型, 尺寸] / [目标类型, 精度, 小数位]」—— 后两项可选，
        /// 长度不定。放到下标 1 会把尺寸挤掉（首版就这么写，四条真库用例当场红）。
        /// 放末位后，消费方按 <c>meta[Count-1] as Type</c> 取，取不到就是没有。
        /// </para>
        /// <para>
        /// 目前只有 Oracle 用它：日期转字符串必须改用 <c>TO_CHAR(…, 显式格式)</c>，
        /// 否则结果受会话 <c>NLS_DATE_FORMAT</c> 支配（详见 <c>OracleDialect.RenderCast</c>）。
        /// </para>
        /// </summary>
        private static SqlNodeBase BuildCastNode(
            List<SqlNodeBase> arguments, List<object> meta, Type sourceType)
        {
            meta.Add(sourceType);
            return new FunctionNode(SqlFunction.Cast, arguments, meta);
        }

        /// <summary>
        /// 判断一个方法调用是否属于 <b>CASE 链</b>（V39 §2）——两个入口本身，或声明在两个
        /// Builder 上的 <c>When</c> / <c>Else</c> / <c>End</c>。
        /// <para>
        /// 两个 Builder 是互相独立的类型（简单式 <c>SimpleCaseBuilder&lt;T&gt;</c> /
        /// 搜索式 <c>SearchedCaseBuilder</c>），所以「条件混进简单式」在编译期就失败
        /// （<c>CS1503</c>）—— 这里不需要、也不应该做任何形态兼容。
        /// </para>
        /// <para>
        /// ⚠️ 简单式 Builder 是<b>泛型类型</b>，其方法 <c>MethodInfo</c> 随 <c>T</c> 变化
        /// ⇒ 不能拿构造好的 <c>MethodInfo</c> 直接比，必须比<b>泛型类型定义 + 方法名</b>。
        /// </para>
        /// </summary>
        private static bool IsCaseChainCall(MethodCallExpression node)
        {
            // 根：简单式 Sql.Case(操作数) / 搜索式 Sql.CaseWhen(条件, 结果)
            if (SameGenericMethod(node.Method, CaseMethod) || IsSearchedCaseRoot(node.Method))
            {
                return true;
            }

            // 外层：When / Else / End 声明在两个 Builder 上（D198 起都是泛型）。
            Type declaring = node.Method.DeclaringType;
            if (declaring == null || !declaring.IsGenericType)
            {
                return false;
            }

            Type definition = declaring.GetGenericTypeDefinition();
            return definition == typeof(Sql.SimpleCaseBuilder<>)
                || definition == typeof(Sql.SimpleCaseBuilder<,>)
                || definition == typeof(Sql.SearchedCaseBuilder<>);
        }

        /// <summary>
        /// 链的根是不是<b>搜索式</b>入口（<c>Sql.CaseWhen(...)</c>）。
        /// <para>
        /// D198 起 <c>CaseWhen</c> 是泛型方法（结果类型由首个 THEN 推断），
        /// 不能再用 <c>MethodOf(...)</c> 锚点按方法身份比 —— 按「声明类型 + 方法名」判。
        /// </para>
        /// </summary>
        private static bool IsSearchedCaseRoot(MethodInfo method)
        {
            return method.Name == "CaseWhen" && method.DeclaringType == typeof(Sql);
        }

        /// <summary>
        /// CASE 链 → CaseNode（V39 §2）。链在表达式树里是嵌套的 MethodCallExpression：
        /// 最内层是**根**（简单式 <c>Sql.Case(操作数)</c> / 搜索式 <c>Sql.CaseWhen(条件, 结果)</c>），
        /// 外层依次是 <c>.When()</c> / <c>.Else()</c> / 终端 <c>.End&lt;T&gt;()</c>。
        /// <para>
        /// 实现上先把整条链收集成列表（外层 → 内层），再<b>按根的类型分两路</b>构建：
        /// 简单式先翻译操作数并据此给 WHEN 值位定参数类型，搜索式则逐条翻译条件。
        /// 递归下降在此不可用——简单式需要的最内层信息（操作数列）在递归到最深处之前拿不到。
        /// </para>
        /// </summary>
        private SqlNodeBase BuildCase(MethodCallExpression node, ColumnInfo typeHint)
        {
            // 1. 收集链：外层 → 内层，到根为止。
            List<MethodCallExpression> chain = new List<MethodCallExpression>();
            Expression cursor = node;
            bool rooted = false;
            while (cursor is MethodCallExpression)
            {
                MethodCallExpression call = (MethodCallExpression)cursor;
                chain.Add(call);
                if (SameGenericMethod(call.Method, CaseMethod) || IsSearchedCaseRoot(call.Method))
                {
                    rooted = true;
                    break;
                }

                cursor = call.Object;
            }

            if (!rooted)
            {
                throw new NotSupportedException(
                    "无法解析 CASE 链：链的根必须是 Sql.Case(操作数) 或 Sql.CaseWhen(条件, 结果)。"
                    + "请确认链完整（如 Sql.CaseWhen(条件, 值).Else(值).End()）。",
                    "CASE",
                    _dialectName,
                    null);
            }

            MethodCallExpression root = chain[chain.Count - 1];
            bool simpleForm = SameGenericMethod(root.Method, CaseMethod);

            // 2. 根：简单式先翻操作数（并记住它的列信息，供 WHEN 的值位定参数类型）；
            //    搜索式翻首个条件 + 结果。
            CaseNode caseNode = new CaseNode();
            ColumnInfo operandInfo = null;

            if (simpleForm)
            {
                operandInfo = TryResolveColumn(root.Arguments[0]);
                SqlNodeBase operand = Visit(root.Arguments[0], operandInfo);
                GuardSimpleCaseOperand(operand, root.Arguments[0]);
                caseNode.Operand = operand;
            }
            else
            {
                // V40：条件位**不再**拦子查询。原先那条「条件位出现子查询即抛」的守卫已整条退役 ——
                // 「CASE WHEN EXISTS (…)」等 5 种形态在五方言全部合法（SQL Server 官方示例即此写法；
                // Oracle 的 exists_condition 本身就是 condition 的一种），
                // 唯一真正不可移植的「裸标量子查询当条件」在 C# 里构造不出来（CaseWhen 首参是 bool）
                // ⇒ 保护由编译期 CS1503 承担，比运行期守卫更早更硬。
                caseNode.Whens.Add(new CaseWhen(
                    VisitAsPredicate(root.Arguments[0], null),
                    VisitAsValue(root.Arguments[1], typeHint)));
            }

            // 3. 外层：由内向外依次追加（列表是外层优先，故倒序消费）。
            for (int i = chain.Count - 2; i >= 0; i--)
            {
                MethodCallExpression call = chain[i];

                if (call.Method.Name == "End")
                {
                    continue;   // 终端：定型用，不产生节点。
                }

                if (call.Method.Name == "When")
                {
                    if (simpleForm)
                    {
                        SqlNodeBase value = Visit(call.Arguments[0], operandInfo);
                        GuardSimpleCaseValue(value, call.Arguments[0]);
                        caseNode.Whens.Add(new CaseWhen(value, VisitAsValue(call.Arguments[1], typeHint)));
                    }
                    else
                    {
                        // 同上：每个 When 的条件位都放行子查询。
                        caseNode.Whens.Add(new CaseWhen(
                            VisitAsPredicate(call.Arguments[0], null),
                            VisitAsValue(call.Arguments[1], typeHint)));
                    }

                    continue;
                }

                if (call.Method.Name == "Else")
                {
                    caseNode.Else = VisitAsValue(call.Arguments[0], typeHint);
                    continue;
                }

                throw new NotSupportedException(
                    "CASE 链里不支持的方法 " + call.Method.Name + "()。只支持 When / Else / End。",
                    "CASE",
                    _dialectName,
                    null);
            }

            return caseNode;
        }

        /// <summary>
        /// 混用守卫之一（V39 §2.3 手段②）：<b>简单式</b>的 WHEN 实参只能是「与操作数同类型的值」。
        /// <para>
        /// 编译期已挡住绝大部分混用（<c>bool</c> 实参塞不进 <c>When(T, object)</c>），
        /// 只剩两个漏网口：① 操作数本身是 <c>bool</c>（<c>T = bool</c>，条件恰好可转）；
        /// ② 显式 <c>Sql.Case((object)col)</c>（<c>T = object</c>）。两者都靠节点形态兜底：
        /// WHEN 的实参翻出来是<b>比较/逻辑节点</b> ⇒ 必然是条件混进来了，构建期否决。
        /// </para>
        /// </summary>
        private void GuardSimpleCaseValue(SqlNodeBase value, Expression valueExpression)
        {
            if (!LooksLikePredicate(value))
            {
                return;
            }

            throw new NotSupportedException(
                "CASE 简单式（Sql.Case(操作数)）的 When 实参只能是「与操作数同类型的值」，不能是条件"
                + "（检测到条件形态：" + valueExpression + "）。"
                + "两条出路：① 要按条件分支 ⇒ 改用搜索式 Sql.CaseWhen(条件, 结果)。"
                + "② 要匹配布尔列的值（如 Sql.Case(x.Flag).When(true, …)）⇒ 条件形态不会被误判，"
                + "本条只拦比较/逻辑表达式。",
                "CASE",
                _dialectName,
                null);
        }

        /// <summary>
        /// 混用守卫之二（V39 §2.3）：简单式的<b>操作数</b>本身也不该是条件形态。
        /// <para>
        /// 与 <see cref="GuardSimpleCaseValue"/> 同源：<c>Sql.Case(操作数)</c> 的 <c>T</c> 由实参推断，
        /// <c>Sql.Case(x.A &gt; 1)</c> 会得到 <c>T = bool</c>，语义上等价于「拿布尔结果去等值匹配」——
        /// 在 SQL Server 上（无布尔类型）直接非法，在其他库上也极易被误读成搜索式。
        /// </para>
        /// </summary>
        private void GuardSimpleCaseOperand(SqlNodeBase operand, Expression operandExpression)
        {
            if (!LooksLikePredicate(operand))
            {
                return;
            }

            throw new NotSupportedException(
                "CASE 简单式的操作数应当是列或值，不能是条件（检测到条件形态：" + operandExpression + "）。"
                + "要按条件分支 ⇒ 改用搜索式 Sql.CaseWhen(条件, 结果)。",
                "CASE",
                _dialectName,
                null);
        }

        /// <summary>
        /// 值位（<c>SELECT</c> 投影）<b>不接受谓词节点</b>（N2）。
        /// <para>
        /// <b>问题</b>：<c>Select(x =&gt; …Any())</c> / <c>Select(x =&gt; x.Qty &gt; 5)</c> 会渲染成
        /// <c>SELECT EXISTS (…) FROM …</c> / <c>SELECT ([qty] &gt; @p0) FROM …</c>。
        /// PostgreSQL / MySQL 接受（它们有 boolean 值类型），但 <b>SQL Server / Oracle 没有布尔值类型</b>
        /// —— 这两家在<b>运行期</b>报语法错，而 SQL 文本看起来完全正常。本库按
        /// 「同一份代码换库不该炸」统一在<b>构建期</b>否决，不按方言放行（放行只会把错误推到生产）。
        /// </para>
        /// <para>
        /// <b>为什么只查顶层、不递归</b>：<c>Sql.CaseWhen(x.Qty &gt; 5, 1).Else(0)</c> 的谓词在
        /// <c>CaseNode</c> 内部，而它是<b>合法且推荐</b>的写法（既跨库可移植，又明确表达了布尔→整数）。
        /// 递归会把这条正路一起拦掉。所以判据只看「这个投影项<b>整体</b>是不是一个谓词」。
        /// </para>
        /// <para>
        /// <b>为什么不会误伤布尔列</b>：<c>Select(x =&gt; x.Flag)</c> 的节点是 <c>ColumnNode</c>、
        /// <c>Select(x =&gt; !x.Flag)</c> 是 <c>BooleanValueNode</c>（值位布尔列取反的方言写法），
        /// 两者都不在 <see cref="LooksLikePredicate"/> 的形态集里 —— 布尔列本来就在值位受支持。
        /// </para>
        /// </summary>
        /// <param name="node">已翻译好的投影项节点。</param>
        /// <param name="memberName">对象形态下的成员名；单值投影传 <c>null</c>（只用于报文）。</param>
        private void EnsureNotPredicateInValuePosition(SqlNodeBase node, string memberName)
        {
            // D224：`Sql.Raw<bool>("片段")` 出现在**值位**同样是「布尔进值位」——
            //   它绕过了 `LooksLikePredicate`（RawNode 文本不可知、形态对不上），只能靠声明类型认。
            //   ⚠️ 判据放在**这里**而不是 `LooksLikePredicate` 内部：那个方法还被 CASE 简单式的
            //   「操作数位 / 值位」两个守卫复用，而 <c>CASE IsActive WHEN 1 …</c> 的操作数位
            //   **本来就允许布尔列**（`Sql.Raw<bool>("IsActive")` 是合法操作数）。
            //   放进 LooksLikePredicate 会让那条正当用法变红（P82 用例当场抓到）。
            RawNode rawValue = node as RawNode;
            bool rawBoolean = rawValue != null && rawValue.ClrType == typeof(bool);

            if (!rawBoolean && !LooksLikePredicate(node))
            {
                return;
            }

            string subject = memberName == null
                ? "投影表达式"
                : "投影成员「" + memberName + "」的值";

            // D224：`Sql.Raw<bool>` 走单独一份报文 —— 它不是「谓词形态」，而是
            //   「用户用泛型实参声明了布尔结果」，出路也不同（片段文本自己转整数）。
            if (rawBoolean)
            {
                throw new NotSupportedException(
                    subject + "是 <b>Sql.Raw&lt;bool&gt;</b> —— 你用泛型实参声明了「这段片段返回布尔值」。"
                    + "它会被原样渲染成 `SELECT (1 = 1)`，而 <b>SQL Server / Oracle 没有布尔值类型</b>，"
                    + "这样的语句在它们那里是**运行期语法错**（PostgreSQL / MySQL 却完全正常）——"
                    + "正是「同一份代码换库就炸」，所以本库在构建期统一否决，不按方言放行。"
                    + "注意：<b>谓词位不受影响</b>，`Where(x => Sql.Raw&lt;bool&gt;(\"...\"))` 照常可用。"
                    + "三条出路：① 片段自己转成整数 —— `Sql.Raw&lt;int&gt;(\"CASE WHEN ... THEN 1 ELSE 0 END\")`"
                    + "（五家都有整数值类型，最推荐）；② 用 `Sql.CaseWhen(条件, 1).Else(0).End()`"
                    + "（条件用普通表达式写，本库负责跨方言）；③ 确实要返回布尔的这一列 ⇒ "
                    + "整条语句走 `db.Ado.SqlQuery` 并自行按方言处理。",
                    "Raw 布尔值位",
                    _dialectName,
                    null);
            }

            throw new NotSupportedException(
                subject + "是一个**谓词**（EXISTS / 比较 / NOT / LIKE / IN / BETWEEN），"
                + "渲染出来会变成 `SELECT EXISTS (…)` 或 `SELECT (a = b)`。"
                + "PostgreSQL / MySQL 接受（它们有 boolean 值类型），但 SQL Server / Oracle "
                + "没有布尔值类型，这样的语句在它们那里是**运行期语法错**；"
                + "本库按「同一份代码换库不该炸」在构建期统一否决，不按方言放行。"
                + "要把布尔结果投影出来，请写成整数或字符串："
                + "`Sql.CaseWhen(<条件>, 1).Else(0).End()`（条件照原样写在 WHEN 里）。",
                "谓词位置",
                _dialectName,
                null);
        }

        /// <summary>
        /// 节点形态是否「像谓词」（比较 / 逻辑 / LIKE / IN / BETWEEN / NOT）。
        /// 用于简单式的两个混用守卫：CASE 简单式的值位与操作数位都不接受谓词形态。
        /// </summary>
        private static bool LooksLikePredicate(SqlNodeBase node)
        {
            BinaryNode binary = node as BinaryNode;
            if (binary != null)
            {
                switch (binary.Operator)
                {
                    case BinaryOperator.Equal:
                    case BinaryOperator.NotEqual:
                    case BinaryOperator.LessThan:
                    case BinaryOperator.LessThanOrEqual:
                    case BinaryOperator.GreaterThan:
                    case BinaryOperator.GreaterThanOrEqual:
                    case BinaryOperator.And:
                    case BinaryOperator.Or:
                    case BinaryOperator.Like:
                    case BinaryOperator.NotLike:
                        return true;
                    default:
                        return false;
                }
            }

            if (node is LikeNode || node is InNode || node is BetweenNode || node is ExistsNode)
            {
                return true;
            }


            UnaryNode unary = node as UnaryNode;
            return unary != null
                && (unary.Operator == UnaryOperator.Not
                    || unary.Operator == UnaryOperator.IsNull
                    || unary.Operator == UnaryOperator.IsNotNull);
        }

        // ─────────────────────────── 窗口函数（主计划 §4.8）───────────────────────────

        /// <summary>
        /// 方法名 → 窗口函数族。窗口函数在五库上名字一致（ANSI SQL），
        /// 不需要经 IFunctionDialect 翻译，直接映射为 <see cref="WindowFunctionKind"/>。
        /// </summary>
        private WindowFunctionKind MapWindowKind(string methodName)
        {
            switch (methodName)
            {
                case "RowNumber": return WindowFunctionKind.RowNumber;
                case "Rank": return WindowFunctionKind.Rank;
                case "DenseRank": return WindowFunctionKind.DenseRank;
                case "Ntile": return WindowFunctionKind.Ntile;
                case "Sum": return WindowFunctionKind.Sum;
                case "Avg": return WindowFunctionKind.Average;
                case "Count": return WindowFunctionKind.Count;
                case "Min": return WindowFunctionKind.Min;
                case "Max": return WindowFunctionKind.Max;
                case "Lag": return WindowFunctionKind.Lag;
                case "Lead": return WindowFunctionKind.Lead;
                case "FirstValue": return WindowFunctionKind.FirstValue;
                case "LastValue": return WindowFunctionKind.LastValue;
                case "NthValue": return WindowFunctionKind.NthValue;
                case "PercentRank": return WindowFunctionKind.PercentRank;
                case "CumeDist": return WindowFunctionKind.CumeDist;
                default:
                    throw new NotSupportedException(
                        "未识别的 Sql.Window 方法 " + methodName + "。",
                        "窗口函数",
                        _dialectName,
                        null);
            }
        }

        /// <summary>
        /// 解析 <c>Sql.Window.Xxx(...)</c> 调用 → <see cref="WindowNode"/>。
        /// <para>
        /// 参数布局（重载从右往左省略，frame 恒在最右）：
        /// 编号/分布类 [partitionBy, orderBy, frame?]；
        /// 聚合类 [col, partitionBy, orderBy, frame?]（另有仅 col 的全局重载）；
        /// Count [partitionBy, orderBy, frame?]（COUNT(*)）；
        /// Lag/Lead [col, offset, default, partitionBy, orderBy, frame?]；
        /// FirstValue/LastValue [col, partitionBy, orderBy, frame?]；
        /// NthValue [col, n, partitionBy, orderBy, frame?]。
        /// </para>
        /// </summary>
        private SqlNodeBase BuildWindow(MethodCallExpression node)
        {
            WindowFunctionKind kind = MapWindowKind(node.Method.Name);
            WindowNode window = new WindowNode(kind);

            int argCount = node.Arguments.Count;

            // 1. frame：若最后一个实参能解析成 frame，则是最右的 frame 参数。
            int frameIndex = -1;
            if (argCount > 0)
            {
                Expression lastArgument = node.Arguments[argCount - 1];
                WindowFrameSpec frame = TryParseFrame(lastArgument);
                if (frame != null)
                {
                    window.Frame = frame;
                    frameIndex = argCount - 1;
                }
                else if (lastArgument.Type == typeof(SqlFrame))
                {
                    // ★ 静默丢弃是这里最危险的失败模式：帧写错时 SQL 照样生成，
                    //   只是 OVER 里少了 frame 子句 —— 结果从"移动窗口"变成"整分区"，
                    //   数字不对但没有任何报错（写探针时就撞到过）。
                    //   判据用「实参静态类型是 SqlFrame」：正常调用里只有 frame 参数是这个类型，
                    //   不会误伤 orderBy 之类的普通实参。
                    throw new NotSupportedException(
                        "无法识别这个 window frame 写法："
                        + "请用 Sql.Frame.* / Sql.Frame.Rows.* / Sql.Frame.Range.* / Sql.Frame.Groups.* "
                        + "在查询里<b>直接写出</b>（如 Sql.Frame.Preceding(1).To(Sql.Frame.CurrentRow)）。"
                        + "把 frame 先存进局部变量再传进来是不行的 —— 它是表达式树标记，"
                        + "翻译器只能识别内联写法；否则只能得到一个「没有 frame」的窗口（不报错、结果却不同）。",
                        "窗口帧",
                        _dialectName,
                        null);
                }
            }

            // 2. 去掉 frame 后的有效实参数。
            int last = frameIndex >= 0 ? frameIndex - 1 : argCount - 1;

            // 3. 按函数族解析函数实参 + OVER 子句。
            switch (kind)
            {
                case WindowFunctionKind.RowNumber:
                case WindowFunctionKind.Rank:
                case WindowFunctionKind.DenseRank:
                case WindowFunctionKind.PercentRank:
                case WindowFunctionKind.CumeDist:
                    // [partitionBy, orderBy]
                    TranslateOverClause(window, node.Arguments, 0, last);
                    break;

                case WindowFunctionKind.Ntile:
                    // [n, partitionBy, orderBy]；n 是语法位置（桶数），用字面量不参数化。
                    window.Arguments.Add(new LiteralNode(Evaluate(node.Arguments[0])));
                    TranslateOverClause(window, node.Arguments, 1, last);
                    break;

                case WindowFunctionKind.Sum:
                case WindowFunctionKind.Average:
                case WindowFunctionKind.Min:
                case WindowFunctionKind.Max:
                case WindowFunctionKind.FirstValue:
                case WindowFunctionKind.LastValue:
                    // [col, partitionBy, orderBy] 或 [col]（全局）
                    window.Arguments.Add(Visit(node.Arguments[0], null));
                    TranslateOverClause(window, node.Arguments, 1, last);
                    break;

                case WindowFunctionKind.Count:
                    // [partitionBy, orderBy]（COUNT(*) 无 col）
                    TranslateOverClause(window, node.Arguments, 0, last);
                    break;

                case WindowFunctionKind.Lag:
                case WindowFunctionKind.Lead:
                    // [col, offset, default, partitionBy, orderBy]
                    window.Arguments.Add(Visit(node.Arguments[0], null));
                    window.Arguments.Add(Visit(node.Arguments[1], null));
                    window.Arguments.Add(Visit(node.Arguments[2], null));
                    TranslateOverClause(window, node.Arguments, 3, last);
                    break;

                case WindowFunctionKind.NthValue:
                    // [col, n, partitionBy, orderBy]；n 是语法位置（第 N 个），用字面量不参数化。
                    window.Arguments.Add(Visit(node.Arguments[0], null));
                    window.Arguments.Add(new LiteralNode(Evaluate(node.Arguments[1])));
                    TranslateOverClause(window, node.Arguments, 2, last);
                    break;

                default:
                    throw new NotSupportedException(
                        "窗口函数族 " + kind + " 未实现参数解析。",
                        "窗口函数",
                        _dialectName,
                        null);
            }

            ValidateWindowFrame(window);

            return window;
        }

        /// <summary>
        /// <b>window frame 的构建期门禁</b>：方言不支持就当场抛，绝不"换个等价写法"。
        /// <para>
        /// <b>为什么不能降级</b>（这是本项目最容易被误解的一处）：三种帧不是同一件事的不同写法。
        /// 数据 <c>10, 20, 20, 30</c> 上，<c>ROWS UNBOUNDED PRECEDING … CURRENT ROW</c> 得 10/30/50/80，
        /// <c>RANGE</c> 同款得 10/<b>50</b>/<b>50</b>/80。把 RANGE 悄悄渲染成 ROWS，
        /// 结果是「SQL 跑得通、数字变了」—— 比报错恶劣得多。
        /// </para>
        /// <para>
        /// 三条规则（依据五库实测，见 <c>DialectCapabilities</c> 对应能力位）：
        /// <list type="number">
        /// <item><c>GROUPS</c>：SQL Server（语法错）、MySQL（"doesn't yet support 'GROUPS'"）不支持；</item>
        /// <item><c>RANGE</c> 带偏移（<c>n PRECEDING/FOLLOWING</c>）：SQL Server 不支持
        /// （官方 "RANGE is only supported with UNBOUNDED and CURRENT ROW …"）；</item>
        /// <item><c>RANGE</c> 没有 ORDER BY：五家都不成立（没有排序就没有"值范围"）——
        /// 这条与方言无关，属于语法本身的要求。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="window">已解析完 OVER 子句的窗口节点。</param>
        private void ValidateWindowFrame(WindowNode window)
        {
            WindowFrameSpec frame = window.Frame;
            if (frame == null)
            {
                return;
            }

            DialectCapabilities capabilities = _dialect.Capabilities;

            if (frame.Exclude != WindowFrameExclusion.None && !capabilities.SupportsWindowFrameExclude)
            {
                throw new NotSupportedException(
                    "方言 " + _dialectName + " 不支持窗口帧的 EXCLUDE 子句（当前用的排除形态：" + frame.Exclude + "）。"
                    + "SQL Server 报 \"Incorrect syntax near 'EXCLUDE'\"、"
                    + "MySQL 报 \"This version of MySQL doesn't yet support 'EXCLUDE'\" —— 四种形态一个都不认"
                    + "（含语义为空操作的 NO OTHERS，它照样是方言专有语法）。"
                    + "可用替代：① 去掉 EXCLUDE，改在应用层减去当前行/并列行；"
                    + "② 换 PostgreSQL / Oracle / SQLite 执行这条查询。",
                    "窗口帧 EXCLUDE 子句",
                    _dialectName,
                    null);
            }

            if (frame.Kind == WindowFrameKind.Groups && !capabilities.SupportsWindowGroupsFrame)
            {
                throw new NotSupportedException(
                    "方言 " + _dialectName + " 不支持 GROUPS 帧。"
                    + "GROUPS 按「并列组」偏移（1 PRECEDING = 上一个值相等的组，而不是上一行），"
                    + "SQL Server 直接语法错、MySQL 报 \"doesn't yet support 'GROUPS'\"。"
                    + "可用替代：① 改用 ROWS 帧（语义不同：并列值逐行算，不整组进出）；"
                    + "② 改用 RANGE 帧（按值范围，四家支持）；③ 换方言执行这条查询。",
                    "窗口 GROUPS 帧",
                    _dialectName,
                    null);
            }

            if (frame.Kind != WindowFrameKind.Range)
            {
                return;
            }

            if (window.OrderBy.Count == 0)
            {
                throw new NotSupportedException(
                    "RANGE 帧必须带 ORDER BY。"
                    + "RANGE 的语义是「按排序值取范围」（CURRENT ROW = 当前值的所有并列行），"
                    + "没有排序就没有值域可算 —— 五家数据库都会直接拒绝这条 SQL。",
                    "窗口 RANGE 帧",
                    _dialectName,
                    null);
            }

            bool hasOffset = (frame.Start != null && frame.Start.Offset != null)
                || (frame.End != null && frame.End.Offset != null);

            // 带偏移的 RANGE 只能有一个排序键：偏移是「值的差」（当前值 ± n），
            // 多个排序键时"值域"根本没有定义。PG / Oracle / MySQL 都会拒绝这条 SQL（实测文档口径一致），
            // SQL Server 更早一步（它连偏移都不支持，上面的能力位已经拦下）。
            if (hasOffset && window.OrderBy.Count != 1)
            {
                throw new NotSupportedException(
                    "RANGE 带偏移要求 ORDER BY 恰好一个键（当前 " + window.OrderBy.Count + " 个）。"
                    + "RANGE 的偏移是「排序值的差」（当前值 ± n），多个排序键时值域无从定义，"
                    + "PostgreSQL / Oracle / MySQL 都会直接拒绝这条 SQL。"
                    + "两条出路：① 只按一个数值或时间列排序（时间列可配 INTERVAL 语义表达「近 N 天」）；"
                    + "② 改用 ROWS 帧 —— 它按物理行偏移，允许多键排序，但语义不同（不按值域）。",
                    "窗口 RANGE 帧（带偏移）",
                    _dialectName,
                    null);
            }

            if (hasOffset && !capabilities.SupportsWindowRangeFrameOffset)
            {
                throw new NotSupportedException(
                    "方言 " + _dialectName + " 不支持带偏移的 RANGE 帧（如 RANGE BETWEEN 1 PRECEDING AND CURRENT ROW）。"
                    + "它的 RANGE 只接受 UNBOUNDED / CURRENT ROW 两种边界"
                    + "（官方原文：RANGE is only supported with UNBOUNDED and CURRENT ROW window frame delimiters）。"
                    + "可用替代：① 写成 RANGE 无偏移形态（Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow)）；"
                    + "② 改用 ROWS 帧（按物理行，语义不同，别混用）。",
                    "窗口 RANGE 帧（带偏移）",
                    _dialectName,
                    null);
            }
        }

        /// <summary>
        /// 解析 OVER 子句里的 partitionBy + orderBy 两个表达式（位置从 <paramref name="start"/> 起，
        /// 至 <paramref name="last"/> 止；可能只有 partitionBy、或 partitionBy+orderBy、或都缺省）。
        /// partitionBy/orderBy 是<b>列引用表达式</b>（直接引用外层 lambda 参数，如 <c>x.CustomerId</c>），
        /// 不是 lambda——参数类型为 object，装箱由 <see cref="VisitConvert"/> 透明消解。
        /// </summary>
        private void TranslateOverClause(
            WindowNode window,
            System.Collections.ObjectModel.ReadOnlyCollection<Expression> arguments,
            int start,
            int last)
        {
            // 位置 [start] 是 partitionBy（若存在且非 null）。
            if (start <= last)
            {
                if (!IsNullConstant(arguments[start]))
                {
                    AddPartitionKeys(window, arguments[start]);
                }

                // 位置 [start+1] 是 orderBy（若存在且非 null）。
                if (start + 1 <= last)
                {
                    if (!IsNullConstant(arguments[start + 1]))
                    {
                        AddOrderKeys(window, arguments[start + 1]);
                    }
                }
            }
        }

        /// <summary>
        /// 追加 PARTITION BY 键：单列（<c>x.CustomerId</c>）或多列匿名类型（<c>new { x.A, x.B }</c>）。
        /// 分区键无方向。
        /// </summary>
        private void AddPartitionKeys(WindowNode window, Expression argument)
        {
            Expression expr = StripConvert(argument);

            // 多列：匿名类型 new { x.A, x.B } 在表达式树里是 NewExpression（Members 非空）。
            NewExpression newExpr = expr as NewExpression;
            if (newExpr != null && newExpr.Members != null && newExpr.Members.Count > 0)
            {
                for (int i = 0; i < newExpr.Arguments.Count; i++)
                {
                    window.PartitionBy.Add(Visit(newExpr.Arguments[i], null));
                }

                return;
            }

            window.PartitionBy.Add(Visit(expr, null));
        }

        /// <summary>
        /// 追加 ORDER BY 键：单列（<c>x.Amount</c> / <c>x.Amount.Desc()</c>）或多列容器
        /// （匿名类型 <c>new { A = x.A.Desc(), B = x.B }</c>，或数组 <c>new object[]{ … }</c> —— V36 定版容器）。
        /// 方向由 <c>.Desc()</c>/<c>.Asc()</c> 标记，NULL 排位由标记的第二个实参给出
        /// （<c>.Desc(NullPosition.Last)</c>）。
        /// </summary>
        private void AddOrderKeys(WindowNode window, Expression argument)
        {
            Expression expr = StripConvert(argument);

            // 多列容器：匿名类型 → NewExpression（Members 非空）；数组 → NewArrayInit。
            // 两者的元素语义完全相同 ⇒ 取出元素列表后走同一段展开，
            // 避免两份复制体各自漂移（复制体正是漏堵的温床）。
            IList<Expression> elements = null;

            NewExpression newExpr = expr as NewExpression;
            if (newExpr != null && newExpr.Members != null && newExpr.Members.Count > 0)
            {
                elements = newExpr.Arguments;
            }
            else
            {
                NewArrayExpression arrayExpr = expr as NewArrayExpression;
                if (arrayExpr != null && arrayExpr.NodeType == ExpressionType.NewArrayInit)
                {
                    elements = arrayExpr.Expressions;
                }
            }

            if (elements != null)
            {
                for (int i = 0; i < elements.Count; i++)
                {
                    Expression inner;
                    bool descending;
                    NullPosition nullPosition;
                    if (TryGetSortDirection(elements[i], out inner, out descending, out nullPosition))
                    {
                        window.OrderBy.Add(NewSortItem(BuildSortKeyNode(inner), SortKeyType(inner), descending, nullPosition));
                    }
                    else
                    {
                        window.OrderBy.Add(NewSortItem(BuildSortKeyNode(elements[i]), SortKeyType(elements[i]), false, NullPosition.Default));
                    }
                }

                return;
            }

            Expression singleInner;
            bool singleDescending;
            NullPosition singleNullPosition;
            if (TryGetSortDirection(expr, out singleInner, out singleDescending, out singleNullPosition))
            {
                window.OrderBy.Add(NewSortItem(BuildSortKeyNode(singleInner), SortKeyType(singleInner), singleDescending, singleNullPosition));
            }
            else
            {
                window.OrderBy.Add(NewSortItem(BuildSortKeyNode(expr), SortKeyType(expr), false, NullPosition.Default));
            }
        }

        /// <summary>
        /// 把查询级排序键翻译成若干 <see cref="OrderByItem"/> 并<b>追加</b>到 <paramref name="target"/>
        /// （V36 定版：键一律按<b>编译期数组字面量</b>给出，方向与 NULL 排位由元素上的
        /// <c>.Asc()</c> / <c>.Desc(…)</c> 标记给）。
        /// <para>
        /// <b>W32</b>：查询级 <c>ORDER BY</c> 原先走通用表达式管道，于是 <c>x.Col</c> 能翻、
        /// 而 <c>x.Col.Desc()</c> 直接抛「不支持的方法调用 Desc()」—— 方向标记只有窗口的
        /// <c>OVER(ORDER BY …)</c> 认得。<b>V36</b> 起方向<b>只有</b>标记一个来源
        /// （<c>OrderByDescending</c> 已退役）⇒ 原「方向矛盾」门禁失去前提，一并退役。
        /// </para>
        /// <para>
        /// <b>为什么返回 void 而不是单个 <see cref="OrderByItem"/></b>：一个数组含 N 个键，
        /// 必须落成 N 个 <see cref="OrderByItem"/>（模型是「一项一键」）。调用方沿用同一个
        /// <c>List.Add</c> 语义 ⇒ 「连调 OrderBy = 拼接」自动成立。
        /// </para>
        /// </summary>
        /// <param name="lambda">排序键 lambda（体须是 <c>new object[]{ … }</c>）。</param>
        /// <param name="target">落地列表（通常是 SELECT 节点的 OrderBy 列表）。</param>
        /// <param name="operation">算子名，仅用于报错定位。</param>
        internal void TranslateOrderByItems(LambdaExpression lambda, IList<OrderByItem> target, string operation)
        {
            if (lambda == null)
            {
                throw new ArgumentNullException("lambda");
            }

            if (target == null)
            {
                throw new ArgumentNullException("target");
            }

            TranslateOrderKeyArray(lambda.Body, target, operation, "x => new object[]{ x.A, x.B.Desc() }");
        }

        /// <summary>
        /// 翻译<b>单个排序键</b>（D181）：查询级 <c>ORDER BY</c> 与窗口 <c>OVER(ORDER BY …)</c> 共用。
        /// <para>
        /// <b>两条规范化，都只在「键不是裸列」时生效</b>：
        /// </para>
        /// <list type="number">
        /// <item><b>布尔键 → <c>CASE WHEN … THEN 1 ELSE 0 END</c></b>：
        /// <c>ORDER BY qty &gt; 100</c> 在 SQL Server（<c>Incorrect syntax near '&gt;'</c>）与
        /// Oracle（<c>ORA-00933</c>）都非法 —— 它们没有布尔类型，真库实测如此；
        /// 而 PG / MySQL / SQLite 能跑。按本库「五方言同一语义」的口径规范成 CASE。
        /// <b>NULL 谓词按 false 处理</b>（<c>CASE WHEN UNKNOWN</c> 落 ELSE），
        /// 与 PG 原生「NULL 排最后」不同 —— 这是为了让五家一致，已写进公开注释。
        /// </item>
        /// <item><b>结果列别名 → 投影表达式</b>：见 <see cref="ResultColumnExpansion"/>。</item>
        /// </list>
        /// <para>
        /// 裸列键<b>一律保持原样</b>：<c>ORDER BY [qty]</c> / <c>ORDER BY [qty] DESC</c> 在五家都合法，
        /// 且老 SQL 逐字不变（Golden 与既有真库用例不受影响）。
        /// </para>
        /// </summary>
        /// <param name="keyExpr">单个排序键表达式（已剥 <c>.Desc()/.Asc()</c> 标记）。</param>
        private SqlNodeBase BuildSortKeyNode(Expression keyExpr)
        {
            // ★ 先剥装箱：键一律写成 `new object[]{ … }`，元素在表达式树里是 `Convert(实际值 → object)`
            //   —— 不剥就看不出它其实是 bool（`keyExpr.Type` 是 `object`），布尔规范化会整个失效。
            Expression body = StripConvert(keyExpr);
            bool bare = IsBareColumnReference(body);
            bool boolean = IsBooleanType(body.Type);

            // 只有复合键才展开别名：裸键要保留「引用结果列别名」的形态（DISTINCT 场景尤其需要）。
            bool savedExpand = _expandResultColumns;
            _expandResultColumns = !bare;

            SqlNodeBase node;
            try
            {
                // 布尔键要按**谓词位**翻译：`x.Flag1 && x.Flag2` 在值位会译成 `a AND b`，
                // 而它马上要进 `CASE WHEN …`，那儿需要的是谓词形态（裸布尔列 ⇒ `col = @p0`）。
                node = boolean && !bare
                    ? VisitAsPredicate(body, null)
                    : Visit(body, null);
            }
            finally
            {
                _expandResultColumns = savedExpand;
            }

            if (bare || !boolean)
            {
                return node;
            }

            // 布尔排序键的五方言统一形态。1 / 0 是**结构常量**（布尔序的编码），不是数据值，
            // 故用 LiteralNode 而不是参数 —— 与 D175 的 `AVG * 1.0` 同一处理，参数个数不变。
            CaseNode sortKey = new CaseNode();
            sortKey.Whens.Add(new CaseWhen(node, new LiteralNode(1)));
            sortKey.Else = new LiteralNode(0);
            return sortKey;
        }

        /// <summary>
        /// 排序键是否是<b>裸列引用</b>（<c>r.Col</c> / <c>x.Col</c>，剥掉装箱转换后是「参数.成员」）。
        /// <para>
        /// 只有这种形态能安全地保持「引用 SELECT 别名」：SQL 标准允许输出列名<b>独立成项</b>
        /// 出现在 <c>ORDER BY</c> 里，但<b>不允许它参与表达式</b>
        /// （PostgreSQL 明文如此，实测 PG 报 <c>42703</c>、SQL Server 报无效列名）。
        /// </para>
        /// </summary>
        private static bool IsBareColumnReference(Expression keyExpr)
        {
            MemberExpression member = StripConvert(keyExpr) as MemberExpression;
            return member != null && member.Expression is ParameterExpression;
        }

        /// <summary>
        /// 建一个排序项，并按 <b>C# 的 <c>Comparer&lt;T&gt;.Default</c> 语义</b>归一默认排位（D188）。
        /// <para>
        /// <b>问题</b>：<c>ORDER BY col</c> 的 NULL 位置是方言默认 —— SQL Server / MySQL / SQLite
        /// 把 NULL 当最小值（升序在最前，与 C# 一致），<b>PostgreSQL / Oracle 当最大值</b>（升序在最后）。
        /// 同一句 <c>OrderBy</c> 于是给出不同行序，分页下表现为漏行/重行，且无任何异常。
        /// </para>
        /// <para>
        /// <b>做法</b>：只在「方言把 NULL 当最大值」且「排序键是<b>可空 CLR 类型</b>」
        /// 且「用户没显式指定排位」时补 <c>NULLS FIRST</c>（升序）/ <c>NULLS LAST</c>（降序）。
        /// 另三家<b>一个字节都不改</b>（它们的默认已经与 C# 一致），既有金样不受影响。
        /// </para>
        /// <para>
        /// <b>可空判据用 CLR 类型而不是元数据</b>：<c>string</c> / <c>byte[]</c> / <c>int?</c> 在 C# 里
        /// 本来就可以是 null，而 <c>[Column(IsNullable)]</c> 只是模型注解 —— 用户没标不代表列里没有 NULL。
        /// </para>
        /// </summary>
        /// <param name="key">已翻译好的排序键。</param>
        /// <param name="keyType">该键的 CLR 类型（取自表达式本身，不是 <c>.Desc()</c> 的 <c>object</c> 包装）。</param>
        /// <param name="descending">是否降序。</param>
        /// <param name="position">用户显式指定的排位（可为 <see cref="NullPosition.Default"/>）。</param>
        private OrderByItem NewSortItem(SqlNodeBase key, Type keyType, bool descending, NullPosition position)
        {
            NullPosition effective = position;

            if (effective == NullPosition.Default
                && _dialect != null
                && _dialect.Capabilities != null
                && !_dialect.Capabilities.NullsSortAsSmallest
                && IsNullableClrType(keyType))
            {
                effective = descending ? NullPosition.Last : NullPosition.First;
            }

            return new OrderByItem(key, descending, effective);
        }

        /// <summary>
        /// 取排序键的<b>真实</b> CLR 类型：数组字面量会把元素装箱成 <c>object</c>
        /// （<c>new object[]{ x.Id }</c> 的元素是 <c>Convert(x.Id, object)</c>），
        /// 直接读 <c>Expression.Type</c> 会得到 <c>object</c> —— 那会把每个键都当成「可空」，
        /// 于是连 <c>int</c> 列都补上 <c>NULLS FIRST</c>（实测踩到，金样整片变红）。
        /// </summary>
        private static Type SortKeyType(Expression expression)
        {
            return StripConvert(expression).Type;
        }

        /// <summary>该 CLR 类型是否可能为 null（引用类型，或 <see cref="Nullable{T}"/>）。</summary>
        private static bool IsNullableClrType(Type type)
        {
            if (type == null)
            {
                return false;
            }

            if (Nullable.GetUnderlyingType(type) != null)
            {
                return true;
            }

            return !type.IsValueType;
        }

        /// <summary>
        /// 从<b>编译期数组字面量</b>解析排序键并追加到 <paramref name="target"/>。
        /// <para>
        /// <b>为什么抽出来共用</b>：查询级 <c>OrderBy</c>（<b>lambda 体</b>）与
        /// <c>Sql.StringAgg</c> 的排序位（<b>值参</b>）是<b>同一种形态</b> —— 都是
        /// <c>new object[]{ … }</c> 字面量、元素可带 <c>.Asc()/.Desc(…)</c> 标记。
        /// 共用一份解析可避免复制体各自漂移（复制体正是漏堵的温床）。
        /// 唯一差异是报错文案里的「怎么写」示例，故由 <paramref name="example"/> 参数化。
        /// </para>
        /// </summary>
        /// <param name="arrayBody">待解析的表达式（期望是 <c>NewArrayInit</c>）。</param>
        /// <param name="target">落地列表（追加语义）。</param>
        /// <param name="operation">算子名，仅用于报错定位。</param>
        /// <param name="example">报错文案里的写法示例（如 <c>x => new object[]{ … }</c>）。</param>
        private void TranslateOrderKeyArray(Expression arrayBody, IList<OrderByItem> target, string operation, string example)
        {
            Expression body = StripConvert(arrayBody);

            NewArrayExpression array = body as NewArrayExpression;
            if (array == null || array.NodeType != ExpressionType.NewArrayInit)
            {
                throw new NotSupportedException(
                    operation + " 的排序键必须写成编译期数组字面量，例如 "
                    + example + "。"
                    + "两条出路：① 按数组字面量写（元素是列，或带 .Asc()/.Desc(…) 标记的列）；"
                    + "② 若要按运行期才确定的表达式排（如先算好的变量），那就不是「一个 SQL」，"
                    + "请在调用处直接把它展开成字面量元素。",
                    FeatureOrderByShape,
                    _dialectName,
                    null);
            }

            if (array.Expressions.Count == 0)
            {
                throw new NotSupportedException(
                    operation + " 的排序键数组不能为空：空数组不产生任何 ORDER BY 键。"
                    + "要么给出至少一个键，要么把这次调用整个去掉。",
                    FeatureOrderByShape,
                    _dialectName,
                    null);
            }

            for (int i = 0; i < array.Expressions.Count; i++)
            {
                Expression element = array.Expressions[i];

                Expression inner;
                bool descending;
                NullPosition nullPosition;
                OrderByItem item;
                if (TryGetSortDirection(element, out inner, out descending, out nullPosition))
                {
                    item = NewSortItem(BuildSortKeyNode(inner), SortKeyType(inner), descending, nullPosition);
                }
                else
                {
                    item = NewSortItem(BuildSortKeyNode(element), SortKeyType(element), false, NullPosition.Default);
                }

                // ★ 键级幂等去重：OrderBy 是追加语义，同一 builder 重复调用同一列会拼成
                //   ORDER BY id, id —— SQL Server 拒绝「ORDER BY 列表里同一列出现多次」，
                //   而 PG / MySQL / Oracle 全容忍，同一段代码换库才炸。这里对「与已有项
                //   结构等价」的新键直接跳过（结构等价 ⇒ 渲染产物逐字节相同 ⇒ 去重无损）。
                bool duplicated = false;
                for (int k = 0; k < target.Count; k++)
                {
                    if (SqlNodeEquality.Equivalent(target[k], item))
                    {
                        duplicated = true;
                        break;
                    }
                }

                if (!duplicated)
                {
                    target.Add(item);
                }
            }
        }

        /// <summary>
        /// 识别 <c>.Desc(…)</c> / <c>.Asc(…)</c> 排序标记（<see cref="SqlExpressionExtensions"/>）。
        /// 命中返回 true，并给出内层表达式、方向、以及 NULL 排位；否则 false。
        /// <para>
        /// <b>W32</b>：原先只读 <c>Arguments[0]</c>，于是 <c>x.Col.Desc(NullPosition.Last)</c> 与
        /// <c>x.Col.Desc()</c> 的渲染结果逐字节相同 —— NULL 排位被静默吞掉。现在读实参 1。
        /// </para>
        /// </summary>
        private bool TryGetSortDirection(
            Expression expr, out Expression inner, out bool descending, out NullPosition nullPosition)
        {
            MethodCallExpression call = StripConvert(expr) as MethodCallExpression;
            if (call != null
                && call.Method.DeclaringType == typeof(SqlExpressionExtensions)
                && (call.Method.Name == "Desc" || call.Method.Name == "Asc"))
            {
                inner = call.Arguments[0];
                descending = call.Method.Name == "Desc";
                nullPosition = ReadNullPosition(call);
                return true;
            }

            inner = null;
            descending = false;
            nullPosition = NullPosition.Default;

            return false;
        }

        /// <summary>
        /// 读排序标记的第二个实参（NULL 排位）。无参重载 → <see cref="NullPosition.Default"/>。
        /// 非编译期常量一律构建期否决：SQL 形状不得由运行期才确定的值决定。
        /// </summary>
        private NullPosition ReadNullPosition(MethodCallExpression call)
        {
            if (call.Arguments.Count < 2)
            {
                return NullPosition.Default;
            }

            ConstantExpression constant = StripConvert(call.Arguments[1]) as ConstantExpression;
            if (constant == null || !(constant.Value is NullPosition))
            {
                throw new NotSupportedException(
                    "排序的 NULL 排位必须是编译期常量（NullPosition.First / NullPosition.Last）。"
                    + "两条出路：① 直接写字面量 NullPosition.First 或 NullPosition.Last；"
                    + "② 若排位需由运行期决定，那就不是「一个 SQL」，请在外面分两条链分别构造。",
                    FeatureOrderByNullsPosition,
                    _dialectName,
                    null);
            }

            return (NullPosition)constant.Value;
        }

        /// <summary>
        /// 尝试把 frame 实参表达式还原为 <see cref="WindowFrameSpec"/>。不是 frame 形态返回 null。
        /// <para>
        /// <b>帧类型取自「起点那一侧」</b>：<c>Sql.Frame.Range.Preceding(1).To(Sql.Frame.CurrentRow)</c>
        /// 得到 RANGE 帧。终点只贡献边界、不带类型 —— 与 <see cref="SqlFrame.To"/> 的语义保持一致。
        /// </para>
        /// </summary>
        private WindowFrameSpec TryParseFrame(Expression argument)
        {
            Expression expr = StripConvert(argument);

            // 外层可能是排除子句（.ExcludeCurrentRow() / .ExcludeGroup() / …）——
            // 它是「帧之上再挖一层」，所以先剥掉这层、解析里面的帧，再把排除写回去。
            // ★ B11：允许**叠多层的排除**写法，但它们的值必须一致（见 MergeExclusion）。
            WindowFrameExclusion outerExclusion = WindowFrameExclusion.None;
            expr = StripFrameExclusions(expr, ref outerExclusion);

            // start.To(end) → BETWEEN start AND end。
            MethodCallExpression to = expr as MethodCallExpression;
            if (to != null && to.Method.Name == "To" && to.Method.DeclaringType == typeof(SqlFrame))
            {
                // ★ B11：<b>两端都可以带 Exclude*()</b>。此前只在最外层剥，写了
                //   `Sql.Frame.Rows.Preceding(1).ExcludeCurrentRow().To(Sql.Frame.CurrentRow)` 就解析失败，
                //   落到 BuildWindow 的「无法识别这个 window frame 写法」—— 而那句报文让用户
                //   「用 Sql.Frame.* 直接写出」，正是他刚刚做的事，等于指向一条走不通的路。
                WindowFrameExclusion startExclusion = WindowFrameExclusion.None;
                WindowFrameExclusion endExclusion = WindowFrameExclusion.None;

                Expression startExpr = StripFrameExclusions(to.Object, ref startExclusion);
                Expression endExpr = StripFrameExclusions(to.Arguments[0], ref endExclusion);

                // EXCLUDE 是**整帧**的属性（SQL 语法里每个 frame 只能有一个），三处来源合并成一个：
                // 值相同 ⇒ 视为同一条；值不同 ⇒ 构建期抛（绝不挑一个静默丢掉）。
                WindowFrameExclusion exclusion = MergeExclusion(
                    MergeExclusion(outerExclusion, startExclusion), endExclusion);

                WindowFrameKind startKind;
                WindowFrameKind ignoredEndKind;
                WindowFrameBound start = ParseFrameBound(startExpr, out startKind);
                WindowFrameBound end = ParseFrameBound(endExpr, out ignoredEndKind);
                if (start == null || end == null)
                {
                    return null;
                }

                WindowFrameSpec bounded = new WindowFrameSpec(startKind, start, end);
                bounded.Exclude = exclusion;
                return bounded;
            }

            // 单边界：Sql.Frame.Xxx / Sql.Xxx。
            WindowFrameKind singleKind;
            WindowFrameBound single = ParseFrameBound(expr, out singleKind);
            if (single == null)
            {
                return null;
            }

            WindowFrameSpec spec = new WindowFrameSpec(singleKind, single, null);
            spec.Exclude = outerExclusion;
            return spec;
        }

        /// <summary>
        /// 剥掉表达式外层的 <c>.Exclude*()</c> 调用，并把排除值累积到 <paramref name="exclusion"/>。
        /// <para>
        /// <b>为什么是循环</b>：<c>start.ExcludeCurrentRow().ExcludeTies()</c> 这种写法在语义上自相矛盾，
        /// 但语法上成立（每次返回新的 <see cref="SqlFrame"/>）。循环 + 冲突判定能把矛盾形态
        /// 变成构建期的明确报错，而不是「取最外层那个」。
        /// </para>
        /// </summary>
        /// <param name="expression">待剥的表达式。</param>
        /// <param name="exclusion">累积的排除值（进入时可能已有外层累积）。</param>
        /// <returns>去掉排除调用后的表达式。</returns>
        private Expression StripFrameExclusions(Expression expression, ref WindowFrameExclusion exclusion)
        {
            Expression current = expression;

            while (true)
            {
                MethodCallExpression call = current as MethodCallExpression;
                if (call == null || call.Method.DeclaringType != typeof(SqlFrame))
                {
                    return current;
                }

                WindowFrameExclusion peeled;
                if (!TryGetFrameExclusion(call.Method.Name, out peeled))
                {
                    return current;
                }

                exclusion = MergeExclusion(exclusion, peeled);
                current = call.Object;
            }
        }

        /// <summary>
        /// 合并两个排除值：<c>None</c> 是「没写」，写成同一个值视为同一条；<b>不同值 ⇒ 构建期抛</b>。
        /// <para>
        /// <b>为什么不能「后写覆盖」或「取第一个」</b>：SQL 的 <c>EXCLUDE</c> 是整帧一个子句，
        /// 两处不同就是用户在表达两个意图 —— 挑一个执行等于静默改语义（本库铁律不允许）。
        /// </para>
        /// </summary>
        /// <param name="left">已累积的排除值。</param>
        /// <param name="right">新剥出来的排除值。</param>
        /// <returns>合并结果。</returns>
        private WindowFrameExclusion MergeExclusion(
            WindowFrameExclusion left, WindowFrameExclusion right)
        {
            if (right == WindowFrameExclusion.None)
            {
                return left;
            }

            if (left == WindowFrameExclusion.None || left == right)
            {
                return right;
            }

            throw new NotSupportedException(
                "window frame 的 EXCLUDE 只能有一个（它是<b>整帧</b>的属性，不是某一端的属性）。"
                + "这里同时出现了 " + left + " 与 " + right + " —— 不确定你要哪一个，故构建期否决。"
                + "三种写法都对，选一种：① 写在整帧上：<c>start.To(end).ExcludeCurrentRow()</c>；"
                + "② 写在起点上：<c>start.ExcludeCurrentRow().To(end)</c>；"
                + "③ 写在终点上：<c>start.To(end.ExcludeCurrentRow())</c> —— 但三种都只能出现一次。",
                "窗口帧",
                _dialectName,
                null);
        }

        /// <summary>
        /// 还原单个 frame 边界（<c>Sql.Frame.UnboundedPreceding</c> / <c>Sql.Frame.Preceding(2)</c> / <c>Sql.CurrentRow</c>）。
        /// 不是边界返回 null。
        /// </summary>
        private static WindowFrameBound ParseFrameBound(Expression argument, out WindowFrameKind frameKind)
        {
            Expression expr = StripConvert(argument);
            frameKind = WindowFrameKind.Rows;

            // 静态属性：Sql.Frame.Range.UnboundedPreceding / Sql.CurrentRow 等。
            MemberExpression member = expr as MemberExpression;
            if (member != null)
            {
                WindowFrameKind kind;
                if (!TryGetFrameKind(member.Member.DeclaringType, out kind))
                {
                    return null;
                }

                switch (member.Member.Name)
                {
                    case "UnboundedPreceding":
                        frameKind = kind;
                        return new WindowFrameBound(WindowFrameBoundKind.UnboundedPreceding, null);

                    case "UnboundedFollowing":
                        frameKind = kind;
                        return new WindowFrameBound(WindowFrameBoundKind.UnboundedFollowing, null);

                    case "CurrentRow":
                        frameKind = kind;
                        return new WindowFrameBound(WindowFrameBoundKind.CurrentRow, null);
                }

                return null;
            }

            // 静态方法：Sql.Frame.Range.Preceding(2) / Sql.Frame.Following(2)。
            MethodCallExpression call = expr as MethodCallExpression;
            if (call != null)
            {
                WindowFrameKind kind;
                if (!TryGetFrameKind(call.Method.DeclaringType, out kind))
                {
                    return null;
                }

                if (call.Method.Name == "Preceding" || call.Method.Name == "Following")
                {
                    object raw = Evaluate(call.Arguments[0]);
                    int offset = Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture);
                    frameKind = kind;
                    return new WindowFrameBound(
                        call.Method.Name == "Preceding" ? WindowFrameBoundKind.Preceding : WindowFrameBoundKind.Following,
                        offset);
                }
            }

            return null;
        }

        /// <summary>
        /// 从「声明这些成员的静态类」反推帧类型。
        /// <para>
        /// 四个入口：<c>Sql.Frame</c> / <c>Sql</c>（历史写法，默认 ROWS）、
        /// <c>Sql.Frame.Rows</c>、<c>Sql.Frame.Range</c>、<c>Sql.Frame.Groups</c>。
        /// 这样帧类型由<b>用户写的入口</b>决定，不需要任何类型推断或重载猜测。
        /// </para>
        /// </summary>
        /// <summary>
        /// 从方法名反推排除子句（<c>.ExcludeCurrentRow()</c> 等四个）。不是排除方法返回 false。
        /// <para>
        /// 排除子句是<b>正交</b>于帧类型（ROWS/RANGE/GROUPS）的一层，
        /// 所以单独解析、不做进 Kind 里 —— 否则要枚举 3×4 种组合。
        /// </para>
        /// </summary>
        private static bool TryGetFrameExclusion(string methodName, out WindowFrameExclusion exclusion)
        {
            switch (methodName)
            {
                case "ExcludeCurrentRow": exclusion = WindowFrameExclusion.CurrentRow; return true;
                case "ExcludeGroup": exclusion = WindowFrameExclusion.Group; return true;
                case "ExcludeTies": exclusion = WindowFrameExclusion.Ties; return true;
                case "ExcludeNoOthers": exclusion = WindowFrameExclusion.NoOthers; return true;
                default: exclusion = WindowFrameExclusion.None; return false;
            }
        }

        private static bool TryGetFrameKind(Type declaringType, out WindowFrameKind kind)
        {
            kind = WindowFrameKind.Rows;

            if (declaringType == typeof(Sql) || declaringType == typeof(Sql.Frame)
                || declaringType == typeof(Sql.Frame.Rows))
            {
                return true;
            }

            if (declaringType == typeof(Sql.Frame.Range))
            {
                kind = WindowFrameKind.Range;
                return true;
            }

            if (declaringType == typeof(Sql.Frame.Groups))
            {
                kind = WindowFrameKind.Groups;
                return true;
            }

            return false;
        }

        private SqlNodeBase VisitMember(MemberExpression node, ColumnInfo typeHint)        {
            ParameterExpression parameter = node.Expression as ParameterExpression;
            if (parameter != null)
            {
                // lambda 参数的成员访问 = 实体属性 → 列引用。
                SourceBinding binding = ResolveSource(parameter);
                ColumnInfo column = binding.Table.FindColumn(node.Member.Name);
                if (column == null)
                {
                    throw new NotSupportedException(
                        "实体 " + binding.Table.EntityType.Name + " 上不存在可映射的属性 " + node.Member.Name + "。"
                        + "两条出路：① 检查属性名拼写；② 若该属性确实存在却被排除了映射，"
                        + "多半是它没有 public setter 或被 [Column(IsIgnore = true)] 排除。",
                        "成员访问",
                        _dialectName,
                        null);
                }

                // 裸布尔列出现在谓词位：`WHERE [flag]` 在 T-SQL 是 4145（bit 不是布尔类型）、
                // 在 Oracle 同样不合法（NUMBER(1) 不是布尔类型）。改写成 `col = @p0`，五方言一致。
                if (_boolPosition == BooleanPosition.Predicate && IsBooleanType(column.ClrType))
                {
                    return BooleanPredicate(
                        new ColumnNode(binding.Alias, column.ColumnName) { Column = column },
                        true,
                        false,
                        column);
                }

                // ★ D181：复合排序键里的「结果列别名」要展开成投影表达式（别名不能进表达式）。
                SqlNodeBase expanded = TryExpandResultColumn(column);
                if (expanded != null)
                {
                    return expanded;
                }

                return new ColumnNode(binding.Alias, column.ColumnName) { Column = column };
            }

            // ★ V81g：可空列的 `.HasValue` / `.Value`
            //   `x.Col.HasValue`（谓词位）→ `col IS NOT NULL`；`x.Col.Value` → 就是 `col` 本身。
            //   两者都有**位置限制**：`.HasValue` 是布尔，只有在谓词位才有合法 SQL 形态；
            //   出现在值位（`== true` / 投影）时抛错并指路 CaseWhen（见 TryBuildNullableMember）。
            SqlNodeBase nullableMember = TryBuildNullableMember(node);
            if (nullableMember != null)
            {
                return nullableMember;
            }

            // ★ V81e：`x.Name.Length`（string 列）**直接翻译**成各家的长度函数。
            //   注意不能写死 LEN：五家里**只有 SQL Server 叫 LEN**，其余是 LENGTH，
            //   而 MySQL 必须用 CHAR_LENGTH（它的 LENGTH 按**字节**数，中文会变大 3 倍）。
            //   所以走已有的 SqlFunction.Length —— 方言差异早在 IFunctionDialect 里收口了。
            SqlNodeBase columnLength = TryBuildColumnLength(node);
            if (columnLength != null)
            {
                return columnLength;
            }

            // ★ V81f：`x.CreatedAt.Year / .Month / .Day`（DateTime 列）**直接翻译**成
            //   `Sql.Func.DatePart` 的等价形态（SS: YEAR()/MONTH()/DAY()、PG/Oracle: EXTRACT(...)、
            //   MSQL: YEAR()/…、SQLite: CAST(strftime('%Y',…) AS INTEGER)）。
            //   Hour/Minute/Second **不翻**：SQL Server 的 DatePart 只映射了 Y/M/D
            //   （见 SqlServerDialect.RenderDatePart），翻了会在 SS 上构建期抛，
            //   同一个写法「4 家能跑、1 家不能」，比统一明确否决更难排查。
            SqlNodeBase datePart = TryBuildColumnDatePart(node);
            if (datePart != null)
            {
                return datePart;
            }

            // ★ V81d：走到这里说明「成员访问的根不是 lambda 参数」—— 但子树里**仍可能引用列**：
            //   `x.Name.Length` / `x.CreatedAt.Year` 的节点形态是两层 MemberExpression，
            //   外层 Length / Year 的 node.Expression 是**另一层 MemberExpression**（不是
            //   ParameterExpression），于是绕过了上面的「实体属性 → 列」分支落到这条兜底。
            //   若直接 Evaluate，Expression.Lambda(node).Compile() 会因为 x 成了自由参数抛
            //   InvalidOperationException: variable 'x' … referenced from scope "" ——
            //   那是 .NET 编译器的内部错误，用户看到这句话不可能想到「是我写了个库不支持的写法」，
            //   而且 Evaluate 只 catch TargetInvocationException，它直接穿透。
            //   所以在兜底**之前**拦住，并按成员名给出等价能力（见 UnsupportedMemberAccess）。
            if (ContainsParameterReference(node))
            {
                throw UnsupportedMemberAccess(node);
            }

            // 其余情况：闭包变量 / 静态字段 / 外层实例字段 → 取值后参数化。
            object value = Evaluate(node);

            // ★ D202：闭包变量 / 只读字段也可能求值成空串，与字面量同一条口径。
            if (!_insideStringConcat)
            {
                EmptyStringValueGuard.Require(_dialect, _dialectName, value);
            }

            // ★ <b>第 3 参（表达式静态类型）不能漏</b>（P43）——与 <see cref="VisitConstant"/> /
            //   <c>VisitConvert</c> 的兜底逐字对齐。`node.Type` 是这个成员访问的编译期类型，
            //   也正是「闭包变量求值成 null」时唯一剩下的类型线索。
            //   漏了它的后果：`CaseWhen(...).Else(localNull)` / `Where(x => x.Name == staticNull)`
            //   里那个 null 以**无类型参数**出库，PostgreSQL 直接 42P08（无法确定参数类型），
            //   而同一份数据的其它方言全过 —— 典型「只有 PG 炸、且报错指向参数编号」的难查形态。
            return _parameters.Add(value, typeHint, node.Type);
        }

        /// <summary>
        /// 可空列的 <c>.HasValue</c> / <c>.Value</c>（V81g）；不是这个形态返回 null。
        /// <para>
        /// <b>为什么必须支持</b>：<c>Nullable&lt;T&gt;</c> 上的 <c>.HasValue</c> / <c>.Value</c>
        /// 是最自然的两行写法（<c>x.ParentId.HasValue</c> / <c>x.ParentId.Value &gt; 3</c>），
        /// 修前它们和 <c>.Year</c> 一样掉进 <c>Evaluate</c>，抛 .NET 编译器的
        /// <c>variable 'x' … referenced from scope</c>。
        /// </para>
        /// <para>
        /// <b>映射</b>：<c>.HasValue</c> → <c>col IS NOT NULL</c>；<c>.Value</c> → <c>col</c>。
        /// </para>
        /// <para>
        /// ⚠️ <b><c>.HasValue</c> 只能在谓词位用</b>：它是个布尔值，值位（<c>== true</c>、投影）
        /// 在 SQL 里没有直接对应 —— SQL Server 不接受 <c>SELECT col IS NOT NULL</c>。
        /// 那种写法直接抛并指路 <c>Sql.CaseWhen(x.Col != null, 1).Else(0).End&lt;int&gt;()</c>，
        /// 不猜一个只在部分方言成立的形态。
        /// </para>
        /// <para>
        /// ⚠️ <b><c>.Value</c> 不做判空</b>：C# 里 <c>.Value</c> 遇到 null 会抛，SQL 里它只是那一列、
        /// NULL 继续传播。要「有值才参与」请显式写 <c>x.Col != null &amp;&amp; x.Col.Value &gt; 3</c>
        /// （C# 侧短路、SQL 侧 <c>IS NOT NULL</c> 也不匹配 NULL）。
        /// </para>
        /// </summary>
        /// <param name="node">形如 <c>x.Col.HasValue</c> / <c>x.Col.Value</c> 的成员访问节点。</param>
        /// <returns>列节点 / IS NOT NULL 节点；形态不匹配时返回 null。</returns>
        private SqlNodeBase TryBuildNullableMember(MemberExpression node)
        {
            if (node.Member.Name != "HasValue" && node.Member.Name != "Value")
            {
                return null;
            }

            // 必须真的是 Nullable<T> 的成员：`KeyValuePair.Value` / 自定义类型上的 Value 不在此列。
            if (!IsNullableType(node.Member.DeclaringType))
            {
                return null;
            }

            SourceBinding binding;
            ColumnInfo column = ResolveInnerColumn(node, out binding);
            if (column == null || !IsNullableType(column.ClrType))
            {
                return null;
            }

            ColumnNode columnNode = new ColumnNode(binding.Alias, column.ColumnName);
            if (node.Member.Name == "Value")
            {
                return columnNode;
            }

            // .HasValue：只有谓词位能落成 SQL。
            if (_boolPosition != BooleanPosition.Predicate)
            {
                string target = binding.Alias == null
                    ? column.ColumnName
                    : binding.Alias + "." + column.ColumnName;

                throw new NotSupportedException(
                    "`" + target + ".HasValue` 只能用在**条件**里（WHERE / HAVING / WHEN 的条件位）。"
                    + "它是 C# 的布尔值，SQL 没有「把条件当值」这层结构 —— 投影成 0/1 请写 "
                    + "`Sql.CaseWhen(" + target + " != null, 1).Else(0).End()`；"
                    + "只是想判空就直接写 `" + target + " != null`。",
                    "成员访问",
                    _dialectName,
                    null);
            }

            return new UnaryNode(UnaryOperator.IsNotNull, columnNode);
        }

        /// <summary>
        /// 把 <c>x.Col.&lt;成员&gt;</c> 的内层 <c>x.Col</c> 解析成（源绑定, 列元数据）。
        /// <para>
        /// 允许中间夹一层可空包装：<c>x.Dt.Value.Year</c>（<c>DateTime?</c> 列先 <c>.Value</c> 再取分量）
        /// 也走这里 —— 否则「可空的时间列取年份」这种常见写法会掉进否决分支。
        /// </para>
        /// </summary>
        /// <param name="node">外层成员访问（<c>…Length</c> / <c>…Year</c> / <c>…HasValue</c>）。</param>
        /// <param name="binding">解析出的源绑定（别名 / 表）。</param>
        /// <returns>列元数据；不是「参数.属性[.Value]」形态时返回 null。</returns>
        private ColumnInfo ResolveInnerColumn(MemberExpression node, out SourceBinding binding)
        {
            binding = null;

            MemberExpression inner = node.Expression as MemberExpression;
            if (inner != null && inner.Member.Name == "Value" && IsNullableType(inner.Member.DeclaringType))
            {
                inner = inner.Expression as MemberExpression;
            }

            if (inner == null)
            {
                return null;
            }

            ParameterExpression parameter = inner.Expression as ParameterExpression;
            if (parameter == null)
            {
                return null;
            }

            SourceBinding resolved = ResolveSource(parameter);
            if (resolved == null)
            {
                return null;
            }

            ColumnInfo column = resolved.Table.FindColumn(inner.Member.Name);
            if (column == null)
            {
                return null;
            }

            binding = resolved;
            return column;
        }

        /// <summary>该类型是否 <c>Nullable&lt;T&gt;</c>。</summary>
        private static bool IsNullableType(Type type)
        {
            return type != null
                && type.IsGenericType
                && type.GetGenericTypeDefinition() == typeof(Nullable<>);
        }

        /// <summary>
        /// <c>x.Col.Length</c>（<b>仅 string 列</b>）→ <see cref="SqlFunction.Length"/>；其余返回 null。
        /// <para>
        /// <b>为什么只认 string 列</b>：<c>.Length</c> 在 C# 里的语义随接收者而变
        /// （<c>string.Length</c> = 字符数、数组 = 元素数、<c>byte[]</c> = 字节数），
        /// 而 SQL 的 <c>LENGTH / LEN</c> 只对字符串有定义。类型对不上就不翻 ——
        /// 让上层抛「这个成员访问不支持」，而不是猜一个含义去翻。
        /// </para>
        /// <para>
        /// ⚠️ <b>与 C# <c>String.Length</c> 有一处不可消除的差异</b>：SQL Server 的 <c>LEN</c>
        /// <b>不数尾随空格</b>（<c>LEN('ab  ')</c> = 2，C# 是 4）；Oracle 若列是 <c>VARCHAR2(50 BYTE)</c>
        /// 语义则 <c>LENGTH</c> 数**字节**（中文会变大）。其余四家用的是「字符数」口径。
        /// 这两条已在 <c>Sql.Func.Length</c> 的文档与真库用例里写明并钉住，
        /// 属于「数据库函数本身的定义」，不是本库能翻译掉的。
        /// </para>
        /// </summary>
        /// <param name="node">形如 <c>x.Col.Length</c> 的成员访问节点。</param>
        /// <returns>函数节点；形态不匹配或列不是 string 时返回 null。</returns>
        private SqlNodeBase TryBuildColumnLength(MemberExpression node)
        {
            if (node.Member.Name != "Length")
            {
                return null;
            }

            // 共用 ResolveInnerColumn：顺带支持 `x.Name.Value.Length`? 不 —— string 不是可空值类型；
            // 但共用能保证「内层解析」只有一处实现，加新成员时不会各写一套（迟早漂移）。
            SourceBinding binding;
            ColumnInfo column = ResolveInnerColumn(node, out binding);
            if (column == null || column.ClrType != typeof(string))
            {
                return null;
            }

            return new FunctionNode(
                SqlFunction.Length,
                new SqlNodeBase[] { new ColumnNode(binding.Alias, column.ColumnName) });
        }

        /// <summary>
        /// <c>x.Col.Year / .Month / .Day / .Hour / .Minute / .Second</c>（<b>DateTime 列</b>）
        /// → <see cref="SqlFunction.DatePart"/>；其余返回 null。
        /// <para>
        /// <b>六个分量五家都有等价能力</b>（D138 起补齐时/分/秒）：
        /// SQL Server 出 <c>YEAR()/MONTH()/DAY()</c> 与 <c>DATEPART(hour|minute|second, …)</c>，
        /// PG / Oracle 出 <c>EXTRACT(unit FROM …)</c>，MySQL 出同名函数，SQLite 出
        /// <c>CAST(strftime('%Y|%m|%d|%H|%M|%S', …) AS INTEGER)</c>。
        /// </para>
        /// <para>
        /// <b>为什么 D133 当初只翻 Y/M/D、现在能补齐</b>：那时的阻塞点是 SQL Server 的
        /// <c>DatePart</c> 只映射了 Y/M/D（其余单位构建期抛），翻过去会「4 家能跑、SS 炸」。
        /// D138 把 SQL Server 的时/分/秒接上（<c>DATEPART</c>——它没有 <c>HOUR()</c> 这类同名函数）
        /// 之后，六个分量在五家都是原生能力，才一起开放。
        /// </para>
        /// <para>
        /// <b>仍未翻的分量</b>：<c>.DayOfWeek / .Date / .TimeOfDay / .Ticks / .Millisecond</c> ——
        /// 本库没有对应的一等能力（周起始日、时区、精度口径跨库不一致），仍走否决并指路 <c>Sql.Raw</c>。
        /// </para>
        /// <para>
        /// <b>类型必须是 DateTime</b>：<c>.Year</c> 只存在于 <c>DateTime</c> 上，但为了防御
        /// 自定义类型上同名属性/字段，这里仍然按列的实际 CLR 类型过滤；不匹配就返回 null、交给否决。
        /// </para>
        /// </summary>
        /// <param name="node">形如 <c>x.Col.Year</c> 的成员访问节点。</param>
        /// <returns>函数节点；形态不匹配或列不是 DateTime 时返回 null。</returns>
        private SqlNodeBase TryBuildColumnDatePart(MemberExpression node)
        {
            DateUnit unit;
            switch (node.Member.Name)
            {
                case "Year": unit = DateUnit.Year; break;
                case "Month": unit = DateUnit.Month; break;
                case "Day": unit = DateUnit.Day; break;
                case "Hour": unit = DateUnit.Hour; break;
                case "Minute": unit = DateUnit.Minute; break;
                case "Second": unit = DateUnit.Second; break;
                default: return null;
            }

            // 共用 ResolveInnerColumn ⇒ `x.Dt.Value.Year`（可空时间列）也能翻。
            // ⚠️ 列类型要同时接受 `DateTime` 与 `DateTime?`：`ClrType` **未剥可空外壳**，
            //   只比 `typeof(DateTime)` 会把可空时间列的 `.Year` 漏回否决分支（踩过）。
            SourceBinding binding;
            ColumnInfo column = ResolveInnerColumn(node, out binding);
            if (column == null || Nullable.GetUnderlyingType(column.ClrType) != typeof(DateTime)
                && column.ClrType != typeof(DateTime))
            {
                return null;
            }

            // DateUnit 走 MetaArguments（不是 Arguments）：它是**语义标记**、
            // 由方言翻成 year/month/day 关键字，不能参数化成 @p0。
            return new FunctionNode(
                SqlFunction.DatePart,
                new SqlNodeBase[] { new ColumnNode(binding.Alias, column.ColumnName) },
                new object[] { unit });
        }

        /// <summary>
        /// 「列上的成员再取成员」的构建期否决（V81d）：给<b>等价写法</b>，而不是让 .NET 编译器报内部错误。
        /// <para>
        /// <b>为什么按成员名分派提示</b>：<c>.Length</c> / <c>.Year…</c> / <c>.HasValue</c> 三类占绝大多数，
        /// 且各自都有现成出路（<c>Sql.Func.Length</c> / <c>Sql.Func.DatePart</c> / 直接判空）。
        /// 只回一句「不支持」等于把翻译工作又丢回给用户 —— 而这条路径恰恰是
        /// <b>最容易被误当成「库的 bug」</b>的一条（报的是编译器内部错误）。
        /// </para>
        /// <para>
        /// 注意与<b>方法调用</b>的区别：<c>x.Name.ToUpper()</c> 走 <c>VisitMethodCall</c> 的兜底，
        /// 报的是 <c>Feature = "方法调用"</c>；这里报 <c>Feature = "成员访问"</c> —— 两条链各说各话，
        /// 用户才能分清「我写的是方法还是属性」。
        /// </para>
        /// </summary>
        /// <param name="node">引用了列、却落在「成员访问」上的节点。</param>
        private NotSupportedException UnsupportedMemberAccess(MemberExpression node)
        {
            string member = node.Member.Name;
            string target = DescribeMemberTarget(node);
            string hint = MemberAccessHint(member, target);

            return new NotSupportedException(
                "不支持「列属性上的成员访问」：`" + target + "." + member + "`。"
                + "SQL 里没有「对象属性」这层结构，能下推到数据库的只有「表.列」，"
                + "所以「列.属性」无法翻译。"
                + hint
                + "两条出路：① 改成上面的等价写法；② 若确实没有等价能力，走 Sql.Raw<T> 手写这一段"
                + "（片段是方言专有文本，引用外层列要自带该方言的引号，占位符写成 @名字并配 Sql.Param）。",
                "成员访问",
                _dialectName,
                null);
        }

        /// <summary>
        /// 三类常见成员访问的等价写法（其余返回空串，只剩通用出路）。
        /// <para>
        /// 这里点名的能力都是<b>库已收录</b>的（<c>Sql.Func.Length</c> / <c>Sql.Func.DatePart</c>）——
        /// 「写进文档的出路必须自己先走一遍」是既有约定，所以每条提示都对应一个真实存在的 API。
        /// </para>
        /// </summary>
        private static string MemberAccessHint(string member, string target)
        {
            switch (member)
            {
                case "Length":
                    // 只会在「不是纯 列.Length」时走到这里（纯列长度 V81e 起已自动翻译，
                    // 见 TryBuildColumnLength）：例如 `x.Col.Substring(0,2).Length` 这种表达式结果取长度。
                    return "`列.Length`（string 列）已自动翻译；你这里取的是**表达式结果**的长度，"
                        + "请改写为 `Sql.Func.Length(" + target + ")`（五方言 LEN / LENGTH / CHAR_LENGTH 各译）。";

                case "Year":
                case "Month":
                case "Day":
                case "Hour":
                case "Minute":
                case "Second":
                    // 纯列（DateTime）的这六个 D138 起已自动翻译；走到这里说明接收者不是纯列
                    // （如 `x.Dt.Date.Hour`），给等价写法。
                    return "`列.Year` / `.Month` / `.Day` / `.Hour` / `.Minute` / `.Second`（DateTime 列）"
                        + "已自动翻译；你这里取的是**表达式结果**的分量，请改写为 "
                        + "`Sql.Func.DatePart(Sql.DateUnit." + member + ", " + target + ")`"
                        + "（返回 int，可直接与常量比较）。";

                case "HasValue":
                    // 纯列（谓词位）V81g 起已自动翻译；走到这里说明是在值位用或接收者不是纯列。
                    return "`列.HasValue` 在**条件位**已自动翻译成 `IS NOT NULL`；"
                        + "你这里不是条件位（如 `== true` 或投影）—— 投影成 0/1 请写 "
                        + "`Sql.CaseWhen(" + target + " != null, 1).Else(0).End()`。";

                case "Value":
                    // 纯列 V81g 起已自动翻译；走到这里说明接收者不是可空列。
                    return "可空列的 `.Value` 已自动翻译成该列本身；"
                        + "你这里的接收者不是可空列（或不是纯列），"
                        + "请直接用 `" + target + "`，判空写 `" + target + " != null`。";

                case "DayOfYear":
                case "DayOfWeek":
                case "Date":
                case "TimeOfDay":
                case "Ticks":
                case "Millisecond":
                    // 这些没有「五库等价」的已收录能力：给个假出路比不给更糟（会在执行时才炸）。
                    return "本库没有收录该分量的跨方言等价能力（DatePart 只有 Year/Week/Month/Day/Hour/Minute/Second），"
                        + "只能走下面的逃生舱。";

                default:
                    return "";
            }
        }

        /// <summary>
        /// 把 <c>x.Name.Length</c> 这种节点描述成 <c>x.Name</c>（供报错文案指名道姓）。
        /// 拿不到 lambda 参数时退回成员的成员名 / 表达式文本。
        /// </summary>
        private static string DescribeMemberTarget(MemberExpression node)
        {
            MemberExpression inner = node.Expression as MemberExpression;
            if (inner != null)
            {
                ParameterExpression parameter = inner.Expression as ParameterExpression;
                if (parameter != null)
                {
                    return parameter.Name + "." + inner.Member.Name;
                }

                return inner.Member.Name;
            }

            return node.Expression == null ? "列" : node.Expression.ToString();
        }

        /// <summary>是否为算术运算（+ - * / %）—— 转换器列参与这些会静默按库侧单位算。</summary>
        private static bool IsArithmeticOperator(BinaryOperator op)
        {
            return op == BinaryOperator.Add
                || op == BinaryOperator.Subtract
                || op == BinaryOperator.Multiply
                || op == BinaryOperator.Divide
                || op == BinaryOperator.Modulo;
        }

        /// <summary>转换器列参与算术 ⇒ 构建期否决（见调用点的说明）。</summary>
        private void EnsureNoConverterColumnInArithmetic(ColumnInfo column, Expression expression)
        {
            if (column == null || column.Converter == null)
            {
                return;
            }

            throw new NotSupportedException(
                "列「" + column.ColumnName + "」声明了 [ValueConverter]，不能参与算术运算"
                + "（" + expression + "）：转换只发生在值的进出，SQL 里用的是**库侧形状**，"
                + "算式在库侧按库侧单位计算、结果不会再转换回来 —— 会静默算出错误的值。"
                + "三条出路：① 用 Sql.Raw 直接写库侧单位（例如金额按「分」）；"
                + "② 该列不声明转换器，在业务层自己换算；"
                + "③ 只做比较（== / != / > / <、IN）—— 那些是支持的。",
                "转换器列运算",
                _dialectName,
                null);
        }

        /// <summary>转换器列参与聚合 ⇒ 构建期否决（聚合结果不回转换器）。</summary>
        private void EnsureNoConverterColumnInAggregate(ColumnInfo column, string functionName)
        {
            if (column == null || column.Converter == null)
            {
                return;
            }

            throw new NotSupportedException(
                functionName + " 作用在列「" + column.ColumnName + "」上，而该列声明了 [ValueConverter]："
                + "聚合在库侧计算，结果**不会**再经过转换器（SUM 得到的是库侧单位的和）。"
                + "三条出路：① 用 Sql.Raw 在库侧按同一单位求和；② 该列不声明转换器；"
                + "③ 把聚合挪到业务层（ToList 之后用 LINQ，那走的是模型侧值）。",
                "转换器列聚合",
                _dialectName,
                null);
        }

        /// <summary>
        /// 取表达式对应的列（仅当它是 lambda 参数的直接成员访问时）。
        /// </summary>
        private ColumnInfo TryResolveColumn(Expression node)
        {
            // ★ 剥掉枚举 → 整数的 Convert（D289）：
            //   编译器为「枚举与整数比较」会插这层转换，而 VisitConvert 已把它透明消解。
            //   这里必须同样剥掉 —— 否则 `x.Status == S.A` 里左侧解析不出列，
            //   右侧常量就拿不到列的 [ValueConverter]，SQL 变成 "status" = 1（库里是 'A'）。
            while (node != null
                && (node.NodeType == ExpressionType.Convert || node.NodeType == ExpressionType.ConvertChecked)
                && node.Type != typeof(object))
            {
                node = ((UnaryExpression)node).Operand;
            }

            MemberExpression member = node as MemberExpression;
            if (member == null)
            {
                return null;
            }

            ParameterExpression parameter = member.Expression as ParameterExpression;
            if (parameter == null)
            {
                return null;
            }

            SourceBinding binding = ResolveSource(parameter);
            if (binding == null)
            {
                return null;
            }

            return binding.Table.FindColumn(member.Member.Name);
        }

        /// <summary>
        /// 按 lambda 参数解析其绑定的表。单表场景（空标记）任何参数都命中；
        /// 多表场景按参数名精确匹配；空标记源作为「未命中参数」的兜底
        /// （用于相关子查询：内层表 + 外层单表的混合别名空间）。
        /// </summary>
        private SourceBinding ResolveSource(ParameterExpression parameter)
        {
            // 单表：唯一绑定，参数名不参与匹配。
            if (_sources.Count == 1 && _sources[0].Parameter.Length == 0)
            {
                return _sources[0];
            }

            // 精确匹配参数名。
            for (int i = 0; i < _sources.Count; i++)
            {
                if (_sources[i].Parameter == parameter.Name)
                {
                    return _sources[i];
                }
            }

            // 兜底：空标记源（外层单表）承接未精确命中的参数。
            // 相关子查询里外层列须带限定词（否则与内层同名列无法区分）；
            // 限定词优先取外层表自己的显式别名，没有才退回形参名（P40 订正）。
            SourceBinding fallback = null;
            for (int i = 0; i < _sources.Count; i++)
            {
                if (_sources[i].Parameter.Length == 0)
                {
                    if (fallback != null)
                    {
                        throw new NotSupportedException(
                            "别名空间里存在多个空标记源，参数 " + parameter.Name + " 无法唯一解析。",
                            "别名空间",
                            _dialectName,
                            null);
                    }

                    fallback = _sources[i];
                }
            }

            if (fallback != null)
            {
                _correlated = true;

                // P40：渲染限定词。外层表已有显式别名（From<T>("o")）时必须沿用它 ——
                // FROM 会渲染成 AS "o"，列引用若吐形参名，就成了「引用一个未声明的别名」，
                // 是非法 SQL。只有外层没显式别名时才用形参名，此时 DetectCorrelation 会把
                // 同一个形参名回填进外层 FROM.Alias，两边仍然一致。
                //
                // ★ DML 补充：DELETE / UPDATE 的目标表**不**回填别名（SQL 标准形态是
                //   `DELETE FROM t WHERE … t.col …`），故 DML 路径改用**表名**作限定符，
                //   否则会吐出「引用未声明别名」的非法 SQL 且构建期不报错。
                string renderAlias;
                if (!string.IsNullOrEmpty(fallback.Alias))
                {
                    renderAlias = fallback.Alias;
                }
                else if (_correlationQualifierUsesTableName)
                {
                    renderAlias = TableQualifier(fallback.Table);
                }
                else
                {
                    renderAlias = parameter.Name;
                }

                return new SourceBinding(parameter.Name, fallback.Table, renderAlias);
            }

            throw new NotSupportedException(
                "lambda 参数 " + parameter.Name + " 不在当前查询的别名空间里。"
                + "多表查询的 lambda 参数名必须与 From<T1,…,Tn>(别名…) 声明的别名一致。",
                "别名空间",
                _dialectName,
                null);
        }

        /// <summary>
        /// 目标表在「列引用限定符」位置应使用的标识符。
        /// <para>
        /// 折叠方言（<see cref="ISchemaCollapseDialect.CollapsesSchemaIntoTableName"/> 为真，
        /// 如 Oracle / SQLite 的单用户布局、MySQL 的折叠模式）返回 <c>schema_table</c>
        /// 单标识符；其余返回 <c>table</c>。与渲染器 <c>RenderTableSource</c> 的折叠规则同源
        /// （同一个开关），不会两处漂移。
        /// </para>
        /// </summary>
        private string TableQualifier(TableInfo table)
        {
            ISchemaCollapseDialect collapse = _dialect as ISchemaCollapseDialect;
            if (collapse != null
                && collapse.CollapsesSchemaIntoTableName
                && !string.IsNullOrEmpty(table.Schema))
            {
                return table.Schema + "_" + table.TableName;
            }

            return table.TableName;
        }

        private static bool IsNullConstant(Expression node)
        {
            ConstantExpression constant = node as ConstantExpression;
            if (constant != null)
            {
                return constant.Value == null;
            }

            UnaryExpression unary = node as UnaryExpression;
            if (unary != null
                && (node.NodeType == ExpressionType.Convert || node.NodeType == ExpressionType.ConvertChecked))
            {
                return IsNullConstant(unary.Operand);
            }

            return false;
        }

        /// <summary>
        /// 这一侧的<b>值</b>在构建期是不是 null —— 字面量、闭包变量、静态字段都算。
        /// <para>
        /// <b>为什么要跨过「字面量」这一步</b>：用户几乎不会写 <c>x.Status == null</c>，
        /// 最常见的形态是<b>可选筛选项</b>：
        /// <code>
        /// string status = filter.Status;          // 可能是 null
        /// db.From&lt;Order&gt;().Where(o =&gt; o.Status == status)
        /// </code>
        /// 只认字面量时它会渲染成 <c>"status" = @p0</c>（值 NULL），SQL 三值逻辑让整条
        /// WHERE 恒不成立 ⇒ 静默返回空集。而本方法正是 <c>VisitComparison</c> 的判据，
        /// 改成 <c>IS NULL</c> 才与 C# 语义一致。
        /// </para>
        /// <para>
        /// <b>三条刻意收窄</b>（宁可退回原样，也不误判）：
        /// <list type="number">
        /// <item>引用了 lambda 参数（<c>x.Status</c>）⇒ 那是<b>列</b>，不是常量，交回原路径；</item>
        /// <item>只对「常量 / 成员访问链 / 转换」求值 —— <b>方法调用一律不求值</b>，
        /// 因为查询链（<c>db.From&lt;U&gt;().Sum(…)</c>）也是方法调用，
        /// 在构建期把它 <c>Compile().DynamicInvoke()</c> 等于<b>偷偷执行了一次数据库查询</b>；</item>
        /// <item>求值抛异常（例如 <c>someObj.Status</c> 而 <c>someObj</c> 为 null）⇒ 放行给原路径，
        /// 由正常翻译流程去报那个更有意义的错。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="node">比较运算的一侧。</param>
        /// <returns>构建期可确定其值为 null 时 true。</returns>
        private static bool IsNullOrEvaluatesToNull(Expression node)
        {
            if (node == null)
            {
                return false;
            }

            if (IsNullConstant(node))
            {
                return true;
            }

            // 引用了 lambda 参数 ⇒ 是列（或基于列的表达式），值要数据库才知道。
            if (ContainsParameterReference(node))
            {
                return false;
            }

            if (!IsSafelyEvaluable(node))
            {
                return false;
            }

            try
            {
                return Evaluate(node) == null;
            }
            catch
            {
                // 求不出来就当「不是 null」——交给正常路径，由它给出准确报错。
                return false;
            }
        }

        /// <summary>
        /// 这一侧的值在构建期是不是<b>空字符串</b>（D186）—— 字面量 <c>""</c>、
        /// 值为空串的闭包变量 / 只读字段都算。
        /// <para>
        /// 与 <see cref="IsNullOrEvaluatesToNull"/> 同一口径：<b>引用了 lambda 参数的不算</b>
        /// （那是列，值要数据库才知道）、<b>方法调用一律不求值</b>（安全阀：
        /// <c>x.S == GetKeyword()</c> 不该在 <c>ToRendered()</c> 时真的调用一次）。
        /// 求不出来或抛异常一律当「不是空串」，交给正常路径。
        /// </para>
        /// </summary>
        private static bool IsEmptyStringConstant(Expression node)
        {
            if (node == null || node.Type != typeof(string))
            {
                return false;
            }

            if (ContainsParameterReference(node) || !IsSafelyEvaluable(node))
            {
                return false;
            }

            try
            {
                string text = Evaluate(node) as string;
                return text != null && text.Length == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 该表达式能否在<b>不触发任何查询/副作用</b>的前提下求值。
        /// <para>
        /// 只放行：常量、成员访问链（闭包 / 静态字段 / 属性）、转换。
        /// <b>方法调用一律不放行</b> —— 这条限制是安全阀：
        /// <c>x =&gt; x.Qty == db.From&lt;U&gt;().Sum(u =&gt; u.Qty)</c> 的右侧不含 lambda 参数，
        /// 若允许求值，<c>ToRendered()</c> 就会<b>真的去查一次数据库</b>。
        /// </para>
        /// </summary>
        private static bool IsSafelyEvaluable(Expression node)
        {
            while (node is UnaryExpression
                && (node.NodeType == ExpressionType.Convert || node.NodeType == ExpressionType.ConvertChecked))
            {
                node = ((UnaryExpression)node).Operand;
            }

            if (node is ConstantExpression)
            {
                return true;
            }

            MemberExpression member = node as MemberExpression;
            if (member != null)
            {
                // 静态成员（Expression == null）直接可读；实例成员要求对象链本身可求值。
                return member.Expression == null || IsSafelyEvaluable(member.Expression);
            }

            return false;
        }

        /// <summary>
        /// 把不含 lambda 参数的子树求值成 CLR 值（常量折叠）。
        /// <para>
        /// <b>★ 解包 <see cref="TargetInvocationException"/></b>（P82-s）：<c>DynamicInvoke</c> 会把被调目标
        /// 抛出的异常包一层壳（外层恒为「Exception has been thrown by the target of an invocation.」），
        /// <b>库自己给的构建期提示会被这层壳掩盖</b>。典型形态是载体值位误放表达式树标记 ——
        /// <c>Sql.Raw&lt;string&gt;("@p", Sql.Param("p", Sql.Func.Now()))</c>：
        /// 内层本来是库自己的 <c>InvalidOperationException: Sql.Func.* 只能在查询表达式里使用…</c>，
        /// 外面却只看到一句框架英文噪音 ⇒ 误判成「库没有给出消息」。
        /// </para>
        /// <para>
        /// <b>修法只到这里为止：只解包，不新增判据。</b>「载体值位放普通静态方法」是既有<b>合法</b>用法
        /// （会被如实求值采用），任何「非字面量即拦」的判据都会误伤它；
        /// 且标记方法（<c>Sql.Func.*</c> / <c>Sql.Case</c> / <c>Sql.CaseWhen</c> / <c>Sql.Count</c> 一族 /
        /// <c>Sql.Raw</c> / <c>SqlExpressionExtensions.*</c>）各自已带精确消息，解包后天然逐条还原，
        /// 无需在翻译器里再维护一份「标记清单」。
        /// </para>
        /// <para>
        /// 失败<b>仍在构建期</b>（<c>ToRendered()</c> 阶段），不构成「静默降级」。
        /// </para>
        /// </summary>
        /// <summary>
        /// 子查询 / APPLY 链里的 <c>Take</c> / <c>Skip</c> 值必须过与 builder 层**同一个守卫**
        /// （B34 / D323）。
        /// <para>
        /// <b>为什么需要这一层</b>：<c>PageRange.RequireNonNegative</c> 原先只有 4 个调用点，
        /// 全在 <c>ProjectionBuilder</c> / <c>SetOperationBuilder</c>；而子查询链的
        /// <c>Take</c> / <c>Skip</c> 在 <c>BuildSubquery</c> / <c>BuildApply</c> 里是<b>裸赋值</b>
        /// （3 处 switch × 2 个 case = 6 个出口），全部绕过了守卫。
        /// </para>
        /// <para>
        /// <b>后果</b>：SQLite 的 <c>LIMIT -1</c> 是<b>合法语法</b>、含义是「无限制」
        /// ⇒ <c>Take(-1)</c> 静默返回全表，<c>Any()</c> 恒 true、<c>Where</c> 条件整体失效。
        /// 其余四家报错 ⇒ 「四家绿、SQLite 静默错」。
        /// </para>
        /// <para>
        /// ★ 做成「校验并返回原值」的形态，是为了让 6 个出口都变成<b>一行</b> ——
        /// 不必在 <c>switch</c> 的各个 case 里各自声明局部变量（那会引入作用域冲突）。
        /// </para>
        /// </summary>
        private static int RequireNonNegativePaging(string parameterName, int value)
        {
            WaahDBL.PageRange.RequireNonNegative(parameterName, value);
            return value;
        }

        private static object Evaluate(Expression node)
        {
            ConstantExpression constant = node as ConstantExpression;
            if (constant != null)
            {
                return constant.Value;
            }

            // ★ D213：**不许在构建期执行到查询标记**。
            //
            //   标记（Sql.Func.* / Sql.Case / Sql.Default / Sql.Raw / Sql.Gt…）是「翻译期才生效」的桩，
            //   正常运行路径由 VisitMethodCall 识别，根本不会走到这里。但如果整段表达式**不引用任何列**
            //   （例如 `Sql.Func.Substring("ABCDEF", 1, 3).Length`），它会被当成常量求值 —— 编译+执行，
            //   真正调用到桩上，于是抛出「Sql.Func.* 只能在查询表达式里使用…运行期被调用说明误用」。
            //   那句话**恰好误导**：用户就在查询表达式里，问题出在「这段是常量」。
            //   在这里提前拦下，给一条能照着改的报文。
            EnsureNoQueryMarker(node);

            LambdaExpression lambda = Expression.Lambda(node);
            try
            {
                return lambda.Compile().DynamicInvoke();
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// 该表达式里是否含<b>查询标记</b>（只能在翻译期识别、运行期调用必抛的方法）。
        /// <para>
        /// 判据是「声明类型 + 方法名」，不是「方法名像不像 Sql.Func」：
        /// <c>Sql.Param</c> 是<b>真工厂</b>（返回 <see cref="ParamNode"/>，必须可执行），
        /// 它与标记的差别恰恰在这一点上，所以不能被误判成标记。
        /// </para>
        /// </summary>
        /// <param name="node">待判定的表达式。</param>
        /// <returns>含标记返回 true。</returns>
        private static bool ContainsQueryMarker(Expression node)
        {
            QueryMarkerFinder finder = new QueryMarkerFinder();
            finder.Visit(node);
            return finder.Found;
        }

        /// <summary>
        /// 表达式含查询标记时抛（D213）—— 因为接下来要做的是<b>构建期求值</b>。
        /// </summary>
        /// <param name="node">即将被求值的表达式。</param>
        private static void EnsureNoQueryMarker(Expression node)
        {
            if (!ContainsQueryMarker(node))
            {
                return;
            }

            throw new NotSupportedException(
                "这段表达式里含查询标记（Sql.Func.* / Sql.Case / Sql.Default / Sql.Raw / Sql.Gt…），"
                + "而整段**没有引用任何列**，所以它会被当作常量在构建期求值 —— 标记只能在查询表达式里被翻译，"
                + "一旦执行就会命中它的 throw 桩。"
                + "（注意：这不是「在查询外误用」，你就写在查询表达式里；问题是这段是纯常量。）"
                + "两条出路：① 让它引用列，例如 Sql.Func.Length(x.Col)；"
                + "② 常量先在 C# 侧算好 —— 例如 \"ABCDEF\".Substring(1, 3).Length 直接写成 3。",
                "表达式求值",
                null,
                null);
        }

        /// <summary>在表达式树里找「会在运行期抛」的查询标记（D213）。</summary>
        private sealed class QueryMarkerFinder : ExpressionVisitor
        {
            internal bool Found;

            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                if (IsQueryMarker(node.Method))
                {
                    Found = true;
                    return node;
                }

                return base.VisitMethodCall(node);
            }

            private static bool IsQueryMarker(MethodInfo method)
            {
                if (method == null)
                {
                    return false;
                }

                Type declaring = method.DeclaringType;
                if (declaring == null)
                {
                    return false;
                }

                // Sql.Func.*：整族都是标记。
                if (declaring == typeof(Sql.Func))
                {
                    return true;
                }

                // CASE 的两个 Builder（D198 起是泛型类型）：When / Else / End 全是标记。
                if (declaring.IsGenericType)
                {
                    Type definition = declaring.GetGenericTypeDefinition();
                    if (definition == typeof(Sql.SimpleCaseBuilder<>)
                        || definition == typeof(Sql.SimpleCaseBuilder<,>)
                        || definition == typeof(Sql.SearchedCaseBuilder<>))
                    {
                        return true;
                    }
                }

                // Sql 上的标记方法。**Sql.Param 不在此列** —— 它是真工厂，必须可执行（P79）。
                if (declaring == typeof(Sql))
                {
                    switch (method.Name)
                    {
                        case "Case":
                        case "CaseWhen":
                        case "Default":
                        case "Raw":
                        case "Gt":
                        case "Gte":
                        case "Lt":
                        case "Lte":
                            return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// 把方法实参里包裹 lambda 的 UnaryExpression（Quote/Convert）剥掉，取出 LambdaExpression。
        /// 表达式树里 <c>Where(r =&gt; …)</c> 的实参常被包成 Quote(lambda) 或 Convert(lambda, Expression&lt;…&gt;)。
        /// </summary>
        private static LambdaExpression GetLambda(Expression node)
        {
            while (node != null
                && (node.NodeType == ExpressionType.Quote
                    || node.NodeType == ExpressionType.Convert
                    || node.NodeType == ExpressionType.ConvertChecked))
            {
                node = ((UnaryExpression)node).Operand;
            }

            return node as LambdaExpression;
        }

        private static MethodInfo MethodOf(Expression<Action> expression)
        {
            return ((MethodCallExpression)expression.Body).Method;
        }

        private static MethodInfo MethodOf<T>(Expression<Func<T>> expression)
        {
            return ((MethodCallExpression)expression.Body).Method;
        }

        private NotSupportedException Unsupported(Expression node)
        {
            return new NotSupportedException(
                "不支持的表达式形态：" + node.NodeType + "（" + node.GetType().Name + "）。"
                + "两条出路：① 改用受支持的运算符/成员访问重写条件；"
                + "② 若该形态是刚需（如方法调用、集合 Contains、三目运算），"
                + "走逃生舱（Db）手写这一段的 SQL。",
                "表达式翻译",
                _dialectName,
                null);
        }
    }

    /// <summary>
    /// 表达式翻译的上下文（V19 §5）：标识当前表达式属于哪个 SQL 子句，
    /// 用于硬校验（WHERE 禁聚合、WHERE/HAVING 禁窗口函数）。
    /// </summary>
    internal enum ExprContext
    {
        /// <summary>WHERE 子句（最严格：禁聚合、禁窗口函数）。</summary>
        Where,

        /// <summary>HAVING 子句（允许聚合、禁窗口函数）。</summary>
        Having,

        /// <summary>SELECT 投影（允许聚合、允许窗口函数）。</summary>
        Select,

        /// <summary>ORDER BY 子句（允许聚合、允许窗口函数）。</summary>
        OrderBy
    }

    /// <summary>
    /// 一个布尔表达式所在的<b>语法位置</b>。同一个 C# 布尔值，两个位置要出两种 SQL。
    /// <para>
    /// 这不是方言差异（那由渲染器处理），而是<b>SQL 语言的语法位置差异</b>：
    /// 谓词位接受条件，值位接受 0/1 或 true/false。C# 里这两者都是 <c>bool</c>，
    /// 翻译期必须按所在位置分流，否则要么出 <c>WHERE [flag]</c>（T-SQL 4145），
    /// 要么出 <c>SELECT col = @p0</c>（把条件当值，读出来是 bit 不是本意）。
    /// </para>
    /// </summary>
    internal enum BooleanPosition
    {
        /// <summary>谓词位：WHERE / HAVING / ON / CASE WHEN / <c>&amp;&amp;</c>·<c>||</c> 的操作数。</summary>
        Predicate,

        /// <summary>值位：SELECT 投影 / ORDER BY 键 / SET 值 / 函数实参 / 比较与算术的操作数。</summary>
        Value
    }
}
