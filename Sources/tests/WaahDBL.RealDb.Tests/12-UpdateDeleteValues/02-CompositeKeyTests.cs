using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.UpdateDeleteValues
{
    /// <summary>
    /// <b>复合主键的 Update/Delete 实体直传批量（V74）真库冒烟测试</b>。
    /// <para>
    /// 复合主键下不能走单主键的 <c>pk IN (...)</c>（行值构造器在 SQL Server / Oracle 不支持），
    /// 必须退化为 <c>(a=@a AND b=@b) OR ...</c> 拼接。本类验证这条路径在四库真库上正确。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CompositeKeyTests
    {
        private static List<CompositeScratch> SeedRows(WaahDBLContext db, int count)
        {
            List<CompositeScratch> rows = new List<CompositeScratch>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new CompositeScratch
                {
                    LotNo = "L" + i,
                    Seq = i + 1,
                    Qty = 10m + i
                });
            }

            db.InsertInto<CompositeScratch>()
                .Columns(x => new { x.LotNo, x.Seq, x.Qty })
                .Values(rows)
                .Execute();

            return rows;
        }

        private static CompositeScratch Find(WaahDBLContext db, string lotNo)
        {
            List<CompositeScratch> rows = db.From<CompositeScratch>()
                .Where(x => x.LotNo == lotNo)
                .Select(x => x)
                .ToList();
            return rows.Count == 0 ? null : rows[0];
        }

        /// <summary>复合主键多条更新：OR 拼接定位 + 每行各自值（CASE 搜索式）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 复合主键_多条更新_每行各自值(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbCompositeScratch.EnsureExists(engine, db);
                try
                {
                    RealDbCompositeScratch.Drop(engine, db);
                    RealDbCompositeScratch.EnsureExists(engine, db);

                    List<CompositeScratch> rows = SeedRows(db, 3);
                    rows[0].Qty = 100m;
                    rows[1].Qty = 200m;
                    rows[2].Qty = 300m;

                    int updated = db.Update<CompositeScratch>()
                        .Set(x => x.Qty)
                        .Values(rows)
                        .Execute();

                    Assert.Equal(3, updated);
                    Assert.Equal(100m, Find(db, "L0").Qty);
                    Assert.Equal(200m, Find(db, "L1").Qty);
                    Assert.Equal(300m, Find(db, "L2").Qty);
                }
                finally
                {
                    RealDbCompositeScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>复合主键多条删除：OR 拼接定位，只删传入行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 复合主键_多条删除_只删传入行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbCompositeScratch.EnsureExists(engine, db);
                try
                {
                    RealDbCompositeScratch.Drop(engine, db);
                    RealDbCompositeScratch.EnsureExists(engine, db);

                    List<CompositeScratch> rows = SeedRows(db, 3);

                    int deleted = db.Delete<CompositeScratch>()
                        .Values(rows.Take(2).ToList())
                        .Execute();

                    Assert.Equal(2, deleted);
                    Assert.Null(Find(db, "L0"));
                    Assert.Null(Find(db, "L1"));
                    Assert.NotNull(Find(db, "L2"));
                }
                finally
                {
                    RealDbCompositeScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>复合主键多条更新 + 复用活动事务回滚，全部还原。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 复合主键_多条更新_复用活动事务_回滚还原(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbCompositeScratch.EnsureExists(engine, db);
                try
                {
                    RealDbCompositeScratch.Drop(engine, db);
                    RealDbCompositeScratch.EnsureExists(engine, db);

                    List<CompositeScratch> rows = SeedRows(db, 3);

                    using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        rows[0].Qty = 500m;
                        rows[1].Qty = 600m;

                        int updated = db.Update<CompositeScratch>()
                            .Set(x => x.Qty)
                            .Values(rows)
                            .Execute();

                        Assert.Equal(3, updated);
                        tx.Rollback();
                    }

                    Assert.Equal(10m, Find(db, "L0").Qty);
                    Assert.Equal(11m, Find(db, "L1").Qty);
                    Assert.Equal(12m, Find(db, "L2").Qty);
                }
                finally
                {
                    RealDbCompositeScratch.Drop(engine, db);
                }
            }
        }
    }
}
