using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.7 流式读取</b>（D236）—— <c>Stream()</c> 在五个真驱动上的行为。
    /// <para>
    /// 为什么这些必须上真库：Core 用的是 <c>DataTableReader</c>，它对
    /// 「提前 <c>break</c> 之后读器是否真的释放」毫无意见 —— 而真实驱动会因此拒绝下一条命令。
    /// 本文件里最值钱的一条就是<b>提前跳出后同 Context 还能继续查</b>：
    /// 它同时验了「迭代器的 finally 跑到了」和「守卫计数归零了」，两者缺一即红。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class StreamReadTests
    {
        /// <summary>
        /// 流式与缓冲<b>逐行一致</b>：同一查询，<c>ToList()</c> 与 <c>Stream()</c> 的行数、
        /// 顺序、值必须完全相同。
        /// <para>
        /// 按 <c>ProductId</c> 排序后比较，所以「顺序错」也会红 —— 而顺序恰恰是流式最容易出错的地方
        /// （读器一旦被提前收尾，后面的行会静默消失）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 流式读取_与ToList逐行一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var query = db.From<Product>()
                    .Select(p => new { p.ProductId, p.Name })
                    .OrderBy(r => new object[] { r.ProductId });

                List<string> buffered = new List<string>();
                foreach (var row in query.ToList())
                {
                    buffered.Add(row.ProductId.ToString() + "|" + row.Name);
                }

                List<string> streamed = new List<string>();
                foreach (var row in query.Stream())
                {
                    streamed.Add(row.ProductId.ToString() + "|" + row.Name);
                }

                // 少于 2 行的话「顺序一致」这条就没意义了，先确认样本够。
                Assert.True(buffered.Count > 1, "样本行数不足，无法验证流式顺序");

                Assert.Equal(buffered.Count, streamed.Count);
                for (int i = 0; i < buffered.Count; i++)
                {
                    Assert.Equal(buffered[i], streamed[i]);
                }
            }
        }

        /// <summary>
        /// <b>★ 提前 break 后，同一个 Context 必须还能继续查询。</b>
        /// <para>
        /// 真驱动不允许同一连接上有两个活动读器。若 <c>Stream()</c> 的迭代器没把读器释放干净，
        /// 下面那条 <c>Count()</c> 会立刻失败（守卫先拦，或驱动报「已有打开的读器」）。
        /// 这条把「释放」这件事钉在<b>真实驱动</b>上，而不是靠假读器的宽容行为。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 流式读取_提前break_同Context可继续查询(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                int seen = 0;
                foreach (var row in db.From<Product>()
                    .Select(p => new { p.ProductId })
                    .OrderBy(r => new object[] { r.ProductId })
                    .Stream())
                {
                    Assert.True(row.ProductId > 0);
                    seen++;
                    break;   // ← 只读一行就走
                }

                Assert.Equal(1, seen);

                // 关键断言：读器已释放，所以这里能正常执行（而不是撞 D236 守卫）。
                long total = db.From<Product>().Count();
                Assert.True(total > 0);
            }
        }

        /// <summary>
        /// 循环体里再发查询 ⇒ 本库的<b>明确报错</b>先于驱动报错。
        /// <para>
        /// 五家的驱动文案各不相同（SS「already an open DataReader」、PG「A command is already
        /// in progress」…），本库统一换成一条<b>带改法</b>的报文 —— 这条用例锁的就是这个优先级：
        /// 必须是我们的 <c>InvalidOperationException</c>，不能是驱动异常漏上来。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 流式读取_循环内再查_抛本库的明确错误(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    foreach (var row in db.From<Product>().Select(p => new { p.ProductId }).Stream())
                    {
                        // 典型误用：一边流，一边顺手再查一条。
                        db.From<Product>().Count();
                    }
                });

                Assert.Contains("流式读器", ex.Message);

                // 报错之后读器仍要被释放 —— 同 Context 可以继续用。
                Assert.True(db.From<Product>().Count() > 0);
            }
        }
    }
}
