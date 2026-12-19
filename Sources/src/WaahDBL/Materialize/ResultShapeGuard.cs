using System;

namespace WaahDBL.Materialize
{
    /// <summary>
    /// <b>「结果集列数 ≥ 目标成员数」的唯一判据</b>（D306 / B14）。
    /// <para>
    /// <b>缺陷</b>：DTO 物化器此前一律写成
    /// <c>for (int i = 0; i &lt; props.Count &amp;&amp; i &lt; reader.FieldCount; i++)</c> ——
    /// 结果集<b>少列</b>时循环提前结束，后面的属性<b>静默保持 default</b>
    /// （<c>0</c> / <c>null</c> / <c>0001-01-01</c>），API 报「查到了」。
    /// 而同一件事在另外两个物化器里是<b>抛</b>的：
    /// <c>SetOperationBuilder.ReadAnonymous</c>（<c>_ctorParams.Length != reader.FieldCount</c>）、
    /// <c>NativeSql</c>（D196 的「少列 ⇒ TypeMappingException」）。
    /// </para>
    /// <para>
    /// 这就是「同一个不变式、多个物化器只修了一个」：匿名类型那条抛、DTO 那条静默。
    /// 用户看到的现象取决于<b>他把结果投影成匿名类型还是 DTO</b> —— 同一个 SQL，两种结局。
    /// </para>
    /// <para>
    /// <b>只拦「少列」，不拦「多列」</b>：多出来的列被忽略不会产生错误数据（只是没用到）；
    /// 少列才会留下 default 假数据。这与 D196 的口径一致（它也只拦少列，
    /// 多列交给 <c>SqlMappingMode.Strict</c> / <c>Partial</c> 显式表达）。
    /// </para>
    /// </summary>
    internal static class ResultShapeGuard
    {
        /// <summary>门禁的异常特征标签（测试与文档按它检索）。</summary>
        internal const string Feature = "结果形状";

        /// <summary>
        /// 校验结果集列数是否够填满目标成员；少了就抛。
        /// </summary>
        /// <param name="requiredCount">目标类型的成员数（DTO 的可写属性数 / 匿名类型的构造参数数）。</param>
        /// <param name="actualCount">结果集的实际列数（<c>DbDataReader.FieldCount</c>）。</param>
        /// <param name="channel">通道名（如「投影」「OUTPUT 查询」「集合运算」）。</param>
        /// <param name="dialectName">方言名（拼进报文；未知时传 null）。</param>
        internal static void RequireEnoughColumns(
            int requiredCount, int actualCount, string channel, string dialectName)
        {
            if (actualCount >= requiredCount)
            {
                return;
            }

            throw new NotSupportedException(
                channel + "的结果集只有 " + actualCount + " 列，而目标类型需要 " + requiredCount + " 个成员 —— "
                + "缺少的 " + (requiredCount - actualCount) + " 个会<b>静默保持默认值</b>"
                + "（0 / null / 0001-01-01），本库拒绝这种静默降级。"
                + "三条出路：① 把缺少的列补进 SELECT（注意它们的相对顺序要一致）；"
                + "② 让投影类型只声明结果集里真实有的列；"
                + "③ 确实只关心前几列 ⇒ 用一个只含这几列的 DTO，而不是复用完整实体。"
                + "★ 同一件事在「匿名类型」投影上本来就是抛的（构造参数个数不符），"
                + "DTO 这条此前会静默 —— 现在两条口径统一。",
                Feature,
                dialectName,
                null);
        }
    }
}
