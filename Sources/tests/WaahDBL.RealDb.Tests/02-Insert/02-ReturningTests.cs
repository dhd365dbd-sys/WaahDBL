using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <b>§2.5 / §6 INSERT 的返回行集子句</b> —— <c>OUTPUT</c> 与 <c>RETURNING</c>。
    /// <para>
    /// 这是本工程里<b>唯一按引擎分裂</b>的一族，因为三家确实互斥：
    /// SQL Server 只有 <c>OUTPUT</c>、PostgreSQL 只有 <c>RETURNING</c>、
    /// MySQL 两者皆无且在<b>构建期</b>就被否决。
    /// </para>
    /// <para>
    /// 用 <c>[RealDbFact(引擎)]</c> 而不是 <c>[RealDbTheory]</c>：这不是「同一能力的不同写法」，
    /// 而是<b>三种不同的能力位</b>。硬塞进一条 Theory 只会写成一堆 <c>if (engine == …)</c>。
    /// </para>
    /// <para>
    /// 三者共同的语义要求：返回的必须是<b>同一条语句</b>产生的行集，不是「插完再查一次」——
    /// 所以每条用例都额外断言库里确实有这行、且只有这一行。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ReturningTests
    {
        /// <summary>
        /// SQL Server：<c>OUTPUT INSERTED.[id]</c>（<c>SupportsOutput = true</c>、
        /// <c>SupportsReturning = false</c>，ANSI 的 <c>RETURNING</c> 它不认）。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void INSERT_OUTPUT_返回标识列()
        {
            DbEngine engine = DbEngine.SqlServer;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    var query = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "out1", Qty = 7.50m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                        .Output(x => x.Id);

                    string sql = query.ToRendered().Sql;

                    Assert.Contains("OUTPUT", sql);
                    Assert.DoesNotContain("RETURNING", sql);

                    List<int> ids = query.ToList();

                    Assert.Single(ids);
                    // 返回值必须是「本语句生成的自增列」，不断言具体值（表复用导致 id 漂移），
                    // 只断言非 0 且与库里那行的 id 一致 —— 这才是 OUTPUT 真正的语义。
                    Assert.NotEqual(0, ids[0]);
                    Scratch row = db.From<Scratch>().Where(x => x.Name == "out1").Select(x => x).ToList()[0];
                    Assert.Equal(row.Id, ids[0]);
                    Assert.Equal(1L, db.From<Scratch>().Count());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>PostgreSQL：<c>RETURNING "id"</c>（ANSI 形态，<c>SupportsReturning = true</c>）。</summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void INSERT_RETURNING_返回标识列()
        {
            DbEngine engine = DbEngine.PostgreSql;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    var query = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "out1", Qty = 7.50m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                        .Output(x => x.Id);

                    string sql = query.ToRendered().Sql;

                    Assert.Contains("RETURNING", sql);
                    Assert.DoesNotContain("OUTPUT", sql);

                    List<int> ids = query.ToList();

                    Assert.Single(ids);
                    Assert.NotEqual(0, ids[0]);
                    Scratch row = db.From<Scratch>().Where(x => x.Name == "out1").Select(x => x).ToList()[0];
                    Assert.Equal(row.Id, ids[0]);
                    Assert.Equal(1L, db.From<Scratch>().Count());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// MySQL：<b>构建期</b>抛 <see cref="WaahDBL.NotSupportedException"/>。
        /// <para>
        /// 注意这里<b>连表都没建</b>：异常发生在「拿到 lambda 的那一刻」
        /// （<c>OutputCapabilityGuard.EnsureOutputSupported</c>），与数据库状态无关 ——
        /// 这本身就是「构建期否决」最直接的证据。铁律是不静默降级，所以否决必须早于渲染。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void INSERT_返回子句_构建期被否决()
        {
            DbEngine engine = DbEngine.MySql;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "out1", Qty = 7.50m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Output(x => x.Id);
                    });

                Assert.False(string.IsNullOrEmpty(error.Feature));
            }
        }

        /// <summary>
        /// SQLite：<c>RETURNING "id"</c>（SQLite 3.35+，ANSI 形态，<c>SupportsReturning = true</c>）。
        /// <para>
        /// 与 PostgreSQL 同款断言：返回的必须是同一条语句产生的行集。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void INSERT_RETURNING_返回标识列_SQLite()
        {
            DbEngine engine = DbEngine.Sqlite;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    var query = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "out1", Qty = 7.50m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                        .Output(x => x.Id);

                    string sql = query.ToRendered().Sql;

                    Assert.Contains("RETURNING", sql);
                    Assert.DoesNotContain("OUTPUT", sql);

                    List<int> ids = query.ToList();

                    Assert.Single(ids);
                    Assert.NotEqual(0, ids[0]);
                    Scratch row = db.From<Scratch>().Where(x => x.Name == "out1").Select(x => x).ToList()[0];
                    Assert.Equal(row.Id, ids[0]);
                    Assert.Equal(1L, db.From<Scratch>().Count());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
