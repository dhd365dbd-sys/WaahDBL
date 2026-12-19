using System;
using System.Text;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 渲染后处理编排器：把渲染器产出的 SQL 依次过「大小写 → 重排版」。
    /// <para>
    /// 五个渲染器的 <c>Render</c> 出口统一只调 <see cref="Apply"/>，不各自手写处理链，
    /// 保证「后处理顺序」只在一处定义。单行出口（<c>format == null</c>）恒原样返回。
    /// </para>
    /// </summary>
    internal static class SqlPostProcessor
    {
        /// <summary>
        /// 对渲染产物做后处理。返回最终 SQL 文本（参数清单不变）。
        /// </summary>
        /// <param name="sql">渲染器产出的 SQL（可能含旧引擎的软换行）。</param>
        /// <param name="format">美化配置，null 时原样返回。</param>
        public static string Apply(string sql, SqlFormatOptions format)
        {
            if (string.IsNullOrEmpty(sql) || format == null)
            {
                return sql;
            }

            string result = sql;

            // 大小写（关键字/函数/类型）。
            result = KeywordCaseApplier.Apply(result, format);

            // 重排版（Tabular 对齐；Standard 走旧引擎软换行，本步跳过）。
            result = SqlReformatter.Apply(result, format);

            return result;
        }

        /// <summary>
        /// 把旧引擎（<c>SqlWriter</c>）软换行产生的换行压平成单个空格，得到「单行纯 SQL」。
        /// <para>
        /// Tabular 重排版需要对单行文本做词法重排，故先把旧换行压平；缩进产生的行首空白也一并吃掉。
        /// </para>
        /// <para>
        /// ★ <b>只压「代码区」的换行</b>（P37）：字符串字面量、引用标识符、注释里的换行原样保留。
        /// 此前的实现是逐字符扫描、没有任何状态机 —— 注释却写着"不动字面量内部的换行"，
        /// 于是 <c>'第一行\n 第二行'</c> 会被压成 <c>'第一行 第二行'</c>：美化输出号称"可直接执行"，
        /// 改掉字面量就是改数据（比较条件错、写入内容错），而且不报错。
        /// </para>
        /// <para>
        /// <c>--</c> 行注释整段（<b>含</b>它的换行）也照抄：换行是它的终止符，
        /// 压平会把它后面的整条 SQL 变成注释内容 —— 那是比字面量更严重的静默改语义。
        /// </para>
        /// </summary>
        public static string Flatten(string sql)
        {
            if (string.IsNullOrEmpty(sql))
            {
                return sql;
            }

            StringBuilder sb = new StringBuilder(sql.Length);
            int cursor = 0;

            while (cursor < sql.Length)
            {
                char c = sql[cursor];

                // 字符串 / 引用标识符：整段照抄（'' 与 "" 的双写转义一并处理）
                if (c == '\'' || c == '"' || c == '`')
                {
                    int end = SkipQuoted(sql, cursor, c);
                    sb.Append(sql, cursor, end - cursor);
                    cursor = end;
                    continue;
                }

                // 行注释：照抄到换行**之后**（换行是它的终止符，不能吃掉）
                if (c == '-' && cursor + 1 < sql.Length && sql[cursor + 1] == '-')
                {
                    int end = sql.IndexOf('\n', cursor);
                    if (end < 0)
                    {
                        sb.Append(sql, cursor, sql.Length - cursor);
                        break;
                    }

                    sb.Append(sql, cursor, end - cursor + 1);   // 含换行
                    cursor = end + 1;
                    continue;
                }

                // 块注释：照抄到 */ 之后
                if (c == '/' && cursor + 1 < sql.Length && sql[cursor + 1] == '*')
                {
                    int end = sql.IndexOf("*/", cursor + 2, StringComparison.Ordinal);
                    end = end < 0 ? sql.Length : end + 2;
                    sb.Append(sql, cursor, end - cursor);
                    cursor = end;
                    continue;
                }

                if (c == '\n')
                {
                    // 吃掉换行及其后紧跟的缩进空白，补一个空格。
                    sb.Append(' ');
                    cursor++;
                    while (cursor < sql.Length && (sql[cursor] == ' ' || sql[cursor] == '\t'))
                    {
                        cursor++;
                    }
                    continue;
                }

                sb.Append(c);
                cursor++;
            }

            return sb.ToString();
        }

        /// <summary>跳过一段被 <paramref name="quote"/> 包围的内容，返回其后的下标（含结束引号）。</summary>
        private static int SkipQuoted(string sql, int start, char quote)
        {
            int i = start + 1;

            while (i < sql.Length)
            {
                if (sql[i] == quote)
                {
                    if (i + 1 < sql.Length && sql[i + 1] == quote)
                    {
                        i += 2;   // 双写即转义
                        continue;
                    }

                    return i + 1;
                }

                i++;
            }

            return sql.Length;   // 未闭合：吃到末尾
        }
    }
}
