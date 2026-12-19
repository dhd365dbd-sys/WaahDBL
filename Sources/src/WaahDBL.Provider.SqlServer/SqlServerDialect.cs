using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 方言实现。版本基线 2012+。
    /// <para>
    /// 数据驱动（D38）：本类只有标志表 + 标识符引用 + 分页模板，无 visitor、无节点判断。
    /// </para>
    /// <para>
    /// ★ 实现 <see cref="IPaginationOrderByDialect"/>（V38）：本库的 <c>OFFSET … FETCH</c>
    /// 语法上要求 <c>ORDER BY</c>，故分页缺排序时由 <c>PaginationOrderByGuard</c> 在构建期拦下。
    /// </para>
    /// <para>
    /// ★ 实现 <see cref="IPaginationTopDialect"/>（V85）：<b>只取 N 行</b>时改用前缀式
    /// <c>SELECT TOP (n)</c>，它不依附 <c>ORDER BY</c> —— 于是 <c>.Take(n)</c> 不再被构建期否决，
    /// 与其余四家的 <c>LIMIT n</c> / <c>FETCH FIRST n ROWS ONLY</c> 接受面一致。
    /// 带 <c>Skip</c> 时仍走 <c>OFFSET … FETCH</c>（那里 <c>ORDER BY</c> 是硬性语法要求）。
    /// </para>
    /// </summary>
    public sealed partial class SqlServerDialect
        : IDialect, IIdentifierDialect, IFunctionDialect, IOutputDialect, ILockDialect,
          ISavepointDialect, IPaginationOrderByDialect, IPaginationTopDialect,
          ISetOperationGroupingDialect, IMinimumServerVersionDialect,
          IMultiTableDmlJoinTreeDialect, IQueryRendererProvider, ITruncateDialect,
          IUpsertBulkDialect, IBulkInsertDialect, IUpdateDeleteBulkDialect,
          IStatementParameterLimitDialect, IBulkInsertAsyncDialect
    {
        /// <summary>方言名（注册表键）。</summary>
        public const string DialectName = "SqlServer";

        /// <summary>
        /// 最低服务端版本：<b>11.0 = SQL Server 2012</b>（D164）。
        /// <para>
        /// 判据是 <c>OFFSET … FETCH</c> 的引入版本 —— 分页统一渲染成那个形态，
        /// 而本库不生成 <c>ROW_NUMBER()</c> 回退（见 <see cref="IMinimumServerVersionDialect"/> 的说明）。
        /// 连接打开时由 <c>ServerVersionGuard</c> 校验一次；低于此版本立刻抛，
        /// 而不是让用户拿到一条 2012 之前跑不通的 SQL。
        /// </para>
        /// </summary>
        public Version MinimumServerVersion
        {
            get { return new Version(11, 0); }
        }

        /// <summary>版本要求的理由（拼进报错文案）。</summary>
        public string ServerVersionRequirement
        {
            get { return "分页统一渲染成 OFFSET … FETCH，那是 SQL Server 2012 起才有的语法"; }
        }

        /// <summary>
        /// 建一个本方言自己的语句渲染器。
        /// <para>
        /// SQL Server 的 SQL 怎么拼、词序怎么排，由 <see cref="SqlServerRenderer"/> 决定；
        /// Core 只在需要时经 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
        /// </para>
        /// <para>
        /// 每次调用返回<b>新实例</b>：渲染器持有输出缓冲与参数表，是可变对象；
        /// 而方言实例是无状态可共享的（见 <see cref="IQueryRendererProvider"/> 的说明）。
        /// </para>
        /// </summary>
        /// <returns>新的渲染器实例。</returns>
        public IQueryRenderer CreateRenderer()
        {
            return new SqlServerRenderer(this);
        }

        /// <summary>方言名。</summary>
        public string Name
        {
            get { return DialectName; }
        }

        /// <summary>能力标志集。</summary>
        public DialectCapabilities Capabilities
        {
            get { return SqlServerCapabilities.Instance; }
        }

        /// <summary>
        /// 集合运算操作数的分组模型（V44）：<b>INTERSECT 绑得更紧</b>。
        /// <para>
        /// 原文：SQL Server 的集合运算求值顺序是「1. 括号　2. INTERSECT 运算符
        /// 　3. EXCEPT 与 UNION 按其在表达式中的位置从左到右」。
        /// </para>
        /// </summary>
        public SetOperationGroupingModel SetOperationGrouping
        {
            get { return SetOperationGroupingModel.IntersectTighter; }
        }

        /// <summary>
        /// 标识符长度上限：<b>128</b>（超长报错）。
        /// <para>P29 消费点见 <see cref="IIdentifierDialect"/>；实际几乎不会触发。</para>
        /// </summary>
        public int MaxIdentifierLength
        {
            get { return 128; }
        }

        /// <summary>参数前缀。</summary>
        public string ParameterPrefix
        {
            get { return "@"; }
        }

        /// <summary>
        /// <c>IN</c> 列表的元素上限 <b>2100</b>（名义值；真实可用数是 <b>2098</b>，见
        /// <see cref="IStatementParameterLimitDialect.MaxStatementParameterCount"/>）。
        /// <para>
        /// 这里保留 2100 是因为两者「恰好同源」：IN 的每个元素都是一个绑定参数，受同一条
        /// <c>sp_executesql</c> 限制管辖。有效值由 <c>ParameterCountBudget.InListLimit</c> 取
        /// <c>min(本值, 语句上限)</c> 得出，所以真正用的是 2098 —— 不需要在这两处各写一遍减法。
        /// </para>
        /// </summary>
        public int MaxInParameterCount
        {
            get { return 2100; }
        }

        /// <summary>
        /// SQL Server 单条语句的<b>可用</b>参数上限 <b>2098</b>。
        /// <para>
        /// <b>不是 2100</b>：真库实测（V81b / D191，2026-11-09）——
        /// <c>2098</c> 个参数通过，<c>2099</c> 与 <c>2100</c> 都直接抛
        /// <c>The incoming request has too many parameters. The server supports a maximum of 2100</c>。
        /// 原因是驱动走 <c>sp_executesql</c>，而它<b>自己占掉 2 个参数</b>（语句文本 + 参数声明），
        /// 2100 − 2 = 2098。报错里写的是 2100，照着它填就会得到一个「构建期放行、执行时必炸」的边界。
        /// </para>
        /// <para>
        /// 这个值同时被两处使用：多行 INSERT 的按参数分块、以及执行前的整语句参数总数守卫。
        /// 写大了 ⇒ 后者形同虚设；写小了 ⇒ 无谓多跑几轮往返。
        /// </para>
        /// </summary>
        int IStatementParameterLimitDialect.MaxStatementParameterCount
        {
            get { return 2098; }
        }

        /// <summary>
        /// 引用标识符：方括号包裹，内部 <c>]</c> 翻倍。
        /// </summary>
        /// <param name="name">原始标识符。</param>
        /// <returns>已引用形态。</returns>
        public string QuoteIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("标识符不能为空。", "name");
            }

            return "[" + name.Replace("]", "]]") + "]";
        }

        /// <summary>
        /// 前缀式 <c>TOP (n)</c>：用于<b>只取前 N 行且不带 Skip</b> 的单条 <c>SELECT</c>（V85）。
        /// <para>
        /// 相比原来的 <c>OFFSET 0 ROWS FETCH NEXT n ROWS ONLY</c>，它<b>不要求</b> <c>ORDER BY</c>：
        /// 实测 <c>SELECT TOP (2) …</c> 无排序直接合法（返回 2 行），而 <c>OFFSET … FETCH</c>
        /// 在没有 <c>ORDER BY</c> 时是语法错误。所以 <c>.Take(10)</c> 在 SQL Server 上
        /// 终于和 <c>LIMIT 10</c> 的另四家一样可用，不再被构建期否决。
        /// </para>
        /// <para>
        /// ★ 用值括起来的 <c>TOP (n)</c> 形式（而不是 <c>TOP n</c>）：前者是 T-SQL 官方
        /// 推荐的括号表达式形态（2005+），与将来若改参数化也能直接兼容。
        /// </para>
        /// </summary>
        /// <param name="take">行数。</param>
        /// <returns>SQL 片段，含尾部空格。</returns>
        public string SelectTopPrefix(int take)
        {
            return "TOP (" + take.ToString(CultureInfo.InvariantCulture) + ") ";
        }

        /// <summary>
        /// 只取前 N 行（后缀式 <c>OFFSET 0 ROWS FETCH NEXT n ROWS ONLY</c>）。
        /// <para>
        /// ⚠️ V85 之后<b>单条 SELECT 不再走这里</b>（改走 <see cref="SelectTopPrefix"/>），
        /// 本方法只剩<b>集合运算 compound 结尾</b>一个消费者 —— compound 层写不了 <c>TOP</c>
        /// （<c>TOP</c> 只能跟单条 <c>SELECT</c>），只能继续用 <c>OFFSET … FETCH</c>。
        /// </para>
        /// <para>
        /// SQL Server 没有后缀式的 TOP，只能借用 <c>OFFSET 0 ROWS FETCH NEXT n ROWS ONLY</c>，
        /// <b>而该语法强制要求查询中存在 ORDER BY</b>——无 ORDER BY 时会报
        /// "The OFFSET clause is invalid…"。这条约束必须由渲染器/防线层保证，方言无法补救。
        /// </para>
        /// </summary>
        /// <param name="take">行数。</param>
        /// <returns>SQL 片段。</returns>
        public string SelectPagination(int take)
        {
            return " OFFSET 0 ROWS FETCH NEXT " + take.ToString(CultureInfo.InvariantCulture) + " ROWS ONLY";
        }

        /// <summary>
        /// 跳过 N 行取 M 行。同样强制要求 ORDER BY。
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
        /// LIKE 的 ESCAPE 子句。SQL Server 标准形态 <c>ESCAPE '\'</c>。
        /// </summary>
        /// <param name="escapeChar">转义字符。</param>
        /// <returns>SQL 片段。</returns>
        public string LikeEscapeClause(char escapeChar)
        {
            return " ESCAPE '" + escapeChar + "'";
        }

        /// <summary>
        /// 标量函数名翻译（SQL Server 方言）。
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
                // D214：SQL Server 的 GREATEST/LEAST 要 **2022(16.x) + 兼容级别 160**，
                // 而本方言的服务端基线是 **2012**（D164，分页统一 OFFSET…FETCH）——
                // 所以这里不能调用原生函数。改用「全对比较链」的纯 CASE：
                //   CASE WHEN a IS NULL OR b IS NULL THEN NULL
                //        WHEN a >= b AND a >= c THEN a
                //        WHEN b >= c THEN b
                //        ELSE c END
                // 不依赖任何函数、不依赖版本、也不引入相关子查询（子查询在 GROUP BY 里是非法的，
                // 会让 GREATEST 出现在不该出现的位置才报错）。
                case SqlFunction.Greatest: return RenderExtremumByComparisons(arguments, ">=");
                case SqlFunction.Least: return RenderExtremumByComparisons(arguments, "<=");
                case SqlFunction.NullIf: return "NULLIF(" + Join(arguments) + ")";
                // D222：GROUPING(col) —— 只有部分方言有（SQLite 没有，构建期已否决）。
                case SqlFunction.Grouping: return "GROUPING(" + Join(arguments) + ")";
                // ★ D208：SQL Server 的 LEN 不数尾随空格（LEN('abc  ') = 3），而其余四家数（= 5）。
                //   CHAR(n) 列会被数据库补齐，于是「字段宽度」这类校验会系统性少算 —— 且金样看不出
                //   任何异常（文本永远是对的）。
                //   修法：在实参后接一个哨兵字符，让尾随空格不再是「尾部」，再减掉哨兵本身。
                //   保留 NULL：NULL + '|' 仍是 NULL，LEN(NULL) 仍是 NULL。
                //   整体加括号：本函数可能出现在 `2 * Length(x)` 这类更高优先级的上下文里，
                //   不能让调用方替我们记住优先级。
                case SqlFunction.Length: return "(LEN(" + Join(arguments) + " + '|') - 1)";
                case SqlFunction.Lower: return "LOWER(" + Join(arguments) + ")";
                case SqlFunction.Upper: return "UPPER(" + Join(arguments) + ")";
                case SqlFunction.TrimEnd: return "RTRIM(" + Join(arguments) + ")";
                case SqlFunction.TrimStart: return "LTRIM(" + Join(arguments) + ")";
                case SqlFunction.Trim: return "TRIM(" + Join(arguments) + ")";
                case SqlFunction.Left: return "LEFT(" + Join(arguments) + ")";
                case SqlFunction.Right: return "RIGHT(" + Join(arguments) + ")";
                case SqlFunction.CharIndex: return "CHARINDEX(" + arguments[0] + ", " + arguments[1] + ")";
                case SqlFunction.Replace: return "REPLACE(" + Join(arguments) + ")";
                // D362：REVERSE 按 **UTF-16 码元**倒排 —— 中文（BMP）不拆，
                //   但 emoji 这类非 BMP 字符会被拆成两个孤立代理（真库实测：'a😀b' → 'b\ufffd\ufffda'）。
                //   这是 SQL Server 的固有限制，修不了；XML 文档里已写明，那类数据请回 C# 反转。
                //   尾随空格照原样保留（不当成可裁剪的填充）。
                case SqlFunction.Reverse: return "REVERSE(" + Join(arguments) + ")";
            // ★ D360：SQL Server <b>没有</b> LPAD/RPAD ⇒ 展开。
            //   补的是「填充块的<b>前缀</b>」：LEFT(REPLICATE(pad, n), n - len(s)) + s。
            //   ★ 不能用 RIGHT(REPLICATE(pad, n) + s, n)：填充串长度 > 1 时，取到的是填充块的
            //     <b>后缀</b>而不是前缀 —— Lpad("ab", 5, "xy") 会给出 "yxyab"（正确是 "xyxab"）。
            //     这个错只在「填充串多字符 且 len(s) 不是 len(pad) 的整数倍」时暴露，真库用例钉住它。
            //   ★ 长度必须用 LEN(s + '|') - 1：LEN 不计尾随空格，"ab  " 会被当成 2（D208 同手法）。
            case SqlFunction.Lpad:
                return "CASE WHEN LEN(" + arguments[0] + " + '|') - 1 >= " + arguments[1]
                    + " THEN LEFT(" + arguments[0] + ", " + arguments[1] + ")"
                    + " ELSE LEFT(REPLICATE(" + arguments[2] + ", " + arguments[1] + "), "
                    + arguments[1] + " - (LEN(" + arguments[0] + " + '|') - 1)) + " + arguments[0] + " END";
            case SqlFunction.Rpad:
                return "CASE WHEN LEN(" + arguments[0] + " + '|') - 1 >= " + arguments[1]
                    + " THEN LEFT(" + arguments[0] + ", " + arguments[1] + ")"
                    + " ELSE " + arguments[0] + " + LEFT(REPLICATE(" + arguments[2] + ", " + arguments[1]
                    + "), " + arguments[1] + " - (LEN(" + arguments[0] + " + '|') - 1)) END";
                case SqlFunction.Substring: return "SUBSTRING(" + Join(arguments) + ")";
                case SqlFunction.Round: return "ROUND(" + Join(arguments) + ")";
                case SqlFunction.Abs: return "ABS(" + Join(arguments) + ")";
                case SqlFunction.Sqrt: return "SQRT(" + Join(arguments) + ")";
                case SqlFunction.Exp: return "EXP(" + Join(arguments) + ")";
                case SqlFunction.Log: return "LOG(" + Join(arguments) + ")";
                case SqlFunction.Sign: return "SIGN(" + Join(arguments) + ")";
                // ★ 截断 = ROUND 的第三参非零（D339）。直接用 ROUND(x,n) 是四舍五入，差在负数上。
                case SqlFunction.Trunc:
                    return arguments.Count == 1
                        ? "ROUND(" + arguments[0] + ", 0, 1)"
                        : "ROUND(" + arguments[0] + ", " + arguments[1] + ", 1)";
                case SqlFunction.Ceiling: return "CEILING(" + Join(arguments) + ")";
                case SqlFunction.Floor: return "FLOOR(" + Join(arguments) + ")";
                case SqlFunction.Power: return "POWER(" + Join(arguments) + ")";
                case SqlFunction.Mod: return "(" + arguments[0] + " % " + arguments[1] + ")";
                case SqlFunction.Concat: return "CONCAT(" + Join(arguments) + ")";
                case SqlFunction.Cast: return RenderCast(arguments, metaArguments);
                case SqlFunction.FormatDate: return RenderFormatDate(arguments, metaArguments);
                case SqlFunction.Now: return "SYSDATETIME()";
                case SqlFunction.UtcNow: return "SYSUTCDATETIME()";
                case SqlFunction.DateAdd: return RenderDateAdd(arguments, metaArguments);
                case SqlFunction.DateDiff: return RenderDateDiff(arguments, metaArguments);
                case SqlFunction.DatePart: return RenderDatePart(arguments, metaArguments);
                case SqlFunction.DateTrunc: return RenderDateTrunc(arguments, metaArguments);
                case SqlFunction.EoMonth: return "EOMONTH(" + Join(arguments) + ")";
                default:
                    throw new NotSupportedException(
                        "SQL Server 方言不支持函数族 " + function + "。",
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
        /// 行内极值（D214）：纯 CASE 的「全对比较链」，不调用任何函数。
        /// <para>
        /// 两条约束逼出这个形态：① 原生 <c>GREATEST</c> 要 2022+，本方言基线是 2012；
        /// ② <c>(SELECT MAX(v) FROM (VALUES …))</c> 那种改写是相关子查询，在 <c>GROUP BY</c>
        /// 里非法 —— 同一个 API 不该因为出现在哪个子句就成败不同。
        /// </para>
        /// <para>
        /// 形态（以三个实参、GREATEST 为例）：
        /// <code>
        /// CASE WHEN a IS NULL OR b IS NULL OR c IS NULL THEN NULL
        ///      WHEN a &gt;= b AND a &gt;= c THEN a
        ///      WHEN b &gt;= c THEN b
        ///      ELSE c END
        /// </code>
        /// 正确性：逐个候选取「不小于其余全部」的那个；若某个实参与其后的元素相等，
        /// 由后面的分支给出同值结果，值不变。
        /// </para>
        /// </summary>
        /// <param name="arguments">已渲染的实参（至少两个）。</param>
        /// <param name="comparison">比较符：GREATEST 用 <c>&gt;=</c>，LEAST 用 <c>&lt;=</c>。</param>
        /// <returns>SQL 片段。</returns>
        private static string RenderExtremumByComparisons(IList<string> arguments, string comparison)
        {
            StringBuilder sql = new StringBuilder("(CASE WHEN ");

            for (int i = 0; i < arguments.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(" OR ");
                }

                sql.Append(arguments[i]).Append(" IS NULL");
            }

            sql.Append(" THEN NULL");

            for (int i = 0; i < arguments.Count - 1; i++)
            {
                sql.Append(" WHEN ");

                for (int j = i + 1; j < arguments.Count; j++)
                {
                    if (j > i + 1)
                    {
                        sql.Append(" AND ");
                    }

                    sql.Append(arguments[i]).Append(' ').Append(comparison).Append(' ').Append(arguments[j]);
                }

                sql.Append(" THEN ").Append(arguments[i]);
            }

            sql.Append(" ELSE ").Append(arguments[arguments.Count - 1]).Append(" END)");
            return sql.ToString();
        }

        // ───────── 日期时间 / CAST / 格式化 helper（主计划 §4.14.2 / §4.14.6）─────────

        /// <summary>
        /// CAST：目标种类由 CastTypeMap 裁决，<b>关键词在本方持有</b>。
        /// <para>
        /// SQL Server 是原型方言，也是五家里唯一「ANSI 关键词照抄就对」的一家——
        /// 另外四家的 CAST 可接受类型与 ANSI 有实质差异（见 V34 矩阵文档）。
        /// </para>
        /// </summary>
        private static string RenderCast(IList<string> arguments, IList<object> metaArguments)
        {
            Metadata.CastTarget target = Metadata.CastTypeMap.ResolveTarget(metaArguments, DialectName);

            return "CAST(" + arguments[0] + " AS " + CastKeyword(target) + ")";
        }

        /// <summary>CAST 目标关键词（SQL Server）。</summary>
        private static string CastKeyword(Metadata.CastTarget target)
        {
            switch (target.Kind)
            {
                case Metadata.CastTargetKind.Boolean:
                    return "BIT";
                case Metadata.CastTargetKind.String:
                    // 无长度不给「假默认」：varchar(50) 遇到更长的值会**静默截断**，
                    // varchar(max) 不会（项目铁律：不静默降级）。
                    return target.LengthOrPrecision.HasValue
                        ? "VARCHAR(" + target.LengthOrPrecision.Value + ")"
                        : "VARCHAR(MAX)";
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
                    return "SMALLINT";
                case Metadata.CastTargetKind.Int32:
                    return "INT";
                case Metadata.CastTargetKind.Int64:
                    return "BIGINT";
                case Metadata.CastTargetKind.Single:
                    return "REAL";
                case Metadata.CastTargetKind.Double:
                    return "FLOAT";
                default:
                    throw new NotSupportedException(
                        "SQL Server 方言不认识 CAST 目标种类 " + target.Kind + "。",
                        "CAST",
                        DialectName,
                        null);
            }
        }

        /// <summary>FormatDate：token 白名单 → SQL Server CONVERT(style) 或 FORMAT。这里用 CONVERT style 120。</summary>
        private static string RenderFormatDate(IList<string> arguments, IList<object> metaArguments)
        {
            string format = metaArguments != null && metaArguments.Count > 0 ? (metaArguments[0] as string) : null;

            // SQL Server 用 CONVERT(varchar, x, style)，style 按格式串精确匹配（plan §4.14.2 只定义两种）。
            if (format == "yyyy-MM-dd HH:mm:ss")
            {
                return "CONVERT(varchar(19), " + arguments[0] + ", 120)";
            }

            if (format == "yyyy-MM-dd")
            {
                return "CONVERT(varchar(10), " + arguments[0] + ", 120)";
            }

            // ★ 通用路径（P37）：FORMAT() 直接吃 .NET 格式串 ⇒ token 原样透传；
            //   字面量里的花括号要双写（FORMAT 的第二参是 .NET 复合格式串）。
            //   上面两个精确格式串保留 CONVERT(style 120) 快路径：产物逐字不变、也更快。
            string pattern = CSharpDateFormat.Render(
                format,
                delegate(string token) { return token; },
                delegate(string literal) { return literal.Replace("{", "{{").Replace("}", "}}"); });

            return "FORMAT(" + arguments[0] + ", " + CSharpDateFormat.ToSqlLiteral(pattern, false) + ")";
        }

        /// <summary>DateAdd：SQL Server DATEADD(unit, n, dt)。</summary>
        private static string RenderDateAdd(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            return "DATEADD(" + DateUnitKeyword(unit) + ", " + arguments[1] + ", " + arguments[0] + ")";
        }

        /// <summary>
        /// DateDiff：统一「完整间隔」语义（plan §4.14.6 关键决策）。
        /// SQL Server 原生 DATEDIFF 是边界计数，故先折成<b>秒数</b>再除以单位秒数。
        /// <para>
        /// <b>★ 不能直接写 <c>DATEDIFF(second, a, b)</c></b>（真库实测 2026-11-08）：
        /// 它返回 <c>int</c>，上限 2,147,483,647 秒 ≈ <b>68 年</b>。超过就抛
        /// <c>「The datediff function resulted in an overflow」</c> ——
        /// <c>DateDiff(Day, 生日, 今天)</c>、任何跨 68 年的区间都会炸，而且连 Day 单位也炸
        /// （因为它先算秒再除）。真实数据里 1900 年的日期随处可见。
        /// </para>
        /// <para>
        /// 这里改用<b>分段合成</b>：整日数 × 86400 + (b 的当日秒数 − a 的当日秒数)。
        /// 当日秒数最多 86400（不溢出），整日数先 <c>CAST … AS bigint</c> 再乘，也不溢出。
        /// 语义与 <c>DATEDIFF(second)</c> <b>逐例相同</b>（已用 1.5 天 / 反向 / 带毫秒 /
        /// 跨午夜五例真库对拍），因为 DATEDIFF 计的是「跨过的整数秒边界」，
        /// 而日边界的秒数恰好是 86400 的整数倍，拆开再相加仍然自洽。
        /// </para>
        /// <para>
        /// <b>为什么不用 <c>DATEDIFF_BIG</c></b>（2016+ 才有）：本方言声明的最低版本是
        /// <b>11.0 = SQL Server 2012</b>（D164，为 <c>OFFSET … FETCH</c>）。为一个函数把
        /// 整个方言的版本门槛抬到 13.0，等于悄悄砍掉 2012/2014 的存量环境 ——
        /// 宁可 SQL 长一点。
        /// </para>
        /// </summary>
        private static string RenderDateDiff(IList<string> arguments, IList<object> metaArguments)
        {
            ElapsedUnit unit = (ElapsedUnit)metaArguments[0];
            int seconds = SecondsPerUnit(unit);

            string a = arguments[0];
            string b = arguments[1];

            // 秒数（bigint）：整日 × 86400 + b 的当日秒 − a 的当日秒。
            string total = "(CAST(DATEDIFF(day, " + a + ", " + b + ") AS bigint) * 86400"
                + " + DATEDIFF(second, CAST(" + b + " AS date), " + b + ")"
                + " - DATEDIFF(second, CAST(" + a + " AS date), " + a + "))";

            return seconds == 1 ? total : "(" + total + " / " + seconds + ")";
        }

        /// <summary>
        /// DatePart：年/月/日用 <c>YEAR()/MONTH()/DAY()</c>，时/分/秒用 <c>DATEPART()</c>
        /// （plan §4.14.6 原话是「用 YEAR/MONTH/DAY 这些而非 DATEPART」，但那条只针对这三个单位 ——
        /// SQL Server <b>没有</b> <c>HOUR()</c> / <c>MINUTE()</c> / <c>SECOND()</c> 函数，
        /// 时/分/秒只能走 DATEPART。D138 起补齐，使 <c>x.Col.Hour</c> 在五家都能用）。
        /// <para>
        /// <b>返回值与 C# 对齐</b>：<c>DATEPART(second, …)</c> 返回 0-59 的整数（毫秒单独用 millisecond 取），
        /// 与 <c>DateTime.Second</c> 的 0-59 一致；hour 0-23、minute 0-59 同理。
        /// </para>
        /// </summary>
        private static string RenderDatePart(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];

            switch (unit)
            {
                case DateUnit.Year: return "YEAR(" + arguments[0] + ")";
                case DateUnit.Month: return "MONTH(" + arguments[0] + ")";
                case DateUnit.Day: return "DAY(" + arguments[0] + ")";

                // 时/分/秒没有同名函数，只能 DATEPART（week 仍不支持：聚合口径跨库不一致）。
                case DateUnit.Hour: return "DATEPART(hour, " + arguments[0] + ")";
                case DateUnit.Minute: return "DATEPART(minute, " + arguments[0] + ")";
                case DateUnit.Second: return "DATEPART(second, " + arguments[0] + ")";

                default:
                    throw new NotSupportedException(
                        "SQL Server 的 DatePart 不支持 Week 单位（WEEK / ISO_WEEK 口径跨库不一致）。",
                        "DatePart",
                        DialectName,
                        null);
            }
        }

        /// <summary>DateTrunc：SQL Server 用 CAST(dt AS DATE) 截断到日（plan §4.14.6）。</summary>
        private static string RenderDateTrunc(IList<string> arguments, IList<object> metaArguments)
        {
            DateUnit unit = (DateUnit)metaArguments[0];
            if (unit == DateUnit.Day)
            {
                return "CAST(" + arguments[0] + " AS DATE)";
            }

            throw new NotSupportedException(
                "SQL Server 的 DateTrunc 只支持 Day 单位（2022+ 的 DATETRUNC 未启用，避免版本门槛）。",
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
        /// OUTPUT 子句（SQL Server 原生 <c>OUTPUT inserted.x, deleted.y</c>）。
        /// </summary>
        public string RenderOutputClause(IList<OutputColumn> columns)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(" OUTPUT ");

            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                OutputColumn column = columns[i];
                if (!string.IsNullOrEmpty(column.PseudoTable))
                {
                    sb.Append(column.PseudoTable).Append('.');
                }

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
            DialectRegistry.Register(new SqlServerDialect());
        }

        /// <summary>
        /// 表级锁提示（主计划 §4.15 / V50B §2）：
        /// NoLock → <c>WITH (NOLOCK)</c>；ForUpdate 族 → <c>WITH (UPDLOCK, ROWLOCK)</c>，
        /// 等待策略修饰追加 <c>NOWAIT</c>（NoWait）或换 <c>READPAST</c>（SkipLocked）。
        /// <para>
        /// ★ <b>故意不含 <c>HOLDLOCK</c></b> —— 它「equivalent to SERIALIZABLE」，会附带<b>键范围锁</b>，
        /// 而 PG 的 <c>FOR UPDATE</c> 不锁范围 ⇒ 加了会让同一份代码在 SS 上变成范围锁，<b>过严 ≠ 等价</b>。
        /// <c>UPDLOCK</c> 官方已明说「held until the transaction completes」，持有期本就由它保证。
        /// </para>
        /// </summary>
        public string RenderTableLockHint(LockType lockType)
        {
            if (lockType == LockType.NoLock)
            {
                return " WITH (NOLOCK)";
            }

            if (lockType == LockType.ForUpdate)
            {
                return " WITH (UPDLOCK, ROWLOCK)";
            }

            if (lockType == LockType.ForUpdateNoWait)
            {
                return " WITH (UPDLOCK, ROWLOCK, NOWAIT)";
            }

            if (lockType == LockType.ForUpdateSkipLocked)
            {
                return " WITH (UPDLOCK, ROWLOCK, READPAST)";
            }

            return string.Empty;
        }

        /// <summary>
        /// 语句级 FOR UPDATE：SQL Server 的 ForUpdate 族已在表级提示表达，无语句级子句。
        /// </summary>
        public string RenderForUpdateClause(LockType lockType, IList<LockTarget> targets)
        {
            return string.Empty;
        }

        // ─────────────────────────── 事务翻译（主计划 §4.12） ───────────────────────────
        // ★ P22（Bug1 甲案）：原 TranslateBegin / ToSqlIsolation 已删除。
        //   「开事务 + 隔离级别」统一交给 DbConnection.BeginTransaction（ADO.NET 权威），
        //   方言侧不再翻译 BEGIN——此前两处都开导致双开（SQLite 硬报错、SS 静默丢数据）。
        // ★ P24：TranslateCommit / TranslateRollback 亦已删除，理由同源 ——
        //   框架先发裸 COMMIT/ROLLBACK、再调 DbTransaction.Commit()/Rollback()，
        //   而驱动侧事务已被那条裸 SQL 终结 ⇒ cannot commit - no transaction is active。
        //   事务的「开 / 交 / 滚」全部归 ADO.NET；本段只剩 ADO.NET 没有对应 API 的保存点语句。

        /// <summary>SAVE TRAN（SQL Server 关键字是 SAVE TRAN 而非 SAVEPOINT）。</summary>
        public string TranslateSavepoint(string name)
        {
            return "SAVE TRAN " + name;
        }

        /// <summary>ROLLBACK TRAN name。</summary>
        public string TranslateRollbackToSavepoint(string name)
        {
            return "ROLLBACK TRAN " + name;
        }

        /// <summary>SQL Server 无 RELEASE SAVEPOINT → 空串（no-op，标记点持续到 COMMIT/ROLLBACK）。</summary>
        public string TranslateReleaseSavepoint(string name)
        {
            return string.Empty;
        }

        /// <summary>
        /// TRUNCATE TABLE（V69，<see cref="ITruncateDialect"/>）。
        /// <para>
        /// SQL Server 是<b>真 schema</b>（<c>db.schema.table</c>），无折叠开关，
        /// 直接 <c>[schema].[table]</c>。TRUNCATE 原生重置自增、且 <b>可回滚</b>（非 DDL 隐式提交），
        /// 无 <c>RESTART IDENTITY</c> 子句，忽略 <paramref name="restartIdentity"/>。
        /// </para>
        /// </summary>
        public string RenderTruncate(string schema, string table, bool restartIdentity)
        {
            // ★ 收口到 QualifiedTableName（P49）。
            return "TRUNCATE TABLE " + QualifiedTableName.Render(this, schema, table);
        }

        // ─────────────────────── UPSERT 临时表批量路径（V70） ───────────────────────

        /// <summary>
        /// 建临时表：<c>SELECT TOP 0 &lt;插入列&gt; INTO #tmp FROM target</c> ——
        /// 用 <c>SELECT INTO</c> 让<b>类型由源列推断</b>（保证与目标表一致、BulkCopy 不会类型失配），
        /// 但<b>只复制插入列</b>。
        /// <para>
        /// ★ <b>为什么不能写 <c>*</c></b>（D308）：<c>SELECT … INTO</c> 复制列名与类型，
        /// <b>不复制 DEFAULT 约束</b>。插入列是子集的场景里（实体只映射部分列 + 目标表有
        /// 「NOT NULL 且靠 DEFAULT」的列），<c>*</c> 会把那一列也搬进 staging ——
        /// 于是它成了「NOT NULL 且无默认」，灌数只提供插入列 ⇒
        /// <c>Cannot insert the value NULL into column 'status' … column does not allow nulls</c>。
        /// 而同样数据走多行 VALUES 路径是成功的（真库实测，见
        /// <c>08-Upsert/03-TempDbColumnSubsetTests</c>）—— 又是一处「两个通道只对一个」。
        /// </para>
        /// <para>
        /// MySQL / Oracle / PG 的实现本来就是按 <c>columns</c> 建窄表，这里改完后四家一致。
        /// </para>
        /// </summary>
        /// <param name="target">目标表（已按方言引用好的限定名）。</param>
        /// <param name="tempTableName">临时表名。</param>
        /// <param name="columns">参与写入的列；为空时回退 <c>*</c>（防御，正常路径不会为空）。</param>
        public string RenderCreateStagingTable(string target, string tempTableName, IList<ColumnInfo> columns)
        {
            string projection = "*";

            if (columns != null && columns.Count > 0)
            {
                StringBuilder list = new StringBuilder();
                for (int i = 0; i < columns.Count; i++)
                {
                    if (i > 0)
                    {
                        list.Append(", ");
                    }

                    list.Append(QuoteIdentifier(columns[i].ColumnName));
                }

                projection = list.ToString();
            }

            return "SELECT TOP 0 " + projection + " INTO " + QuoteIdentifier(tempTableName) + " FROM " + target;
        }

        /// <summary>
        /// 删临时表（<b>幂等</b>：表不存在时不报错）。
        /// <para>
        /// 为什么必须幂等：建表失败 / 事务回滚都会让表不存在，而删除在 <c>finally</c> 里执行 ——
        /// 那时再抛 <c>Cannot drop the table</c> 会<b>掩盖真正的失败原因</b>。
        /// 用 <c>OBJECT_ID('tempdb..#t')</c> 判断而不是 <c>DROP TABLE IF EXISTS</c>：
        /// 后者是 SQL Server 2016+ 语法，前者在更早版本也能用。
        /// </para>
        /// </summary>
        public string RenderDropStagingTable(string tempTableName)
        {
            // 字面量那一侧必须转义单引号（P46）—— 见 TempTable partial 里的 TempNameLiteral。
            return "IF OBJECT_ID(" + TempNameLiteral(tempTableName) + ") IS NOT NULL DROP TABLE "
                + QuoteIdentifier(tempTableName);
        }

        /// <summary>生成唯一临时表名（裸名，未加引用符，如 <c>#upsert_staging_a1b2c3</c>）。</summary>
        public string NewStagingTableName()
        {
            return "#upsert_staging_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>
        /// 建 staging 是否隐式提交：SQL Server 用 <c>SELECT TOP 0 * INTO #tmp</c>，
        /// <b>不是</b> DDL ⇒ 不隐式提交，可安全纳入事务。
        /// </summary>
        bool IUpsertBulkDialect.StagingDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>
        /// SqlBulkCopy 把实体集合灌进临时表。
        /// <para>
        /// 用 <see cref="DataTable"/> 作为数据源（列名 = 数据库列名、类型 = CLR 类型），
        /// SqlBulkCopy 按列名映射。复用 Context 的已打开连接，不另开、不关闭。
        /// </para>
        /// <para>
        /// <b>事务（V73）</b>：有活动事务时用 <see cref="SqlBulkCopy(SqlConnection, SqlBulkCopyOptions, SqlTransaction)"/>
        /// 三参构造把 bulk 显式挂到外层事务上 —— 单参构造会让 <c>WriteToServer</c> 走<b>内部独立事务</b>、
        /// 绕过外层事务（旧注释「InternalTransaction 为空时默认用环境事务」的说法是错的）。
        /// 三参构造 + <see cref="SqlBulkCopyOptions.Default"/>（非 UseInternalTransaction）才能正确加入外层事务。
        /// </para>
        /// </summary>
        public void BulkLoad(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities)
        {
            SqlConnection sqlConnection = connection as SqlConnection;
            if (sqlConnection == null)
            {
                throw new NotSupportedException(
                    "SqlServer 方言的临时表批量路径要求底层连接是 Microsoft.Data.SqlClient.SqlConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 SqlConnection 作为连接工厂。",
                    "UPSERT",
                    DialectName,
                    null);
            }

            DataTable table = BuildDataTable(columns, entities);

            SqlTransaction sqlTransaction = transaction as SqlTransaction;
            if (sqlTransaction != null)
            {
                using (SqlBulkCopy bulk = new SqlBulkCopy(sqlConnection, SqlBulkCopyOptions.Default | SqlBulkCopyOptions.KeepIdentity, sqlTransaction))
                {
                    bulk.DestinationTableName = tempTableName;
                    for (int i = 0; i < columns.Count; i++)
                    {
                        bulk.ColumnMappings.Add(columns[i].ColumnName, columns[i].ColumnName);
                    }

                    bulk.WriteToServer(table);
                }
            }
            else
            {
                using (SqlBulkCopy bulk = new SqlBulkCopy(sqlConnection, SqlBulkCopyOptions.Default | SqlBulkCopyOptions.KeepIdentity, null))
                {
                    bulk.DestinationTableName = tempTableName;
                    for (int i = 0; i < columns.Count; i++)
                    {
                        bulk.ColumnMappings.Add(columns[i].ColumnName, columns[i].ColumnName);
                    }

                    bulk.WriteToServer(table);
                }
            }
        }

        private static DataTable BuildDataTable(IList<ColumnInfo> columns, IList<object> entities)
        {
            DataTable table = new DataTable();

            // ★ <b>按列记录「TimeSpan 走哪种载体」</b>（M11 / P43）：单行通道由
            //   <c>[Column(StoreTimeSpanAsTime = true)]</c> 决定绑 <c>DbType.Time</c>（值仍是 TimeSpan）
            //   还是 <c>bigint</c>（值换成 Ticks），而这里原先**一律**换 Ticks ——
            //   于是声明了「按时刻存」的列，单行写进去是 10:30，批量写进去是一串几百亿的数字。
            bool[] timeSpanAsTime = new bool[columns.Count];

            for (int i = 0; i < columns.Count; i++)
            {
                ColumnInfo column = columns[i];
                // ★ D358：同样必须取 ProviderType。原生通道与 ReturnIdentity 通道的取值都走
                //   Normalize(column, value)，列类型必须跟着走 —— 见 SqlServerDialect.IdentityBulk 的同名修改。
                Type propertyType = column.ProviderType;
                // SqlBulkCopy 用 CLR 类型做列类型；可空值类型取其底层类型。
                Type dataType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;

                // ★ D187：TimeSpan 的载体默认是 bigint（ticks），而 SqlBulkCopy 不做 TimeSpan → bigint 的
                //   隐式转换（真库原话：「无法将类型为 TimeSpan 的给定值转换为类型 bigint」）。
                //   列类型与值都按 long 走，与单行通道的 ticks 约定一致。
                //   StoreTimeSpanAsTime=true 时相反：列类型保持 TimeSpan（→ SQL Server 的 time），
                //   值也保持 TimeSpan —— 与 <c>ParameterBinder</c> 的 DbType.Time 分支同口径。
                if (dataType == typeof(TimeSpan))
                {
                    if (column.StoreTimeSpanAsTime)
                    {
                        timeSpanAsTime[i] = true;
                    }
                    else
                    {
                        dataType = typeof(long);
                    }
                }

                // ★ D341：列类型同样要归一（uint → long / 窄整数 → int / ulong → decimal）。
                //   与下面取值处的 `Normalize` 必须同口径，否则 Rows.Add 抛类型不匹配。
                dataType = BulkValueNormalizer.NormalizeType(dataType);

                table.Columns.Add(column.ColumnName, dataType);
            }

            for (int e = 0; e < entities.Count; e++)
            {
                DataRow row = table.NewRow();
                for (int c = 0; c < columns.Count; c++)
                {
                    object value = columns[c].Property.GetValue(entities[e], null);
                    if (value is TimeSpan && !timeSpanAsTime[c])
                    {
                        value = ((TimeSpan)value).Ticks;
                    }

                    // ★ D341：与 PG / Oracle 走<b>同一个归一入口</b>（此前 SS 各写各的）。
                    //   处理 uint → long、窄整数 → int、ulong → decimal、DateTime.Kind 抹平。
                    //   ★ 必须与上面 <c>NormalizeType</c> 同口径 —— 列类型与值不一致就是
                    //     `Rows.Add` 抛类型不匹配。
                    value = BulkValueNormalizer.Normalize(columns[c], value);

                    row[c] = value ?? DBNull.Value;
                }

                table.Rows.Add(row);
            }

            return table;
        }

        // ─────────────────────── 批量 INSERT 驱动通道（V71，IBulkInsertDialect） ───────────────────────

        /// <summary>
        /// SqlBulkCopy 把实体集合直接灌进目标表（非临时表）。
        /// <para>
        /// 与 <see cref="BulkLoad"/> 的区别：目标表名是全限定名（<c>[schema].[table]</c>），
        /// 列名映射、DataTable 构建完全复用同一套逻辑。
        /// </para>
        /// <para>
        /// <b>事务（V73）</b>：有活动事务时用 <see cref="SqlBulkCopy(SqlConnection, SqlBulkCopyOptions, SqlTransaction)"/>
        /// 三参构造把 bulk 显式挂到外层事务上 —— 单参构造会让 <c>WriteToServer</c> 走<b>内部独立事务</b>，
        /// 绕过外层事务、破坏原子性。三参构造 + <see cref="SqlBulkCopyOptions.Default"/>（非 UseInternalTransaction）
        /// 才能正确加入外层事务。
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
            SqlConnection sqlConnection = connection as SqlConnection;
            if (sqlConnection == null)
            {
                throw new NotSupportedException(
                    "SqlServer 方言的批量插入通道要求底层连接是 Microsoft.Data.SqlClient.SqlConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 SqlConnection 作为连接工厂。",
                    "批量插入",
                    DialectName,
                    null);
            }

            DataTable table = BuildDataTable(columns, entities);

            // ★ 收口到 QualifiedTableName（P49）。
            string destination = QualifiedTableName.Render(this, schema, tableName);

            // 有事务：显式挂到外层事务；无事务：单参构造（内部事务，一条 bulk 自身原子）。
            SqlTransaction sqlTransaction = transaction as SqlTransaction;
            if (sqlTransaction != null && transaction != null)
            {
                using (SqlBulkCopy bulk = new SqlBulkCopy(sqlConnection, SqlBulkCopyOptions.Default | SqlBulkCopyOptions.KeepIdentity, sqlTransaction))
                {
                    bulk.DestinationTableName = destination;
                    for (int i = 0; i < columns.Count; i++)
                    {
                        bulk.ColumnMappings.Add(columns[i].ColumnName, columns[i].ColumnName);
                    }

                    bulk.WriteToServer(table);
                }
            }
            else
            {
                using (SqlBulkCopy bulk = new SqlBulkCopy(sqlConnection, SqlBulkCopyOptions.Default | SqlBulkCopyOptions.KeepIdentity, null))
                {
                    bulk.DestinationTableName = destination;
                    for (int i = 0; i < columns.Count; i++)
                    {
                        bulk.ColumnMappings.Add(columns[i].ColumnName, columns[i].ColumnName);
                    }

                    bulk.WriteToServer(table);
                }
            }

            return entities.Count;
        }

        /// <summary>
        /// <see cref="IBulkInsertDialect.BulkInsert"/> 的<b>真异步</b>版（G4）：
        /// 用 <c>SqlBulkCopy.WriteToServerAsync</c>，I/O 期间让出线程。
        /// <para>
        /// 事务与列映射逻辑与同步版逐一对应（三参构造挂外层事务、<c>SqlBulkCopyOptions.Default</c>
        /// 不用 UseInternalTransaction），差别只是 <c>WriteToServer</c> → <c>WriteToServerAsync</c>。
        /// </para>
        /// </summary>
        async Task<int> IBulkInsertAsyncDialect.BulkInsertAsync(
            DbConnection connection,
            DbTransaction transaction,
            string schema,
            string tableName,
            IList<ColumnInfo> columns,
            IList<object> entities,
            CancellationToken cancellationToken)
        {
            SqlConnection sqlConnection = connection as SqlConnection;
            if (sqlConnection == null)
            {
                throw new NotSupportedException(
                    "SqlServer 方言的批量插入通道要求底层连接是 Microsoft.Data.SqlClient.SqlConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 SqlConnection 作为连接工厂。",
                    "批量插入",
                    DialectName,
                    null);
            }

            DataTable table = BuildDataTable(columns, entities);

            // ★ 收口到 QualifiedTableName（P49）。
            string destination = QualifiedTableName.Render(this, schema, tableName);

            SqlTransaction sqlTransaction = transaction as SqlTransaction;
            if (sqlTransaction != null && transaction != null)
            {
                using (SqlBulkCopy bulk = new SqlBulkCopy(sqlConnection, SqlBulkCopyOptions.Default | SqlBulkCopyOptions.KeepIdentity, sqlTransaction))
                {
                    bulk.DestinationTableName = destination;
                    for (int i = 0; i < columns.Count; i++)
                    {
                        bulk.ColumnMappings.Add(columns[i].ColumnName, columns[i].ColumnName);
                    }

                    await bulk.WriteToServerAsync(table, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                using (SqlBulkCopy bulk = new SqlBulkCopy(sqlConnection, SqlBulkCopyOptions.Default | SqlBulkCopyOptions.KeepIdentity, null))
                {
                    bulk.DestinationTableName = destination;
                    for (int i = 0; i < columns.Count; i++)
                    {
                        bulk.ColumnMappings.Add(columns[i].ColumnName, columns[i].ColumnName);
                    }

                    await bulk.WriteToServerAsync(table, cancellationToken).ConfigureAwait(false);
                }
            }

            return entities.Count;
        }

        // ─────────────────────── 批量 UPDATE/DELETE 临时表通道（V75，IUpdateDeleteBulkDialect） ───────────────────────

        /// <summary>SELECT INTO #tmp 非 DDL，不隐式提交。</summary>
        bool IUpdateDeleteBulkDialect.StagingDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>临时表名：<c>#upd_staging_xxx</c>（本地临时表，会话级，事务可回滚）。</summary>
        string IUpdateDeleteBulkDialect.NewStagingTableName(string targetSchema)
        {
            return "#upd_staging_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>
        /// 建窄临时表：显式列定义（不含 IDENTITY / 约束），规避 <c>SELECT INTO</c> 复制 IDENTITY
        /// 导致 SqlBulkCopy 灌主键被覆盖、JOIN 落空的问题。
        /// </summary>
        string IUpdateDeleteBulkDialect.RenderCreateStagingTable(string tempTableName, IList<ColumnInfo> columns)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("CREATE TABLE ").Append(QuoteIdentifier(tempTableName)).Append(" (");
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

        /// <summary>
        /// 删临时表（<b>幂等</b>：表不存在时不报错）。
        /// <para>
        /// ★ <b>与 <see cref="IUpsertBulkDialect"/> 上的同名方法保持同一口径</b>（#140）：
        /// 删除在 <c>finally</c> 里执行，而「建表那一步就失败了」「事务已回滚」都会让表不存在 ——
        /// 此时裸的 <c>DROP TABLE</c> 会抛 <c>Cannot drop the table</c>，<b>盖住真正的失败原因</b>，
        /// 用户看到的是「删临时表失败」而不是「建 staging 表失败」。
        /// PG（<c>IF EXISTS</c>）/ MySQL（<c>IF EXISTS</c>）/ Oracle（先查 <c>user_tables</c>）
        /// 三家本来就是幂等的，只有这里漏了。
        /// </para>
        /// <para>
        /// 用 <c>OBJECT_ID('tempdb..#t')</c> 而不是 <c>DROP TABLE IF EXISTS</c>：
        /// 后者要 SQL Server 2016+，前者在更早版本也能用。
        /// </para>
        /// </summary>
        string IUpdateDeleteBulkDialect.RenderDropStagingTable(string tempTableName)
        {
            return "IF OBJECT_ID(" + TempNameLiteral(tempTableName) + ") IS NOT NULL DROP TABLE "
                + QuoteIdentifier(tempTableName);
        }

        /// <summary>灌数：SqlBulkCopy（复用 Upsert 的 <see cref="BulkLoad"/>，列按名映射、挂外层事务）。</summary>
        void IUpdateDeleteBulkDialect.BulkLoad(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities)
        {
            BulkLoad(connection, transaction, tempTableName, columns, entities);
        }

        /// <summary>
        /// 用临时表批量更新目标表：<c>UPDATE t SET t.c = s.c, … FROM tmp s WHERE t.pk = s.pk</c>。
        /// <para>
        /// 目标表不带别名（直接写全限定名，规避 T-SQL 目标位「不认 AS 别名」的限制），
        /// 临时表作 FROM 段数据源 + 别名 <c>s</c>。键匹配在 WHERE（非 JOIN ON），最贴近 T-SQL 惯用形。
        /// </para>
        /// </summary>
        RenderedSql IUpdateDeleteBulkDialect.RenderUpdateFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> setColumns)
        {
            string target = RenderQualifiedName(targetSchema, targetTable);
            string sourceAlias = "s";

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("UPDATE ").Append(target).Append(" SET ");

            for (int i = 0; i < setColumns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                string col = setColumns[i].ColumnName;
                sb.Append(QuoteIdentifier(col)).Append(" = ")
                  .Append(QuoteIdentifier(sourceAlias)).Append('.').Append(QuoteIdentifier(col));
            }

            sb.Append(" FROM ").Append(QuoteIdentifier(tempTableName))
              .Append(" AS ").Append(QuoteIdentifier(sourceAlias))
              .Append(" WHERE ");

            AppendKeyJoin(sb, target, sourceAlias, keys);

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
            string target = RenderQualifiedName(targetSchema, targetTable);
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

            // 表别名可以写 AS（Oracle 不行，见那边的实现）。
            sb.Append(" FROM ").Append(target).Append(" AS ").Append(QuoteIdentifier(targetAlias))
              .Append(" INNER JOIN ").Append(QuoteIdentifier(tempTableName))
              .Append(" AS ").Append(QuoteIdentifier(sourceAlias))
              .Append(" ON ");

            AppendKeyJoin(sb, QuoteIdentifier(targetAlias), sourceAlias, keys);

            return new RenderedSql(sb.ToString(), null);
        }

        RenderedSql IUpdateDeleteBulkDialect.RenderDeleteFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys)
        {
            string target = RenderQualifiedName(targetSchema, targetTable);
            string targetAlias = "t";
            string sourceAlias = "s";

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("DELETE ").Append(QuoteIdentifier(targetAlias))
              .Append(" FROM ").Append(target).Append(" AS ").Append(QuoteIdentifier(targetAlias))
              .Append(" INNER JOIN ").Append(QuoteIdentifier(tempTableName))
              .Append(" AS ").Append(QuoteIdentifier(sourceAlias))
              .Append(" ON ");

            AppendKeyJoin(sb, QuoteIdentifier(targetAlias), sourceAlias, keys);

            return new RenderedSql(sb.ToString(), new List<ParameterSpec>());
        }

        /// <summary>拼全限定名（无 schema 时裸表名，均加引用符）。</summary>
        private string RenderQualifiedName(string schema, string tableName)
        {
            // ★ 收口到 QualifiedTableName（P49）。
            return QualifiedTableName.Render(this, schema, tableName);
        }

        /// <summary>CLR 类型 → SQL Server 窄临时表列类型（V75，只覆盖批量 Update/Delete 常用类型）。</summary>
        private static string RenderColumnType(ColumnInfo column)
        {
            if (!string.IsNullOrEmpty(column.ExplicitDbType))
            {
                return column.ExplicitDbType;
            }

            Type t = Nullable.GetUnderlyingType(column.ProviderType) ?? column.ProviderType;

            if (t == typeof(bool)) return "bit";
            if (t == typeof(byte)) return "tinyint";
            if (t == typeof(short)) return "smallint";
            if (t == typeof(int)) return "int";
            if (t == typeof(long)) return "bigint";
            if (t == typeof(float)) return "real";
            if (t == typeof(double)) return "float";
            if (t == typeof(decimal)) return "decimal(" + (column.Precision > 0 ? column.Precision : 18) + "," + (column.Scale > 0 ? column.Scale : 6) + ")";
            if (t == typeof(DateTime)) return "datetime";
            if (t == typeof(Guid)) return "uniqueidentifier";
            if (t == typeof(byte[])) return "varbinary(max)";
            if (t == typeof(string)) return column.Length > 0 ? "nvarchar(" + column.Length + ")" : "nvarchar(max)";

            return "nvarchar(max)";
        }

        /// <summary>拼键匹配条件：<c>[目标.键] = [源.键] AND …</c>（目标引用须已带引用符）。</summary>
        private void AppendKeyJoin(
            System.Text.StringBuilder sb,
            string targetRef,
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
                sb.Append(targetRef).Append('.').Append(QuoteIdentifier(key));
                sb.Append(" = ");
                sb.Append(QuoteIdentifier(sourceAlias)).Append('.').Append(QuoteIdentifier(key));
            }
        }
    }
}
