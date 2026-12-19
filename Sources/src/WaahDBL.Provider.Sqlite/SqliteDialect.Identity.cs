using WaahDBL.Dialect;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>
    /// SQLite 的自增回读（<see cref="IIdentityDialect"/>）：<c>last_insert_rowid()</c>。
    /// <para>
    /// ⚠️ 连接级，且<b>删除行不会让它回退</b> —— 它是"最后插入的 rowid"，不是"表里最大的 rowid"。
    /// 触发器等隔离问题与 SQL Server 的 <c>@@IDENTITY</c> 类似，但 SQLite 没有
    /// <c>SCOPE_IDENTITY</c> 的等价物，只能接受这一点。
    /// </para>
    /// </summary>
    public sealed partial class SqliteDialect : IIdentityDialect
    {
        /// <inheritdoc />
        public string LastInsertIdSql
        {
            get { return "SELECT last_insert_rowid()"; }
        }
    }
}
