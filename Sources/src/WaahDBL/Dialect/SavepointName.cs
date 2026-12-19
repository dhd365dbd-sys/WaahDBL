using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>保存点名的唯一判据</b>（D304）：必须是<b>未引用标识符</b>，否则构建期否决。
    /// <para>
    /// <b>为什么必须有这道守卫</b>：保存点名是<b>唯一一处由调用方直接提供、又被原样拼进 SQL 文本</b>
    /// 的东西 —— <c>TranslateSavepoint</c> 返回的是 <c>"SAVE TRAN " + name</c> 这样的字符串，
    /// 再由 <c>TransactionState.Execute</c> 整段交给 <c>CreateCommand(sql, null).ExecuteNonQuery()</c>。
    /// 名字里塞 <c>x; DROP TABLE t; --</c> 就是<b>两条语句</b>（SQL Server / PostgreSQL / MySQL / SQLite
    /// 的驱动都允许多语句），而这条命令还跑在<b>事务内、通常是有写权限的账号</b>上。
    /// </para>
    /// <para>
    /// <b>为什么用白名单而不是加引号</b>：
    /// </para>
    /// <list type="bullet">
    /// <item>加引号会<b>改变行为</b>：Oracle 的未引用标识符会被折叠成大写（<c>sp1</c> → <c>SP1</c>），
    /// 而 <c>"sp1"</c> 是一个<b>小写</b>标识符 —— 两者不是同一个名字。本库五个方法只要一致就不会出错，
    /// 但这属于「为一个安全问题顺手改了语义」，且需要五家真库各验一遍。</item>
    /// <item>白名单里的字符（字母 / 数字 / <c>_ $ #</c>）在<b>任何</b>方言的未引用标识符里都合法，
    /// 所以渲染文本<b>一个字都不用改</b> —— 现有行为零变化，风险也只有「合法名被误拒」这一种。</item>
    /// <item>判据是纯文本的，<b>不依赖真库</b>就能验证（这一点在数据库不可达时尤其重要）。</item>
    /// </list>
    /// <para>
    /// <b>长度上限为什么是 30</b>：这是「五家都接受」的最小公共值 ——
    /// Oracle 的未引用标识符是 30 字节、SQL Server 的保存点名上限 32 字符。
    /// 不设上限的话，一个 200 字符的名字会在运行期被某一家拒绝，而报错来自驱动、指不出改法。
    /// </para>
    /// <para>
    /// ★ <b>放在核心层而不是各方言的 <c>TranslateSavepoint</c> 里</b>：那是 5 个方言 × 3 个方法 = 15 处，
    /// 各写一遍必然漂（P-01）。而且判据一旦下放到方言，加一个新方言就会默认没有它。
    /// 六个公开入口（<c>WaahDBLContext</c> 三个 + <c>WaahDBLTransaction</c> 三个）最终都落在这三个方法上
    /// —— <c>Context</c> 的那三个只是转调，故<b>判一次即覆盖全部</b>。
    /// </para>
    /// </summary>
    internal static class SavepointName
    {
        /// <summary>门禁的异常特征标签（测试与文档按它检索）。</summary>
        internal const string Feature = "保存点名称";

        /// <summary>五家都接受的未引用标识符长度上限（Oracle 30 字节 / SQL Server 32 字符）。</summary>
        internal const int MaxLength = 30;

        /// <summary>
        /// 校验保存点名；非法即抛。
        /// <para>
        /// <b>合法的定义</b>：长度 1–30，首字符为 ASCII 字母或下划线，
        /// 其余字符为 ASCII 字母、数字、下划线、<c>$</c>、<c>#</c>。这就是「未引用标识符」。
        /// </para>
        /// </summary>
        /// <param name="name">调用方给的保存点名。</param>
        /// <param name="operation">动作名（拼进报错文案，如「创建保存点」）。</param>
        /// <exception cref="ArgumentNullException"><paramref name="name"/> 为 null 或空串（保持既有契约）。</exception>
        /// <exception cref="NotSupportedException">含标识符不允许的字符，或超长。</exception>
        internal static void RequireValid(string name, string operation)
        {
            // 空值保持原有的 ArgumentNullException —— 这是既有公开契约，不改。
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentNullException("name");
            }

            if (name.Length > MaxLength)
            {
                throw Build(
                    "长度是 " + name.Length + " 个字符，超过上限 " + MaxLength,
                    name,
                    operation,
                    "把名字缩短到 " + MaxLength + " 个字符以内（Oracle 的未引用标识符上限是 30 字节，"
                    + "SQL Server 的保存点名字上限是 32 字符 —— 取两者的较小值，保证五家都能接受）");
            }

            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool legal = i == 0 ? IsStart(c) : IsPart(c);

                if (legal)
                {
                    continue;
                }

                throw Build(
                    "第 " + (i + 1) + " 个字符 " + Describe(c) + " 不是标识符允许的字符",
                    name,
                    operation,
                    "保存点名必须是未引用标识符：字母或下划线开头，其余只能是字母、数字、下划线、$、#。"
                    + "★ 别在这里传用户输入 —— 这个名字会被原样拼进 SQL 文本"
                    + "（\"SAVE TRAN \" + name），含分号或注释符就是一条可执行的注入");
            }
        }

        /// <summary>首字符：ASCII 字母或下划线。</summary>
        private static bool IsStart(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';
        }

        /// <summary>后续字符：首字符的集合 + 数字 + <c>$</c> + <c>#</c>（后者是 Oracle / PG 的合法标识符字符）。</summary>
        private static bool IsPart(char c)
        {
            return IsStart(c) || (c >= '0' && c <= '9') || c == '$' || c == '#';
        }

        /// <summary>把一个字符描述成人能读的形式（控制字符与空白直接给名字，避免报文里出现看不见的字符）。</summary>
        private static string Describe(char c)
        {
            if (c == ' ')
            {
                return "（空格）";
            }

            if (c == '\t')
            {
                return "（制表符）";
            }

            if (c == '\r' || c == '\n')
            {
                return "（换行符）";
            }

            if (char.IsControl(c))
            {
                return "（控制字符 U+" + ((int)c).ToString("X4") + "）";
            }

            return "「" + c + "」";
        }

        /// <summary>拼装报错：模型是「哪个名字、第几个字符、为什么不行、怎么改」。</summary>
        private static NotSupportedException Build(
            string reason, string name, string operation, string fix)
        {
            return new NotSupportedException(
                operation + "的名称「" + name + "」不合法：" + reason + "。"
                + "★ 这个名字会被<b>原样拼进 SQL 文本</b>（各方言渲染成 \"SAVE TRAN \" + name 之类），"
                + "所以含分号 / 引号 / 注释符的名字就是一条可执行的注入 —— 本库拒绝执行这种写入。"
                + "改法：" + fix + "。"
                + "（若确实要用一个不合法的名字，请自己在事务里发 SQL：db.Ado.Execute(\"SAVE TRAN …\")，"
                + "由你负责转义。）",
                Feature,
                null,
                null);
        }
    }
}
