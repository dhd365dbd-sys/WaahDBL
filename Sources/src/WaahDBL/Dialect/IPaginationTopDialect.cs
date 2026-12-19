namespace WaahDBL.Dialect
{
    /// <summary>
    /// 该方言支持<b>前缀式</b> <c>TOP (n)</c> —— 只取前 N 行时写成
    /// <c>SELECT TOP (n) …</c>，<b>不要求</b> <c>ORDER BY</c>（V85）。
    /// <para>
    /// <b>目前只有 SQL Server 实现</b>。其余四家的「只取前 N 行」都是<b>后缀</b>子句
    /// （PostgreSQL / MySQL / SQLite 的 <c>LIMIT n</c>、Oracle 的 <c>FETCH FIRST n ROWS ONLY</c>），
    /// 不存在前缀形态，故不实现本接口 —— 它们继续走
    /// <see cref="IDialect.SelectPagination(int)"/>。
    /// </para>
    /// <para>
    /// ★ 为什么它值得单独存在：SQL Server 的 <c>OFFSET 0 ROWS FETCH NEXT n ROWS ONLY</c>
    /// 语法上依附 <c>ORDER BY</c>（见 <see cref="IPaginationOrderByDialect"/>），于是
    /// 「只取 N 行」在其余四家能写、在 SQL Server 上却被构建期否决 —— 同一句
    /// <c>.Take(10)</c> 换库就要改代码。改用 <c>TOP (n)</c> 后这条约束消失，
    /// 五家对 <c>.Take(n)</c> 的接受面重新一致。
    /// </para>
    /// <para>
    /// ⚠️ <b>不适用于集合运算的 compound 层</b>：<c>TOP</c> 只能作用于单条
    /// <c>SELECT</c>，<c>A UNION B</c> 这一层写不了 <c>TOP</c>。所以
    /// <c>SetOperationNode</c> 结尾的「只取 N 行」仍走 <c>OFFSET 0 ROWS FETCH NEXT …</c>，
    /// 也仍然要求 <c>ORDER BY</c>。
    /// </para>
    /// <para>
    /// ★ 用「独立小接口 + <c>is</c> 判据」而不是新增能力位 —— 与
    /// <see cref="IPaginationOrderByDialect"/>、<see cref="IOutputDialect"/> 同一模式（D49），
    /// <b>不动</b> <c>XxxCapabilities</c> 的能力闸门。
    /// </para>
    /// </summary>
    public interface IPaginationTopDialect
    {
        /// <summary>
        /// 渲染前缀式 <c>TOP (n)</c> 片段（含<b>尾部空格</b>，供紧接投影列表）。
        /// <para>
        /// 位置固定：<c>SELECT </c> 之后、<c>DISTINCT </c> 之后 —— T-SQL 词序是
        /// <c>SELECT [ALL|DISTINCT] [TOP (n)] select_list</c>（实测 <c>SELECT DISTINCT TOP (2) …</c>
        /// 在 AdventureWorks 上可用）。
        /// </para>
        /// </summary>
        /// <param name="take">行数。</param>
        /// <returns>SQL 片段，形如 <c>"TOP (10) "</c>。</returns>
        string SelectTopPrefix(int take);
    }
}
