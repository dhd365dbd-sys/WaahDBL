using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// DML 目标位的方言能力门禁（V29 §8 三态守卫的第 7 条）。
    /// <para>
    /// 唯一判据是 <see cref="DialectCapabilities.SupportsDmlOnCte"/>：把 CTE 当作
    /// <c>UPDATE</c> / <c>DELETE</c> 的<b>写目标</b>只有 SQL Server 支持
    /// （PG / Oracle / MySQL / SQLite 的 CTE 不能作 DML 目标 —— 这是方言事实，不是实现取舍）。
    /// </para>
    /// <para>
    /// <b>抛点在构建期</b>（<c>UpdateBuilder</c> / <c>DeleteBuilder</c> 的表位构造里），
    /// 与锁（<c>SupportsForUpdate</c>）、OUTPUT（<c>SupportsOutput</c>）、SAVEPOINT
    /// （<c>SupportsReleaseSavepoint</c>）三域既有做法一致 —— <b>构建期否决，不静默降级</b>。
    /// </para>
    /// <para>
    /// 物理目标（<c>db.Update&lt;T&gt;(db["t"])</c>）不受任何方言限制，直接放行。
    /// </para>
    /// </summary>
    internal static class DmlCapabilityGuard
    {
        /// <summary>
        /// 校验「表位作 DML 写目标」在当前方言上是否可用。
        /// </summary>
        /// <param name="dialect">当前方言（取 <c>Capabilities</c> 与 <c>Name</c>）。</param>
        /// <param name="slot">DML 目标表位。</param>
        /// <param name="operation">操作名（<c>UPDATE</c> / <c>DELETE</c>），用于错误消息。</param>
        /// <exception cref="NotSupportedException">
        /// 表位是 CTE 且当前方言的 <c>SupportsDmlOnCte</c> 为 false。
        /// </exception>
        internal static void EnsureDmlTargetSupported(IDialect dialect, TableSlot slot, string operation)
        {
            if (slot == null || !slot.IsCte)
            {
                // 物理目标位（db["t"]）无方言限制。
                return;
            }

            if (dialect.Capabilities.SupportsDmlOnCte)
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 不支持把 CTE 作为 " + operation + " 的写目标"
                + "（能力位 SupportsDmlOnCte = false；CTE 作 DML 目标仅 SQL Server）。两条出路："
                + "① 先把 CTE 结果落进临时/实体表，再对该表做 " + operation + "；"
                + "② 改写为「CTE 作源表」—— db.From<T>(db[\"t\"], ctes[\"名\", \"别名\"])."
                + operation + "<T>()。",
                operation,
                dialect.Name,
                null);
        }

        /// <summary>
        /// 校验「多表 DML」在当前方言上是否可用（P21 §8 三态守卫第 8 条）。
        /// <para>
        /// 判据是表池成员数：<b>多于一张表</b>才算多表 DML（单表 UPDATE/DELETE 五家都支持，
        /// 不受任何方言限制）。多表时查 <see cref="DialectCapabilities.SupportsMultiTableUpdate"/>
        /// 或 <see cref="DialectCapabilities.SupportsMultiTableDelete"/>。
        /// </para>
        /// <para>
        /// <b>为什么必须在这里拦</b>：这两个位此前在生产代码里<b>零消费</b> ——
        /// 唯一的否决发生在渲染器（<c>OracleRenderer.RenderMultiTableUpdate/Delete</c>、
        /// <c>SqliteRenderer.RenderMultiTableDelete</c>），而那两处 XML 注释都写着
        /// 「构建期已据能力标志先拒一次」——<b>那句注释描述的设计从未存在</b>。
        /// 后果是用户能一路把非法 SQL 构建成功，直到 <c>ToRendered()</c> 才炸
        /// （违反铁律「构建期否决，不静默降级」；与 P18 的 <c>SupportsOutput</c> 同型）。
        /// </para>
        /// <para>
        /// <b>P67b · 消息文案两处修正</b>（<b>判据一字未动</b>，只改消息）：
        /// <br/>① 主句由「不支持<b>多表</b> {语句}」改为「不支持<b>联表</b> {语句}」——
        /// 「多表 DELETE」会被误读成「一次删多张表」（MySQL 的
        /// <c>DELETE t1, t2 FROM t1 JOIN t2 …</c> 正是这个语义），而本守卫拦的是
        /// 「<c>From</c> 里有多张表（联表）」。故<b>消息</b>用「联表」消歧；
        /// 而 <c>Feature</c> 仍是既有分类名 <c>"多表 " + operation</c>（机器可读标签、
        /// 非用户面，且已被多处断言钉住）<b>不变</b>。
        /// <br/>② 删掉原出路 ② 「改写为「CTE 作源表」的多表 DML」—— 那条路走的是
        /// <b>同一个能力位</b>、照样被本守卫拦下，是<b>假出路</b>
        /// （原文自己都写着"该路径同样受本能力位约束，需先确认方言支持"，
        /// 而本守卫恰恰是"确认结果为不支持"才抛的）。
        /// 只留一条<b>真出路</b>：把关联条件收进 WHERE、退回单表。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言（取 <c>Capabilities</c> 与 <c>Name</c>）。</param>
        /// <param name="tableCount">本次 From 的表池成员数（含 CTE 表位与派生源表位）。</param>
        /// <param name="operation">操作名（<c>UPDATE</c> / <c>DELETE</c>），用于错误消息。</param>
        internal static void EnsureMultiTableDmlSupported(IDialect dialect, int tableCount, string operation)
        {
            if (tableCount <= 1)
            {
                // 单表 DML 无方言限制。
                return;
            }

            string capabilityName = string.Equals(operation, "DELETE", StringComparison.Ordinal)
                ? "SupportsMultiTableDelete"
                : "SupportsMultiTableUpdate";

            bool supported = string.Equals(operation, "DELETE", StringComparison.Ordinal)
                ? dialect.Capabilities.SupportsMultiTableDelete
                : dialect.Capabilities.SupportsMultiTableUpdate;

            if (supported)
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 不支持联表 " + operation
                + "（能力位 " + capabilityName + " = false）。"
                + "若只是「按关联表筛行」，可把关联条件收进 WHERE 用子查询表达，"
                + "退回单表 " + operation + " —— db." + ToPascalCase(operation)
                + "<T>(db[\"t\"]).Where(t => db.From<U>(\"u\").Where(u => u.TId == t.Id).Any())。",
                "多表 " + operation,
                dialect.Name,
                null);
        }

        /// <summary>把 SQL 关键字转成 API 方法名形态（<c>UPDATE</c> → <c>Update</c>）。</summary>
        private static string ToPascalCase(string upper)
        {
            return upper.Substring(0, 1) + upper.Substring(1).ToLowerInvariant();
        }
    }
}
