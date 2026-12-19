using System;
using System.Collections.Generic;
using System.Reflection;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>AST 子节点契约</b>（V89 B1）：每个非叶子节点都必须实现 <c>GetChildren()</c>。
    /// <para>
    /// 这条契约存在的唯一理由是「让遍历不再靠人工同步」。此前
    /// <c>SqlNodeInspector.WalkCteReferences</c> 有 25 个 <c>as</c> 分支、
    /// <c>SqlNodeEquality</c> 有 18 个，注释里写着「新增节点类型时必须同步补分支」——
    /// 而这条注释铁律<b>已经漏了三次</b>（UpsertNode 整个没分支、WindowNode.OrderBy 没递归、
    /// SetOperationNode 的 With 被跳过），漏改是<b>静默</b>的：少收集一个 CTE 引用 ⇒
    /// 悬空引用放行 ⇒ 渲染出一条引用不存在 CTE 的 SQL。
    /// </para>
    /// <para>
    /// 本文件把「记得补」变成红灯：新增节点类型若不 override <c>GetChildren</c>，
    /// 除非它被显式加进下面的叶子白名单，否则测试立刻失败。
    /// </para>
    /// </summary>
    public class SqlNodeChildrenContractTests
    {
        /// <summary>
        /// 真正的叶子节点：没有任何 <c>SqlNodeBase</c> 类型的子字段。
        /// <para>
        /// ★ 新增节点时<b>不要</b>往这里加 —— 先确认它真的没有子节点。
        /// 这个白名单的作用是「让沉默的漏实现变成一个需要人主动决定的选择」。
        /// </para>
        /// </summary>
        private static readonly HashSet<Type> Leaves = new HashSet<Type>
        {
            typeof(ColumnNode),
            typeof(LiteralNode),
            typeof(ParamNode),
            typeof(CountStarNode),
            typeof(FalseNode),
            typeof(DefaultValueNode)
        };

        /// <summary>
        /// <b>非叶子节点必须 override <c>GetChildren</c></b>。
        /// <para>
        /// 判据是「方法的声明类型不是 <see cref="SqlNodeBase"/>」——
        /// 只要节点自己写了 override，编译器保证它返回的是可用的序列（哪怕是空）。
        /// </para>
        /// </summary>
        [Fact]
        public void 非叶子节点都必须实现GetChildren()
        {
            List<string> missing = new List<string>();
            int total = 0;

            foreach (Type type in typeof(SqlNodeBase).Assembly.GetTypes())
            {
                if (!typeof(SqlNodeBase).IsAssignableFrom(type) || type.IsAbstract || type == typeof(SqlNodeBase))
                {
                    continue;
                }

                total++;

                if (Leaves.Contains(type))
                {
                    continue;
                }

                MethodInfo method = type.GetMethod(
                    "GetChildren", BindingFlags.Instance | BindingFlags.NonPublic);

                if (method == null || method.DeclaringType == typeof(SqlNodeBase))
                {
                    missing.Add(type.Name);
                }
            }

            // 防「反射没找到任何类型」导致的假绿。
            Assert.True(total >= 30, "只找到 " + total + " 个节点类型，反射可能没扫到程序集。");

            Assert.True(
                missing.Count == 0,
                "以下节点没有实现 GetChildren（结构遍历会漏掉它们的子树）：" + string.Join("、", missing));
        }

        /// <summary>
        /// <b>UpsertNode 的子树必须能被遍历到</b> —— 这是原 25 分支里<b>完全缺失</b>的一类。
        /// <para>
        /// 修复前的后果：<c>UpsertBuilder</c> 里用 <c>FromNode(cteName, alias)</c> 做目标/源表时，
        /// 「语句引用了 CTE 但没有定义」这道守卫<b>永远不触发</b>（收集结果恒为空），
        /// 于是可以渲染出一条引用不存在 CTE 的 UPSERT。
        /// </para>
        /// </summary>
        [Fact]
        public void UpsertNode的子查询能被CTE遍历看到()
        {
            FromNode target = new FromNode("target_cte", "t");
            FromNode source = new FromNode("source_cte", "s");

            UpsertNode node = new UpsertNode(
                target,
                new List<ColumnNode>(),
                new List<IList<SqlNodeBase>>(),
                new List<ColumnNode>(),
                new List<SetAssignment>(),
                false,
                false,
                source);

            List<string> references = new List<string>();
            SqlNodeInspector.CollectCteReferences(node, references);

            Assert.Contains("target_cte", references);
            Assert.Contains("source_cte", references);
        }

        /// <summary>
        /// <b>子节点的顺序必须稳定</b>：LEFT 在 RIGHT 之前、条件在结果之前。
        /// <para>
        /// 顺序是语义的一部分（结构等价比较、CTE 首次出现顺序都依赖它）。
        /// 这里用集合运算与二元表达式两个最小节点钉住「左→右」。
        /// </para>
        /// </summary>
        [Fact]
        public void Children的顺序是左到右()
        {
            ColumnNode left = new ColumnNode("t", "a");
            ColumnNode right = new ColumnNode("t", "b");

            BinaryNode binary = new BinaryNode(BinaryOperator.Equal, left, right);
            List<SqlNodeBase> children = new List<SqlNodeBase>(binary.GetChildren());

            Assert.Equal(2, children.Count);
            Assert.Same(left, children[0]);
            Assert.Same(right, children[1]);

            SetOperationNode setOp = new SetOperationNode(
                new SelectNode(), SetOperation.Union, new SelectNode());
            List<SqlNodeBase> setChildren = new List<SqlNodeBase>(setOp.GetChildren());

            Assert.Same(setOp.Left, setChildren[0]);
            Assert.Same(setOp.Right, setChildren[1]);
        }
    }
}
