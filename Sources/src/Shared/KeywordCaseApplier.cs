using System;
using System.Collections.Generic;
using System.Text;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// SQL 关键字 / 函数 / 数据类型的大小写后处理（美化输出专用）。
    /// <para>
    /// <b>为什么是"后处理"而非"渲染时注入"</b>：关键字是以大写字符串字面量硬编码在五个渲染器的
    /// 1700 行分派链里（<c>_sql.Append("SELECT ")</c> 之类），逐处包一层转换成本高、易漏。
    /// 后处理在渲染出口对成品 SQL 做一次 token 级改写，逻辑集中在一处、五库统一。
    /// </para>
    /// <para>
    /// <b>铁律</b>：只在 <c>Enabled</c> 的美化出口调用；单行出口（<c>ToRendered()</c>）恒走
    /// 原始大小写，逐字节断言不受影响。本类也不改动 <see cref="RenderedSql.Parameters"/>，
    /// 只改 <see cref="RenderedSql.Sql"/> 的文本形态（语义不变，参数占位原样保留）。
    /// </para>
    /// <para>
    /// <b>不误伤的硬约束</b>（跳区规则刻意只认 SQL 标准，与 <c>RawPlaceholderScanner</c> 一致）：
    /// 单引号字符串（<c>''</c> 双写转义）、双引号标识符、反引号标识符、<c>[]</c> 方括号标识符、
    /// <c>--</c> 行注释、<c>/* */</c> 块注释、参数占位（<c>@p0</c> / <c>:p0</c>）、系统变量（<c>@@x</c>）、
    /// 数字、点号（<c>t.col</c> 的列名部分）——这些区域里的同名文本一律不动。
    /// </para>
    /// </summary>
    internal static class KeywordCaseApplier
    {
        // ─────────────────────────── 关键字白名单 ───────────────────────────
        // 复合关键字（多词）排在单词关键字之前；扫描时用「最长匹配」策略，
        // 保证 INNER JOIN / ORDER BY 等作为原子 token 处理，绝不拆成 inner + join。

        /// <summary>复合关键字（含空格），按长度降序排列，匹配时优先。</summary>
        private static readonly string[] CompositeKeywords =
        {
            "LEFT OUTER JOIN", "RIGHT OUTER JOIN", "FULL OUTER JOIN",
            "INNER JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL JOIN", "CROSS JOIN",
            "GROUP BY", "ORDER BY", "INSERT INTO", "DELETE FROM", "UNION ALL",
            "FOR UPDATE", "NULLS FIRST", "NULLS LAST", "IS NOT NULL", "IS NULL",
            "NOT IN", "NOT LIKE", "NOT BETWEEN", "DISTINCT FROM",
        };

        /// <summary>单词关键字。</summary>
        private static readonly HashSet<string> WordKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "DISTINCT", "FROM", "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL",
            "CROSS", "OUTER", "ON", "AS", "AND", "OR", "NOT", "IN", "BETWEEN", "LIKE", "IS",
            "NULL", "EXISTS", "CASE", "WHEN", "THEN", "ELSE", "END", "UNION", "ALL", "ANY",
            "SOME", "INTERSECT", "EXCEPT", "MINUS", "VALUES", "INSERT", "UPDATE", "SET",
            "DELETE", "LIMIT", "OFFSET", "FETCH", "NEXT", "ROWS", "ONLY", "ASC", "DESC",
            "HAVING", "TOP", "WITH", "RETURNING", "OUTPUT", "INTO", "BY", "FOR", "OF",
            "LOCK", "SHARE", "NOWAIT", "SKIP", "WAIT", "MERGE", "USING", "QUALIFY",
        };

        // ─────────────────────────── 数据类型白名单 ───────────────────────────

        private static readonly HashSet<string> DataTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "INT", "INTEGER", "BIGINT", "SMALLINT", "TINYINT", "MEDIUMINT", "DECIMAL",
            "NUMERIC", "FLOAT", "DOUBLE", "REAL", "MONEY", "SMALLMONEY", "VARCHAR",
            "CHAR", "TEXT", "NVARCHAR", "NCHAR", "NTEXT", "CLOB", "NCLOB", "DATE",
            "DATETIME", "DATETIME2", "DATETIMEOFFSET", "SMALLDATETIME", "TIMESTAMP",
            "TIME", "BOOLEAN", "BOOL", "BIT", "BINARY", "VARBINARY", "BLOB", "IMAGE",
            "NUMBER", "RAW", "LONG", "UUID", "SERIAL", "BIGSERIAL", "JSON", "XML",
        };

        /// <summary>
        /// 应用大小写改写。三个维度全为 <c>Preserve</c> 时直接返回原串（快路径）。
        /// </summary>
        public static string Apply(string sql, SqlFormatOptions options)
        {
            if (string.IsNullOrEmpty(sql) || options == null)
            {
                return sql;
            }

            bool kw = options.KeywordCase != KeywordCase.Preserve;
            bool fn = options.FunctionCase != FunctionCase.Preserve;
            bool dt = options.DataTypeCase != DataTypeCase.Preserve;

            if (!kw && !fn && !dt)
            {
                return sql;
            }

            StringBuilder sb = new StringBuilder(sql.Length + 16);
            int cursor = 0;

            while (cursor < sql.Length)
            {
                char c = sql[cursor];

                // 单引号字符串：原样跳过（含 '' 转义）。
                if (c == '\'')
                {
                    int next = SkipQuoted(sql, cursor, '\'');
                    sb.Append(sql, cursor, next - cursor);
                    cursor = next;
                    continue;
                }

                // 双引号标识符。
                if (c == '"')
                {
                    int next = SkipQuoted(sql, cursor, '"');
                    sb.Append(sql, cursor, next - cursor);
                    cursor = next;
                    continue;
                }

                // 反引号标识符。
                if (c == '`')
                {
                    int next = SkipQuoted(sql, cursor, '`');
                    sb.Append(sql, cursor, next - cursor);
                    cursor = next;
                    continue;
                }

                // 方括号标识符（SQL Server / MySQL 部分方言）。
                if (c == '[')
                {
                    int next = SkipBracket(sql, cursor);
                    sb.Append(sql, cursor, next - cursor);
                    cursor = next;
                    continue;
                }

                // 行注释。
                if (c == '-' && cursor + 1 < sql.Length && sql[cursor + 1] == '-')
                {
                    int next = SkipLineComment(sql, cursor);
                    sb.Append(sql, cursor, next - cursor);
                    cursor = next;
                    continue;
                }

                // 块注释。
                if (c == '/' && cursor + 1 < sql.Length && sql[cursor + 1] == '*')
                {
                    int next = SkipBlockComment(sql, cursor);
                    sb.Append(sql, cursor, next - cursor);
                    cursor = next;
                    continue;
                }

                // 参数占位 @p0 / :p0（含 @@系统变量）：整体跳过。
                if (c == '@' || c == ':')
                {
                    if (c == '@' && cursor + 1 < sql.Length && sql[cursor + 1] == '@')
                    {
                        sb.Append("@@");
                        cursor += 2;
                        continue;
                    }

                    int next = TryReadName(sql, cursor + 1);
                    if (next > cursor + 1)
                    {
                        sb.Append(sql, cursor, next - cursor);
                        cursor = next;
                        continue;
                    }
                }

                // 标识符起始：读一个词，判断是否关键字/函数/类型并改写。
                if (IsNameStart(c))
                {
                    cursor = ProcessWord(sql, cursor, sb, options, kw, fn, dt);
                    continue;
                }

                // 其它字符（数字、标点、空格、点号等）：原样。
                sb.Append(c);
                cursor++;
            }

            return sb.ToString();
        }

        /// <summary>
        /// 处理一个裸标识符：最长匹配复合关键字 → 单词关键字 → 函数 → 类型，否则原样。
        /// 返回新的游标位置。
        /// </summary>
        private static int ProcessWord(
            string sql,
            int start,
            StringBuilder sb,
            SqlFormatOptions options,
            bool kw,
            bool fn,
            bool dt)
        {
            string word = ReadWord(sql, start);
            int afterWord = start + word.Length;

            // ── 复合关键字（最长匹配，多词原子化）──
            if (kw)
            {
                for (int i = 0; i < CompositeKeywords.Length; i++)
                {
                    string composite = CompositeKeywords[i];
                    if (!word.Equals(composite.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (MatchComposite(sql, start, composite))
                    {
                        sb.Append(ApplyCase(composite, options.KeywordCase));
                        return start + composite.Length;
                    }
                }
            }

            // ── 单词关键字 ──
            if (kw && WordKeywords.Contains(word))
            {
                sb.Append(ApplyCase(word, options.KeywordCase));
                return afterWord;
            }

            // ── 数据类型：仅 CAST(x AS type) / CONVERT(type, x) 上下文 ──
            if (dt && DataTypes.Contains(word))
            {
                // 前文是 "AS "（CAST(x AS type)）→ 类型。
                if (IsAfterAs(sql, start))
                {
                    sb.Append(ApplyCase(word, options.DataTypeCase));
                    return afterWord;
                }

                // 前文是 "CONVERT(" → 类型（CONVERT(type, expr)）。
                if (IsAfterConvertParen(sql, start))
                {
                    sb.Append(ApplyCase(word, options.DataTypeCase));
                    return afterWord;
                }
            }

            // ── 函数：词后紧跟 "("（跳过空白），且不在关键字白名单里 ──
            if (fn && IsFollowedByParen(sql, afterWord) && !WordKeywords.Contains(word))
            {
                sb.Append(ApplyCase(word, options.FunctionCase));
                return afterWord;
            }

            // 兜底：普通标识符（列名、别名、表名等），原样。
            sb.Append(word);
            return afterWord;
        }

        /// <summary>判断 <paramref name="start"/> 处的单词是否与复合关键字整体匹配（大小写不敏感）。</summary>
        private static bool MatchComposite(string sql, int start, string composite)
        {
            if (start + composite.Length > sql.Length)
            {
                return false;
            }

            return string.Compare(sql, start, composite, 0, composite.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        /// <summary>判断词后（跳过空白）是否紧跟左括号（识别函数调用）。</summary>
        private static bool IsFollowedByParen(string sql, int afterWord)
        {
            int cursor = afterWord;
            while (cursor < sql.Length && (sql[cursor] == ' ' || sql[cursor] == '\t' || sql[cursor] == '\n' || sql[cursor] == '\r'))
            {
                cursor++;
            }

            return cursor < sql.Length && sql[cursor] == '(';
        }

        /// <summary>判断前文（跳过空白）是否为 "AS"（识别 CAST(x AS type) 与别名后的类型）。</summary>
        private static bool IsAfterAs(string sql, int start)
        {
            int cursor = start - 1;
            cursor = SkipBackWhitespace(sql, cursor);
            int wordStart = cursor;
            while (wordStart >= 0 && IsNamePart(sql[wordStart]))
            {
                wordStart--;
            }
            wordStart++;

            if (wordStart > cursor)
            {
                return false;
            }

            string prev = sql.Substring(wordStart, cursor - wordStart + 1);
            return string.Equals(prev, "AS", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>判断前文（跳过空白）是否为 "CONVERT("。</summary>
        private static bool IsAfterConvertParen(string sql, int start)
        {
            int cursor = start - 1;
            cursor = SkipBackWhitespace(sql, cursor);
            if (cursor < 0 || sql[cursor] != '(')
            {
                return false;
            }

            cursor = SkipBackWhitespace(sql, cursor - 1);
            int wordStart = cursor;
            while (wordStart >= 0 && IsNamePart(sql[wordStart]))
            {
                wordStart--;
            }
            wordStart++;

            if (wordStart > cursor)
            {
                return false;
            }

            string prev = sql.Substring(wordStart, cursor - wordStart + 1);
            return string.Equals(prev, "CONVERT", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>跳过一段引号区（含未闭合到结尾），返回区后游标。</summary>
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
        /// ★ <b><c>]]</c> 是转义</b>（SQL Server 的 <c>QUOTENAME</c> 与
        /// <c>SqlServerDialect.QuoteIdentifier</c> 都把 <c>]</c> 写成 <c>]]</c>）——
        /// 与同目录的 <see cref="SkipQuoted"/> <b>同一口径</b>。
        /// </para>
        /// <para>
        /// 修前这里不认双写，注释还写着「无转义支持，SQL Server 不转义 ]」，与事实相反（P-09）：
        /// 表名 <c>odd]SELECT]t</c> 渲染成 <c>[odd]]SELECT]t</c>，本方法在第一个 <c>]</c> 处收尾，
        /// 于是 <c>SELECT</c> 落到裸文本区、被关键字改写器改成小写 —— 美化产物畸形。
        /// （执行结果不受影响：SQL Server 标识符默认大小写不敏感。所以这是「输出难看」不是「数据错值」。）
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
                        // 双写即转义：跳过这一对，继续找真正的收尾 `]`。
                        cursor += 2;
                        continue;
                    }

                    return cursor + 1;
                }

                cursor++;
            }

            return cursor;
        }

        /// <summary>跳过 <c>--</c> 到行尾（含行尾符）。</summary>
        private static int SkipLineComment(string sql, int start)
        {
            int cursor = start + 2;
            while (cursor < sql.Length && sql[cursor] != '\n')
            {
                cursor++;
            }
            return cursor < sql.Length ? cursor + 1 : cursor;
        }

        /// <summary>跳过 <c>/* */</c>（不支持嵌套）。</summary>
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

        /// <summary>从 <paramref name="start"/> 读一个 <c>[A-Za-z_][A-Za-z0-9_]*</c>，返回词后游标（读不出则返回 start）。</summary>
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

        /// <summary>读 <paramref name="start"/> 处的完整标识符词。</summary>
        private static string ReadWord(string sql, int start)
        {
            int end = start;
            while (end < sql.Length && IsNamePart(sql[end]))
            {
                end++;
            }
            return sql.Substring(start, end - start);
        }

        /// <summary>从 <paramref name="cursor"/> 向前跳过空白，返回新的游标。</summary>
        private static int SkipBackWhitespace(string sql, int cursor)
        {
            while (cursor >= 0 && (sql[cursor] == ' ' || sql[cursor] == '\t' || sql[cursor] == '\n' || sql[cursor] == '\r'))
            {
                cursor--;
            }
            return cursor;
        }

        private static bool IsNameStart(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';
        }

        private static bool IsNamePart(char c)
        {
            return IsNameStart(c) || (c >= '0' && c <= '9');
        }

        /// <summary>按目标大小写转换一段关键字/函数/类型文本（可能含空格，多词时逐词转）。</summary>
        private static string ApplyCase(string text, KeywordCase kase)
        {
            if (kase == KeywordCase.Upper)
            {
                return text.ToUpperInvariant();
            }
            if (kase == KeywordCase.Lower)
            {
                return text.ToLowerInvariant();
            }
            return text;
        }

        private static string ApplyCase(string text, FunctionCase kase)
        {
            if (kase == FunctionCase.Upper)
            {
                return text.ToUpperInvariant();
            }
            if (kase == FunctionCase.Lower)
            {
                return text.ToLowerInvariant();
            }
            return text;
        }

        private static string ApplyCase(string text, DataTypeCase kase)
        {
            if (kase == DataTypeCase.Upper)
            {
                return text.ToUpperInvariant();
            }
            if (kase == DataTypeCase.Lower)
            {
                return text.ToLowerInvariant();
            }
            return text;
        }
    }
}
