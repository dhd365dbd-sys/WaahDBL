namespace WaahDBL
{
    /// <summary>
    /// 投影查询链（<c>Select</c> 之后）。把 SELECT 列表从"默认全列"替换为
    /// lambda 显式给出的列/表达式，随后直接走终态（<see cref="ITerminal{T}"/>）。
    /// <para>
    /// 设计取舍：投影是"链中一节、结果立即终端化"，不提供投影后再 <c>Where</c>
    /// （过滤应写在 <c>Select</c> 之前，SQL 语义上 WHERE 也先于 SELECT 求值）。
    /// </para>
    /// <para>
    /// ★ <b>V46：结果集级操作统一在本链</b>。表链 / 分组链（<c>Select</c> 之前）的
    /// <c>OrderBy</c> / <c>Distinct</c> / <c>Skip</c> / <c>Take</c> / <c>Page</c> 已全部退役 ——
    /// 「没有 Select，哪来的 ORDER BY」。它们是<b>对结果集</b>动手的操作，而 SELECT 才定义结果集：
    /// <list type="bullet">
    /// <item><c>Distinct()</c> —— 结果集去重；</item>
    /// <item><c>OrderBy(r =&gt; …)</c> —— 按<b>结果列</b>：<typeparamref name="TResult"/> 的属性，
    /// 渲染成 SELECT 列表里的真实别名（裸列名）；</item>
    /// <item><c>OrderBy&lt;表&gt;(x =&gt; …)</c> —— 按<b>源表列</b>：渲染成 <c>表别名.列</c>；</item>
    /// <item><c>Skip</c> / <c>Take</c> / <c>Page</c> —— 分页（<c>ORDER BY … LIMIT</c> 的 LIMIT 段）。</item>
    /// </list>
    /// 排序两重载可链式连调，按调用顺序拼接。
    /// </para>
    /// </summary>
    /// <typeparam name="TResult">投影结果类型（匿名类型或 DTO）。</typeparam>
    public interface IProjection<TResult> : ITerminal<TResult>
    {
        /// <summary>
        /// 追加 DISTINCT（投影 + DISTINCT 是 Q9 的完整链，主计划 §4.5）。
        /// <para>
        /// ★ <b>与排序的顺序无关</b>（P48）：调用 <c>Distinct()</c> 时会<b>回扫已经存在的排序项</b>，
        /// 因此 <c>.OrderBy(表达式).Distinct()</c> 与 <c>.OrderBy&lt;表&gt;(源表列).Distinct()</c>
        /// 同样在<b>构建期</b>否决（Feature = <c>投影排序</c>）—— 与「先 Distinct 后 OrderBy」完全一致。
        /// 修前判据只挂在 <c>OrderBy</c> 入口，这两个方向会静默产出四家跑不起来的 SQL。
        /// </para>
        /// </summary>
        IProjection<TResult> Distinct();

        /// <summary>
        /// 按<b>结果列</b>追加排序。<typeparamref name="TResult"/> 的属性即结果列，
        /// 渲染成 SELECT 列表里的<b>真实别名</b>（<c>ORDER BY &lt;AS 别名&gt;</c>）。
        /// <para>
        /// 列必须写成编译期数组字面量：<c>.OrderBy(r =&gt; new object[] { r.Qty, r.LotNo.Desc() })</c>。
        /// 方向与 NULL 排位由元素上的 <c>.Asc()</c> / <c>.Desc(NullPosition)</c> 标记给出。
        /// </para>
        /// <para>
        /// ★ <b>键可以是任意标量表达式</b>（D181），不必是裸列 —— 典型场景是「按业务优先级排」：
        /// <c>.OrderBy(r =&gt; new object[]{ Sql.CaseWhen(r.Status == "Paid", 0).Else(1).End&lt;int&gt;(), r.Id })</c>。
        /// 三元 <c>r.Qty &gt; 100 ? 0 : 1</c> 与 <c>Sql.Case(r.Status).When(...)</c> 同样可用。
        /// </para>
        /// <list type="bullet">
        /// <item><b>别名会被自动展开</b>：<c>CASE WHEN r.Kind …</c> 里的 <c>r.Kind</c> 渲染成
        /// 投影里的<b>真实表达式</b>（如 <c>"status"</c>），而不是别名 <c>"Kind"</c> ——
        /// 别名不能参与表达式（PG 明文禁止，实测 <c>42703</c>；SQL Server 在别名不等于源列名时
        /// 报无效列名）。裸列键不受影响，仍渲染别名。</item>
        /// <item><b>布尔键被规范成 <c>CASE WHEN … THEN 1 ELSE 0 END</c></b>：<c>ORDER BY qty &gt; 100</c>
        /// 在 SQL Server（语法错）与 Oracle（<c>ORA-00933</c>）非法。语义 = <b>false 在前、true 在后</b>；
        /// <b>谓词为 NULL 按 false 处理</b>（<c>CASE WHEN UNKNOWN</c> 落 ELSE），与 PG 原生
        /// 「NULL 排在最后」不同 —— 这样五家才一致。</item>
        /// <item><b>裸布尔列</b>（<c>r.Flag</c>）不受影响：按列值排（0 在前），不包 CASE。</item>
        /// </list>
        /// <para>
        /// ⚠️ <b>链上有 <c>Distinct()</c> 时只能用裸结果列</b>：四家都要求
        /// <c>SELECT DISTINCT</c> 的 <c>ORDER BY</c> 项出现在结果集里（SQL Server 145 /
        /// Oracle <c>ORA-01791</c> / PG「must appear in select list」/ MySQL 3065），
        /// 表达式会被<b>构建期否决</b>。改法：把表达式投影成一列，再按那个结果列排。
        /// </para>
        /// <para>
        /// ★ <b>这里没有泛型实参</b>：<typeparamref name="TResult"/> 由接收者给出
        /// （投影结果常是匿名类型 —— 匿名类型写不成泛型实参）。
        /// </para>
        /// </summary>
        IProjection<TResult> OrderBy(System.Linq.Expressions.Expression<System.Func<TResult, object[]>> columns);

        /// <summary>
        /// 按<b>源表列</b>追加排序（V46）。泛型实参 = 源表实体（须是本链 <c>From</c> 声明过的表），
        /// 渲染成 <c>表别名.列</c>。
        /// <para>
        /// 用法：<c>.OrderBy&lt;OrderProbe&gt;(o =&gt; new object[]{ o.Qty, o.CreatedAt.Desc() })</c>。
        /// 按结果列与按源表列可混用、可连调：
        /// <c>.OrderBy(r =&gt; new object[]{ r.Total }).OrderBy&lt;OrderProbe&gt;(o =&gt; new object[]{ o.Id })</c>
        /// ⇒ <c>ORDER BY [Total], [t].[Id]</c>。
        /// </para>
        /// <para>
        /// <b>为什么是泛型方法</b>：C# 语言规则不允许从匿名 lambda 反推泛型方法的类型参数 ⇒
        /// 不写 <c>&lt;表&gt;</c> 时本候选<b>类型推断失败、自动退出</b>，只剩「按结果列」那一个候选
        /// ⇒ 两个重载<b>永不歧义</b>。这也让最常用的「按结果列排」保持最简写法。
        /// </para>
        /// <para>
        /// ⚠️ <b>链上出现 <c>Distinct()</c> / 集合运算之后，不得再按源表列排序</b> ——
        /// DISTINCT 与集合运算的结果集里没有源表列（SQL 标准限制，五库一致），
        /// 构建期直接否决（不静默生成跑不起来的 SQL）。
        /// </para>
        /// </summary>
        /// <typeparam name="TTable">源表实体类型（须是 <c>From</c> 声明过的表之一）。</typeparam>
        IProjection<TResult> OrderBy<TTable>(System.Linq.Expressions.Expression<System.Func<TTable, object[]>> columns);

        /// <summary>
        /// 跳过 N 行（V46 起在本链）。<b>必须与 <c>Take</c> 配对</b>，单用会在渲染期抛（Feature「分页」）。
        /// <para>
        /// 写在 <c>Select</c> 之后 = 与 SQL 文本同序：<c>SELECT … ORDER BY … LIMIT/OFFSET …</c>。
        /// </para>
        /// </summary>
        IProjection<TResult> Skip(int count);

        /// <summary>取前 N 行（V46 起在本链）。</summary>
        IProjection<TResult> Take(int count);

        /// <summary>
        /// 分页糖（V38 / D48，V46 起在本链）：等价 <c>Page(1, n) ≡ Take(n)</c>、<c>Page(k, n) ≡ Skip((k-1)*n).Take(n)</c>。
        /// <para>
        /// <b>1-based</b>：<c>pageNumber</c> 或 <c>pageSize</c> 小于 1 时构建期抛。
        /// <c>pageNumber == 1</c> 时<b>不设置 Skip</b> ⇒ 退化成 take-only 的干净形态
        /// （不出现多余的 <c>OFFSET 0</c>）。与已调的 <c>Skip</c>/<c>Take</c> 是<b>覆盖</b>关系（后写生效）——
        /// <b>包括反向覆盖</b>：<c>.Skip(50).Page(1, 10)</c> 会清掉那个 50（D210），
        /// 否则拿到的是第 51–60 行，且静默无提示。
        /// </para>
        /// </summary>
        IProjection<TResult> Page(int pageNumber, int pageSize);

        /// <summary>UNION（去重，主计划 §4.6）。</summary>
        ISetQuery<TResult> Union(IProjection<TResult> other);

        /// <summary>UNION ALL（不去重）。</summary>
        ISetQuery<TResult> UnionAll(IProjection<TResult> other);

        /// <summary>INTERSECT（交集）。</summary>
        ISetQuery<TResult> Intersect(IProjection<TResult> other);

        /// <summary>EXCEPT（差集，Oracle 自动 MINUS）。</summary>
        ISetQuery<TResult> Except(IProjection<TResult> other);

        // ─────────────── 与「已成的集合运算链」做运算（D165） ───────────────
        // ★ 为什么需要这一族：上面四个只收 IProjection，而 b.Except(c) 的结果是
        //   ISetQuery（不是 IProjection）—— 于是 `leaf.Except(b.Except(c))` 这种
        //   「叶 op 链」在类型层面**根本写不出来**，只能先人为把左边也凑成链。
        //   四个重载的参数类型不同（IProjection vs ISetQuery），互不歧义：
        //   ISetQuery 不实现 IProjection，实参类型唯一决定候选。

        /// <summary>本投影 UNION 一条<b>已成的集合运算链</b>（去重）。</summary>
        ISetQuery<TResult> Union(ISetQuery<TResult> other);

        /// <summary>本投影 UNION ALL 一条<b>已成的集合运算链</b>（不去重）。</summary>
        ISetQuery<TResult> UnionAll(ISetQuery<TResult> other);

        /// <summary>本投影 INTERSECT 一条<b>已成的集合运算链</b>（交集）。</summary>
        ISetQuery<TResult> Intersect(ISetQuery<TResult> other);

        /// <summary>
        /// 本投影 EXCEPT 一条<b>已成的集合运算链</b>（差集，Oracle 自动 MINUS）。
        /// <para>
        /// 这是「差集右嵌套」唯一能写出来的形态：<c>a.Except(b.Except(c))</c> ——
        /// 差集不满足结合律，右侧必须保留括号（SQLite 无括号档，会在构建期否决）。
        /// </para>
        /// </summary>
        ISetQuery<TResult> Except(ISetQuery<TResult> other);

        // ─────────────────────────── Last 族（只在本链） ───────────────────────────
        // ★ 为什么不在 ITerminal 上（与 First/Single 族不同）：Last 的语义前提是「有排序」，
        //   而 V46 起表链（Select 之前）根本没有 OrderBy —— 挂到 ITerminal 等于给 IFrom<T>
        //   一个<b>恒抛</b>的终态（用户已把 ISetQuery.Select 的恒抛形态列为缺陷）。
        //   放在本链，`db.From<T>().Last()` 直接编译不过，比运行期才发现要早一步。

        /// <summary>
        /// 执行并取<b>最后一行</b>（按本链的 <c>ORDER BY</c> 排序）。无结果时抛。
        /// <para>
        /// <b>要求已经 <c>OrderBy</c></b>：SQL 结果集本身没有行序，「最后一行」只在排好序后才成立。
        /// 实现是「反转整条 <c>ORDER BY</c> 再取第一行」（每个键的方向与 NULL 排位都反转），
        /// 所以 SQL 侧同样只回 1 行（<c>TOP (1)</c> / <c>LIMIT 1</c> / <c>FETCH FIRST 1 ROWS ONLY</c>），
        /// 不会把结果集拉回内存。
        /// </para>
        /// <para>
        /// 已经 <c>Skip</c>/<c>Take</c> 的查询会被构建期否决：反转后取到的是<b>整个</b>结果集的
        /// 最后一行，不是限行区间内的最后一行，没有等价的单条 SQL 改写。
        /// </para>
        /// </summary>
        /// <returns>最后一个结果项。</returns>
        TResult Last();

        /// <summary>执行并取最后一行（按 <c>ORDER BY</c>）。无结果时返回 null / default。</summary>
        /// <returns>最后一个结果项，或 null。</returns>
        TResult LastOrDefault();

        /// <summary>异步版 <see cref="Last"/>。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程（其驱动没有真异步），见 <c>ITerminal</c> 的「异步孪生」说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>最后一个结果项。</returns>
        System.Threading.Tasks.Task<TResult> LastAsync(
            System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken));

        /// <summary>异步版 <see cref="LastOrDefault"/>。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程（其驱动没有真异步），见 <c>ITerminal</c> 的「异步孪生」说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>最后一个结果项，或 null。</returns>
        System.Threading.Tasks.Task<TResult> LastOrDefaultAsync(
            System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken));
    }
}
