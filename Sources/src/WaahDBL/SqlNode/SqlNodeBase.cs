// ======================================================================
// SqlNode —— WaahDBL 的唯一中间表示（D40）
//
// 三条设计约束：
//   1. 纯数据：不含行为、不含任何方言知识（D38：核心包 0 方言 if）
//   2. 渲染无 Visitor：渲染器由各 provider 自己持有（形态 C），Core 不渲染，
//      多态分派价值为零，改为渲染器内显式分派；漏处理节点由兜底分支暴露
//   3. 三族同根：Statements（语句）/ Clauses（子句）/ Values（值表达式）
//
// 边界铁律（V17 §3）：
//   Api/ 与 Expressions/ 之间只传 System.Linq.Expressions.Expression；
//   Expressions/ 与 Dialect/ 之间只传 SqlNode。
//
// ★ V89 B1：新增「子节点契约」GetChildren()。
//   它不是 Visitor（渲染仍由各 provider 显式分派，理由见第 2 条）——
//   它只服务**结构遍历**：收集 CTE 引用、判断结构等价、锁定语句内所有 SELECT…
//   此前这些遍历各自手写 `as` 长链（`SqlNodeInspector` 25 分支、`SqlNodeEquality` 18 分支），
//   新增节点类型要同步改 9 处，漏改**静默**（已发生 3 次：漏 UpsertNode、漏 Window.OrderBy、
//   漏 FunctionNode 的跨表谓词识别）。有了本契约，那类遍历只需一次 DFS。
// ======================================================================

using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 所有 SQL 中间表示节点的基类。方言无关的纯数据结构。
    /// </summary>
    public abstract class SqlNodeBase
    {
        /// <summary>
        /// <b>直接子节点</b> —— 结构遍历的<b>唯一契约</b>（V89 B1）。
        /// <para>
        /// <b>顺序即语义</b>：按「书写顺序 / 求值顺序」排列（左操作数在前、条件在结果前、
        /// 子句按 SELECT 的书写顺序）。结构等价比较与 CTE 引用收集都依赖这个顺序。
        /// </para>
        /// <para>
        /// <b>为什么是方法而不是属性</b>：C# 的属性 getter 不能用 <c>yield</c>，
        /// 而每个节点的子节点集合是「按字段拼出来的」，用迭代器写最省、也最不容易漏字段。
        /// </para>
        /// <para>
        /// <b>为什么 internal</b>：它是核心内部的遍历契约，不是公开 API ——
        /// 公开出去等于把 AST 的形状钉成对外承诺，后续加字段都会变成破坏性变更。
        /// </para>
        /// <para>
        /// ★ <b>新增节点类型时必须 override</b> —— 漏了会被
        /// <c>SqlNodeChildrenContractTests</c> 的反射检查当场判红（白名单只放行真正的叶子）。
        /// 这正是把「记得同步补分支」从注释铁律变成 CI 红线的关键。
        /// </para>
        /// <para>
        /// ★ <b>产出方应判空</b>（D320）：可空子句（<c>Where</c> / <c>SubQuery</c> /
        /// <c>FromTableRef.DerivedSource</c> …）请在<b>这里判</b>，不要把 null 塞进序列。
        /// 反例：<c>FromNode</c> 曾把 <c>DerivedSource</c> 的 null 原样产出 ——
        /// 之所以没炸，全靠每个遍历器在递归入口自觉判 null。
        /// 那是「契约靠下游自觉」：新增一个照着「子节点都是真节点」写的遍历器就会 NRE，
        /// 而 <c>SqlNodeChildrenContractTests</c> 只检查「是否 override」，检查不了这件事。
        /// </para>
        /// </summary>
        /// <returns>直接子节点序列（叶子返回空）。</returns>
        internal virtual IEnumerable<SqlNodeBase> GetChildren()
        {
            yield break;
        }
    }
}
