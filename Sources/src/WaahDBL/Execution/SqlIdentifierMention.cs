using System;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>判断一段 SQL 里是否「以标识符形式」出现了某个名字</b>（P38）。
    /// <para>
    /// <b>为什么要有它</b>：路由需要知道「这条语句碰没碰临时表」，而临时表只存在于
    /// 创建它的那条连接上 —— 碰到就必须走主库。<c>requirePrimary</c> 这个标志靠各个 builder
    /// 自己往 <c>CreateCommand</c> 带，带的地方 19 处、漏的地方 4 处（<c>Any()</c>、
    /// 流式读、派生表内层、CTE 体内）。**逐个补标志位就是错的**：下次新增一条渲染出口
    /// 又会漏一处，而漏的后果是「静默路由到副本」（MySQL 撞名时甚至读到别的会话的数据）。
    /// </para>
    /// <para>
    /// 所以改成在<b>唯一执行收口</b>（<c>WaahDBLContext.CreateCommand</c>）按<b>文本</b>判定：
    /// 凡是引用临时表的语句，其表名一定出现在渲染产物里 —— 无论它是顶层 FROM、JOIN 右表、
    /// 派生表、WHERE 子查询还是 CTE 体内。
    /// </para>
    /// <para>
    /// <b>方向性</b>（重要）：
    /// <list type="bullet">
    /// <item><b>误判为「有」</b> ⇒ 走主库 —— 结果正确、可能少用一次副本。可接受。</item>
    /// <item><b>误判为「没有」</b> ⇒ 走副本 —— 临时表不存在，报错；MySQL 撞名时<b>静默错数据</b>。
    /// 不可接受。</item>
    /// </list>
    /// 因此这里的匹配刻意<b>偏宽</b>：忽略大小写、把引号（<c>"</c> <c>[</c> <c>]</c> <c>`</c>）
    /// 当作边界，只在「标识符字符」上做边界判定。
    /// </para>
    /// </summary>
    internal static class SqlIdentifierMention
    {
        /// <summary>标识符里可能出现的字符（字母 / 数字 / <c>_</c> / <c>$</c> / <c>#</c>）。</summary>
        private static bool IsIdentifierChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '#';
        }

        /// <summary>
        /// <paramref name="identifier"/> 是否在 <paramref name="sql"/> 里<b>作为一个完整标识符</b>出现。
        /// <para>
        /// 判定：命中位置的两侧都不能是标识符字符。于是
        /// <c>t</c> 不会命中 <c>t_order</c>；<c>#tmp_1</c> 能命中 <c>[#tmp_1]</c> 与
        /// <c>dbo.#tmp_1</c>，也能命中 <c>"tmp_1"</c>（引号不是标识符字符）。
        /// </para>
        /// </summary>
        /// <param name="sql">已渲染的 SQL 文本。</param>
        /// <param name="identifier">要查找的名字（临时表的映射后表名）。</param>
        /// <returns>是否出现。</returns>
        public static bool Appears(string sql, string identifier)
        {
            if (string.IsNullOrEmpty(sql) || string.IsNullOrEmpty(identifier))
            {
                return false;
            }

            int from = 0;

            while (from <= sql.Length - identifier.Length)
            {
                int index = sql.IndexOf(identifier, from, StringComparison.OrdinalIgnoreCase);

                if (index < 0)
                {
                    return false;
                }

                bool leftOk = index == 0 || !IsIdentifierChar(sql[index - 1]);
                int after = index + identifier.Length;
                bool rightOk = after >= sql.Length || !IsIdentifierChar(sql[after]);

                if (leftOk && rightOk)
                {
                    return true;
                }

                // 命中的是更长标识符的一部分（如 t 之于 t_order）：从下一个字符继续找。
                from = index + 1;
            }

            return false;
        }
    }
}
