using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 「默认值」主题的两条构建期能力门禁（D141）：<c>UPDATE … SET col = DEFAULT</c> 与
    /// <c>INSERT … 全默认行</c>。
    /// <para>
    /// 与 <see cref="TruncateCapabilityGuard"/> 同构：<b>纯判断</b>，只读 <c>Capabilities</c>，
    /// <b>不匹配方言名字符串</b>。否决点放在「拿到 lambda / 调用入口的那一刻」，
    /// 而不是渲染期 —— 用户写错东西时，越早报越便宜，且文案能指名道姓给出路。
    /// </para>
    /// </summary>
    internal static class DefaultValueGuard
    {
        /// <summary>
        /// 校验 <c>SET col = DEFAULT</c> 可用。<b>SQLite 不支持</b>（真库实测语法错）。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="columnName">被赋值的列名（只用于报文）。</param>
        /// <exception cref="NotSupportedException">能力位 <c>SupportsSetDefault = false</c>。</exception>
        internal static void EnsureSetDefaultSupported(IDialect dialect, string columnName)
        {
            if (dialect.Capabilities.SupportsSetDefault)
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 不支持 UPDATE … SET " + columnName + " = DEFAULT"
                + "（能力位 SupportsSetDefault = false）。"
                + "它的 UPDATE 语法里没有 DEFAULT 这个位置，且没有等价改写 ——"
                + "「回到默认值」在 SQLite 上只能由调用方把默认值本身写出来，或者交给触发器。"
                + "三条出路：① 显式传默认值（.Set(o => o." + columnName + ", <默认值>)）；"
                + "② 在表上建 AFTER UPDATE 触发器承担该语义；"
                + "③ 该列改用 NULL 表示「未设置」（.Set(o => o." + columnName + ", (T)null)）。",
                "SET DEFAULT",
                dialect.Name,
                null);
        }

        /// <summary>
        /// 校验 <c>INSERT … VALUES (DEFAULT, …)</c> 的单列默认值可用（D197）。
        /// <para>
        /// 与 <see cref="EnsureSetDefaultSupported"/> 共用 <c>SupportsSetDefault</c>：两者的根因相同 ——
        /// <b>SQLite 的 DML 语法里没有 DEFAULT 这个位置</b>（<c>SET c = DEFAULT</c> 与
        /// <c>VALUES (DEFAULT)</c> 都实测 <c>near "DEFAULT": syntax error</c>），其余四家都支持。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="columnName">列名（只用于报文）。</param>
        internal static void EnsureValuesDefaultSupported(IDialect dialect, string columnName)
        {
            if (dialect.Capabilities.SupportsSetDefault)
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 不支持 INSERT … VALUES (" + columnName + " = DEFAULT)："
                + "它的 VALUES 列表里没有 DEFAULT 这个位置（实测语法错），且没有等价改写。"
                + "最省事的出路：把该属性从 ValuesRaw 的对象里<b>省掉</b> —— 列不进 INSERT 列清单，"
                + "DEFAULT 自然生效，且五家都合法。其余出路：显式传默认值，或让该列用 NULL 表示「未设置」。",
                "INSERT DEFAULT",
                dialect.Name,
                null);
        }

        /// <summary>
        /// 校验「插入一行全默认值」可用，并返回该方言的<b>写法类别</b>。
        /// <para>
        /// <see cref="InsertDefaultValuesForm.None"/> 是 fail-closed 兜底：新方言忘配能力位时在这里
        /// 直接否决，而不是渲染出一条谁也看不懂的 SQL。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <returns>该方言的写法类别（保证不是 <see cref="InsertDefaultValuesForm.None"/>）。</returns>
        /// <exception cref="NotSupportedException">能力位为 <see cref="InsertDefaultValuesForm.None"/>。</exception>
        internal static InsertDefaultValuesForm ResolveInsertDefaultValuesForm(IDialect dialect)
        {
            InsertDefaultValuesForm form = dialect.Capabilities.InsertDefaultValuesForm;
            if (form != InsertDefaultValuesForm.None)
            {
                return form;
            }

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 未声明「插入全默认行」的写法（InsertDefaultValuesForm = None）。"
                + "这是能力位漏配，不是用户用法问题 —— 请到该 provider 的能力表中补上"
                + "（OmitColumns / EmptyParens / EnumerateColumns 之一）。",
                "INSERT DEFAULT VALUES",
                dialect.Name,
                null);
        }
    }
}
