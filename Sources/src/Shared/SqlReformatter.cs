using System;
using System.Collections.Generic;
using System.Text;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// SQL 重排版器：把渲染器产出的「单行纯 SQL」按缩进风格重新分行、缩进、对齐。
    /// <para>
    /// 与 <see cref="KeywordCaseApplier"/> 同属「渲染后处理」层，二者依次执行：
    /// 先大小写（KeywordCaseApplier），再换行/对齐（本类）。本类只动<b>空白</b>，
    /// 不改任何 token 文本、不动参数占位，语义逐字节等价。
    /// </para>
    /// <para>
    /// 三个缩进风格（<see cref="Indentation"/>）都在此统一处理：
    /// <list type="bullet">
    /// <item><b>Standard</b>：子句关键字（SELECT/FROM/JOIN/ON/WHERE/GROUP BY/HAVING/ORDER BY/
    /// UNION/LIMIT/OFFSET…）各自独占成行，内容缩进到下一行。</item>
    /// <item><b>TabularLeft</b>：关键字左对齐、不独占行，同层关键字补空格到最宽者，
    /// 内容紧跟并对齐到统一内容列。</item>
    /// <item><b>TabularRight</b>：关键字右对齐、不独占行，内容紧跟并对齐。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>换行锚点判定</b>：只在「顶层括号深度」（depth 0，即不在子查询/函数实参/派生表内部）
    /// 识别子句关键字作为换行锚点；括号内部（子查询等）整段保持单行，由最大行宽
    /// 决定是否二次软折。首版聚焦顶层子句，嵌套场景不逐子句对齐。
    /// </para>
    /// </summary>
    internal static class SqlReformatter
    {
        /// <summary>
        /// <b>顶层子句</b>关键字（作为换行/对齐锚点）。复合词原子化，按长度降序匹配。
        /// <para>
        /// ★ <b>只收「自己就是一句话的骨架」的词</b>（P37）。下面这些<b>不能</b>进来，
        /// 因为它们属于前一个子句、不是与它平级的子句：
        /// </para>
        /// <list type="bullet">
        /// <item><c>ON</c>：属于 <c>JOIN</c>（放进来的效果是 <c>JOIN</c> 与 <c>ON</c> 各占一行、
        /// 看起来平级）；</item>
        /// <item><c>DISTINCT</c>：属于 <c>SELECT</c>（单独放进来会拆成两行）；正确的做法是
        /// 把 <c>SELECT DISTINCT</c> 当成<b>一个原子关键字</b>（与 <c>LEFT OUTER JOIN</c> 同一手法）；</item>
        /// <item><c>NULLS FIRST</c> / <c>NULLS LAST</c>：属于 <c>ORDER BY</c> 的那一项
        /// （放进来的效果是排序键与它被拆开）。</item>
        /// </list>
        /// <para>
        /// 共同的判据：<b>把它单独拎到行首，读者会误以为它和前一个关键字平级</b>。
        /// 这些词在行内保持原样即可，缩进/换行由真正的子句锚点决定。
        /// </para>
        /// </summary>
        private static readonly string[] ClauseKeywords =
        {
            "LEFT OUTER JOIN", "RIGHT OUTER JOIN", "FULL OUTER JOIN",
            "INNER JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL JOIN", "CROSS JOIN",
            "GROUP BY", "ORDER BY", "INSERT INTO", "DELETE FROM", "UNION ALL",
            "FOR UPDATE",
            "SELECT DISTINCT", "SELECT", "FROM", "WHERE", "HAVING", "UNION",
            "LIMIT", "OFFSET", "VALUES", "RETURNING", "OUTPUT",
        };

        /// <summary>
        /// 应用重排版。Standard / Tabular 三种风格都在此统一处理。
        /// </summary>
        public static string Apply(string sql, SqlFormatOptions options)
        {
            if (string.IsNullOrEmpty(sql) || options == null)
            {
                return sql;
            }

            // 重排版需要对「单行纯 SQL」做词法重排：先把旧引擎可能残留的软换行压平。
            string flat = SqlPostProcessor.Flatten(sql);

            if (options.Indentation == Indentation.Standard)
            {
                return ApplyStandard(flat, options);
            }

            return ApplyTabular(flat, options);
        }

        // ─────────────────────────── Standard ───────────────────────────

        /// <summary>
        /// Standard 排版：子句关键字独占一行，内容缩进到下一行。
        /// SELECT 列表超 <see cref="SqlFormatOptions.MaxLineWidth"/> 时按逗号续行，
        /// 并对齐到内容列。
        /// </summary>
        private static string ApplyStandard(string sql, SqlFormatOptions options)
        {
            List<ClauseAnchor> anchors = CollectAnchors(sql);

            if (anchors.Count == 0)
            {
                return sql;
            }

            string indent = PrettyLayout.Indent(options, 1);
            int maxWidth = options.MaxLineWidth;

            StringBuilder sb = new StringBuilder(sql.Length + anchors.Count * (indent.Length + 8));

            // 第一个锚点之前的原文（如 WITH … / INSERT 前缀等，罕见），原样输出。
            if (anchors[0].Start > 0)
            {
                sb.Append(TrimEnd(sql.Substring(0, anchors[0].Start)));
                sb.Append('\n');
            }

            for (int i = 0; i < anchors.Count; i++)
            {
                ClauseAnchor a = anchors[i];

                // 除第一个子句外，每个子句关键字独占一行（前面换行）。
                if (i > 0)
                {
                    sb.Append('\n');
                }

                // 本子句关键字独占一行（用原始文本，保留大小写后处理结果）。
                sb.Append(KeywordText(sql, a));

                // 本子句内容 = 关键字内容起点 → 下一锚点起点（或串尾）。
                int contentEnd = i + 1 < anchors.Count ? anchors[i + 1].Start : sql.Length;
                string content = sql.Substring(a.ContentStart, contentEnd - a.ContentStart);
                content = TrimEnd(content);

                if (content.Length == 0)
                {
                    // 无内容（如空 SELECT 列表极少见），跳过缩进。
                    continue;
                }

                // 内容换行缩进。SELECT 列表（第一个锚点）超宽时按逗号续行对齐。
                if (i == 0)
                {
                    sb.Append(IndentSelectList(content, indent, maxWidth));
                }
                else
                {
                    sb.Append('\n');
                    sb.Append(indent);
                    sb.Append(content);
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// 输出 SELECT 列表内容：换行缩进；超宽时按逗号续行，续行对齐到内容列起点。
        /// </summary>
        private static string IndentSelectList(string content, string indent, int maxWidth)
        {
            if (content.Length == 0)
            {
                return string.Empty;
            }

            int indentWidth = PrettyLayout.MeasureWidth(indent);

            // 缩进后整行放得下就不续行。
            if (indentWidth + PrettyLayout.MeasureWidth(content) <= maxWidth)
            {
                return "\n" + indent + content;
            }

            // 超宽：按顶层逗号切分，贪心地尽量填充每行（按显示宽度累加，超宽才换行），
            // 续行对齐到内容列（indent 之后）。
            List<string> parts = SplitTopLevelCommas(content);
            if (parts.Count <= 1)
            {
                // 无逗号可切（单个长表达式），保持原样。
                return "\n" + indent + content;
            }

            StringBuilder sb = new StringBuilder(content.Length + indent.Length * parts.Count + 8);

            // 第一行先写 indent，后续换行时也写 indent；每行累加列宽，超 maxWidth 才换行。
            sb.Append('\n');
            sb.Append(indent);
            int rowWidth = indentWidth;
            bool rowHasContent = false;

            for (int i = 0; i < parts.Count; i++)
            {
                string item = parts[i].Trim();
                int itemWidth = PrettyLayout.MeasureWidth(item);
                // 本项占宽 = 项宽 + (非行首时 ", " 分隔符 2 宽)。
                int added = rowHasContent ? 2 + itemWidth : itemWidth;

                if (rowHasContent && rowWidth + added > maxWidth)
                {
                    // 放不下：换到下一行。上一项末尾补逗号，再换行缩进。
                    sb.Append(',');
                    sb.Append('\n');
                    sb.Append(indent);
                    sb.Append(item);
                    rowWidth = indentWidth + itemWidth;
                    continue;
                }

                if (rowHasContent)
                {
                    sb.Append(", ");
                }
                sb.Append(item);
                rowWidth += added;
                rowHasContent = true;
            }

            return sb.ToString();
        }

        /// <summary>
        /// 按「顶层逗号」（括号深度 0、不在字符串/标识符/注释内）切分内容，每项去掉首尾空白。
        /// </summary>
        private static List<string> SplitTopLevelCommas(string text)
        {
            List<string> parts = new List<string>();
            int depth = 0;
            int segStart = 0;
            int cursor = 0;

            while (cursor < text.Length)
            {
                char c = text[cursor];

                if (c == '\'')
                {
                    cursor = SkipQuoted(text, cursor, '\'');
                    continue;
                }
                if (c == '"')
                {
                    cursor = SkipQuoted(text, cursor, '"');
                    continue;
                }
                if (c == '`')
                {
                    cursor = SkipQuoted(text, cursor, '`');
                    continue;
                }
                if (c == '[')
                {
                    cursor = SkipBracket(text, cursor);
                    continue;
                }
                if (c == '-' && cursor + 1 < text.Length && text[cursor + 1] == '-')
                {
                    cursor = SkipLineComment(text, cursor);
                    continue;
                }
                if (c == '/' && cursor + 1 < text.Length && text[cursor + 1] == '*')
                {
                    cursor = SkipBlockComment(text, cursor);
                    continue;
                }

                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    if (depth > 0)
                    {
                        depth--;
                    }
                }
                else if (c == ',' && depth == 0)
                {
                    parts.Add(text.Substring(segStart, cursor - segStart));
                    segStart = cursor + 1;
                }

                cursor++;
            }

            parts.Add(text.Substring(segStart));
            return parts;
        }

        // ─────────────────────────── Tabular ───────────────────────────

        /// <summary>Tabular 排版：收集顶层子句关键字，统一对齐输出。</summary>
        private static string ApplyTabular(string sql, SqlFormatOptions options)
        {
            bool rightAlign = options.Indentation == Indentation.TabularRight;

            // 第一遍：扫描，收集「顶层子句」信息（关键字文本、位置、内容起止）。
            List<ClauseAnchor> anchors = CollectAnchors(sql);

            if (anchors.Count == 0)
            {
                return sql;
            }

            // 计算同层关键字的最宽显示宽度（用原始文本，宽度与大小写无关）。
            int maxKeywordWidth = 0;
            for (int i = 0; i < anchors.Count; i++)
            {
                int w = PrettyLayout.MeasureWidth(KeywordText(sql, anchors[i]));
                if (w > maxKeywordWidth)
                {
                    maxKeywordWidth = w;
                }
            }

            // 第二遍：输出。每个子句锚点独立成行，关键字按 maxKeywordWidth 对齐。
            StringBuilder sb = new StringBuilder(sql.Length + anchors.Count * 8);
            int cursor = 0;

            for (int i = 0; i < anchors.Count; i++)
            {
                ClauseAnchor a = anchors[i];

                // 输出锚点之前的原文（上一个子句的内容，含其尾随空格）。
                string between = sql.Substring(cursor, a.Start - cursor);

                if (i == 0)
                {
                    // 第一个子句：原样输出其前缀（如 WITH … / INSERT INTO 等）。
                    sb.Append(between);
                }
                else
                {
                    // 后续子句：上一内容末尾去尾随空格，然后换行，再写对齐关键字。
                    sb.Append(TrimEnd(between));
                    sb.Append('\n');
                }

                // 输出关键字（对齐到 maxKeywordWidth，关键字后恒有一个空格分隔内容）。
                sb.Append(AlignKeyword(KeywordText(sql, a), maxKeywordWidth, rightAlign));

                cursor = a.ContentStart;
            }

            // 尾段（最后一个锚点内容之后的部分）。
            string tail = sql.Substring(cursor);
            sb.Append(tail);

            return sb.ToString();
        }

        /// <summary>去掉字符串末尾的空白（用于上一个子句内容在换行前收尾）。</summary>
        private static string TrimEnd(string text)
        {
            int end = text.Length;
            while (end > 0 && IsSpace(text[end - 1]))
            {
                end--;
            }
            return text.Substring(0, end);
        }

        /// <summary>取锚点关键字的原始文本（保留大小写后处理结果）。</summary>
        private static string KeywordText(string sql, ClauseAnchor a)
        {
            return sql.Substring(a.Start, a.KeywordEnd - a.Start);
        }

        /// <summary>对齐关键字到统一宽度：左对齐=补尾部空格，右对齐=补前导空格。关键字后恒有一个空格分隔内容。</summary>
        private static string AlignKeyword(string keyword, int targetWidth, bool rightAlign)
        {
            int width = PrettyLayout.MeasureWidth(keyword);
            int gap = targetWidth - width;
            if (gap <= 0)
            {
                gap = 0;
            }

            if (rightAlign)
            {
                // 右对齐：前导空格补齐，尾随一个空格分隔内容。
                return new string(' ', gap) + keyword + " ";
            }
            return keyword + new string(' ', gap) + " ";
        }

        /// <summary>
        /// 扫描 SQL，收集顶层（括号深度 0）的子句关键字锚点。
        /// </summary>
        private static List<ClauseAnchor> CollectAnchors(string sql)
        {
            List<ClauseAnchor> anchors = new List<ClauseAnchor>();
            int depth = 0;
            int cursor = 0;

            while (cursor < sql.Length)
            {
                char c = sql[cursor];

                // 跳区：字符串 / 标识符 / 注释 / 参数。
                if (c == '\'')
                {
                    cursor = SkipQuoted(sql, cursor, '\'');
                    continue;
                }
                if (c == '"')
                {
                    cursor = SkipQuoted(sql, cursor, '"');
                    continue;
                }
                if (c == '`')
                {
                    cursor = SkipQuoted(sql, cursor, '`');
                    continue;
                }
                if (c == '[')
                {
                    cursor = SkipBracket(sql, cursor);
                    continue;
                }
                if (c == '-' && cursor + 1 < sql.Length && sql[cursor + 1] == '-')
                {
                    cursor = SkipLineComment(sql, cursor);
                    continue;
                }
                if (c == '/' && cursor + 1 < sql.Length && sql[cursor + 1] == '*')
                {
                    cursor = SkipBlockComment(sql, cursor);
                    continue;
                }
                if (c == '@' || c == ':')
                {
                    int next = TryReadName(sql, cursor + 1);
                    if (next > cursor + 1)
                    {
                        cursor = next;
                        continue;
                    }
                }

                // 括号深度追踪。
                if (c == '(')
                {
                    depth++;
                    cursor++;
                    continue;
                }
                if (c == ')')
                {
                    if (depth > 0)
                    {
                        depth--;
                    }
                    cursor++;
                    continue;
                }

                // 顶层标识符：尝试匹配子句关键字。
                if (depth == 0 && IsNameStart(c))
                {
                    int matched = TryMatchClauseKeyword(sql, cursor);
                    if (matched > 0)
                    {
                        // 内容起点 = 关键字之后的第一个非空白字符（供内容列对齐）。
                        int contentStart = matched;
                        while (contentStart < sql.Length && IsSpace(sql[contentStart]))
                        {
                            contentStart++;
                        }

                        anchors.Add(new ClauseAnchor(cursor, matched, contentStart));
                        cursor = matched;
                        continue;
                    }

                    // 普通标识符：跳过整个词。
                    cursor = TryReadName(sql, cursor);
                    continue;
                }

                cursor++;
            }

            return anchors;
        }

        /// <summary>尝试在 <paramref name="start"/> 匹配一个子句关键字（复合词原子化），返回关键字结束位置（不匹配返回 0）。</summary>
        private static int TryMatchClauseKeyword(string sql, int start)
        {
            for (int i = 0; i < ClauseKeywords.Length; i++)
            {
                string candidate = ClauseKeywords[i];
                if (start + candidate.Length > sql.Length)
                {
                    continue;
                }

                if (string.Compare(sql, start, candidate, 0, candidate.Length, StringComparison.OrdinalIgnoreCase) != 0)
                {
                    continue;
                }

                // 边界校验：关键字后必须是非标识符字符（避免 SELECT 误匹配 SELECTED）。
                int after = start + candidate.Length;
                if (after < sql.Length && IsNamePart(sql[after]))
                {
                    continue;
                }

                return after;
            }
            return 0;
        }

        // ─────────────────────────── 跳区（与 KeywordCaseApplier 同规则） ───────────────────────────

        private static int SkipQuoted(string sql, int start, char quote)
        {
            int cursor = start + 1;
            while (cursor < sql.Length)
            {
                if (sql[cursor] == quote)
                {
                    if (cursor + 1 < sql.Length && sql[cursor + 1] == quote)
                    {
                        cursor += 2;
                        continue;
                    }
                    return cursor + 1;
                }
                cursor++;
            }
            return cursor;
        }

        /// <summary>
        /// 跳过方括号标识符 <c>[...]</c>。
        /// <para>
        /// ★ <b><c>]]</c> 是转义</b> —— 与 <c>KeywordCaseApplier.SkipBracket</c> 及
        /// <c>SkipQuoted</c> <b>同一口径</b>（D330）。
        /// 修前不认双写：表名 <c>odd]SELECT]t</c> 渲染成 <c>[odd]]SELECT]t</c> 时，
        /// 本方法在第一个 <c>]</c> 处收尾，把标识符剩下的部分当裸文本处理。
        /// </para>
        /// </summary>
        private static int SkipBracket(string sql, int start)
        {
            int cursor = start + 1;
            while (cursor < sql.Length)
            {
                if (sql[cursor] == ']')
                {
                    if (cursor + 1 < sql.Length && sql[cursor + 1] == ']')
                    {
                        cursor += 2;
                        continue;
                    }

                    return cursor + 1;
                }

                cursor++;
            }

            return cursor;
        }

        private static int SkipLineComment(string sql, int start)
        {
            int cursor = start + 2;
            while (cursor < sql.Length && sql[cursor] != '\n')
            {
                cursor++;
            }
            return cursor < sql.Length ? cursor + 1 : cursor;
        }

        private static int SkipBlockComment(string sql, int start)
        {
            int cursor = start + 2;
            while (cursor < sql.Length)
            {
                if (sql[cursor] == '*' && cursor + 1 < sql.Length && sql[cursor + 1] == '/')
                {
                    return cursor + 2;
                }
                cursor++;
            }
            return cursor;
        }

        private static int TryReadName(string sql, int start)
        {
            if (start >= sql.Length || !IsNameStart(sql[start]))
            {
                return start;
            }
            int end = start;
            while (end < sql.Length && IsNamePart(sql[end]))
            {
                end++;
            }
            return end;
        }

        private static bool IsNameStart(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';
        }

        private static bool IsNamePart(char c)
        {
            return IsNameStart(c) || (c >= '0' && c <= '9');
        }

        private static bool IsSpace(char c)
        {
            return c == ' ' || c == '\t' || c == '\n' || c == '\r';
        }

        /// <summary>一个子句关键字锚点：关键字起止位置、内容起点。</summary>
        private struct ClauseAnchor
        {
            public readonly int Start;
            public readonly int KeywordEnd;
            public readonly int ContentStart;

            public ClauseAnchor(int start, int keywordEnd, int contentStart)
            {
                Start = start;
                KeywordEnd = keywordEnd;
                ContentStart = contentStart;
            }
        }
    }
}
