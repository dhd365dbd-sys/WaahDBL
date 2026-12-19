using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;

namespace WaahDBL
{
    /// <summary>
    /// 集合运算结果链（主计划 §4.6）。由 <c>Union / UnionAll / Intersect / Except</c> 产生，
    /// 可继续链式集合运算、排序、投影，最终走终态。
    /// <para>
    /// 类型 T 是左右两侧一致的投影类型（字段必须对得上）。
    /// </para>
    /// </summary>
    /// <typeparam name="T">投影类型。</typeparam>
    public interface ISetQuery<T>
    {
        /// <summary>追加 UNION（去重）。</summary>
        ISetQuery<T> Union(ISetQuery<T> other);

        /// <summary>追加 UNION ALL（不去重）。</summary>
        ISetQuery<T> UnionAll(ISetQuery<T> other);

        /// <summary>追加 INTERSECT（交集）。</summary>
        ISetQuery<T> Intersect(ISetQuery<T> other);

        /// <summary>追加 EXCEPT（差集，Oracle 自动 MINUS）。</summary>
        ISetQuery<T> Except(ISetQuery<T> other);

        /// <summary>
        /// 追加 UNION（去重），右操作数是<b>一条投影查询</b>。
        /// <para>
        /// 这是「集合运算可以继续追加<b>叶子</b>成员」的那条边：有了它，
        /// <c>a.Select(…).Union(b).UnionAll(c)</c> 才写得出来（否则第二次追加只收
        /// <see cref="ISetQuery{T}"/>，收不了 <see cref="IProjection{TResult}"/>）。
        /// </para>
        /// <para>
        /// ★ <b>方法层泛型不强制 <c>TResult == T</c></b>：C# 没有「类型参数相等约束」
        /// （没有 <c>where TResult == T</c> 这种语法），<c>TResult</c> 只由实参推断。
        /// 所以两边的列结构一致性由<b>构建期</b>校验兜底 —— 列数 + 列名 + CLR 类型三项全等，
        /// 不等即抛（<c>Feature = "集合运算列结构"</c>），不等到数据库报错。
        /// </para>
        /// <para>
        /// ★ <b>右操作数带排序/分页时自动包成派生表</b>：<c>b.OrderBy(…).Take(10)</c> 渲染成
        /// <c>SELECT * FROM (…) AS "__u"</c>。不包的话 <c>LIMIT</c> 会按 SQL 标准作用于<b>整体</b>，
        /// 语义静默变成「合并后取 10 行」而不是「b 取 10 行再合并」。
        /// </para>
        /// </summary>
        ISetQuery<TResult> Union<TResult>(IProjection<TResult> other);

        /// <summary>追加 UNION ALL（不去重），右操作数是一条投影查询。规则同 <see cref="Union{TResult}"/>。</summary>
        ISetQuery<TResult> UnionAll<TResult>(IProjection<TResult> other);

        /// <summary>追加 INTERSECT（交集），右操作数是一条投影查询。规则同 <see cref="Union{TResult}"/>。</summary>
        ISetQuery<TResult> Intersect<TResult>(IProjection<TResult> other);

        /// <summary>追加 EXCEPT（差集），右操作数是一条投影查询。规则同 <see cref="Union{TResult}"/>。</summary>
        ISetQuery<TResult> Except<TResult>(IProjection<TResult> other);

        /// <summary>
        /// 追加排序（作用于整个集合运算结果）。连调即拼接。
        /// <para>
        /// 列必须写成编译期数组字面量：<c>.OrderBy(r =&gt; new object[] { r.A, r.B.Desc() })</c>。
        /// 方向与 NULL 排位由元素上的 <c>.Asc()</c> / <c>.Desc(NullPosition)</c> 标记给出。
        /// </para>
        /// <para>
        /// ⚠️ <b>键只能是「结果列本身」（裸列）</b>，不能是表达式（<c>CASE WHEN</c> / 算术 / 函数）。
        /// 这不是本库的取舍，而是 SQL 对 compound 的限制 —— 真库实测四家都拒绝
        /// （SQL Server「ORDER BY items must appear in the select list if the statement contains
        /// a UNION…」、Oracle <c>ORA-01785</c>、PostgreSQL <c>0A000</c>、
        /// SQLite「does not match any column in the result set」），只有 MySQL 放行。
        /// 因此写表达式会<b>构建期抛</b>（<c>Feature = "集合运算排序"</c>）。
        /// 要按条件排：把这个表达式在<b>两侧都投影成同一列</b>（<c>Select</c> 里起同名别名），
        /// 再按该结果列排序。
        /// </para>
        /// <para>
        /// ★ <b>这里没有泛型实参</b>：接收者已经把结果类型 <typeparamref name="T"/> 钉死
        /// （派生表别名 <c>"sq"</c>，排序项只能是结果列），而投影结果常常是<b>匿名类型</b> ——
        /// 匿名类型无法写成泛型实参，所以这一族只能取"类型由接收者给"的自然形态。
        /// </para>
        /// </summary>
        ISetQuery<T> OrderBy(Expression<Func<T, object[]>> columns);

