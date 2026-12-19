namespace WaahDBL.Dialect
{
    /// <summary>
    /// 方言的**必选核心**接口（D49）。
    /// <para>
    /// C# 6.0 没有 default interface members，所以可选钩子不能挂在这里给默认实现。
    /// 拆分规则（V18 §4）：本接口只放<b>任何 provider 都必须实现</b>的数据与纯函数；
    /// 能力相关的钩子按"能力标志门控 + 独立小接口 + <c>as</c> 转型"取用
    /// （如 <c>IUpsertDialect</c> / <c>IFunctionDialect</c> / <c>ILockDialect</c>），
    /// 标志为 ✅ 却转型失败 → 构建期抛。
    /// </para>
    /// <para>
    /// 本接口的实现必须是<b>无状态</b>的：所有成员都是纯函数或常量，
    /// 任何随调用而变化的状态都属于 Execution 层，不属于方言。
    /// </para>
    /// </summary>
    public interface IDialect
    {
        /// <summary>方言名（如 "SqlServer" / "PostgreSql"）。用于诊断信息与注册表键。</summary>
        string Name { get; }

        /// <summary>能力标志集（项数以 <see cref="DialectCapabilities"/> 的测试闸门为准）。</summary>
        DialectCapabilities Capabilities { get; }

        /// <summary>参数前缀：<c>@</c>（SQL Server / PG / MySQL / SQLite）或 <c>:</c>（Oracle）。</summary>
        string ParameterPrefix { get; }

        /// <summary>
        /// 单条语句可承载的最大参数个数（V74，批量分块的参数上限）。
        /// <para>
        /// 用于批量 Update/Delete 的 IN / OR / CASE 分块：单块参数数一旦超过该值就再拆，
        /// 防止 SQL Server 2100 / Oracle 999 等数据库参数上限报错。值 0 表示方言无上限（不做拆分）。
        /// </para>
        /// </summary>
        int MaxInParameterCount { get; }

        /// <summary>
        /// 引用（转义）一个标识符。表名、列名、别名一律经此方法，禁止字符串直拼。
        /// </summary>
        /// <param name="name">原始标识符。</param>
        /// <returns>已加引号形态的标识符。</returns>
        string QuoteIdentifier(string name);

        /// <summary>
        /// 渲染"只取前 N 行"的分页片段（含前导空格）。
        /// </summary>
        /// <param name="take">行数。</param>
        /// <returns>SQL 片段，如 <c> LIMIT 10</c>。</returns>
        string SelectPagination(int take);

        /// <summary>
        /// 渲染"跳过 N 行后取 M 行"的分页片段（含前导空格）。
        /// <para>
        /// ⚠️ 已知约束：SQL Server / Oracle 的 <c>OFFSET … FETCH</c> 语法**要求 ORDER BY 存在**，
        /// 无 ORDER BY 时分页非法。渲染器在实现分页防线（D23 同批）时必须补这条构建期校验，
        /// 不能指望方言在渲染期补救。
        /// </para>
        /// </summary>
        /// <param name="skip">跳过的行数。</param>
        /// <param name="take">取的行数。</param>
        /// <returns>SQL 片段，如 <c> LIMIT 10 OFFSET 20</c>。</returns>
        string SelectPagination(int skip, int take);

        /// <summary>
        /// LIKE 的 ESCAPE 子句片段（含前导空格，主计划 §4.17.1）。
        /// <para>
        /// 五库对转义字符 <c>\</c> 的字面量写法不同：多数库写 <c>ESCAPE '\'</c>，
        /// MySQL 因 <c>\</c> 本身是默认转义符，须双写为 <c>ESCAPE '\\'</c>。
        /// 返回完整片段让方言自决，核心渲染器不做任何方言判断。
        /// </para>
        /// </summary>
        /// <param name="escapeChar">转义字符。</param>
        /// <returns>SQL 片段，如 <c> ESCAPE '\'</c>。</returns>
        string LikeEscapeClause(char escapeChar);
    }
}
