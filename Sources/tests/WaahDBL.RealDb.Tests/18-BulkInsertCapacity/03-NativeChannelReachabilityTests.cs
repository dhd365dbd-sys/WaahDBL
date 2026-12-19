using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkInsertCapacity
{
    /// <summary>
    /// <b>原生批量通道「可达性」</b>：<c>ExecuteBulk()</c> 到底能不能走到
    /// <c>BulkPath.NativeBulk</c>。
    /// <para>
    /// <b>背景（回归）</b>：G3 给 <c>ExecuteBulk</c> 加了「无活动事务则自开一层」，以保证整批原子。
    /// 但 MySQL 的原生通道走 <c>LOAD DATA LOCAL INFILE</c>，它<b>一遇事务就在握手期拒绝</b>
    /// （隐式提交会破坏外层事务）。两条规则叠加的后果是：
    /// </para>
    /// <list type="bullet">
    /// <item>默认策略 <c>ForceBulkCopy</c>（不降级）⇒ <c>ExecuteBulk()</c> <b>必然抛异常</b>；</item>
    /// <item><c>Auto</c> ⇒ 静默降级为多行 VALUES，<b>原生通道永远走不到</b>。</item>
    /// </list>
    /// <para>
    /// 也就是说 MySQL 上「批量插入」这个 API 整体不可用（要么炸、要么慢一倍）。
    /// 修法：<b>只有「通道本身支持事务」的方言才在入口自开事务</b>
    /// （判据 <c>SupportsTransactionalBulk</c>）；非事务性通道直接执行 ——
    /// 它物理上就无法原子（LOAD DATA 自身隐式提交），假装能原子只会让 API 失效。
    /// 要原子请用 <c>Execute()</c>（多行 VALUES，自带事务）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class NativeChannelReachabilityTests
    {
        private static List<OrderItem> BuildRows(int count)
        {
            List<OrderItem> rows = new List<OrderItem>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderItem
                {
                    OrderId = 1,
                    ProductName = "native" + i,
                    Price = 1.00m,
                    Qty = 1
                });
            }

            return rows;
        }

        private static void WithScratch(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>默认配置必须真的用上原生通道</b>（四家有原生通道的方言）。
        /// <para>
        /// 这条是本次回归的主守卫：修改前 MySQL 在这里抛
        /// <c>WaahDBLBulkException</c>（「原生通道在事务内会隐式提交」），
        /// 因为入口自开的事务把它挡在握手期。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [InlineData(DbEngine.SqlServer)]
        [InlineData(DbEngine.PostgreSql)]
        [InlineData(DbEngine.MySql)]
        [InlineData(DbEngine.Oracle)]
        public void 默认配置_真的走到原生通道(DbEngine engine)
        {
            WithScratch(engine, db =>
            {
                BulkResult result = db.InsertInto<OrderItem>()
                    .Values(BuildRows(200))
                    .ExecuteBulk(new BulkConfig());

                Assert.Equal(BulkPath.NativeBulk, result.PathUsed);
                Assert.Equal(200, result.AffectedRows);
                Assert.Null(result.FallbackReason);
                Assert.Equal(206L, db.From<OrderItem>().Count());
            });
        }

        /// <summary>
        /// <b>Auto 策略同样走原生通道</b>：Auto 的语义是「能用原生就用」，
        /// 而不是「因为有个自开事务、干脆降级」。
        /// </summary>
        [RealDbTheory]
        [InlineData(DbEngine.MySql)]
        [InlineData(DbEngine.SqlServer)]
        public void Auto策略_也走原生通道(DbEngine engine)
        {
            WithScratch(engine, db =>
            {
                BulkResult result = db.InsertInto<OrderItem>()
                    .Values(BuildRows(100))
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                Assert.Equal(BulkPath.NativeBulk, result.PathUsed);
                Assert.Equal(100, result.AffectedRows);
            });
        }

        /// <summary>
        /// <b>有外层事务时，MySQL 的默认策略仍然抛</b>（不是本回归要改的行为）。
        /// <para>
        /// 因为此时事务确实存在，LOAD DATA 会把它隐式提交 —— 静默跑掉比抛更危险。
        /// 想在有事务时插入，请用 <c>Execute()</c>（多行 VALUES）或把策略设为 <c>Auto</c>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySQL_有外层事务_默认策略抛而不是静默提交()
        {
            WithScratch(DbEngine.MySql, db =>
            {
                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    Assert.Throws<WaahDBLBulkException>(() =>
                        db.InsertInto<OrderItem>().Values(BuildRows(50)).ExecuteBulk(new BulkConfig()));

                    tx.Rollback();
                }

                // 抛在握手期 ⇒ 一行都没写进去。
                Assert.Equal(6L, db.From<OrderItem>().Count());
            });
        }

        /// <summary>
        /// <b>有外层事务 + Auto ⇒ 降级多行 VALUES，且行数正确</b>：这是「要原子」时的正解路径。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySQL_有外层事务_Auto降级多行VALUES()
        {
            WithScratch(DbEngine.MySql, db =>
            {
                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    BulkResult result = db.InsertInto<OrderItem>()
                        .Values(BuildRows(50))
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                    Assert.NotNull(result.FallbackReason);

                    tx.Commit();
                }

                Assert.Equal(56L, db.From<OrderItem>().Count());
            });
        }
    }
}
