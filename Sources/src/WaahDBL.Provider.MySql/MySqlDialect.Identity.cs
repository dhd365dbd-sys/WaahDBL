using WaahDBL.Dialect;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// MySQL 的自增回读（<see cref="IIdentityDialect"/>）：<c>LAST_INSERT_ID()</c>。
    /// <para>
    /// ⚠️ 它是<b>连接级</b>的，且多行 INSERT 只记<b>第一个</b>生成的值
    /// （后续是 <c>LAST_INSERT_ID() + n</c>）。要与具体行严格配对，用
    /// <c>INSERT ... RETURNING</c>（MariaDB）或插入后按业务键回查。
    /// </para>
    /// </summary>
    public sealed partial class MySqlDialect : IIdentityDialect
    {
        /// <inheritdoc />
        public string LastInsertIdSql
        {
            get { return "SELECT LAST_INSERT_ID()"; }
        }
    }
}
