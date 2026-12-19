using System;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <c>ValuesRaw</c> 五引擎实跑（D197）：值位是<b>表达式</b>，不是参数。
    /// <para>
    /// 金样只能证明「文本长这样」，这条证明「发下去真能执行、读回值对」——
    /// <c>NOW()</c> 在五家是不同函数（<c>SYSDATETIME</c> / <c>LOCALTIMESTAMP</c> /
    /// <c>NOW(3)</c> / <c>strftime</c>），逐个真跑一遍才算数。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ValuesRawTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表达式值写入_读回正确(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    int affected = db.InsertInto<Scratch>()
                        .ValuesRaw(() => new
                        {
                            Name = "raw-expr",
                            Qty = Sql.Raw<decimal>("1.5"),
                            Flag = true,
                            Created = Sql.Func.Now(),
                        })
                        .Execute();

                    Assert.Equal(1, affected);

                    Scratch row = db.From<Scratch>().Where(x => x.Name == "raw-expr").Single();
                    Assert.Equal("raw-expr", row.Name);
                    Assert.Equal(1.5m, row.Qty);
                    Assert.True(row.Flag);

                    // NOW() 是服务器墙钟，不该是 0001-01-01（那说明值位被当过参数/默认值）。
                    Assert.True(row.Created.Year > 2000, "CreatedAt 未被 NOW() 填充：" + row.Created);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 多行 <c>ValuesRaw</c> + <c>BatchSize(1)</c>：每行单独发一条 INSERT（D201）。
        /// <para>
        /// 这条守的是「分块路径」本身 —— <c>ValuesRaw</c> 的行是<b>节点</b>而不是实体，
        /// 分块渲染走的是 <c>RenderChunk</c>，与单条路径是两段代码。若分块把节点串错
        /// （例如重复渲染第一行），结果会是「报成功、只写进去一行」，而 <c>Execute()</c>
        /// 的返回值又来自驱动累计 —— 不查库就看不出来。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多行_BatchSize为1_逐行写入(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    int affected = db.InsertInto<Scratch>()
                        .ValuesRaw(() => new { Name = "b1", Qty = 1m, Flag = true, Created = Sql.Func.Now() })
                        .ValuesRaw(() => new { Name = "b2", Qty = 2m, Flag = false, Created = Sql.Func.Now() })
                        .ValuesRaw(() => new { Name = "b3", Qty = 3m, Flag = true, Created = Sql.Func.Now() })
                        .BatchSize(1)
                        .Execute();

                    Assert.Equal(3, affected);
                    Assert.Equal(3L, db.From<Scratch>().Count());

                    // 逐行核对：防「三行都写了第一行的值」这种分块串行。
                    Assert.Equal(1m, db.From<Scratch>().Where(x => x.Name == "b1").Single().Qty);
                    Assert.Equal(2m, db.From<Scratch>().Where(x => x.Name == "b2").Single().Qty);
                    Assert.Equal(3m, db.From<Scratch>().Where(x => x.Name == "b3").Single().Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// SQL Server：<c>ValuesRaw</c> 与 <c>OUTPUT</c> 叠加（D201）。
        /// <para>
        /// <c>Output()</c> 会把<b>全部行</b>塞进同一条 INSERT —— 与 <c>ValuesRaw</c> 的行集合
        /// 同源，所以只要不超过单语句容量就该正常返回自增列。这条证明「值位是表达式」
        /// 不影响 OUTPUT 的映射（<c>inserted.id</c> 与值行无关）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void ValuesRaw与OUTPUT_返回标识列()
        {
            DbEngine engine = DbEngine.SqlServer;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    var query = db.InsertInto<Scratch>()
                        .ValuesRaw(() => new
                        {
                            Name = "raw-out",
                            Qty = Sql.Raw<decimal>("2.25"),
                            Flag = true,
                            Created = Sql.Func.Now(),
                        })
                        .Output(x => x.Id);

                    Assert.Contains("OUTPUT", query.ToRendered().Sql);

                    System.Collections.Generic.List<int> ids = query.ToList();

                    Assert.Single(ids);
                    Assert.NotEqual(0, ids[0]);

                    Scratch row = db.From<Scratch>().Where(x => x.Name == "raw-out").Single();
                    Assert.Equal(row.Id, ids[0]);
                    Assert.Equal(2.25m, row.Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// PostgreSQL：<c>ValuesRaw</c> 与 <c>RETURNING</c> 叠加（D201）。
        /// 与 SQL Server 那条同语义，只是 ANSI 形态 —— 分开写是因为它们是两个能力位。
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void ValuesRaw与RETURNING_返回标识列()
        {
            DbEngine engine = DbEngine.PostgreSql;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    var query = db.InsertInto<Scratch>()
                        .ValuesRaw(() => new
                        {
                            Name = "raw-ret",
                            Qty = Sql.Raw<decimal>("3.75"),
                            Flag = false,
                            Created = Sql.Func.Now(),
                        })
                        .Output(x => x.Id);

                    string sql = query.ToRendered().Sql;
                    Assert.Contains("RETURNING", sql);
                    Assert.DoesNotContain("OUTPUT", sql);

                    System.Collections.Generic.List<int> ids = query.ToList();

                    Assert.Single(ids);
                    Assert.NotEqual(0, ids[0]);

                    Scratch row = db.From<Scratch>().Where(x => x.Name == "raw-ret").Single();
                    Assert.Equal(row.Id, ids[0]);
                    Assert.Equal(3.75m, row.Qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
