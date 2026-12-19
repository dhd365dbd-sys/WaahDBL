using System;
using System.Collections.Generic;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>「声明了长度就不许静默截断」的唯一判据</b>（D191 / P43）。
    /// <para>
    /// 真库实测（五引擎，2026-11-09）：<c>[Column(Length = 10)]</c>（或 <c>DbType="varchar(10)"</c>）
    /// 配一个 34 字符的值 —— SQL Server / PostgreSQL / Oracle / SQLite 读回 <b>10 字符</b>，
    /// 驱动按 Size 直接截断、<b>不报错</b>（MySQL 忽略 Size，读回 34 字符）。
    /// 也就是说：Length 写小了 = 静默丢数据，而且丢的是<b>条码 / SN / 批次号</b>这类
    /// 事后无法还原的业务主键 —— MES 里就是「追溯链断在半截」。
    /// </para>
    /// <para>
    /// <b>为什么必须收成一处</b>：这条判据原先只挂在 <c>ParameterCollector</c>（参数化通道）。
    /// 而批量通道<b>不经过参数绑定</b> —— SS / MySQL 走 <c>DataTable</c>、PG 走
    /// <c>COPY … FORMAT BINARY</c>、Oracle 走数组绑定，四家全都没有这条守卫。
    /// 于是同一个实体：<c>Execute()</c> 构建期否决，<c>ExecuteBulk()</c> 静默截断。
    /// 「同一个不变式、两个出口只修了一个」在本仓库已经出现过 16 次（AGENTS §1.1）。
    /// </para>
    /// <para>
    /// <b>报错文案只有这一份</b>：单行通道与四条批量通道共用 <see cref="Require"/>。
    /// 分成两份就会漂移 —— 而报错文案是用户唯一能拿到的「怎么改」。
    /// </para>
    /// </summary>
    internal static class ColumnLengthGuard
    {
        /// <summary>门禁的异常特征标签（测试与文档按它检索）。</summary>
        internal const string Feature = "Column.Length";

        /// <summary>
        /// 校验<b>一个值</b>是否超出声明长度；超了就抛。
        /// </summary>
        /// <param name="declaredLength">声明的长度（字符数 / 字节数）；null 或非正数表示不限。</param>
        /// <param name="columnName">列名（拼进报错文案；null ⇒ 显示 <c>?</c>）。</param>
        /// <param name="value">待写入值（非 string / byte[] 时长度约束不适用）。</param>
        internal static void Require(int? declaredLength, string columnName, object value)
        {
            if (!declaredLength.HasValue || declaredLength.Value <= 0)
            {
                return;
            }

            int actualLength = MeasureValueLength(value);
            if (actualLength < 0 || actualLength <= declaredLength.Value)
            {
                return;
            }

            throw new NotSupportedException(
                "列 " + (columnName ?? "?") + " 声明了长度 " + declaredLength.Value
                + "，而本次的值有 " + actualLength + " 个"
                + (value is byte[] ? "字节" : "字符") + "。"
                + "驱动会按声明长度**静默截断**（真库实测：SQL Server / PostgreSQL / Oracle / SQLite "
                + "都只存进前 " + declaredLength.Value + " 个，且不报错；MySQL 忽略该声明）—— 本库拒绝执行这种写入。"
                + "三条出路：① 把 [Column(Length = …)] 改成真实列宽（或去掉它表示不限）；"
                + "② 若列确实是窄的，先在调用方显式截断并把意图写进代码；"
                + "③ 确认是不是把长度单位搞错了（varchar 的长度是字符数，二进制列是字节数）。",
                Feature,
                null,
                null);
        }

        /// <summary>
        /// 校验<b>一批「列 + 实体」</b>：任一列的值超出声明长度就抛。
        /// <para>
        /// 供批量通道在<b>调用驱动之前</b>调用（放在核心层而不是各 provider 的
        /// <c>BuildDataTable</c> 里：那四个实现各写一份必然漂移，而且 Oracle / PG 根本没有
        /// <c>DataTable</c> 这一层）。
        /// </para>
        /// </summary>
        /// <param name="columns">参与写入的列。</param>
        /// <param name="entities">待写入的实体（可为 null）。</param>
        /// <param name="channel">通道名（如「批量插入」「批量更新」）。</param>
        internal static void RequireRows(IList<ColumnInfo> columns, IList<object> entities, string channel)
        {
            if (columns == null || entities == null || entities.Count == 0)
            {
                return;
            }

            for (int c = 0; c < columns.Count; c++)
            {
                ColumnInfo column = columns[c];
                int? declaredLength = EffectiveLength(column);
                if (!declaredLength.HasValue)
                {
                    continue;
                }

                for (int e = 0; e < entities.Count; e++)
                {
                    object value = column.Property == null ? null : column.Property.GetValue(entities[e], null);
                    try
                    {
                        Require(declaredLength, column.ColumnName, value);
                    }
                    catch (NotSupportedException ex)
                    {
                        // 补上「哪条通道、第几行」——批量失败时用户最需要的是定位到那一行。
                        throw new NotSupportedException(
                            channel + " 的第 " + (e + 1) + " 行：" + ex.Message,
                            Feature,
                            null,
                            null);
                    }
                }
            }
        }

        /// <summary>
        /// 列的有效长度上限：<c>[Column(Length)]</c> 优先；否则从 <c>[Column(DbType = "varchar(10)")]</c>
        /// 里解析出来的 Size。
        /// <para>
        /// ★ 两处都要看：显式 DbType 是<b>逃生舱</b>，写了就优先于白名单推导 ——
        /// 只读 Length 会让「用 DbType 声明窄列」的实体从这条守卫底下溜走。
        /// </para>
        /// </summary>
        internal static int? EffectiveLength(ColumnInfo column)
        {
            if (column == null)
            {
                return null;
            }

            if (column.Length > 0)
            {
                return column.Length;
            }

            if (string.IsNullOrEmpty(column.ExplicitDbType))
            {
                return null;
            }

            int? size = null;
            byte? precision = null;
            byte? scale = null;

            try
            {
                ExplicitDbTypeMap.Resolve(column.ExplicitDbType, column.ColumnName,
                    ref size, ref precision, ref scale);
            }
            catch (Exception)
            {
                // 显式 DbType 写错会在构建期别处报（参数收集器 / DDL 渲染）—— 这里只判长度，不越权。
                return null;
            }

            return size.HasValue && size.Value > 0 ? size : null;
        }

        /// <summary>
        /// 值的「声明长度」意义上的长度：<c>string</c> 按字符数、<c>byte[]</c> 按字节数；
        /// 其它类型返回 <c>-1</c>（长度约束不适用）。
        /// </summary>
        internal static int MeasureValueLength(object value)
        {
            string text = value as string;
            if (text != null)
            {
                return text.Length;
            }

            byte[] bytes = value as byte[];
            return bytes == null ? -1 : bytes.Length;
        }
    }
}
