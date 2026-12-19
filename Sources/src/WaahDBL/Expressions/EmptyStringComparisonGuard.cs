using System;
using WaahDBL.Dialect;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// <b>空字符串比较门禁</b>（D186）：方言没有「空字符串」这个概念时，
    /// 与 <c>""</c> 的比较<b>在构建期否决</b>，不发一条恒不匹配的 SQL。
    /// <para>
    /// <b>为什么需要它</b>：Oracle 把 <c>''</c> 当作 <c>NULL</c>。真库实测（2026-11-09）：
    /// </para>
    /// <list type="bullet">
    /// <item>写入 <c>""</c>，读回来是 <c>NULL</c>（<c>VARCHAR2</c> 存不下空串）；</item>
    /// <item><c>Where(x =&gt; x.S == "")</c> → <c>"s" = :p0</c>，参数为 <c>''</c> = <c>NULL</c> ⇒ 恒 UNKNOWN，<b>0 行</b>；</item>
    /// <item><c>Where(x =&gt; x.S != "")</c> → <c>"s" &lt;&gt; NULL</c> ⇒ 同样恒 UNKNOWN，<b>0 行</b>
    /// —— 而调用方的本意是「所有非空值」，本该命中 4 行。</item>
    /// </list>
    /// <para>
    /// <b>为什么否决而不是改写</b>：把 <c>== ""</c> 改写为 <c>IS NULL</c> 看起来等价，
    /// 但「没填过」与「填了空串」在 Oracle 里<b>本来就无法区分</b> ——
    /// 替用户做这个决定等于把数据模型事实藏起来。按本库铁律（构建期否决 + 出路），
    /// 这里直接拒绝并给出两种显式写法。
    /// </para>
    /// <para>
    /// <b>只认「构建期可求出的空串」</b>：字面量 <c>""</c>、闭包变量、只读字段都算
    /// （与 D169 的 NULL 判定同一条口径）；方法调用<b>一律不求值</b>
    /// （<c>x.S == GetKeyword()</c> 不会在这里被偷偷调用一次）。
    /// </para>
    /// </summary>
    internal static class EmptyStringComparisonGuard
    {
        /// <summary>门禁的异常特征标签。</summary>
        private const string Feature = "空字符串比较";

        /// <summary>
        /// 比较运算的某一侧若是构建期可求出的空字符串，校验方言是否支持空串；不支持则抛。
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <param name="dialectName">方言名（拼进报错文案）。</param>
        /// <param name="leftIsEmpty">左侧是否是构建期可求出的空串。</param>
        /// <param name="rightIsEmpty">右侧是否是构建期可求出的空串。</param>
        internal static void Require(
            IDialect dialect,
            string dialectName,
            bool leftIsEmpty,
            bool rightIsEmpty)
        {
            if (dialect == null || dialect.Capabilities == null || dialect.Capabilities.SupportsEmptyString)
            {
                return;
            }

            // 两侧都是空串（`"" == ""`）在 C# 里是常量 true，没有列参与，也走不到这里；
            // 只拦「恰好一侧是空串」这种「拿列去比一个该方言不存在的值」的形态。
            if (leftIsEmpty == rightIsEmpty)
            {
                return;
            }

            throw new NotSupportedException(
                dialectName + " 没有「空字符串」这个概念：'' 就是 NULL。"
                + "因此 \"列 = ''\" 等价于 \"列 = NULL\"，恒不匹配任何行；"
                + "\"列 <> ''\" 同样恒不匹配（本该命中所有非空值）——两种写法都是静默返回空集。"
                + "三条出路：① 想筛「没有值」用 x.Col == null（Oracle 里写入的空串读回来就是 NULL）；"
                + "② 想筛「有值」用 x.Col != null；"
                + "③ 跨库代码把两种意图写成显式分支（if (isEmpty) … == null else … != null），"
                + "或用 Sql.Raw<bool>(\"LENGTH(…)\") 自行表达。",
                Feature,
                dialectName,
                null);
        }
    }
}
