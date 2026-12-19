using System;
using System.Collections.Generic;
using System.Linq.Expressions;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 键成员采集器：从排序键 / 分组键 / 投影 lambda 里收集「表实体类型 + 成员名」引用。
    /// <para>
    /// <b>为什么名字里没有 Guard</b>：本类原名 <c>OrderKeyProjectionGuard</c>，V36 时承担
    /// 「排序键必须落在投影列表内」的构建期门禁。那道门禁在 V46/D95 已<b>整体退役</b> ——
    /// 它援引的四条数据库错误（SS 145 / ORA-01791 / PG must appear / MySQL 3065）全是
    /// <b>DISTINCT 专属</b>，V46 之后 <c>Distinct</c> 只能出现在投影链上，由
    /// <c>ProjectionBuilder</c> 的「已 <c>Distinct</c> / <c>TopN</c> ⇒ 不许按源表列排序」精确覆盖。
    /// 门禁退役后本类只剩「采集」这一职责，继续叫 Guard 会让人误以为还有一道排序守卫。
    /// </para>
    /// <para>
    /// <b>为什么在表达式层采集</b>：两侧用的是同一批 lambda 参数类型，与参数名（别名）无关，
    /// 判据既精确又稳定；改查 SqlNode 树则要维护一份「持有子节点的全部类型」的递归清单
    /// （漏一个类型 = 静默漏检）。
    /// </para>
    /// <para>
    /// <b>判据</b>：把表达式里出现的「成员引用」收成集合（<c>参数类型 + 成员名</c>）；
    /// 投影体是整实体（裸参数，如 <c>o =&gt; o</c> 或 <c>new { Order = o }</c>）时，
    /// 该类型的所有成员一律视为已出现。
    /// </para>
    /// <para>
    /// <b>未知形态的处理</b>：<see cref="Collect(Expression, IList{MemberRef}, IList{Type})"/>
    /// 对未列出的表达式形态<b>不报错也不猜测</b>，直接跳过（保守放行）。新增可出现在键/投影里的
    /// 表达式形态时必须同步补分支 —— 与 <see cref="SqlNode.SqlNodeInspector"/> 的同步纪律一致。
    /// </para>
    /// </summary>
    internal static class KeyMemberCollector
    {
        /// <summary>
        /// 从排序键 lambda 里取出「一个元素 = 一个排序键」的元素表达式列表（已剥 Convert）。
        /// <para>
        /// 体是 <c>new object[]{ … }</c> 时取各元素；不是数组字面量时返回<b>空列表</b>
        /// —— 形态错误由翻译器统一报出，本方法不重复报错（避免两处文案漂移）。
        /// </para>
        /// </summary>
        internal static IList<Expression> ExtractKeyElements(LambdaExpression lambda)
        {
            IList<Expression> elements = new List<Expression>();
            if (lambda == null)
            {
                return elements;
            }

            NewArrayExpression array = StripConvert(lambda.Body) as NewArrayExpression;
            if (array == null || array.NodeType != ExpressionType.NewArrayInit)
            {
                return elements;
            }

            for (int i = 0; i < array.Expressions.Count; i++)
            {
                elements.Add(StripConvert(array.Expressions[i]));
            }

            return elements;
        }

        // ─────────────────────────── 表达式采集 ───────────────────────────
        // 采集逻辑对 <see cref="GroupKeyProjectionGuard"/> 同样开放（internal）：
        // 「一个表实体成员引用 = (参数类型, 成员名)」这条语义只允许有一个来源，
        // 否则分组门禁的采集口径会与这里各漂各的。

        internal static void Collect(Expression expr, IList<MemberRef> members, IList<Type> wholeTypes)
        {
            Collect(expr, members, wholeTypes, false);
        }

        /// <param name="expr">待采集的表达式子树。</param>
        /// <param name="members">收集到的「表实体类型 + 成员名」引用。</param>
        /// <param name="wholeTypes">收集到的「整实体出现」的类型。</param>
        /// <param name="skipContainers">
        /// true 时遇到「内部成员不参与本层采集」的调用整棵跳过 —— 即聚合容器
        /// （聚合内部的列不需要出现在 GROUP BY 里）与 <c>Sql.Func.Grouping</c>
        /// （实参由 <see cref="GroupingFunctionGuard"/> 用更精确的列判据校验）。
        /// 判据在 <see cref="GroupKeyProjectionGuard.IsSkippedInBareCollection"/>，
        /// 排序侧恒传 false。
        /// </param>
        internal static void Collect(
            Expression expr, IList<MemberRef> members, IList<Type> wholeTypes, bool skipContainers)
        {
            if (expr == null)
            {
                return;
            }

            expr = StripConvert(expr);

            // 裸参数 = 整实体（o => o / new { Order = o }）⇒ 该类型所有成员都算已投影。
            ParameterExpression parameter = expr as ParameterExpression;
            if (parameter != null)
            {
                if (!ContainsType(wholeTypes, parameter.Type))
                {
                    wholeTypes.Add(parameter.Type);
                }

                return;
            }

            MemberExpression member = expr as MemberExpression;
            if (member != null)
            {
                Expression ownerExpr = StripConvert(member.Expression);
                ParameterExpression owner = ownerExpr as ParameterExpression;
                if (owner != null)
                {
                    // ⚠️ 形如 <c>o.M</c>：只记「o 的 M」这一项，**绝不能**顺手把 o 记进
                    // wholeTypes —— 那会把「投影了 o.M」误读成「投影了整实体 o」，
                    // 于是任何排序键都被放行，校验静默失效（本文件首版即踩此坑，测试逮住）。
                    if (!ContainsMember(members, owner.Type, member.Member.Name))
                    {
                        members.Add(new MemberRef(owner.Type, member.Member.Name));
                    }

                    return;
                }

                // 形如 o.A.B（多级成员）：继续向下收（.A 也是被引用的成员）。
                Collect(ownerExpr, members, wholeTypes, skipContainers);
                return;
            }

            MemberInitExpression memberInit = expr as MemberInitExpression;
            if (memberInit != null)
            {
                Collect(memberInit.NewExpression, members, wholeTypes, skipContainers);
                for (int i = 0; i < memberInit.Bindings.Count; i++)
                {
                    MemberAssignment assignment = memberInit.Bindings[i] as MemberAssignment;
                    if (assignment != null)
                    {
                        Collect(assignment.Expression, members, wholeTypes, skipContainers);
                    }
                }

                return;
            }

            NewExpression newExpr = expr as NewExpression;
            if (newExpr != null)
            {
                for (int i = 0; i < newExpr.Arguments.Count; i++)
                {
                    Collect(newExpr.Arguments[i], members, wholeTypes, skipContainers);
                }

                return;
            }

            NewArrayExpression arrayExpr = expr as NewArrayExpression;
            if (arrayExpr != null)
            {
                for (int i = 0; i < arrayExpr.Expressions.Count; i++)
                {
                    Collect(arrayExpr.Expressions[i], members, wholeTypes, skipContainers);
                }

                return;
            }

            MethodCallExpression call = expr as MethodCallExpression;
            if (call != null)
            {
                // 「内部成员不参与本层采集」的调用整棵跳过（聚合容器 + Grouping，见 IsSkippedInBareCollection）。
                if (skipContainers && GroupKeyProjectionGuard.IsSkippedInBareCollection(call))
                {
                    return;
                }

                Collect(call.Object, members, wholeTypes, skipContainers);
                for (int i = 0; i < call.Arguments.Count; i++)
                {
                    Collect(call.Arguments[i], members, wholeTypes, skipContainers);
                }

                return;
            }

            BinaryExpression binary = expr as BinaryExpression;
            if (binary != null)
            {
                Collect(binary.Left, members, wholeTypes, skipContainers);
                Collect(binary.Right, members, wholeTypes, skipContainers);
                return;
            }

            UnaryExpression unary = expr as UnaryExpression;
            if (unary != null)
            {
                Collect(unary.Operand, members, wholeTypes, skipContainers);
                return;
            }

            ConditionalExpression conditional = expr as ConditionalExpression;
            if (conditional != null)
            {
                Collect(conditional.Test, members, wholeTypes, skipContainers);
                Collect(conditional.IfTrue, members, wholeTypes, skipContainers);
                Collect(conditional.IfFalse, members, wholeTypes, skipContainers);
                return;
            }

            // 其余形态（常量、闭包变量、ListInit、索引器…）不含「表实体成员」引用，
            // 或形态不在本采集器覆盖面内 ⇒ 跳过（保守放行）。
        }

        private static Expression StripConvert(Expression node)
        {
            if (node == null)
            {
                return null;
            }

            while (node.NodeType == ExpressionType.Convert || node.NodeType == ExpressionType.ConvertChecked)
            {
                node = ((UnaryExpression)node).Operand;
            }

            return node;
        }

        internal static bool ContainsType(IList<Type> types, Type type)
        {
            for (int i = 0; i < types.Count; i++)
            {
                if (types[i] == type)
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool ContainsMember(IList<MemberRef> members, Type type, string name)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Type == type
                    && string.Equals(members[i].Name, name, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>一个「表实体类型 + 成员名」引用。</summary>
        internal sealed class MemberRef
        {
            internal MemberRef(Type type, string name)
            {
                Type = type;
                Name = name;
            }

            internal Type Type { get; private set; }

            internal string Name { get; private set; }
        }
    }
}
