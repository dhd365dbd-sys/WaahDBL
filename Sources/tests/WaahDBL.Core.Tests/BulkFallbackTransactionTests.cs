using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>降级回多行 VALUES 时必须自带事务</b>（P43）。
    /// <para>
    /// <b>缺陷形态</b>（同步版早就修了，异步版没跟）：入口层在「非事务性原生通道」情形下
    /// <b>故意不自开事务</b>（MySQL 的 LOAD DATA 在事务内会隐式提交 ⇒ 自开只会让它握手期拒绝），
    /// 于是「原生通道在可降级阶段失败 ⇒ 降级回多行 VALUES」这条路上，
    /// <b>同步版</b>会补一层事务（<c>ExecuteBulkViaValuesInOwnTransactionIfNeeded</c>），
    /// <b>异步版</b>原先直接调 <c>ExecuteBulkViaValuesCoreAsync</c> ⇒ 每块一次独立自动提交。
    /// </para>
    /// <para>
    /// <b>后果不是「少一个 BEGIN」</b>：分块写入到第 3 块才失败时，前 2 块已经落库且<b>无法回滚</b> ——
    /// 半批脏数据，而调用方只收到一条异常。MES 里「SN 追溯链只写了一半」正是这类。
    /// </para>
    /// <para>
    /// <b>判据为什么是 <c>LastCommandTransaction</c></b>：它由 <c>FakeCommand.RecordSql</c> 记录
    /// 「这条命令挂到哪个 DbTransaction」，而 <c>null</c> 正是「未参与者」的精确表示 ——
    /// 比「SQL 文本里有没有 BEGIN」可靠（本库从不发 TCL，BEGIN 根本不在文本里）。
    /// </para>
    /// </summary>
    public class BulkFallbackTransactionTests
    {
        [Fact]
        public async Task 异步降级_无活动事务_必须自开一层并提交()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            WaahDBLOptions options = new WaahDBLOptions();
            // 有原生通道 + SupportsTransactionalBulk=false ⇒ 入口层不自开事务（走的就是缺陷路径）
            options.Dialect = new HandshakeFailingBulkDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                BulkResult result = await db.InsertInto<OrderProbe>()
                    .Values(Rows(3))
                    .ExecuteBulkAsync(AutoConfig());

                Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                Assert.True(result.WasFallback);

                // ★ 核心断言：降级出来的多行 VALUES 必须挂在一个事务上。
                //   修前这里恒为 null ⇒ 每块自动提交 ⇒ 中途失败 = 半批脏数据。
                Assert.True(
                    connection.LastCommandTransaction != null,
                    "降级回多行 VALUES 时没有事务：分块中途失败会留下半批已提交的脏数据。");

                FakeTransaction transaction = Assert.IsType<FakeTransaction>(connection.LastCommandTransaction);
                Assert.True(transaction.CommittedAsync, "降级路径的事务应当异步提交（不是同步 Commit 偷跑）。");
            }
        }

        [Fact]
        public async Task 异步降级_已有活动事务_不得再造一层()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new HandshakeFailingBulkDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                using (Execution.WaahDBLTransaction outer = db.BeginTransaction())
                {
                    BulkResult result = await db.InsertInto<OrderProbe>()
                        .Values(Rows(3))
                        .ExecuteBulkAsync(AutoConfig());

                    Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);

                    // 复用外层事务：命令挂的就是外层那一层，且它还没被提交（提交权在调用方）。
                    Assert.Same(connection.ActiveTransaction, connection.LastCommandTransaction);
                    Assert.False(((FakeTransaction)connection.LastCommandTransaction).Committed);

                    outer.Commit();
                }
            }
        }

        /// <summary>
        /// <b>降级路径「第 2 块」失败 ⇒ 事务必须回滚</b>（D347）。
        /// <para>
        /// <b>为什么是第 2 块</b>：6000 行会分成 3 块（实测 `SqlLog` 里 3 条 INSERT）。
        /// 第 1 块成功、第 2 块失败 —— 这才走到「前 1 块已执行、必须回滚」。
        /// 用 `ExecuteThrows`（一抛就全抛）时失败发生在<b>事务开始前</b>，`catch` 里的回滚压根跑不到。
        /// </para>
        /// <para>
        /// <b>判据为什么是 <c>RolledBackAsync</c></b>：D346 之后它只由 `RollbackAsync` 设置，
        /// `Rollback()` 不再碰它 —— 所以它同时证明「回滚发生了」和「走的是异步那条」。
        /// </para>
        /// </summary>
        [Fact]
        public async Task 异步降级_第2块失败_回滚必须完成()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            connection.NonQueryInterceptor = delegate(int callIndex)
            {
                return callIndex == 2
                    ? new OperationCanceledException("模拟第 2 块取消")
                    : null;
            };

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new HandshakeFailingBulkDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(delegate
                {
                    return db.InsertInto<OrderProbe>()
                        .Values(Rows(6000))
                        .ExecuteBulkAsync(AutoConfig());
                });

                FakeTransaction transaction = (FakeTransaction)connection.LastCommandTransaction;
                Assert.NotNull(transaction);

                Assert.True(
                    transaction.RolledBackAsync,
                    "降级路径第 2 块失败后没有回滚 —— 第 1 块会留在库里。");

                Assert.False(transaction.CommittedAsync);
                Assert.False(transaction.Committed);
            }
        }

        /// <summary>
        /// 默认策略是 <c>ForceBulkCopy</c>（任何失败都抛）—— 想走到降级分支必须显式要 <c>Auto</c>。
        /// 这也是真实用法：只有 Auto 才承诺「握手期失败可安全降级」。
        /// </summary>
        private static BulkConfig AutoConfig()
        {
            return new BulkConfig { Strategy = BulkStrategy.Auto };
        }

        private static List<OrderProbe> Rows(int count)
        {
            List<OrderProbe> rows = new List<OrderProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderProbe { Id = i + 1, LotNo = "L" + i, Qty = i + 1m, Status = "New" });
            }

            return rows;
        }

        /// <summary>
        /// 「有原生通道、但通道事务不安全（MySQL LOAD DATA 形态）、且握手期就失败」的方言。
        /// 三个条件缺一不可 —— 少任何一个都走不到 <c>HandleBulkFailure</c> 的降级分支。
        /// </summary>
        private sealed class HandshakeFailingBulkDialect : TestDialect, IBulkInsertDialect
        {
            public HandshakeFailingBulkDialect()
            {
                // MySQL 形态：通道在事务内会隐式提交 ⇒ 入口层不自开事务。
                Capabilities.SupportsTransactionalBulk = false;
            }

            public int BulkInsert(
                DbConnection connection,
                DbTransaction transaction,
                string schema,
                string tableName,
                IList<ColumnInfo> columns,
                IList<object> entities)
            {
                // 握手期失败（零数据写入前）：按约定允许安全降级。
                throw new BulkHandshakeException("模拟 LOAD DATA 握手失败（权限/服务端开关）。", null);
            }
        }
    }
}
