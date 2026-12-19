using System;
using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// SqlNode 树的只读结构分析工具。
    /// <para>
    /// <b>为什么单独成类</b>：这类"看 AST 结构回答一个语义问题"的逻辑（如"有没有跨表关联"）
    /// 既不属于渲染（渲染器只负责出文本，且归 provider），也不属于翻译（翻译只管把
    /// <c>Expression</c> 变成 <c>SqlNode</c>）。放在 <c>SqlNode</c> 命名空间下，
    /// 让渲染器与 API 侧都能调，且不产生任何循环依赖。
    /// </para>
    /// <para>
    /// 本类全部为纯静态函数，无状态、不修改传入的节点树。
    /// </para>
    /// </summary>
    public static class SqlNodeInspector
    {
        /// <summary>
        /// 判断一棵条件树里是否存在<b>跨表关联谓词</b>
        /// （形如 <c>a.列 = b.列</c> / <c>a.列 &gt; b.列</c>，两侧别名不同且都非空）。
        /// <para>
        /// 用于多表查询的"逗号形态"合法性校验：声明了多张表却一个 JOIN 都不调时，
        /// 必须有跨表关联条件，否则生成的是笛卡尔积（要笛卡尔积请显式用 <c>CrossJoin</c>）。
        /// </para>
        /// <para>
        /// 递归穿透 <c>And</c> / <c>Or</c> 组合与 <c>Not</c> 一元节点，
        /// 且对比较运算的<b>两侧做类型折叠</b>（<c>o.Id + 1 == d.OrderId</c> 这类
        /// 一侧是表达式的情况同样能识别）——比"只认裸列比较"更贴近真实写法。
        /// </para>
        /// </summary>
        /// <param name="node">条件树根（可为 null，此时返回 false）。</param>
        /// <returns>存在跨表关联谓词返回 true。</returns>
        public static bool HasCrossTablePredicate(SqlNodeBase node)
        {
            // ★ B26 / D313：<b>收口</b>到 <see cref="CrossTablePredicateGuard"/>。
            //   这里原本有第四份「跨表关联」实现（另有 UPDATE / DELETE 两份 + 各自的
            //   IsCrossTableComparison），四份的判据还各不相同：
            //   本份支持「算术两侧 + NOT」，DML 两份只认裸列比较，**都不认 IN 子查询**。
            //   于是同一个 WHERE 在 SELECT 上能过、在多表 DML 上被误拒。
            return CrossTablePredicateGuard.HasAny(node);
        }

        /// <summary>
        /// 判断一个二元节点是否「两侧各自引用不同的表」（= 跨表关联）。
        /// <para>
        /// ⚠️ <b>已不再被 <see cref="HasCrossTablePredicate"/> 使用</b>（判据收口到
        /// <see cref="CrossTablePredicateGuard"/>）。保留仅为兼容可能的外部调用；
        /// 新增逻辑请改 helper，不要在这里加。
        /// </para>
        /// </summary>
        private static bool IsCrossTableComparisonUnused(BinaryNode binary)
        {
            if (!IsComparisonOperator(binary.Operator))
            {
                // 纯算术/逻辑组合本身不是关联谓词；
                // 但它可能是比较的一侧（如 o.Id + 1 == d.OrderId 里的 "o.Id + 1"），
                // 那种情况由上层从比较节点两侧折叠别名来处理，不在这一层返回 true。
                return false;
            }

            string leftAlias = CollectSingleAlias(binary.Left);
            string rightAlias = CollectSingleAlias(binary.Right);

            if (string.IsNullOrEmpty(leftAlias) || string.IsNullOrEmpty(rightAlias))
            {
                return false;
            }

            return leftAlias != rightAlias;
        }

        /// <summary>比较类运算符（只有这些才可能构成"关联谓词"）。</summary>
        private static bool IsComparisonOperator(BinaryOperator op)
        {
            return op == BinaryOperator.Equal
                || op == BinaryOperator.NotEqual
                || op == BinaryOperator.LessThan
                || op == BinaryOperator.LessThanOrEqual
                || op == BinaryOperator.GreaterThan
                || op == BinaryOperator.GreaterThanOrEqual
                || op == BinaryOperator.Like
                || op == BinaryOperator.NotLike;
        }

        /// <summary>
        /// 折叠一棵表达式子树里用到的<b>唯一</b>表别名。
        /// <para>
        /// 返回 null / 空表示"折叠不出唯一别名"，包括两种情形：
        /// ① 子树里没有列引用（纯字面量 / 参数）；
        /// ② 子树里引用了<b>多张</b>不同表（如 <c>a.X + b.Y</c>）——这种子表达式
        /// 本身已经跨表了，但它不是一个"关联谓词"，故不在此处认领。
        /// </para>
        /// </summary>
        private static string CollectSingleAlias(SqlNodeBase node)
        {
            if (node == null)
            {
                return null;
            }

            ColumnNode column = node as ColumnNode;
            if (column != null)
            {
                return column.Alias;
            }

            // ★ V89 B2：改为按 GetChildren 的通用递归。
            //   原来的四分支（Column / Binary / Unary / BooleanValue）漏掉了函数包裹的写法 ——
            //   `WHERE LOWER(a.Name) = LOWER(b.Name)` 两侧都折叠不出别名，
            //   于是被判成「没有跨表关联谓词」，合法的逗号形态被构建期误杀。
            //   现在 FunctionNode / CaseNode / BetweenNode 等容器都能穿透，
            //   判据仍是「子树里只能出现一个别名」，多别名返回 null（它已经是跨表子表达式）。
            string found = null;
            foreach (SqlNodeBase child in node.GetChildren())
            {
                string alias = CollectSingleAlias(child);
                if (alias == null)
                {
                    continue;
                }

                if (found == null)
                {
                    found = alias;
                    continue;
                }

                if (!string.Equals(found, alias, StringComparison.Ordinal))
                {
                    return null;
                }
            }

            return found;
        }

        // ══════════════════════════════════════════════════════════════
        //  CTE 引用扫描（V29 表位统一）
        // ══════════════════════════════════════════════════════════════

        /// <summary>
        /// 遍历节点树，把<b>所有 CTE 引用名</b>逐个回调给 <paramref name="onReference"/>。
        /// <para>
        /// 「引用」= 表位指向一个 CTE 名，有两个来源：
        /// <list type="number">
        /// <item><see cref="FromNode.CteName"/>（FROM 主表 / JOIN 右侧 / 子查询源）</item>
        /// <item><see cref="FromTableRef.CteName"/>（多表逗号形态的表池成员）</item>
        /// </list>
        /// 同一名字出现几处就回调几次，去重是调用方的事。
        /// </para>
        /// <para>
        /// <b>用途一：递归判定。</b>CTE 体里引用了自己的名字 ⇒ 该 CTE 就是递归 CTE
        /// （递归是结构事实、不是用户声明 —— V29 R5）。
        /// <b>用途二：名字存在性守卫。</b>语句里引用到的每个 CTE 名都必须能在同一条语句的
        /// WITH 列表里找到定义，否则构建期抛（否则会渲染出悬空引用）。
        /// </para>
        /// <para>
        /// <b>为什么必须递归到底、且覆盖全部容器类型</b>：漏一处引用 ⇒ 递归判定失真或
        /// 悬空引用放行，两者都产出<b>静默错 SQL</b>。按项目铁律（构建期否决、不静默降级），
        /// 这里按 <c>SqlNode</c> 下「持有子节点的全部类型」逐一显式分派；
        /// <b>新增节点类型时必须同步补分支</b>。未列出的类型（<see cref="LiteralNode"/> /
        /// <see cref="ParamNode"/> / <see cref="ColumnNode"/> / <see cref="CountStarNode"/> /
        /// <see cref="FalseNode"/> / <see cref="RawNode"/> 等）是叶子，无子节点可递归。
        /// </para>
        /// </summary>
        /// <param name="node">树根（null = 什么都不做）。</param>
        /// <param name="onReference">每遇到一处 CTE 引用名调用一次（名字保证非空）。</param>
        public static void WalkCteReferences(SqlNodeBase node, Action<string> onReference)
        {
            if (node == null || onReference == null)
            {
                return;
            }

            WalkCteReferencesCore(node, onReference);
        }

        /// <summary>树里是否存在对 <paramref name="cteName"/> 的引用（Ordinal 比较）。</summary>
        public static bool ReferencesCte(SqlNodeBase node, string cteName)
        {
            if (string.IsNullOrEmpty(cteName))
            {
                return false;
            }

            bool hit = false;
            WalkCteReferences(node, delegate(string name)
            {
                if (string.Equals(name, cteName, StringComparison.Ordinal))
                {
                    hit = true;
                }
            });

            return hit;
        }

        /// <summary>
        /// 把树里引用到的 CTE 名（<b>去重</b>、保持首次出现顺序）追加进 <paramref name="names"/>。
        /// </summary>
        /// <param name="node">树根。</param>
        /// <param name="names">收集容器（追加，不清空）。</param>
        public static void CollectCteReferences(SqlNodeBase node, IList<string> names)
        {
            if (names == null)
            {
                throw new ArgumentNullException("names");
            }

            WalkCteReferences(node, delegate(string name)
            {
                for (int i = 0; i < names.Count; i++)
                {
                    if (string.Equals(names[i], name, StringComparison.Ordinal))
                    {
                        return;
                    }
                }

                names.Add(name);
            });
        }

        /// <summary>
        /// 通用 DFS：先报告<b>本节点自带的引用名</b>，再统一递归 <see cref="SqlNodeBase.GetChildren"/>。
        /// <para>
        /// <b>V89 B1：从 25 个 <c>as</c> 分支改成一条 DFS</b>。原来的显式分派要求
        /// 「新增节点类型时同步补分支」，而这条注释铁律已经漏过三次：
        /// <list type="bullet">
        /// <item><c>UpsertNode</c> 完全没分支 ⇒ UPSERT 的 CTE 引用校验形同虚设；</item>
        /// <item><c>WindowNode.OrderBy</c> 没递归 ⇒ 窗口内排序键里的 CTE 引用看不见；</item>
        /// <item><c>SetOperationNode</c> 只走 Left/Right ⇒ compound 级 <c>With</c> 里的定义被跳过。</item>
        /// </list>
        /// 现在这些缺口由 <c>GetChildren</c> 统一覆盖，新增节点只写一处 override（漏了有反射测试兜底）。
        /// </para>
        /// <para>
        /// <b>引用名只可能挂在 FromNode 上</b>：物理表没有名字可报，CTE 引用以
        /// <c>FromNode.CteName</c> / <c>FromTableRef.CteName</c> 两种形态存在（后者是表池成员），
        /// 所以「报名字」只需要一个类型判断，其余全靠 <c>Children</c>。
        /// </para>
        /// </summary>
        /// <param name="node">当前节点（null 直接返回）。</param>
        /// <param name="onReference">每遇到一处引用名回调一次。</param>
        private static void WalkCteReferencesCore(SqlNodeBase node, Action<string> onReference)
        {
            if (node == null)
            {
                return;
            }

            FromNode from = node as FromNode;
            if (from != null)
            {
                ReportFromReferences(from, onReference);
            }

            foreach (SqlNodeBase child in node.GetChildren())
            {
                WalkCteReferencesCore(child, onReference);
            }
        }

        /// <summary>
        /// 报告一个 FROM 源<b>自己</b>携带的 CTE 引用名（不递归）。
        /// <para>
        /// 两种形态：单表位的 <see cref="FromNode.CteName"/>，与多表逗号形态下
        /// 表池成员 <see cref="FromTableRef.CteName"/>。派生表（<c>SubQuery</c> /
        /// <c>DerivedSource</c>）与 JOIN 由 <c>GetChildren</c> 递归，不在这里处理。
        /// </para>
        /// </summary>
        private static void ReportFromReferences(FromNode from, Action<string> onReference)
        {
            if (!string.IsNullOrEmpty(from.CteName))
            {
                onReference(from.CteName);
            }

            IList<FromTableRef> pool = from.DeclaredTables;
            if (pool == null)
            {
                return;
            }

            for (int i = 0; i < pool.Count; i++)
            {
                if (!string.IsNullOrEmpty(pool[i].CteName))
                {
                    onReference(pool[i].CteName);
                }
            }
        }

        /// <summary>处理 WITH 定义列表（CTE 可以引用别的 CTE，含递归自引用）。</summary>
        private static void VisitWith(IList<CteNode> with, Action<string> onReference)
        {
            if (with == null)
            {
                return;
            }

            for (int i = 0; i < with.Count; i++)
            {
                WalkCteReferencesCore(with[i], onReference);
            }
        }
    }
}
