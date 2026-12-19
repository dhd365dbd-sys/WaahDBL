using System;
using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// <c>GROUPING()</c> 的<b>位置与实参</b>守卫（D222）。★ 只有部分数据库有该函数。
    /// <para>
    /// <b>为什么放在语句级守卫而不是翻译期</b>：翻译器是「一个子句一个实例」的，
    /// <c>GroupBy</c> 与 <c>Select</c> 各用一个实例，分组上下文传不过去；
    /// 而这里拿得到<b>整条语句</b>的 <see cref="SelectNode"/>，一次就能查全
    /// <c>WHERE</c> / <c>SELECT</c> / <c>HAVING</c> / <c>ORDER BY</c> 四个位置，
    /// 还能递归到派生表与集合运算的操作数里。
    /// </para>
    /// <para>
    /// 三条判据：
    /// </para>
    /// <list type="number">
    /// <item><b>位置</b>：不许出现在 <c>WHERE</c> 里（SQL 本身也不允许，它只能出现在分组之后的位置）；</item>
    /// <item><b>孤立</b>：用了它就必须有 <c>Sql.Rollup</c> / <c>Sql.Cube</c> / <c>Sql.GroupingSet</c>，
    /// 否则它恒为 0，属误用；</item>
    /// <item><b>实参</b>：必须是本次 <c>GROUP BY</c> 里出现过的列（SQL 的硬要求，
    /// 越界会在数据库侧报错，这里提前到构建期）。</item>
    /// </list>
    /// </summary>
    internal static class GroupingFunctionGuard
    {
        /// <summary>对整条语句（含派生表 / 集合运算操作数）执行检查。</summary>
        /// <param name="node">语句根节点。</param>
        /// <param name="dialectName">方言名（只进报文）。</param>
        internal static void Require(SqlNodeBase node, string dialectName)
        {
            if (node == null)
            {
                return;
            }

            List<SelectNode> selects = new List<SelectNode>();
            CollectSelects(node, selects);
            for (int i = 0; i < selects.Count; i++)
            {
                RequireInSelect(selects[i], dialectName);
            }
        }

        private static void CollectSelects(SqlNodeBase node, List<SelectNode> output)
        {
            // GetChildren() 会把「可空的子句」原样产出（如 Where 为 null），必须逐层挡。
            if (node == null)
            {
                return;
            }

            SelectNode select = node as SelectNode;
            if (select != null)
            {
                output.Add(select);
            }

            foreach (SqlNodeBase child in node.GetChildren())
            {
                CollectSelects(child, output);
            }
        }

        private static void RequireInSelect(SelectNode select, string dialectName)
        {
            // ① 位置：WHERE 里一律不允许（含 From 的 JOIN 条件都在 Where 之外，不在此列）
            if (ContainsGrouping(select.Where))
            {
                throw new NotSupportedException(
                    "Sql.Func.Grouping(col) 不能出现在 Where 条件里。"
                    + "原因：GROUPING() 描述的是「分组之后这一列是否被聚合掉」，"
                    + "它必须在 GROUP BY 之后求值 —— SQL 本身也不允许把它写进 WHERE。"
                    + "两条出路：① 要过滤小计行，请放到 Having 里（如 .Having(g => Sql.Func.Grouping(x.A) == 1)）；"
                    + "② 要过滤明细行，用 Where 过滤原始列即可，不需要 Grouping。",
                    "分组元素",
                    dialectName,
                    null);
            }

            bool hasGroupingElement = HasGroupingElement(select);
            List<ColumnNode> groupingColumns = CollectGroupingColumns(select);

            // ② 孤立：Items / Having / OrderBy 里用了它，却没有分组元素
            if (!hasGroupingElement
                && (ContainsGroupingInItems(select) || ContainsGrouping(select.Having) || ContainsGroupingInOrderBy(select)))
            {
                throw new NotSupportedException(
                    "Sql.Func.Grouping(col) 只能用在含分组元素的查询里："
                    + "GroupBy 必须含 Sql.Rollup(...) / Sql.Cube(...) / Sql.GroupingSet(...) 之一。"
                    + "当前这条查询没有分组元素，Grouping 恒为 0，必然是你想错了。"
                    + "两条出路：① 在 GroupBy 里加分组元素；② 本来就按普通 GROUP BY 分组的话，直接删掉 Grouping 调用。",
                    "分组元素",
                    dialectName,
                    null);
            }

            // ③ 实参必须是分组列
            List<FunctionNode> calls = new List<FunctionNode>();
            CollectGroupingCallsInItemsHavingOrderBy(select, calls);
            for (int i = 0; i < calls.Count; i++)
            {
                FunctionNode call = calls[i];
                ColumnNode column = call.Arguments.Count == 1 ? call.Arguments[0] as ColumnNode : null;
                if (column == null || !ContainsSameColumn(groupingColumns, column))
                {
                    throw new NotSupportedException(
                        "Sql.Func.Grouping(col) 的实参必须是本次 GroupBy 里出现过的列。"
                        + "原因：GROUPING() 回答的是「这一列在本行是否被聚合掉」，"
                        + "对没参与分组的列问这个问题没有意义，数据库也会直接报错。"
                        + "两条出路：① 换成 GroupBy 里已有的列；② 把该列加进 GroupBy。",
                        "分组元素",
                        dialectName,
                        null);
                }
            }
        }

        private static bool HasGroupingElement(SelectNode select)
        {
            for (int i = 0; i < select.GroupBy.Count; i++)
            {
                if (select.GroupBy[i] is GroupingElementNode)
                {
                    return true;
                }
            }

            return false;
        }

        private static List<ColumnNode> CollectGroupingColumns(SelectNode select)
        {
            List<ColumnNode> columns = new List<ColumnNode>();
            for (int i = 0; i < select.GroupBy.Count; i++)
            {
                GroupingElementNode element = select.GroupBy[i] as GroupingElementNode;
                if (element == null)
                {
                    ColumnNode plain = select.GroupBy[i] as ColumnNode;
                    if (plain != null)
                    {
                        columns.Add(plain);
                    }

                    continue;
                }

                for (int k = 0; k < element.Columns.Count; k++)
                {
                    ColumnNode each = element.Columns[k] as ColumnNode;
                    if (each != null)
                    {
                        columns.Add(each);
                    }
                }

                for (int s = 0; s < element.Sets.Count; s++)
                {
                    for (int k = 0; k < element.Sets[s].Count; k++)
                    {
                        ColumnNode each = element.Sets[s][k] as ColumnNode;
                        if (each != null)
                        {
                            columns.Add(each);
                        }
                    }
                }
            }

            return columns;
        }

        private static bool ContainsSameColumn(List<ColumnNode> columns, ColumnNode column)
        {
            for (int i = 0; i < columns.Count; i++)
            {
                ColumnNode each = columns[i];
                if (string.Equals(each.ColumnName ?? "", column.ColumnName ?? "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(each.Alias ?? "", column.Alias ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsGrouping(SqlNodeBase node)
        {
            return CountGroupingCalls(node) > 0;
        }

        private static bool ContainsGroupingInItems(SelectNode select)
        {
            for (int i = 0; i < select.Items.Count; i++)
            {
                if (ContainsGrouping(select.Items[i].Expression))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsGroupingInOrderBy(SelectNode select)
        {
            for (int i = 0; i < select.OrderBy.Count; i++)
            {
                if (ContainsGrouping(select.OrderBy[i].Expression))
                {
                    return true;
                }
            }

            return false;
        }

        private static void CollectGroupingCallsInItemsHavingOrderBy(SelectNode select, List<FunctionNode> output)
        {
            for (int i = 0; i < select.Items.Count; i++)
            {
                CollectGroupingCalls(select.Items[i].Expression, output);
            }

            CollectGroupingCalls(select.Having, output);

            for (int i = 0; i < select.OrderBy.Count; i++)
            {
                CollectGroupingCalls(select.OrderBy[i].Expression, output);
            }
        }

        private static int CountGroupingCalls(SqlNodeBase node)
        {
            if (node == null)
            {
                return 0;
            }

            int count = 0;
            FunctionNode function = node as FunctionNode;
            if (function != null && function.Function == SqlFunction.Grouping)
            {
                count++;
            }

            foreach (SqlNodeBase child in node.GetChildren())
            {
                count += CountGroupingCalls(child);
            }

            return count;
        }

        private static void CollectGroupingCalls(SqlNodeBase node, List<FunctionNode> output)
        {
            if (node == null)
            {
                return;
            }

            FunctionNode function = node as FunctionNode;
            if (function != null && function.Function == SqlFunction.Grouping)
            {
                output.Add(function);
            }

            foreach (SqlNodeBase child in node.GetChildren())
            {
                CollectGroupingCalls(child, output);
            }
        }
    }
}
