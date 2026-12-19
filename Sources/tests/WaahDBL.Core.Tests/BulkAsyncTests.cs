using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>批量 UPDATE / DELETE 的异步路径真的异步</b>（V89）。
    /// <para>
    /// 此前 <c>ExecuteAsync</c> 的批量分支是 <c>return ExecuteRows();</c> —— 一个同步方法
    /// 在 async 方法里完整跑完才返回 Task：<c>await</c> 时一个线程都没让出，
    /// <see cref="CancellationToken"/> 也完全无效。
    /// </para>
    /// <para>
    /// <b>怎么证明「真的异步」而不是结果对就行</b>：<see cref="FakeConnection.AsyncNonQueryCalls"/>
    /// 只在 <c>ExecuteNonQueryAsync</c> 被调用时自增。<c>DbCommand</c> 基类的
    /// <c>ExecuteNonQueryAsync</c> 默认是「同步跑完包一个已完成 Task」，所以如果实现退回同步，
    /// SQL 照样发得出去、结果照样对，<b>计数却是 0</b> —— 这正是要抓的。
    /// </para>
    /// </summary>
    public class BulkAsyncTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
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

        /// <summary>批量 UPDATE 的异步入口必须真的走 <c>ExecuteNonQueryAsync</c>。</summary>
        [Fact]
        public async Task Update_批量异步_真的走异步执行()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int affected = await db.Update<OrderProbe>()
                    .Set(o => o.Qty)
                    .Values(Rows(2))
                    .ExecuteAsync();

                Assert.Equal(1, affected);
                Assert.True(
                    connection.AsyncNonQueryCalls >= 1,
                    "批量 UPDATE 的异步入口没有调用 ExecuteNonQueryAsync（计数 = "
                    + connection.AsyncNonQueryCalls + "），说明又退回同步执行了。");
                Assert.Contains("UPDATE", string.Join(" | ", connection.SqlLog));
            }
        }

        /// <summary>批量 DELETE 同构。</summary>
        [Fact]
        public async Task Delete_批量异步_真的走异步执行()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int affected = await db.Delete<OrderProbe>()
                    .Values(Rows(2))
                    .ExecuteAsync();

                Assert.Equal(1, affected);
                Assert.True(
                    connection.AsyncNonQueryCalls >= 1,
                    "批量 DELETE 的异步入口没有调用 ExecuteNonQueryAsync（计数 = "
                    + connection.AsyncNonQueryCalls + "），说明又退回同步执行了。");
                Assert.Contains("DELETE", string.Join(" | ", connection.SqlLog));
            }
        }

        /// <summary>
        /// <b>取消令牌必须生效</b>：传已取消的令牌，批量路径应在发出任何一条 SQL 之前抛出。
        /// 修前这条恒不抛（同步方法不读令牌）。
        /// </summary>
        [Fact]
        public async Task Update_批量异步_已取消令牌立即抛出()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(async delegate
                {
                    await db.Update<OrderProbe>()
                        .Set(o => o.Qty)
                        .Values(Rows(2))
                        .ExecuteAsync(cts.Token);
                });

                // 取消发生在第一块执行之前 ⇒ 一条 DML 都不该发出去。
                Assert.DoesNotContain("UPDATE", string.Join(" | ", connection.SqlLog));
            }
        }

        /// <summary>
        /// <b>反向断言</b>：同步入口不应借用异步通道（否则「真异步」的断言会被同步路径污染，
        /// 计数就失去区分力了）。
        /// </summary>
        [Fact]
        public void Update_批量同步_不走异步入口()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Update<OrderProbe>().Set(o => o.Qty).Values(Rows(2)).Execute();

                Assert.Equal(0, connection.AsyncNonQueryCalls);
                Assert.Contains("UPDATE", string.Join(" | ", connection.SqlLog));
            }
        }

        /// <summary>
        /// <b>语义等价</b>：异步路径与同步路径发同样的 SQL 条数、返回同样的影响行数。
        /// 只改「怎么执行」不改「执行什么」—— 否则异步化就是一次静默的行为变更。
        /// </summary>
        [Fact]
        public async Task Update_批量异步与同步_发同样的SQL()
        {
            FakeConnection syncConnection = new FakeConnection();
            syncConnection.NonQueryResult = 1;

            FakeConnection asyncConnection = new FakeConnection();
            asyncConnection.NonQueryResult = 1;

            int syncAffected;
            using (WaahDBLContext db = CreateContext(syncConnection))
            {
                syncAffected = db.Update<OrderProbe>().Set(o => o.Qty).Values(Rows(3)).Execute();
            }

            int asyncAffected;
            using (WaahDBLContext db = CreateContext(asyncConnection))
            {
                asyncAffected = await db.Update<OrderProbe>()
                    .Set(o => o.Qty)
                    .Values(Rows(3))
                    .ExecuteAsync();
            }

            Assert.Equal(syncAffected, asyncAffected);
            Assert.Equal(
                string.Join(" | ", syncConnection.SqlLog),
                string.Join(" | ", asyncConnection.SqlLog));
        }
    }
}
