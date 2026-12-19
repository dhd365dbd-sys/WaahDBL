using System;
using System.Collections.Generic;

namespace WaahDBL
{
    /// <summary>
    /// 表达式级扩展方法（主计划 §4.17）。全部是"表达式树标记"——
    /// 只在 lambda 里被写下、由翻译器识别转成 SqlNode，运行期被调用即抛异常。
    /// <para>
    /// <b>排序标记 <c>Asc</c> / <c>Desc</c> 的用法（W32）</b>：它们既表达方向、也表达 NULL 排位
    /// （第二个实参 <see cref="NullPosition"/>，必须是<b>编译期字面量</b>）。两处可用：
    /// <list type="bullet">
    /// <item><b>窗口函数</b>：<c>Sql.Window.RowNumber(null, x.Col.Desc(NullPosition.Last))</c> ——
    /// 这里标记是<b>唯一</b>的方向来源。</item>
    /// <item><b>查询级排序</b>的 lambda 里：<c>.OrderBy(x =&gt; x.Col.Asc(NullPosition.Last))</c> ——
    /// 方向由 <c>OrderBy</c> / <c>OrderByDescending</c> 给出，标记只用来携带 NULL 排位；
    /// <b>两者方向矛盾时构建期抛</b>（如 <c>.OrderBy(x =&gt; x.Col.Desc())</c>），不静默按一边执行。</item>
    /// </list>
    /// 排位怎么落成 SQL：PostgreSQL / Oracle / SQLite 原生 <c>NULLS FIRST|LAST</c>；
    /// SQL Server / MySQL 精确等价改写为 <c>CASE WHEN col IS NULL THEN n ELSE m END</c> 前置键。
    /// </para>
    /// </summary>
    public static class SqlExpressionExtensions
    {
        /// <summary>
        /// <c>col IN (集合)</c>（主计划 §4.17.3）。与 <c>ids.Contains(col)</c> 同形，
        /// 但本写法把列放前面、更贴近 SQL 语序。
        /// </summary>
        public static bool In<T>(this T value, IEnumerable<T> collection)
        {
            throw Throw();
        }

        /// <summary>
        /// <c>col IN (SELECT …)</c>（子查询 IN，主计划 §4.3.2）。
        /// 右值是投影链（<c>db.From&lt;U&gt;().Select(u =&gt; u.Id)</c>），翻译器识别后渲染为
        /// <c>col IN (SELECT u.id FROM …)</c>。
        /// </summary>
        public static bool In<T>(this T value, IProjection<T> subquery)
        {
            throw Throw();
        }

        /// <summary>
        /// <c>col = (SELECT …)</c>（标量子查询等值比较）。
        /// <para>
        /// 右值是投影链（<c>db.From&lt;U&gt;().Select(u =&gt; u.Col)</c>），翻译器识别后渲染为
        /// <c>col = (SELECT u.col FROM …)</c>。与 <see cref="In{T}(T, IProjection{T})"/> 对称：
        /// <c>In</c> 是「属于集合」，<c>Eq</c> 是「等于标量」。
        /// </para>
        /// <para>
        /// ⚠️ 语义与 SQL 原生标量子查询一致：子查询必须<b>恰好返回一行</b>（返回多行由数据库
        /// 运行期报错，ORM 不预检、也不自动兜 TOP/LIMIT）。零行时标量结果为 NULL，
        /// <c>col = NULL</c> 恒为 UNKNOWN 不命中。若要「取第一行」，请自行在投影链上补
        /// <c>OrderBy(…)</c> + <c>Take(1)</c>。
        /// </para>
        /// </summary>
        public static bool Eq<T>(this T value, IProjection<T> subquery)
        {
            throw Throw();
        }

