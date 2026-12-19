using System;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>从 SQL 文本猜语句类别</b>（AOP 事件用）。
    /// <para>
    /// <b>只在调用方没给类别时兜底</b>：经查询链/写入链创建的渲染命令都由调用方显式传入
    /// （编译期强制），这里主要服务裸 SQL（<c>db.Ado.*</c>）与框架内部的 DDL/会话语句。
    /// </para>
    /// <para>
    /// <b>为什么不能全靠猜</b>：<c>WITH … DELETE</c>（数据修改型 CTE）的首个关键字是 <c>WITH</c>，
    /// 猜成 <see cref="SqlStatementKind.Select"/> 就把一次写入报成了查询 ——
    /// 指标看着正常，审计却漏了。所以"写入路径必须显式声明"是硬要求。
    /// </para>
    /// </summary>
    internal static class StatementKindReader
    {
        /// <summary>按首个关键字判定；无法归类返回 <see cref="SqlStatementKind.Raw"/>。</summary>
        internal static SqlStatementKind FromSql(string sql)
        {
            if (string.IsNullOrEmpty(sql))
            {
                return SqlStatementKind.Unknown;
            }

            int index = 0;
            SkipTrivia(sql, ref index);

            int start = index;
            while (index < sql.Length && (char.IsLetter(sql[index]) || sql[index] == '_'))
            {
                index++;
            }

            if (index == start)
            {
                return SqlStatementKind.Raw;
            }

            string word = sql.Substring(start, index - start).ToUpperInvariant();

            switch (word)
            {
                case "SELECT":
                case "WITH":
                    return SqlStatementKind.Select;

                case "INSERT":
                    return SqlStatementKind.Insert;

                case "UPDATE":
                    return SqlStatementKind.Update;

                case "DELETE":
                    return SqlStatementKind.Delete;

                case "MERGE":
                    return SqlStatementKind.Upsert;

                case "TRUNCATE":
                    return SqlStatementKind.Truncate;

                case "CREATE":
                case "DROP":
                case "ALTER":
                case "SET":
                    return SqlStatementKind.Ddl;

                case "EXEC":
                case "EXECUTE":
                case "CALL":
                case "BEGIN":
                case "DECLARE":
                    return SqlStatementKind.Procedure;

                default:
                    return SqlStatementKind.Raw;
            }
        }

        /// <summary>跳过空白与前置注释（<c>--</c> 行注释 / <c>/* */</c> 块注释）。</summary>
        private static void SkipTrivia(string sql, ref int index)
        {
            while (index < sql.Length)
            {
                char c = sql[index];

                if (char.IsWhiteSpace(c))
                {
                    index++;
                    continue;
                }

                if (c == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
                {
                    int end = sql.IndexOf('\n', index);
                    index = end < 0 ? sql.Length : end + 1;
                    continue;
                }

                if (c == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
                {
                    int end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    index = end < 0 ? sql.Length : end + 2;
                    continue;
                }

                return;
            }
        }
    }
}
