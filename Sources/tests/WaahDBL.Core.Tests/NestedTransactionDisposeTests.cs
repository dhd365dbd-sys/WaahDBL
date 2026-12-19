using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>WaahDBLContext.Dispose</c> 收尾事务的两个不变式</b>（P43）。
    /// <list type="number">
    /// <item><b>嵌套几层，收的就该是「整个事务」</b>：原先它调 <c>_activeTransaction.Rollback()</c>，
    /// 而那个方法是<b>深度感知</b>的 —— 深度 3 时只 <c>ROLLBACK TO SAVEPOINT sp_2</c>，
    /// 外层事务仍然活着。紧随其后的临时表清理要发 DROP（DDL），Oracle 上<b>隐式提交</b>：
    /// 用户未提交的 DML 被静默落库。这正是那条「必须在删表前回滚」的注释想防的事，
    /// 只是防错了对象。</item>
    /// <item><b>回滚没做成就不许发 DDL</b>：原先把回滚异常整个吞掉，然后照常清理临时表 ——
    /// 「回滚失败」+「DDL 隐式提交」叠加 = 数据照样落库，还顺手删了表。</item>
    /// </list>
    /// <para>
    /// <b>为什么用假连接</b>：真库上「回滚失败」造不稳定（Oracle 要专门夹具），
    /// 而「回滚有没有真的发生」在真库上只能靠数据副作用反推 —— 这里看
    /// <see cref="FakeTransaction.RolledBack"/> 与 <see cref="FakeConnection.SqlLog"/> 就够。
    /// </para>
    /// </summary>
    public class NestedTransactionDisposeTests
    {
        [Table("t_dispose_probe")]
        public class DisposeProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        private static WaahDBLContext CreateContext(FakeConnection connection, bool withTempTableSupport)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = withTempTableSupport
                ? (WaahDBL.Dialect.IDialect)new TempTableTestDialect()
                : new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 深度 2 时 Context 释放，必须回滚<b>整个 ADO.NET 事务</b>（而不是只回滚最内层保存点）。
        /// </summary>
        [Fact]
        public void 嵌套两层_释放时回滚整个事务_不只最内层()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection, false))
            {
                db.BeginTransaction();
                db.BeginTransaction();   // 深度 2：内层落到 SAVEPOINT sp_1

                Assert.NotNull(connection.ActiveTransaction);
            }

            FakeTransaction transaction = connection.ActiveTransaction;
            // 修前：只发了 ROLLBACK TO SAVEPOINT，DbTransaction 从未被回滚（RolledBack=false），
            // 外层事务仍活着 —— 随后任何 DDL（临时表 DROP / 业务 DDL）都会把它隐式提交。
            Assert.True(
                transaction == null || transaction.RolledBack,
                "释放 Context 时没有回滚整个事务：嵌套层只回滚了最内层保存点，"
                + "外层事务仍然活着，后续 DDL 在 Oracle 上会把未提交的 DML 静默落库。");
        }

        /// <summary>
        /// 回滚失败（连接已断 / 驱动拒绝）时，<b>绝不能</b>接着发 DDL 清理临时表 ——
        /// 那些 DDL 在 Oracle 上会隐式提交「本该被回滚」的事务。
        /// </summary>
        [Fact]
        public void 回滚失败_不得继续发DDL清理临时表()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection, true))
            {
                // 故意不用 using：这张表要靠 Context 释放时的兜底清理来删。
                TempTable<DisposeProbe> leaked = db.TempTable<DisposeProbe>("leak").Create();
                Assert.NotNull(leaked);

                db.BeginTransaction();

                // 让回滚失败：模拟连接被踢断 / 驱动拒绝回滚。
                Assert.NotNull(connection.ActiveTransaction);
                connection.ActiveTransaction.RollbackFailure =
                    new InvalidOperationException("模拟连接已断，回滚失败");
            }

            Assert.DoesNotContain(
                connection.SqlLog,
                delegate(string sql) { return sql.StartsWith("DROP", StringComparison.Ordinal); });
        }
    }
}
