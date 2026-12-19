using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>
    /// SQLite 方言实现。
    /// <para>
    /// <b>数据驱动（D38）的样子</b>：本类里没有 visitor、没有节点类型判断，
    /// 只有"标志表 + 标识符引用 + 分页模板 + 渲染开关"。
    /// 剩余四个 provider 照此结构填表即可——写完一个，四个是抄。
    /// </para>
    /// <para>
    /// ⚠️ <b>不实现 <see cref="IIdentifierDialect"/></b>：SQLite 对标识符长度没有上限，
    /// 而「不实现 = 不限制」正是该接口的约定 —— 这不是漏做（P29）。
    /// </para>
    /// </summary>
    public sealed partial class SqliteDialect
        : IDialect, IFunctionDialect, IOutputDialect, ISavepointDialect,
          ISetOperationGroupingDialect, IQueryRendererProvider, ISchemaCollapseDialect,
          IDecimalStorageDialect, IStatementParameterLimitDialect
    {
        /// <summary>方言名（注册表键）。</summary>
        public const string DialectName = "Sqlite";

        /// <summary>
        /// 是否把 <c>schema.table</c> 折叠成单个标识符 <c>schema_table</c>（默认 <c>false</c>）。
        /// <para>
        /// <b>背景</b>：SQLite 没有 schema 层，<c>"schema"."table"</c> 会被解析成「ATTACH 数据库名.表名」
        /// （<c>main.person</c>），而非「命名空间.表」。沿用 SQL Server 的多 schema 结构时，
        /// 正确做法是折叠：<c>[Table("person", Schema = "person")]</c> 渲染成 <c>"person_person"</c>
        /// 单标识符，靠表名前缀区分来源 schema。
        /// </para>
        /// <para>
        /// 置 <c>true</c> 后，渲染器把 schema 并进表名；列引用、JOIN 右表、表池成员全部走
        /// 同一折叠规则（单点收敛在 <c>RenderTableSource</c>）。
        /// </para>
        /// <para>
        /// <b>作用域</b>：这是<b>连接/方言级</b>行为，不是单张表的差异——同一批表要么全折叠、
        /// 要么全不折叠。因此放在方言上而非 <c>[Table]</c> 特性上。
        /// </para>
        /// </summary>
        public bool CollapseSchemaIntoTablename { get; set; }

        /// <summary>
        /// <see cref="ISchemaCollapseDialect"/> 的显式实现 —— 转发到
        /// <see cref="CollapseSchemaIntoTablename"/>，让核心层的「相关子查询表名限定符」
        /// 与渲染器的折叠规则<b>同源</b>，不会两处漂移。
        /// </summary>
        bool ISchemaCollapseDialect.CollapsesSchemaIntoTableName
        {
            get { return CollapseSchemaIntoTablename; }
        }

        /// <summary>
        /// SQLite 没有十进制类型：数值只有 INTEGER / REAL，本库建表把金额列建成 REAL。
        /// 故 <c>decimal</c> 参数必须按 REAL（<c>DbType.Double</c>）绑定 —— 否则
        /// <c>Microsoft.Data.Sqlite</c> 会把它绑成 TEXT，导致「表达式 &gt; decimal 参数」
        /// 按类型序比较恒 false（静默返回空）。详见 <see cref="IDecimalStorageDialect"/>。
        /// </summary>
        bool IDecimalStorageDialect.StoresDecimalAsReal
        {
            get { return true; }
        }

        /// <summary>
        /// 建一个本方言自己的语句渲染器。
        /// <para>
        /// SQLite 的 SQL 怎么拼、词序怎么排，由 <see cref="SqliteRenderer"/> 决定；
        /// Core 只在需要时经 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
        /// </para>
        /// <para>
        /// <b>现状</b>：实现由 SQL Server 的渲染器整体复制而来，内部仍读本方言的
        /// <c>Switches</c> 做分流；下一步按 SQLite 形态就地收敛（<c>RETURNING</c> 须排在
        /// <c>ORDER BY</c> 之前等）。
        /// </para>
        /// <para>
        /// 每次调用返回<b>新实例</b>：渲染器持有输出缓冲与参数表，是可变对象；
        /// 而方言实例是无状态可共享的（见 <see cref="IQueryRendererProvider"/> 的说明）。
        /// </para>
        /// </summary>
        /// <returns>新的渲染器实例。</returns>
        public IQueryRenderer CreateRenderer()
        {
            return new SqliteRenderer(this);
        }

        /// <summary>方言名。</summary>
        public string Name
        {
            get { return DialectName; }
        }

        /// <summary>能力标志集。</summary>
        public DialectCapabilities Capabilities
        {
            get { return SqliteCapabilities.Instance; }
        }

        /// <summary>
        /// 集合运算操作数的分组模型（V44）：<b>全同级、左到右，且文法里没有括号档</b>。
        /// <para>
        /// 原文：「the components of a compound SELECT must be <b>simple SELECT statements</b>」
        /// —— 文法里没有 <c>( query_expression )</c> 这一档；3 个及以上成员的分组是
        /// 「they group from left to right … (A op B op C) is processed as ((A op B) op C)」。
        /// </para>
        /// <para>
        /// ⇒ 左侧操作数恒可平铺（左结合把它固定在最左）；右侧操作数只在"同族可结合"时可平铺，
        /// 其余形态无法用 SQL 表达，由
        /// <see cref="WaahDBL.Expressions.SetOperationParenthesisGuard"/> 在构建期拦下。
        /// </para>
        /// </summary>
        public SetOperationGroupingModel SetOperationGrouping
        {
            get { return SetOperationGroupingModel.FlatNoParentheses; }
        }

        /// <summary>参数前缀。SQLite 走 ADO.NET 的命名参数，用 <c>@</c>。</summary>
        public string ParameterPrefix
        {
            get { return "@"; }
        }

        /// <summary>
        /// SQLite 的 <c>IN</c> 列表元素上限 = <b>32766</b>（= 语句参数上限，SQLite 没有 Oracle 那种
        /// 「单个列表只能写 1000 个表达式」的限制）。
        /// <para>
        /// <b>这里曾经写 999，是误读</b>：<c>SQLITE_MAX_VARIABLE_NUMBER</c> 从 3.32.0 起默认 32766
        /// （此前 999）；而那个 999 <b>从来就是「整条语句的宿主参数总数」</b>，不是 IN 专属上限。
        /// 结果就是「IN 999 / 语句 32766」自相矛盾，并且把 1000–32766 个元素的 IN <b>在构建期误拒</b>。
        /// </para>
        /// <para>
        /// <b>真库实测（2026-11-10，SQLite 3.41.2 + Microsoft.Data.Sqlite）</b>：
        /// 999 / 1000 / 1500 / 5000 / 32766 个参数<b>全部执行成功</b>（32766 约 4 秒，
        /// 主要是绑参开销）；32767 报 <c>too many SQL variables</c>。
        /// </para>
        /// <para>
        /// 取满 32766 而不是「留一半」的依据：语句总量另有
        /// <c>EnsureParameterCountWithinStatement</c> 在渲染后整体校验，
        /// IN 用满再叠加别的参数会在那里以「整条语句超限」的报文挡下 —— 不会变成运行期错误。
        /// </para>
        /// </summary>
        public int MaxInParameterCount
        {
            get { return 32766; }
        }

        /// <summary>
        /// 单条语句的绑定参数上限 = <b>32766</b>（<c>SQLITE_MAX_VARIABLE_NUMBER</c> 自 3.32.0 起的默认值；
        /// 本项目 SQLite 基线是 3.39.0，已高于该版本）。
        /// <para>
        /// ⚠️ 3.32.0 之前这个默认值是 999，且它<b>管的是整条语句</b>（不是 IN 列表）——
        /// 早先的注释把它说成「只约束 IN 列表规模」，属误读，已更正。
        /// </para>
        /// </summary>
        int IStatementParameterLimitDialect.MaxStatementParameterCount
        {
            get { return 32766; }
        }

        /// <summary>
        /// 引用标识符：双引号包裹，内部双引号按 ANSI 规则翻倍。
        /// </summary>
        /// <param name="name">原始标识符。</param>
        /// <returns>已引用形态。</returns>
        public string QuoteIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("标识符不能为空。", "name");
            }

            return "\"" + name.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>
        /// 只取前 N 行。
        /// </summary>
        /// <param name="take">行数。</param>
        /// <returns>SQL 片段。</returns>
        public string SelectPagination(int take)
        {
            return " LIMIT " + take.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 跳过 N 行取 M 行。SQLite 的 OFFSET 必须跟在 LIMIT 之后（不能单独出现）。
        /// </summary>
        /// <param name="skip">跳过的行数。</param>
        /// <param name="take">取的行数。</param>
        /// <returns>SQL 片段。</returns>
        public string SelectPagination(int skip, int take)
        {
            return " LIMIT " + take.ToString(CultureInfo.InvariantCulture)
                + " OFFSET " + skip.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// LIKE 的 ESCAPE 子句。SQLite 标准形态 <c>ESCAPE '\'</c>。
        /// <para>
        /// ⚠️ SQLite 的 LIKE 默认<b>大小写不敏感</b>（仅 ASCII 范围内），与 PG/Oracle 不同，
        /// 这点已在主计划 §4.17.1 声明为"大小写行为随方言"。
        /// </para>
        /// </summary>
        /// <param name="escapeChar">转义字符。</param>
        /// <returns>SQL 片段。</returns>
        public string LikeEscapeClause(char escapeChar)
        {
            return " ESCAPE '" + escapeChar + "'";
        }

        /// <summary>
        /// 标量函数名翻译（SQLite 方言）。
        /// </summary>
        /// <param name="function">函数族。</param>
        /// <param name="arguments">已渲染的实参。</param>
        /// <param name="metaArguments">非表达式元数据实参（枚举常量等），可为 null。</param>
        /// <returns>函数调用文本。</returns>
        public string RenderFunction(SqlFunction function, IList<string> arguments, IList<object> metaArguments)
        {
            switch (function)
            {
                case SqlFunction.Coalesce: return "COALESCE(" + Join(arguments) + ")";
                // D214：SQLite 没有 GREATEST/LEAST，但**多参** max()/min() 就是它（标量，不是聚合）。
                // NULL 语义与标准一致：任一实参 NULL ⇒ NULL（3.41.2 实测 max(10,NULL,5) 得 NULL）。
                // ⚠️ 单参 max(x) 会被解析成聚合函数（跨行），构建期已拦掉「只有一个实参」的写法。
                case SqlFunction.Greatest: return "max(" + Join(arguments) + ")";
                case SqlFunction.Least: return "min(" + Join(arguments) + ")";
                case SqlFunction.NullIf: return "NULLIF(" + Join(arguments) + ")";
                case SqlFunction.Length: return "LENGTH(" + Join(arguments) + ")";
                case SqlFunction.Lower: return "LOWER(" + Join(arguments) + ")";
                case SqlFunction.Upper: return "UPPER(" + Join(arguments) + ")";
                case SqlFunction.TrimEnd: return "RTRIM(" + Join(arguments) + ")";
                case SqlFunction.TrimStart: return "LTRIM(" + Join(arguments) + ")";
                case SqlFunction.Trim: return "TRIM(" + Join(arguments) + ")";
                case SqlFunction.Left: return "SUBSTR(" + arguments[0] + ", 1, " + arguments[1] + ")";
                case SqlFunction.Right: return "SUBSTR(" + arguments[0] + ", -" + arguments[1] + ")";
                case SqlFunction.CharIndex: return "INSTR(" + arguments[1] + ", " + arguments[0] + ")";
                case SqlFunction.Replace: return "REPLACE(" + Join(arguments) + ")";
                // ★ D363：SQLite 没有 REVERSE() ⇒ 用「递归 CTE 逐字符累加」展开（真库实测 'abc中' → '中cba'）。
                //   ★ 刻意**不用 group_concat**：它的拼接顺序没有 ORDER BY 保证
                //     （聚合函数的 ORDER BY 要 3.44+，不在本库基线内），换执行计划就可能给出错顺序 ——
                //     那属于「不稳定」。累加式只在最后取 i = 0 那一行，**与输出行顺序无关**。
                //   ★ NULL 语义：LENGTH(NULL) 是 NULL ⇒ 递归条件 NULL > 0 为假 ⇒ 只剩非递归行 (NULL, '')
                //     ⇒ 最后 WHERE i = 0 不成立 ⇒ 标量子查询给 NULL，与其余四家一致。
                //   ★ 代价：n 个字符生成 n+1 行递归（长串会慢）；CTE 名只被自身递归引用，
                //     即使外层有同名 CTE 也只是被遮蔽，不会误用。
                case SqlFunction.Reverse:
                    return "(WITH RECURSIVE waahdbl_reverse_rec(i, acc) AS ("
                        + "SELECT LENGTH(" + arguments[0] + "), ''"
                        + " UNION ALL "
                        + "SELECT i - 1, acc || SUBSTR(" + arguments[0] + ", i, 1)"
                        + " FROM waahdbl_reverse_rec WHERE i > 0)"
                        + " SELECT acc FROM waahdbl_reverse_rec WHERE i = 0)";
            // ★ D360：SQLite <b>没有</b> LPAD/RPAD ⇒ 展开。
            //   填充块 = REPLACE(HEX(ZEROBLOB(n)), '00', pad)：n 个 '00' 换成 pad，
            //   得到 n*len(pad) 个字符（≥ n），足够铺满。
            //   ★ 补的是填充块的<b>前缀</b>（SUBSTR(block, 1, n - LENGTH(s))）。
            //     用「整串拼起来再取尾部」的写法在填充串长度 > 1 时会给出后缀 ——
            //     Lpad("ab", 5, "xy") 得到 "yxyab"（正确是 "xyxab"）。
            //   ★ CASE 不可省：len(s) ≥ n 时语义是「截断到<b>前</b> n 个」（裸 SUBSTR(x, -n) 会保留尾部），
            //     且 n=0 时只有 SUBSTR(x, 1, 0) 是空串。
            case SqlFunction.Lpad:
                return "CASE WHEN LENGTH(" + arguments[0] + ") >= " + arguments[1]
                    + " THEN SUBSTR(" + arguments[0] + ", 1, " + arguments[1] + ")"
                    + " ELSE SUBSTR(REPLACE(HEX(ZEROBLOB(" + arguments[1] + ")), '00', "
                    + arguments[2] + "), 1, " + arguments[1] + " - LENGTH(" + arguments[0] + ")) || "
                    + arguments[0] + " END";
            case SqlFunction.Rpad:
                return "CASE WHEN LENGTH(" + arguments[0] + ") >= " + arguments[1]
                    + " THEN SUBSTR(" + arguments[0] + ", 1, " + arguments[1] + ")"
                    + " ELSE " + arguments[0] + " || SUBSTR(REPLACE(HEX(ZEROBLOB(" + arguments[1]
                    + ")), '00', " + arguments[2] + "), 1, " + arguments[1] + " - LENGTH("
                    + arguments[0] + ")) END";
                case SqlFunction.Substring: return "SUBSTR(" + Join(arguments) + ")";
                case SqlFunction.Round: return "ROUND(" + Join(arguments) + ")";
                case SqlFunction.Abs: return "ABS(" + Join(arguments) + ")";
                case SqlFunction.Sqrt: return "SQRT(" + Join(arguments) + ")";
                case SqlFunction.Exp: return "EXP(" + Join(arguments) + ")";
                // ★ SQLite 的 log(x) 是**以 10 为底**，ln(x) 才是自然对数（D338）——
                //   与 SQL Server / MySQL 的 LOG 语义相反。
                case SqlFunction.Log: return "LN(" + Join(arguments) + ")";
                case SqlFunction.Sign: return "SIGN(" + Join(arguments) + ")";
                // ★ SQLite **没有 TRUNC/TRUNCATE**（D339）—— 唯一的通用手段是 CAST，而 CAST 就是
                //   朝零截断（`CAST(-1.9 AS INTEGER)` = -1 ✅ 与 C# 的 Trunc 一致）。
                //   0 位直接用 CAST；n 位靠 `CAST(x * 10^n AS INTEGER) / 10^n`。
                //   ⚠️ 两个边界：① n 必须是渲染期能解析的整数字面量（参数化的 n 表达不出来）；
                //                ② 浮点乘法有精度边界（`0.29 * 100` 可能得 28.999… ⇒ 截成 0.28）。
                //                  这是 SQLite 用 REAL 存小数的固有限制，不是本库的展开写错。
                case SqlFunction.Trunc:
                    if (arguments.Count == 1)
                    {
                        return "CAST(" + arguments[0] + " AS INTEGER)";
                    }

                    // ★ 位数在表达式树里是**常量**，但翻译器把它参数化了（拿到的是 `@p0` 而不是 `2`）——
                    //   所以渲染期算不出 `10^n`。改用 <c>POWER(10, n)</c> 在**数据库里**算，
                    //   参数可以重复引用，不需要字面量。
                    //   ⚠️ 代价：SQLite 的 <c>POWER</c> 需要 3.35+ 且编译时开
                    //      <c>SQLITE_ENABLE_MATH_FUNCTIONS</c>。不满足时报的是
                    //      「no such function: POWER」—— 那属于**能力位缺失**，不是本库写错。
                    //   ⚠️ 精度：`CAST(x * 10^n AS INTEGER)` 依赖浮点乘法的可表示性，
                    //      `0.29 * 100` 这类值可能落在 28.999… 一侧 ⇒ 差 1 个最小单位。
                    //      这是 SQLite 用 REAL 存小数的固有限制。
                    return "(CAST((" + arguments[0] + ") * POWER(10, " + arguments[1]
                        + ") AS INTEGER) / POWER(10, " + arguments[1] + "))";
                case SqlFunction.Ceiling: return "CEIL(" + Join(arguments) + ")";
                case SqlFunction.Floor: return "FLOOR(" + Join(arguments) + ")";
                case SqlFunction.Power: return "POWER(" + Join(arguments) + ")";
                case SqlFunction.Mod: return "(" + arguments[0] + " % " + arguments[1] + ")";
                // 拼接：SQLite 的 `||` 遇 NULL 返回 NULL，而 C# 的 `null + "x"` 得 "x"
                // ⇒ 每个操作数先 IFNULL(x, '')，再 ||（D139）。
                case SqlFunction.Concat: return RenderConcat(arguments);
                case SqlFunction.Cast: return RenderCast(arguments, metaArguments);
                case SqlFunction.FormatDate: return RenderFormatDate(arguments, metaArguments);
                // ★ 用 strftime 取毫秒（D179 真库实测）：datetime('now') 只到**秒**
                //   （返回 'YYYY-MM-DD HH:MM:SS'），另四家都带毫秒。%f 输出 'SS.SSS'，
                //   故格式串是 %H:%M:%f —— 最终仍是 'YYYY-MM-DD HH:MM:SS.SSS'，可被 DateTime.Parse 读回。
                case SqlFunction.Now: return "strftime('%Y-%m-%d %H:%M:%f','now','localtime')";
                case SqlFunction.UtcNow: return "strftime('%Y-%m-%d %H:%M:%f','now')";
                case SqlFunction.DateAdd: return RenderDateAdd(arguments, metaArguments);
                case SqlFunction.DateDiff: return RenderDateDiff(arguments, metaArguments);
                case SqlFunction.DatePart: return RenderDatePart(arguments, metaArguments);
                case SqlFunction.DateTrunc: return RenderDateTrunc(arguments, metaArguments);
                case SqlFunction.EoMonth: return "date(" + arguments[0] + ", 'start of month', '+1 month', '-1 day')";
                default:
                    throw new NotSupportedException(
                        "SQLite 方言不支持函数族 " + function + "。",
                        "标量函数",
                        DialectName,
                        null);
            }
        }

        private static string Join(IList<string> arguments)
        {
            return string.Join(", ", arguments);
        }

        /// <summary>
        /// 字符串拼接：<c>IFNULL(a, '') || IFNULL(b, '')</c>。
        /// <para>
        /// <b>为什么每个操作数都要裹</b>：SQLite 的 <c>||</c> 只要任一侧是 NULL，整个结果就是 NULL；
        /// 而 C# 的 <c>null + "x"</c> 得 <c>"x"</c>（NULL 当空串）。不裹就会「4 家给字符串、
        /// SQLite 给 NULL」，属于静默错值（D139）。
        /// </para>
        /// <para>
        /// <c>''</c> 是<b>结构常量</b>（不是用户数据），按既有惯例直接内联、不进参数表 ——
        /// 否则每次拼接都会多出与操作数同样多的空串参数，白白占参数预算。
        /// </para>
        /// </summary>
        private static string RenderConcat(IList<string> arguments)
        {
            if (arguments.Count == 0)
            {
                return "''";
            }

            StringBuilder builder = new StringBuilder("(");
            for (int i = 0; i < arguments.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(" || ");
                }

                builder.Append("IFNULL(").Append(arguments[i]).Append(", '')");
            }

            builder.Append(')');
            return builder.ToString();
        }

        // ───────── 日期时间 / CAST / 格式化 helper（主计划 §4.14.2 / §4.14.6）─────────

        /// <summary>
        /// CAST：目标种类由 CastTypeMap 裁决，<b>关键词在本方持有</b>。
        /// <para>
        /// SQLite 的 CAST 接受任意类型名，真正起作用的是「类型亲和性」（含 INT → INTEGER、
        /// 含 CHAR/CLOB/TEXT → TEXT、含 REAL/FLOA/DOUB → REAL，其余 NUMERIC）。
        /// 所以这里直接落到四种亲和性关键词，写出来比让读者去推亲和性规则清楚。
        /// </para>
        /// <para>
        /// ⚠️ <b>长度与精度在 SQLite 上被忽略</b>：SQLite 是动态类型，<b>没有定长语义</b>，
        /// 不存在「截断」这回事，因此不是静默降级；但移植代码时要知道这里没生效。
        /// </para>
        /// </summary>
        private static string RenderCast(IList<string> arguments, IList<object> metaArguments)
        {
            Metadata.CastTarget target = Metadata.CastTypeMap.ResolveTarget(metaArguments, DialectName);

            return "CAST(" + arguments[0] + " AS " + CastKeyword(target) + ")";
        }

        /// <summary>CAST 目标关键词（SQLite，按亲和性分类）。</summary>
        private static string CastKeyword(Metadata.CastTarget target)
        {
            switch (target.Kind)
            {
                case Metadata.CastTargetKind.Boolean:
                    return "INTEGER";
                case Metadata.CastTargetKind.String:
                    return "TEXT";
                case Metadata.CastTargetKind.Decimal:
                    return "NUMERIC";
                case Metadata.CastTargetKind.DateTime:
                    return "TEXT";
                case Metadata.CastTargetKind.Int16:
                case Metadata.CastTargetKind.Int32:
                case Metadata.CastTargetKind.Int64:
                    // SQLite 的 INTEGER 就是 64 位，三者同落一处。
                    return "INTEGER";
                case Metadata.CastTargetKind.Single:
                case Metadata.CastTargetKind.Double:
                    return "REAL";
                default:
                    throw new NotSupportedException(
                        "SQLite 方言不认识 CAST 目标种类 " + target.Kind + "。",
                        "CAST",
                        DialectName,
                        null);
            }
        }

        /// <summary>FormatDate：token → SQLite strftime。格式串按 plan §4.14.2 精确匹配。</summary>
        private static string RenderFormatDate(IList<string> arguments, IList<object> metaArguments)
        {
            string format = metaArguments != null && metaArguments.Count > 0 ? (metaArguments[0] as string) : null;

            if (format == "yyyy-MM-dd HH:mm:ss")
            {
                return "strftime('%Y-%m-%d %H:%M:%S', " + arguments[0] + ")";
            }

            if (format == "yyyy-MM-dd")
            {
                return "strftime('%Y-%m-%d', " + arguments[0] + ")";
            }

            // ★ 含毫秒（fff）时不能整段写进格式串（P37）：strftime 的 %f 输出「SS.SSS」
            //   （把秒也带上了），没有 3 位指令 ⇒ 拆成 || 拼接，毫秒用 substr(…,4,3) 取出来。
            if (CSharpDateFormat.HasToken(format, "fff"))
            {
                return RenderWithMilliseconds(format, arguments[0]);
            }

            // ★ 通用路径（P37）：strftime 的格式串（%Y/%m/%d/%H/%M/%S），注意它**格式串在前**。
            string pattern = CSharpDateFormat.Render(
                format,
                MapStrftimeToken,
                CSharpDateFormat.EscapePercent);

            return "strftime(" + CSharpDateFormat.ToSqlLiteral(pattern, false) + ", " + arguments[0] + ")";
        }

        /// <summary>
        /// 把含 <c>fff</c> 的格式串拆成 <c>||</c> 拼接：毫秒用 <c>substr(strftime('%f', x), 4, 3)</c>。
        /// <para>
        /// strftime 的 <c>%f</c> 是 <c>SS.SSS</c>（3+1+3 字符）：第 4 位起正好是毫秒的 3 位数字。
        /// </para>
        /// </summary>
        private static string RenderWithMilliseconds(string format, string argument)
        {
            IList<CSharpDateFormat.Segment> segments = CSharpDateFormat.Tokenize(format);
            List<string> pieces = new List<string>();
            StringBuilder current = new StringBuilder();

            for (int i = 0; i < segments.Count; i++)
            {
                CSharpDateFormat.Segment segment = segments[i];

                if (segment.IsToken && segment.Text == "fff")
                {
                    FlushPiece(current, argument, pieces);
                    pieces.Add("substr(strftime('%f', " + argument + "), 4, 3)");
                    continue;
                }

                current.Append(segment.IsToken
                    ? MapStrftimeToken(segment.Text)
                    : CSharpDateFormat.EscapePercent(segment.Text));
            }

            FlushPiece(current, argument, pieces);

            return "(" + string.Join(" || ", pieces.ToArray()) + ")";
        }

        /// <summary>把累积的格式片段落成一次 <c>strftime</c> 调用（空片段跳过）。</summary>
        private static void FlushPiece(StringBuilder current, string argument, List<string> pieces)
        {
            if (current.Length == 0)
            {
                return;
            }

            pieces.Add("strftime(" + CSharpDateFormat.ToSqlLiteral(current.ToString(), false)
                + ", " + argument + ")");
            current.Length = 0;
        }

        /// <summary>C# token → strftime 格式符（★ 分钟是 %M、月份是 %m；这里是 SQLite 的大小写约定）。</summary>
        private static string MapStrftimeToken(string token)
        {
            switch (token)
            {
                case "yyyy": return "%Y";
                case "MM": return "%m";
                case "dd": return "%d";
                case "HH": return "%H";
                case "mm": return "%M";
                case "ss": return "%S";
                default: throw new NotSupportedException("未知的日期 token：" + token, "FormatDate", null, null);
            }
        }

        /// <summary>
        /// DateAdd：SQLite <c>datetime(dt, '±n unit')</c>。modifier 是字符串，n 非常量时仍参数化。
        /// <para>
        /// <b>★ 月 / 年要夹到目标月的最后一天</b>（真库实测 2026-11-08）：
        /// SQLite 的 <c>'1 month'</c> 是「按 30/31 天推进后**规范化**」，不是日历月加法 ——
        /// <c>2024-01-31</c> 加 1 个月会得到 <b>2024-03-02</b>（越过 2 月末再溢出），
        /// 而 SQL Server / PG / MySQL / Oracle <b>四家都给 2024-02-29</b>（夹到月末）。
        /// 这是静默错值，且只在「日 &gt; 28」的日期上出现，测试最容易漏。
        /// </para>
        /// <para>
        /// 夹法：目标月的最后一天 = <c>date(dt,'start of month', (n+1)||' month', '-1 day')</c>。
        /// 若 <c>dt</c> 的「日」大于它，说明目标月放不下这一天 ⇒ 取月末并补回原时间部分
        /// （<c>date(...) || ' ' || time(dt)</c>）；否则走原生 modifier。日 / 时 / 分 / 秒
        /// 不存在这个问题（步长固定）；<b>周</b>另按「×7 天」处理（SQLite 没有 week modifier）。
        /// </para>
        /// </summary>
        private static string RenderDateAdd(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];

            string dt = arguments[0];
            string n = arguments[1];

            if (unit == DateUnit.Month || unit == DateUnit.Year)
            {
                string months = unit == DateUnit.Year ? "(" + n + " * 12)" : n;
                string lastDay = "date(" + dt + ", 'start of month', (" + months + " + 1) || ' month', '-1 day')";

                return "CASE WHEN CAST(strftime('%d', " + dt + ") AS INTEGER)"
                    + " > CAST(strftime('%d', " + lastDay + ") AS INTEGER)"
                    + " THEN " + lastDay + " || ' ' || time(" + dt + ")"
                    + " ELSE datetime(" + dt + ", " + months + " || ' month') END";
            }

            // ★ 周要换成 7 天：SQLite 的 modifier 只有 day/hour/minute/second/month/year，
            //   **没有 week**。旧实现让 Week 落到 DateUnitKeyword 的 default（'day'），
            //   于是 DateAdd(x, 2, Week) 只加了 2 天 —— 静默少 5 倍。
            if (unit == DateUnit.Week)
            {
                return "datetime(" + dt + ", (" + n + " * 7) || ' day')";
            }

            // SQLite modifier 需要字符串（如 '+7 day'）。n 若是参数，用 || 拼出 modifier。
            return "datetime(" + dt + ", " + n + " || ' " + DateUnitKeyword(unit) + "')";
        }

        /// <summary>DateDiff：完整间隔语义，CAST((julianday(b) - julianday(a)) * 86400 / 单位秒数 AS INTEGER)。</summary>
        private static string RenderDateDiff(IList<string> arguments, IList<object> metaArguments)
        {
            ElapsedUnit unit = (ElapsedUnit)metaArguments[0];
            int seconds = SecondsPerUnit(unit);

            if (seconds == 1)
            {
                return "CAST((julianday(" + arguments[1] + ") - julianday(" + arguments[0] + ")) * 86400 AS INTEGER)";
            }

            return "CAST((julianday(" + arguments[1] + ") - julianday(" + arguments[0] + ")) * 86400 / " + seconds + " AS INTEGER)";
        }

        /// <summary>DatePart：SQLite strftime('%Y', dt) 等。</summary>
        /// <summary>
        /// <c>DatePart</c> → <c>CAST(strftime(fmt, x) AS INTEGER)</c>。
        /// <para>
        /// <b>★ 为什么必须 CAST（真库实测，V81f）</b>：SQLite 是动态类型，<c>strftime</c> 返回的是
        /// <b>TEXT</b>（<c>typeof(strftime('%Y', …))</c> = <c>text</c>）。而 SQLite 的跨类型比较规则是
        /// 「整数恒小于文本」，于是 <c>strftime('%Y', dt) = 2026</c> <b>永远是 0（假）</b> ——
        /// 查询<b>静默返回 0 行</b>，不报错。实测：<c>strftime('%Y','2026-11-06') = 2026</c> → 0；
        /// 加 CAST 后 → 1。
        /// </para>
        /// <para>
        /// 这也是契约要求：<c>Sql.Func.DatePart</c> 声明返回 <c>int</c>，返回 TEXT 属于类型违约。
        /// 修前这条一直没被发现，是因为真库日期用例只用 AdventureWorks（SQLite 没有业务库），
        /// 从没在 SQLite 上跑过 <c>DatePart</c>。
        /// </para>
        /// </summary>
        private static string RenderDatePart(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            string format;

            switch (unit)
            {
                case DateUnit.Year: format = "%Y"; break;
                case DateUnit.Month: format = "%m"; break;
                case DateUnit.Day: format = "%d"; break;
                case DateUnit.Hour: format = "%H"; break;
                case DateUnit.Minute: format = "%M"; break;
                case DateUnit.Second: format = "%S"; break;
                default:
                    throw new NotSupportedException(
                        "SQLite 的 DatePart 不支持 Week 单位（strftime 无 ISO 周）。",
                        "DatePart",
                        DialectName,
                        null);
            }

            return "CAST(strftime('" + format + "', " + arguments[0] + ") AS INTEGER)";
        }

        /// <summary>DateTrunc：SQLite date(dt) 截断到日。</summary>
        private static string RenderDateTrunc(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            if (unit == DateUnit.Day)
            {
                return "date(" + arguments[0] + ")";
            }

            throw new NotSupportedException(
                "SQLite 的 DateTrunc 只支持 Day 单位（其余单位需 strftime 往返，语义不稳定）。",
                "DateTrunc",
                DialectName,
                null);
        }

        private static string DateUnitKeyword(DateUnit unit)
        {
            switch (unit)
            {
                case DateUnit.Year: return "year";
                case DateUnit.Month: return "month";
                case DateUnit.Week: return "day";
                case DateUnit.Day: return "day";
                case DateUnit.Hour: return "hour";
                case DateUnit.Minute: return "minute";
                case DateUnit.Second: return "second";
                default: return "day";
            }
        }

        private static int SecondsPerUnit(ElapsedUnit unit)
        {
            switch (unit)
            {
                case ElapsedUnit.Day: return 86400;
                case ElapsedUnit.Hour: return 3600;
                case ElapsedUnit.Minute: return 60;
                case ElapsedUnit.Second: return 1;
                default: return 1;
            }
        }

        /// <summary>
        /// RETURNING 子句（SQLite 3.35+，只有新行，忽略伪表名）。
        /// </summary>
        public string RenderOutputClause(IList<OutputColumn> columns)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(" RETURNING ");

            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                OutputColumn column = columns[i];
                sb.Append(QuoteIdentifier(column.ColumnName));

                if (!string.IsNullOrEmpty(column.Alias))
                {
                    sb.Append(" AS ").Append(QuoteIdentifier(column.Alias));
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// 把本方言注册进 <see cref="DialectRegistry"/>。
        /// <para>
        /// C# 6 无 <c>[ModuleInitializer]</c>（C# 9 特性），provider 无法自动注册，
        /// 必须由使用方显式调用一次；或改用 <c>WaahDBLOptions.Dialect</c> 直接传实例。
        /// </para>
        /// </summary>
        public static void Register()
        {
            DialectRegistry.Register(new SqliteDialect());
        }

        // ─────────────────────────── 事务翻译（主计划 §4.12） ───────────────────────────
        // ★ P22（Bug1 甲案）：原 TranslateBegin 已删除。
        //   「开事务」统一交给 DbConnection.BeginTransaction（ADO.NET 权威）——
        //   SQLite 此前两处都开，实测硬报错 `cannot start a transaction within a transaction`。
        //   SQLite 仅 Serializable，隔离级别无需方言侧翻译。

        /// <summary>SAVEPOINT name。</summary>
        public string TranslateSavepoint(string name)
        {
            return "SAVEPOINT " + name;
        }

        /// <summary>ROLLBACK TO name（SQLite 省略 SAVEPOINT 关键字）。</summary>
        public string TranslateRollbackToSavepoint(string name)
        {
            return "ROLLBACK TO " + name;
        }

        /// <summary>RELEASE name（SQLite 省略 SAVEPOINT 关键字）。</summary>
        public string TranslateReleaseSavepoint(string name)
        {
            return "RELEASE " + name;
        }
    }
}
