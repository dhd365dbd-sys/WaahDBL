using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using WaahDBL.Metadata;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>把批量插入返回的自增 Id 按「位置」回填到实体</b>（<see cref="Dialect.BulkConfig.ReturnIdentity"/>，D355）。
    /// <para>
    /// ★ <b>为什么不比较任何业务值</b>（这是设计上最关键的一点）：
    /// </para>
    /// <list type="bullet">
    /// <item>曾考虑「按业务列分组匹配」（相同数据的行 Id 任意分配）。但它在
    /// <b>库端改写了列值</b>时会静默错配：两行的 <c>decimal</c> 被截断成同一个值后，
    /// 它们会被当成「同一组」，Id 互换 —— <b>数据看起来都对，Id 却错位了</b>。</item>
    /// <item>所以本类<b>只信位置</b>：第 i 个返回的 Id 属于第 i 个实体。
    /// 库把 <c>1.23456</c> 存成 <c>1.23</c> 完全不影响回填。</item>
    /// </list>
    /// <para>
    /// <b>「位置可信」的前提由各方言保证</b>：
    /// </para>
    /// <list type="bullet">
    /// <item><b>PostgreSQL / SQLite</b>：<c>INSERT … VALUES … RETURNING</c> 按 <c>VALUES</c> 顺序返回
    /// （真库实测 1000 行 0 错位，见 <c>PostgreSqlReturningOrderTests</c>）。</item>
    /// <item><b>Oracle</b>：<c>RETURNING … BULK COLLECT INTO</c> 与绑定数组顺序一致。</item>
    /// <item><b>MySQL</b>：多行 <c>VALUES</c> 单语句内自增连续分配（官方文档保证「simple insert 无间隙」）。</item>
    /// <item><b>SQL Server</b>：<b>不</b>保证 <c>OUTPUT</c> 顺序 —— 所以那边必须由
    /// <c>row_no</c> 列把位置<b>显式带回来</b>后再按 <c>row_no</c> 排序，才能调本方法。</item>
    /// </list>
    /// </summary>
    internal static class IdentityMatcher
    {
        /// <summary>
        /// 按位置回填：<c>ids[i]</c> 写入 <c>entities[i]</c> 的主键属性。
        /// </summary>
        /// <exception cref="InvalidOperationException">数量不一致（库返回的行数与实体数不同）。</exception>
        internal static IReadOnlyList<long> ApplyByIndex(
            IList<object> entities,
            ColumnInfo identityColumn,
            IReadOnlyList<long> ids)
        {
            if (entities == null)
            {
                throw new ArgumentNullException("entities");
            }

            if (ids == null)
            {
                throw new ArgumentNullException("ids");
            }

            if (entities.Count != ids.Count)
            {
                throw new InvalidOperationException(
                    "批量插入返回的 Id 数（" + ids.Count.ToString(CultureInfo.InvariantCulture)
                    + "）与实体数（" + entities.Count.ToString(CultureInfo.InvariantCulture)
                    + "）不一致 —— 无法按位置回填。可能原因：目标表有触发器插入了额外行，"
                    + "或数据库没有返回全部行的 Id。");
            }

            PropertyInfo property = identityColumn.Property;
            Type targetType = property.PropertyType;
            Type actualType = Nullable.GetUnderlyingType(targetType) ?? targetType;

            List<long> applied = new List<long>(ids.Count);

            for (int i = 0; i < ids.Count; i++)
            {
                property.SetValue(
                    entities[i],
                    Convert.ChangeType(ids[i], actualType, CultureInfo.InvariantCulture),
                    null);

                applied.Add(ids[i]);
            }

            return applied;
        }

        /// <summary>
        /// <b>SQL Server 专用</b>：先按 <c>row_no</c> 把返回行排好序，再按位置回填。
        /// <para>
        /// 存在这个重载的唯一理由：<c>OUTPUT</c> 的行顺序文档明确不保证，
        /// 所以由 SQL 把 <c>row_no</c> 一并带出来，在这里排序后再交给 <see cref="ApplyByIndex"/>。
        /// </para>
        /// </summary>
        /// <param name="entities">实体列表（顺序 = 插入时的 <c>row_no</c> 顺序）。</param>
        /// <param name="identityColumn">自增主键列。</param>
        /// <param name="returnedIds">返回的 Id（与 <paramref name="rowIndexes"/> 按下标对齐）。</param>
        /// <param name="rowIndexes">每行对应的原始 <c>row_no</c>（从 0 开始）。</param>
        internal static IReadOnlyList<long> ApplyByRowIndex(
            IList<object> entities,
            ColumnInfo identityColumn,
            IList<long> returnedIds,
            IList<int> rowIndexes)
        {
            if (returnedIds == null)
            {
                throw new ArgumentNullException("returnedIds");
            }

            if (rowIndexes == null)
            {
                throw new ArgumentNullException("rowIndexes");
            }

            if (returnedIds.Count != rowIndexes.Count)
            {
                throw new InvalidOperationException("返回的 Id 数与 row_no 数不一致。");
            }

            List<long> ordered = new List<long>(entities.Count);
            List<bool> seen = new List<bool>(entities.Count);
            for (int i = 0; i < entities.Count; i++)
            {
                ordered.Add(0);
                seen.Add(false);
            }

            for (int i = 0; i < returnedIds.Count; i++)
            {
                int index = rowIndexes[i];
                if (index < 0 || index >= entities.Count)
                {
                    throw new InvalidOperationException(
                        "返回行的 row_no（" + index.ToString(CultureInfo.InvariantCulture)
                        + "）越界 [0, " + entities.Count.ToString(CultureInfo.InvariantCulture) + ")。");
                }

                if (seen[index])
                {
                    throw new InvalidOperationException(
                        "返回行里 row_no=" + index.ToString(CultureInfo.InvariantCulture) + " 出现了两次 —— "
                        + "OUTPUT 返回了重复行，无法回填。");
                }

                seen[index] = true;
                ordered[index] = returnedIds[i];
            }

            for (int i = 0; i < seen.Count; i++)
            {
                if (!seen[i])
                {
                    throw new InvalidOperationException(
                        "第 " + i.ToString(CultureInfo.InvariantCulture)
                        + " 行没有出现在返回结果里 —— 无法回填。");
                }
            }

            return ApplyByIndex(entities, identityColumn, ordered);
        }
    }
}
