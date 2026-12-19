using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 把一个<b>编译期字符串常量</b>写成 SQL 字面量（含转义）。
    /// <para>
    /// <b>为什么需要它</b>：本库一般把字符串值走参数化（<c>ParameterSpec</c>），
    /// 但有一类位置<b>必须内联字面量</b> —— 典型是 MySQL 的 <c>GROUP_CONCAT … SEPARATOR s</c>：
    /// 它的语法只接受字符串字面量。分隔符在构建期已是常量（翻译器守卫），
    /// 故内联为字面量是安全且无注入面的。
    /// </para>
    /// <para>
    /// <b>为什么放 <c>src/Shared/</c></b>：五家渲染器各在自己的程序集里，
    /// 而转义规则要一处维护（复制五份必然漂移）。与 <see cref="SqlWriter"/> /
    /// <see cref="OrderByNullsWriter"/> 同款「源码一份、编译进各 provider」。
    /// </para>
    /// <para>
    /// <b>转义规则</b>：
    /// <list type="bullet">
    /// <item>单引号 <c>'</c> → <c>''</c>：五家一致（SQL 标准），必转。</item>
    /// <item>反斜杠 <c>\</c> → <c>\\</c>：<b>只有 MySQL 需要</b>（其默认字符串字面量把 <c>\</c> 当转义引导符，
    /// 除非开了 <c>NO_BACKSLASH_ESCAPES</c>）。PostgreSQL（<c>standard_conforming_strings = on</c> 默认）、
    /// SQL Server、Oracle、SQLite 都按字面量处理反斜杠 ⇒ <b>不转</b>，
    /// 否则会把「一个反斜杠」变成「两个」。这又是一处「同一份链换方言写法会变」。</item>
    /// </list>
    /// </para>
    /// </summary>
    internal static class SqlStringLiteral
    {
        /// <summary>写一个字面量（按 SQL 标准转义单引号；不转反斜杠）。</summary>
        public static void Append(SqlWriter sql, string value)
        {
            Append(sql, value, false);
        }

        /// <summary>
        /// 写一个字面量。
        /// </summary>
        /// <param name="sql">目标缓冲。</param>
        /// <param name="value">字符串值（null 会被写成 <c>''</c>；调用方通常已禁止 null）。</param>
        /// <param name="escapeBackslash">是否把 <c>\</c> 双写（MySQL 专用）。</param>
        public static void Append(SqlWriter sql, string value, bool escapeBackslash)
        {
            if (sql == null)
            {
                throw new ArgumentNullException("sql");
            }

            sql.Append('\'');

            if (value != null)
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];

                    if (c == '\'')
                    {
                        sql.Append("''");
                    }
                    else if (c == '\\' && escapeBackslash)
                    {
                        sql.Append("\\\\");
                    }
                    else
                    {
                        sql.Append(c);
                    }
                }
            }

            sql.Append('\'');
        }
    }
}
