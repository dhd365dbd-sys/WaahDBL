using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>§9.2 日期时间函数的提取部分</b> —— <c>EXTRACT</c> / <c>DATEPART</c> / <c>YEAR()</c>。
    /// <para>
    /// 日期函数是跨库差异最大的一族（<b>格式化</b>最大，<b>提取</b>次之）。这里只覆盖
    /// 「按年提取」这一条 —— 它三家都有等价物，语义也一致，适合作为<b>基线</b>：
    /// 若连这条都不一致，说明类型映射（<c>datetime</c> / <c>timestamp</c>）本身就出了问题。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DateTimeTests
    {
        /// <summary>
        /// §9.2 <c>DatePart(Year, orderdate) = 2021</c>：自建表的全部 12 张订单。
        /// <para>
        /// 断言行数与<b>最早的 5 个订单号</b>：行数证明筛选范围对，订单号证明
        /// 「先筛后排序」的顺序对 —— 若 <c>WHERE</c> 与 <c>ORDER BY</c> 的先后被交换，
        /// 行数仍可能对，但取到的会是另一批行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期_按年提取(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var filtered = db.From<SalesOrderHeader>()
                    .Where(h => Sql.Func.DatePart(DateUnit.Year, h.OrderDate) == 2021);
                var sample = db.From<SalesOrderHeader>()
                    .Where(h => Sql.Func.DatePart(DateUnit.Year, h.OrderDate) == 2021)
                    .Select(h => h)
                    .OrderBy<SalesOrderHeader>(h => new object[] { h.SalesOrderId })
                    .Take(5);

                // 自建 12 张订单的 orderdate 全部落在 2021 年。
                Assert.Equal(12L, filtered.Count());
                Assert.Equal(
                    "1,2,3,4,5",
                    ResultWriter.Ids(sample.ToList().Select(x => x.SalesOrderId)));
            }
        }
    }
}
