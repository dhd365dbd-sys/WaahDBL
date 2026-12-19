using System;
using WaahDBL.Metadata;

namespace WaahDBL
{
    /// <summary>
    /// 表位 → 行类型元数据 的<b>唯一解析点</b>（V29 §8 三态守卫的第 4/5/6 三条）。
    /// <para>
    /// <b>为什么必须有</b>：物理表位要求行类型带 <c>[Table]</c>。缺了这个检查，
    /// <c>EntityMapper</c> 会拿<b>类名</b>当表名兜底，悄悄生成 <c>FROM [CteMap]</c> /
    /// <c>UPDATE [CteMap]</c> 这类指着一张不存在的表的 SQL —— 那正是 V29 要消掉的根因（D1/D7）。
    /// CTE 表位则不需要 <c>[Table]</c>（它压根不是表），列名按「属性名 = 列名」投影
    /// （<see cref="TableInfo.ForProjection"/>）。
    /// </para>
    /// <para>
    /// <b>消费方</b>：<c>QueryBuilder&lt;T&gt;</c>（SELECT 的 FROM）、
    /// <c>UpdateBuilder&lt;T&gt;</c> / <c>DeleteBuilder&lt;T&gt;</c>（DML 的写目标）。
    /// 三者共用本方法 ⇒ 守卫<b>单点存在</b>，不会随消费方分叉。
    /// </para>
    /// </summary>
    internal static class TableSlotResolver
    {
        /// <summary>
        /// 解析表位对应的行类型元数据（含构建期守卫）。
        /// </summary>
        /// <param name="context">上下文（取方言名用于错误消息），可为 null。</param>
        /// <param name="slot">表位。</param>
        /// <param name="rowType">行类型（列名映射的来源）。</param>
        /// <param name="operation">操作名（错误消息用，如 <c>From</c> / <c>Update</c> / <c>Delete</c>）。</param>
        /// <returns>行类型的表元数据。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="slot"/> 为 null。</exception>
        /// <exception cref="NotSupportedException">
        /// 物理表位（<c>CteName == null</c>）的行类型没有 <c>[Table]</c> 特性。
        /// </exception>
        internal static TableInfo Resolve(WaahDBLContext context, TableSlot slot, Type rowType, string operation)
        {
            if (slot == null)
            {
                throw new ArgumentNullException(
                    "slot",
                    operation + " 的表位不能为 null：物理表位写 db[\"j\"]，CTE 表位写 ctes[\"名\", \"别名\"]。");
            }

            // ★ 临时表的存活检查（第一道、也是覆盖最广的一道）：
            //   From / InsertInto / Update / Delete / Upsert 全部经过这里。
            //   表已释放时继续用旧表位不会报错，只会静默命中同名实体表 —— 必须在拼 SQL 之前拦下。
            slot.EnsureUsable(context);

            if (slot.IsCte)
            {
                // CTE 表位：行类型不要求 [Table]（它压根不是表），列名 = 属性名。
                return TableInfo.ForProjection(rowType);
            }

            if (Attribute.GetCustomAttribute(rowType, typeof(TableAttribute), false) == null)
            {
                throw new NotSupportedException(
                    "类型 " + rowType.Name + " 没有 [Table] 特性，却被当成物理表位使用。"
                    + "库不会拿类名当表名兜底（那会静默产出出错的 SQL）—— 要么给它加 [Table]，"
                    + "要么它是 CTE 的行类型、应当写成 CTE 表位（ctes[\"名\", \"别名\"]）。",
                    "Table",
                    context == null ? null : context.Dialect.Name,
                    null);
            }

            return MetadataCache.Get(rowType);
        }
    }
}
