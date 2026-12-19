using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// 条件聚合五引擎实跑（D204）：<c>Sql.SumIf / CountIf / AvgIf / MinIf / MaxIf</c>。
    /// <para>
    /// 金样只能证明「文本长这样」。这里要证明的是<b>值对</b>，而且重点验证两条
    /// 只能靠真库才能确认的语义：
    /// ① 不满足条件的行<b>真的不参与</b>（而不是当 0 参与）；
    /// ② 一行都不满足时 <c>COUNT=0</c> 而 <c>SUM/AVG/MIN/MAX=NULL</c>。
    /// </para>
    /// <para>
    /// 与 PostgreSQL / SQLite 上原生 <c>FILTER</c> 的等价性另有一轮独立取证
    /// （2026-11-09：SUM / COUNT(*) / AVG / COUNT(DISTINCT) / 字符串聚合逐项一致）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ConditionalAggregateTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件聚合_只算满足条件的行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    // g1: 10, 30   g2: 20, 40；条件统一用 qty >= 20
                    Insert(db, "g1", 10m);
                    Insert(db, "g1", 30m);
                    Insert(db, "g2", 20m);
                    Insert(db, "g2", 40m);

                    var rows = System.Linq.Enumerable.ToList(
                        System.Linq.Enumerable.OrderBy(
                            db.From<Scratch>()
                                .GroupBy(x => new object[] { x.Name })
                                .Select(x => new
                                {
                                    x.Name,
                                    S = Sql.SumIf(x.Qty, x.Qty >= 20m),
                                    C = Sql.CountIf(x.Qty >= 20m),
                                    A = Sql.AvgIf(x.Qty, x.Qty >= 20m),
                                    Mn = Sql.MinIf(x.Qty, x.Qty >= 20m),
                                    Mx = Sql.MaxIf(x.Qty, x.Qty >= 20m),
                                })
                                .ToList(),
                            delegate(dynamic r) { return (string)r.Name; }));

                    Assert.Equal(2, rows.Count);

                    // g1：只有 30 满足
                    Assert.Equal("g1", rows[0].Name);
                    Assert.Equal(30m, rows[0].S);
                    Assert.Equal(1L, rows[0].C);
                    Assert.Equal(30m, rows[0].A);
                    Assert.Equal(30m, rows[0].Mn);
                    Assert.Equal(30m, rows[0].Mx);

                    // g2：20 和 40 都满足
                    Assert.Equal("g2", rows[1].Name);
                    Assert.Equal(60m, rows[1].S);
                    Assert.Equal(2L, rows[1].C);
                    Assert.Equal(30m, rows[1].A);   // 不是 (20+40)/4 = 15 —— 分母只算满足条件的行
                    Assert.Equal(20m, rows[1].Mn);
                    Assert.Equal(40m, rows[1].Mx);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件聚合_一行都不满足_Count为0其余为NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    Insert(db, "g1", 10m);
                    Insert(db, "g1", 30m);

                    var row = db.From<Scratch>()
                        .GroupBy(x => new object[] { x.Name })
                        .Select(x => new
                        {
                            x.Name,
                            C = Sql.CountIf(x.Qty > 999m),
                            S = (decimal?)Sql.SumIf(x.Qty, x.Qty > 999m),
                            A = (decimal?)Sql.AvgIf(x.Qty, x.Qty > 999m),
                            Mn = (decimal?)Sql.MinIf(x.Qty, x.Qty > 999m),
                            Mx = (decimal?)Sql.MaxIf(x.Qty, x.Qty > 999m),
                        })
                        .First();

                    // 计数类对空集返回 0；其余返回 NULL —— 这是 SQL 聚合的通用语义，
                    // CASE 改写不能把它改坏（写成 ELSE 0 就会破坏后四项）。
                    Assert.Equal(0L, row.C);
                    Assert.Null(row.S);
                    Assert.Null(row.A);
                    Assert.Null(row.Mn);
                    Assert.Null(row.Mx);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件聚合与无条件聚合并存_互不干扰(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    Insert(db, "g1", 10m);
                    Insert(db, "g1", 30m);

                    var row = db.From<Scratch>()
                        .GroupBy(x => new object[] { x.Name })
                        .Select(x => new
                        {
                            x.Name,
                            All = Sql.Sum(x.Qty),
                            OkOnly = Sql.SumIf(x.Qty, x.Qty >= 20m),
                            AllCount = Sql.Count(),
                            OkCount = Sql.CountIf(x.Qty >= 20m),
                        })
                        .First();

                    Assert.Equal(40m, row.All);
                    Assert.Equal(30m, row.OkOnly);
                    Assert.Equal(2L, row.AllCount);
                    Assert.Equal(1L, row.OkCount);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        private static void Insert(WaahDBLContext db, string name, decimal qty)
        {
            db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(new Scratch { Name = name, Qty = qty, Flag = true, Created = new DateTime(2026, 1, 1) })
                .Execute();
        }

    }
}
