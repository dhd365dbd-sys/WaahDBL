using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Npgsql;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 方言实现。
    /// <para>
    /// 数据驱动（D38）：本类只有标志表 + 标识符引用 + 分页模板，无 visitor、无节点判断。
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect
        : IDialect, IIdentifierDialect, IFunctionDialect, IOutputDialect, ILockDialect,
          ISavepointDialect, ISetOperationGroupingDialect, IQueryRendererProvider, ITruncateDialect,
          IBulkInsertDialect, IUpdateDeleteBulkDialect, IStatementParameterLimitDialect,
          IUpsertBulkDialect
    {
        /// <summary>方言名（注册表键）。</summary>
        public const string DialectName = "PostgreSql";

        /// <summary>
        /// 建一个本方言自己的语句渲染器。
        /// <para>
        /// PostgreSQL 的 SQL 怎么拼、词序怎么排，由 <see cref="PostgreSqlRenderer"/> 决定；
        /// Core 只在需要时经 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
        /// </para>
        /// <para>
        /// <b>现状</b>：实现由 SQL Server 的渲染器整体复制而来，内部仍读本方言的
        /// <c>Switches</c> 做分流；下一步按 PostgreSQL 形态就地收敛。
        /// </para>
        /// <para>
        /// 每次调用返回<b>新实例</b>：渲染器持有输出缓冲与参数表，是可变对象；
        /// 而方言实例是无状态可共享的（见 <see cref="IQueryRendererProvider"/> 的说明）。
        /// </para>
        /// </summary>
        /// <returns>新的渲染器实例。</returns>
        public IQueryRenderer CreateRenderer()
        {
            return new PostgreSqlRenderer(this);
        }

        /// <summary>方言名。</summary>
        public string Name
        {
            get { return DialectName; }
        }

        /// <summary>能力标志集。</summary>
        public DialectCapabilities Capabilities
        {
            get { return PostgreSqlCapabilities.Instance; }
        }

        /// <summary>
        /// 集合运算操作数的分组模型（V44）：<b>INTERSECT 绑得更紧</b>。
        /// <para>
        /// 原文：「Without parentheses, UNION and EXCEPT associate left-to-right,
        /// but INTERSECT binds more tightly than those two operators.」
        /// </para>
        /// </summary>
        public SetOperationGroupingModel SetOperationGrouping
        {
            get { return SetOperationGroupingModel.IntersectTighter; }
        }

        /// <summary>
        /// 标识符长度上限：<b>63</b>。
        /// <para>
        /// ⚠️ PostgreSQL 对超长标识符是<b>静默截断</b>（不是报错）—— 别名会被截到 63 字符且
        /// 与用户预期不符，所以这里同样要拦。P29 消费点见 <see cref="IIdentifierDialect"/>。
        /// </para>
        /// </summary>
        public int MaxIdentifierLength
        {
            get { return 63; }
        }

        /// <summary>参数前缀。Npgsql 受理 <c>@</c> 形态。</summary>
        public string ParameterPrefix
        {
            get { return "@"; }
        }

        /// <summary>
        /// <b>IN 列表元素上限 = 32767</b>（= 协议参数上限 65535 的<b>一半</b>）。
        /// <para>
        /// PostgreSQL 对 <c>IN (…)</c> 列表<b>没有</b>独立的表达式数限制（那是 Oracle 的 1000）；
        /// 真正的硬限是 <b>Bind 消息里的参数个数（int16 计数 ⇒ 65535）</b>。
        /// 所以这个值是本库的<b>政策上限</b>：取协议上限的一半，留另一半给语句里其它参数。
        /// </para>
        /// </summary>
        public int MaxInParameterCount
        {
            get { return 32767; }
        }

        /// <summary>
        /// PostgreSQL 协议层参数数上限 65535（Bind 消息的 int16 计数）。
        /// </summary>
        int IStatementParameterLimitDialect.MaxStatementParameterCount
        {
            get { return 65535; }
        }

        /// <summary>
        /// 引用标识符：双引号包裹，内部双引号翻倍（ANSI 规则）。
        /// <para>
        /// ⚠️ 注意 PG 的标识符默认折叠为小写：未加引号的 <c>LotNo</c> 会变成 <c>lotno</c>。
        /// 加引号后大小写敏感——这正是"表名/列名恒等、不猜约定"在 PG 上的额外收益：
        /// 生成的 SQL 与建库时的引号写法一致才安全，靠约定转换必然出错。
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
        /// 只取前 N 行。
        /// </summary>
        /// <param name="take">行数。</param>
        /// <returns>SQL 片段。</returns>
        public string SelectPagination(int take)
        {
            return " LIMIT " + take.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 跳过 N 行取 M 行。PG 的 OFFSET 允许独立出现（不带 LIMIT），
        /// 但 WaahDBL 对"只 Skip 不给 Take"统一采取构建期否决（见 D51）。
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
        /// LIKE 的 ESCAPE 子句。PG 标准形态 <c>ESCAPE '\'</c>。
        /// </summary>
        /// <param name="escapeChar">转义字符。</param>
        /// <returns>SQL 片段。</returns>
        public string LikeEscapeClause(char escapeChar)
        {
            return " ESCAPE '" + escapeChar + "'";
        }

        /// <summary>
        /// 标量函数名翻译（PostgreSQL 方言）。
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
                // D214：PG 原生 GREATEST/LEAST **忽略 NULL**（全 NULL 才 NULL），是**偏离 SQL 标准**的
                // （PG 文档自己写明 "This is a deviation from the SQL standard"；18.6 实测 GREATEST(10,NULL,5)=10）。
                // 本库统一到标准语义 ⇒ 外面套一层 NULL 守卫，把「忽略」扳回「传染」。
                case SqlFunction.Greatest: return RenderExtremumWithNullGuard(arguments, "GREATEST");
                case SqlFunction.Least: return RenderExtremumWithNullGuard(arguments, "LEAST");
                case SqlFunction.NullIf: return "NULLIF(" + Join(arguments) + ")";
                // D222：GROUPING(col) —— 只有部分方言有（SQLite 没有，构建期已否决）。
                case SqlFunction.Grouping: return "GROUPING(" + Join(arguments) + ")";
                case SqlFunction.Length: return "LENGTH(" + Join(arguments) + ")";
                case SqlFunction.Lower: return "LOWER(" + Join(arguments) + ")";
                case SqlFunction.Upper: return "UPPER(" + Join(arguments) + ")";
                case SqlFunction.TrimEnd: return "RTRIM(" + Join(arguments) + ")";
                case SqlFunction.TrimStart: return "LTRIM(" + Join(arguments) + ")";
                case SqlFunction.Trim: return "TRIM(" + Join(arguments) + ")";
                case SqlFunction.Left: return "LEFT(" + Join(arguments) + ")";
                case SqlFunction.Right: return "RIGHT(" + Join(arguments) + ")";
                case SqlFunction.CharIndex: return "POSITION(" + arguments[0] + " IN " + arguments[1] + ")";
                case SqlFunction.Replace: return "REPLACE(" + Join(arguments) + ")";
                // D362：PG 9.1+ 原生 reverse(text)，按**字符**倒排 —— 真库实测 'a😀b' → 'b😀a'，
                //   中文与 emoji 都不拆（这是五家里语义最正的一家）。
                case SqlFunction.Reverse: return "REVERSE(" + Join(arguments) + ")";
            // ★ D360：PG 有原生 lpad/rpad（按字符，不是字节）。
            case SqlFunction.Lpad: return "LPAD(" + Join(arguments) + ")";
            case SqlFunction.Rpad: return "RPAD(" + Join(arguments) + ")";
                case SqlFunction.Substring: return "SUBSTRING(" + Join(arguments) + ")";
                case SqlFunction.Round: return "ROUND(" + Join(arguments) + ")";
                case SqlFunction.Abs: return "ABS(" + Join(arguments) + ")";
                case SqlFunction.Sqrt: return "SQRT(" + Join(arguments) + ")";
                case SqlFunction.Exp: return "EXP(" + Join(arguments) + ")";
                // ★ PG 的 LOG(x) 是**以 10 为底**，LN(x) 才是自然对数（D338）——
                //   与 SQL Server / MySQL 的 LOG 语义相反。写错就是静默算成 log10。
                case SqlFunction.Log: return "LN(" + Join(arguments) + ")";
                case SqlFunction.Sign: return "SIGN(" + Join(arguments) + ")";
                // ★ PG 原生就是 TRUNC，且**必须带位数**（单参 TRUNC 在 PG 上是「截断到日期」的歧义）。
                case SqlFunction.Trunc:
                    return arguments.Count == 1
                        ? "TRUNC(" + arguments[0] + ", 0)"
                        : "TRUNC(" + Join(arguments) + ")";
                case SqlFunction.Ceiling: return "CEILING(" + Join(arguments) + ")";
                case SqlFunction.Floor: return "FLOOR(" + Join(arguments) + ")";
                case SqlFunction.Power: return "POWER(" + Join(arguments) + ")";
                case SqlFunction.Mod: return "MOD(" + Join(arguments) + ")";
                case SqlFunction.Concat: return "CONCAT(" + Join(arguments) + ")";
                case SqlFunction.Cast: return RenderCast(arguments, metaArguments);
                case SqlFunction.FormatDate: return RenderFormatDate(arguments, metaArguments);
                // ★ NOW() 是 timestamptz，取值是「那个时刻」，读回时 Npgsql 会换成 UTC 的墙上时间
                //   （Kind=Utc）—— 与另外四家「服务器本地墙钟」的口径不同。LOCALTIMESTAMP 是
                //   timestamp（无时区）的会话本地墙钟，才是 Sql.Func.Now 承诺的东西。
                //   真库实测：PG 服务器 TZ=UTC 时两者数值相同、Kind 不同（Utc vs Unspecified），
                //   一旦服务器时区不是 UTC，NOW() 就会整体偏移。
                case SqlFunction.Now: return "LOCALTIMESTAMP";
                case SqlFunction.UtcNow: return "(NOW() AT TIME ZONE 'UTC')";
                case SqlFunction.DateAdd: return RenderDateAdd(arguments, metaArguments);
                case SqlFunction.DateDiff: return RenderDateDiff(arguments, metaArguments);
                case SqlFunction.DatePart: return RenderDatePart(arguments, metaArguments);
                case SqlFunction.DateTrunc: return RenderDateTrunc(arguments, metaArguments);
                case SqlFunction.EoMonth: return "(date_trunc('month', " + arguments[0] + ") + INTERVAL '1 month' - INTERVAL '1 day')";
                default:
                    throw new NotSupportedException(
                        "PostgreSQL 方言不支持函数族 " + function + "。",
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
        /// 行内极值（D214）：把 PG 原生「忽略 NULL」的语义扳回 SQL 标准。
        /// <para>
        /// 形态：<c>CASE WHEN a IS NULL OR b IS NULL THEN NULL ELSE GREATEST(a, b) END</c>。
        /// 选「守卫 + 原生」而不是像 SQL Server 那样用全对比较链，原因：PG 有原生函数，
        /// 让数据库自己做类型决议（date / timestamptz / numeric 的公共类型）最稳；
        /// 守卫只负责回答一个问题 —— 「有没有 NULL」，代价是实参各出现两次。
        /// </para>
        /// </summary>
        /// <param name="arguments">已渲染的实参。</param>
        /// <param name="functionName">GREATEST / LEAST。</param>
        /// <returns>SQL 片段。</returns>
        private static string RenderExtremumWithNullGuard(IList<string> arguments, string functionName)
        {
            StringBuilder nullChecks = new StringBuilder();
            for (int i = 0; i < arguments.Count; i++)
            {
                if (i > 0)
                {
                    nullChecks.Append(" OR ");
                }

                nullChecks.Append(arguments[i]).Append(" IS NULL");
            }

            return "(CASE WHEN " + nullChecks + " THEN NULL ELSE "
                + functionName + "(" + Join(arguments) + ") END)";
        }

        // ───────── 日期时间 / CAST / 格式化 helper（主计划 §4.14.2 / §4.14.6）─────────

        /// <summary>
        /// CAST：目标种类由 CastTypeMap 裁决，<b>关键词在本方持有</b>。
        /// <para>
        /// 与 ANSI/SQL Server 的两处实质差异：① PostgreSQL <b>没有 DATETIME 类型</b>（要 TIMESTAMP）；
        /// ② <c>BIT</c> 是位串（bit(n)）而不是布尔，布尔要用 <c>BOOLEAN</c>。
        /// </para>
        /// </summary>
        private static string RenderCast(IList<string> arguments, IList<object> metaArguments)
        {
            Metadata.CastTarget target = Metadata.CastTypeMap.ResolveTarget(metaArguments, DialectName);

            return "CAST(" + arguments[0] + " AS " + CastKeyword(target) + ")";
        }

        /// <summary>CAST 目标关键词（PostgreSQL）。</summary>
        private static string CastKeyword(Metadata.CastTarget target)
        {
            switch (target.Kind)
            {
                case Metadata.CastTargetKind.Boolean:
                    return "BOOLEAN";
                case Metadata.CastTargetKind.String:
                    // 无长度走 TEXT（PG 的惯用不限长字符串），不沿用 varchar(50) 那种假默认。
                    return target.LengthOrPrecision.HasValue
                        ? "VARCHAR(" + target.LengthOrPrecision.Value + ")"
                        : "TEXT";
                case Metadata.CastTargetKind.Decimal:
                    if (!target.LengthOrPrecision.HasValue)
                    {
                        return "NUMERIC";
                    }
                    return target.Scale.HasValue
                        ? "NUMERIC(" + target.LengthOrPrecision.Value + ", " + target.Scale.Value + ")"
                        : "NUMERIC(" + target.LengthOrPrecision.Value + ")";
                case Metadata.CastTargetKind.DateTime:
                    return "TIMESTAMP";
                case Metadata.CastTargetKind.Int16:
                    return "SMALLINT";
                case Metadata.CastTargetKind.Int32:
                    return "INTEGER";
                case Metadata.CastTargetKind.Int64:
                    return "BIGINT";
                case Metadata.CastTargetKind.Single:
                    return "REAL";
                case Metadata.CastTargetKind.Double:
                    return "DOUBLE PRECISION";
                default:
                    throw new NotSupportedException(
                        "PostgreSQL 方言不认识 CAST 目标种类 " + target.Kind + "。",
                        "CAST",
                        DialectName,
                        null);
            }
        }

        /// <summary>FormatDate：token → PG TO_CHAR。格式串按 plan §4.14.2 精确匹配。</summary>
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

            // ★ 通用路径（P37）：TO_CHAR 的格式串，token 译成 YYYY/MM/DD/HH24/MI/SS，
            //   字面量要用双引号包起来（否则里面的字母会被当成格式符）。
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
                case "HH": return "HH24";   // ★ 24 小时制：TO_CHAR 默认 HH 是 12 小时制
                case "mm": return "MI";     // ★ MI 才是分钟，MM 是月份
                case "ss": return "SS";
                case "fff": return "MS";   // PG 的 3 位毫秒是 MS
                default: throw new NotSupportedException("未知的日期 token：" + token, "FormatDate", null, null);
            }
        }

        /// <summary>DateAdd：PG 用 dt + (n * INTERVAL '1 unit')。</summary>
        private static string RenderDateAdd(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            return "(" + arguments[0] + " + (" + arguments[1] + " * INTERVAL '1 " + DateUnitKeyword(unit) + "'))";
        }

        /// <summary>
        /// DateDiff：完整间隔语义，<c>TRUNC(EXTRACT(EPOCH FROM b - a) / 单位秒数)</c>。
        /// <para>
        /// <b>★ 必须套 <c>TRUNC</c></b>（真库实测 2026-11-08）：PG 的 <c>/</c> 在 numeric 上是
        /// <b>精确十进制除法</b>，不做截断 —— <c>1.5 天</c> 会算成 <c>1.5</c>，物化成 <c>int</c> 时
        /// 由驱动<b>四舍五入</b>成 <b>2</b>；而另外四家（整数除法 / TIMESTAMPDIFF / CAST / TRUNC）
        /// 都给 <b>1</b>。差值 0.5 天以上就会跨一整天，是典型的「渲染对、真库错」。
        /// </para>
        /// <para>
        /// 取 <c>TRUNC</c>（朝零取整）而不是 <c>FLOOR</c>：负数时 <c>-1.5 天</c> 四家都给 <c>-1</c>
        /// （C# 的 <c>(int)TimeSpan.TotalDays</c> 也是朝零），FLOOR 会给 <c>-2</c>。
        /// </para>
        /// </summary>
        private static string RenderDateDiff(IList<string> arguments, IList<object> metaArguments)
        {
            ElapsedUnit unit = (ElapsedUnit)metaArguments[0];
            int seconds = SecondsPerUnit(unit);

            if (seconds == 1)
            {
                return "TRUNC(EXTRACT(EPOCH FROM (" + arguments[1] + " - " + arguments[0] + ")))";
            }

            return "TRUNC(EXTRACT(EPOCH FROM (" + arguments[1] + " - " + arguments[0] + ")) / " + seconds + ")";
        }

        /// <summary>
        /// DatePart：PG <c>EXTRACT(unit FROM dt)</c>。
        /// <para>
        /// <b>SECOND 要 <c>FLOOR</c></b>（真库实测 2026-11-06）：<c>EXTRACT(SECOND FROM …)</c> 返回
        /// <b>带小数</b>的 numeric（<c>…30.5s</c> → 30.5），而 C# <c>DateTime.Second</c> 是整数 30。
        /// 不 FLOOR 时物化成 <c>int</c> 会按四舍五入取（30.7 → 31），与 C# 侧静默差 1。
        /// 小时/分本来就是整数，不受影响。
        /// </para>
        /// </summary>
        private static string RenderDatePart(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];

            if (unit == DateUnit.Second)
            {
                return "FLOOR(EXTRACT(second FROM " + arguments[0] + "))";
            }

            return "EXTRACT(" + DateUnitKeyword(unit) + " FROM " + arguments[0] + ")";
        }

        /// <summary>DateTrunc：PG date_trunc('unit', dt)。</summary>
        private static string RenderDateTrunc(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            return "date_trunc('" + DateUnitKeyword(unit) + "', " + arguments[0] + ")";
        }

        private static string DateUnitKeyword(DateUnit unit)
        {
            switch (unit)
            {
                case DateUnit.Year: return "year";
                case DateUnit.Month: return "month";
                case DateUnit.Week: return "week";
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
        /// RETURNING 子句（PG 只有新行，无 deleted 伪表，故忽略伪表名）。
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
        /// 把本方言注册进 <see cref="DialectRegistry"/>。C# 6 无模块初始化器，必须显式调用。
        /// </summary>
        public static void Register()
        {
            DialectRegistry.Register(new PostgreSqlDialect());
        }

        /// <summary>表级锁提示：PG 的 ForUpdate 族走语句级；NoLock 不渲染（退化 MVCC 快照读，方向更紧）。</summary>
        public string RenderTableLockHint(LockType lockType)
        {
            return string.Empty;
        }

        /// <summary>
        /// 语句级 FOR UPDATE（主计划 §4.15 / V50B §4）：
        /// <c> FOR UPDATE [OF "a", "b"]</c>，NoWait 追加 <c> NOWAIT</c>、SkipLocked 追加 <c> SKIP LOCKED</c>。
        /// <para>
        /// ★ V52 A2：多目标**一次**拼成一条子句（此前逐别名各调一次 ⇒ <c>FOR UPDATE FOR UPDATE</c>）。
        /// ★ V52 A3：PG 的 <c>OF</c> 取<b>表别名</b>，不需要列名（与 Oracle 不同）。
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
        /// PostgreSQL 是<b>真 schema</b>（<c>db → schema → table</c>），无折叠开关。
        /// 自增重置<b>靠 <c>RESTART IDENTITY</c> 显式子句</b>：<paramref name="restartIdentity"/>
        /// 为 true（守卫裁决出「必须重置」）时追加；否则不追加（默认保留自增）。
        /// </para>
        /// </summary>
        public string RenderTruncate(string schema, string table, bool restartIdentity)
        {
            // ★ 收口到 QualifiedTableName（P49）。
            string target = QualifiedTableName.Render(this, schema, table);

            return "TRUNCATE TABLE " + target + (restartIdentity ? " RESTART IDENTITY" : string.Empty);
        }

        // ─────────────────────── 批量 INSERT 驱动通道（V71，IBulkInsertDialect） ───────────────────────

        /// <summary>
        /// Npgsql 的 COPY（二进制导入器）把实体集合灌进目标表。
        /// <para>
        /// <c>COPY table (col1, col2) FROM STDIN (FORMAT BINARY)</c>：按列序逐行写原始 CLR 值，
        /// 由 NpgsqlBinaryImporter 负责类型转换与二进制编码。复用 Context 的已打开连接，不另开、不关闭。
        /// </para>
        /// <para>
        /// <b>事务（V73）</b>：Npgsql 的 COPY 天然运行在连接当前事务内（<c>BeginBinaryImport</c>
        /// 复用连接上的环境事务）。Context 已 <c>BeginTransaction</c> 时，本方法在<b>同一连接</b>上
        /// 发起 COPY，故 bulk 写入自动参与外层事务，无需额外挂接。这里仅校验事务归属一致性
        /// （传入的 <paramref name="transaction"/> 与连接当前事务相同即可）。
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
            NpgsqlConnection pgConnection = connection as NpgsqlConnection;
            if (pgConnection == null)
            {
                throw new NotSupportedException(
                    "PostgreSql 方言的批量插入通道要求底层连接是 Npgsql.NpgsqlConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 NpgsqlConnection 作为连接工厂。",
                    "批量插入",
                    DialectName,
                    null);
            }

            // ★ V73 修正（缺口1）：COPY 的原子性完全依赖 Npgsql「并入连接当前活动事务」的隐式行为。
            //   若传入事务与连接当前事务不一致（例如传入了已提交 / 嵌套保存点子事务 / 不同连接的事务），
            //   不会报错、却会静默跑在错误事务或自动提交下，外层 Rollback 撤销不掉。
            //   此处显式断言事务归属：不一致即握手期抛错（零数据写入前），交由核心层降级或报错，
            //   既消除「transaction 参数死代码」的隐性耦合，也把注释里承诺的校验真正落地。
            //   （Npgsql 8 无公开的「连接当前事务」属性，用事务归属连接的引用比较等价判断。）
            if (transaction != null && !ReferenceEquals(transaction.Connection, pgConnection))
            {
                throw new BulkHandshakeException(
                    "PostgreSQL 批量通道（COPY / NpgsqlBinaryImporter）要求传入事务与连接当前活动事务一致，"
                    + "但实际不一致（可能传入了嵌套保存点子事务或已提交 / 无效的事务）。"
                    + "请直接在已 BeginTransaction 的同一连接上调用批量插入。",
                    null);
            }

            // ★ 收口到 QualifiedTableName（P49）。
            string target = QualifiedTableName.Render(this, schema, tableName);

            // 列清单（COPY 需要显式列名，避免自增列/缺省列被硬灌）。
            var columnNames = new List<string>(columns.Count);
            for (int i = 0; i < columns.Count; i++)
            {
                columnNames.Add(QuoteIdentifier(columns[i].ColumnName));
            }

            using (NpgsqlBinaryImporter importer = pgConnection.BeginBinaryImport(
                "COPY " + target + " (" + string.Join(", ", columnNames) + ") FROM STDIN (FORMAT BINARY)"))
            {
                for (int e = 0; e < entities.Count; e++)
                {
                    importer.StartRow();
                    for (int c = 0; c < columns.Count; c++)
                    {
object value = BulkValueNormalizer.Normalize(
                    columns[c], columns[c].Property.GetValue(entities[e], null));

                        // ★ D187：timestamptz 的 COPY 编码只接受 UTC 瞬时（D180 同口径：
                        //   PG 的参数也必须 ToUniversalTime，否则 Npgsql 抛「只支持偏移 0」）。
                        if (value is DateTimeOffset)
                        {
                            value = ((DateTimeOffset)value).ToUniversalTime();
                        }

                        // null 值写 NULL；否则按列 CLR 类型显式映射 NpgsqlDbType（避免 object 推断失败）。
                        if (value == null || value == DBNull.Value)
                        {
                            importer.WriteNull();
                        }
                        else
                        {
                            importer.Write(value, ResolveNpgsqlDbType(columns[c].ProviderType));
                        }
                    }
                }

                importer.Complete();
            }

            return entities.Count;
        }

        // ─────────────────────── 批量 UPDATE/DELETE 临时表通道（V75，IUpdateDeleteBulkDialect） ───────────────────────

        /// <summary>PG 的 CREATE TEMP TABLE 是事务安全 DDL，不隐式提交。</summary>
        bool IUpdateDeleteBulkDialect.StagingDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>临时表名：<c>upd_staging_xxx</c>（TEMP 表，会话级，事务结束自动清）。</summary>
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
        /// 建 staging 是否隐式提交：PG 的 <c>CREATE TEMP TABLE</c> 在事务内可回滚，不隐式提交。
        /// </summary>
        bool IUpsertBulkDialect.StagingDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>
        /// 建窄临时表：显式列定义（不含 NOT NULL 约束），规避 <c>LIKE target</c> 复制 NOT NULL
        /// 约束导致「窄灌数让未灌列变 NULL → 违反约束、事务中止」的问题。
        /// </summary>
        string IUpdateDeleteBulkDialect.RenderCreateStagingTable(string tempTableName, IList<ColumnInfo> columns)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("CREATE TEMP TABLE ").Append(QuoteIdentifier(tempTableName)).Append(" (");
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(columns[i].ColumnName))
                  .Append(' ').Append(RenderColumnType(columns[i]));
            }

            sb.Append(") ON COMMIT DROP");
            return sb.ToString();
        }

        /// <summary>删临时表（TEMP 表事务末自动删，这里显式 DROP 兜底幂等）。</summary>
        string IUpdateDeleteBulkDialect.RenderDropStagingTable(string tempTableName)
        {
            return "DROP TABLE IF EXISTS " + QuoteIdentifier(tempTableName);
        }

        /// <summary>灌数：COPY（二进制导入器，复用 <see cref="BulkInsert"/> 的列类型映射与事务归属）。</summary>
        void IUpdateDeleteBulkDialect.BulkLoad(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities)
        {
            NpgsqlConnection pgConnection = connection as NpgsqlConnection;
            if (pgConnection == null)
            {
                throw new NotSupportedException(
                    "PostgreSql 方言的临时表批量路径要求底层连接是 Npgsql.NpgsqlConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 NpgsqlConnection 作为连接工厂。",
                    "UPDATE/DELETE 批量",
                    DialectName,
                    null);
            }

            var columnNames = new List<string>(columns.Count);
            for (int i = 0; i < columns.Count; i++)
            {
                columnNames.Add(QuoteIdentifier(columns[i].ColumnName));
            }

            using (NpgsqlBinaryImporter importer = pgConnection.BeginBinaryImport(
                "COPY " + QuoteIdentifier(tempTableName) + " (" + string.Join(", ", columnNames) + ") FROM STDIN (FORMAT BINARY)"))
            {
                for (int e = 0; e < entities.Count; e++)
                {
                    importer.StartRow();
                    for (int c = 0; c < columns.Count; c++)
                    {
object value = BulkValueNormalizer.Normalize(
                    columns[c], columns[c].Property.GetValue(entities[e], null));

                        // ★ D187：timestamptz 的 COPY 编码只接受 UTC 瞬时（D180 同口径：
                        //   PG 的参数也必须 ToUniversalTime，否则 Npgsql 抛「只支持偏移 0」）。
                        if (value is DateTimeOffset)
                        {
                            value = ((DateTimeOffset)value).ToUniversalTime();
                        }

                        if (value == null || value == DBNull.Value)
                        {
                            importer.WriteNull();
                        }
                        else
                        {
                            importer.Write(value, ResolveNpgsqlDbType(columns[c].ProviderType));
                        }
                    }
                }

                importer.Complete();
            }
        }

        /// <summary>
        /// 用临时表批量更新目标表：<c>UPDATE t SET c = s.c, … FROM tmp s WHERE t.pk = s.pk</c>。
        /// <para>
        /// PG 的多表 UPDATE：目标表在 UPDATE 后裸写（可带别名 <c>t</c>），关联表进 FROM 逗号列表，
        /// 键匹配条件平移到 WHERE。SET 目标列不带表限定（PG 要求裸列名）。
        /// </para>
        /// </summary>
        RenderedSql IUpdateDeleteBulkDialect.RenderUpdateFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> setColumns)
        {
            // ★ 收口到 QualifiedTableName（P49）。
            string target = QualifiedTableName.Render(this, targetSchema, targetTable);
            string targetAlias = "t";
            string sourceAlias = "s";

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("UPDATE ").Append(target).Append(" AS ").Append(QuoteIdentifier(targetAlias))
              .Append(" SET ");

            for (int i = 0; i < setColumns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                string col = setColumns[i].ColumnName;
                // PG SET 目标列须裸列名（不表限定）。
                sb.Append(QuoteIdentifier(col)).Append(" = ")
                  .Append(QuoteIdentifier(sourceAlias)).Append('.').Append(QuoteIdentifier(col));
            }

            sb.Append(" FROM ").Append(QuoteIdentifier(tempTableName))
              .Append(" AS ").Append(QuoteIdentifier(sourceAlias))
              .Append(" WHERE ");

            AppendKeyJoin(sb, targetAlias, sourceAlias, keys);

            return new RenderedSql(sb.ToString(), new List<ParameterSpec>());
        }

        /// <summary>
        /// 用临时表批量删除目标表：<c>DELETE FROM t USING tmp s WHERE t.pk = s.pk</c>。
        /// </summary>
        /// <inheritdoc />
        RenderedSql IUpdateDeleteBulkDialect.RenderSelectFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> columns)
        {
            string target = QualifiedTableName.Render(this, targetSchema, targetTable);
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
              .Append(" INNER JOIN ").Append(QuoteIdentifier(tempTableName))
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
            // ★ 收口到 QualifiedTableName（P49）。
            string target = QualifiedTableName.Render(this, targetSchema, targetTable);
            string targetAlias = "t";
            string sourceAlias = "s";

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("DELETE FROM ").Append(target).Append(" AS ").Append(QuoteIdentifier(targetAlias))
              .Append(" USING ").Append(QuoteIdentifier(tempTableName))
              .Append(" AS ").Append(QuoteIdentifier(sourceAlias))
              .Append(" WHERE ");

            AppendKeyJoin(sb, targetAlias, sourceAlias, keys);

            return new RenderedSql(sb.ToString(), new List<ParameterSpec>());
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

        /// <summary>CLR 类型 → PostgreSQL 窄临时表列类型（V75，只覆盖批量 Update/Delete 常用类型）。</summary>
        private static string RenderColumnType(ColumnInfo column)
        {
            if (!string.IsNullOrEmpty(column.ExplicitDbType))
            {
                return column.ExplicitDbType;
            }

            Type t = Nullable.GetUnderlyingType(column.ProviderType) ?? column.ProviderType;

            if (t == typeof(bool)) return "boolean";
            if (t == typeof(byte) || t == typeof(short)) return "smallint";
            if (t == typeof(int)) return "integer";
            if (t == typeof(long)) return "bigint";
            if (t == typeof(float)) return "real";
            if (t == typeof(double)) return "double precision";
            if (t == typeof(decimal)) return "numeric(" + (column.Precision > 0 ? column.Precision : 18) + "," + (column.Scale > 0 ? column.Scale : 6) + ")";
            if (t == typeof(DateTime)) return "timestamp";
            if (t == typeof(Guid)) return "uuid";
            if (t == typeof(byte[])) return "bytea";
            if (t == typeof(string)) return column.Length > 0 ? "varchar(" + column.Length + ")" : "text";

            return "text";
        }

        /// <summary>CLR 类型 → NpgsqlDbType（COPY 二进制编码需显式类型）。</summary>
        private static NpgsqlTypes.NpgsqlDbType ResolveNpgsqlDbType(Type clrType)
        {
            Type underlying = Nullable.GetUnderlyingType(clrType) ?? clrType;

            if (underlying == typeof(bool)) return NpgsqlTypes.NpgsqlDbType.Boolean;
            if (underlying == typeof(byte[])) return NpgsqlTypes.NpgsqlDbType.Bytea;
            if (underlying == typeof(DateTime)) return NpgsqlTypes.NpgsqlDbType.Timestamp;
            // D182：日期 / 时刻（COPY 二进制编码必须给显式类型，否则 Npgsql 不知道该编成 date 还是 timestamp）。
            if (underlying == typeof(DateOnly)) return NpgsqlTypes.NpgsqlDbType.Date;
            if (underlying == typeof(TimeOnly)) return NpgsqlTypes.NpgsqlDbType.Time;
            // D184：uint 按 bigint 载体写（Npgsql 的 COPY 不认 uint —— 真库实测会抛）。
            if (underlying == typeof(uint)) return NpgsqlTypes.NpgsqlDbType.Bigint;
            if (underlying == typeof(TimeSpan)) return NpgsqlTypes.NpgsqlDbType.Interval;
            if (underlying == typeof(DateTimeOffset)) return NpgsqlTypes.NpgsqlDbType.TimestampTz;
            // D187：时长与带偏移时间（D180 的载体：interval / timestamptz）。
            //   COPY 二进制必须显式给类型，否则 Npgsql 直接抛「不支持的列类型 System.TimeSpan」。

            if (underlying == typeof(decimal)) return NpgsqlTypes.NpgsqlDbType.Numeric;
            if (underlying == typeof(double)) return NpgsqlTypes.NpgsqlDbType.Double;
            if (underlying == typeof(float)) return NpgsqlTypes.NpgsqlDbType.Real;
            if (underlying == typeof(Guid)) return NpgsqlTypes.NpgsqlDbType.Uuid;
            if (underlying == typeof(int)) return NpgsqlTypes.NpgsqlDbType.Integer;
            if (underlying == typeof(long)) return NpgsqlTypes.NpgsqlDbType.Bigint;
            if (underlying == typeof(short)) return NpgsqlTypes.NpgsqlDbType.Smallint;
            if (underlying == typeof(string)) return NpgsqlTypes.NpgsqlDbType.Text;

            // 枚举：以底层整型写入。
            if (underlying.IsEnum)
            {
                return NpgsqlTypes.NpgsqlDbType.Integer;
            }

            throw new NotSupportedException(
                "PostgreSql 批量插入通道不支持的列类型 " + underlying.FullName + "。",
                "批量插入",
                DialectName,
                null);
        }
    }
}
