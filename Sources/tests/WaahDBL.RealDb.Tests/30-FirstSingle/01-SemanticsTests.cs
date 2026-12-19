using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.FirstSingle
{
    /// <summary>
    /// <c>First</c> / <c>Single</c> 族改成「只读 N 行」后的<b>语义</b>验收。
    /// <para>
    /// SQL 收窄由方言金样（<c>48-FirstSinglePagingTests</c>）钉住；这里钉的是
    /// 「收窄之后语义没变」—— 这是本次改动最容易翻车的地方：
    /// <c>Take(1)</c> 会把 <c>Single</c> 的「多于一行要抛」变成「静默返回第一行」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class FirstSingleSemanticsTests
    {
        public sealed class Row
        {
            public int Id { get; set; }
            public string Name { get; set; }
        }

        /// <summary>非空查询：<c>First</c> 拿到唯一的命中行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void First_非空返回第一行(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Scratch row = db.From<Scratch>().Where(x => x.Qty == 1m).First();
                Assert.Equal("n1", row.Name);
            }
        }

        /// <summary>空集：<c>First</c> 仍抛 —— 收窄不能把「0 行」变成「返回默认值」。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void First_空集抛(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<Scratch>().Where(x => x.Qty > 100m).First(); });
            }
        }

        /// <summary>空集：<c>FirstOrDefault</c> 返回 null。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void FirstOrDefault_空集返回null(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Null(db.From<Scratch>().Where(x => x.Qty > 100m).FirstOrDefault());
            }
        }

        /// <summary>
        /// <b><c>Single</c> 单行：正常返回</b>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Single_唯一行返回(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Scratch row = db.From<Scratch>().Where(x => x.Qty == 1m).Single();
                Assert.Equal("n1", row.Name);
            }
        }

        /// <summary>
        /// <b><c>Single</c> 多行必须仍抛</b> —— 这条是 <c>Take(2)</c> 的存在理由。
        /// <para>
        /// 若实现偷懒用 <c>Take(1)</c>，SQL 只回一行，<c>list.Count &gt; 1</c> 永远不成立，
        /// 于是「多行」被静默当成「唯一行」返回 —— 用户拿到一条随机数据还以为正确。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Single_多行仍抛(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<Scratch>().Where(x => x.Qty <= 3m).Single(); });
            }
        }

        /// <summary><c>Single</c> 空集抛。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Single_空集抛(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<Scratch>().Where(x => x.Qty > 100m).Single(); });
            }
        }

        /// <summary><c>SingleOrDefault</c> 多行也抛（与 <c>Single</c> 同一条唯一性约束）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void SingleOrDefault_多行仍抛(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<Scratch>().Where(x => x.Qty <= 3m).SingleOrDefault(); });
            }
        }

        /// <summary>
        /// <b><c>Take(0).First()</c> 必须仍抛</b>：克隆只收窄、不放大。
        /// <para>
        /// 若 <c>CloneWithTake</c> 直接赋值（`Take = 1`），<c>Take(0)</c> 会被放大成 1 行，
        /// 于是「在空结果里取第一行」变成「返回一条不该有的数据」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Take0之后First仍抛(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.From<Scratch>()
                        .Select(x => new Row { Id = x.Id, Name = x.Name })
                        .Take(0)
                        .First();
                });
            }
        }

        /// <summary>
        /// <b>终态不能污染 builder</b>：同一个实例先 <c>First()</c> 再 <c>ToList()</c>，
        /// 后者必须仍是全量（6 行）。
        /// <para>
        /// 这是「就地改 <c>_node.Take</c>」那种实现会踩的坑 —— 克隆方案天然免疫，
        /// 但必须有用例钉住，否则将来有人图省事改成就地赋值也没人发现。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void First不污染同一builder的ToList(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IFrom<Scratch> query = db.From<Scratch>();

                Scratch first = query.First();
                Assert.NotNull(first);

                List<Scratch> all = query.ToList();
                Assert.Equal(6, all.Count);
            }
        }

        /// <summary>
        /// <b>捕获 <c>First()</c> 实际执行的 SQL，确认它真的只取 1 行。</b>
        /// <para>
        /// ★ 这条必须存在：方言金样用的是 <c>RenderFirstSql(1)</c> 这个诊断出口，
        /// 而 <c>First()</c> 真正走的是 <c>ReadRows(1)</c> —— 两者虽然同源，但<b>实参是两处</b>。
        /// 只断言诊断出口，把 <c>ReadRows</c> 的实参改回 <c>int.MaxValue</c>（回退成全量）
        /// 是<b>抓不到</b>的（变异 M82 实测：金样仍 17 条全绿）。
        /// 只有 AOP 捕获到的实际命令文本能证明「发出去的确实是限行 SQL」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void First实际执行的SQL只取1行(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                List<string> executed = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executed.Add(e.Sql); };

                db.From<Scratch>().Where(x => x.Qty == 1m).First();

                Assert.Single(executed);
                AssertTake(engine, executed[0], 1);
            }
        }

        /// <summary>
        /// <b>捕获 <c>Single()</c> 实际执行的 SQL，确认它取的是 2 行而不是 1 行</b>
        /// （1 行会让「多于一行」的判定永远失效）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Single实际执行的SQL取2行(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                List<string> executed = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executed.Add(e.Sql); };

                db.From<Scratch>().Where(x => x.Qty == 1m).Single();

                Assert.Single(executed);
                AssertTake(engine, executed[0], 2);
            }
        }

        /// <summary>按方言断言「限了 N 行」，并反向确认不是另一个 N。</summary>
        private static void AssertTake(DbEngine engine, string sql, int expected)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    Assert.Contains("TOP (" + expected + ")", sql);
                    Assert.DoesNotContain("TOP (" + (expected + 1) + ")", sql);
                    break;

                case DbEngine.Oracle:
                    Assert.Contains("FETCH FIRST " + expected + " ROWS ONLY", sql);
                    break;

                default:
                    Assert.Contains("LIMIT " + expected, sql);
                    break;
            }
        }

        /// <summary>异步版同语义：<c>FirstAsync</c> 只读 1 行、结果正确。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void FirstAsync_语义一致(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Scratch row = db.From<Scratch>().Where(x => x.Qty == 2m).FirstAsync().GetAwaiter().GetResult();
                Assert.Equal("n2", row.Name);
            }
        }

        /// <summary>异步版：<c>SingleOrDefaultAsync</c> 多行仍抛。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void SingleOrDefaultAsync_多行仍抛(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.From<Scratch>().Where(x => x.Qty <= 3m).SingleOrDefaultAsync().GetAwaiter().GetResult();
                });
            }
        }

        /// <summary>灌 6 行（<c>qty</c> = 1..6、<c>name</c> = n1..n6），不依赖自增 id 的绝对值。</summary>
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
                            new Scratch { Name = "n" + i, Qty = i, Flag = false, Created = now }
                        })
                        .Execute();
                }
            }
        }
    }
}
