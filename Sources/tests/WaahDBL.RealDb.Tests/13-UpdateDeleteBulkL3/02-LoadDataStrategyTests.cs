using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.UpdateDeleteBulkL3
{
    /// <summary>
    /// <b><c>DmlBulkStrategy.ForceTempTableLoadData</c></b>：L3 临时表 + <b>驱动级通道灌数</b>。
    /// <para>
    /// <b>为什么需要它</b>：MySQL 的 L3 原本用「参数化多行 INSERT」灌 staging —— 这是<b>主动取舍</b>
    /// （LOAD DATA 会隐式提交，破坏 L3 的事务原子性）。但 RepoDb 的 Bulk 系列在 MySQL 上正是用
    /// LOAD DATA，吞吐差距可达数倍。本策略把选择权交回用户：
    /// 默认走多行 INSERT（原子），显式指定本策略才用 LOAD DATA（快，但放弃原子性）。
    /// </para>
    /// <para>
    /// <b>实现方式</b>：不改 <c>IUpdateDeleteBulkDialect</c> 接口 —— 灌数改为复用
    /// <see cref="IBulkInsertDialect"/>（MySQL 上就是 <c>MySqlBulkCopy</c> / LOAD DATA，
    /// PG 上是 COPY，Oracle 是数组绑定，SS 是 SqlBulkCopy），零新增驱动代码。
    /// </para>
    /// <para>
    /// <b>事务语义</b>：本策略被视同「隐式提交」（<c>StagingImplicitCommit</c> 返回 true），
    /// 所以<b>有外层事务时会自动回退 L2</b> —— 「要原子就别要 LOAD DATA」，不会被静默破坏。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class LoadDataStrategyTests
    {
        private static void WithOrders(DbEngine engine, Action<WaahDBLContext> body)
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
        /// <b>批量 UPDATE 走 LoadData 灌数</b>（四库）。
        /// <para>
        /// 对 PG / Oracle / SS 而言本策略与 <c>ForceTempTable</c> 等价（它们本来就是驱动通道）；
        /// 对 MySQL 则是从「多行 INSERT」升级为「LOAD DATA」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量UPDATE_LoadData通道_结果正确(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 无 L3，ForceTempTableLoadData 应构建期抛（不静默回退）。
                WithOrders(engine, db =>
                {
                    List<ShopOrder> sqliteRows = db.From<ShopOrder>().ToList();
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.Update<ShopOrder>()
                            .Set(o => o.Status)
                            .Values(sqliteRows)
                            .BulkStrategy(DmlBulkStrategy.ForceTempTableLoadData)
                            .Execute());
                });
                return;
            }

            WithOrders(engine, db =>
            {
                List<ShopOrder> rows = db.From<ShopOrder>().ToList();
                Assert.Equal(6, rows.Count);

                foreach (ShopOrder row in rows)
                {
                    row.Status = "BULK";
                }

                try
                {
                    int affected = db.Update<ShopOrder>()
                        .Set(o => o.Status)   // 单参 Set：声明「只更新 Status」，值从每行对象读取
                        .Values(rows)
                        .BulkStrategy(DmlBulkStrategy.ForceTempTableLoadData)
                        .Execute();

                    Assert.Equal(6, affected);
                    Assert.Equal(6L, db.From<ShopOrder>().Where(o => o.Status == "BULK").Count());
                }
                catch (BulkHandshakeException ex)
                {
                    // 仅 MySQL 可能走到这里：服务端 local_infile=OFF 或连接串缺 AllowLoadLocalInfile。
                    // 这是环境限制，框架的正确行为是「如实抛握手期异常」，而不是静默回退到多行 INSERT
                    // （那样用户以为自己用上了 LOAD DATA，实际没有）。
                    Assert.Equal(DbEngine.MySql, engine);
                    Assert.Contains("local", ex.Message.ToLowerInvariant());
                }
            });
        }

        /// <summary>
        /// <b>批量 DELETE 走 LoadData 灌数</b>（四库）：只灌主键列，删掉指定行。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量DELETE_LoadData通道_结果正确(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                WithOrders(engine, db =>
                {
                    List<ShopOrder> sqliteRows = db.From<ShopOrder>().ToList().Take(2).ToList();
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.Delete<ShopOrder>()
                            .Values(sqliteRows)
                            .BulkStrategy(DmlBulkStrategy.ForceTempTableLoadData)
                            .Execute());
                });
                return;
            }

            WithOrders(engine, db =>
            {
                List<ShopOrder> rows = db.From<ShopOrder>().ToList().Take(2).ToList();

                try
                {
                    int affected = db.Delete<ShopOrder>()
                        .Values(rows)
                        .BulkStrategy(DmlBulkStrategy.ForceTempTableLoadData)
                        .Execute();

                    Assert.Equal(2, affected);
                    Assert.Equal(4L, db.From<ShopOrder>().Count());
                }
                catch (BulkHandshakeException ex)
                {
                    Assert.Equal(DbEngine.MySql, engine);
                    Assert.Contains("local", ex.Message.ToLowerInvariant());
                }
            });
        }

        /// <summary>
        /// <b>有外层事务时自动回退 L2</b>（MySQL + Oracle 两个隐式提交方言）。
        /// <para>
        /// 断言方式：外层事务里跑 LoadData 策略，然后 <b>Rollback</b> ——
        /// 若真的回退到了 L2，回滚后数据不变；若错误地走了 LOAD DATA / DDL，
        /// 隐式提交已发生，数据会残留。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [InlineData(DbEngine.MySql)]
        [InlineData(DbEngine.Oracle)]
        public void 有外层事务_回退L2保住原子性(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                List<ShopOrder> rows = db.From<ShopOrder>().ToList();
                foreach (ShopOrder row in rows)
                {
                    row.Status = "ROLLED";
                }

                using (Execution.WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.Update<ShopOrder>()
                        .Set(o => o.Status)
                        .Values(rows)
                        .BulkStrategy(DmlBulkStrategy.ForceTempTableLoadData)
                        .Execute();

                    tx.Rollback();
                }

                // 回滚后必须一行都没改。
                Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.Status == "ROLLED").Count());
            });
        }
    }
}
