using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.FirstSingle
{
    /// <summary>
    /// <c>Last</c> / <c>LastOrDefault</c> 族的<b>真库语义</b>验收（V87）。
    /// <para>
    /// SQL 形态由方言金样（<c>49-LastTerminalTests</c>）钉住；这里钉的是「反转排序之后，
    /// 拿到的确实是人眼意义上的最后一行」—— 这是只能靠真库证明的那一半：
    /// 反转写错时 SQL 照样能跑、也不报错，只是<b>返回了另一行</b>。
    /// </para>
    /// <para>
    /// 数据固定 6 行（<c>qty</c> = 1..6、<c>name</c> = n1..n6），不依赖自增 id 的绝对值。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class LastSemanticsTests
    {
        /// <summary>
        /// <b>升序排序的 Last = qty 最大的那行</b>（实现是降序取第一行）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Last_升序取最后一行(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Scratch row = db.From<Scratch>()
                    .Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Qty.Asc() })
                    .Last();

                Assert.Equal("n6", row.Name);
            }
        }

        /// <summary>
        /// <b>降序排序的 Last = qty 最小的那行</b>（接口的对称性：Last 不是「取最大值」，
        /// 它取的是「按你的排序的最后一个」）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Last_降序取最后一行(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Scratch row = db.From<Scratch>()
                    .Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Qty.Desc() })
                    .Last();

                Assert.Equal("n1", row.Name);
            }
        }

        /// <summary>
        /// <b>多键排序必须逐键反转</b> —— 这条是「只反第一键」那种错误实现的照妖镜。
        /// <para>
        /// 追加一行 <c>qty=6 / name=z6</c>，于是 <c>qty=6</c> 组里有 <c>n6</c> 与 <c>z6</c>。
        /// 排序 <c>qty ASC, name DESC</c> 的最后一行 = <c>qty</c> 最大那组里 <c>name</c>
        /// <b>最小</b>的一行 = <b>n6</b>。
        /// </para>
        /// <para>
        /// 若实现只反转首键（<c>qty DESC, name DESC</c>），取到的会是 <c>z6</c> ——
        /// SQL 跑得通、结果看着也「像最后一行」，但答案是错的。这就是必须有这条用例的原因。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Last_多键排序逐键反转(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                db.InsertInto<Scratch>()
                    .Values(new Scratch[]
                    {
                        new Scratch
                        {
                            Name = "z6",
                            Qty = 6m,
                            Flag = false,
                            Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)
                        }
                    })
                    .Execute();

                Scratch row = db.From<Scratch>()
                    .Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Qty.Asc(), x.Name.Desc() })
                    .Last();

                Assert.Equal("n6", row.Name);
            }
        }

        /// <summary>空集：<c>Last</c> 抛（与 <c>First</c> 同一约定）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Last_空集抛(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.From<Scratch>()
                        .Where(x => x.Qty > 100m)
                        .Select(x => x)
                        .OrderBy<Scratch>(x => new object[] { x.Qty.Asc() })
                        .Last();
                });
            }
        }

        /// <summary>空集：<c>LastOrDefault</c> 返回 null。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void LastOrDefault_空集返回null(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Scratch row = db.From<Scratch>()
                    .Where(x => x.Qty > 100m)
                    .Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Qty.Asc() })
                    .LastOrDefault();

                Assert.Null(row);
            }
        }

        /// <summary>
        /// <b>捕获 <c>Last()</c> 实际执行的 SQL</b>：必须是<b>反转后的排序 + 限 1 行</b>。
        /// <para>
        /// ★ 这条对应 D146 的 M82 教训：只断言诊断出口（<c>RenderLastSql</c>）不够 ——
        /// 若哪天有人把终态实现改回 <c>ToList().Last()</c>（全量拉回内存），
        /// 诊断出口仍然是对的，只有 AOP 捕获到的真实命令能证明「发出去的确实是取尾 SQL」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Last实际执行的SQL反转排序且只取1行(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                List<string> executed = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executed.Add(e.Sql); };

                db.From<Scratch>()
                    .Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Qty.Asc() })
                    .Last();

                Assert.Single(executed);
                Assert.Contains("DESC", executed[0]);
                AssertTake(engine, executed[0], 1);
            }
        }

        /// <summary>
        /// <b>终态不能污染 builder</b>：先 <c>Last()</c> 再 <c>ToList()</c>，
        /// 后者必须仍是全量 6 行、<b>且顺序仍是升序</b>。
        /// <para>
        /// 就地反转 <c>_node.OrderBy</c> 的实现会让第二次查询整体倒序 —— 行数还对，
        /// 顺序静默反了，这正是最难被发现的那类回归。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Last不污染同一builder的ToList(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<Scratch> query = db.From<Scratch>()
                    .Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Qty.Asc() });

                Scratch last = query.Last();
                Assert.Equal("n6", last.Name);

                List<Scratch> all = query.ToList();
                Assert.Equal(6, all.Count);
                Assert.Equal("n1,n2,n3,n4,n5,n6", string.Join(",", all.Select(x => x.Name).ToArray()));
            }
        }

        /// <summary>异步版同语义：<c>LastAsync</c> 拿到最后一行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void LastAsync_语义一致(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Scratch row = db.From<Scratch>()
                    .Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Qty.Asc() })
                    .LastAsync()
                    .GetAwaiter()
                    .GetResult();

                Assert.Equal("n6", row.Name);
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

        /// <summary>灌 6 行（<c>qty</c> = 1..6、<c>name</c> = n1..n6）。</summary>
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
