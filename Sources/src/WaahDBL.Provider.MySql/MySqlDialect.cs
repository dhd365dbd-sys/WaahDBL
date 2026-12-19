using System;
using System.Collections.Generic;
using System.Text;
using System.Data;
using System.Data.Common;
using System.Globalization;
using MySqlConnector;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// MySQL 方言实现。版本基线 8.0.19（D8）。
    /// <para>
    /// 数据驱动（D38）：本类只有标志表 + 标识符引用 + 分页模板，无 visitor、无节点判断。
    /// </para>
    /// </summary>
    public sealed partial class MySqlDialect
        : IDialect, IIdentifierDialect, IFunctionDialect, ILockDialect, ISavepointDialect,
          IMultiTableDmlJoinTreeDialect, ISetOperationGroupingDialect, IQueryRendererProvider,
          ITruncateDialect, IBulkInsertDialect, IUpdateDeleteBulkDialect, ISchemaCollapseDialect,
          IStatementParameterLimitDialect, IUpsertBulkDialect, IStagingBulkLoadDialect
    {
        /// <summary>方言名（注册表键）。</summary>
        public const string DialectName = "MySql";

        /// <summary>
        /// 是否把 <c>schema.table</c> 折叠成单个标识符 <c>schema_table</c>（默认 <c>false</c>）。
        /// <para>
        /// <b>背景</b>：MySQL 里 <c>schema</c> 与 <c>database</c> 是<b>同一层的同义词</b>
        /// （<c>CREATE SCHEMA</c> 与 <c>CREATE DATABASE</c> 完全等价，都出现在 <c>SHOW DATABASES</c> 里），
        /// 不存在 SQL Server / PostgreSQL 那种「一个 database 内再分多个 schema」的中间层。
        /// 因此 <c>`schema`.`table`</c> 会被解释成「另一个独立 database 里的表」，
        /// 而非「同一库内的命名空间.表」。
        /// </para>
        /// <para>
        /// 沿用 SQL Server 的多 schema 结构时，若真实库采用「单 database + 表名前缀」布局
        /// （所有表建在一个库里，靠 <c>schema_table</c> 命名区分来源），正确做法是折叠：
        /// <c>[Table("person", Schema = "person")]</c> 渲染成 <c>`person_person`</c> 单标识符，
        /// 而不是默认的 <c>`person`.`person`</c>（后者会去另一个 database 里找表，找不到就报错）。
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
        /// 建一个本方言自己的语句渲染器。
        /// <para>
        /// MySQL 的 SQL 怎么拼、词序怎么排，由 <see cref="MySqlRenderer"/> 决定；
        /// Core 只在需要时经 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
        /// </para>
        /// <para>
        /// <b>现状</b>：实现由 SQL Server 的渲染器整体复制而来，内部仍读本方言的
        /// <c>Switches</c> 做分流；下一步按 MySQL 形态就地收敛。
        /// </para>
        /// <para>
        /// 每次调用返回<b>新实例</b>：渲染器持有输出缓冲与参数表，是可变对象；
        /// 而方言实例是无状态可共享的（见 <see cref="IQueryRendererProvider"/> 的说明）。
        /// </para>
        /// </summary>
        /// <returns>新的渲染器实例。</returns>
        public IQueryRenderer CreateRenderer()
        {
            return new MySqlRenderer(this);
        }

        /// <summary>方言名。</summary>
        public string Name
        {
            get { return DialectName; }
        }

        /// <summary>能力标志集。</summary>
        public DialectCapabilities Capabilities
        {
            get { return MySqlCapabilities.Instance; }
        }

        /// <summary>
        /// 集合运算操作数的分组模型（V44）：<b>INTERSECT 绑得更紧</b>。
        /// <para>
        /// 原文：「You should be aware that INTERSECT is evaluated before UNION or EXCEPT.」
        /// 文法也分两级：<c>query_expression_body</c> 管 UNION/EXCEPT，
        /// <c>query_term</c> 管 INTERSECT。
        /// </para>
        /// </summary>
        public SetOperationGroupingModel SetOperationGrouping
        {
            get { return SetOperationGroupingModel.IntersectTighter; }
        }

        /// <summary>
        /// 标识符长度上限：<b>64</b>（超长报 <c>ER_TOO_LONG_IDENT</c>）。
        /// <para>P29 消费点见 <see cref="IIdentifierDialect"/>。</para>
        /// </summary>
        public int MaxIdentifierLength
        {
            get { return 64; }
        }

        /// <summary>参数前缀。MySqlConnector 受理 <c>@</c> 形态。</summary>
        public string ParameterPrefix
        {
            get { return "@"; }
        }

        /// <summary>
        /// <b>IN 列表元素上限 = 32767</b>（= 协议参数上限 65535 的<b>一半</b>）。
        /// <para>
        /// 语义要分清：MySQL 对 <c>IN (…)</c> 列表<b>没有</b>独立于参数的表达式数限制
        /// （那是 Oracle 的 1000 / ORA-01795）；<b>真正的硬限是单条语句的占位符数 ≈ 65535</b>。
        /// 所以这个值是本库的<b>政策上限</b>：取协议上限的一半，留另一半给语句里其它参数
        /// （WHERE 条件、多段 IN、分块余量），也让单条 SQL 不至于长到难以诊断。
        /// </para>
        /// <para>
        /// 本值同时被批量路径当作「单块参数预算」用（见下方的临时表批量灌入）——
        /// 32767 &lt; 65535，仍在协议上限内。真实的包大小限制由 <c>max_allowed_packet</c> 管，
        /// 那不是参数个数问题，本库不做猜测。
        /// </para>
        /// </summary>
        public int MaxInParameterCount
        {
            get { return 32767; }
        }

        /// <summary>
        /// MySQL 协议层的占位符数量上限约 65535；显式声明它是为了让多行 INSERT 分块
        /// 既不越限、也不过度切块。
        /// </summary>
        int IStatementParameterLimitDialect.MaxStatementParameterCount
        {
            get { return 65535; }
        }

        /// <summary>
        /// 引用标识符：反引号包裹，内部反引号翻倍。
        /// <para>
        /// ⚠️ 反引号是 MySQL 方言，不属于 ANSI。若日后需要跨库一致的 DDL 风格可改双引号，
        /// 但当前不生成 DDL，反引号是 MySQL 场景下兼容性最好的选择
        /// （<c>ANSI_QUOTES</c> 模式未开启时双引号会被当作字符串字面量，反引号不受该模式影响）。
        /// </para>
        /// </summary>
        /// <param name="name">原始标识符。</param>
        /// <returns>已引用形态。</returns>
        public string QuoteIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("标识符不能为空。", "name");
            }

            return "`" + name.Replace("`", "``") + "`";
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
        /// 跳过 N 行取 M 行。
        /// <para>
        /// 采用标准形态 <c>LIMIT m OFFSET n</c> 而非 MySQL 专有的 <c>LIMIT n, m</c>——
        /// 两者等价，但前者与其他方言同形，便于读 SQL 时横向对照。
        /// </para>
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
        /// LIKE 的 ESCAPE 子句。MySQL 的 <c>\</c> 本身是默认转义符，
        /// 因此字面量须双写为 <c>ESCAPE '\\'</c>（主计划 §4.17.1）。
        /// </summary>
        /// <param name="escapeChar">转义字符。</param>
        /// <returns>SQL 片段。</returns>
        public string LikeEscapeClause(char escapeChar)
        {
            // escapeChar 恒为 '\'（翻译器统一），此处双写以抵消 MySQL 的字符串字面量转义。
            return " ESCAPE '" + escapeChar + escapeChar + "'";
        }

        /// <summary>
        /// 标量函数名翻译（MySQL 方言）。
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
                // D214：MySQL 的 GREATEST/LEAST 原生就是 SQL 标准语义（任一实参 NULL ⇒ NULL，
                // 真库实测 GREATEST(10,NULL,5) 得 NULL），不需要任何改写。
                // ⚠️ 但它要求 ≥2 个实参（单参报 Incorrect parameter count），构建期已拦。
                case SqlFunction.Greatest: return "GREATEST(" + Join(arguments) + ")";
                case SqlFunction.Least: return "LEAST(" + Join(arguments) + ")";
                case SqlFunction.NullIf: return "NULLIF(" + Join(arguments) + ")";
                // D222：GROUPING(col) —— 只有部分方言有（SQLite 没有，构建期已否决）。
                case SqlFunction.Grouping: return "GROUPING(" + Join(arguments) + ")";
                case SqlFunction.Length: return "CHAR_LENGTH(" + Join(arguments) + ")";
                case SqlFunction.Lower: return "LOWER(" + Join(arguments) + ")";
                case SqlFunction.Upper: return "UPPER(" + Join(arguments) + ")";
                case SqlFunction.TrimEnd: return "RTRIM(" + Join(arguments) + ")";
                case SqlFunction.TrimStart: return "LTRIM(" + Join(arguments) + ")";
                case SqlFunction.Trim: return "TRIM(" + Join(arguments) + ")";
                case SqlFunction.Left: return "LEFT(" + Join(arguments) + ")";
                case SqlFunction.Right: return "RIGHT(" + Join(arguments) + ")";
                case SqlFunction.CharIndex: return "LOCATE(" + arguments[0] + ", " + arguments[1] + ")";
                case SqlFunction.Replace: return "REPLACE(" + Join(arguments) + ")";
                // D362：MySQL 原生 REVERSE 按**字符**倒排（真库实测 'a😀b' → 'b😀a'，
                //   utf8mb4 下中文与 emoji 都不拆）。
                case SqlFunction.Reverse: return "REVERSE(" + Join(arguments) + ")";
            // ★ D360：MySQL 有原生 LPAD/RPAD（按字符；LENGTH 才是字节）。
            case SqlFunction.Lpad: return "LPAD(" + Join(arguments) + ")";
            case SqlFunction.Rpad: return "RPAD(" + Join(arguments) + ")";
                case SqlFunction.Substring: return "SUBSTRING(" + Join(arguments) + ")";
                case SqlFunction.Round: return "ROUND(" + Join(arguments) + ")";
                case SqlFunction.Abs: return "ABS(" + Join(arguments) + ")";
                case SqlFunction.Sqrt: return "SQRT(" + Join(arguments) + ")";
                case SqlFunction.Exp: return "EXP(" + Join(arguments) + ")";
                case SqlFunction.Log: return "LOG(" + Join(arguments) + ")";
                case SqlFunction.Sign: return "SIGN(" + Join(arguments) + ")";
                // ★ MySQL 叫 TRUNCATE（两参都必须给）。
                case SqlFunction.Trunc:
                    return arguments.Count == 1
                        ? "TRUNCATE(" + arguments[0] + ", 0)"
                        : "TRUNCATE(" + Join(arguments) + ")";
                case SqlFunction.Ceiling: return "CEILING(" + Join(arguments) + ")";
                case SqlFunction.Floor: return "FLOOR(" + Join(arguments) + ")";
                case SqlFunction.Power: return "POWER(" + Join(arguments) + ")";
                case SqlFunction.Mod: return "MOD(" + Join(arguments) + ")";
                // 拼接：C# 的 `null + "x"` 得 "x"（NULL 当空串），而 MySQL 的 CONCAT 遇 NULL 返回 NULL
                // ⇒ 用 CONCAT_WS('', …)，它<b>跳过 NULL 参数</b>，与 C# 语义一致（D139）。
                // 代价：CONCAT_WS 的分隔符是字面量 ''，它属**结构常量**（不是数据值），不进参数。
                case SqlFunction.Concat: return "CONCAT_WS('', " + Join(arguments) + ")";
                case SqlFunction.Cast: return RenderCast(arguments, metaArguments);
                case SqlFunction.FormatDate: return RenderFormatDate(arguments, metaArguments);
                // ★ NOW(3) / UTC_TIMESTAMP(3)（D179 真库实测）：不带 fsp 的 NOW() 是
                //   datetime（**秒精度**），与另四家的毫秒粒度不一致 —— 实测连取 10 次毫秒全为 0。
                case SqlFunction.Now: return "NOW(3)";
                case SqlFunction.UtcNow: return "UTC_TIMESTAMP(3)";
                case SqlFunction.DateAdd: return RenderDateAdd(arguments, metaArguments);
                case SqlFunction.DateDiff: return RenderDateDiff(arguments, metaArguments);
                case SqlFunction.DatePart: return RenderDatePart(arguments, metaArguments);
                case SqlFunction.DateTrunc: return RenderDateTrunc(arguments, metaArguments);
                case SqlFunction.EoMonth: return "LAST_DAY(" + Join(arguments) + ")";
                default:
                    throw new NotSupportedException(
                        "MySQL 方言不支持函数族 " + function + "。",
                        "标量函数",
                        DialectName,
                        null);
            }
        }

        private static string Join(IList<string> arguments)
        {
            return string.Join(", ", arguments);
        }

        // ───────── 日期时间 / CAST / 格式化 helper（主计划 §4.14.2 / §4.14.6）─────────

        /// <summary>
        /// CAST：目标种类由 CastTypeMap 裁决，<b>关键词在本方持有</b>。
        /// <para>
        /// MySQL 的 <c>CAST(expr AS type)</c> 可接受类型与 ANSI 差异<b>最大</b>（官方手册 14.10 的清单）：
        /// 只有 BINARY/CHAR/DATE/DATETIME/DECIMAL/DOUBLE/FLOAT/JSON/NCHAR/REAL/SIGNED/UNSIGNED/TIME/YEAR，
        /// <b>没有 VARCHAR、没有 INT/BIGINT/SMALLINT</b>。整数一律走 SIGNED（MySQL 的 CAST 只有
        /// SIGNED/UNSIGNED 两种整数目标），字符串一律走 CHAR（VARCHAR 是非法的）。
        /// </para>
        /// </summary>
        private static string RenderCast(IList<string> arguments, IList<object> metaArguments)
        {
            Metadata.CastTarget target = Metadata.CastTypeMap.ResolveTarget(metaArguments, DialectName);

            return "CAST(" + arguments[0] + " AS " + CastKeyword(target) + ")";
        }

        /// <summary>CAST 目标关键词（MySQL）。</summary>
        private static string CastKeyword(Metadata.CastTarget target)
        {
            switch (target.Kind)
            {
                case Metadata.CastTargetKind.Boolean:
                    // MySQL 的 CAST 没有布尔目标（BOOL 只是 TINYINT(1) 的别名，不在 CAST 允许清单里），
                    // 用 SIGNED 顶替会让「转成布尔」变成「转成整数」——语义不同，故否决而非降级。
                    throw new NotSupportedException(
                        "MySQL 的 CAST 没有布尔目标类型（允许清单里只有 SIGNED/UNSIGNED 这类数值），"
                        + "无法忠实表达 As<bool>()。请改用 As<int>() 得到 0/1，或走 Sql.Raw<T> 逃生舱（T = 目标类型）。",
                        "CAST",
                        DialectName,
                        null);
                case Metadata.CastTargetKind.String:
                    // MySQL 的 CAST 不认 VARCHAR；CHAR 不带长度时由 MySQL 按表达式推算最大长度，
                    // 因此无长度比硬塞一个长度更安全。
                    return target.LengthOrPrecision.HasValue
                        ? "CHAR(" + target.LengthOrPrecision.Value + ")"
                        : "CHAR";
                case Metadata.CastTargetKind.Decimal:
                    if (!target.LengthOrPrecision.HasValue)
                    {
                        return "DECIMAL";
                    }
                    return target.Scale.HasValue
                        ? "DECIMAL(" + target.LengthOrPrecision.Value + ", " + target.Scale.Value + ")"
                        : "DECIMAL(" + target.LengthOrPrecision.Value + ")";
                case Metadata.CastTargetKind.DateTime:
                    return "DATETIME";
                case Metadata.CastTargetKind.Int16:
                case Metadata.CastTargetKind.Int32:
                case Metadata.CastTargetKind.Int64:
                    // MySQL 无 INT/BIGINT/SMALLINT 目标；SIGNED 即 64 位有符号整数，
                    // 对 short/int 是加宽而非截断，不构成降级。
                    return "SIGNED";
                case Metadata.CastTargetKind.Single:
                    return "FLOAT";
                case Metadata.CastTargetKind.Double:
                    return "DOUBLE";
                default:
                    throw new NotSupportedException(
                        "MySQL 方言不认识 CAST 目标种类 " + target.Kind + "。",
                        "CAST",
                        DialectName,
                        null);
            }
        }

        /// <summary>FormatDate：token → MySQL DATE_FORMAT。格式串按 plan §4.14.2 精确匹配。</summary>
        private static string RenderFormatDate(IList<string> arguments, IList<object> metaArguments)
        {
            string format = metaArguments != null && metaArguments.Count > 0 ? (metaArguments[0] as string) : null;

            if (format == "yyyy-MM-dd HH:mm:ss")
            {
                return "DATE_FORMAT(" + arguments[0] + ", '%Y-%m-%d %H:%i:%s')";
            }

            if (format == "yyyy-MM-dd")
            {
                return "DATE_FORMAT(" + arguments[0] + ", '%Y-%m-%d')";
            }

            // ★ 含毫秒（fff）时不能整段写进格式串（P37）：MySQL 的 %f 是**6 位微秒**，
            //   没有 3 位指令 ⇒ 拆成 CONCAT：前段 + SUBSTRING(微秒,1,3) + 后段。
            //   （另外三家的 .fff / MS / FF3 都能内联，不需要这一步。）
            if (CSharpDateFormat.HasToken(format, "fff"))
            {
                return RenderWithMilliseconds(format, arguments[0]);
            }

            // ★ 通用路径（P37）：DATE_FORMAT 的格式串（%Y/%m/%d/%H/%i/%s）；
            //   字面量里的 % 要双写，反斜杠也要双写（MySQL 字面量里它是转义符）。
            string pattern = CSharpDateFormat.Render(
                format,
                MapDateFormatToken,
                CSharpDateFormat.EscapePercent);

            return "DATE_FORMAT(" + arguments[0] + ", " + CSharpDateFormat.ToSqlLiteral(pattern, true) + ")";
        }

        /// <summary>
        /// 把含 <c>fff</c> 的格式串拆成 <c>CONCAT(…)</c>：毫秒用 <c>SUBSTRING(DATE_FORMAT(x,'%f'),1,3)</c>。
        /// <para>%f 返回 6 位微秒（如 <c>123000</c>），取前 3 位即毫秒 —— 与另四家的 fff 对齐。</para>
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
                    pieces.Add("SUBSTRING(DATE_FORMAT(" + argument + ", '%f'), 1, 3)");
                    continue;
                }

                current.Append(segment.IsToken
                    ? MapDateFormatToken(segment.Text)
                    : CSharpDateFormat.EscapePercent(segment.Text));
            }

            FlushPiece(current, argument, pieces);

            return "CONCAT(" + string.Join(", ", pieces.ToArray()) + ")";
        }

        /// <summary>把累积的格式片段落成一次 <c>DATE_FORMAT</c> 调用（空片段跳过）。</summary>
        private static void FlushPiece(StringBuilder current, string argument, List<string> pieces)
        {
            if (current.Length == 0)
            {
                return;
            }

            pieces.Add("DATE_FORMAT(" + argument + ", " + CSharpDateFormat.ToSqlLiteral(current.ToString(), true) + ")");
            current.Length = 0;
        }

        /// <summary>C# token → DATE_FORMAT 格式符（★ 分钟是 %i，%m 是月份）。</summary>
        private static string MapDateFormatToken(string token)
        {
            switch (token)
            {
                case "yyyy": return "%Y";
                case "MM": return "%m";
                case "dd": return "%d";
                case "HH": return "%H";
                case "mm": return "%i";
                case "ss": return "%s";
                default: throw new NotSupportedException("未知的日期 token：" + token, "FormatDate", null, null);
            }
        }

        /// <summary>DateAdd：MySQL DATE_ADD(dt, INTERVAL n unit)。</summary>
        private static string RenderDateAdd(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            return "DATE_ADD(" + arguments[0] + ", INTERVAL " + arguments[1] + " " + DateUnitKeyword(unit) + ")";
        }

        /// <summary>DateDiff：MySQL TIMESTAMPDIFF 原生就是完整间隔语义。</summary>
        private static string RenderDateDiff(IList<string> arguments, IList<object> metaArguments)
        {
            ElapsedUnit unit = (ElapsedUnit)metaArguments[0];
            return "TIMESTAMPDIFF(" + ElapsedUnitKeyword(unit) + ", " + arguments[0] + ", " + arguments[1] + ")";
        }

        /// <summary>DatePart：MySQL YEAR/MONTH/DAY 系列。</summary>
        private static string RenderDatePart(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            string fn;

            switch (unit)
            {
                case DateUnit.Year: fn = "YEAR"; break;
                case DateUnit.Month: fn = "MONTH"; break;
                case DateUnit.Day: fn = "DAY"; break;
                case DateUnit.Hour: fn = "HOUR"; break;
                case DateUnit.Minute: fn = "MINUTE"; break;
                case DateUnit.Second: fn = "SECOND"; break;
                default:
                    throw new NotSupportedException(
                        "MySQL 的 DatePart 不支持 Week 单位（Week 的 YEARWEEK 语义跨库不一致）。",
                        "DatePart",
                        DialectName,
                        null);
            }

            return fn + "(" + arguments[0] + ")";
        }

        /// <summary>DateTrunc：MySQL 用 DATE(dt) 截断到日。</summary>
        private static string RenderDateTrunc(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            if (unit == DateUnit.Day)
            {
                return "DATE(" + arguments[0] + ")";
            }

            throw new NotSupportedException(
                "MySQL 的 DateTrunc 只支持 Day 单位（其余单位需 DATE_FORMAT 往返，语义不稳定）。",
                "DateTrunc",
                DialectName,
                null);
        }

        private static string DateUnitKeyword(DateUnit unit)
        {
            switch (unit)
            {
                case DateUnit.Year: return "YEAR";
                case DateUnit.Month: return "MONTH";
                case DateUnit.Week: return "WEEK";
                case DateUnit.Day: return "DAY";
                case DateUnit.Hour: return "HOUR";
                case DateUnit.Minute: return "MINUTE";
                case DateUnit.Second: return "SECOND";
                default: return "DAY";
            }
        }

        private static string ElapsedUnitKeyword(ElapsedUnit unit)
        {
            switch (unit)
            {
                case ElapsedUnit.Day: return "DAY";
                case ElapsedUnit.Hour: return "HOUR";
                case ElapsedUnit.Minute: return "MINUTE";
                case ElapsedUnit.Second: return "SECOND";
                default: return "SECOND";
            }
        }

        /// <summary>
        /// 把本方言注册进 <see cref="DialectRegistry"/>。C# 6 无模块初始化器，必须显式调用。
        /// </summary>
        public static void Register()
        {
            DialectRegistry.Register(new MySqlDialect());
        }

        /// <summary>表级锁提示：MySQL 的 ForUpdate 族走语句级；NoLock 不渲染（退化 MVCC 快照读，方向更紧）。</summary>
        public string RenderTableLockHint(LockType lockType)
        {
            return string.Empty;
        }

        /// <summary>
        /// 语句级 FOR UPDATE（主计划 §4.15 / V50B §4）：
        /// <c> FOR UPDATE [OF `a`, `b`]</c>，NoWait 追加 <c> NOWAIT</c>、SkipLocked 追加 <c> SKIP LOCKED</c>。
        /// ★ 已知限制：两者需 <b>MySQL 8.0+</b>（5.7 无此语法）。
        /// <para>
        /// ★ V52 A2：多目标**一次**拼成一条子句（此前逐别名各调一次）。
        /// ★ V52 A3：MySQL 的 <c>OF</c> 取<b>表别名</b>（官方说明：别名在锁定子句里的用法与查询其余部分一致），
        /// 不需要列名 —— 与 Oracle 不同。
        /// </para>
        /// </summary>
        public string RenderForUpdateClause(LockType lockType, IList<LockTarget> targets)
        {
            string clause = " FOR UPDATE";

            if (targets != null && targets.Count > 0)
            {
                List<string> refs = new List<string>();
                for (int i = 0; i < targets.Count; i++)
                {
                    if (!string.IsNullOrEmpty(targets[i].Alias))
                    {
                        refs.Add(QuoteIdentifier(targets[i].Alias));
                    }
                }

                if (refs.Count > 0)
                {
                    clause += " OF " + string.Join(", ", refs);
                }
            }

            if (lockType == LockType.ForUpdateNoWait)
            {
                return clause + " NOWAIT";
            }

            if (lockType == LockType.ForUpdateSkipLocked)
            {
                return clause + " SKIP LOCKED";
            }

            return clause;
        }

        // ─────────────────────────── 事务翻译（主计划 §4.12） ───────────────────────────
        // ★ P22（Bug1 甲案）：原 TranslateBegin / ToSqlIsolation 已删除。
        //   「开事务 + 隔离级别」统一交给 DbConnection.BeginTransaction（ADO.NET 权威）。

        /// <summary>SAVEPOINT name。</summary>
        public string TranslateSavepoint(string name)
        {
            return "SAVEPOINT " + name;
        }

        /// <summary>ROLLBACK TO SAVEPOINT name。</summary>
        public string TranslateRollbackToSavepoint(string name)
        {
            return "ROLLBACK TO SAVEPOINT " + name;
        }

        /// <summary>RELEASE SAVEPOINT name。</summary>
        public string TranslateReleaseSavepoint(string name)
        {
            return "RELEASE SAVEPOINT " + name;
        }

        /// <summary>
        /// TRUNCATE TABLE（V69，<see cref="ITruncateDialect"/>）。
        /// <para>
        /// 表名引用与 SELECT 一致地走 <see cref="CollapseSchemaIntoTablename"/> 折叠：
        /// 折叠开启时渲染成 <c>`schema_table`</c> 单标识符，否则 <c>`schema`.`table`</c>。
        /// MySQL 的 TRUNCATE 原生重置自增，无 <c>RESTART IDENTITY</c> 子句，忽略
        /// <paramref name="restartIdentity"/>（是否重置已由 <c>TruncateCapabilityGuard</c>
        /// 在更早处裁决，本方言不再判断）。
        /// </para>
        /// </summary>
        public string RenderTruncate(string schema, string table, bool restartIdentity)
        {
            // ★ 收口到 <see cref="QualifiedTableName.Render"/>（P49）：折叠规则只有一份实现
            //   （schema 为空时它自然走"裸名"，不会拼出 "_TMP_X" 这种带前导下划线的名字）。
            return "TRUNCATE TABLE " + QualifiedTableName.Render(this, schema, table);
        }

        // ─────────────────────── 批量 INSERT 驱动通道（V71，IBulkInsertDialect） ───────────────────────

        /// <summary>
        /// MySqlConnector 的 MySqlBulkCopy 把实体集合灌进目标表。
        /// <para>
        /// 用 <see cref="DataTable"/> 作数据源，MySqlBulkCopy 按列名映射。
        /// 表名遵循与 SELECT/TRUNCATE 一致的 <see cref="CollapseSchemaIntoTablename"/> 折叠规则。
        /// </para>
        /// <para>
        /// <b>事务（V73）</b>：MySqlBulkCopy 走 LOAD DATA LOCAL INFILE，在事务内会<b>隐式提交</b>、
        /// 绕过外层事务原子性。故本方法在收到非 null 的 <paramref name="transaction"/> 时抛
        /// <see cref="BulkHandshakeException"/>（握手期、零数据写入前），交由核心层裁决：
        /// Auto 降级回多行 VALUES、ForceBulkCopy 抛错。核心层 <c>InsertBuilder.ExecuteBulk</c>
        /// 已先行按方言名拦截，此处是 provider 侧的防御性兜底。
        /// </para>
        /// </summary>
        public int BulkInsert(
            DbConnection connection,
            DbTransaction transaction,
            string schema,
            string tableName,
            IList<ColumnInfo> columns,
            IList<object> entities)
        {
            if (transaction != null)
            {
                throw new BulkHandshakeException(
                    "MySQL 批量通道（MySqlBulkCopy / LOAD DATA LOCAL INFILE）在事务内会隐式提交，"
                    + "无法参与外层事务的原子性。请用 BulkStrategy.Auto 降级回多行 VALUES，"
                    + "或改用 .ExecuteBulkInTransaction(...)。",
                    null);
            }

            MySqlConnection mySqlConnection = connection as MySqlConnection;
            if (mySqlConnection == null)
            {
                throw new NotSupportedException(
                    "MySql 方言的批量插入通道要求底层连接是 MySqlConnector.MySqlConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 MySqlConnection 作为连接工厂。",
                    "批量插入",
                    DialectName,
                    null);
            }

            // ★ D358：<b>「转换器产出的二进制」不能走 MySqlBulkCopy</b>。
            //   实测（真库，2026-11-22）：模型 `string` + 转换器 → `byte[]`，`byte` 值 `FF 61 62 63`
            //   落库后读回是 ASCII 的 <c>"FF616263"</c>（十六进制文本，8 字节）—— 不抛异常。
            //   同一个 `MySqlBulkCopy` 对<b>普通 `byte[]` 列</b>是正确的
            //   （<c>38-TypeMapping/03-BinaryRoundTripTests.原生批量通道_二十行</c> 真库绿），
            //   所以否决范围<b>只限这一种组合</b>，不搞一刀切。
            //   握手期（零行写入）抛 ⇒ Auto 安全降级到参数化多行 VALUES。
            for (int c = 0; c < columns.Count; c++)
            {
                ColumnInfo probe = columns[c];
                if (probe.Converter == null)
                {
                    continue;
                }

                Type providerType = Nullable.GetUnderlyingType(probe.ProviderType) ?? probe.ProviderType;
                if (providerType == typeof(byte[]))
                {
                    throw new BulkHandshakeException(
                        "MySQL 的原生批量通道（MySqlBulkCopy / LOAD DATA）会把"
                        + "「转换器产出的二进制」序列化成十六进制文本（实测列 " + probe.ColumnName
                        + " 落库变成 \"FF616263\" 这样的文本，不抛异常）。"
                        + "请改用参数化通道：插入用 BulkStrategy.Auto（自动降级）或 ForceMultiRow；"
                        + "批量 UPDATE/DELETE 用 DmlBulkStrategy.ForceChunked（不要用 ForceTempTableLoadData）。",
                        null);
                }
            }

            DataTable table = BuildDataTable(columns, entities);

            // ★ <b>DestinationTableName 必须自己加引用符</b>（P47）。
            //   MySqlConnector 的文档明说：「This name needs to be quoted if it contains special
            //   characters」—— 也就是驱动把它<b>原样</b>拼进 `LOAD DATA … INTO TABLE <名字>`，
            //   不做任何转义。原先这里直接给 "schema.table"：普通名字能跑（MySQL 把点解析成库分隔符），
            //   但库名/表名里只要有一个特殊字符（空格、连字符、反引号）就会语法错，
            //   带反引号时更是<b>拼接注入</b>。
            //   与 <see cref="QuoteTempRef"/>（按点拆分、两段各加引用符）同一口径 —— 那是项目里
            //   早就有的正确写法，这里漏了。
            string destination = QualifiedTableName.Render(this, schema, tableName);

            MySqlBulkCopy bulk = new MySqlBulkCopy(mySqlConnection);
            bulk.DestinationTableName = destination;
            for (int i = 0; i < columns.Count; i++)
            {
                // 按 DataTable 列序号（SourceOrdinal）映射到目标表列名（DestinationColumn）。
                // 不设 SourceColumn（三参构造的第二个 string 参数），只设序号 + 目标列名，
                // 让 MySqlBulkCopy 内部按 DataTable 列名取源值。
                MySqlBulkCopyColumnMapping mapping = new MySqlBulkCopyColumnMapping();
                mapping.SourceOrdinal = i;
                mapping.DestinationColumn = columns[i].ColumnName;
                bulk.ColumnMappings.Add(mapping);
            }

            MySqlBulkCopyResult result;
            try
            {
                result = bulk.WriteToServer(table);
            }
            catch (MySqlException ex)
            {
                // MySqlBulkCopy 走 LOAD DATA LOCAL INFILE，其 local_infile 权限检查发生在
                // 真正传输数据之前（零数据写入的握手期）。此类「环境不可用」错误包装成
                // BulkHandshakeException，让核心层在 Auto 策略下能安全降级回多行 VALUES。
                // 其余错误（如目标表不存在、主键冲突等执行期错误）原样抛出，不降级。
                if (IsLocalInfileUnavailable(ex))
                {
                    throw new BulkHandshakeException(
                        "MySQL 批量通道（MySqlBulkCopy / LOAD DATA LOCAL INFILE）不可用：" + ex.Message,
                        ex);
                }

                throw;
            }

            return entities.Count;
        }

        /// <summary>
        /// 判定 <see cref="MySqlException"/> 是否属于「local_infile 不可用」这类环境性错误
        /// （客户端连接串缺 AllowLoadLocalInfile，或服务端 local_infile=OFF）。
        /// 这类错误发生在 LOAD DATA 传输数据之前，属零数据写入的握手期失败，可安全降级。
        /// </summary>
        private static bool IsLocalInfileUnavailable(MySqlException ex)
        {
            string message = ex.Message;
            if (string.IsNullOrEmpty(message))
            {
                return false;
            }

            return message.IndexOf("local infile", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("AllowLoadLocalInfile", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("local_infile", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("local data", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("loading local data is disabled", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static DataTable BuildDataTable(IList<ColumnInfo> columns, IList<object> entities)
        {
            DataTable table = new DataTable();

            for (int i = 0; i < columns.Count; i++)
            {
                ColumnInfo column = columns[i];
                // ★ D358：取 ProviderType（转换后的类型）—— 与下面取值处的 `Normalize` 同口径。
                //   取模型类型会让「string → byte[]」这类改类型转换器在 `Rows.Add` 处抛。
                Type propertyType = column.ProviderType;
                Type dataType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;

                // ★ D341：与 PG / Oracle / SS 走同一个归一入口（此前 MySQL 各写各的）。
                //   列类型与下面取值处的 `Normalize` 必须同口径。
                dataType = BulkValueNormalizer.NormalizeType(dataType);

                table.Columns.Add(column.ColumnName, dataType);
            }

            for (int e = 0; e < entities.Count; e++)
            {
                DataRow row = table.NewRow();
                for (int c = 0; c < columns.Count; c++)
                {
                    object value = columns[c].Property.GetValue(entities[e], null);

                    // ★ D341：uint → long / 窄整数 → int / ulong → decimal / DateTime.Kind 抹平。
                    value = BulkValueNormalizer.Normalize(columns[c], value);

                    row[c] = value ?? DBNull.Value;
                }

                table.Rows.Add(row);
            }

            return table;
        }

        // ─────────────────────── 批量 UPDATE/DELETE 临时表通道（V75，IUpdateDeleteBulkDialect） ───────────────────────

        /// <summary>MySQL 的 CREATE TEMPORARY TABLE 不隐式提交（临时表相关语句不在隐式提交清单）。</summary>
        bool IUpdateDeleteBulkDialect.StagingDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>
        /// 临时表名：<c>&lt;目标库&gt;.upd_staging_xxx</c>（<b>库名来自目标表</b>）。
        /// <para>
        /// <b>为什么带库限定</b>：MySQL 的 <c>CREATE TEMPORARY TABLE</c> 建在「当前库」，
        /// 而本项目的约定是「一个 SQL Server schema = 一个 MySQL database」、连接串<b>不设默认库</b>，
        /// 所有表都走 <c>schema.table</c> 全限定 ⇒ 不给库名就会 <c>No database selected</c>。
        /// 所以要跟着目标表走。
        /// </para>
        /// <para>
        /// ★ <b>目标表也没声明 schema 时，回退成裸名，绝不写死 <c>dbo</c></b>（P43）。
        /// 旧实现写的是 <c>"dbo"</c> —— 那是 SQL Server 的默认 schema，MySQL 里<b>通常根本没有这个库</b>，
        /// 于是建 staging 直接 <c>Unknown database 'dbo'</c>：一个和用户代码毫无关系的字面量，
        /// 报错还指不到根因。裸名则是 MySQL 的既有语义（用会话当前库）：
        /// 连接串里有 <c>Database=…</c> 就能跑；真的没有默认库时报的是驱动自己的
        /// <c>No database selected</c> —— 那句话<b>准确描述了缺什么</b>，而不是捏造一个不存在的库。
        /// 要彻底避免，给实体补 <c>[Table("表名", Schema = "库名")]</c>。
        /// </para>
        /// </summary>
        string IUpdateDeleteBulkDialect.NewStagingTableName(string targetSchema)
        {
            string bare = "upd_staging_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            return string.IsNullOrEmpty(targetSchema) ? bare : targetSchema + "." + bare;
        }

        // ─────────────── UPSERT 临时表批量通道（V79）：全部复用 UPDATE/DELETE 的 L3 实现 ───────────────

        /// <summary>灌数：直接复用 L3 的实现（签名与语义完全相同），不复制一份。</summary>
        void IUpsertBulkDialect.BulkLoad(DbConnection connection, DbTransaction transaction,
            string tempTableName, IList<ColumnInfo> columns, IList<object> entities)
        {
            ((IUpdateDeleteBulkDialect)this).BulkLoad(connection, transaction, tempTableName, columns, entities);
        }

        /// <summary>
        /// 建 staging：复用 L3 的「显式列定义建窄表」（不含约束/索引）。
        /// <para>
        /// <b>为什么不用 `CREATE … LIKE target`</b>：会复制 NOT NULL / 主键 / identity 属性，
        /// 而灌数清单已排除自增列 ⇒ 自增列无值可灌，插入直接失败（Oracle 上是 ORA-01400）。
        /// 显式列定义天然规避这一点，三家因此能共用同一份实现。
        /// </para>
        /// </summary>
        string IUpsertBulkDialect.RenderCreateStagingTable(string target, string tempTableName, IList<ColumnInfo> columns)
        {
            return ((IUpdateDeleteBulkDialect)this).RenderCreateStagingTable(tempTableName, columns);
        }

        /// <summary>删 staging：复用 L3 的实现（Oracle 的 TRUNCATE+DROP 两步块也一并继承，规避 ORA-14452）。</summary>
        string IUpsertBulkDialect.RenderDropStagingTable(string tempTableName)
        {
            return ((IUpdateDeleteBulkDialect)this).RenderDropStagingTable(tempTableName);
        }

        /// <summary>
        /// <b>staging 表用驱动通道灌数</b>（LOAD DATA LOCAL INFILE）—— 只有
        /// <c>DmlBulkStrategy.ForceTempTableLoadData</c> 会走到这里。
        /// <para>
        /// 与 <see cref="IUpdateDeleteBulkDialect.BulkLoad"/>（参数化多行 INSERT）的区别只是通道：
        /// 本方法复用 <see cref="IBulkInsertDialect.BulkInsert"/>（即 <c>MySqlBulkCopy</c>），
        /// 代价是 LOAD DATA 会<b>隐式提交</b> —— 调用方已据此裁决事务，此处不重复判断。
        /// </para>
        /// <para>
        /// staging 名可能是 <c>"库名.upd_staging_xxx"</c>，也可能是裸名（目标表未声明 schema，P43），
        /// 故按最后一个点拆成 schema/table 交给 BulkInsert
        ///（它的 <c>DestinationTableName</c> 需要 <c>schema.table</c> 形态）。
        /// </para>
        /// </summary>
        void IStagingBulkLoadDialect.BulkLoadViaDriver(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities)
        {
            int dot = tempTableName == null ? -1 : tempTableName.LastIndexOf('.');
            string schema = dot > 0 ? tempTableName.Substring(0, dot) : null;
            string table = dot > 0 ? tempTableName.Substring(dot + 1) : tempTableName;

            BulkInsert(connection, transaction, schema, table, columns, entities);
        }

        string IUpsertBulkDialect.NewStagingTableName()
        {
            // ★ 与 UPDATE/DELETE 的 L3 共用同一实现。这里拿不到目标表（无参重载），
            //   所以一定是裸名 —— 由会话当前库决定，**不再捏造 "dbo"**（P43，理由见 L3 那条注释）。
            return ((IUpdateDeleteBulkDialect)this).NewStagingTableName(null);
        }

        /// <summary>
        /// 建 staging 是否隐式提交：MySQL 的 <c>CREATE TEMPORARY TABLE</c> <b>不</b>隐式提交，可纳入事务。
        /// </summary>
        bool IUpsertBulkDialect.StagingDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>
        /// 建窄临时表：显式列定义（不含约束/索引），规避 <c>AS SELECT * FROM target</c> 复制元数据的问题。
        /// </summary>
        string IUpdateDeleteBulkDialect.RenderCreateStagingTable(string tempTableName, IList<ColumnInfo> columns)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("CREATE TEMPORARY TABLE ").Append(QuoteTempRef(tempTableName)).Append(" (");
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(columns[i].ColumnName))
                  .Append(' ').Append(RenderColumnType(columns[i]));
            }

            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>删临时表。</summary>
        string IUpdateDeleteBulkDialect.RenderDropStagingTable(string tempTableName)
        {
            return "DROP TEMPORARY TABLE IF EXISTS " + QuoteTempRef(tempTableName);
        }

        /// <summary>
        /// 灌数：多行 INSERT … VALUES（参数化，挂外层事务）。
        /// <para>
        /// ★ 为什么不用 MySqlBulkCopy：它走 LOAD DATA LOCAL INFILE，在事务内<b>隐式提交</b>、
        /// 破坏「建表→灌数→JOIN 更新→删表」四步的原子性。故用标准多行 VALUES（ADO.NET 参数化，
        /// 自动挂到连接当前事务），保证 L3 全程参与外层事务。
        /// </para>
        /// </summary>
        void IUpdateDeleteBulkDialect.BulkLoad(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities)
        {
            MySqlConnection mySqlConnection = connection as MySqlConnection;
            if (mySqlConnection == null)
            {
                throw new NotSupportedException(
                    "MySql 方言的临时表批量路径要求底层连接是 MySqlConnector.MySqlConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 MySqlConnection 作为连接工厂。",
                    "UPDATE/DELETE 批量",
                    DialectName,
                    null);
            }

            if (columns.Count == 0 || entities.Count == 0)
            {
                return;
            }

            // 列清单。
            var columnRefs = new List<string>(columns.Count);
            for (int i = 0; i < columns.Count; i++)
            {
                columnRefs.Add(QuoteIdentifier(columns[i].ColumnName));
            }

            // 分块灌入：单条 INSERT 参数数 = 列数 × 行数，按 MaxInParameterCount（32767 = 协议上限的一半）分块防超限。
            int maxRowsPerBatch = Math.Max(1, MaxInParameterCount / columns.Count);
            int paramIndex = 0;

            using (MySqlCommand command = mySqlConnection.CreateCommand())
            {
                if (transaction != null)
                {
                    command.Transaction = transaction as MySqlTransaction;
                }

                for (int start = 0; start < entities.Count; start += maxRowsPerBatch)
                {
                    int count = Math.Min(maxRowsPerBatch, entities.Count - start);

                    command.Parameters.Clear();
                    var valueRows = new List<string>(count);
                    for (int e = start; e < start + count; e++)
                    {
                        var valueRefs = new List<string>(columns.Count);
                        for (int c = 0; c < columns.Count; c++)
                        {
                            string pname = "@p" + (paramIndex++);
                            object value = columns[c].Property.GetValue(entities[e], null);

                            // ★ D358：<b>这条通道原先完全不应用值转换器</b>（直接 AddWithValue 原值）。
                            //   D350 把守卫从「拒绝所有转换器」放宽到「只拒 byte[]」之后，
                            //   `decimal 5.00m → int` 在这里会走 AddWithValue 原值 ⇒ 静默写 5（差 100 倍，
                            //   正是 P37 记录的那个缺陷形状）。收口到共享归一入口。
                            value = BulkValueNormalizer.Normalize(columns[c], value);

                            command.Parameters.AddWithValue(pname, value ?? DBNull.Value);
                            valueRefs.Add(pname);
                        }

                        valueRows.Add("(" + string.Join(", ", valueRefs) + ")");
                    }

                    command.CommandText = "INSERT INTO " + QuoteTempRef(tempTableName)
                        + " (" + string.Join(", ", columnRefs) + ")"
                        + " VALUES " + string.Join(", ", valueRows);

                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// 用临时表批量更新目标表：<c>UPDATE t JOIN tmp s ON t.pk = s.pk SET t.c = s.c, …</c>。
        /// <para>
        /// MySQL 多表 UPDATE：表引用（JOIN 树）排在 SET 之前，SET 目标列须带表限定 <c>t.</c>。
        /// 键匹配在 JOIN ON。
        /// </para>
        /// </summary>
        RenderedSql IUpdateDeleteBulkDialect.RenderUpdateFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> setColumns)
        {
            string target = RenderQualifiedTarget(targetSchema, targetTable);
            string targetAlias = "t";
            string sourceAlias = "s";

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("UPDATE ").Append(target).Append(" AS ").Append(QuoteIdentifier(targetAlias))
              .Append(" INNER JOIN ").Append(QuoteTempRef(tempTableName))
              .Append(" AS ").Append(QuoteIdentifier(sourceAlias))
              .Append(" ON ");

            AppendKeyJoin(sb, targetAlias, sourceAlias, keys);

            sb.Append(" SET ");

            for (int i = 0; i < setColumns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                string col = setColumns[i].ColumnName;
                sb.Append(QuoteIdentifier(targetAlias)).Append('.').Append(QuoteIdentifier(col))
                  .Append(" = ")
                  .Append(QuoteIdentifier(sourceAlias)).Append('.').Append(QuoteIdentifier(col));
            }

            return new RenderedSql(sb.ToString(), new List<ParameterSpec>());
        }

        /// <summary>
        /// 用临时表批量删除目标表：<c>DELETE t FROM t JOIN tmp s ON t.pk = s.pk</c>。
        /// </summary>
        /// <inheritdoc />
        RenderedSql IUpdateDeleteBulkDialect.RenderSelectFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> columns)
        {
            string target = RenderQualifiedTarget(targetSchema, targetTable);
            string targetAlias = "t";
            string sourceAlias = "s";

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("SELECT ");
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(targetAlias)).Append('.')
                  .Append(QuoteIdentifier(columns[i].ColumnName));
            }

            sb.Append(" FROM ").Append(target).Append(" AS ").Append(QuoteIdentifier(targetAlias))
              .Append(" INNER JOIN ").Append(QuoteTempRef(tempTableName))
              .Append(" AS ").Append(QuoteIdentifier(sourceAlias))
              .Append(" ON ");

            AppendKeyJoin(sb, targetAlias, sourceAlias, keys);

            return new RenderedSql(sb.ToString(), null);
        }

        RenderedSql IUpdateDeleteBulkDialect.RenderDeleteFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys)
        {
            string target = RenderQualifiedTarget(targetSchema, targetTable);

            // ★ MySQL 的「多表 DELETE」（DELETE t FROM t JOIN tmp）在连接串无默认库时
            //   报「No database selected」（别名解析依赖默认库）；改用「子查询 IN」形态，
            //   全限定引用、无别名，规避该问题（单主键 `WHERE id IN (SELECT id FROM tmp)`，
            //   复合主键 `WHERE (a,b) IN (SELECT a,b FROM tmp)`）。
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("DELETE FROM ").Append(target).Append(" WHERE ");

            if (keys.Count == 1)
            {
                sb.Append(QuoteIdentifier(keys[0].ColumnName)).Append(" IN (SELECT ")
                  .Append(QuoteIdentifier(keys[0].ColumnName)).Append(" FROM ")
                  .Append(QuoteTempRef(tempTableName)).Append(')');
            }
            else
            {
                sb.Append('(');
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append(QuoteIdentifier(keys[i].ColumnName));
                }

                sb.Append(") IN (SELECT ");
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append(QuoteIdentifier(keys[i].ColumnName));
                }

                sb.Append(" FROM ").Append(QuoteTempRef(tempTableName)).Append(')');
            }

            return new RenderedSql(sb.ToString(), new List<ParameterSpec>());
        }

        /// <summary>拼目标表全限定名（已加引用符；折叠开关生效时拼成单标识符）。</summary>
        private string RenderQualifiedTarget(string targetSchema, string targetTable)
        {
            // ★ 收口到 QualifiedTableName（P49）—— 折叠规则只有一份实现。
            return QualifiedTableName.Render(this, targetSchema, targetTable);
        }

        /// <summary>
        /// 引用临时表裸名：带库限定时（<c>库.upd_staging_xxx</c>）按 <c>.</c> 拆成「库.表」分别引用，
        /// 得到 <c>`库`.`upd_staging_xxx`</c>；裸名（目标表未声明 schema，P43）则只引用表名。
        /// </summary>
        private string QuoteTempRef(string tempTableName)
        {
            int dot = tempTableName.IndexOf('.');
            if (dot < 0)
            {
                return QuoteIdentifier(tempTableName);
            }

            return QuoteIdentifier(tempTableName.Substring(0, dot))
                + "." + QuoteIdentifier(tempTableName.Substring(dot + 1));
        }

        /// <summary>CLR 类型 → MySQL 窄临时表列类型（V75，只覆盖批量 Update/Delete 常用类型）。</summary>
        private static string RenderColumnType(ColumnInfo column)
        {
            if (!string.IsNullOrEmpty(column.ExplicitDbType))
            {
                return column.ExplicitDbType;
            }

            Type t = Nullable.GetUnderlyingType(column.ProviderType) ?? column.ProviderType;

            if (t == typeof(bool)) return "tinyint(1)";
            if (t == typeof(byte)) return "tinyint unsigned";
            if (t == typeof(short)) return "smallint";
            if (t == typeof(int)) return "int";
            if (t == typeof(long)) return "bigint";
            if (t == typeof(float)) return "float";
            if (t == typeof(double)) return "double";
            if (t == typeof(decimal)) return "decimal(" + (column.Precision > 0 ? column.Precision : 18) + "," + (column.Scale > 0 ? column.Scale : 6) + ")";
            if (t == typeof(DateTime)) return "datetime";
            if (t == typeof(Guid)) return "char(36)";
            if (t == typeof(byte[])) return "longblob";
            if (t == typeof(string)) return column.Length > 0 ? "varchar(" + column.Length + ")" : "varchar(255)";

            return "varchar(255)";
        }

        /// <summary>拼键匹配条件：<c>`t`.`key` = `s`.`key` AND …</c>。</summary>
        private void AppendKeyJoin(
            System.Text.StringBuilder sb,
            string targetAlias,
            string sourceAlias,
            IList<ColumnInfo> keys)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(" AND ");
                }

                string key = keys[i].ColumnName;
                sb.Append(QuoteIdentifier(targetAlias)).Append('.').Append(QuoteIdentifier(key));
                sb.Append(" = ");
                sb.Append(QuoteIdentifier(sourceAlias)).Append('.').Append(QuoteIdentifier(key));
            }
        }
    }
}
