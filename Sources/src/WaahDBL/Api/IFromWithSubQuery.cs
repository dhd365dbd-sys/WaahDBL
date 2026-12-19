using System;
using System.Linq.Expressions;

namespace WaahDBL
{
    /// <summary>
    /// 「单表 + 子查询 JOIN」的查询链（主计划 §4.3.4 LEFT JOIN subquery）。
    /// <para>
    /// 左表是实体 <typeparamref name="T"/>，右表是子查询的投影类型 <typeparamref name="TSub"/>
    /// （子查询投影出的匿名类型 / DTO，属性名即子查询列别名）。
    /// 由 <c>db.From&lt;T&gt;().LeftJoinSub(sub, "别名", on)</c> 产生。
    /// </para>
    /// <para>
    /// 结果没有实体形态（两张表拼出来的列），因此不继承 <see cref="ITerminal{T}"/>——
    /// 必须 <c>Select((t, sub) =&gt; …)</c> 投影后走 <see cref="IProjection{TResult}"/> 的终态。
    /// </para>
    /// </summary>
    /// <typeparam name="T">左表实体类型。</typeparam>
    /// <typeparam name="TSub">右表子查询投影类型。</typeparam>
    public interface IFromWithSubQuery<T, TSub>
        where T : class
        where TSub : class
    {
        /// <summary>追加 WHERE 条件（作用于两张表，多次调用按 AND 叠加）。</summary>
        IFromWithSubQuery<T, TSub> Where(Expression<Func<T, TSub, bool>> predicate);

        /// <summary>投影到结果类型（随后走 <see cref="IProjection{TResult}"/> 终态）。</summary>
        IProjection<TResult> Select<TResult>(Expression<Func<T, TSub, TResult>> selector);
    }
}
