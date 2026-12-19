using System;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Aggregate
{
    /// <summary>
    /// <b>空集上的标量聚合</b>（V89）：<c>Min</c>/<c>Max</c>/<c>Average</c> 抛，<c>Sum</c> 返回 0。
    /// <para>
    /// 这条必须真跑：修前的行为是「驱动读到 NULL 就转成 0m」，SQL 层本来就是返回 NULL ——
    /// 也就是说 bug 出在<b>核心层的转换</b>，渲染金样看到的 SQL 完全正常（<c>SELECT MIN(qty) …</c>），
    /// 只有真库返回 NULL 时错误才显形。
    /// </para>
    /// <para>
    /// 空集用 <c>Where(x =&gt; x.Id &lt; 0)</c> 造（Id 从 1 起），不依赖表里现有数据，
    /// 也不清表 —— 共享的 <c>smoke_scratch</c> 不能被单条用例改写。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class EmptySetAggregateTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 空集上的Min_Max_Average_抛异常_Sum返回0(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                InvalidOperationException min = Assert.Throws<InvalidOperationException>(
                    delegate { db.From<Scratch>().Where(x => x.Id < 0).Min(x => x.Qty); });
                Assert.Contains("Min", min.Message);

                InvalidOperationException max = Assert.Throws<InvalidOperationException>(
                    delegate { db.From<Scratch>().Where(x => x.Id < 0).Max(x => x.Qty); });
                Assert.Contains("Max", max.Message);

                InvalidOperationException avg = Assert.Throws<InvalidOperationException>(
                    delegate { db.From<Scratch>().Where(x => x.Id < 0).Average(x => x.Qty); });
                Assert.Contains("Average", avg.Message);

                // Sum 与 LINQ 一致：空集返回 0，不抛。
                Assert.Equal(0m, db.From<Scratch>().Where(x => x.Id < 0).Sum(x => x.Qty));
            }
        }
    }
}
