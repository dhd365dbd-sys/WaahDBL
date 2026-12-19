using System;
using WaahDBL.Dialect;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// <b>空字符串值位门禁</b>（D202）：方言没有「空字符串」这个概念时，
    /// 查询表达式里出现的 <c>""</c> <b>在构建期否决</b>，不让它静默变成 <c>NULL</c>。
    /// <para>
    /// <b>与 D186 的分工</b>：<see cref="EmptyStringComparisonGuard"/> 管<b>比较</b>
    /// （<c>x.S == ""</c> 恒不匹配）；本类管<b>值位</b>（投影、函数实参、<c>CASE</c> 分支、
    /// <c>VALUES</c> 值行）。两者都是「构建期否决 + 给出路」，只是拦的位置不同。
    /// </para>
    /// <para>
    /// <b>真库实测（2026-11-09，Oracle）</b>：
    /// </para>
    /// <list type="bullet">
    /// <item><c>SELECT '' FROM t</c> → <c>NULL</c>（C# 期望 <c>""</c>）；</item>
    /// <item><c>COALESCE(x, '')</c> → 兜底<b>失效</b>，<c>COALESCE(NULL, '')</c> 仍是 <c>NULL</c>；</item>
    /// <item><c>LENGTH('')</c> → <c>NULL</c>（C# 期望 <c>0</c>）；</item>
    /// <item><c>CASE WHEN … THEN '' ELSE 'x' END</c> → <c>NULL</c>（C# 期望 <c>""</c>）；</item>
    /// <item><c>x.Name || ''</c> → <c>"abc"</c>（<b>幂等</b> —— Oracle 的 <c>||</c> 把 NULL 当空串）。</item>
    /// </list>
    /// <para>
    /// 最后一条决定了本门禁<b>必须放行字符串拼接</b>：<c>x.S + ""</c> /
    /// <c>Sql.Func.Concat(x.S, "")</c> 在 Oracle 上等价于 <c>x.S</c>，
    /// 拦它属于过度限制（而且它在其余四家也正常）。
    /// 调用方通过 <c>SqlExpressionTranslator</c> 的 <c>_insideStringConcat</c> 标志区分。
    /// </para>
    /// <para>
    /// <b>为什么否决而不是把 <c>""</c> 改写成 <c>NULL</c></b>：那等于替用户决定「空串就是没有值」，
    /// 而这正是 Oracle 与其余四家的语义分歧所在 —— 让分歧在构建期暴露，比让它变成
    /// 「同一份代码换库就少一个分支」的静默错值好。
    /// </para>
    /// </summary>
    internal static class EmptyStringValueGuard
    {
        /// <summary>门禁的异常特征标签。</summary>
        private const string Feature = "空字符串值";

        /// <summary>
        /// IN 列表专用的特征标签（B31 / D314）。
        /// <para>
        /// 为什么不复用 <see cref="Feature"/>：两者的<b>失效机制</b>不同 ——
        /// 值位是「这个值变成 NULL」，IN 列表是「整个谓词被 UNKNOWN 传染」，
        /// 而后者在<b>否定形式</b>下会把整表过滤成 0 行。文案必须说清这一点。
        /// </para>
        /// </summary>
        private const string InListFeature = "IN 列表空串";

        /// <summary>
        /// 校验一个即将参数化的值：方言不支持空串且值是 <c>""</c> 时抛。
        /// <para>
        /// 与 <see cref="EmptyStringComparisonGuard"/> 同口径：<b>方法调用不求值</b>
        /// （<c>x.S == GetKeyword()</c> 不会在这里被偷偷调用一次），
        /// 只有「构建期就能确定是空串」的形态才拦。
        /// </para>
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <param name="dialectName">方言名（拼进报错文案）。</param>
        /// <param name="value">即将参数化的值。</param>
        internal static void Require(IDialect dialect, string dialectName, object value)
        {
            if (dialect == null || dialect.Capabilities == null || dialect.Capabilities.SupportsEmptyString)
            {
                return;
            }

            string text = value as string;
            if (text == null || text.Length != 0)
            {
                return;
            }

            throw new NotSupportedException(
                dialectName + " 没有「空字符串」这个概念：'' 就是 NULL。"
                + "所以查询表达式里的 \"\" 发到 " + dialectName + " 会变成 NULL，而不是空串 —— "
                + "投影出来是 NULL、COALESCE(x, '') 的兜底失效（仍得 NULL）、LENGTH('') 得 NULL 而不是 0、"
                + "CASE 的 THEN '' 分支同样变 NULL。这些都是「看着有值、实际没有」。"
                + "三条出路：① 想要「没有值」就直接写 null；"
                + "② 需要一个占位内容时给非空值（如 \" \" 或 \"N/A\"），不要指望空串；"
                + "③ 跨库代码把两种意图写成显式分支（x.Col == null ? … : …）。"
                + "（字符串拼接 x.Col + \"\" 不受影响，这里放行。）",
                Feature,
                dialectName,
                null);
        }

        /// <summary>
        /// 校验 <b>IN 列表里的一个元素</b>（B31 / D314）。
        /// <para>
        /// <b>为什么单开一条判据</b>：IN 列表的元素也是「值位」，但它的失效方式与
        /// <see cref="Require"/> 完全不同 —— 它不改变某一列的取值，而是<b>毒化整个谓词</b>：
        /// Oracle 的 <c>col IN (NULL, 'A')</c> 对 <c>col='B'</c> 得 UNKNOWN，
        /// 于是 <c>NOT (col IN (NULL,'A'))</c> 对每一行都得 UNKNOWN ⇒ <b>整表 0 行</b>。
        /// </para>
        /// <para>
        /// ★ 更坏的一点：<b>正面形式侥幸正确</b>（UNKNOWN OR TRUE = TRUE），
        /// 只有否定形式错 —— 同一份代码正着写对、反着写错，比彻底错更难发现。
        /// 而 <c>!list.Contains(x.Col)</c> / <c>NOT IN</c> 恰恰是「排除名单」的典型业务写法。
        /// </para>
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <param name="dialectName">方言名（拼进报错文案）。</param>
        /// <param name="value">IN 列表里的一个元素。</param>
        internal static void RequireInList(IDialect dialect, string dialectName, object value)
        {
            if (dialect == null || dialect.Capabilities == null || dialect.Capabilities.SupportsEmptyString)
            {
                return;
            }

            string text = value as string;
            if (text == null || text.Length != 0)
            {
                return;
            }

            throw new NotSupportedException(
                dialectName + " 没有「空字符串」这个概念：IN 列表里的 '' 就是 NULL，"
                + "而它会<b>毒化整个谓词</b> —— col IN (NULL, 'A') 对 col='B' 得 UNKNOWN，"
                + "于是 NOT (col IN (…)) 对每一行都得 UNKNOWN ⇒ <b>整表被过滤成 0 行，且不报错</b>。"
                + "正面形式（col IN (…)）侥幸还对不对，只有否定形式全错 ——"
                + "同一份代码正着写对、反着写错，比彻底错更难发现。"
                + "三条出路：① 想表达「不在名单里」时，先把空串从集合里去掉"
                + "（`list.Where(x => x != \"\")`），空值另用 `col == null` 判；"
                + "② 业务上必须区分「空串」与「未填」时改用哨兵值（如 \"-\"）；"
                + "③ 跨库代码在构造集合时就归一：`list.Select(x => x == \"\" ? null : x)`。",
                InListFeature,
                dialectName,
                null);
        }
    }
}
