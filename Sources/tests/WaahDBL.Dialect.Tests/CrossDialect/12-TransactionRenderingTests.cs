using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>保存点（SAVEPOINT）</b>的跨方言翻译对照（主计划 §4.12.3）。
    /// <para>
    /// ★ <b>生命周期收口史（P22 → P24）—— 事务的「开 / 交 / 滚」都不再由本框架出 SQL：</b>
    /// </para>
    /// <list type="bullet">
    /// <item><b>P22（Bug1 甲案）：删掉 5 条 <c>Begin_*</c> 用例。</b>它们断言 <c>TranslateBegin</c>
    /// 的五库翻译（<c>BEGIN TRAN</c> / <c>BEGIN</c> / <c>START TRANSACTION</c> / no-op
    /// 以及各自的隔离级别前缀）。那条翻译与 <c>DbConnection.BeginTransaction</c> 重复，
    /// 导致事务被开两次（SQLite 硬报错、SQL Server 静默丢数据 = Bug1，P0）。</item>
    /// <item><b>P24：删掉 <c>CommitRollback_五库翻译</c>。</b>同一类错误在收尾侧的复现 ——
    /// 框架先发一条裸 <c>COMMIT</c> 再去调 <c>transaction.Commit()</c>，
    /// 而驱动侧事务已被那条裸 SQL 终结 ⇒ <c>cannot commit - no transaction is active</c>
    /// （P23 真库探针实证）。现由 P24 反向断言钉死。</item>
    /// </list>
    /// <para>
    /// 保留的只有 <b>ADO.NET 没有对应 API</b> 的 SAVEPOINT 三件套
    /// （<c>SavePoint</c> / <c>RollbackToSavepoint</c> / <c>ReleaseSavepoint</c>）。
    /// </para>
    /// </summary>
    public class TransactionRenderingTests
    {
        private static ISavepointDialect AsSavepoint(IDialect dialect)
        {
            ISavepointDialect sp = dialect as ISavepointDialect;
            Assert.NotNull(sp);
            return sp;
        }

        /// <summary>
        /// <b>P22 反向断言</b>：<see cref="ISavepointDialect"/> 上<b>不再有</b> <c>TranslateBegin</c>。
        /// 这是甲案的编译期契约 —— 谁把这条翻译加回来，本用例立刻红
        /// （比注释更可靠：注释会被忽略，测试不会）。
        /// </summary>
        [Fact]
        public void ISavepointDialect_不再暴露TranslateBegin()
        {
            Assert.Null(typeof(ISavepointDialect).GetMethod("TranslateBegin"));
        }

        /// <summary>
        /// <b>P24 反向断言</b>：<see cref="ISavepointDialect"/> 上<b>不再有</b>
        /// <c>TranslateCommit</c> / <c>TranslateRollback</c> —— 收尾也归 ADO.NET。
        /// </summary>
        [Fact]
        public void ISavepointDialect_不再暴露TranslateCommit与TranslateRollback()
        {
            Assert.Null(typeof(ISavepointDialect).GetMethod("TranslateCommit"));
            Assert.Null(typeof(ISavepointDialect).GetMethod("TranslateRollback"));
        }

        [Fact]
        public void SavePoint_SqlServer_用SAVE_TRAN关键字()
        {
            Assert.Equal("SAVE TRAN sp_1", AsSavepoint(new SqlServerDialect()).TranslateSavepoint("sp_1"));
        }

        [Fact]
        public void SavePoint_其余四库_用SAVEPOINT关键字()
        {
            Assert.Equal("SAVEPOINT sp_1", AsSavepoint(new PostgreSqlDialect()).TranslateSavepoint("sp_1"));
            Assert.Equal("SAVEPOINT sp_1", AsSavepoint(new MySqlDialect()).TranslateSavepoint("sp_1"));
            Assert.Equal("SAVEPOINT sp_1", AsSavepoint(new OracleDialect()).TranslateSavepoint("sp_1"));
            Assert.Equal("SAVEPOINT sp_1", AsSavepoint(new SqliteDialect()).TranslateSavepoint("sp_1"));
        }

        [Fact]
        public void RollbackTo_SqlServer_用ROLLBACK_TRAN()
        {
            Assert.Equal(
                "ROLLBACK TRAN sp_1",
                AsSavepoint(new SqlServerDialect()).TranslateRollbackToSavepoint("sp_1"));
        }

        [Fact]
        public void RollbackTo_Sqlite_省略SAVEPOINT关键字()
        {
            Assert.Equal(
                "ROLLBACK TO sp_1",
                AsSavepoint(new SqliteDialect()).TranslateRollbackToSavepoint("sp_1"));
        }

        [Fact]
        public void ReleaseSavepoint_PgMySqlSqlite_真执行()
        {
            Assert.Equal("RELEASE SAVEPOINT sp_1", AsSavepoint(new PostgreSqlDialect()).TranslateReleaseSavepoint("sp_1"));
            Assert.Equal("RELEASE SAVEPOINT sp_1", AsSavepoint(new MySqlDialect()).TranslateReleaseSavepoint("sp_1"));
            Assert.Equal("RELEASE sp_1", AsSavepoint(new SqliteDialect()).TranslateReleaseSavepoint("sp_1"));
        }

        [Fact]
        public void ReleaseSavepoint_SqlServerOracle_noOp()
        {
            Assert.Equal("", AsSavepoint(new SqlServerDialect()).TranslateReleaseSavepoint("sp_1"));
            Assert.Equal("", AsSavepoint(new OracleDialect()).TranslateReleaseSavepoint("sp_1"));
        }
    }
}
