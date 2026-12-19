using System;
using System.Collections.Generic;
using System.Text;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>C# 日期格式串 → 各方言格式串</b>（P37）—— <c>Sql.Func.FormatDate</c> 的公共前端。
    /// <para>
    /// <b>为什么要它</b>：在它之前，五家 provider 都只接受<b>两个精确格式串</b>
    /// （<c>"yyyy-MM-dd HH:mm:ss"</c> / <c>"yyyy-MM-dd"</c>），其余一律抛。
    /// 用户想写 <c>"yyyy/MM/dd"</c> 或 <c>"yyyy年MM月dd日"</c> 就只能退回裸 SQL。
    /// 这里把 C# 格式串切成「token + 字面量」，再让各家把 token 译成自己的形态。
    /// </para>
    /// <para>
    /// <b>支持的 token（跨五家语义一致）</b>：<c>yyyy</c> / <c>MM</c> / <c>dd</c> /
    /// <c>HH</c> / <c>mm</c> / <c>ss</c>。其余 <b>ASCII 字母序列</b>一律构建期否决
    /// （<c>yy</c> / <c>hh</c> / <c>M</c> 这类在别处常见、在这里没有确定映射，放过去只会在某个库上悄悄错）。
    /// </para>
    /// <para>
    /// <b>毫秒（<c>f</c> 系列）刻意不支持</b>：三家都表示不了 3 位毫秒 —— MySQL 的 <c>%f</c>
    /// 是 6 位微秒、SQLite 的 <c>%f</c> 输出 <c>SS.SSS</c>（把秒也带上了）、Oracle 要写 <c>FF3</c>。
    /// 硬做只能给出一份"看着能跑、五家结果不一致"的实现，所以直接拒绝并说明出路。
    /// </para>
    /// <para>
    /// <b>非 ASCII 字母算字面量</b>（<c>年</c> / <c>月</c> / <c>日</c>）：token 只认 ASCII，
    /// 否则中文格式串会被当成非法 token。
    /// </para>
    /// </summary>
    internal static class CSharpDateFormat
    {
        /// <summary>
        /// 支持的 token（长度降序尝试，<c>yyyy</c> 先于 <c>MM</c>）。
        /// <para>
        /// <c>fff</c> = 毫秒（3 位）。★ 只有 SS / PG / Oracle 能把它写进格式串本体
        /// （<c>.fff</c> / <c>MS</c> / <c>FF3</c>）；MySQL 与 SQLite 的 <c>%f</c> 不是 3 位
        /// （前者是 6 位微秒、后者是 <c>SS.SSS</c>），必须拆成 CONCAT/|| 拼接 —— 见两个 provider 的实现。
        /// </para>
        /// </summary>
        internal static readonly string[] SupportedTokens = { "yyyy", "MM", "dd", "HH", "mm", "ss", "fff" };

        /// <summary>格式串的一段：要么是 token，要么是要原样保留的字面量。</summary>
        internal sealed class Segment
        {
            internal Segment(string text, bool isToken)
            {
                Text = text;
                IsToken = isToken;
            }

            /// <summary>片段文本（token 时为 token 本身，字面量时为原文）。</summary>
            internal string Text { get; private set; }

            /// <summary>是否 token。</summary>
            internal bool IsToken { get; private set; }
        }

        /// <summary>
        /// 把 C# 格式串切成片段；出现不支持的 ASCII 字母序列会抛（构建期）。
        /// </summary>
        /// <param name="format">C# 格式串。</param>
        /// <returns>片段列表（token 与字面量交替，空字面量不会出现）。</returns>
        internal static IList<Segment> Tokenize(string format)
        {
            if (format == null)
            {
                throw new ArgumentNullException("format");
            }

            if (format.Length == 0)
            {
                throw new NotSupportedException(
                    "Sql.Func.FormatDate 的格式串不能为空。", "FormatDate", null, null);
            }

            List<Segment> segments = new List<Segment>();
            StringBuilder literal = new StringBuilder();

            int i = 0;
            while (i < format.Length)
            {
                bool matched = false;

                for (int t = 0; t < SupportedTokens.Length; t++)
                {
                    string token = SupportedTokens[t];

                    if (i + token.Length <= format.Length
                        && string.CompareOrdinal(format, i, token, 0, token.Length) == 0)
                    {
                        Flush(literal, segments);
                        segments.Add(new Segment(token, true));
                        i += token.Length;
                        matched = true;
                        break;
                    }
                }

                if (matched)
                {
                    continue;
                }

                char c = format[i];

                // 只有 **ASCII 字母** 才可能是（写错的）token；'年' 这类非 ASCII 字母是字面量。
                if (IsAsciiLetter(c))
                {
                    int start = i;
                    while (i < format.Length && IsAsciiLetter(format[i]))
                    {
                        i++;
                    }

                    string bad = format.Substring(start, i - start);

                    if (bad[0] == 'f')
                    {
                        throw new NotSupportedException(
                            "Sql.Func.FormatDate 的格式串含不支持的 token「" + bad + "」。"
                            + "毫秒请写 <c>fff</c>（3 位）；<c>f</c> / <c>ff</c> / <c>ffff</c> 这类"
                            + "位数不一致的写法不支持 —— 五家能提供的精度本就不同。",
                            "FormatDate", null, null);
                    }

                    throw new NotSupportedException(
                        "Sql.Func.FormatDate 的格式串含不支持的 token「" + bad + "」。"
                        + "可用 token：yyyy / MM / dd / HH / mm / ss；其余字符按字面量原样输出。",
                        "FormatDate", null, null);
                }

                literal.Append(c);
                i++;
            }

            Flush(literal, segments);
            return segments;
        }

        /// <summary>格式串里是否含某个 token（用于「能不能整段写进格式串」的分流）。</summary>
        internal static bool HasToken(string format, string token)
        {
            IList<Segment> segments = Tokenize(format);

            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i].IsToken && segments[i].Text == token)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 渲染成方言格式串：token 走 <paramref name="mapToken"/>，字面量走 <paramref name="mapLiteral"/>。
        /// </summary>
        /// <param name="format">C# 格式串。</param>
        /// <param name="mapToken">C# token → 方言 token。</param>
        /// <param name="mapLiteral">字面量 → 方言格式串里的字面量写法（TO_CHAR 要加引号、MySQL/SQLite 要转 % 等）。</param>
        /// <returns>方言格式串（不含外层 SQL 引号）。</returns>
        internal static string Render(
            string format, Func<string, string> mapToken, Func<string, string> mapLiteral)
        {
            IList<Segment> segments = Tokenize(format);
            StringBuilder sb = new StringBuilder(format.Length + 16);

            for (int i = 0; i < segments.Count; i++)
            {
                Segment segment = segments[i];

                if (segment.IsToken)
                {
                    sb.Append(mapToken(segment.Text));
                }
                else if (mapLiteral != null)
                {
                    sb.Append(mapLiteral(segment.Text));
                }
                else
                {
                    sb.Append(segment.Text);
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// 把方言格式串包成 SQL 字符串字面量。
        /// </summary>
        /// <param name="pattern">格式串本体。</param>
        /// <param name="doubleBackslash">是否把 <c>\</c> 双写（MySQL 专用：它的字面量里反斜杠是转义符）。</param>
        /// <returns>带单引号的 SQL 字面量。</returns>
        internal static string ToSqlLiteral(string pattern, bool doubleBackslash)
        {
            if (pattern == null)
            {
                throw new ArgumentNullException("pattern");
            }

            StringBuilder sb = new StringBuilder(pattern.Length + 8);
            sb.Append('\'');

            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];

                if (c == '\'')
                {
                    sb.Append("''");
                }
                else if (c == '\\' && doubleBackslash)
                {
                    sb.Append("\\\\");
                }
                else
                {
                    sb.Append(c);
                }
            }

            sb.Append('\'');
            return sb.ToString();
        }

        /// <summary>
        /// <c>TO_CHAR</c> 系（PG / Oracle）的字面量写法。
        /// <para>
        /// <b>只给「含字母」的字面量加双引号</b>：<c>-</c> <c>/</c> <c>:</c> 空格这些永远不会被当成格式符，
        /// 加引号只会把 SQL 弄脏（实测产物会变成 <c>YYYY"/"MM"/"DD" "HH24</c>）。
        /// 含字母（含中文）时必须加引号，否则 <c>年</c> 之类可能被当格式符、或与相邻 token 粘连。
        /// </para>
        /// </summary>
        internal static string ToCharLiteral(string literal)
        {
            bool needsQuoting = false;

            for (int i = 0; i < literal.Length; i++)
            {
                if (char.IsLetter(literal[i]) || literal[i] == '"')
                {
                    needsQuoting = true;
                    break;
                }
            }

            if (!needsQuoting)
            {
                return literal;
            }

            return "\"" + literal.Replace("\"", "\"\"") + "\"";
        }

        /// <summary><c>DATE_FORMAT</c> / <c>strftime</c> 系的字面量写法：<c>%</c> 要双写（否则被当成格式符）。</summary>
        internal static string EscapePercent(string literal)
        {
            return literal.Replace("%", "%%");
        }

        private static void Flush(StringBuilder literal, List<Segment> segments)
        {
            if (literal.Length == 0)
            {
                return;
            }

            segments.Add(new Segment(literal.ToString(), false));
            literal.Length = 0;
        }

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }
    }
}
