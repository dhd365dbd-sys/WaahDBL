using System;
using System.Collections.Generic;
using System.Globalization;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.FirstSingle
{
    /// <summary>
    /// <b><c>ToScalar</c> 在真库上的行数语义</b>（V90 / #141）。
    /// <para>
    /// 表里有多行时 <c>ToScalar</c> <b>不抛</b> —— 它的语义是「取一个值」，
    /// 多行是常态（<c>db.From&lt;City&gt;().ToScalar(c =&gt; c.Name)</c> 本来就有多行）。
    /// 本文件要证两件事：
    /// <list type="number">
    /// <item><b>SQL 上真的限了行</b>（<c>TOP (1)</c> / <c>LIMIT 1</c> /
    /// <c>FETCH FIRST 1 ROWS ONLY</c>）—— 用 AOP 抓真实下发的文本，
    /// 不是拿渲染器单独渲染一遍来断言；</item>
    /// <item><b>返回值确实是「某一行」的值</b>，不是被截断/拼接出来的东西。</item>
    /// </list>
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ToScalarTests
    {
        /// <summary>
        /// 两行数据、无 ORDER BY：不限行的话数据库会回 2 行（旧行为是驱动丢弃第 2 行），
        /// 现在 SQL 只取 1 行，值必定是两条业务键之一。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ToScalar_多行表_只取一行且SQL带限行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    List<string> executed = new List<string>();
                    db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executed.Add(e.Sql); };

                    string name = db.From<Scratch>().ToScalar(x => x.Name);

                    // ① 取值正确：不抛，且必然是某一行。
                    Assert.Contains(name, new[] { "row1", "row2" });

                    // ② SQL 真的限行（按方言各自的写法）。
                    Assert.Single(executed);
                    Assert.Contains(LimitMarker(engine), executed[0], StringComparison.OrdinalIgnoreCase);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>对照</b>：<c>Count()</c> 用的是同一套 <c>BuildScalar</c>/行集定义，但<b>不能</b>被限行 ——
        /// 一旦误把 <c>Take = 1</c> 传进去，<c>COUNT(*)</c> 会被算成 1。这条用例盯的就是那种回归。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Count_不受限行影响(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    Assert.Equal(2L, db.From<Scratch>().Count());
                    Assert.Equal(2, db.From<Scratch>().Select(x => x).ToList().Count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>DML 的 OUTPUT 是另一条路</b>：它<b>不能</b>靠限行解决，只能多行即抛 ——
        /// 因为 <c>UPDATE TOP (1)</c> 会把「取一行的值」变成「只改一行」。
        /// <para>
        /// 这条用例同时如实记录代价：<b>抛异常时数据已经被改了</b>（两行 flag 都变了）。
        /// 这不是缺陷，而是 DML 的固有性质 —— 所以报文必须说清，不能让人以为「抛了就当没发生」。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void OUTPUT_多行_ToScalar抛且数据已改()
        {
            DbEngine engine = DbEngine.SqlServer;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                    {
                        db.Update<Scratch>()
                            .Set(x => x.Flag, true)
                            .AllowAllRows()
                            .Output((o, n) => n.Id)
                            .ToScalar();
                    });

                    Assert.Equal("多行 OUTPUT 标量", error.Feature);

                    // 诚实断言：DML 已经发生，两行 flag 都被改成 true（row2 原本是 false）。
                    Assert.Equal("row1/12.5000/True,row2/3.2500/True", DescribeAll(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>单行 OUTPUT 的正常路径（自增回填）：不能因为多行守卫把这一条也拦掉。</summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void OUTPUT_单行_ToScalar正常返回()
        {
            DbEngine engine = DbEngine.SqlServer;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    int id = db.Update<Scratch>()
                        .Set(x => x.Qty, 77m)
                        .Where(x => x.Name == "row1")
                        .Output((o, n) => n.Id)
                        .ToScalar();

                    Assert.True(id > 0);
                    Assert.Equal("row1/77.0000/True,row2/3.2500/False", DescribeAll(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>各方言「只取一行」的语法形态（五家各不相同，硬编在一处便于核对）。</summary>
        private static string LimitMarker(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "TOP (1)";
                case DbEngine.Oracle:
                    return "FETCH FIRST 1 ROWS ONLY";
                default:
                    return "LIMIT 1";
            }
        }

        private static string DescribeAll(WaahDBLContext db)
        {
            return ResultWriter.Cells(
                db.From<Scratch>().Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Id })
                    .ToList(),
                row => row.Name + "/"
                    + row.Qty.ToString("0.0000", CultureInfo.InvariantCulture) + "/"
                    + row.Flag);
        }
    }
}
