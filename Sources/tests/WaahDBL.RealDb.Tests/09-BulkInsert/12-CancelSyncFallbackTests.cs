using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkInsert
{
    /// <summary>
    /// <b>批量「如实同步」分支的取消检查</b>（D343）—— 补 MySQL / Oracle 的缺口。
    /// <para>
    /// <b>背景</b>：只有 SQL Server 实现了 <c>IBulkInsertAsyncDialect</c>；
    /// MySQL 的 <c>MySqlBulkCopy</c> 与 Oracle 的数组绑定<b>没有原生异步 API</b>，
    /// 所以 <c>ExecuteBulkAsync</c> 在这两家走「如实同步」分支。
    /// </para>
    /// <para>
    /// <b>该分支的取消语义</b>（B36 / D316）：<b>执行前</b>检查一次（已取消就不写）；
    /// <b>执行后</b>再检查一次（同步通道无法中途打断，但「数据已写入 + 调用方已取消」
    /// 必须如实报取消，不能假装成功）。此前那句检查一句都没有 —— 签名承诺可取消，
    /// 行为是不可取消。
    /// </para>
    /// <para>
    /// ⚠️ <b>本条用例要钉的是「不灌数据」</b>：只断言「抛了」不够 ——
    /// 如果检查放在执行<b>之后</b>且没有执行前那道，5000 行会先写进去再抛，
    /// 调用方看到的是取消、库里却多了 5000 行。所以必须同时断言行数。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BulkCancelSyncFallbackTests
    {
        /// <summary>统一的可复用体：跑一次「已取消的批量」，断言抛 + 不灌数据。</summary>
        private static async Task AssertCancelledWithoutWritingAsync(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);

                try
                {
                    long before = db.From<OrderItem>().Count();
                    Assert.True(before > 0, "种子行应有数据 —— 否则「没灌进去」不可区分。");

                    using (CancellationTokenSource cts = new CancellationTokenSource())
                    {
                        cts.Cancel();

                        await Assert.ThrowsAnyAsync<OperationCanceledException>(
                            delegate
                            {
                                return db.InsertInto<OrderItem>()
                                    .Values(BuildRows(5000))
                                    .ExecuteBulkAsync(new BulkConfig(), cts.Token);
                            })
                            .ConfigureAwait(false);
                    }

                    // ★ 关键断言：一行都没多。
                    Assert.Equal(before, db.From<OrderItem>().Count());
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        private static List<OrderItem> BuildRows(int count)
        {
            List<OrderItem> rows = new List<OrderItem>();
            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderItem
                {
                    OrderId = 9000 + i,
                    ProductName = "bulk-cancel",
                    Price = 1m
                });
            }

            return rows;
        }

        /// <summary><b>MySQL 的同步回退分支</b>：已取消 ⇒ 抛，且不灌数据。</summary>
        [RealDbFact(DbEngine.MySql)]
        public async Task MySql_已取消_同步分支不灌数据()
        {
            await AssertCancelledWithoutWritingAsync(DbEngine.MySql).ConfigureAwait(false);
        }

        /// <summary><b>Oracle 的同步回退分支</b>：同上。</summary>
        [RealDbFact(DbEngine.Oracle)]
        public async Task Oracle_已取消_同步分支不灌数据()
        {
            await AssertCancelledWithoutWritingAsync(DbEngine.Oracle).ConfigureAwait(false);
        }
    }
}
