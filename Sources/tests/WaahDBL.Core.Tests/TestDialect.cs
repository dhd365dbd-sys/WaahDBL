using System.Collections.Generic;
using WaahDBL.Core.Tests.Infrastructure;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 核心层测试用的最小方言（不依赖任何 provider 包）。
    /// <para>
    /// 用于驱动核心包自身的查询构建/渲染逻辑（Where/Select/聚合/DISTINCT/函数），
    /// 让 Core.Tests 能脱离 provider 断言核心层产生的 SQL 结构与 SQL 文本。
    /// 形态刻意取最简：双引号标识符、<c>@p</c> 参数、<c>LIMIT</c> 分页、空 LIKE ESCAPE。
    /// </para>
    /// <para>
    /// ★ P29/P30：本替身实现 <see cref="IIdentifierDialect"/>，默认上限 30（五家里最严的 Oracle 值）。
    /// 这样 Core 层就能直接验证「列别名（含用户显式成员名）超长 ⇒ 改用 C01/C02…」的机制，
    /// 而不必依赖某个具体 provider。既有用例的别名都远短于 30，行为不变。
    /// </para>
    /// </summary>
    // 不 sealed：TempTableTestDialect 继承它再补 ITempTableDialect（P37），
    // 这样既不给既有用例增加"临时表能力"，也不必复制 300 行桩代码。
    internal class TestDialect
        : IDialect, IIdentifierDialect, IFunctionDialect, IOutputDialect, ISavepointDialect,
          ISetOperationGroupingDialect, IQueryRendererProvider, ITimeSpanDialect, IDateTimeOffsetDialect,
          ICalendarTypeDialect
    {
        /// <summary>标识符长度上限（P29）；默认 30。</summary>
        private readonly int _maxIdentifierLength;

        public string Name
        {
            get { return "Test"; }
        }

        public DialectCapabilities Capabilities { get; private set; }

        /// <summary>
        /// 集合运算操作数的分组模型（V44）；默认
        /// <see cref="SetOperationGroupingModel.IntersectTighter"/>（SQL 标准形态）。
        /// <para>
        /// 替身取「能力齐备、不模拟方言差异」形态 ⇒ Core 既有用例行为不变；
        /// 三档差异由 provider 真方言在 Dialect 侧 / Integration 侧覆盖
        /// （SQLite 档 = <see cref="SetOperationGroupingModel.FlatNoParentheses"/>）。
        /// </para>
        /// </summary>
        public SetOperationGroupingModel SetOperationGrouping { get; private set; }

        private readonly DateOnlyStorage _dateOnlyStorage;
        private readonly TimeOnlyStorage _timeOnlyStorage;
        private readonly TimeSpanStorage _timeSpanStorage;
        private readonly DateTimeOffsetStorage _dateTimeOffsetStorage;

        /// <summary>D182：替身的 <c>DateOnly</c> 载体（默认 Native，可切成 Oracle 的 DateTime 形态）。</summary>
        DateOnlyStorage ICalendarTypeDialect.DateOnlyStorage
        {
            get { return _dateOnlyStorage; }
        }

        /// <summary>D182：替身的 <c>TimeOnly</c> 载体（默认 Native，可切成 Oracle 的 Interval 形态）。</summary>
        TimeOnlyStorage ICalendarTypeDialect.TimeOnlyStorage
        {
            get { return _timeOnlyStorage; }
        }

        /// <summary>
        /// 替身的 TimeSpan 载体：ticks（与 SQL Server / SQLite 同形态）。
        /// <para>D180 起 <c>ParameterBinder</c> 会向方言要这一位，替身缺了会让核心层的时长用例全抛。</para>
        /// </summary>
        TimeSpanStorage ITimeSpanDialect.TimeSpanStorage
        {
            get { return _timeSpanStorage; }
        }

        /// <summary>替身支持「时刻语义」开关（等同 SQL Server 形态）。</summary>
        bool ITimeSpanDialect.SupportsTimeSpanAsTime
        {
            get { return true; }
        }

        /// <summary>替身的 DateTimeOffset 载体：原生（偏移保留）。</summary>
        DateTimeOffsetStorage IDateTimeOffsetDialect.DateTimeOffsetStorage
        {
            get { return _dateTimeOffsetStorage; }
        }

        /// <summary>参数前缀。virtual：<c>ColonPrefixDialect</c> 要模拟 Oracle 的 <c>:</c>（P37）。</summary>
        public virtual string ParameterPrefix
        {
            get { return "@"; }
        }

        /// <summary>
        /// IN 列表元素上限。默认 2100（五家里 SQL Server 最严的那个量级）。
        /// <para>virtual：<c>ChunkLimitTestDialect</c> 要把它调小，才能和「语句参数上限」拉开差距 ——
        /// 两者混用时用例才有区分力（P37）。</para>
        /// </summary>
        public virtual int MaxInParameterCount
        {
            get { return 2100; }
        }

        /// <summary>标识符（表名/列名/列别名）上限（P29）。</summary>
        public int MaxIdentifierLength
        {
            get { return _maxIdentifierLength; }
        }

        public TestDialect()
            : this(true)
        {
        }

        /// <summary>
        /// 可配替身：<paramref name="supportsMultiTableDml"/> = false 时关掉
        /// <c>SupportsMultiTableUpdate</c> / <c>SupportsMultiTableDelete</c> 两位，
        /// 用于验证多表 DML 的**构建期方言门禁**（P21）。
        /// <para>
        /// ⚠️ 不能靠原地改五家 provider 的能力位造这个反例 ——
        /// 五家 <c>XxxDialect.Capabilities</c> 都返回**静态单例**且属性 public set，
        /// 改了会跨测试泄漏（xUnit 并行）。本替身的 <c>Capabilities</c> 是**实例级**，
        /// 每位测试自己 new 一个，天然隔离。
        /// </para>
        /// </summary>
        /// <param name="supportsMultiTableDml">多表 UPDATE/DELETE 能力位。</param>
        /// <param name="maxIdentifierLength">
        /// 标识符长度上限（P29）；默认 30。传 0 表示不限制（等价于 SQLite 形态）。
        /// </param>
        /// <param name="supportsProcOutParameter">
        /// 存储过程 OUT 参数能力位（P32）；默认 <c>false</c>（替身原先就是 false，
        /// 故既有用例行为不变）。开它是为了让 Core 层能测
        /// <c>ProcBuilder.ExecuteWithOutput</c> 的 NULL 守卫 ——
        /// 那条守卫在能力位关闭时<b>走不到</b>（先抛「不支持」）。
        /// </param>
        /// <param name="recursiveUnionDistinct">
        /// 递归边界用<b>去重 <c>UNION</c></b> 是否合法（V41）；默认 <c>true</c>。
        /// <para>
        /// 替身取「能力齐备、不模拟方言差异」形态 ⇒ 放行；方言差异由 provider 的能力位
        /// 在 R2 守卫里生效（SS / Oracle 此位为 <c>false</c> ⇒ 边界用 <c>UNION</c> 构建期抛）。
        /// 关掉它，Core 层才能构造出「SS / Oracle 形态」来验证那条否决。
        /// </para>
        /// <para>
        /// ⚠️ 替身原先未设此位（默认 <c>false</c>，恰等于最严方言）。改默认为 <c>true</c> 是安全的：
        /// 本库此前<b>没有任何读点</b>读它（V41 起 R2 守卫是第一个），且 Core 既有用例里
        /// 以 <c>Union</c> 作 CTE 边界的有 <b>0 处</b> —— 故对既有用例零行为影响。
        /// </para>
        /// </param>
        /// <param name="supportsMultipleRecursiveMembers">
        /// 是否允许<b>多个递归成员</b>（V43 · R4）；默认 <c>true</c>。
        /// <para>
        /// 与 <paramref name="recursiveUnionDistinct"/> 同取「替身 = 能力齐备、不模拟方言差异」
        /// 形态 ⇒ 放行；真实方言差异由 provider 的能力位生效
        /// （PG / Oracle 此位为 <c>false</c> ⇒ 追加第 2 个自引用体时构建期抛）。
        /// 关掉它，Core 层才能构造出「PG / Oracle 形态」来验证那条否决。
        /// </para>
        /// <para>
        /// ⚠️ 改默认为 <c>true</c> 同样安全：该位在替身里<b>原先从未被设置</b>
        /// （bool 默认 <c>false</c>），且本库此前<b>零读取点</b>（V43 起 R4 守卫是第一个）；
        /// 全量测试里「同一 CTE 出现多个自引用体」的既有用例有 <b>0 处</b> ⇒ 零行为影响。
        /// </para>
        /// </param>
        /// <param name="setOperationGrouping">
        /// 集合运算操作数的分组模型（V44）；默认
        /// <see cref="SetOperationGroupingModel.IntersectTighter"/>。
        /// <para>
        /// 改默认安全：该模型 V44 才引入（此前不存在），而 <c>IntersectTighter</c> 档与旧判据
        /// 在既有 Core 用例覆盖的形态上<b>逐字符等价</b> —— 全库唯一锁定嵌套的
        /// <c>链式混用_嵌套加括号</c>（<c>(q1 ∪ q2) ∩ (q3 − q4)</c>）在标准档下仍保留两侧括号。
        /// 传 <c>FlatNoParentheses</c> 可在 Core 层构造「不许括号的方言」验证构建期否决。
        /// </para>
        /// </param>
        public TestDialect(
            bool supportsMultiTableDml,
            int maxIdentifierLength = 30,
            bool supportsProcOutParameter = false,
            bool recursiveUnionDistinct = true,
            bool supportsMultipleRecursiveMembers = true,
            SetOperationGroupingModel setOperationGrouping = SetOperationGroupingModel.IntersectTighter,
            bool supportsBinaryEquality = true,
            DateOnlyStorage dateOnlyStorage = DateOnlyStorage.Native,
            TimeOnlyStorage timeOnlyStorage = TimeOnlyStorage.Native,
            TimeSpanStorage timeSpanStorage = TimeSpanStorage.Ticks,
            DateTimeOffsetStorage dateTimeOffsetStorage = DateTimeOffsetStorage.Native,
            bool supportsStoredProcedure = true,
            bool supportsRollup = true,
            bool supportsCube = true,
            bool supportsGroupingSets = true,
            bool supportsRollupWithPlainColumns = true)
        {
            _maxIdentifierLength = maxIdentifierLength;
            SetOperationGrouping = setOperationGrouping;
            Capabilities = new DialectCapabilities();
            Capabilities.SupportsApply = true;
            Capabilities.SupportsRecursiveWith = true;
            Capabilities.SupportsWindowFunction = true;
            Capabilities.RecursiveUnionDistinct = recursiveUnionDistinct;
            Capabilities.SupportsMultipleRecursiveMembers = supportsMultipleRecursiveMembers;

            // D178：替身取「能力齐备」形态（二进制列可以按值比较）。
            // 传 false 可在 Core 层构造「Oracle 形态」验证 BinaryComparisonGuard 的构建期否决。
            Capabilities.SupportsBinaryEquality = supportsBinaryEquality;

            // D182：日期 / 时刻的存储形态（替身默认「驱动原生支持」，可切成 Oracle 形态验证转换）。
            _dateOnlyStorage = dateOnlyStorage;
            _timeOnlyStorage = timeOnlyStorage;
            _timeSpanStorage = timeSpanStorage;
            _dateTimeOffsetStorage = dateTimeOffsetStorage;
            Capabilities.SupportsMultiTableUpdate = supportsMultiTableDml;
            Capabilities.SupportsMultiTableDelete = supportsMultiTableDml;
            Capabilities.SupportsProcOutParameter = supportsProcOutParameter;

            // D212：替身默认「有存储过程」—— 与本类其余「能力齐备」的取向一致。
            // 想验证「没有存储过程」的门禁，用构造函数最后那个开关关掉它，
            // **而不是**去改方言名字：门禁读的就是这一位（那正是 D212 要证明的事）。
            Capabilities.SupportsStoredProcedure = supportsStoredProcedure;

            // D222：替身默认「三种分组元素都有」—— 与本类「能力齐备」的取向一致；
            // 想验证「方言不支持 → 构建期否决」，直接把这三位置 false（而不是改方言名）。
            Capabilities.SupportsRollup = supportsRollup;
            Capabilities.SupportsCube = supportsCube;
            Capabilities.SupportsGroupingSets = supportsGroupingSets;
            Capabilities.SupportsRollupWithPlainColumns = supportsRollupWithPlainColumns;

            // V22：Core 测试方言取"能力齐备"形态 —— 本替身不模拟方言差异，
            // RIGHT/FULL JOIN 的构建期否决由各方言 provider 的能力位 + JoinCapabilityGuard 负责，
            // 这里必须放行，否则 Core 的 JOIN 用例会被自己的测试方言拦掉。
            Capabilities.SupportsRightJoin = true;
            Capabilities.SupportsFullJoin = true;

            // V22 S3：同理，替身不模拟"CTE × DML 组合"的方言差异，一律放行 ——
            // 真实的构建期否决由各方言能力位负责，替身只服务于 Core 层的行为验证。
            Capabilities.SupportsDmlStatementWith = true;
            Capabilities.SupportsDmlOnCte = true;

            // V32：本替身实现了 IOutputDialect（见类型声明）—— 能力位必须跟上。
            // ⚠️ 漏开这一位时 OutputCapabilityGuard 会抛「能力自相矛盾」，
            //    这是它设计内的自洽性校验（能力矩阵必须等于「实际能调到的 API」）。
            //    SS 的 OUTPUT 专有形态 ⇒ 开 SupportsOutput，Returning 保持 false（互斥语义，D56）。
            Capabilities.SupportsOutput = true;

            // D197：替身取「能力齐备」形态 —— DEFAULT 关键字在 DML 值位可用。
            // SQLite 的构建期否决由 provider 方言在 Dialect 侧覆盖。
            Capabilities.SupportsSetDefault = true;

            // 同理：全默认行取 SQL Server / PG 的省略列形态（替身不模拟方言差异）。
            Capabilities.InsertDefaultValuesForm = InsertDefaultValuesForm.OmitColumns;
        }

        public string QuoteIdentifier(string name)
        {
            return "\"" + name.Replace("\"", "\"\"") + "\"";
        }

        public string SelectPagination(int take)
        {
            return " LIMIT " + take;
        }

        public string SelectPagination(int skip, int take)
        {
            return " LIMIT " + take + " OFFSET " + skip;
        }

        public string LikeEscapeClause(char escapeChar)
        {
            return " ESCAPE '\\'";
        }

        public string RenderFunction(SqlFunction function, IList<string> arguments, IList<object> metaArguments)
        {
            // 只实现测试会命中的函数族，其余走 default 抛（诚实失败）。
            switch (function)
            {
                case SqlFunction.Coalesce: return "COALESCE(" + string.Join(", ", arguments) + ")";
                case SqlFunction.NullIf: return "NULLIF(" + string.Join(", ", arguments) + ")";
                // D222：替身只做标准形态；「哪些方言没有它」由真实方言的能力位 + 真库覆盖。
                case SqlFunction.Grouping: return "GROUPING(" + string.Join(", ", arguments) + ")";
                // D214：替身只关心「实参有没有被完整展开」，NULL 语义的方言改写由 Dialect 侧覆盖。
                case SqlFunction.Greatest: return "GREATEST(" + string.Join(", ", arguments) + ")";
                case SqlFunction.Least: return "LEAST(" + string.Join(", ", arguments) + ")";
                // 替身取 SQL Server / MySQL / PG / Oracle 的形态（SQLite 才是 ||）；
                // Core 层只需断言「+ 拼接译成了函数」这一事实，方言差异由 Dialect 侧覆盖。
                case SqlFunction.Concat: return "CONCAT(" + string.Join(", ", arguments) + ")";
                case SqlFunction.Length: return "LENGTH(" + string.Join(", ", arguments) + ")";
                case SqlFunction.Lower: return "LOWER(" + string.Join(", ", arguments) + ")";
                case SqlFunction.Upper: return "UPPER(" + string.Join(", ", arguments) + ")";
                // D363：替身取原生形态（Oracle / SQLite 的展开式由 Dialect 侧覆盖）。
                case SqlFunction.Reverse: return "REVERSE(" + string.Join(", ", arguments) + ")";
                case SqlFunction.Substring: return "SUBSTR(" + string.Join(", ", arguments) + ")";
                case SqlFunction.Now: return "NOW()";
                case SqlFunction.UtcNow: return "UTC()";
                case SqlFunction.DateAdd: return "DATEADD(" + string.Join(", ", arguments) + ")";
                case SqlFunction.DateDiff: return "DATEDIFF(" + string.Join(", ", arguments) + ")";
                // ★ V81f：把 metaArguments 里的 DateUnit 也渲染出来（`DATEPART(year, x)`）。
                //   修前这里忽略元数据，Core 层就**看不见单位**——`.Month` 误翻成 year 也检验不出来。
                case SqlFunction.DatePart: return "DATEPART(" + FirstMeta(metaArguments) + ", " + string.Join(", ", arguments) + ")";
                case SqlFunction.DateTrunc: return "DATETRUNC(" + string.Join(", ", arguments) + ")";
                case SqlFunction.EoMonth: return "EOMONTH(" + string.Join(", ", arguments) + ")";
                default:
                    throw new WaahDBL.NotSupportedException(
                        "测试方言不支持函数族 " + function + "。", "标量函数", Name, null);
            }
        }

        /// <summary>取第一个元数据实参的小写文本（DateUnit.Year → year）；没有则空。</summary>
        private static string FirstMeta(IList<object> metaArguments)
        {
            if (metaArguments == null || metaArguments.Count == 0)
            {
                return "";
            }

            return System.Convert.ToString(metaArguments[0], System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
        }

        public string RenderOutputClause(IList<OutputColumn> columns)
        {
            // 测试方言取 SQL Server 形态：OUTPUT inserted.x, deleted.y。
            List<string> parts = new List<string>(columns.Count);
            for (int i = 0; i < columns.Count; i++)
            {
                OutputColumn column = columns[i];
                string text = column.PseudoTable + "." + column.ColumnName;
                if (!string.IsNullOrEmpty(column.Alias))
                {
                    text += " AS " + column.Alias;
                }

                parts.Add(text);
            }

            return " OUTPUT " + string.Join(", ", parts);
        }

        // ─────────────────────────── 事务翻译（供事务测试） ───────────────────────────
        // ★ P22（Bug1 甲案）：原 TranslateBegin 已删除 —— 「开事务」由 ADO.NET 的
        //   DbConnection.BeginTransaction 权威管理（见 WaahDBLContext.BeginTransaction），
        //   替身不再提供、也不再被调用。

        public string TranslateSavepoint(string name)
        {
            return "SAVEPOINT " + name;
        }

        public string TranslateRollbackToSavepoint(string name)
        {
            return "ROLLBACK TO SAVEPOINT " + name;
        }

        public string TranslateReleaseSavepoint(string name)
        {
            return "RELEASE SAVEPOINT " + name;
        }

        // ─────────────────────────── 渲染器供给 ───────────────────────────

        /// <summary>
        /// Core 单测自己带一台渲染器（见 <see cref="TestQueryRenderer"/>）。
        /// SQL 生成已归 provider，Core 不再内置任何渲染器 ——
        /// 桩方言必须自己声明供给，否则 <c>WaahDBLContext</c> 会直接抛错。
        /// </summary>
        public IQueryRenderer CreateRenderer()
        {
            return new TestQueryRenderer(this);
        }
    }
}
