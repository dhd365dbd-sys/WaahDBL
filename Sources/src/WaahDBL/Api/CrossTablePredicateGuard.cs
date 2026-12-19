using System;
using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// <b>多表 DML 的「跨表关联」判据</b>（唯一实现）。
    /// <para>
    /// <b>为什么要有这个类</b>：UPDATE 侧与 DELETE 侧各有一份一模一样的判据
    /// （`HasCrossTablePredicate` / `IsCrossTableComparison`）—— B26 修 UPDATE 时
    /// DELETE 侧原封不动，正是 P-01「一个不变式、多个出口只修一处」。
    /// 收口到这里后，两侧只剩一行转发。
    /// </para>
    /// <para>
    /// <b>判据</b>：一棵条件树里是否存在「同一个比较谓词，一侧引用目标表、另一侧引用其他表」。
    /// 两种形态都认：
    /// <list type="bullet">
    /// <item>比较运算符两侧是算术表达式：<c>o.A + 1 = d.B</c>；</item>
    /// <item>IN 子查询：<c>o.Id IN (SELECT l.OrderId FROM OrderLine l)</c>。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>安全边界（不能放宽的部分）</b>：只对<b>比较运算符</b>
    /// （<c>= &lt;&gt; &lt; &lt;= &gt; &gt;=</c>）这么做。<c>AND</c> / <c>OR</c> <b>不</b>算 ——
    /// 否则 <c>o.A = 1 AND d.B = 5</c> 这种「两个互不相干的过滤」会被误判成关联，
    /// 把笛卡尔积更新放过去（那才是这个守卫存在的理由）。
    /// </para>
    /// </summary>
    internal static class CrossTablePredicateGuard
    {
        /// <summary>
        /// 判断一棵条件树里是否存在目标表与其他表之间的跨表关联。
        /// </summary>
        /// <param name="node">条件树（可为 null）。</param>
        /// <param name="targetAlias">目标表别名。</param>
        internal static bool Has(SqlNodeBase node, string targetAlias)
        {
            if (node == null)
            {
                return false;
            }

            // ① IN 子查询：`o.Id IN (SELECT l.OrderId FROM OrderLine l)`
            InSubqueryNode inSubquery = node as InSubqueryNode;
            if (inSubquery != null)
            {
                HashSet<string> operand = new HashSet<string>(StringComparer.Ordinal);
                CollectAliases(inSubquery.Operand, operand);

                if (operand.Contains(targetAlias))
                {
                    HashSet<string> inner = new HashSet<string>(StringComparer.Ordinal);
                    CollectAliases(inSubquery.SubQuery, inner);

                    // ★ 判据用「子查询有没有 FROM 表」，**不是**「子查询里的别名是否非目标表」：                    //   `db.From<OrderLine>()` 这种单表无别名的写法，列别名为空，
                    //   按别名判会把最常见的关联写法又判成「无关联」（B26 的例子正是它）。
                    //   `SELECT 1`（无 FROM）仍然不算关联 —— 那种写法确实没有任何跨表信息。
                    if (inner.Count > 0 || inSubquery.SubQuery.From != null)
                    {
                        return true;
                    }
                }

                return false;
            }

            BinaryNode binary = node as BinaryNode;
            if (binary != null)
            {
                // ② 比较类运算符：两侧各自收集别名，一侧目标表 / 另一侧非目标表 ⇒ 关联。
                if (IsComparisonOperator(binary.Operator) && IsCrossTableComparison(binary, targetAlias))
                {
                    return true;
                }

                return Has(binary.Left, targetAlias) || Has(binary.Right, targetAlias);
            }

            // ③ NOT 包裹的子树（语义上仍是同一个条件树）。
            UnaryNode unary = node as UnaryNode;
            if (unary != null)
            {
                return Has(unary.Operand, targetAlias);
            }

            return false;
        }

        /// <summary>
        /// 不锚定目标表的版本：条件树里是否存在「<b>任意两张不同表</b>之间」的关联谓词。
        /// <para>
        /// 与 <see cref="Has"/> 的分工：那个问「目标表有没有连上别的表」（多表 DML），
        /// 这个问「这些表之间有没有关联」（逗号连接形态的合法性校验，
        /// 调用方 <c>MultiTableShapeClassifier</c>）。
        /// </para>
        /// <para>
        /// ★ <b>B26 / D313 收口</b>：本方法并入后，全库只剩这一份「跨表关联」判据 ——
        /// 此前是四份（UPDATE / DELETE / <c>SqlNodeInspector</c> / 各自的 <c>IsCrossTableComparison</c>），
        /// 修一处漏三处。
        /// </para>
        /// </summary>
        internal static bool HasAny(SqlNodeBase node)
        {
            if (node == null)
            {
                return false;
            }

            InSubqueryNode inSubquery = node as InSubqueryNode;
            if (inSubquery != null)
            {
                HashSet<string> operand = new HashSet<string>(StringComparer.Ordinal);
                CollectAliases(inSubquery.Operand, operand);

                if (operand.Count > 0)
                {
                    HashSet<string> inner = new HashSet<string>(StringComparer.Ordinal);
                    CollectAliases(inSubquery.SubQuery, inner);

                    if (inner.Count > 0 || inSubquery.SubQuery.From != null)
                    {
                        return true;
                    }
                }

                return false;
            }

            UnaryNode unary = node as UnaryNode;
            if (unary != null)
            {
                return HasAny(unary.Operand);
            }

            BinaryNode binary = node as BinaryNode;
            if (binary != null)
            {
                if (IsComparisonOperator(binary.Operator))
                {
                    HashSet<string> left = new HashSet<string>(StringComparer.Ordinal);
                    HashSet<string> right = new HashSet<string>(StringComparer.Ordinal);

                    CollectAliases(binary.Left, left);
                    CollectAliases(binary.Right, right);

                    // 同一谓词两侧出现**不同**的非空别名 ⇒ 跨表关联。
                    foreach (string l in left)
                    {
                        foreach (string r in right)
                        {
                            if (l != r)
                            {
                                return true;
                            }
                        }
                    }
                }

                return HasAny(binary.Left) || HasAny(binary.Right);
            }

            return false;
        }

        /// <summary>比较类运算符白名单（<c>AND</c> / <c>OR</c> / 算术符都<b>不在</b>其中）。</summary>
        private static bool IsComparisonOperator(BinaryOperator op)
        {
            return op == BinaryOperator.Equal
                || op == BinaryOperator.NotEqual
                || op == BinaryOperator.LessThan
                || op == BinaryOperator.LessThanOrEqual
                || op == BinaryOperator.GreaterThan
                || op == BinaryOperator.GreaterThanOrEqual;
        }

        /// <summary>
        /// 一个二元比较是否「一侧引用目标表、另一侧引用其他表」。
        /// <para>用「子树里出现过的表别名集合」判，因此 <c>o.A + 1 = d.B</c> 这类算术形态也认。</para>
        /// </summary>
        private static bool IsCrossTableComparison(BinaryNode binary, string targetAlias)
        {
            HashSet<string> left = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> right = new HashSet<string>(StringComparer.Ordinal);

            CollectAliases(binary.Left, left);
            CollectAliases(binary.Right, right);

            return (left.Contains(targetAlias) && HasNonTarget(right, targetAlias))
                || (right.Contains(targetAlias) && HasNonTarget(left, targetAlias));
        }

        /// <summary>集合里是否有<b>非</b>目标表的别名（空串别名不算：未限定列的归属由调用方决定）。</summary>
        private static bool HasNonTarget(HashSet<string> aliases, string targetAlias)
        {
            foreach (string alias in aliases)
            {
                if (!string.IsNullOrEmpty(alias) && alias != targetAlias)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 递归收集一棵子树里出现过的<b>列的表别名</b>（未限定列不收）。
        /// <para>用 <see cref="SqlNodeBase.GetChildren"/> 通用遍历，不为每种节点各写一遍。</para>
        /// </summary>
        private static void CollectAliases(SqlNodeBase node, HashSet<string> into)
        {
            if (node == null)
            {
                return;
            }

            ColumnNode column = node as ColumnNode;
            if (column != null)
            {
                if (!string.IsNullOrEmpty(column.Alias))
                {
                    into.Add(column.Alias);
                }

                return;
            }

            foreach (SqlNodeBase child in node.GetChildren())
            {
                CollectAliases(child, into);
            }
        }
    }
}
