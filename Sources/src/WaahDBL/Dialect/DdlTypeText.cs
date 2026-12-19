using System.Text;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 类型文本的方言中立归一（D366）：小写、去空白、去标识符引号。
    /// <para>
    /// 只做这些<b>不改变语义</b>的动作；别名映射（<c>varchar</c> ↔ <c>character varying</c>）
    /// 与默认精度（<c>datetime2</c> ↔ <c>datetime2(7)</c>）由各 provider 的
    /// <see cref="IDdlColumnTypeDialect"/> 决定。
    /// </para>
    /// </summary>
    public static class DdlTypeText
    {
        /// <summary>归一：小写、去掉所有空白与反引号 / 双引号 / 方括号。</summary>
        /// <param name="type">原始类型文本。</param>
        /// <returns>归一后的文本；null / 空串返回空串。</returns>
        public static string Normalize(string type)
        {
            if (string.IsNullOrEmpty(type))
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(type.Length);
            for (int i = 0; i < type.Length; i++)
            {
                char c = type[i];
                if (char.IsWhiteSpace(c) || c == '`' || c == '"' || c == '[' || c == ']')
                {
                    continue;
                }

                sb.Append(char.ToLowerInvariant(c));
            }

            return sb.ToString();
        }

        /// <summary>取括号前的基础类型名（已归一）。</summary>
        /// <param name="type">原始类型文本。</param>
        /// <returns>如 <c>nvarchar</c> / <c>number</c> / <c>doubleprecision</c>。</returns>
        public static string BaseName(string type)
        {
            string normalized = Normalize(type);
            int index = normalized.IndexOf('(');
            return index < 0 ? normalized : normalized.Substring(0, index);
        }

        /// <summary>取括号内的参数文本（已归一）；没有括号返回 null。</summary>
        /// <param name="type">原始类型文本。</param>
        /// <returns>如 <c>18,6</c> / <c>50</c>；无参数返回 null。</returns>
        public static string Arguments(string type)
        {
            string normalized = Normalize(type);
            int open = normalized.IndexOf('(');
            if (open < 0)
            {
                return null;
            }

            int close = normalized.LastIndexOf(')');
            if (close <= open)
            {
                return null;
            }

            return normalized.Substring(open + 1, close - open - 1);
        }
    }
}
