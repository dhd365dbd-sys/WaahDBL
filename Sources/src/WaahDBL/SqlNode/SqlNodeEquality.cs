using System;
using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 排序键的结构等价比较（服务于 ORDER BY 键级幂等去重）。
    /// <para>
    /// <b>背景</b>：<c>OrderBy</c> 是追加语义，同一 builder 重复调用同一列会拼成
    /// <c>ORDER BY id, id</c>。SQL Server 把「ORDER BY 列表里同一列出现多次」判为错误
    /// （"A column has been specified more than once in the order by list"），
    /// 而 PG / MySQL / Oracle 全部容忍——同一段代码换库才炸。
    /// 修复方式是在追加处做<b>键级幂等</b>：与已有排序键<b>结构等价</b>的新键直接跳过，
    /// 于是 <c>ORDER BY a, a</c> 等价收敛为 <c>ORDER BY a</c>，且不破坏「数组字面量多键」。
    /// </para>
    /// <para>
    /// <b>为什么放核心层（SqlNode）</b>：排序键是方言无关的纯数据结构，比较不依赖渲染；
    /// 渲染是确定性的，结构等价 ⇒ 渲染产物逐字节相同 ⇒ <c>a, a</c> 与 <c>a</c> 语义无差。
    /// </para>
    /// <para>
    /// <b>保守策略</b>：遇到未覆盖的节点类型（未来新增）返回 false（视为不等价、不去重），
    /// 宁可留下「重复排序键」也不误删两个本不同的键——去重是纯优化，误删才是语义破坏。
    /// </para>
    /// </summary>
    internal static class SqlNodeEquality
    {
        /// <summary>两个排序项是否结构等价（方向 + NULL 排位 + 排序表达式）。</summary>
        internal static bool Equivalent(OrderByItem a, OrderByItem b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a == null || b == null)
            {
                return false;
            }

            return a.Descending == b.Descending
                && a.NullPosition == b.NullPosition
                && Equivalent(a.Expression, b.Expression);
        }

        /// <summary>两个值表达式节点是否结构等价。</summary>
        internal static bool Equivalent(SqlNodeBase a, SqlNodeBase b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a == null || b == null || a.GetType() != b.GetType())
            {
                return false;
            }

            // 按具体类型分派；未列出的类型走底部保守分支（false）。
            ColumnNode columnA = a as ColumnNode;
            if (columnA != null)
            {
                ColumnNode columnB = (ColumnNode)b;
                return string.Equals(columnA.Alias, columnB.Alias, StringComparison.Ordinal)
                    && string.Equals(columnA.ColumnName, columnB.ColumnName, StringComparison.Ordinal);
            }

            LiteralNode literalA = a as LiteralNode;
            if (literalA != null)
            {
                LiteralNode literalB = (LiteralNode)b;
                return Equals(literalA.Value, literalB.Value);
            }

            ParamNode paramA = a as ParamNode;
            if (paramA != null)
            {
                ParamNode paramB = (ParamNode)b;
                return string.Equals(paramA.Name, paramB.Name, StringComparison.Ordinal)
                    && paramA.DbType == paramB.DbType
                    && paramA.Size == paramB.Size
                    && paramA.Precision == paramB.Precision
                    && paramA.Scale == paramB.Scale;
            }

            BinaryNode binaryA = a as BinaryNode;
            if (binaryA != null)
            {
                BinaryNode binaryB = (BinaryNode)b;
                return binaryA.Operator == binaryB.Operator
                    && Equivalent(binaryA.Left, binaryB.Left)
                    && Equivalent(binaryA.Right, binaryB.Right);
            }

            UnaryNode unaryA = a as UnaryNode;
            if (unaryA != null)
            {
                UnaryNode unaryB = (UnaryNode)b;
                return unaryA.Operator == unaryB.Operator
                    && Equivalent(unaryA.Operand, unaryB.Operand);
            }

            FunctionNode functionA = a as FunctionNode;
            if (functionA != null)
            {
                FunctionNode functionB = (FunctionNode)b;
                return functionA.Function == functionB.Function
                    && EquivalentList(functionA.Arguments, functionB.Arguments);
            }

            AggregateNode aggregateA = a as AggregateNode;
            if (aggregateA != null)
            {
                AggregateNode aggregateB = (AggregateNode)b;
                return aggregateA.Kind == aggregateB.Kind
                    && aggregateA.IsDistinct == aggregateB.IsDistinct
                    && Equivalent(aggregateA.Argument, aggregateB.Argument);
            }

            CaseNode caseA = a as CaseNode;
            if (caseA != null)
            {
                CaseNode caseB = (CaseNode)b;
                if (!Equivalent(caseA.Operand, caseB.Operand)
                    || !Equivalent(caseA.Else, caseB.Else)
                    || caseA.Whens.Count != caseB.Whens.Count)
                {
                    return false;
                }

                for (int i = 0; i < caseA.Whens.Count; i++)
                {
                    if (!Equivalent(caseA.Whens[i].Condition, caseB.Whens[i].Condition)
                        || !Equivalent(caseA.Whens[i].Result, caseB.Whens[i].Result))
                    {
                        return false;
                    }
                }

                return true;
            }

            BetweenNode betweenA = a as BetweenNode;
            if (betweenA != null)
            {
                BetweenNode betweenB = (BetweenNode)b;
                return betweenA.Negated == betweenB.Negated
                    && Equivalent(betweenA.Operand, betweenB.Operand)
                    && Equivalent(betweenA.Low, betweenB.Low)
                    && Equivalent(betweenA.High, betweenB.High);
            }

            InNode inA = a as InNode;
            if (inA != null)
            {
                InNode inB = (InNode)b;
                return inA.Negated == inB.Negated
                    && Equivalent(inA.Operand, inB.Operand)
                    && EquivalentList(inA.Values, inB.Values);
            }

            LikeNode likeA = a as LikeNode;
            if (likeA != null)
            {
                LikeNode likeB = (LikeNode)b;
                return likeA.Negated == likeB.Negated
                    && likeA.EscapeChar == likeB.EscapeChar
                    && Equivalent(likeA.Operand, likeB.Operand)
                    && Equivalent(likeA.Pattern, likeB.Pattern);
            }

            BooleanValueNode boolA = a as BooleanValueNode;
            if (boolA != null)
            {
                BooleanValueNode boolB = (BooleanValueNode)b;
                return boolA.Negated == boolB.Negated
                    && Equivalent(boolA.Operand, boolB.Operand);
            }

            RawNode rawA = a as RawNode;
            if (rawA != null)
            {
                RawNode rawB = (RawNode)b;
                return string.Equals(rawA.Sql, rawB.Sql, StringComparison.Ordinal)
                    && EquivalentList(rawA.Parameters, rawB.Parameters);
            }

            if (a is CountStarNode || a is FalseNode)
            {
                // 无字段的标记节点：类型相同即等价。
                return true;
            }

            StringAggNode stringAggA = a as StringAggNode;
            if (stringAggA != null)
            {
                StringAggNode stringAggB = (StringAggNode)b;
                return string.Equals(stringAggA.Separator, stringAggB.Separator, StringComparison.Ordinal)
                    && Equivalent(stringAggA.Argument, stringAggB.Argument)
                    && EquivalentOrderByList(stringAggA.SortKeys, stringAggB.SortKeys);
            }

            WindowNode windowA = a as WindowNode;
            if (windowA != null)
            {
                WindowNode windowB = (WindowNode)b;
                if (windowA.Function != windowB.Function
                    || !EquivalentList(windowA.Arguments, windowB.Arguments)
                    || !EquivalentList(windowA.PartitionBy, windowB.PartitionBy)
                    || !EquivalentOrderByList(windowA.OrderBy, windowB.OrderBy))
                {
                    return false;
                }

                return EquivalentFrame(windowA.Frame, windowB.Frame);
            }

            ScalarSubqueryNode scalarA = a as ScalarSubqueryNode;
            if (scalarA != null)
            {
                ScalarSubqueryNode scalarB = (ScalarSubqueryNode)b;
                return EquivalentSelect(scalarA.SubQuery, scalarB.SubQuery);
            }

            // 其余（ExistsNode / InSubqueryNode 等含完整 SELECT 的节点，或未来新增类型）：
            // 保守返回 false，不做深比较，避免误判为等价。
            return false;
        }

        private static bool EquivalentList<T>(IList<T> a, IList<T> b) where T : SqlNodeBase
        {
            if (a == null || b == null)
            {
                return ReferenceEquals(a, b);
            }

            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!Equivalent(a[i], b[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool EquivalentOrderByList(IList<OrderByItem> a, IList<OrderByItem> b)
        {
            if (a == null || b == null)
            {
                return ReferenceEquals(a, b);
            }

            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!Equivalent(a[i], b[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool EquivalentFrame(WindowFrameSpec a, WindowFrameSpec b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a == null || b == null)
            {
                return false;
            }

            return EquivalentBound(a.Start, b.Start) && EquivalentBound(a.End, b.End);
        }

        private static bool EquivalentBound(WindowFrameBound a, WindowFrameBound b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a == null || b == null)
            {
                return false;
            }

            return a.Kind == b.Kind && a.Offset == b.Offset;
        }

        // 含完整 SELECT 的排序键（EXISTS / IN 子查询）极罕见；保守不去重，直接返回不等价。
        private static bool EquivalentSelect(SelectNode a, SelectNode b)
        {
            return ReferenceEquals(a, b);
        }
    }
}
