using System.Collections.Generic;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 片段里一处 <c>@名字</c> 命中（P80）。
    /// </summary>
    internal sealed class RawPlaceholderHit
    {
        internal RawPlaceholderHit(string name, bool insideLiteral)
        {
            Name = name;
            InsideLiteral = insideLiteral;
        }

        /// <summary>命中到的名字（不含 <c>@</c>）。</summary>
        internal string Name { get; private set; }

        /// <summary>
        /// 该命中是否落在<b>字符串/标识符引号或注释区</b>内。
        /// <para>
        /// 区内 = <b>不是参数占位</b>（要么是字面量内容，要么是注释文字）。
        /// 渲染期的替换是朴素的 <c>string.Replace</c>（看不见上下文），所以「区内出现与载体同名的
        /// <c>@名字</c>」必须由构建期守卫拦下，否则 Oracle 这类前缀不同的方言会把它静默改写。
        /// </para>
        /// </summary>
        internal bool InsideLiteral { get; private set; }
    }

    /// <summary>
    /// <c>Sql.Raw</c> 片段里的 <c>@名字</c> 扫描器（P80）。
    /// <para>
    /// <b>它只服务「核对」，不服务「提取」</b>：参数名一律由载体（<c>Sql.Param</c>）给出，
    /// 从不由扫描器去猜 —— 猜名字在下面两种形态上<b>原理上不可解</b>（不是实现问题，是信息不足）：
    /// </para>
    /// <list type="bullet">
    /// <item><c>SELECT @a := 1</c> —— <c>@a</c> 在 MySQL 既是参数写法、又是用户变量写法，同名同形；</item>
    /// <item><c>'a\'b @x'</c> —— 反斜杠是不是转义符<b>因方言而异</b>（MySQL 下 <c>@x</c> 在串内，
    /// SQL Server 下 <c>@x</c> 在串外），同一片段两家结论相反。</item>
    /// </list>
    /// <para>
    /// 扫描器<b>不试图解决</b>这两格；它只负责：① 认出「不在引号/注释区里」的名字（用于双向核对）；
    /// ② 标出「在区里」的名字（用于拦掉会被朴素替换误伤的写法）。两格不可解形态的出路是
    /// <b>不登记同名载体</b>（写成纯文本片段），代价可见、不静默。
    /// </para>
    /// <para>
    /// <b>跳区规则</b>（刻意只认 SQL 标准，不认方言专有转义）：
    /// 单引号串（<c>''</c> 双写转义）、双引号标识符（<c>""</c> 双写转义）、反引号标识符（<c>``</c> 双写转义）、
    /// <c>--</c> 行注释、<c>/* */</c> 块注释。<c>@@变量</c> 一律跳过（系统变量，不是参数）。
    /// </para>
    /// </summary>
    internal static class RawPlaceholderScanner
    {
        /// <summary>
        /// 扫出片段里所有 <c>@名字</c> 命中，按出现顺序返回。
        /// </summary>
        /// <param name="sql">片段文本，可为 null / 空。</param>
        internal static List<RawPlaceholderHit> Scan(string sql)
        {
            List<RawPlaceholderHit> hits = new List<RawPlaceholderHit>();
            if (string.IsNullOrEmpty(sql))
            {
                return hits;
            }

            int cursor = 0;
            while (cursor < sql.Length)
            {
                char c = sql[cursor];

                if (c == '\'' || c == '"' || c == '`')
                {
                    cursor = SkipQuoted(sql, cursor, c, hits);
                    continue;
                }

                if (c == '-' && cursor + 1 < sql.Length && sql[cursor + 1] == '-')
                {
                    cursor = SkipLineComment(sql, cursor, hits);
                    continue;
                }

                if (c == '/' && cursor + 1 < sql.Length && sql[cursor + 1] == '*')
                {
                    cursor = SkipBlockComment(sql, cursor, hits);
                    continue;
                }

                if (c == '@')
                {
                    // @@系统变量（@@version / @@ROWCOUNT）：整体跳过，它不是参数占位。
                    if (cursor + 1 < sql.Length && sql[cursor + 1] == '@')
                    {
                        cursor += 2;
                        continue;
                    }

                    string name;
                    int next = TryReadName(sql, cursor + 1, out name);
                    if (next > cursor + 1)
                    {
                        hits.Add(new RawPlaceholderHit(name, false));
                        cursor = next;
                        continue;
                    }
                }

                cursor++;
            }

            return hits;
        }

        /// <summary>
        /// 从 <paramref name="start"/> 起读一个 <c>[A-Za-z_][A-Za-z0-9_]*</c>。
        /// 读不出名字时返回 <paramref name="start"/>（调用方据此判断「不是命中」）。
        /// </summary>
        private static int TryReadName(string sql, int start, out string name)
        {
            name = null;
            if (start >= sql.Length || !IsNameStart(sql[start]))
            {
                return start;
            }

            int end = start;
            while (end < sql.Length && IsNamePart(sql[end]))
            {
                end++;
            }

            name = sql.Substring(start, end - start);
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

        /// <summary>跳过一段引号区（含未闭合到结尾的情况），区内的 <c>@名字</c> 记为 <c>InsideLiteral</c>。</summary>
        private static int SkipQuoted(string sql, int start, char quote, List<RawPlaceholderHit> hits)
        {
            int cursor = start + 1;
            while (cursor < sql.Length)
            {
                char c = sql[cursor];

                if (c == quote)
                {
                    // 双写 = 转义（SQL 标准：'' / "" / ``）；不认方言专有的反斜杠转义。
                    if (cursor + 1 < sql.Length && sql[cursor + 1] == quote)
                    {
                        cursor += 2;
                        continue;
                    }

                    return cursor + 1;
                }

                if (c == '@' && !(cursor + 1 < sql.Length && sql[cursor + 1] == '@'))
                {
                    string name;
                    int next = TryReadName(sql, cursor + 1, out name);
                    if (next > cursor + 1)
                    {
                        hits.Add(new RawPlaceholderHit(name, true));
                        cursor = next;
                        continue;
                    }
                }

                cursor++;
            }

            return cursor;
        }

        /// <summary>跳过 <c>--</c> 到行尾（含行尾符）。</summary>
        private static int SkipLineComment(string sql, int start, List<RawPlaceholderHit> hits)
        {
            int cursor = start + 2;
            while (cursor < sql.Length)
            {
                char c = sql[cursor];
                if (c == '\n')
                {
                    return cursor + 1;
                }

                if (c == '@' && !(cursor + 1 < sql.Length && sql[cursor + 1] == '@'))
                {
                    string name;
                    int next = TryReadName(sql, cursor + 1, out name);
                    if (next > cursor + 1)
                    {
                        hits.Add(new RawPlaceholderHit(name, true));
                        cursor = next;
                        continue;
                    }
                }

                cursor++;
            }

            return cursor;
        }

        /// <summary>跳过 <c>/* */</c>（不支持嵌套，与三家的共同行为一致）。</summary>
        private static int SkipBlockComment(string sql, int start, List<RawPlaceholderHit> hits)
        {
            int cursor = start + 2;
            while (cursor < sql.Length)
            {
                if (sql[cursor] == '*' && cursor + 1 < sql.Length && sql[cursor + 1] == '/')
                {
                    return cursor + 2;
                }

                char c = sql[cursor];
                if (c == '@' && !(cursor + 1 < sql.Length && sql[cursor + 1] == '@'))
                {
                    string name;
                    int next = TryReadName(sql, cursor + 1, out name);
                    if (next > cursor + 1)
                    {
                        hits.Add(new RawPlaceholderHit(name, true));
                        cursor = next;
                        continue;
                    }
                }

                cursor++;
            }

            return cursor;
        }
    }
}
