using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 「可承载 WITH 子句」的语句节点契约（V22 多 CTE 定义区）。
    /// <para>
    /// <b>为什么是接口而不是基类</b>：<b>36 个节点</b>全部直接继承 <see cref="SqlNodeBase"/>，
    /// 其中 <c>ColumnNode</c> / <c>BinaryNode</c> / <c>SetAssignment</c> 是<b>表达式</b>而非语句，
    /// 把 WITH 上提到共同基类会污染表达式语义；接口只需 1 行契约，成本最低。
    /// （2026-11-10 核对：原写「31 个」，实际直接子类 36 个 —— 含 D222 新增的
    /// <c>GroupingElementNode</c>。这个数字只作背景，不作为契约。）
    /// </para>
    /// <para>
    /// <b>铁律：一条语句的 WITH 列表有且只有一处载体 —— 顶层语句节点的 <see cref="With"/>。</b>
    /// 插入源自带的 WITH 必须被 <i>hoisting</i> 提升到顶层并清空（见 <c>InsertBuilder</c>），
    /// 否则会渲染出嵌套 WITH。
    /// </para>
    /// </summary>
    public interface IWithStatement
    {
        /// <summary>
        /// WITH 子句的 CTE 定义列表（有序，空 = 无 WITH）。
        /// 顺序 = 依赖拓扑序（被依赖者在前），渲染为
        /// <c>WITH [RECURSIVE] cte1 AS (…), cte2 AS (…)</c>。
        /// </summary>
        IList<CteNode> With { get; }
    }
}
