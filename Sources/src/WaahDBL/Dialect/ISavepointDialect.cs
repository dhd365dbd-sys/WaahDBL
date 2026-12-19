namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>保存点（SAVEPOINT）</b>的方言翻译钩子（主计划 §4.12）。
    /// <para>
    /// 与 <see cref="ILockDialect"/> / <see cref="IOutputDialect"/> 同属「可选能力」——
    /// 保存点语句的五库差异（<c>SAVEPOINT</c> vs <c>SAVE TRAN</c>）无法收敛到
    /// <see cref="IDialect"/> 纯函数，故拆成独立接口，按 <c>as</c> 转型取用。
    /// </para>
    /// <para>
    /// 无状态约定与 <see cref="IDialect"/> 一致：所有成员都是纯函数，
    /// 只把「C# 事务动作」翻译成「目标库的一条/零条 SQL 文本」，不持有连接、不发送命令。
    /// 真正发 SQL 的是执行层（Transaction）。
    /// </para>
    /// <para>
    /// ★ <b>生命周期收口史（P22 → P24）—— 事务的「开 / 交 / 滚」全部不再由本框架发 SQL：</b>
    /// </para>
    /// <list type="bullet">
    /// <item><b>P22（Bug1 甲案）删除 <c>TranslateBegin</c></b>：开启事务由
    /// <c>DbConnection.BeginTransaction</c> 权威管理。此前两处都开（ADO.NET + 一条手写
    /// <c>BEGIN</c>）导致双开 —— SQLite 硬报错、SQL Server 静默丢数据（P0）。
    /// 隔离级别一并交给 <c>BeginTransaction(IsolationLevel)</c>。</item>
    /// <item><b>P24 删除 <c>TranslateCommit</c> / <c>TranslateRollback</c></b>：同一类错误在收尾侧的
    /// 复现 —— 框架先发一条裸 <c>COMMIT</c>，再去调 <c>transaction.Commit()</c>，
    /// 而 SQLite 的事务由驱动侧的 <c>SqliteTransaction</c> 持有，那条裸 <c>COMMIT</c>
    /// 已把驱动侧事务终结，于是紧随其后的 <c>Commit()</c> 硬报错
    /// <c>cannot commit - no transaction is active</c>（P23 真库探针实证）。
    /// 现在提交/回滚整件事都交给 <c>DbTransaction.Commit()</c> / <c>Rollback()</c>。</item>
    /// </list>
    /// <para>
    /// <b>本框架因此只发 SAVEPOINT 系列 SQL</b> —— 那是 ADO.NET 没有对应 API、必须由本框架发的东西。
    /// 换言之：<b>凡 ADO.NET 能做的事，一律不做第二次</b>。
    /// </para>
    /// </summary>
    public interface ISavepointDialect
    {
        /// <summary>翻译「创建保存点」。</summary>
        /// <param name="name">保存点名。</param>
        /// <returns>SQL 文本（如 <c>SAVEPOINT sp_1</c> / <c>SAVE TRAN sp_1</c>）。</returns>
        string TranslateSavepoint(string name);

        /// <summary>翻译「回滚到保存点」。</summary>
        /// <param name="name">保存点名。</param>
        /// <returns>SQL 文本（如 <c>ROLLBACK TO SAVEPOINT sp_1</c> / <c>ROLLBACK TRAN sp_1</c>）。</returns>
        string TranslateRollbackToSavepoint(string name);

        /// <summary>
        /// 翻译「释放保存点」。不支持方言（SQL Server / Oracle）返回空串（no-op）。
        /// </summary>
        /// <param name="name">保存点名。</param>
        /// <returns>SQL 文本（如 <c>RELEASE SAVEPOINT sp_1</c>），或空串。</returns>
        string TranslateReleaseSavepoint(string name);
    }
}
