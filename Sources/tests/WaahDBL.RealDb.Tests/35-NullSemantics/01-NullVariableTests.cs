using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.NullSemantics
{
    /// <summary>
    /// <b>「值为 null 的变量」与 NULL 列的比较</b>（V90）—— 真库端到端。
    /// <para>
    /// 构建期渲染对不对只能证明 SQL 文本变了；这里要证明的是<b>结果集变了</b>：
    /// 表里既有 <c>name = 'row1'</c>，也有 <c>name IS NULL</c> 的行，
    /// 用<b>值为 null 的变量</b>去筛，必须拿到 NULL 那一行。
    /// </para>
    /// <para>
    /// <b>修之前</b>：渲染成 <c>"name" = @p0</c>（参数 NULL）⇒ 五家都返回 <b>0 行</b>。
    /// 这就是「可选筛选项为空」时静默查不到数据的那个 bug。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class NullVariableTests
    {
        /// <summary>变量为 null + <c>==</c> ⇒ 命中 NULL 行（一行的 name 被置成 NULL）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 变量为null_等值筛选命中NULL行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    // 把 row2 的 name 置成 NULL（走 Set，跨方言一致；不手写 INSERT 方言差异）。
                    int updated = db.Update<Scratch>()
                        .Set(x => x.Name, (string)null)
                        .Where(x => x.Name == "row2")
                        .Execute();
                    Assert.Equal(1, updated);

                    // ★ 本轮修复的主角：变量为 null 的可选筛选项。
                    string nullName = null;
                    List<Scratch> hits = db.From<Scratch>()
                        .Where(x => x.Name == nullName)
                        .ToList();

                    Assert.Single(hits);
                    Assert.Null(hits[0].Name);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>变量为 null + <c>!=</c> ⇒ 命中所有非 NULL 行（反向断言，防「一律当 IS NULL」）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 变量为null_不等筛选命中非NULL行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    db.Update<Scratch>()
                        .Set(x => x.Name, (string)null)
                        .Where(x => x.Name == "row2")
                        .Execute();

                    string nullName = null;
                    List<Scratch> hits = db.From<Scratch>()
                        .Where(x => x.Name != nullName)
                        .ToList();

                    Assert.Single(hits);
                    Assert.Equal("row1", hits[0].Name);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
