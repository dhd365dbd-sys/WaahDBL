using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <b><c>OutputQuery.Stream()</c> 的真库验证</b>（D331）—— 补功能级零测试的缺口。
    /// <para>
    /// <b>为什么值得单独测</b>：<c>OutputQuery</c> 的 <c>ToList</c> / <c>ToScalar</c> /
    /// <c>ToRendered</c> 都有真库用例，唯独<b>流式出口一条都没有</b> ——
    /// 全库所有 <c>Stream</c> 调用都走 <c>From&lt;T&gt;().StreamAsync()</c>，没有一条经过 <c>Output</c> 链。
    /// </para>
    /// <para>
    /// <b>它和 ToList 的风险不同</b>：<c>Stream</c> 是 <c>yield</c> 迭代器（延迟执行），
    /// 底层连接/读器的生命周期绑在<b>枚举器</b>上而不是方法调用上 ——
    /// 提前 <c>break</c>、或枚举完不 Dispose，都可能留下没关的读器。
    /// 这类问题在「只断言 SQL 文本」的测试里永远看不到。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class OutputStreamTests
    {
        /// <summary>
        /// <b>流式产出与 <c>ToList</c> 的形状一致</b>：都只返回本语句生成的那一个 id，
        /// 且与库里对应行一致。
        /// <para>
        /// 不比较<b>具体值</b>：表是复用的，自增 id 会漂移（与 <c>02-ReturningTests</c> 同一口径）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void INSERT_OUTPUT_Stream与ToList形状一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // MySQL / Oracle 没有 INSERT 的 OUTPUT/RETURNING（构建期就拒）—— 不在本用例范围。
                if (!db.Dialect.Capabilities.SupportsOutput && !db.Dialect.Capabilities.SupportsReturning)
                {
                    return;
                }

                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    // ① 基准：ToList
                    List<int> fromList = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "out-list", Qty = 1.5m, Flag = true, Created = new DateTime(2026, 2, 3, 4, 5, 6) })
                        .Output(x => x.Id)
                        .ToList();

                    // ② 被测：Stream（延迟枚举，但这里通过 ToList 强制走完）
                    List<int> fromStream = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "out-stream", Qty = 2.5m, Flag = false, Created = new DateTime(2026, 3, 4, 5, 6, 7) })
                        .Output(x => x.Id)
                        .Stream()
                        .ToList();

                    Assert.Single(fromList);
                    Assert.Single(fromStream);
                    Assert.NotEqual(0, fromStream[0]);

                    // 流式产出的 id 必须与库里那行一致 —— 这才是 OUTPUT 的语义。
                    Scratch row = db.From<Scratch>()
                        .Where(x => x.Name == "out-stream")
                        .Select(x => x)
                        .ToList()
                        .Single();

                    Assert.Equal(row.Id, fromStream[0]);

                    // 两次插入各一行。
                    Assert.Equal(2L, db.From<Scratch>().Count());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>提前 <c>break</c> 不留下悬空读器</b> —— 这是流式出口<b>独有</b>的风险：
        /// 迭代器只枚举一部分时，读器要靠 <c>Dispose</c> 关掉。
        /// <para>
        /// 断言方式：break 之后立刻在同一连接上发一条新查询。若读器没关，
        /// SQL Server / PostgreSQL 会报「已有打开的 DataReader」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void INSERT_OUTPUT_Stream提前跳出_不遗留读器(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // MySQL / Oracle 没有 INSERT 的 OUTPUT/RETURNING（构建期就拒）—— 不在本用例范围。
                if (!db.Dialect.Capabilities.SupportsOutput && !db.Dialect.Capabilities.SupportsReturning)
                {
                    return;
                }

                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    foreach (int id in db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "out-break", Qty = 3.5m, Flag = true, Created = new DateTime(2026, 4, 5, 6, 7, 8) })
                        .Output(x => x.Id)
                        .Stream())
                    {
                        Assert.NotEqual(0, id);
                        break;   // ★ 只取第一个就跳 —— 读器必须被 foreach 的 Dispose 关掉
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
