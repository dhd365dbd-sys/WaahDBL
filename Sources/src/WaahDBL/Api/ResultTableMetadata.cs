using System;
using System.Collections.Generic;
using System.Reflection;
using WaahDBL.Metadata;

namespace WaahDBL
{
    /// <summary>
    /// 把「投影结果类型」（匿名类型 / DTO）当作一张结果表来做成员解析。
    /// <para>
    /// 投影后的列名 = 属性名（<c>Select(o =&gt; new { o.Id })</c> 的别名即 "Id"），
    /// 因此这里直接按「属性名 = 列名」构造，不再走实体映射（匿名类型没有 [Table]/[Column]）。
    /// </para>
    /// <para>
    /// 三处消费：<c>SetOperationBuilder</c>（集合运算结果包在派生表里，别名 <c>"sq"</c>）、
    /// <c>ProjectionBuilder</c>（投影链同层排序，别名传 <c>null</c> ⇒ 输出裸列名，
    /// 即引用 SELECT 列表里的 <c>AS</c> 别名），以及 V46 的<b>别名覆盖</b>重载。
    /// </para>
    /// <para>
    /// ★ <b>V46 别名覆盖</b>：整实体投影（<c>Select(o =&gt; o)</c>）时 SELECT 列表里的真实别名
    /// 是 <c>源别名_属性名</c>（如 <c>t_Qty</c>），与属性名（<c>Qty</c>）<b>不同</b>。
    /// 此时若按属性名拼 <c>ORDER BY [Qty]</c>，会引用一个<b>不存在的列</b>（SQL Server 直接报
    /// Invalid column name）。故凡是投影<b>产生了绑定表</b>（整实体 / 嵌套 / 具名根），
    /// 调用方应把「属性名 → 真实别名」的映射交进来。
    /// </para>
    /// </summary>
    internal static class ResultTableMetadata
    {
        /// <summary>按「属性名 = 列名」构造结果表元数据（属性序 = 元数据序）。</summary>
        internal static TableInfo Build(Type type)
        {
            return Build(type, null);
        }

        /// <summary>
        /// 按「属性名 = 列名」构造结果表元数据，并允许对个别属性<b>覆盖列名</b>
        /// （V46：整实体投影的真实 SELECT 别名）。
        /// </summary>
        /// <param name="type">投影结果类型。</param>
        /// <param name="aliasOverrides">属性名 → 真实 SQL 列别名；可为 <c>null</c>（等价于不覆盖）。</param>
        internal static TableInfo Build(Type type, IDictionary<string, string> aliasOverrides)
        {
            PropertyInfo[] properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            Array.Sort(properties, delegate(PropertyInfo a, PropertyInfo b)
            {
                return a.MetadataToken.CompareTo(b.MetadataToken);
            });

            List<ColumnInfo> columns = new List<ColumnInfo>(properties.Length);
            for (int i = 0; i < properties.Length; i++)
            {
                string alias = null;
                if (aliasOverrides != null)
                {
                    aliasOverrides.TryGetValue(properties[i].Name, out alias);
                }

                // ColumnInfo 的列名 = 属性名（投影别名）；有覆盖时用 [Column(Name = …)] 顶掉。
                ColumnInfo column = string.IsNullOrEmpty(alias)
                    ? new ColumnInfo(properties[i], null)
                    : new ColumnInfo(properties[i], new ColumnAttribute { Name = alias });

                columns.Add(column);
            }

            return new TableInfo(
                type,
                type.Name,
                null,
                false,
                columns,
                new List<ColumnInfo>(),
                new List<ColumnInfo>(),
                new List<IList<ColumnInfo>>());
        }
    }
}
