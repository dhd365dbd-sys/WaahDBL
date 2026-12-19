using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>行锁变体的真库并发行为</b>（D332）—— 补「渲染齐全、真库零跑」的缺口。
    /// <para>
    /// <b>为什么渲染测试不够</b>：<c>SKIP LOCKED</c> / <c>NOWAIT</c> 的语义是
    /// 「遇到被锁行时<b>怎么做</b>」，SQL 文本完全看不出来 —— 必须两条连接真并发。
    /// 此前真库只有一处事务内 <c>FOR UPDATE</c>（不阻塞本身就不需要验证）。
    /// </para>
    /// <para>
    /// <b>只做 PostgreSQL</b>：它是唯一同时支持 <c>SKIP LOCKED</c> 与 <c>NOWAIT</c>
    /// 且行为写进文档的方言。SQL Server 的 <c>READPAST</c> 在 <c>LockType</c> 里
    /// <b>没有对应枚举值</b>（只有 NoLock / ForUpdate / ForUpdateNoWait / ForUpdateSkipLocked），
    /// 所以那条不是「没测」而是「没有这个能力」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class LockVariantTests
    {
        private const string TableName = "smoke_lock_variant";

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class LockRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        private static string Rel()
        {
            return RealDbTargets.Rel(DbEngine.PostgreSql, RealDbTargets.TestSchema, TableName);
        }

        private static void Reset(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + Rel());
            }
            catch
            {
                // 清理失败不掩盖真实异常。
            }

            db.Ado.ExecuteSql("CREATE TABLE " + Rel()
                + " (\"id\" int NOT NULL PRIMARY KEY, \"name\" varchar(50) NOT NULL)");
            db.Ado.ExecuteSql("INSERT INTO " + Rel() + " (\"id\", \"name\") VALUES (1, 'a'), (2, 'b')");
        }

        private static void DropQuietly(WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + Rel());
            }
            catch
            {
            }
        }

        /// <summary>
        /// <b><c>SKIP LOCKED</c> 必须真的跳过被锁行</b>（不是「等」也不是「全返回」）。
        /// <para>
        /// 持有者事务锁住 <c>id = 1</c>，第二个连接用 <c>FOR UPDATE SKIP LOCKED</c> 查全表 ——
        /// 期望<b>只拿到 id = 2</b>，且<b>不阻塞</b>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void PG_SkipLocked_跳过被锁行()
        {
            using (WaahDBLContext setup = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                Reset(DbEngine.PostgreSql, setup);

                try
                {
                    using (WaahDBLContext holder = RealDbTargets.CreateContext(DbEngine.PostgreSql))
                    using (WaahDBLTransaction tx = holder.BeginTransaction())
                    {
                        // 锁住 id = 1 并**不提交** —— 后面的读取要撞上这把锁。
                        List<LockRow> locked = holder.From<LockRow>("p")
                            .Where(p => p.Id == 1)
                            .Lock("p", LockType.ForUpdate)
                            .Select(p => p)
                            .ToList();

                        Assert.Single(locked);

                        using (WaahDBLContext reader = RealDbTargets.CreateContext(DbEngine.PostgreSql))
                        {
                            // ★ 兜底：万一 SKIP LOCKED 没生效，别让测试挂满 30 秒。
                            reader.Ado.ExecuteSql("SET lock_timeout = '3s'");

                            List<LockRow> visible = reader.From<LockRow>("p")
                                .Lock("p", LockType.ForUpdateSkipLocked)
                                .Select(p => p)
                                .ToList();

                            // 被锁的那行必须被跳过。
                            Assert.DoesNotContain(visible, x => x.Id == 1);
                            Assert.Single(visible);
                            Assert.Equal(2, visible[0].Id);
                        }

                        tx.Rollback();
                    }
                }
                finally
                {
                    DropQuietly(setup);
                }
            }
        }

        /// <summary>
        /// <b><c>NOWAIT</c> 必须立刻报错，而不是等</b>。
        /// <para>
        /// 断言的是「抛了异常」而不是具体报文（各版本措辞不同）；
        /// 同时设 <c>lock_timeout = 3s</c> 兜底 —— 若 <c>NOWAIT</c> 没渲染出去，
        /// 这条在 3 秒后由 <c>lock_timeout</c> 抛，<b>测试会红</b>（因为那种情况下
        /// 报文是 "canceling statement due to lock timeout"，与 "could not obtain lock" 不同）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void PG_NoWait_被锁时立刻报错()
        {
            using (WaahDBLContext setup = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                Reset(DbEngine.PostgreSql, setup);

                try
                {
                    using (WaahDBLContext holder = RealDbTargets.CreateContext(DbEngine.PostgreSql))
                    using (WaahDBLTransaction tx = holder.BeginTransaction())
                    {
                        holder.From<LockRow>("p")
                            .Where(p => p.Id == 1)
                            .Lock("p", LockType.ForUpdate)
                            .Select(p => p)
                            .ToList();

                        using (WaahDBLContext reader = RealDbTargets.CreateContext(DbEngine.PostgreSql))
                        {
                            reader.Ado.ExecuteSql("SET lock_timeout = '3s'");

                            DbException ex = Assert.ThrowsAny<DbException>(delegate
                            {
                                reader.From<LockRow>("p")
                                    .Where(p => p.Id == 1)
                                    .Lock("p", LockType.ForUpdateNoWait)
                                    .Select(p => p)
                                    .ToList();
                            });

                            // ★ 必须是 NOWAIT 的错，不是 lock_timeout 的错 ——
                            //   后者说明 NOWAIT 没渲染出去（那是真缺陷）。
                            Assert.DoesNotContain("lock timeout", ex.Message);
                        }

                        tx.Rollback();
                    }
                }
                finally
                {
                    DropQuietly(setup);
                }
            }
        }
    }
}
