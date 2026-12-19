using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <b><c>OutputQuery.StreamAsync()</c> 的真库验证</b>（D334）。
    /// <para>
    /// <b>这是上一轮的疏漏</b>：<c>11-OutputStreamTests</c> 只写了同步 <c>Stream()</c>，
    /// 异步半边没跟上 —— 而「同步修了、异步没修」正是本项目历史上三次缺陷的形状。
    /// 全库 <c>grep .StreamAsync()</c> 的命中<b>全是</b> <c>From&lt;T&gt;().StreamAsync()</c>，
    /// 没有一条经过 <c>Output</c> 链。
    /// </para>
    /// <para>
    /// <b>异步流比同步流多两个风险</b>：
    /// ① 枚举器释放是 <c>DisposeAsync</c>，<c>lock_timeout</c>/读器清理在 <c>await</c> 之后才发生；
    /// ② 取消 token 在 <c>MoveNextAsync</c> 里传递，提前取消时 DML 可能<b>已执行完</b>但结果没取走。
    /// 这两点同步 <c>Stream()</c> 都测不到。
    /// </para>
    /// <para>
    /// ★ 本文件用 <b>C# 6 兼容</b>的手动枚举（<c>GetAsyncEnumerator</c> + <c>while (await MoveNextAsync())</c>）——
    /// 项目 <c>LangVersion=6</c>，没有 <c>await foreach</c>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class OutputStreamAsyncTests
    {
        private static async Task<List<int>> DrainIntsAsync(IAsyncEnumerable<int> stream)
        {
            List<int> rows = new List<int>();
            IAsyncEnumerator<int> enumerator = stream.GetAsyncEnumerator(CancellationToken.None);

            try
            {
                while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    rows.Add(enumerator.Current);
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            return rows;
        }

        /// <summary>
        /// <b>异步流式产出与同步一致</b>：都只返回本语句生成的那一个 id，且与库里对应行一致。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task INSERT_OUTPUT_StreamAsync与ToList一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                if (!db.Dialect.Capabilities.SupportsOutput && !db.Dialect.Capabilities.SupportsReturning)
                {
                    return;
                }

                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    List<int> fromStreamAsync = await DrainIntsAsync(
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "out-async", Qty = 4.5m, Flag = true, Created = new DateTime(2026, 5, 6, 7, 8, 9) })
                            .Output(x => x.Id)
                            .StreamAsync())
                        .ConfigureAwait(false);

                    Assert.Single(fromStreamAsync);
                    Assert.NotEqual(0, fromStreamAsync[0]);

                    Scratch row = db.From<Scratch>()
                        .Where(x => x.Name == "out-async")
                        .Select(x => x)
                        .ToList()
                        .Single();

                    Assert.Equal(row.Id, fromStreamAsync[0]);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>提前 <c>DisposeAsync</c> 不遗留读器</b> —— 同步版靠 <c>foreach</c> 的 <c>Dispose</c>，
        /// 异步版靠 <b>手动</b> <c>DisposeAsync()</c>。漏掉这一步，连接就一直占着读器。
        /// <para>
        /// 断言方式同同步版：释放后立刻在同一连接上发新查询，读器没关的话 SQL Server / PostgreSQL 会报错。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task INSERT_OUTPUT_StreamAsync提前释放_不遗留读器(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                if (!db.Dialect.Capabilities.SupportsOutput && !db.Dialect.Capabilities.SupportsReturning)
                {
                    return;
                }

                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    IAsyncEnumerator<int> enumerator = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "out-async-break", Qty = 5.5m, Flag = false, Created = new DateTime(2026, 6, 7, 8, 9, 10) })
                        .Output(x => x.Id)
                        .StreamAsync()
                        .GetAsyncEnumerator(CancellationToken.None);

                    // 只取第一行就释放 —— 与 foreach + break 等价。
                    try
                    {
                        Assert.True(await enumerator.MoveNextAsync().ConfigureAwait(false), "异步流没有产出任何行。");
                        Assert.NotEqual(0, enumerator.Current);
                    }
                    finally
                    {
                        await enumerator.DisposeAsync().ConfigureAwait(false);
                    }

                    // 同一连接上再发一条查询：读器没关的话这里会抛。
                    long count = db.From<Scratch>().Count();

                    Assert.Equal(1L, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
