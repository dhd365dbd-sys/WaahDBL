using System;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 构建期门禁（V44）：<b>集合运算的括号化操作数在「不许括号」的方言上不可表达</b> ——
    /// 仅对 <see cref="SetOperationGroupingModel.FlatNoParentheses"/> 的方言生效（当前 = SQLite）。
    /// <para>
    /// 判据与渲染器<b>同源</b>（都走 <see cref="SetOperationParenthesisRules.NeedParentheses"/>）：
    /// 组装一个 <see cref="SetOperationNode"/> 时，若某个操作数在<b>本方言下必须加括号</b>，
    /// 而本方言的集合运算文法里根本没有括号档，则抛。
    /// </para>
    /// <para>
    /// 为什么只在构建期拦：SQLite 原文「the components of a compound SELECT must be
    /// <b>simple SELECT statements</b>」是<b>语法</b>约束，放过去只会得到一条一定跑不通的 SQL；
    /// 而本项目铁律是「构建期否决，不静默降级」。其余四家要么有括号档（SS/PG/MySQL/Oracle），
    /// 要么判据本身不会要求括号，故只对 <c>FlatNoParentheses</c> 档生效。
    /// </para>
    /// <para>
    /// 调用点：<c>SetOperationBuilder.Combine</c>（集合链唯一的入链点）。
    /// CTE 侧无需接线 —— <c>CteBody</c> 的每个体都必须是单查询（<c>IProjectionNode</c>），
    /// 左倾链的右操作数恒为叶子，永不触发本门禁。
    /// </para>
    /// </summary>
    internal static class SetOperationParenthesisGuard
    {
        /// <summary>异常上的能力标签。</summary>
        private const string Feature = "集合运算括号";

        /// <summary>
        /// 校验：即将组装的一层集合运算，其左/右操作数是否在本方言下"必须加括号却无从可加"。
        /// </summary>
        /// <param name="left">左操作数节点。</param>
        /// <param name="parent">本层的算子。</param>
        /// <param name="right">右操作数节点。</param>
        /// <param name="dialect">目标方言。</param>
        internal static void Require(SqlNodeBase left, SetOperation parent, SqlNodeBase right, IDialect dialect)
        {
            if (dialect == null)
            {
                return;
            }

            if (SetOperationParenthesisRules.ResolveModel(dialect) != SetOperationGroupingModel.FlatNoParentheses)
            {
                return;
            }

            CheckOperand(left, parent, true, dialect);
            CheckOperand(right, parent, false, dialect);
        }

        private static void CheckOperand(SqlNodeBase operand, SetOperation parent, bool isLeft, IDialect dialect)
        {
            SetOperationNode nested = operand as SetOperationNode;
            if (nested == null)
            {
                return;
            }

            if (!SetOperationParenthesisRules.NeedParentheses(
                    nested.Operation,
                    parent,
                    isLeft,
                    SetOperationGroupingModel.FlatNoParentheses))
            {
                return;
            }

            throw new NotSupportedException(
                "方言 " + dialect.Name + " 的集合运算文法里没有括号档 —— "
                + "「(`…`) " + OpName(parent) + " (`…`)」这种显式分组写法在 " + dialect.Name + " 上无法表达"
                + "（原文：the components of a compound SELECT must be simple SELECT statements）。"
                + "当前查询需要把 " + OpName(parent) + " 的"
                + (isLeft ? "左" : "右") + "操作数（一个 " + OpName(nested.Operation)
                + " 集合运算）单独分组。请在 " + dialect.Name + " 上改写："
                + "把该操作数先投影成单查询再参与集合运算，或调整算子顺序使分组等价"
                + "（同一算子的左倾链可直接平铺，无需改写）。",
                Feature,
                dialect.Name,
                null);
        }

        private static string OpName(SetOperation operation)
        {
            switch (operation)
            {
                case SetOperation.Union: return "UNION";
                case SetOperation.UnionAll: return "UNION ALL";
                case SetOperation.Intersect: return "INTERSECT";
                case SetOperation.Except: return "EXCEPT";
                default: return operation.ToString();
            }
        }
    }
}
