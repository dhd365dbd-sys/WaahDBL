using System;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// 暴露投影查询底层 <see cref="SelectNode"/> 的内部接口（主计划 §4.3.4）。
    /// <para>
    /// 只被 <see cref="QueryBuilder{T}"/> 的 LeftJoinSub / 4.11 的 Apply 消费——
    /// 它们需要把「已构建好的投影子查询」作为 JOIN / APPLY 右侧的派生表源，
    /// 因此要从 <see cref="IProjection{TResult}"/> 里取回其 <c>SelectNode</c>。
    /// 用户拿不到这个接口（实现类型 internal，接口也不对外暴露在公共签名上）。
    /// </para>
    /// </summary>
    internal interface IProjectionNode
    {
        /// <summary>底层 SELECT 语句节点。</summary>
        SelectNode Node { get; }

        /// <summary>
        /// 投影的行类型（= <c>IProjection&lt;TResult&gt;</c> 的 <c>TResult</c>）。
        /// <para>
        /// <b>V32</b>：CTE 定义区把行类型放在<b>集合的泛型实参</b>上（<c>db.Ctes&lt;T1, T2&gt;(…)</c>），
        /// 而 <c>ctes["名"]</c> 的索引器不能带泛型 ⇒ 装载时拿不到编译期类型。
        /// 于是装载那一刻用本属性做<b>构建期比对</b>：位置对应的泛型实参 ≠ 体行类型 ⇒ 抛。
        /// </para>
        /// <para>
        /// <b>这就是「构建期否决」代替「编译期否决」</b>：C# 表达不了「按名取不同类型」，
        /// 但类型错误照样在<b>跑 SQL 之前</b>被拦下，不降级、不放行。
        /// </para>
        /// </summary>
        Type RowType { get; }
    }
}
