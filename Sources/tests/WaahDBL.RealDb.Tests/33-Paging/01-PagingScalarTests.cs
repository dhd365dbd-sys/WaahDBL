using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Paging
{
    /// <summary>
    /// <b>分页参与「数行数 / 判存在」</b>（V90）的五家真库验收。
    /// <para>
    /// SQL 形状由金样（<c>PagingScalarTests</c>）钉住；这里钉的是<b>数字对不对</b>：
    /// 同一个查询对象 <c>ToList().Count</c> 与 <c>Count()</c> 必须给同一个答案。
    /// 修前 <c>Take(10).Count()</c> 返回全表行数 —— SQL 能跑、数字看着合理、含义完全错，
    /// 只有真库能证明修好了。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class PagingScalarRealDbTests
    {
        /// <summary>
        /// <b>同一个查询，两条路径必须同答案</b>：6 行的表上取 3 行。
        /// 修前 <c>Count()</c> 回 6、<c>ToList().Count</c> 回 3。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Take_Count与ToList行数一致(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                int listed = db.From<Scratch>().Select(x => x).Take(3).ToList().Count;
                long counted = db.From<Scratch>().Select(x => x).Take(3).Count();

                Assert.Equal(3, listed);
                Assert.Equal(listed, (int)counted);
            }
        }

        /// <summary>Take 超过总行数时，Count 应回总行数（6），而不是被截断成别的值。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Take_超过总行数_Count回总行数(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Equal(6L, db.From<Scratch>().Select(x => x).Take(100).Count());
            }
        }

        /// <summary>区间分页：<c>Skip(2).Take(2)</c> 是 2 行，不是 6 行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Skip与Take_Count回区间行数(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                long counted = db.From<Scratch>()
                    .Select(x => x)
                    .OrderBy(x => new object[] { x.Id })
                    .Skip(2)
                    .Take(2)
                    .Count();

                Assert.Equal(2L, counted);
            }
        }

        /// <summary>
        /// <b><c>Take(0).Any()</c> 必须是 false</b>：修前 EXISTS 被剥掉分页，看的是全表 ⇒ 恒 true。
        /// 同时验证 <c>Take(1).Any()</c> 为 true，排除「恒 false」的实现。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Take0_Any为false_Take1为true(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.False(db.From<Scratch>().Select(x => x).Take(0).Any());
                Assert.True(db.From<Scratch>().Select(x => x).Take(1).Any());
            }
        }

        /// <summary>
        /// 去重 + 分页：<c>flag</c> 只有 true/false 两种取值，<c>Distinct().Take(1).Count()</c> 必须是 1。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Distinct加Take_Count回去重后的区间行数(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                long counted = db.From<Scratch>()
                    .Select(x => new { x.Flag })
                    .Distinct()
                    .Take(1)
                    .Count();

                Assert.Equal(1L, counted);
            }
        }

        /// <summary>
        /// <b>集合运算链的 ToList 尊重分页</b>：<c>Union(...).OrderBy(...).Take(2).ToList()</c> 是 2 行。
        /// <para>
        /// 用<b>整实体投影</b>（<c>Select(x =&gt; x)</c>）：它的输出列名不带表别名前缀，
        /// 是「<c>ORDER BY</c> 该引用哪个名字」最容易踩空的形态 —— 既有用例都是匿名/DTO 投影。
        /// </para>
        /// <para>
        /// 注意：<b>同一链上的 <c>Count()</c> 是构建期否决的</b>（见 <c>PagingScalarTests</c> 里的
        /// <c>集合运算分页_Count构建期否决</c>）—— 把分页放进派生表再包 <c>COUNT(*)</c> 时，
        /// SQL Server 的优化器会消除子查询里的 <c>OFFSET/FETCH</c>，五家结果无法收敛。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合运算分页_ToList按分页返回(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<Scratch> left = db.From<Scratch>().Select(x => x);
                IProjection<Scratch> right = db.From<Scratch>().Select(x => x);

                List<Scratch> rows = left.Union(right)
                    .OrderBy<Scratch>(x => new object[] { x.Id })
                    .Take(2)
                    .ToList();

                Assert.Equal(2, rows.Count);
            }
        }

        private static void Seed(DbEngine engine)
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
                            new Scratch { Name = "n" + i, Qty = i, Flag = i % 2 == 0, Created = now }
                        })
                        .Execute();
                }
            }
        }
    }
}
