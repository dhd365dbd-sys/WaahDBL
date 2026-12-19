using WaahDBL.Dialect;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 的自增回读（<see cref="IIdentityDialect"/>）。
    /// <para>
    /// 用 <c>SCOPE_IDENTITY()</c> 而不是 <c>@@IDENTITY</c>：后者会被<b>触发器里的插入</b>改写 ——
    /// 表上有审计触发器时，<c>@@IDENTITY</c> 拿到的是触发器写的另一张表的 id（静默错值）。
    /// <c>SCOPE_IDENTITY()</c> 只看当前作用域，正是"我刚插的那一行"。
    /// </para>
    /// <para>
    /// <c>CAST(... AS bigint)</c>：原返回值是 <c>numeric(38,0)</c>，驱动会给 <c>decimal</c>；
    /// 直接转 <c>long</c> 更省事，也避免小数位带来的意外。
    /// </para>
    /// </summary>
    public sealed partial class SqlServerDialect : IIdentityDialect
    {
        /// <inheritdoc />
        public string LastInsertIdSql
        {
            get { return "SELECT CAST(SCOPE_IDENTITY() AS bigint)"; }
        }
    }
}
