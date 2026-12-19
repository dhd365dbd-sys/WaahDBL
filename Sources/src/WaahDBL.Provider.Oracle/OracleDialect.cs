using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using Oracle.ManagedDataAccess.Client;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// Oracle 方言实现。版本基线 19c。
    /// <para>
    /// 数据驱动（D38）：本类只有标志表 + 标识符引用 + 分页模板，无 visitor、无节点判断。
    /// </para>
    /// <para>
    /// ✅ <b>取模（D52，V64 已收口）</b>：本方言没有 <c>%</c> 运算符，故
    /// <see cref="OracleRenderer"/> 把 <c>a % b</c> 展开为 <c>a - b*TRUNC(a / b)</c>。
    /// 不写成原生 <c>MOD(a, b)</c> 的原因：Oracle 的 <c>MOD</c> 是 <c>FLOOR</c> 语义
    /// （朝 −∞ 取整、符号随除数），与 C# 的 <c>%</c>（<c>TRUNC</c>，符号随被除数）
    /// 在负数上分岔（<c>MOD(-15,4)=1</c> 而 C# 是 <c>-3</c>）。
    /// </para>
    /// </summary>
    public sealed partial class OracleDialect
        : IDialect, IIdentifierDialect, IFunctionDialect, ILockDialect, ISavepointDialect,
          ISetOperationGroupingDialect, IQueryRendererProvider, ITruncateDialect, IBulkInsertDialect,
          IUpdateDeleteBulkDialect, ISchemaCollapseDialect, IStatementParameterLimitDialect,
          IUpsertBulkDialect, IBindByNameDialect
    {
        /// <summary>方言名（注册表键）。</summary>
        public const string DialectName = "Oracle";

        /// <summary>
        /// 是否把 <c>schema.table</c> 折叠成单个标识符 <c>schema_table</c>（默认 <c>false</c>）。
        /// <para>
        /// <b>背景</b>：Oracle 里 schema = 用户，且一个用户只能有一个 schema。真实库若沿用
        /// SQL Server 的多 schema 结构，标准做法是「一个 schema 一个用户」，表名逐字一致
        /// （<c>person.person</c>）。但也可走「单用户 + 表名前缀」的简化布局——所有表都建在
        /// 一个用户下，靠 <c>schema_table</c> 的命名来区分来源 schema。
        /// </para>
        /// <para>
        /// 置 <c>true</c> 后，渲染器把 <c>[Table("person", Schema = "person")]</c> 渲染成
        /// <c>"person_person"</c>（一个标识符），而不是默认的 <c>"person"."person"</c>。
        /// 列引用、JOIN 右表、表池成员全部走同一折叠规则（单点收敛在 <c>RenderTableSource</c>）。
        /// </para>
        /// <para>
        /// <b>作用域</b>：这是<b>连接/方言级</b>行为，不是单张表的差异——同一批表要么全折叠、
        /// 要么全不折叠，不存在某张表例外。因此放在方言上而非 <c>[Table]</c> 特性上。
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
        /// Oracle 的 SQL 怎么拼、词序怎么排，由 <see cref="OracleRenderer"/> 决定；
        /// Core 只在需要时经 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
        /// </para>
        /// <para>
        /// <b>现状</b>：实现由 SQL Server 的渲染器整体复制而来，内部仍读本方言的
        /// <c>Switches</c> 做分流；下一步按 Oracle 形态就地收敛（<c>INSERT INTO … SELECT … UNION ALL</c>、
        /// 无多表 DML、<c>MINUS</c> 等）。
        /// </para>
        /// <para>
        /// 每次调用返回<b>新实例</b>：渲染器持有输出缓冲与参数表，是可变对象；
        /// 而方言实例是无状态可共享的（见 <see cref="IQueryRendererProvider"/> 的说明）。
        /// </para>
        /// </summary>
        /// <returns>新的渲染器实例。</returns>
        public IQueryRenderer CreateRenderer()
        {
            return new OracleRenderer(this);
        }

        /// <summary>方言名。</summary>
        public string Name
        {
            get { return DialectName; }
        }

        /// <summary>能力标志集。</summary>
        public DialectCapabilities Capabilities
        {
            get { return OracleCapabilities.Instance; }
        }

        /// <summary>
        /// 集合运算操作数的分组模型（V44）：<b>全同级、左到右，但涉及 INTERSECT 一律加括号</b>。
        /// <para>
        /// 原文：「All set operators have equal precedence. If a SQL statement contains multiple
        /// set operators, then Oracle Database evaluates them from the left to right unless
        /// parentheses explicitly specify another order.」
        /// </para>
        /// <para>
        /// ★ 同页官方预告：「To comply with emerging SQL standards, <b>a future release of Oracle
        /// will give the INTERSECT operator greater precedence</b> than the other set operators.
        /// Therefore, <b>you should use parentheses</b> to specify order of evaluation in queries
        /// that use the INTERSECT operator with other set operators.」
        /// ⇒ 本档对涉及 INTERSECT 的嵌套一律显式加括号，今天与将来两种语义下都正确。
        /// </para>
        /// </summary>
        public SetOperationGroupingModel SetOperationGrouping
        {
            get { return SetOperationGroupingModel.FlatIntersectConservative; }
        }

        /// <summary>
        /// 标识符长度上限：<b>30</b>（Oracle 12.2 之前；超长报 <c>ORA-00972</c>）。
        /// <para>
        /// P29/P30 消费点：投影列别名（自动拼的 <c>表别名_属性名</c>，以及<b>用户显式写的成员名</b>）
        /// 超长时，翻译器改用 <c>C01/C02/C03…</c> 短名（见 <see cref="IIdentifierDialect"/>）。
        /// 这是五家里最严的一档 —— 同一条查询换到别家不会有新问题。
        /// </para>
        /// </summary>
        public int MaxIdentifierLength
        {
            get { return 30; }
        }

        /// <summary>
        /// 参数前缀。Oracle 用冒号，这与其余四家不同——也是
        /// <see cref="IDialect.ParameterPrefix"/> 必须做成数据位而不是常量的直接原因。
        /// </summary>
        public string ParameterPrefix
        {
            get { return ":"; }
        }

        /// <summary>Oracle IN 列表参数上限 1000（ORA-01795）。</summary>
        public int MaxInParameterCount
        {
            get { return 1000; }
        }

        /// <summary>
        /// Oracle 的 <c>IN</c> 列表上限是 1000（见 <see cref="MaxInParameterCount"/>），
        /// 但<b>语句绑定参数</b>总数可达 65535 —— 两者是不同约束，故分开声明。
        /// </summary>
        /// <summary>
        /// D189 + <b>D229</b>：Oracle 的 <c>OracleCommand</c> 默认<b>按位置</b>绑定，
        /// 有两类命令文本会让位置绑定出错，都要改成按名绑定。
        /// <para>
        /// <b>① 同一个占位符出现两次</b>（D189）：取模 <c>a - b*TRUNC(a/b)</c>、
        /// 按位或 <c>a + b - BITAND(a,b)</c> 的展开式 —— 按位置绑定时驱动报
        /// <c>ORA-01008: 并非所有变量都已绑定</c>。
        /// </para>
        /// <para>
        /// <b>② 占位符在文本中的先后顺序 ≠ 参数集合的声明顺序</b>（D229）：某些函数渲染时
        /// <b>交换实参位置</b>，例如 <c>Sql.Func.CharIndex(needle, value)</c> 在 Oracle 上是
        /// <c>INSTR(value, needle)</c>，于是文本里先出现 <c>:p1</c> 再出现 <c>:p0</c>。
        /// 文本本身没错，但按位置绑定会把 <c>p0</c> 的值塞进第一个槽 —— 真库实测
        /// <c>CharIndex("b","abc")</c> 在 Oracle 上返回 <b>0</b>（其余四家都是 2），
        /// 而原生 <c>INSTR('abc','b')</c> 明明是 2。这类「渲染对、绑定错、值静默错」的形态
        /// 只能靠「按名绑定」根治，靠逐个函数修渲染会一直漏。
        /// </para>
        /// <para>
        /// ★ <b>仍然不做「全量按名绑定」</b>：一是没必要（顺序一致时位置绑定是对的），
        /// 二是全量打开会打乱存储过程的 <c>OUT</c> / <c>REF CURSOR</c> 参数解析
        /// （真库实测：<c>Ado</c> 的四个输出参数用例全部 <c>ORA-01008</c>）。
        /// </para>
        /// </summary>
        void IBindByNameDialect.ConfigureParameterBinding(DbCommand command)
        {
            OracleCommand oracleCommand = command as OracleCommand;
            if (oracleCommand == null || string.IsNullOrEmpty(command.CommandText))
            {
                return;
            }

            string text = command.CommandText;

            // ① 同一占位符出现多次
            for (int i = 0; i < command.Parameters.Count; i++)
            {
                string name = command.Parameters[i].ParameterName;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (text.IndexOf(name, StringComparison.Ordinal)
                    != text.LastIndexOf(name, StringComparison.Ordinal))
                {
                    oracleCommand.BindByName = true;
                    return;
                }
            }

            // ② 首次出现的位置是否随参数集合顺序单调递增
            int previous = -1;
            for (int i = 0; i < command.Parameters.Count; i++)
            {
                string name = command.Parameters[i].ParameterName;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                int at = IndexOfPlaceholder(text, name);
                if (at < 0)
                {
                    // 文本里没有这个名字（如存储过程按位置传参）：其余参数仍按原顺序，继续判。
                    continue;
                }

                if (at < previous)
                {
                    oracleCommand.BindByName = true;
                    return;
                }

                previous = at;
            }
        }

        /// <summary>
        /// 找占位符在命令文本中的位置；<b>要求名字后面不是数字</b> ——
        /// 否则 <c>:p1</c> 会命中 <c>:p10</c> 的前缀，把顺序判反。
        /// </summary>
        private static int IndexOfPlaceholder(string text, string name)
        {
            int from = 0;
            while (from < text.Length)
            {
                int at = text.IndexOf(name, from, StringComparison.Ordinal);
                if (at < 0)
                {
                    return -1;
                }

                int after = at + name.Length;
                if (after >= text.Length || !char.IsDigit(text[after]))
                {
                    return at;
                }

                from = at + 1;
            }

            return -1;
        }

        int IStatementParameterLimitDialect.MaxStatementParameterCount
        {
            get { return 65535; }
        }

        /// <summary>
        /// 引用标识符：双引号包裹，内部双引号翻倍。
        /// <para>
        /// ⚠️ Oracle 未加引号的标识符会折叠为<b>大写</b>。加引号后大小写敏感，
        /// 因此生成的 SQL 与建库时的引号写法必须一致——再次印证"恒等、不猜约定"的必要性。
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

            return "\"" + name.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>
        /// 只取前 N 行（12c+ 的 <c>FETCH FIRST</c>）。
        /// </summary>
        /// <param name="take">行数。</param>
        /// <returns>SQL 片段。</returns>
        public string SelectPagination(int take)
        {
            return " FETCH FIRST " + take.ToString(CultureInfo.InvariantCulture) + " ROWS ONLY";
        }

        /// <summary>
        /// 跳过 N 行取 M 行（12c+ 的 <c>OFFSET … FETCH NEXT</c>）。
        /// <para>
        /// ⚠️ 与 SQL Server 同病：该语法在部分场景下要求 ORDER BY 存在，
        /// 无 ORDER BY 时行为不确定，须由防线层保证。
        /// </para>
        /// </summary>
        /// <param name="skip">跳过的行数。</param>
        /// <param name="take">取的行数。</param>
        /// <returns>SQL 片段。</returns>
        public string SelectPagination(int skip, int take)
        {
            return " OFFSET " + skip.ToString(CultureInfo.InvariantCulture)
                + " ROWS FETCH NEXT " + take.ToString(CultureInfo.InvariantCulture) + " ROWS ONLY";
        }

        /// <summary>
        /// LIKE 的 ESCAPE 子句。Oracle 标准形态 <c>ESCAPE '\'</c>。
        /// </summary>
        /// <param name="escapeChar">转义字符。</param>
        /// <returns>SQL 片段。</returns>
        public string LikeEscapeClause(char escapeChar)
        {
            return " ESCAPE '" + escapeChar + "'";
        }

        /// <summary>
        /// 标量函数名翻译（Oracle 方言）。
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
                // D214：Oracle 的 GREATEST/LEAST 原生就是 SQL 标准语义（任一实参 NULL ⇒ NULL，
                // 21c 真库实测 GREATEST(10,NULL,5) 得 NULL）。⚠️ 官方 sqlrf 页**没写**这条 NULL 行为，
                // 是靠实测钉死的 —— 不要因为文档缺失就以为它「忽略 NULL」。
                case SqlFunction.Greatest: return "GREATEST(" + Join(arguments) + ")";
                case SqlFunction.Least: return "LEAST(" + Join(arguments) + ")";
                case SqlFunction.NullIf: return "NULLIF(" + Join(arguments) + ")";
                // D222：GROUPING(col) —— 只有部分方言有（SQLite 没有，构建期已否决）。
                case SqlFunction.Grouping: return "GROUPING(" + Join(arguments) + ")";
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
                // ★ D363：Oracle 的 REVERSE **按字节**倒排（REVERSE('abc中') 得 '���cba'），不能用。
                //   改为「逐字符 + 倒序聚合」展开：SUBSTR 按字符切、LISTAGG 按 LEVEL 倒序拼接。
                //   真库实测：'abc中' → '中cba'。
                //   ★ NULL 语义：LENGTH(NULL) 是 NULL ⇒ CONNECT BY 无行 ⇒ 聚合无行 ⇒ 标量子查询给 NULL，
                //     与其余四家的 REVERSE(NULL) 一致。
                //   ★ 代价（写进 XML 文档，不藏）：每行一次层级查询（行级递归）；
                //     LISTAGG 上限 4000 字节（超长 ORA-01489）—— 构不出更省的做法，
                //     Oracle 没有按字符反转的内建函数。
                case SqlFunction.Reverse:
                    return "(SELECT LISTAGG(SUBSTR(" + arguments[0] + ", LEVEL, 1))"
                        + " WITHIN GROUP (ORDER BY LEVEL DESC)"
                        + " FROM dual CONNECT BY LEVEL <= LENGTH(" + arguments[0] + "))";
            // ★ D360：Oracle 有原生 LPAD/RPAD（按字符）。
            case SqlFunction.Lpad: return "LPAD(" + Join(arguments) + ")";
            case SqlFunction.Rpad: return "RPAD(" + Join(arguments) + ")";
                case SqlFunction.Substring: return "SUBSTR(" + Join(arguments) + ")";
                case SqlFunction.Round: return "ROUND(" + Join(arguments) + ")";
                case SqlFunction.Abs: return "ABS(" + Join(arguments) + ")";
                case SqlFunction.Sqrt: return "SQRT(" + Join(arguments) + ")";
                case SqlFunction.Exp: return "EXP(" + Join(arguments) + ")";
                case SqlFunction.Log: return "LN(" + Join(arguments) + ")";
                case SqlFunction.Sign: return "SIGN(" + Join(arguments) + ")";
                // ★ Oracle 的 TRUNC 同时是「截断数值」与「截断日期」——
                //   单参形态 <c>TRUNC(sysdate)</c> 会变成截到当天零点，但这里的实参
                //   已被静态类型约束为数值，所以单参安全。仍显式补 0 位，口径与 PG/MySQL 一致。
                case SqlFunction.Trunc:
                    return arguments.Count == 1
                        ? "TRUNC(" + arguments[0] + ", 0)"
                        : "TRUNC(" + Join(arguments) + ")";
                case SqlFunction.Ceiling: return "CEIL(" + Join(arguments) + ")";
                case SqlFunction.Floor: return "FLOOR(" + Join(arguments) + ")";
                case SqlFunction.Power: return "POWER(" + Join(arguments) + ")";
                case SqlFunction.Mod: return "MOD(" + Join(arguments) + ")";
                case SqlFunction.Concat: return "CONCAT(" + Join(arguments) + ")";
                case SqlFunction.Cast: return RenderCast(arguments, metaArguments);
                case SqlFunction.FormatDate: return RenderFormatDate(arguments, metaArguments);
                // ★ 用 LOCALTIMESTAMP 而不是 SYSDATE（D179 真库实测）：SYSDATE 是 DATE，
                //   只有**秒**精度（TO_CHAR(...,'FF3') 直接 ORA-01821），而另四家的 Now()
                //   都带毫秒；LOCALTIMESTAMP 是会话时区的 TIMESTAMP（实测 14:41:55.640），
                //   与 PG 的 LOCALTIMESTAMP 同名同义，读回也是 Kind=Unspecified。
                case SqlFunction.Now: return "LOCALTIMESTAMP";
                case SqlFunction.UtcNow: return "SYS_EXTRACT_UTC(SYSTIMESTAMP)";
                case SqlFunction.DateAdd: return RenderDateAdd(arguments, metaArguments);
                case SqlFunction.DateDiff: return RenderDateDiff(arguments, metaArguments);
                case SqlFunction.DatePart: return RenderDatePart(arguments, metaArguments);
                case SqlFunction.DateTrunc: return RenderDateTrunc(arguments, metaArguments);
                case SqlFunction.EoMonth: return "TRUNC(LAST_DAY(" + Join(arguments) + "))";
                default:
                    throw new NotSupportedException(
                        "Oracle 方言不支持函数族 " + function + "。",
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
        /// Oracle 认的是自带类型名：字符串 VARCHAR2、数值 NUMBER(p,s)、时间 TIMESTAMP；
        /// ANSI 的 <c>BIGINT</c> / <c>DATETIME</c> / <c>BIT</c> 都会抛 ORA-00902 invalid datatype。
        /// 故整数按宽度落成 NUMBER(5/10/19)，布尔落成 NUMBER(1)（0/1）。
        /// </para>
        /// </summary>
        private static string RenderCast(IList<string> arguments, IList<object> metaArguments)
        {
            Metadata.CastTarget target = Metadata.CastTypeMap.ResolveTarget(metaArguments, DialectName);

            // ★ D232：**日期 → 字符串不能走 CAST**。
            //
            //   Oracle 的 `CAST(TIMESTAMP AS VARCHAR2(n))` 结果由会话的 NLS_DATE_FORMAT 决定，
            //   而且长度不可预测：真库实测长度 30 时直接抛 `ORA-01877 内部缓冲区的字符串太长`；
            //   给到 50 能跑，但输出是 `10-11月-26 01.45.07.000000000 下午`
            //   （中文月份 + AM/PM + 9 位小数秒）—— 换成英文会话就又是另一个样子。
            //
            //   改成 TO_CHAR + 显式格式，对齐多数派：四家实测 SS 带 7 位小数秒、MySQL 6 位、
            //   **PG 与 SQLite 都是 `YYYY-MM-DD HH:MI:SS`（2/4，取多数）**。
            //   长度按别家的截断语义套 SUBSTR（四家的 CAST 到定长都会截断）。
            if (target.Kind == Metadata.CastTargetKind.String)
            {
                string format = DateToStringFormat(metaArguments);
                if (format != null)
                {
                    string text = "TO_CHAR(" + arguments[0] + ", '" + format + "')";
                    return target.LengthOrPrecision.HasValue
                        ? "SUBSTR(" + text + ", 1, "
                            + target.LengthOrPrecision.Value.ToString(CultureInfo.InvariantCulture) + ")"
                        : text;
                }
            }

            return "CAST(" + arguments[0] + " AS " + CastKeyword(target) + ")";
        }

        /// <summary>
        /// 源表达式是日期/时间类型时，返回 <c>TO_CHAR</c> 的格式串；否则 null。
        /// <para>
        /// 格式的取值依据是<b>其余四家的多数派输出</b>（D232 真库实测）：
        /// <c>DateTime</c> 用 <c>YYYY-MM-DD HH24:MI:SS</c>（与 PG / SQLite 一致，
        /// SS 与 MySQL 会多带小数秒，但那是它们自己的默认格式，本库不去改别家）。
        /// </para>
        /// </summary>
        private static string DateToStringFormat(IList<object> metaArguments)
        {
            if (metaArguments == null || metaArguments.Count < 2)
            {
                return null;
            }

            // 源类型恒在末位（前面是目标类型 + 可选尺寸，长度不定）。
            Type source = metaArguments[metaArguments.Count - 1] as Type;
            if (source == null)
            {
                return null;
            }

            Type naked = Nullable.GetUnderlyingType(source) ?? source;

            if (naked == typeof(DateTime) || naked == typeof(DateTimeOffset))
            {
                return "YYYY-MM-DD HH24:MI:SS";
            }

            if (naked == typeof(DateOnly))
            {
                return "YYYY-MM-DD";
            }

            if (naked == typeof(TimeOnly))
            {
                return "HH24:MI:SS";
            }

            return null;
        }

        /// <summary>CAST 目标关键词（Oracle）。</summary>
        private static string CastKeyword(Metadata.CastTarget target)
        {
            switch (target.Kind)
            {
                case Metadata.CastTargetKind.Boolean:
                    // Oracle 没有 BIT；0/1 的惯用表达是 NUMBER(1)。
                    return "NUMBER(1)";
                case Metadata.CastTargetKind.String:
                    // Oracle 单列的 VARCHAR2 上限是 4000 字符（SQL 层），CAST 也不支持 CLOB。
                    return target.LengthOrPrecision.HasValue
                        ? "VARCHAR2(" + target.LengthOrPrecision.Value + ")"
                        : "VARCHAR2(4000)";
                case Metadata.CastTargetKind.Decimal:
                    if (!target.LengthOrPrecision.HasValue)
                    {
                        return "NUMBER";
                    }
                    return target.Scale.HasValue
                        ? "NUMBER(" + target.LengthOrPrecision.Value + ", " + target.Scale.Value + ")"
                        : "NUMBER(" + target.LengthOrPrecision.Value + ")";
                case Metadata.CastTargetKind.DateTime:
                    return "TIMESTAMP";
                case Metadata.CastTargetKind.Int16:
                    return "NUMBER(5)";
                case Metadata.CastTargetKind.Int32:
                    return "NUMBER(10)";
                case Metadata.CastTargetKind.Int64:
                    return "NUMBER(19)";
                case Metadata.CastTargetKind.Single:
                    return "BINARY_FLOAT";
                case Metadata.CastTargetKind.Double:
                    return "BINARY_DOUBLE";
                default:
                    throw new NotSupportedException(
                        "Oracle 方言不认识 CAST 目标种类 " + target.Kind + "。",
                        "CAST",
                        DialectName,
                        null);
            }
        }

        /// <summary>FormatDate：token → Oracle TO_CHAR。格式串按 plan §4.14.2 精确匹配。</summary>
        private static string RenderFormatDate(IList<string> arguments, IList<object> metaArguments)
        {
            string format = metaArguments != null && metaArguments.Count > 0 ? (metaArguments[0] as string) : null;

            if (format == "yyyy-MM-dd HH:mm:ss")
            {
                return "TO_CHAR(" + arguments[0] + ", 'YYYY-MM-DD HH24:MI:SS')";
            }

            if (format == "yyyy-MM-dd")
            {
                return "TO_CHAR(" + arguments[0] + ", 'YYYY-MM-DD')";
            }

            // ★ 通用路径（P37）：与 PG 同构（都是 TO_CHAR + HH24/MI/SS）。
            string pattern = CSharpDateFormat.Render(
                format,
                MapToCharToken,
                CSharpDateFormat.ToCharLiteral);

            return "TO_CHAR(" + arguments[0] + ", " + CSharpDateFormat.ToSqlLiteral(pattern, false) + ")";
        }

        /// <summary>C# token → TO_CHAR 格式符（PG / Oracle 同一套）。</summary>
        private static string MapToCharToken(string token)
        {
            switch (token)
            {
                case "yyyy": return "YYYY";
                case "MM": return "MM";
                case "dd": return "DD";
                case "HH": return "HH24";
                case "mm": return "MI";
                case "ss": return "SS";
                case "fff": return "FF3";   // Oracle 的 3 位小数秒是 FF3
                default: throw new NotSupportedException("未知的日期 token：" + token, "FormatDate", null, null);
            }
        }

        /// <summary>DateAdd：Oracle 分单位走不同函数（plan §4.14.6 关键差异）。</summary>
        private static string RenderDateAdd(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            string dt = arguments[0];
            string n = arguments[1];

            switch (unit)
            {
                case DateUnit.Day: return "(" + dt + " + " + n + ")";
                case DateUnit.Hour: return "(" + dt + " + " + n + " / 24)";
                case DateUnit.Minute: return "(" + dt + " + " + n + " / 1440)";
                case DateUnit.Second: return "(" + dt + " + " + n + " / 86400)";
                case DateUnit.Week: return "(" + dt + " + " + n + " * 7)";
                case DateUnit.Month: return "ADD_MONTHS(" + dt + ", " + n + ")";
                case DateUnit.Year: return "ADD_MONTHS(" + dt + ", " + n + " * 12)";
                default: return "(" + dt + " + " + n + ")";
            }
        }

        /// <summary>
        /// DateDiff：完整间隔语义，<c>TRUNC(秒数 / 单位秒数)</c>。
        /// <para>
        /// <b>★ 不能写 <c>(b - a) * 86400</c></b>（真库实测 2026-11-08）：两个 <c>TIMESTAMP</c>
        /// 相减得到的是 <c>INTERVAL DAY TO SECOND</c>，它<b>不能乘数字</b> ——
        /// <c>ORA-00932: 数据类型不一致: 应为 NUMBER, 但却获得 INTERVAL DAY TO SECOND</c>。
        /// 只有 <c>DATE</c> 相减才是「天数」（NUMBER）；而本库的真库表与大量遗留表的日期列
        /// 都是 <c>TIMESTAMP</c>，所以这条一旦按 DATE 假设写就是「一调就报错」。
        /// </para>
        /// <para>
        /// <b>为什么不用 <c>CAST(x AS DATE)</c> 绕开</b>：DATE 只有秒精度，两个带毫秒的
        /// TIMESTAMP 先截成 DATE 再相减会差出整整 1 秒（<c>…00.9</c> 与 <c>…01.0</c> 变成 1 秒，
        /// 真差 0.1 秒），而 <c>DateDiff(Second)</c> 正好把这个差暴露出来。这里改成
        /// <b>拆 INTERVAL 的分量</b>：日 × 86400 + 时 × 3600 + 分 × 60 + 秒（秒可带小数），
        /// 对 DATE 与 TIMESTAMP 都成立（DATE 先 CAST 成 TIMESTAMP 即无操作），且逐秒精确。
        /// </para>
        /// <para>
        /// <b>代价</b>：间隔表达式在 SQL 里出现四次（日历分量各要取一次）。这是 Oracle 没有
        /// 「间隔转秒数」函数导致的 —— 宁可 SQL 长一点，也不要静默差 1 秒。
        /// </para>
        /// </summary>
        private static string RenderDateDiff(IList<string> arguments, IList<object> metaArguments)
        {
            ElapsedUnit unit = (ElapsedUnit)metaArguments[0];
            int seconds = SecondsPerUnit(unit);
            string total = IntervalSeconds(arguments[1], arguments[0]);

            return seconds == 1
                ? "TRUNC(" + total + ")"
                : "TRUNC((" + total + ") / " + seconds + ")";
        }

        /// <summary>
        /// 把 <c>b - a</c> 的间隔折成<b>秒数表达式</b>（NUMBER，可带小数）。
        /// <para>
        /// 两侧都先 <c>CAST(… AS TIMESTAMP)</c>：DATE 相减是 NUMBER、TIMESTAMP 相减是 INTERVAL，
        /// 统一成 INTERVAL 才能走 <c>EXTRACT</c>；对 TIMESTAMP 列是 no-op。
        /// 负数间隔的每个分量都是负的（<c>-1 12:00:00</c> → DAY=-1、HOUR=-12），加总即得负秒数，
        /// 与 C# 的 <c>(int)TimeSpan.TotalSeconds</c> 同向。
        /// </para>
        /// </summary>
        private static string IntervalSeconds(string later, string earlier)
        {
            string interval = "(CAST(" + later + " AS TIMESTAMP) - CAST(" + earlier + " AS TIMESTAMP))";

            return "EXTRACT(DAY FROM " + interval + ") * 86400"
                + " + EXTRACT(HOUR FROM " + interval + ") * 3600"
                + " + EXTRACT(MINUTE FROM " + interval + ") * 60"
                + " + EXTRACT(SECOND FROM " + interval + ")";
        }

        /// <summary>DatePart：Oracle EXTRACT(unit FROM dt)。</summary>
        /// <summary>
        /// DatePart：<c>EXTRACT(unit FROM x)</c>。
        /// <para>
        /// <b>两处 Oracle 专有坑</b>（真库实测 2026-11-06）：
        /// </para>
        /// <list type="number">
        /// <item><b>小时/分/秒必须先把 DATE 转成 TIMESTAMP</b>：Oracle 的
        /// <c>EXTRACT(HOUR FROM DATE)</c> 直接报 <c>ORA-30076: 对析出来源无效的析出字段</c>
        /// —— <c>DATE</c> 只允许取 YEAR/MONTH/DAY。而本库的真库表、以及大量遗留表的日期列
        /// 就是 <c>DATE</c>，所以必须 <c>CAST(x AS TIMESTAMP)</c>（对 TIMESTAMP 列是 no-op）。
        /// </item>
        /// <item><b><c>SECOND</c> 要 <c>FLOOR</c></b>：<c>EXTRACT(SECOND FROM TIMESTAMP)</c> 返回
        /// <b>带小数</b>的 NUMBER（<c>…30.5s</c> → 30.5），而 C# <c>DateTime.Second</c> 是整数 30。
        /// 不 FLOOR 会「毫秒一多就偏移 1」，正是静默错值。
        /// </item>
        /// </list>
        /// </summary>
        private static string RenderDatePart(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];

            switch (unit)
            {
                case DateUnit.Hour:
                case DateUnit.Minute:
                    return "EXTRACT(" + DateUnitKeyword(unit) + " FROM CAST(" + arguments[0] + " AS TIMESTAMP))";

                case DateUnit.Second:
                    // FLOOR 抹掉小数秒，与 C# 的整数 Second 对齐（见上面的第 2 条）。
                    return "FLOOR(EXTRACT(SECOND FROM CAST(" + arguments[0] + " AS TIMESTAMP)))";

                case DateUnit.Week:
                    // ⚠️ 旧实现让 Week 落到 default 分支、渲染成 EXTRACT(DAY …) —— 那是「日」不是「周」，
                    //    静默错值。SQL Server / MySQL / SQLite 都对 Week 构建期否决，这里保持一致：
                    //    Oracle 的 ISO 周是 TRUNC(x,'IW')（见 DateTrunc），不是 EXTRACT 的某个分量。
                    throw new NotSupportedException(
                        "Oracle 的 DatePart 不支持 Week 单位（ISO 周不等于任何 EXTRACT 分量；"
                        + "需要周序号请走原生 SQL：TO_NUMBER(TO_CHAR(x, 'IW'))）。",
                        "DatePart",
                        DialectName,
                        null);

                default:
                    return "EXTRACT(" + DateUnitKeyword(unit) + " FROM " + arguments[0] + ")";
            }
        }

        /// <summary>
        /// DateTrunc：Oracle <c>TRUNC(dt[, '格式串'])</c>。
        /// <para>
        /// <b>★ 到「日」必须写无格式串的 <c>TRUNC(x)</c></b>（真库实测 2026-11-08）：
        /// Oracle 的 <c>'DAY'</c> 不是「一天」，而是<b>本周的第一天（周日）</b> ——
        /// <c>TRUNC(2024-01-31, 'DAY')</c> 返回 <b>2024-01-28</b>，比预期早了 3 天，而且不报错。
        /// 旧实现正是把 Day 映射成 <c>'DAY'</c>，属静默错值。
        /// </para>
        /// <para>
        /// 其余单位的格式串也有坑：小时是 <c>'HH24'</c>（写 <c>'HOUR'</c> 会
        /// <c>ORA-01821: 日期格式无法识别</c>），分钟是 <c>'MI'</c>，周是 <c>'IW'</c>（ISO 周）。
        /// <b>秒没有对应格式串</b> ⇒ 构建期否决，不猜。
        /// </para>
        /// </summary>
        private static string RenderDateTrunc(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];

            switch (unit)
            {
                case DateUnit.Day: return "TRUNC(" + arguments[0] + ")";
                case DateUnit.Year: return "TRUNC(" + arguments[0] + ", 'YYYY')";
                case DateUnit.Month: return "TRUNC(" + arguments[0] + ", 'MM')";
                case DateUnit.Week: return "TRUNC(" + arguments[0] + ", 'IW')";
                case DateUnit.Hour: return "TRUNC(" + arguments[0] + ", 'HH24')";
                case DateUnit.Minute: return "TRUNC(" + arguments[0] + ", 'MI')";

                default:
                    throw new NotSupportedException(
                        "Oracle 的 DateTrunc 不支持 Second 单位（TRUNC 的格式串没有秒一级）。"
                        + "需要「截到秒」请改用 Sql.Raw<DateTime>(\"CAST(… AS TIMESTAMP(0))\")。",
                        "DateTrunc",
                        DialectName,
                        null);
            }
        }

        private static string DateUnitKeyword(DateUnit unit)
        {
            switch (unit)
            {
                case DateUnit.Year: return "YEAR";
                case DateUnit.Month: return "MONTH";
                case DateUnit.Day: return "DAY";
                case DateUnit.Hour: return "HOUR";
                case DateUnit.Minute: return "MINUTE";
                case DateUnit.Second: return "SECOND";
                default: return "DAY";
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
        /// 把本方言注册进 <see cref="DialectRegistry"/>。C# 6 无模块初始化器，必须显式调用。
        /// </summary>
        public static void Register()
        {
            DialectRegistry.Register(new OracleDialect());
        }

        /// <summary>表级锁提示：Oracle 的 ForUpdate 族走语句级；NoLock 不渲染（MVCC 无锁读，方向更紧）。</summary>
        public string RenderTableLockHint(LockType lockType)
        {
            return string.Empty;
        }

        /// <summary>
        /// 语句级 FOR UPDATE（主计划 §4.15 / V50B §4 / V52 A3）：
        /// <c> FOR UPDATE [OF "别名"."列", …]</c>，NoWait 追加 <c> NOWAIT</c>、SkipLocked 追加 <c> SKIP LOCKED</c>。
        /// <para>
        /// ★ V52 A3 落地（原为"已知缺陷：忽略别名 ⇒ 多表退化为锁全部表"）：
        /// Oracle 官方原文 —— 「the columns in the OF clause <i>only indicate which table or view rows
        /// are locked</i>. The specific columns that you specify are not significant. However, you must
        /// specify an <b>actual column name</b>」，示例即
        /// <c>SELECT … FROM employees e, departments d … FOR UPDATE OF e.salary</c>
        /// （<c>e</c> 是<b>别名</b>）⇒ 形式为「别名.任一真实列」。
        /// </para>
        /// <para>
        /// ★ V52 A2：多目标**一次**拼成一条子句（此前逐别名各调一次 ⇒ <c>FOR UPDATE FOR UPDATE</c>）。
        /// </para>
        /// <para>
        /// 列名由<b>构建期</b>解析并随 <see cref="LockTarget"/> 带入（节点树与元数据解耦，渲染期解不出）。
        /// 列名缺失的目标会被跳过 —— 那是<b>单表链</b>的合法情形（唯一表时裸 <c>FOR UPDATE</c> 等价）；
        /// 多表链上构建期已拦截，不会走到这里。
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
                    LockTarget target = targets[i];
                    if (string.IsNullOrEmpty(target.Alias) || string.IsNullOrEmpty(target.Column))
                    {
                        continue;
                    }

                    refs.Add(QuoteIdentifier(target.Alias) + "." + QuoteIdentifier(target.Column));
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
        //   Oracle 无显式 BEGIN（事务由驱动在 BeginTransaction 时开始），
        //   隔离级别也统一交给 BeginTransaction(IsolationLevel)，方言侧不下发任何前缀。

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

        /// <summary>Oracle 无显式 RELEASE SAVEPOINT（仅能被 ROLLBACK TO 隐式释放）→ 空串（no-op）。</summary>
        public string TranslateReleaseSavepoint(string name)
        {
            return string.Empty;
        }

        /// <summary>
        /// TRUNCATE TABLE（V69，<see cref="ITruncateDialect"/>）。
        /// <para>
        /// 表名引用与 SELECT 一致地走 <see cref="CollapseSchemaIntoTablename"/> 折叠
        /// （Oracle 单用户布局：schema 折叠进表名）。Oracle 的 TRUNCATE <b>无法重置自增</b>
        /// （不回收 SEQUENCE 当前值），故忽略 <paramref name="restartIdentity"/>
        /// （若用户要 Restart，守卫已在更早处抛 <c>NotSupportedException</c>）。
        /// </para>
        /// </summary>
        public string RenderTruncate(string schema, string table, bool restartIdentity)
        {
            // ★ 与 BulkInsert / MERGE / DELETE 共用同一处限定规则（P47）：这是原先的<b>第三份</b>复制。
            //   schema 为空时不折叠（折叠会拼出 "_TMP_X" 这种带前导下划线的名字，表不存在）；
            //   临时表的表位就是 schema = null，它天然在当前用户下 —— RenderQualifiedTarget 已覆盖。
            return "TRUNCATE TABLE " + RenderQualifiedTarget(schema, table);
        }

        // ─────────────────────── 批量 INSERT 驱动通道（V71，IBulkInsertDialect） ───────────────────────

        /// <summary>
        /// 数组绑定（ArrayBindCount）把实体集合批量灌进目标表。
        /// <para>
        /// ★ 为什么不用 <c>OracleBulkCopy</c>：它是「直接路径加载」，要求目标表<b>无主键/无唯一约束/无索引</b>
        /// （有约束的普通业务表会报 ORA-39826）。数组绑定是 Oracle 官方的<b>标准批量 DML</b>，
        /// 一条 INSERT 配 <c>ArrayBindCount = N</c> 绑定 N 行，既快又对任意表（含自增主键）通用。
        /// </para>
        /// <para>
        /// 表名遵循与 SELECT/TRUNCATE 一致的 <see cref="CollapseSchemaIntoTablename"/> 折叠规则。
        /// </para>
        /// <para>
        /// <b>事务（V73）</b>：数组绑定是标准 DML，有活动事务时把 <see cref="OracleCommand.Transaction"/>
        /// 设为外层事务，让 bulk 写入参与事务原子性（否则走连接自动提交，回滚撤销不掉）。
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
            OracleConnection oracleConnection = connection as OracleConnection;
            if (oracleConnection == null)
            {
                throw new NotSupportedException(
                    "Oracle 方言的批量插入通道要求底层连接是 Oracle.ManagedDataAccess.Client.OracleConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 OracleConnection 作为连接工厂。",
                    "批量插入",
                    DialectName,
                    null);
            }

            // ★ <b>表名必须走与渲染器同一处限定规则</b>（P47）。
            //   原先这里是<b>第四份</b>内联实现：先拼出 <c>schema + "." + table</c>，再整体
            //   <c>QuoteIdentifier</c> —— 于是渲染成 <c>"APP.Orders"</c>：Oracle 把带引号的
            //   整个串当成<b>一个表名</b>（引号里的点不是限定符）⇒ <c>ORA-00942</c>。
            //   非折叠分支的正确写法是 <b>两段各加引用符</b>：<c>"APP"."Orders"</c> ——
            //   渲染器（OracleRenderer）与 L3 的 <see cref="RenderQualifiedTarget"/> 都是这么写的。
            //   ★ 这个分支一直没被发现，是因为<b>真库测试的 Oracle 一律折叠</b>
            //   （见 RealDbTargets 的注释：`[Table]` 里的 schema 常量是小写，不折叠会被当成另一个
            //   schema）⇒ 非折叠路径在真库上从未被执行过。
            string target = RenderQualifiedTarget(schema, tableName);

            // 列清单：INSERT INTO t (col1, col2) VALUES (:col1, :col2)，参数名与列名同名（BindByName）。
            var columnRefs = new List<string>(columns.Count);
            for (int i = 0; i < columns.Count; i++)
            {
                columnRefs.Add(QuoteIdentifier(columns[i].ColumnName));
            }

            string sql = "INSERT INTO " + target
                + " (" + string.Join(", ", columnRefs) + ")"
                + " VALUES (" + string.Join(", ", BuildParamNames(columns)) + ")";

            using (OracleCommand command = oracleConnection.CreateCommand())
            {
                command.CommandText = sql;
                command.BindByName = true;
                command.ArrayBindCount = entities.Count;

                // 事务：有活动事务时挂到外层事务，参与原子性（V73）。
                if (transaction != null)
                {
                    command.Transaction = transaction as OracleTransaction;
                }

                // 每列一个数组参数，长度 = 实体数。类型必须用 OracleDbType（数组绑定按库类型写值）。
                for (int c = 0; c < columns.Count; c++)
                {
                    ColumnInfo column = columns[c];
                    // ★ D358：<b>必须用 ProviderType</b>（转换后的类型），与 <see cref="BuildColumnArray"/>
                    //   的 elementType 同口径。取 ClrType 会得到「参数 DbType = Varchar2、数组元素 = byte[]」
                    //   ⇒ ODP.NET 抛 InvalidCastException（这就是「string → byte[] 转换器不能走批量」的真因）。
                    //   两条数组绑定通道（INSERT / UPDATE-DELETE 临时表）都走这里，改法必须一致。
                    OracleDbType dbType = ResolveOracleDbType(column.ProviderType);
                    Array values = BuildColumnArray(column, entities);
                    OracleParameter parameter = new OracleParameter(":" + column.ColumnName, dbType);
                    parameter.Value = values;

                    // ★ null 处理：数组元素无法表达「值类型列的 NULL」（decimal?/int? 的 null 会退化成 0/MinValue）。
                    // 用 ArrayBindStatus 逐行标记：值为 null 的行标 NullInsert，让 ODP.NET 写 NULL 而非默认值。
                    parameter.ArrayBindStatus = BuildBindStatus(column, entities);

                    command.Parameters.Add(parameter);
                }

                command.ExecuteNonQuery();
            }

            return entities.Count;
        }

        private static List<string> BuildParamNames(IList<ColumnInfo> columns)
        {
            List<string> names = new List<string>(columns.Count);
            for (int i = 0; i < columns.Count; i++)
            {
                names.Add(":" + columns[i].ColumnName);
            }

            return names;
        }

        /// <summary>
        /// CLR 类型 → OracleDbType（数组绑定按库类型写值）。
        /// <para>
        /// <b>★ 必须与渲染器（<c>OracleRenderer.NormalizeValueAndDbType</c>）的约定逐项对齐</b>
        /// （D178 真库实测修正）。两处曾经分叉，后果是「单行写对、批量写坏」这类最难查的缺陷：
        /// </para>
        /// <list type="bullet">
        /// <item><b>Guid → <c>Varchar2</c>（原 <c>Raw</c>）</b>：Oracle 无原生 GUID，真库里落成
        /// <c>VARCHAR2(36)</c> 字符串。按 <c>Raw</c> 绑 16 字节会被 Oracle <b>隐式转成 32 位十六进制文本</b>
        /// 存进字符串列 —— 读回按 <c>Guid.Parse("N")</c> 解析就得到<b>字节序反转</b>的 Guid，
        /// 而且 <c>WHERE g = '…'</c> 永远不命中（实测批量更新返回 0 行）。</item>
        /// <item><b>DateTime → <c>TimeStamp</c>（原 <c>Date</c>）</b>：<c>Date</c> 只有秒精度，
        /// 批量插入会把毫秒抹掉（实测 <c>.250</c> → <c>.000</c>），与单行通道不一致。</item>
        /// </list>
        /// </summary>
        private static OracleDbType ResolveOracleDbType(Type clrType)
        {
            Type underlying = Nullable.GetUnderlyingType(clrType) ?? clrType;

            if (underlying == typeof(string)) return OracleDbType.Varchar2;
            if (underlying == typeof(bool)) return OracleDbType.Int16;      // Oracle 无 BOOLEAN 列，用 NUMBER(1)
            if (underlying == typeof(byte[])) return OracleDbType.Blob;
            if (underlying == typeof(DateTime)) return OracleDbType.TimeStamp;
            if (underlying == typeof(DateOnly)) return OracleDbType.Date;
            // TimeOnly → IntervalDS（Oracle 无 TIME 类型），值按 TimeSpan 数组绑定。
            if (underlying == typeof(TimeOnly)) return OracleDbType.IntervalDS;
            // D184：uint 按 long 载体绑（NUMBER(19)），与单行通道一致。
            if (underlying == typeof(uint)) return OracleDbType.Int64;
            // D187：时长 → INTERVAL DAY TO SECOND；带偏移时间 → TIMESTAMP WITH TIME ZONE
            //   （与单行通道的载体一致，见 ITimeSpanDialect / IDateTimeOffsetDialect）。
            if (underlying == typeof(TimeSpan)) return OracleDbType.IntervalDS;
            if (underlying == typeof(DateTimeOffset)) return OracleDbType.TimeStampTZ;
            if (underlying == typeof(decimal)) return OracleDbType.Decimal;
            if (underlying == typeof(double)) return OracleDbType.Double;
            if (underlying == typeof(float)) return OracleDbType.Single;
            // Guid 按字符串绑定（见上方说明）：列是 VARCHAR2(36)，与单行通道一致。
            if (underlying == typeof(Guid)) return OracleDbType.Varchar2;
            if (underlying == typeof(int)) return OracleDbType.Int32;
            if (underlying == typeof(long)) return OracleDbType.Int64;
            if (underlying == typeof(short)) return OracleDbType.Int16;

            if (underlying.IsEnum) return OracleDbType.Int32;

            throw new NotSupportedException(
                "Oracle 批量插入通道不支持的列类型 " + underlying.FullName + "。",
                "批量插入",
                DialectName,
                null);
        }

        /// <summary>
        /// 构建某列的 <see cref="OracleParameter.ArrayBindStatus"/> 数组（长度 = 实体数）：
        /// 值为 null 的行标 <c>NullInsert</c>（写 NULL），其余标 <c>Success</c>（写数组值）。
        /// <para>
        /// ★ 这是 ODP.NET 数组绑定处理 null 的<b>唯一正确方式</b>：值类型列（decimal?/int?/DateTime?）
        /// 的 null 无法用数组元素表达（会退化成 0/MinValue），必须靠逐行状态标记区分 NULL 与默认值。
        /// </para>
        /// </summary>
        private static OracleParameterStatus[] BuildBindStatus(ColumnInfo column, IList<object> entities)
        {
            OracleParameterStatus[] statuses = new OracleParameterStatus[entities.Count];
            for (int e = 0; e < entities.Count; e++)
            {
                object raw = column.Property.GetValue(entities[e], null);
                statuses[e] = (raw == null || raw == DBNull.Value)
                    ? OracleParameterStatus.NullInsert
                    : OracleParameterStatus.Success;
            }

            return statuses;
        }

        /// <summary>把某列的实体值收集成与实体数等长的数组（供 ArrayBindCount 绑定）。</summary>
        private static Array BuildColumnArray(ColumnInfo column, IList<object> entities)
        {
            // ★ D358：取 <b>ProviderType</b> —— 值在下面已经过 <c>Converter.ToProvider</c>，
            //   数组元素类型必须与转换后的值一致（否则 <c>values.SetValue</c> 抛
            //   「Object cannot be stored in an array of this type」）。
            //   无转换器时 <c>ProviderType == ClrType</c>，行为逐字不变。
            Type elementType = Nullable.GetUnderlyingType(column.ProviderType) ?? column.ProviderType;

            // 枚举：以底层整型数组绑定。
            if (elementType.IsEnum)
            {
                elementType = Enum.GetUnderlyingType(elementType);
            }

            // ★ D178：Guid 按字符串数组绑定（列是 VARCHAR2(36)，见 ResolveOracleDbType 的说明）。
            //   若照 Guid[] 交给驱动，它会按 RAW(16) 写，落进字符串列就变成十六进制文本。
            bool guidAsText = elementType == typeof(Guid);
            if (guidAsText)
            {
                elementType = typeof(string);
            }

            // ★ D182：DateOnly → DateTime[]；TimeOnly → TimeSpan[]（IntervalDS 的数组形态）。
            //   与 ResolveOracleDbType 的声明必须一一对应，否则「单行对、批量错」（D178 的老坑）。
            bool dateOnlyAsDateTime = elementType == typeof(DateOnly);
            if (dateOnlyAsDateTime)
            {
                elementType = typeof(DateTime);
            }

            bool timeOnlyAsSpan = elementType == typeof(TimeOnly);
            if (timeOnlyAsSpan)
            {
                elementType = typeof(TimeSpan);
            }

            // ★ D184：uint 按 long 数组绑定（NUMBER(19)），与 ResolveOracleDbType 的声明一一对应。
            bool uintAsInt64 = elementType == typeof(uint);
            if (uintAsInt64)
            {
                elementType = typeof(long);
            }

            Array values = Array.CreateInstance(elementType, entities.Count);

            for (int e = 0; e < entities.Count; e++)
            {
            object raw = column.Property.GetValue(entities[e], null);

            // ★ D342：值转换器（与参数通道 `ParameterCollector` 同口径）。
            //   放在 `Convert.ChangeType` 之前 —— 先换成 provider 值，再做载体归一。
            //   ★ D358：<b>改类型</b>的转换器（如 <c>string → byte[]</c>）现在也支持 ——
            //     `elementType` 已按 `ProviderType` 取（见本方法开头），与这里转换后的值一致。
            if (raw != null && raw != DBNull.Value && column.Converter != null)
            {
                // 用公共接口（`ToProviderValue` 是 internal，跨程序集不可见）。
                raw = column.Converter.ToProvider(raw);
            }

            if (raw != null && raw != DBNull.Value)
            {
                if (elementType.IsEnum)
                {
                    raw = Convert.ChangeType(raw, elementType);
                }

                    if (guidAsText)
                    {
                        raw = ((Guid)raw).ToString();
                    }

                    if (dateOnlyAsDateTime)
                    {
                        raw = ((DateOnly)raw).ToDateTime(TimeOnly.MinValue);
                    }

                    if (timeOnlyAsSpan)
                    {
                        raw = ((TimeOnly)raw).ToTimeSpan();
                    }

                    if (uintAsInt64)
                    {
                        raw = BulkValueNormalizer.Normalize(raw);
                    }

                    values.SetValue(raw, e);
                }
                // null 值不写数组（该位置留 default(T)），由 BuildBindStatus 标记为 NullInsert 处理。
            }

            return values;
        }

        // ─────────────────────── 批量 UPDATE/DELETE 临时表通道（V75，IUpdateDeleteBulkDialect） ───────────────────────

        /// <summary>Oracle 的 CREATE GLOBAL TEMPORARY TABLE 是 DDL，隐式提交事务 → true。</summary>
        bool IUpdateDeleteBulkDialect.StagingDdlImplicitCommit
        {
            get { return true; }
        }

        /// <summary>临时表名：<c>upd_staging_xxx</c>（全局临时表，动态创建、用完即删）。</summary>
        string IUpdateDeleteBulkDialect.NewStagingTableName(string targetSchema)
        {
            return "upd_staging_" + Guid.NewGuid().ToString("N").Substring(0, 8);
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

        string IUpsertBulkDialect.NewStagingTableName()
        {
            return ((IUpdateDeleteBulkDialect)this).NewStagingTableName(null);
        }

        /// <summary>
        /// 建 staging 是否隐式提交：<b>Oracle 是 true</b>。
        /// <para>
        /// 它没有会话级临时表语法（<c>GLOBAL TEMPORARY TABLE</c> 的表定义持久、必须 DROP），
        /// 而 <c>CREATE</c>/<c>DROP</c> 都是 DDL ⇒ 会把连接上未完成的工作隐式提交。
        /// 核心层据此<b>不</b>把四步包进事务（包了也白包），并如实告知该路径不具备整体原子性。
        /// </para>
        /// </summary>
        bool IUpsertBulkDialect.StagingDdlImplicitCommit
        {
            get { return true; }
        }

        /// <summary>
        /// 建窄全局临时表：显式列定义（不含主键索引），规避 <c>AS SELECT * FROM target</c> 复制
        /// 主键索引导致 MERGE 报 ORA-14452「临时表中索引正在使用」的问题。
        /// </summary>
        string IUpdateDeleteBulkDialect.RenderCreateStagingTable(string tempTableName, IList<ColumnInfo> columns)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("CREATE GLOBAL TEMPORARY TABLE ").Append(QuoteIdentifier(tempTableName)).Append(" (");
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(columns[i].ColumnName))
                  .Append(' ').Append(RenderColumnType(columns[i]));
            }

            sb.Append(") ON COMMIT PRESERVE ROWS");
            return sb.ToString();
        }

        /// <summary>
        /// 清理全局临时表：先 <c>TRUNCATE</c> 解除「MERGE 正在使用」状态（否则直接 DROP 报
        /// ORA-14452），再 <c>DROP</c> 删除 schema 对象定义。用匿名 PL/SQL 块一次完成两步。
        /// </summary>
        string IUpdateDeleteBulkDialect.RenderDropStagingTable(string tempTableName)
        {
            string q = QuoteIdentifier(tempTableName);

            // ★ 幂等：先查 user_tables（Oracle 没有 DROP TABLE IF EXISTS）。
            //   不存在 ⇒ 空循环什么都不做；存在 ⇒ 先 TRUNCATE 解除「正在使用」再 DROP。
            //   不这么做的话，建表失败时 finally 里的 DROP 会抛 ORA-00942，掩盖真正的失败原因。
            // ★ 与 ITempTableDialect.RenderDropTempTable 同一条转义规则（P46）：
            //   PL/SQL 块整体是**单引号字符串字面量**，嵌进去的标识符里的单引号必须翻倍，
            //   否则名字里的 ' 会把字面量提前闭合。标识符引用（""）不能代替这一步。
            string literalQ = q.Replace("'", "''");

            return "BEGIN FOR r IN (SELECT 1 FROM user_tables WHERE UPPER(table_name) = '"
                + tempTableName.ToUpperInvariant().Replace("'", "''") + "') LOOP "
                + "EXECUTE IMMEDIATE 'TRUNCATE TABLE " + literalQ + "';"
                + " EXECUTE IMMEDIATE 'DROP TABLE " + literalQ + "'; END LOOP; END;";
        }

        /// <summary>灌数：数组绑定（复用 <see cref="BulkInsert"/> 的列类型映射与 null 处理）。</summary>
        void IUpdateDeleteBulkDialect.BulkLoad(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities)
        {
            OracleConnection oracleConnection = connection as OracleConnection;
            if (oracleConnection == null)
            {
                throw new NotSupportedException(
                    "Oracle 方言的临时表批量路径要求底层连接是 Oracle.ManagedDataAccess.Client.OracleConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 OracleConnection 作为连接工厂。",
                    "UPDATE/DELETE 批量",
                    DialectName,
                    null);
            }

            var columnRefs = new List<string>(columns.Count);
            for (int i = 0; i < columns.Count; i++)
            {
                columnRefs.Add(QuoteIdentifier(columns[i].ColumnName));
            }

            string sql = "INSERT INTO " + QuoteIdentifier(tempTableName)
                + " (" + string.Join(", ", columnRefs) + ")"
                + " VALUES (" + string.Join(", ", BuildParamNames(columns)) + ")";

            using (OracleCommand command = oracleConnection.CreateCommand())
            {
                command.CommandText = sql;
                command.BindByName = true;
                command.ArrayBindCount = entities.Count;

                if (transaction != null)
                {
                    command.Transaction = transaction as OracleTransaction;
                }

                for (int c = 0; c < columns.Count; c++)
                {
                    ColumnInfo column = columns[c];
                    // ★ D358：<b>必须用 ProviderType</b>（转换后的类型），与 <see cref="BuildColumnArray"/>
                    //   的 elementType 同口径。取 ClrType 会得到「参数 DbType = Varchar2、数组元素 = byte[]」
                    //   ⇒ ODP.NET 抛 InvalidCastException（这就是「string → byte[] 转换器不能走批量」的真因）。
                    //   两条数组绑定通道（INSERT / UPDATE-DELETE 临时表）都走这里，改法必须一致。
                    OracleDbType dbType = ResolveOracleDbType(column.ProviderType);
                    Array values = BuildColumnArray(column, entities);
                    OracleParameter parameter = new OracleParameter(":" + column.ColumnName, dbType);
                    parameter.Value = values;
                    parameter.ArrayBindStatus = BuildBindStatus(column, entities);
                    command.Parameters.Add(parameter);
                }

                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 用临时表批量更新目标表（Oracle 无多表 UPDATE，走 MERGE）：
        /// <c>MERGE INTO target t USING tmp s ON (t.pk = s.pk) WHEN MATCHED THEN UPDATE SET t.c = s.c, …</c>。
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
            sb.Append("MERGE INTO ").Append(target).Append(' ').Append(QuoteIdentifier(targetAlias))
              .Append(" USING ").Append(QuoteIdentifier(tempTableName)).Append(' ').Append(QuoteIdentifier(sourceAlias))
              .Append(" ON (");

            AppendKeyJoin(sb, targetAlias, sourceAlias, keys);

            sb.Append(") WHEN MATCHED THEN UPDATE SET ");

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
        /// 用临时表批量删除目标表。Oracle 的 MERGE 不支持「纯 DELETE」分支（<c>WHEN MATCHED THEN DELETE</c>
        /// 报 ORA-00905——DELETE 只能是 <c>UPDATE ... DELETE WHERE</c> 的附属子句），故改用
        /// 「子查询 IN」形态：单主键 <c>WHERE pk IN (SELECT pk FROM tmp)</c>，复合主键
        /// <c>WHERE (a,b) IN (SELECT a,b FROM tmp)</c>。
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

            // ★ Oracle 的**表别名不能写 AS**（列别名可以）—— 写成 `tbl AS t` 会 ORA-00933。
            sb.Append(" FROM ").Append(target).Append(' ').Append(QuoteIdentifier(targetAlias))
              .Append(" INNER JOIN ").Append(QuoteIdentifier(tempTableName))
              .Append(' ').Append(QuoteIdentifier(sourceAlias))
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

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("DELETE FROM ").Append(target).Append(" WHERE ");

            if (keys.Count == 1)
            {
                sb.Append(QuoteIdentifier(keys[0].ColumnName)).Append(" IN (SELECT ")
                  .Append(QuoteIdentifier(keys[0].ColumnName)).Append(" FROM ")
                  .Append(QuoteIdentifier(tempTableName)).Append(')');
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

                sb.Append(" FROM ").Append(QuoteIdentifier(tempTableName)).Append(')');
            }

            return new RenderedSql(sb.ToString(), new List<ParameterSpec>());
        }

        /// <summary>拼目标表全限定名（已加引用符；折叠开关生效时拼成单标识符）。</summary>
        /// <summary>
        /// <b>把「schema + 表名」渲染成限定名 —— 全方言唯一一处实现</b>（P47）。
        /// <para>
        /// 折叠分支：<c>QuoteIdentifier(schema + "_" + table)</c>（单用户布局，schema 并进表名）；
        /// 非折叠分支：<c>QuoteIdentifier(schema) + "." + QuoteIdentifier(table)</c> ——
        /// <b>两段各加引用符</b>，因为引号里的点<b>不是</b>限定符。
        /// </para>
        /// <para>
        /// ★ 此前这段逻辑在四个地方各写了一遍（渲染器 / <c>RenderTruncate</c> / 本方法 /
        /// <c>BulkInsert</c> 的内联版），其中 <c>BulkInsert</c> 那份写错（整体加引号）——
        /// 同一不变式多出口，又一次。现在只剩这一处。
        /// </para>
        /// </summary>
        private string RenderQualifiedTarget(string targetSchema, string targetTable)
        {
            // ★ 收口到 <see cref="QualifiedTableName.Render"/>（P49）：折叠规则只有一份实现，
            //   本方法与渲染器 / BulkInsert / L3 的 MERGE·DELETE 都调它，不会再出现「某处忘了看开关」。
            return QualifiedTableName.Render(this, targetSchema, targetTable);
        }

        /// <summary>CLR 类型 → Oracle 窄临时表列类型（V75，只覆盖批量 Update/Delete 常用类型）。</summary>
        private static string RenderColumnType(ColumnInfo column)
        {
            if (!string.IsNullOrEmpty(column.ExplicitDbType))
            {
                return column.ExplicitDbType;
            }

            Type t = Nullable.GetUnderlyingType(column.ProviderType) ?? column.ProviderType;

            if (t == typeof(bool)) return "NUMBER(1)";
            if (t == typeof(byte) || t == typeof(short) || t == typeof(int)) return "NUMBER(10)";
            if (t == typeof(long)) return "NUMBER(19)";
            if (t == typeof(float) || t == typeof(double)) return "BINARY_DOUBLE";
            if (t == typeof(decimal)) return "NUMBER(" + (column.Precision > 0 ? column.Precision : 18) + "," + (column.Scale > 0 ? column.Scale : 6) + ")";
            if (t == typeof(DateTime)) return "TIMESTAMP";
            if (t == typeof(Guid)) return "VARCHAR2(36)";
            if (t == typeof(byte[])) return "BLOB";
            if (t == typeof(string)) return "VARCHAR2(" + (column.Length > 0 ? column.Length : 255) + ")";

            return "VARCHAR2(255)";
        }

        /// <summary>拼键匹配条件：<c>"t"."key" = "s"."key" AND …</c>。</summary>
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
