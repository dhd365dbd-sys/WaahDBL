using System;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <c>sql.Func.Greatest</c> / <c>Least</c>（D214）五引擎实跑。
    /// <para>
    /// 这组用例的<b>唯一目的</b>是钉死 NULL 语义。真库取证（2026-11-10）五家分成两派：
    /// </para>
    /// <list type="bullet">
    /// <item><b>符合 SQL 标准</b>（任一实参 NULL ⇒ NULL）：MySQL、Oracle、SQLite；</item>
    /// <item><b>偏离标准</b>（忽略 NULL，全 NULL 才 NULL）：PostgreSQL、SQL Server 2022+。</item>
    /// </list>
    /// <para>
    /// 本库统一到标准，PG / SQL Server 靠渲染期改写把语义扳回来。
    /// 「改写写没写对」只有真库能证明——金样只能证明<b>文本</b>长什么样。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ExtremumValueTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Greatest_三个非空_取最大(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "g", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    decimal v = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.Greatest(x.Qty, 5m, 7m) })
                        .First().V;

                    Assert.Equal(10m, v);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Greatest_任一实参为NULL_结果为NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "gn", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    // 10 与 5 都比 NULL「大」，但按标准语义结果必须是 NULL ——
                    // 这正是 PG / SQL Server 原生会给出 10 的那个分支。
                    decimal? v = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.Greatest<decimal?>(x.Qty, null, 5m) })
                        .First().V;

                    Assert.Null(v);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Least_任一实参为NULL_结果为NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "ln", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    decimal? v = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.Least<decimal?>(x.Qty, null, 5m) })
                        .First().V;

                    Assert.Null(v);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Least_三个非空_取最小(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "l", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    decimal v = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.Least(x.Qty, 5m, 7m) })
                        .First().V;

                    Assert.Equal(5m, v);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 全NULL_结果为NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "n", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    decimal? v = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.Greatest<decimal?>(null, null) })
                        .First().V;

                    Assert.Null(v);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
