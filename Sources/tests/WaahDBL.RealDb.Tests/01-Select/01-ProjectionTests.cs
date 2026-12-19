using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.2 SELECT 投影</b> —— 行的形状：计算列、条件列、去重。
    /// <para>
    /// 与 WHERE 那一族相反，这里的用例<b>不筛行、只改行的形状</b>，所以断言的是
    /// 「每行算出来的值」，而且往往按主键排序后取前几行 —— 值错了立刻看得出来。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ProjectionTests
    {
        /// <summary>
        /// §1.2 条件列：<c>CASE WHEN … THEN … ELSE … END</c>。
        /// <para>
        /// 断言里额外查了 <c>CASE</c> 字样：值对不代表译对了 —— 本库也可能把
        /// 简单条件列译成一串布尔运算，值碰巧相同。查形态是为了锁住「确实是 CASE」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件列_CASE_WHEN(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var query = db.From<Product>()
                    .Select(p => new
                    {
                        p.ProductId,
                        Tier = Sql.CaseWhen(p.ListPrice >= 1000m, "H").Else("L").End()
                    })
                    .OrderBy(r => new object[] { r.ProductId })
                    .Take(8);

                List<string> cells = new List<string>();
                foreach (var row in query.ToList())
                {
                    cells.Add(row.ProductId.ToString(CultureInfo.InvariantCulture) + row.Tier);
                }

                Assert.Equal("1H,2H,3L,4L,316L,317L,318L,319L", string.Join(",", cells));
                Assert.Contains("CASE", query.ToRendered().Sql);
            }
        }

        /// <summary>
        /// §1.6 但发生在投影层：<c>DISTINCT</c>。
        /// <para>
        /// 这里<b>排序后再比集合</b>，不断言出现顺序 —— 顺序差异另由
        /// <see cref="OrderByPagingTests.排序_默认NULL方向_已知差异"/> 单独记录。
        /// 两件事混在一条用例里，一旦红了就分不清是「去重错了」还是「排序错了」。
        /// </para>
        /// <para>
        /// 注意 NULL 也算一个独立的组：5 个颜色里第一个是 <c>-</c>（NULL）。
        /// <c>DISTINCT</c> 在 SQL 里把多个 NULL 折成一个，与 C# 的 <c>Distinct()</c> 一致。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 去重_DISTINCT(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var query = db.From<Product>()
                    .Select(p => new { p.Color })
                    .Distinct()
                    .OrderBy(r => new object[] { r.Color });

                List<string> colors = query.ToList()
                    .Select(x => x.Color == null ? "-" : x.Color)
                    .ToList();
                colors.Sort(StringComparer.Ordinal);

                Assert.Equal(5, colors.Count);
                Assert.Equal(
                    "-,Black,Blue,Red,Silver",
                    string.Join(",", colors));
            }
        }

        /// <summary>
        /// §1.2 计算列：<c>SubTotal + TaxAmt + Freight</c>。
        /// <para>
        /// 三个 <c>decimal</c> 相加，精度必须全程保住 —— 这条能抓到
        /// 「某一环被隐式转成 float / double」这类问题（一旦转了，第 4 位小数就会漂）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 计算列_算术(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var query = db.From<SalesOrderHeader>()
                    .Select(h => new { h.SalesOrderId, Net = h.SubTotal + h.TaxAmt + h.Freight })
                    .OrderBy(r => new object[] { r.SalesOrderId })
                    .Take(5);

                Assert.Equal(
                    "24836.3227,34765.0357,500.8803,39468.4238,1558.1719",
                    ResultWriter.Cells(query.ToList(), row => ResultWriter.Money(row.Net)));
            }
        }
    }
}