        /// <summary>
        /// 按<b>结果列</b>追加排序，并<b>显式声明结果类型</b>（与不带泛型的
        /// <see cref="OrderBy(Expression{Func{T, object[]}})"/> 同义）。
        /// <para>
        /// ★ <b>为什么加了泛型也不会歧义</b>：C# 语言规则不允许从匿名 lambda 反推泛型方法的
        /// 类型参数 ⇒ 写 <c>.OrderBy(r =&gt; …)</c> 时本候选<b>类型推断失败、自动退出</b>，
        /// 只剩非泛型那个；只有写 <c>.OrderBy&lt;OrderRow&gt;(r =&gt; …)</c> 才走这里。
        /// 与 <see cref="IProjection{TResult}.OrderBy{TTable}"/> 的共存机制完全相同。
        /// </para>
        /// <para>
        /// ★ 与 4 个追加算子同样的限制：<c>TResult</c> 是自由类型参数（与接收者的 <typeparamref name="T"/>
        /// 无关），列结构由构建期校验兜底（列数 + 列名 + CLR 类型）。
        /// </para>
        /// <para>
        /// ★ 返回 <see cref="ISetQuery{T}"/> 而不是 <c>ISetQuery&lt;TResult&gt;</c>：排序不改变
        /// 「结果集由哪些列构成」，没必要让链的类型漂移；列结构已由校验保证一致。
        /// </para>
        /// </summary>
        ISetQuery<T> OrderBy<TResult>(Expression<Func<TResult, object[]>> columns);

        /// <summary>跳过 N 行（须与 Take 配对）。</summary>
        ISetQuery<T> Skip(int count);

        /// <summary>取前 N 行。</summary>
        ISetQuery<T> Take(int count);

        /// <summary>
        /// 分页糖：<c>Page(k, n) ≡ Skip((k-1)*n).Take(n)</c>；页码 <b>1-based</b>，越界抛
        /// （<paramref name="pageNumber"/> &lt; 1 或 <paramref name="pageSize"/> &lt; 1）。
        /// 第 1 页不设置 <c>Skip</c> ⇒ 不留多余 <c>OFFSET 0</c>。
        /// <para>
        /// <b>与 <c>Skip</c>/<c>Take</c> 覆盖关系，且反向覆盖同样生效</b>（D210）：
        /// <c>.Skip(50).Page(1, 5)</c> 会清掉那个 50（第 1 页没有偏移），与投影链同一口径。
        /// </para>
        /// <para>
        /// <b>★ 为什么必须写在接口上</b>：此前它只存在于实现类 <c>SetOperationBuilder</c>，
        /// 而那个类是 <c>internal</c> —— 用户手里只有 <see cref="ISetQuery{T}"/>，
        /// 于是这个能力<b>完全不可达</b>，等同于死代码。投影链（<see cref="IProjection{TResult}.Page"/>）
        /// 一直有它在接口上，两条链的口径由此对齐。
        /// </para>
        /// </summary>
        /// <param name="pageNumber">页码（1-based）。</param>
        /// <param name="pageSize">每页行数。</param>
        /// <returns>链自身。</returns>
        ISetQuery<T> Page(int pageNumber, int pageSize);

        /// <summary>投影（把集合运算结果再投影一层）。</summary>
        IProjection<TResult> Select<TResult>(Expression<Func<T, TResult>> selector);

        /// <summary>
        /// 渲染完整产物：单行 SQL 加参数清单（不执行）。
        /// <para>
        /// ★ <b>渲染的唯一出口</b>（P31）：曾经另有 <c>ToRendered()</c> / <c>ToRenderedPretty()</c>，
        /// 它们只交付文本、丢掉参数清单，已退役；只要文本请写 <c>query.ToRendered().Sql</c>。
        /// </para>
        /// <para>
        /// 本方法把 <c>Parameters</c> 一并交出（名称、值、<c>DbType</c>/<c>Size</c>/<c>Precision</c>/<c>Scale</c>）。
        /// </para>
        /// </summary>
        /// <returns>SQL 文本与参数清单的二元组。</returns>
        RenderedSql ToRendered();

        /// <summary>
        /// 渲染<b>美化后</b>的完整产物：多行 SQL 加参数清单（不执行）。
        /// <para>
        /// <b>默认就美化</b>：未配置 <c>WaahDBLOptions.Format</c>（或未开 <c>Format.Enabled</c>）时，
        /// 自动套一份默认美化配置，不会退化成单行。
        /// </para>
        /// </summary>
        /// <returns>美化后的 SQL 文本与参数清单的二元组。</returns>
        RenderedSql ToRenderedPretty();

        /// <summary>执行并物化为列表。</summary>
        List<T> ToList();

        /// <summary>统计行数。</summary>
        long Count();

        /// <summary>是否存在至少一行。</summary>
        bool Any();

        // ─────────────────────────── 异步终态（D166）───────────────────────────

        /// <summary>
        /// 异步执行并物化为列表。
        /// <para>
        /// ★ <b>SQLite 上没有真正的异步</b>：<c>Microsoft.Data.Sqlite</c> 的
        /// <c>ExecuteReaderAsync</c> 等方法是「同步执行 + 一个已完成的 Task」——
        /// 文件型数据库没有网络往返可等，驱动如实如此。
        /// 所以在 SQLite 上调本方法会<b>同步阻塞调用线程</b>，只是写法看着异步。
        /// </para>
        /// <para>
        /// 本库<b>不拦截、也不模拟</b>假异步：用它就自己承担阻塞的后果。
        /// 需要预先判断时查
        /// <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>
        /// （SQLite 为 <c>false</c>，其余四家为 <c>true</c>）。
        /// </para>
        /// </summary>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>结果列表。</returns>
        Task<List<T>> ToListAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>
        /// 异步统计行数。语义与 <see cref="Count"/> 完全一致（分页仍被否决、ORDER BY 仍被忽略）。
        /// </summary>
        /// <remarks>★ SQLite 上同样会同步阻塞，详见 <see cref="ToListAsync"/> 的说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>行数。</returns>
        Task<long> CountAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>
        /// 异步判断是否存在至少一行。语义与 <see cref="Any"/> 完全一致。
        /// </summary>
        /// <remarks>★ SQLite 上同样会同步阻塞，详见 <see cref="ToListAsync"/> 的说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>存在返回 true。</returns>
        Task<bool> AnyAsync(CancellationToken cancellationToken = default(CancellationToken));
    }
}
