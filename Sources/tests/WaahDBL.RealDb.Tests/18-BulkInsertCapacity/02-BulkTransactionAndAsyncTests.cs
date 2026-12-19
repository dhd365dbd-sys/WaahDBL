using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkInsertCapacity
{
    /// <summary>
    /// <b>批量插入的事务原子性与异步真实性</b>（G3 / G4）。
    /// <para>
    /// <b>G3</b>：<c>ExecuteBulk</c> 此前只取「已有事务」（<c>GetOpenTransaction</c>，可为 null）
    /// 就直接灌数据；SQL Server 的原生通道用 <c>SqlBulkCopyOptions.Default</c>（不带内部事务），
    /// 于是没有外层事务时中途失败会<b>留下部分行且不可回滚</b>。修复后「无活动事务就自开一层」，
    /// 与 <c>BatchUpdate</c> / <c>BatchDelete</c> 一致。
    /// </para>
    /// <para>
    /// <b>G4</b>：<c>ExecuteBulkAsync</c> 此前是 <c>Task.FromResult(ExecuteBulk(...))</c> 的假异步。
    /// 现在多行 VALUES 路径走 <c>ExecuteNonQueryAsync</c>、SQL Server 原生通道走
    /// <c>SqlBulkCopy.WriteToServerAsync</c>；取消令牌能真正中断执行（同步版不可能响应取消）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BulkTransactionAndAsyncTests
    {
        private static List<OrderItem> BuildRows(int count)
        {
            List<OrderItem> rows = new List<OrderItem>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderItem { OrderId = 1, ProductName = "p" + i, Price = 1.00m, Qty = 1 });
            }
            return rows;
        }

        /// <summary>
        /// <b>G3：无活动事务时批量插入失败必须整体回滚</b>。
        /// <para>
        /// 造一个必然在执行期失败的批：第二行 <c>ProductName = null</c>（该列 <c>NOT NULL</c>）。
        /// 修复前 SQL Server 的 SqlBulkCopy 可能已写入第一行、且无事务可回滚 ⇒ 表里残留脏数据；
        /// 修复后自开事务、失败 Rollback ⇒ 行数与种子一致（6 条）。
        /// </para>
        /// <para>
        /// 断言的是<b>行数不变</b>，而不是「抛没抛」—— 抛异常本来就是预期，关键是别留脏数据。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteBulk_无活动事务_失败整体回滚(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    List<OrderItem> rows = new List<OrderItem>
                    {
                        new OrderItem { OrderId = 1, ProductName = "ok", Price = 1.00m, Qty = 1 },
                        new OrderItem { OrderId = 1, ProductName = null, Price = 1.00m, Qty = 1 }
                    };

                    Assert.ThrowsAny<Exception>(() =>
                        db.InsertInto<OrderItem>()
                            .Values(rows)
                            .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow }));

                    // 种子 6 条，一行都不该多出来。
                    Assert.Equal(6L, db.From<OrderItem>().Count());
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>G4 功能面</b>：<c>ExecuteBulkAsync</c> 在五方言上都能完成并返回正确行数。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task ExecuteBulkAsync_成功_行数正确(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    BulkResult result = await db.InsertInto<OrderItem>()
                        .Values(BuildRows(100))
                        .ExecuteBulkAsync(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow })
                        .ConfigureAwait(false);

                    Assert.Equal(100, result.AffectedRows);
                    Assert.Equal(106L, db.From<OrderItem>().Count());
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>G4 真异步证据（SQL Server）</b>：传入<b>已取消</b>的令牌，必须抛
        /// <see cref="OperationCanceledException"/>。
        /// <para>
        /// 这条能区分「真异步」与「<c>Task.FromResult(同步执行)</c>」：同步的
        /// <c>WriteToServer</c> 完全不看令牌，会照常跑完并成功；只有真正把令牌透传给
        /// <c>WriteToServerAsync</c>，才会立刻取消。
        /// </para>
        /// <para>
        /// 只测 SQL Server —— 本库目前仅它实现了 <c>IBulkInsertAsyncDialect</c>
        /// （MySQL 的 MySqlBulkCopy 与 Oracle 数组绑定没有原生异步 API）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public async Task ExecuteBulkAsync_已取消的令牌_抛取消异常()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                RealDbJoinScratch.Recreate(DbEngine.SqlServer, db);
                try
                {
                    using (CancellationTokenSource cts = new CancellationTokenSource())
                    {
                        cts.Cancel();

                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                            db.InsertInto<OrderItem>()
                                .Values(BuildRows(5000))
                                .ExecuteBulkAsync(new BulkConfig(), cts.Token))
                            .ConfigureAwait(false);
                    }

                    // 取消后不留脏数据（事务回滚）。
                    Assert.Equal(6L, db.From<OrderItem>().Count());
                }
                finally
                {
                    RealDbJoinScratch.Drop(DbEngine.SqlServer, db);
                }
            }
        }
    }
}
