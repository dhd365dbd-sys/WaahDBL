using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.8 异步流式读取</b>（D237）—— <c>StreamAsync()</c> 在五个真驱动上的行为。
    /// <para>
    /// 为什么必须上真库：异步路径的失败方式（取消没打断、读器没释放导致下一条命令失败）
    /// 在假读器上要么不发生、要么被 <c>DataTableReader</c> 的宽容行为盖住。
    /// 尤其「提前 <c>DisposeAsync</c> 后同 Context 还能查」这条，只有真驱动会翻脸。
    /// </para>
    /// <para>
    /// ★ 本文件同时是「C# 6 怎么消费 <c>IAsyncEnumerable</c>」的示范（写不了 <c>await foreach</c>）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class StreamAsyncReadTests
    {
        private static async Task<List<string>> DrainAsync(IAsyncEnumerable<string> stream)
        {
            List<string> rows = new List<string>();
            IAsyncEnumerator<string> enumerator = stream.GetAsyncEnumerator(CancellationToken.None);

            try
            {
                while (await enumerator.MoveNextAsync())
                {
                    rows.Add(enumerator.Current);
                }
            }
            finally
            {
                await enumerator.DisposeAsync();
            }

            return rows;
        }

        /// <summary>异步流式与 <c>ToList()</c> 逐行一致（行数 / 顺序 / 值）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步流式读取_与ToList逐行一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                // 投影到具名 DTO（匿名类型作不了泛型实参；ToString() 又不在可翻译白名单里，
                // 所以拼字符串这一步放在客户端做）。
                List<StreamProductRow> buffered = db.From<Product>()
                    .Select(p => new StreamProductRow { Id = p.ProductId, Name = p.Name })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList();

                IAsyncEnumerable<StreamProductRow> stream = db.From<Product>()
                    .Select(p => new StreamProductRow { Id = p.ProductId, Name = p.Name })
                    .OrderBy(r => new object[] { r.Id })
                    .StreamAsync();

                List<StreamProductRow> streamed = new List<StreamProductRow>();
                IAsyncEnumerator<StreamProductRow> enumerator =
                    stream.GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    while (await enumerator.MoveNextAsync())
                    {
                        streamed.Add(enumerator.Current);
                    }
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }

                Assert.True(buffered.Count > 1, "样本行数不足");

                // 顺序由 ORDER BY 保证，直接逐位比较。
                Assert.Equal(buffered.Count, streamed.Count);
                for (int i = 0; i < buffered.Count; i++)
                {
                    Assert.Equal(buffered[i].Id, streamed[i].Id);
                    Assert.Equal(buffered[i].Name, streamed[i].Name);
                }
            }
        }

        /// <summary>
        /// <b>★ 提前 <c>DisposeAsync</c> 后，同一个 Context 必须还能继续查询。</b>
        /// <para>
        /// 真驱动不允许同一连接上有两个活动读器。表里的读器 / 命令 / 读器作用域
        /// 三者任何一个没释放，下面那条 <c>Count()</c> 都会失败。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步流式读取_提前Dispose_同Context可继续查询(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                IAsyncEnumerator<string> enumerator = db.From<Product>()
                    .Select(p => p.Name)
                    .StreamAsync()
                    .GetAsyncEnumerator(CancellationToken.None);

                try
                {
                    Assert.True(await enumerator.MoveNextAsync());
                    Assert.False(string.IsNullOrEmpty(enumerator.Current));
                    // 只读一行就走
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }

                // 关键断言：读器已释放，这里能正常执行（而不是撞 D236 守卫或驱动报错）。
                long total = db.From<Product>().Count();
                Assert.True(total > 0);
            }
        }
    }
}

/// <summary>
/// 异步流式用例的具名投影类型。
/// <para>
/// ★ 必须是 <c>public</c>：投影物化走 <c>Activator.CreateInstance</c>，
/// 非 public 类型在库内取不到无参构造（匿名类型走的是构造参数那条路，不适用）。
/// </para>
/// </summary>
public class StreamProductRow
{
    public int Id { get; set; }

    public string Name { get; set; }
}
