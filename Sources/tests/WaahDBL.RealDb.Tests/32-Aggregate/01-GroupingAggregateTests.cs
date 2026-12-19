using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Aggregate
{
    /// <summary>
    /// <b>分组 / HAVING / DISTINCT 上的 <c>Count()</c> 与 <c>Any()</c> 真库语义</b>（V89 B0）。
    /// <para>
    /// SQL 形态由方言金样（<c>50-AggregateGroupingTests</c>）钉住；这里钉的是<b>数字对不对</b> ——
    /// 这个 bug 的特征是「SQL 能跑、数字看着合理、含义完全错」，只有真库能证明修好了：
    /// <list type="bullet">
    /// <item>旧 <c>GroupBy(a).Count()</c> 返回<b>行数 6</b>，正确值是<b>组数 2</b>；</item>
    /// <item>旧 <c>GroupBy(a).Having(不可能满足).Any()</c> 返回 <b>true</b>，正确值是 <b>false</b>；</item>
    /// <item>旧 <c>Distinct().Count()</c> 返回 <b>6</b>，正确值是去重后的 <b>2</b>。</item>
    /// </list>
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class GroupingAggregateTests
    {
        /// <summary>
        /// <b>分组 Count = 组数</b>：6 行按 <c>flag</c> 分组只有 2 组（3 行 true / 3 行 false）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组Count_返回组数而不是行数(DbEngine engine)
        {
            SeedWithTwoFlags(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // 真实用户路径：分组链只暴露 Having / Select，必须投影后才能进终态。
                // 投影只取分组键（投影整实体的话，非分组列在严格方言上会被拒）。
                long groups = db.From<Scratch>()
                    .GroupBy<Scratch>(x => new object[] { x.Flag })
                    .Select(x => new { x.Flag })
                    .Count();

                Assert.Equal(2L, groups);
            }
        }

        /// <summary>
        /// <b>HAVING 参与 Count</b>：两组各 3 行 ⇒ <c>HAVING COUNT(*) &gt; 3</c> 一组都不剩，
        /// 计数必须是 0；<c>&gt; 2</c> 则两组都留，计数 2。
        /// <para>
        /// 两条断言一起做，才能排除「恒返回某一个常数」的实现（只测一条时，
        /// 把派生表写死成 <c>SELECT 0</c> 也能骗过其中一条）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组Count_HAVING过滤生效(DbEngine engine)
        {
            SeedWithTwoFlags(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                long keepBoth = db.From<Scratch>()
                    .GroupBy<Scratch>(x => new object[] { x.Flag })
                    .Having(x => Sql.Count() > 2)
                    .Select(x => new { x.Flag })
                    .Count();

                Assert.Equal(2L, keepBoth);

                long keepNone = db.From<Scratch>()
                    .GroupBy<Scratch>(x => new object[] { x.Flag })
                    .Having(x => Sql.Count() > 3)
                    .Select(x => new { x.Flag })
                    .Count();

                Assert.Equal(0L, keepNone);
            }
        }

        /// <summary>
        /// <b><c>Any()</c> 必须尊重 HAVING</b>：所有组都被过滤掉时返回 <c>false</c>。
        /// 旧实现丢掉 HAVING，只要表里有行就返回 <c>true</c>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组Any_HAVING全滤掉时返回false(DbEngine engine)
        {
            SeedWithTwoFlags(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                bool any = db.From<Scratch>()
                    .GroupBy<Scratch>(x => new object[] { x.Flag })
                    .Having(x => Sql.Count() > 100)
                    .Select(x => new { x.Flag })
                    .Any();

                Assert.False(any);
            }
        }

        /// <summary>
        /// <b>去重投影的 Count = 去重后的行数</b>：6 行只有 2 种 <c>flag</c> 取值。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Distinct投影Count_返回去重行数(DbEngine engine)
        {
            SeedWithTwoFlags(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                long distinct = db.From<Scratch>()
                    .Select(x => new { x.Flag })
                    .Distinct()
                    .Count();

                Assert.Equal(2L, distinct);
            }
        }

        /// <summary>
        /// <b>分组后投影上的标量聚合仍是构建期否决</b>：分组语义下「每组一个值」不是标量，
        /// 投影链从一开始就不支持这类入口（<c>UnsupportedProjectionAggregate</c>）。
        /// 这条钉住的是「不要因为本轮修 Count 就把 Sum 顺手放开」。
        /// </summary>
        [Fact]
        public void 分组后投影上的Sum_构建期否决()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                var projection = db.From<Scratch>()
                    .GroupBy<Scratch>(x => new object[] { x.Flag })
                    .Select(x => new { x.Flag });

                Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { projection.Sum(x => 1m); });
            }
        }

        /// <summary>灌 6 行，并把前 3 行的 <c>flag</c> 改成 true ⇒ 两个分组各 3 行。</summary>
        private static void SeedWithTwoFlags(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
                for (int i = 1; i <= 6; i++)
                {
                    db.InsertInto<Scratch>()
                        .Values(new Scratch[]
                        {
                            new Scratch { Name = "n" + i, Qty = i, Flag = false, Created = now }
                        })
                        .Execute();
                }

                // 前 3 行置 true：分组从 1 组变成 2 组，且两组行数都是 3（HAVING 阈值好设）。
                db.Update<Scratch>()
                    .Set(x => x.Flag, true)
                    .Where(x => x.Qty <= 3m)
                    .Execute();
            }
        }
    }
}
