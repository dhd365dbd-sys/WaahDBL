namespace WaahDBL
{
    /// <summary>
    /// <b>语句的执行意图</b>（D288）—— 决定路由到写主还是只读副本。
    /// <para>
    /// <b>为什么由 Builder 显式声明而不是"从 SQL 文本猜"</b>：
    /// FreeSql 用 <c>cmdText.StartsWith("SELECT")</c> 判断，但存储过程、<c>SELECT ... FOR UPDATE</c>、
    /// <c>WITH ... UPDATE</c> 都会被误判成读，**写操作打到从库**是数据事故。
    /// 本库的 DML 是显式 API（<c>InsertInto</c> / <c>Update</c> / <c>Delete</c> / <c>Upsert</c>），
    /// Builder 在构建期就知道意图 —— 不需要猜。
    /// </para>
    /// <para>
    /// <b>默认值是安全底线</b>：<c>Ado</c> 的旧签名一律按 <see cref="Write"/> 处理 ——
    /// 漏标只会"该读走主库"（性能损失），不会"该写走到从库"（数据错误）。
    /// </para>
    /// </summary>
    public enum SqlCommandKind
    {
        /// <summary>纯读（SELECT / COUNT / EXISTS）。可走只读副本。</summary>
        Read,

        /// <summary>写（INSERT / UPDATE / DELETE / MERGE / DDL）。必走写主。</summary>
        Write,

        /// <summary>
        /// 读写混合（<c>INSERT/UPDATE ... OUTPUT</c> / <c>RETURNING</c>）。
        /// 必走写主 —— 它的"读"是对刚写的数据的读取，从库看不到。
        /// </summary>
        ReadWrite,
    }
}
