using WaahDBL.Dialect;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 的自增回读（<see cref="IIdentityDialect"/>）：<c>lastval()</c>。
    /// <para>
    /// <c>lastval()</c> 返回<b>本会话最后取过的序列值</b> —— 只在插入用了序列
    /// （<c>serial</c> / <c>GENERATED … AS IDENTITY</c>）时成立。手工指定 id 的插入
    /// 不会更新它（此时返回的是"更早那次"的值，<b>会静默给错</b>）。
    /// </para>
    /// <para>
    /// 要严格配对请用 <c>INSERT ... RETURNING id</c>（本库的 <c>Output()</c> / 原生 SQL 都支持）——
    /// 这也是 PG 上唯一没有歧义的写法。
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect : IIdentityDialect
    {
        /// <inheritdoc />
        public string LastInsertIdSql
        {
            get { return "SELECT lastval()"; }
        }
    }
}
