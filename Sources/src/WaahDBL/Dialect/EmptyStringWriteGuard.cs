using System;
using System.Collections.Generic;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>空字符串写入门禁</b>（D187）：方言没有「空字符串」这个概念时，
    /// 把 <c>""</c> 写进去<b>在写入前否决</b>，不让它静默变成 <c>NULL</c>。
    /// <para>
    /// <b>为什么需要它</b>：Oracle 把 <c>''</c> 当作 <c>NULL</c>。真库实测（2026-11-09）：
    /// 单行写入 <c>Name = ""</c> 成功、不报错，读回来却是 <c>NULL</c> ——
    /// 调用方以为存了一个空串，实际存的是「没有值」。查询侧已由
    /// <see cref="WaahDBL.Expressions.EmptyStringComparisonGuard"/> 挡住，但<b>写入侧</b>
    /// 一直是静默改值：同一份实体在另四家能往返出 <c>""</c>，在 Oracle 上却变成 <c>NULL</c>。
    /// </para>
    /// <para>
    /// <b>为什么否决而不是把 <c>""</c> 转成 <c>null</c></b>：那会把「用户明确给了空串」
    /// 与「用户没给值」混为一谈，而且读回侧无法区分 —— 等于把数据模型事实藏起来。
    /// 按本库铁律（构建期/写入前否决 + 给出路），这里直接拒绝。
    /// </para>
    /// <para>
    /// <b>覆盖两条写入通道</b>：
    /// <list type="bullet">
    /// <item><see cref="RequireValue"/> —— 参数绑定（<c>ParameterBinder</c>），
    /// 覆盖 Insert / Update / Where / Ado 等全部单行路径；</item>
    /// <item><see cref="RequireRows"/> —— 原生批量通道（按列 + 实体集合检查），
    /// 覆盖 SqlBulkCopy / COPY / 数组绑定 / LOAD DATA 四条通道。</item>
    /// </list>
    /// 两条都要有：批量通道<b>不经过</b> <c>ParameterBinder</c>（见
    /// <c>BulkValueNormalizer</c> 的说明），只堵单行路径会留下半个缺口。
    /// </para>
    /// </summary>
    internal static class EmptyStringWriteGuard
    {
        /// <summary>门禁的异常特征标签。</summary>
        private const string Feature = "空字符串写入";

        /// <summary>
        /// 校验一个即将绑定的参数值：方言不支持空串且值是 <c>""</c> 时抛。
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <param name="channel">通道名（拼进报错文案，如「参数绑定」「批量插入」）。</param>
        /// <param name="columnName">列名（可为 null：参数绑定这一层通常拿不到列名）。</param>
        /// <param name="value">待绑定值。</param>
        internal static void RequireValue(IDialect dialect, string channel, string columnName, object value)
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

            throw Build(dialect.Name, channel, columnName);
        }

        /// <summary>
        /// 校验一批「列 + 实体」：任一字符串列的值为 <c>""</c> 时抛。
        /// <para>
        /// 只检查<b>字符串列</b>（<c>ClrType == string</c>），不去碰其它类型 ——
        /// 这不是类型转换，而是「该方言存不下这个值」的写前校验。
        /// </para>
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <param name="channel">通道名（拼进报错文案）。</param>
        /// <param name="columns">本次写入的列。</param>
        /// <param name="entities">待写入的实体（行）。</param>
        internal static void RequireRows(
            IDialect dialect,
            string channel,
            IList<ColumnInfo> columns,
            IList<object> entities)
        {
            if (dialect == null || dialect.Capabilities == null || dialect.Capabilities.SupportsEmptyString)
            {
                return;
            }

            if (columns == null || entities == null)
            {
                return;
            }

            for (int c = 0; c < columns.Count; c++)
            {
                Type clrType = columns[c].ClrType;
                if (clrType != typeof(string))
                {
                    continue;
                }

                for (int e = 0; e < entities.Count; e++)
                {
                    string text = columns[c].Property.GetValue(entities[e], null) as string;
                    if (text != null && text.Length == 0)
                    {
                        throw Build(dialect.Name, channel, columns[c].ColumnName);
                    }
                }
            }
        }

        /// <summary>
        /// 泛型重载：实体集合是 <c>IList&lt;T&gt;</c> 时用（批量更新 / 批量插入）。
        /// 逻辑与 <see cref="RequireRows(IDialect, string, IList{ColumnInfo}, IList{object})"/> 完全相同。
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="dialect">目标方言。</param>
        /// <param name="channel">通道名。</param>
        /// <param name="columns">本次写入的列。</param>
        /// <param name="rows">待写入的实体（行）。</param>
        internal static void RequireRows<T>(
            IDialect dialect,
            string channel,
            IList<ColumnInfo> columns,
            IList<T> rows)
            where T : class
        {
            if (dialect == null || dialect.Capabilities == null || dialect.Capabilities.SupportsEmptyString)
            {
                return;
            }

            if (columns == null || rows == null)
            {
                return;
            }

            for (int c = 0; c < columns.Count; c++)
            {
                if (columns[c].ClrType != typeof(string))
                {
                    continue;
                }

                for (int r = 0; r < rows.Count; r++)
                {
                    string text = columns[c].Property.GetValue(rows[r], null) as string;
                    if (text != null && text.Length == 0)
                    {
                        throw Build(dialect.Name, channel, columns[c].ColumnName);
                    }
                }
            }
        }

        /// <summary>统一的报错文案：点名通道、列、根因与三条出路。</summary>
        private static NotSupportedException Build(string dialectName, string channel, string columnName)
        {
            string where = string.IsNullOrEmpty(columnName) ? "" : "列「" + columnName + "」";

            return new NotSupportedException(
                dialectName + " 没有「空字符串」这个概念：'' 就是 NULL。"
                + channel + "要写入的" + where + "值是 \"\"，写进去不会报错，但读回来会变成 NULL ——"
                + "同一份实体在另四家能往返出空串，在这里却成了「没有值」。"
                + "三条出路：① 想表达「没有值」就直接写 null（Oracle 的等价形态）；"
                + "② 若业务上必须区分「空串」与「未填」，Oracle 的 VARCHAR2 表达不了，"
                + "改用哨兵值（如 \"-\"）或另加一列标记；"
                + "③ 跨库代码在赋值前归一：`name == \"\" ? null : name`。",
                Feature,
                dialectName,
                null);
        }
    }
}
