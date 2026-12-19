using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>ExecuteBulkAsync 自开的事务必须异步提交 / 回滚</b>（B35 / D316）。
    /// <para>
    /// <b>缺陷</b>：<c>ExecuteBulkAsync</c> 里 <c>tx.Commit()</c> / <c>tx.Rollback()</c> 是
    /// <b>同步阻塞</b>调用 —— 在一个 <c>async</c> 方法里同步等数据库往返。
    /// 仓库自己的 D230 写得很清楚：「异步方法里做同步阻塞提交，等于『签名是 async、行为是 sync』。」
    /// </para>
    /// <para>
    /// <b>为什么现有用例测不出</b>：<c>BulkFallbackTransactionTests</c> 只覆盖<b>降级路径</b>
    /// （原生握手失败 → 多行 VALUES），那条路径的提交本来就写着 <c>CommitAsync</c>；
    /// <b>成功路径</b>（原生通道直接成功）一条用例都没有。
    /// </para>
    /// </summary>
    public class BulkAsyncCommitTests
    {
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
        /// <b>原生通道成功 ⇒ 自开事务必须 <c>CommitAsync</c></b>（修前是同步 <c>Commit()</c>）。
        /// </summary>
        [Fact]
        public async Task ExecuteBulkAsync_原生通道成功_异步提交()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SuccessfulBulkDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                BulkResult result = await db.InsertInto<OrderProbe>()
                    .Values(Rows(3))
                    .ExecuteBulkAsync(new BulkConfig());

                Assert.Equal(BulkPath.NativeBulk, result.PathUsed);

                // ★ 入口自开了一层事务（无活动事务 + 事务性通道）。
                //   用 BegunTransactions 而不是 LastCommandTransaction：原生通道不建命令，
                //   后者恒为 null（ActiveTransaction 提交后也被置空）。
                Assert.NotEmpty(connection.BegunTransactions);
                FakeTransaction transaction = connection.BegunTransactions[0];
                Assert.True(
                    transaction.CommittedAsync,
                    "ExecuteBulkAsync 自开的事务被同步 Commit() 收尾了（D230）：签名是 async、行为是 sync。");
            }
        }

        /// <summary>「有原生通道且事务安全」的方言：BulkInsert 直接成功。</summary>
        private sealed class SuccessfulBulkDialect : TestDialect, IBulkInsertDialect
        {
            public SuccessfulBulkDialect()
            {
                // ★ 必须显式置 true：`UsesNonTransactionalNativeChannel` 的判据是
                //   「实现了 IBulkInsertDialect **且** SupportsTransactionalBulk 为 false」——
                //   为 false 时入口<b>故意不自开事务</b>（MySQL LOAD DATA 形态），
                //   那样本用例就测不到「自开的事务怎么收尾」。
                Capabilities.SupportsTransactionalBulk = true;
            }

            public int BulkInsert(
                DbConnection connection,
                DbTransaction transaction,
                string schema,
                string tableName,
                IList<ColumnInfo> columns,
                IList<object> entities)
            {
                return entities.Count;
            }
        }
    }
}
