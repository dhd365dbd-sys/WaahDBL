using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>查询终止方法的「同步 / 异步」对称性</b>（D270）。
    /// <para>
    /// <b>为什么要专门建这个文件</b>：异步是<b>独立代码路径</b>（<c>ToListAsync</c> /
    /// <c>AsyncQueryStream</c> / <c>ExecuteChunksAsyncCore</c>…），而历史上
    /// <b>三次真 bug 都是「同步修了、异步没修」</b>（D249 的 Rollback、D251③ 的 AOP、
    /// D257② 的 ExecuteAsync）。
    /// </para>
    /// <para>
    /// 全库 677 个真库用例里异步只有 20 个（<b>3%</b>）—— 所以这些 bug 从来没被测试抓到。
    /// 本文件的策略是<b>「同一件事，同步跑一遍、异步跑一遍，比结果」</b>：
    /// 只要两条路径有任何偏差，断言就会红。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class AsyncSymmetryTests
    {
        private static List<Scratch> Rows()
        {
            return new List<Scratch>
            {
                new Scratch { Name = "async-1", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 1) },
                new Scratch { Name = "async-2", Qty = 20m, Flag = false, Created = new DateTime(2026, 1, 2) },
                new Scratch { Name = "async-3", Qty = 30m, Flag = true, Created = new DateTime(2026, 1, 3) },
            };
        }

        /// <summary>
        /// <b>查询终止七件套：同步与异步必须逐项一致。</b>
        /// <para>
        /// 覆盖 <c>ToList</c> / <c>Count</c> / <c>Any</c> / <c>First</c> / <c>FirstOrDefault</c> /
        /// <c>SingleOrDefault</c> / <c>ToScalar</c> 七对方法。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 查询终止_同步与异步逐项一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    db.InsertInto<Scratch>().Values(Rows()).Execute();

                    var query = db.From<Scratch>().Where(x => x.Qty > 0m);

                    // ① ToList：比 Id 序列（实体未重写 Equals，比引用无意义）。
                    List<int> syncIds = query.Select(x => x.Id).ToList().OrderBy(x => x).ToList();
                    List<int> asyncIds = (await query.ToListAsync()).Select(x => x.Id).OrderBy(x => x).ToList();
                    Assert.Equal(syncIds, asyncIds);

                    // ② Count。
                    Assert.Equal(query.Count(), await query.CountAsync());

                    // ③ Any。
                    Assert.Equal(query.Any(), await query.AnyAsync());

                    // ④ First。
                    Assert.Equal(query.First().Id, (await query.FirstAsync()).Id);

                    // ⑤ FirstOrDefault。
                    Assert.Equal(query.FirstOrDefault()?.Id, (await query.FirstOrDefaultAsync())?.Id);

                    // ⑥ SingleOrDefault（用主键条件保证唯一）。
                    int firstId = syncIds[0];
                    Assert.Equal(
                        query.Where(x => x.Id == firstId).SingleOrDefault()?.Id,
                        (await query.Where(x => x.Id == firstId).SingleOrDefaultAsync())?.Id);

                    // ⑦ Stream / StreamAsync：流式枚举出的行必须一致。
                    List<int> syncStreamIds = new List<int>();
                    foreach (Scratch row in query.Stream())
                    {
                        syncStreamIds.Add(row.Id);
                    }

                    // C# 6 写不了 await foreach，用 GetAsyncEnumerator 手动消费
                    //（与 13-StreamAsyncReadTests 同一套写法）。
                    List<int> asyncStreamIds = new List<int>();
                    IAsyncEnumerator<Scratch> enumerator =
                        query.StreamAsync().GetAsyncEnumerator(System.Threading.CancellationToken.None);
                    try
                    {
                        while (await enumerator.MoveNextAsync())
                        {
                            asyncStreamIds.Add(enumerator.Current.Id);
                        }
                    }
                    finally
                    {
                        await enumerator.DisposeAsync();
                    }

                    syncStreamIds.Sort();
                    asyncStreamIds.Sort();
                    Assert.Equal(syncStreamIds, asyncStreamIds);

                    // ⑧ ToScalar（同一选择器，同步/异步必须给出同一个值）。
                    Assert.Equal(
                        query.ToScalar(x => x.Qty),
                        await query.ToScalarAsync(x => x.Qty));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