        /// <summary>
        /// 把投影子查询<b>降级为标量值</b>（<c>(SELECT …)</c>），使其能像普通列一样参与任意运算。
        /// <para>
        /// 右值形态是 <c>db.From&lt;U&gt;().Select(u =&gt; u.Col).Value()</c>，翻译器识别后渲染为
        /// <c>(SELECT u.col FROM …)</c>，并作为<b>一等值</b>进入二元运算的任意一侧：
        /// </para>
        /// <list type="bullet">
        /// <item><c>o.Amount == sub.Value()</c> → <c>col = (SELECT …)</c>（等价 <see cref="Eq{T}(T, IProjection{T})"/>）；</item>
        /// <item><c>sub.Value() == o.Amount</c> → <c>(SELECT …) = col</c>（左右颠倒，天然支持）；</item>
        /// <item><c>sub1.Value() == sub2.Value()</c> → <c>(SELECT …) = (SELECT …)</c>；</item>
        /// <item><c>sub.Value() &gt; o.Amount</c> → <c>(SELECT …) &gt; col</c>（<c>&gt;</c>/<c>&lt;</c>/<c>&gt;=</c>/<c>&lt;=</c> 全部原生支持）。</item>
        /// </list>
        /// <para>
        /// ★ <b>与 <see cref="Eq{T}(T, IProjection{T})"/> 的分工</b>：<c>Eq</c> 是「左值固定为列」的窄缝，
        /// 而 <c>Value()</c> 让标量子查询成为<b>一等值</b>——可放任意一侧、可用任意比较运算符，
        /// 是更通用、更推荐的写法（<c>Eq</c> 保留仅作快捷方式与向后兼容）。
        /// </para>
        /// <para>
        /// ⚠️ 语义与 SQL 原生标量子查询一致：子查询必须<b>恰好返回一行</b>（多行由数据库运行期报错，
        /// ORM 不预检、不自动兜 TOP/LIMIT）。零行时标量结果为 NULL，<c>col = NULL</c> 恒为 UNKNOWN
        /// 不命中。若要「取第一行」，请自行在投影链上补 <c>OrderBy(…)</c> + <c>Take(1)</c>。
        /// </para>
        /// </summary>
        public static T Value<T>(this IProjection<T> subquery)
        {
            throw Throw();
        }

        /// <summary>
        /// <c>col BETWEEN low AND high</c>（主计划 §4.17.2，闭区间）。
        /// <c>string</c> 也可用（区间比较不受 C# 运算符限制）。
        /// </summary>
        public static bool Between<T>(this T value, T low, T high)
        {
            throw Throw();
        }

        /// <summary>
        /// 升序排序（配合 <see cref="NullPosition"/> 控制 NULL 排位，主计划 §4.17.4）。
        /// </summary>
        public static object Asc<T>(this T value, NullPosition nullPosition = NullPosition.Default)
        {
            throw Throw();
        }

        /// <summary>
        /// 升序排序（无 NULL 排位，走数据库默认）。
        /// <para>⚠️ 与带 nullPosition 的重载并存是因为：表达式树里调用带可选参数的
        /// 方法会 CS0854，故提供一个无可选参数的重载让 <c>x.Col.Asc()</c> 在表达式树里可用。</para>
        /// </summary>
        public static object Asc<T>(this T value)
        {
            throw Throw();
        }

        /// <summary>
        /// 降序排序（配合 <see cref="NullPosition"/> 控制 NULL 排位，主计划 §4.17.4）。
        /// </summary>
        public static object Desc<T>(this T value, NullPosition nullPosition = NullPosition.Default)
        {
            throw Throw();
        }

        /// <summary>
        /// 降序排序（无 NULL 排位，走数据库默认）。
        /// <para>⚠️ 与带 nullPosition 的重载并存是因为：表达式树里调用带可选参数的
        /// 方法会 CS0854，故提供一个无可选参数的重载让 <c>x.Col.Desc()</c> 在表达式树里可用。</para>
        /// </summary>
        public static object Desc<T>(this T value)
        {
            throw Throw();
        }

        private static Exception Throw()
        {
            return new InvalidOperationException(
                "SqlExpressionExtensions 只能在查询表达式里使用（如 .Where(o => o.Id.In(ids))）。"
                + "它们是表达式树标记，运行期被调用说明误用。");
        }
    }

    /// <summary>
    /// ORDER BY 的 NULL 排位（主计划 §4.17.4）。
    /// </summary>
    public enum NullPosition
    {
        /// <summary>不加子句，走数据库默认。</summary>
        Default = 0,

        /// <summary>NULL 排最前（NULLS FIRST）。</summary>
        First,

        /// <summary>NULL 排最后（NULLS LAST）。</summary>
        Last
    }
}
