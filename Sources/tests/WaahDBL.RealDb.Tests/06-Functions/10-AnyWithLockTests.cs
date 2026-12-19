using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b><c>Any()</c> 带行锁必须构建期拒绝，不能静默丢掉锁</b>（P37）。
    /// <para>
    /// <b>缺陷形态</b>：<c>ExistsProbe.BuildProbe</c> 只搬 From/Where/Having/Skip/Take/OrderBy/GroupBy，
    /// 没搬 <c>ForUpdateTargets</c> —— 于是 <c>Lock("o", LockType.ForUpdate).Any()</c> 渲染出的
    /// 探测语句<b>没有行锁</b>：并发防护形同虚设，且毫无提示。
    /// </para>
    /// <para>
    /// <b>为什么不是"把锁搬过去"</b>：探测渲染成 <c>SELECT CASE WHEN EXISTS (…)</c>，
    /// 行锁放进 EXISTS 子查询不可移植 —— 真库实测 <b>PG 接受、Oracle 直接 ORA-00907</b>；
    /// 而各家行锁还要与分页子句搭配（Oracle 的 <c>FETCH FIRST</c> 与 <c>FOR UPDATE</c> 互斥），
    /// <c>Any()</c> 恰恰靠分页截断到 1 行。所以只能"拒绝"，并给出两条出路。
    /// </para>
    /// </summary>
    public class AnyWithLockTests
    {
        private const string TableName = "smoke_any_lock";

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class LockProbeRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        private static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + Rel(engine));
            }
            catch
            {
                // 清理失败不顶原始异常。
            }
        }

        /// <summary>
        /// <b>PG：带行锁的 <c>Any()</c> 必须在构建期抛</b>，且消息点明两条出路。
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void Any_带行锁_构建期拒绝()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                DropQuietly(DbEngine.PostgreSql, db);
                db.Ado.ExecuteSql("CREATE TABLE " + Rel(DbEngine.PostgreSql)
                    + " (\"id\" int NOT NULL PRIMARY KEY, \"name\" varchar(50) NOT NULL)");

                try
                {
                    db.InsertInto<LockProbeRow>()
                        .Values(new List<LockProbeRow> { new LockProbeRow { Id = 1, Name = "a" } })
                        .Execute();

                    NotSupportedException ex = Assert.Throws<NotSupportedException>(
                        delegate
                        {
                            db.From<LockProbeRow>("p")
                                .Where(p => p.Id == 1)
                                .Lock("p", LockType.ForUpdate)
                                .Any();
                        });

                    Assert.Equal("Any 与行锁", ex.Feature);
                    Assert.Contains("EXISTS", ex.Message);
                    Assert.Contains("Take(1)", ex.Message);

                    // 未开事务时 PG 的 FOR UPDATE 也能跑（自动提交），故下面这条是"出路①真的可用"。
                    // V46：Take 在 IProjection 上（先 Select 再截断）
                    List<LockProbeRow> locked = db.From<LockProbeRow>("p")
                        .Where(p => p.Id == 1)
                        .Lock("p", LockType.ForUpdate)
                        .Select(p => p)
                        .Take(1)
                        .ToList();

                    Assert.Single(locked);
                }
                finally
                {
                    DropQuietly(DbEngine.PostgreSql, db);
                }
            }
        }

        /// <summary>
        /// <b>不带锁的 <c>Any()</c> 不受影响</b>（防过度否决）：仍然走 EXISTS 探测、结果正确。
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void Any_不带锁_照常工作()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                DropQuietly(DbEngine.PostgreSql, db);
                db.Ado.ExecuteSql("CREATE TABLE " + Rel(DbEngine.PostgreSql)
                    + " (\"id\" int NOT NULL PRIMARY KEY, \"name\" varchar(50) NOT NULL)");

                try
                {
                    db.InsertInto<LockProbeRow>()
                        .Values(new List<LockProbeRow> { new LockProbeRow { Id = 1, Name = "a" } })
                        .Execute();

                    Assert.True(db.From<LockProbeRow>("p").Where(p => p.Id == 1).Any());
                    Assert.False(db.From<LockProbeRow>("p").Where(p => p.Id == 99).Any());
                }
                finally
                {
                    DropQuietly(DbEngine.PostgreSql, db);
                }
            }
        }
    }
}
