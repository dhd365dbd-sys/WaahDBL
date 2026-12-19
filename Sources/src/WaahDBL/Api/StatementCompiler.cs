using WaahDBL.Dialect;
using WaahDBL.Expressions;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// <b>语句编译出口</b>（V89 B2）：<b>守卫序列 + 渲染</b>的唯一入口。
    /// <para>
    /// <b>此前是什么样</b>：四条 SELECT 链各写一对 <c>Render()</c> / <c>RenderPretty()</c>，
    /// 每对里都是同一组守卫三连逐字重复（<c>CteSet</c> → <c>PaginationOrderByGuard</c> →
    /// <c>SubQuerySourceGuard</c>）—— 共 8 份；DML 侧另有 6 处只做 <c>CteSet</c> 的复制。
    /// 这种「同一件事在 N 条链上写法几乎相同」的结构已经出过事：V86 之前集合运算链
    /// 整条链**一道 CteSet / SubQuerySource 守卫都没有**，因为那两条链是分别抄的。
    /// </para>
    /// <para>
    /// <b>收口后的不变式</b>：
    /// <list type="number">
    /// <item>守卫顺序固定（先 CTE 引用、再分页、最后派生表占位）—— 顺序会影响用户看到的
    /// 第一条报错，所以它是契约，不是实现细节；</item>
    /// <item>格式化只有一个开关（<c>format == null</c> 单行 / 否则美化），
    /// 不允许某条链「忘了传 FormatOptions」；</item>
    /// <item>新增一道守卫只改本类，四条链自动获得。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>为什么守卫不放进渲染器</b>：那些守卫要读<b>节点</b>的语义（CTE 定义区、分页与排序的
    /// 配对、派生表占位是否被填充），而渲染器只认「怎么写」。放这儿是「构建期否决」的最后一道闸。
    /// </para>
    /// </summary>
    internal static class StatementCompiler
    {
        /// <summary>
        /// 守卫组合。不是 <c>[Flags]</c> 位组合，而是<b>四种已命名的语义场景</b> ——
        /// 允许自由组合会让人以「我只想跳过其中一道」的名义绕过契约。
        /// </summary>
        internal enum GuardSet
        {
            /// <summary>不跑任何守卫（只用于已经自查过的内部路径，例如 DML 分块）。</summary>
            None,

            /// <summary>
            /// 单/投影/多表链：CTE 引用 + 分页排序配对 + 派生表占位，三道全跑。
            /// </summary>
            SelectChain,

            /// <summary>
            /// 集合运算链：CTE 引用 + 分页（compound 重载）+ <b>递归到每个操作数</b>查派生表占位。
            /// <para>
            /// 后两道必须递归：compound 的根是 <see cref="SetOperationNode"/>，
            /// 而 <c>PaginationOrderByGuard</c> / <c>SubQuerySourceGuard</c> 只认 <see cref="SelectNode"/>，
            /// 只查根节点会一条都查不到。
            /// </para>
            /// </summary>
            SetOperation,

            /// <summary>DML：只查 CTE 引用（分页/派生表占位是 SELECT 语义，DML 上没有）。</summary>
            CteOnly
        }

        /// <summary>
        /// 编译一条语句：跑对应守卫，再交给渲染器。
        /// </summary>
        /// <param name="context">上下文（取方言与渲染器）。</param>
        /// <param name="node">语句根节点。</param>
        /// <param name="format">排版配置；<c>null</c> = 单行（与既有 <c>ToRendered</c> 行为逐字节一致）。</param>
        /// <param name="operation">算子名（只进守卫的报错文案，便于定位是哪条链）。</param>
        /// <param name="guards">要跑的守卫组合。</param>
        /// <returns>渲染产物（SQL + 参数清单）。</returns>
        internal static RenderedSql Compile(
            WaahDBLContext context,
            SqlNodeBase node,
            SqlFormatOptions format,
            string operation,
            GuardSet guards)
        {
            if (guards == GuardSet.SelectChain || guards == GuardSet.CteOnly || guards == GuardSet.SetOperation)
            {
                CteSet.RequireAllReferencesDefined(node, context.Dialect.Name);
            }

            if (guards == GuardSet.SelectChain)
            {
                PaginationOrderByGuard.Require(node as SelectNode, context.Dialect, operation);
                SubQuerySourceGuard.Require(node as SelectNode, context.Dialect.Name, operation);
            }
            else if (guards == GuardSet.SetOperation)
            {
                RequireSetOperationGuards(node, context, operation);
            }

            // ★ D222：GROUPING() 的位置与实参（分组元素）。放在这里是因为
            //   ① 翻译器是「一个子句一个实例」，拿不到整条语句的分组上下文；
            //   ② 这里拿得到整棵树，一次覆盖 WHERE / SELECT / HAVING / ORDER BY，
            //      并递归到派生表与集合运算的操作数。
            //   只对查询类语句跑（DML 没有 GROUP BY 语义）。
            if (guards == GuardSet.SelectChain || guards == GuardSet.SetOperation)
            {
                GroupingFunctionGuard.Require(node, context.Dialect.Name);
            }

            RenderedSql rendered = context.Renderer.Render(node, format);

            // ★ P42：把「本语句显式声明的物理表名」带给执行层的「失效临时表名」守卫
            //   （db.Table(名) 是那个守卫唯一的例外）。本调用在没有失效名时**直接返回**，
            //   正常路径不做遍历、不分配。
            context.AttachExplicitPhysicalNames(rendered, node);

            return rendered;
        }

        private static void RequireSetOperationGuards(SqlNodeBase node, WaahDBLContext context, string operation)
        {
            SetOperationNode setNode = node as SetOperationNode;
            if (setNode != null)
            {
                PaginationOrderByGuard.Require(setNode, context.Dialect, operation);
            }
            else
            {
                SelectNode selectNode = node as SelectNode;
                if (selectNode != null)
                {
                    PaginationOrderByGuard.Require(selectNode, context.Dialect, operation);
                }
            }

            RequireSubQuerySourceOnOperands(node, context, operation);
        }

        private static void RequireSubQuerySourceOnOperands(SqlNodeBase node, WaahDBLContext context, string operation)
        {
            SetOperationNode setNode = node as SetOperationNode;
            if (setNode != null)
            {
                RequireSubQuerySourceOnOperands(setNode.Left, context, operation);
                RequireSubQuerySourceOnOperands(setNode.Right, context, operation);
                return;
            }

            SelectNode select = node as SelectNode;
            if (select != null)
            {
                SubQuerySourceGuard.Require(select, context.Dialect.Name, operation);
            }
        }
    }
}
