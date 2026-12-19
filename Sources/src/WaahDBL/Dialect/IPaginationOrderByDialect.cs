namespace WaahDBL.Dialect
{
    /// <summary>
    /// 标记接口：该方言的分页语法<b>强制要求</b>同时给出 <c>ORDER BY</c>（D49 拆分的独立小接口）。
    /// <para>
    /// <b>目前只有 SQL Server 实现</b> —— <c>OFFSET … FETCH</c> 在语法上依附于 <c>ORDER BY</c>，
    /// 没有 <c>ORDER BY</c> 就出现 <c>OFFSET</c>／<c>FETCH</c> 是语法错误；
    /// Oracle 12c+ 的 <c>OFFSET … FETCH</c>／<c>FETCH FIRST</c>、PostgreSQL / MySQL / SQLite 的
    /// <c>LIMIT … OFFSET</c> 都可以独立出现，故四家<b>不</b>实现本接口。
    /// </para>
    /// <para>
    /// 用途：<see cref="WaahDBL.Expressions.PaginationOrderByGuard"/> 在<b>构建期</b>拦住
    /// 「有分页却没有 <c>ORDER BY</c>」，避免在 SQL Server 上产出语法非法的 SQL。
    /// </para>
    /// <para>
    /// ★ 用「独立小接口 + <c>is</c> 判据」而不是新增能力位 —— 与 <see cref="IOutputDialect"/>
    /// 同一模式（D49），<b>不动</b> <c>XxxCapabilities</c> 的 25 项闸门。
    /// </para>
    /// </summary>
    public interface IPaginationOrderByDialect
    {
    }
}
