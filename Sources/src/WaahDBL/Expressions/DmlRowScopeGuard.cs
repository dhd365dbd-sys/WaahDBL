using System;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 构建期门禁：<b>单语句 UPDATE / DELETE 必须显式声明作用范围</b>（有 WHERE，或显式 <c>AllowAllRows()</c>）。
    /// <para>
    /// <b>为什么需要它</b>：<c>db.Update&lt;T&gt;().Set(o =&gt; o.Status, "X").Execute()</c> 少写一个
    /// <c>.Where(...)</c>，产物就是一条<b>没有 WHERE 的 UPDATE</b> —— 数据库照单全收，改掉整张表，
    /// 还返回一个看起来完全正常的影响行数。DELETE 同理。这类错误不会报错、不会告警，
    /// 只会在事后被人发现「数据怎么全变了」。
    /// </para>
    /// <para>
    /// <b>为什么不用「数据库端拦」</b>：MySQL 的 <c>sql_safe_updates</c> 之类是<b>连接级</b>开关，
    /// 五家里只有一家有、且默认关闭；本库的铁律是<b>构建期否决</b>，不把安全问题寄望于运行配置。
    /// </para>
    /// <para>
    /// <b>为什么不直接禁死</b>：全表 UPDATE / DELETE 是<b>合法需求</b>（清空、整表刷状态、
    /// 临时表重算）。禁死会逼用户绕回 <c>Ado.ExecuteSql</c>，那里连参数化都要自己负责 ——
    /// 更不安全。所以留 <c>AllowAllRows()</c> 作为<b>显式意图声明</b>：
    /// 写下来就是「我知道这一条会作用于所有行」。
    /// </para>
    /// <para>
    /// ★ <b>实体直传批量（<c>Values(rows)</c>）不走这条门禁</b>：那条路径的 WHERE 由<b>主键</b>构造，
    /// 天然限定了范围（见 <c>DmlBulkExecutor</c>）。
    /// </para>
    /// </summary>
    internal static class DmlRowScopeGuard
    {
        /// <summary>
        /// 校验作用范围；不满足则抛。
        /// </summary>
        /// <param name="operation">算子名（<c>UPDATE</c> / <c>DELETE</c>）。</param>
        /// <param name="hasWhere">是否已有 WHERE 条件。</param>
        /// <param name="allowAllRows">是否显式声明了 <c>AllowAllRows()</c>。</param>
        /// <param name="scopedByKey">是否走主键定位的实体直传批量路径。</param>
        /// <param name="dialectName">方言名（进报文）。</param>
        internal static void RequireExplicitScope(
            string operation, bool hasWhere, bool allowAllRows, bool scopedByKey, string dialectName)
        {
            if (hasWhere || allowAllRows || scopedByKey)
            {
                return;
            }

            throw new NotSupportedException(
                "没有 Where 的 " + operation + " 会作用于整张表：数据库不会替你把关，"
                + "它会真的执行、真的改/删掉所有行，并返回一个看起来正常的影响行数 —— "
                + "这类错误不报错、不告警，只会在事后被发现「数据怎么全变了」。"
                + "本库不允许在「可能全表」这种后果上静默。"
                + "两条出路：① 补 .Where(...) 限定范围（绝大多数情况是漏写了）；"
                + "② 确实要全表操作时显式加 .AllowAllRows() —— 那个方法名本身就是意图声明，"
                + "评审时一眼可见「这里会改全部行」。"
                + "（实体直传批量 .Values(rows) 不受此限制：它按主键定位，范围天然有限。）",
                operation + " 无 Where",
                dialectName,
                null);
        }

        /// <summary>
        /// <c>AllowAllRows()</c> 的公共报文片段（四个 builder 共用，避免措辞漂移）。
        /// </summary>
        /// <param name="operation">算子名（<c>UPDATE</c> / <c>DELETE</c>）。</param>
        /// <returns>XML 文档正文。</returns>
        internal static string AllowAllRowsDoc(string operation)
        {
            return "显式声明「这一条 " + operation + " 就是作用于<b>所有行</b>」。<para>"
                + "默认情况下没有 <c>.Where(...)</c> 的单语句 " + operation + " 会在<b>构建期</b>抛"
                + "（理由见 <c>DmlRowScopeGuard</c>：没有 WHERE 的 UPDATE/DELETE 会真的改/删整张表，"
                + "而且不报错）。真要做全表操作时必须写这一个方法 —— 它的存在本身就是意图声明，"
                + "代码评审时一眼能看出「这里是有意改全部行」，而不是漏了 Where。"
                + "</para><para>"
                + "★ 只影响单语句路径（<c>Where(...).Set(...).Execute()</c> / <c>Delete().Execute()</c>）；"
                + "实体直传批量 <c>.Values(rows)</c> 按主键定位，本来就不需要它。"
                + "</para>";
        }
    }
}
