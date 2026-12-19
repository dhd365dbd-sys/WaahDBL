using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SetOperation
{
    /// <summary>
    /// 集合运算「追加叶子成员」与「成员 top-N 自动包派生表」的真库验证。
    /// <para>
    /// 本文件的核心价值是<b>能区分「包了」与「没包」</b>的那条断言：左成员 3 行 + 右成员 top-1，
    /// 正确结果是 <b>4 行</b>；若 <c>LIMIT</c> 按 SQL 标准作用于<b>整体</b>（未包派生表的旧行为），
    /// 结果是 <b>1 行</b>。
    /// </para>
    /// <para>
    /// ⚠️ <b>这条只能区分四家</b>：SQL Server 的 <c>SELECT TOP n</c> 属于 SELECT 子句，在 UNION 成员位
    /// <b>天然只作用于该成员</b>，所以它「不包也对」（变异 M77 时五家只有 SS 存活）。这是方言事实，
    /// 不是用例缺陷 —— 本库仍统一包派生表，换取五家产物形态一致。
    /// </para>
    /// <para>
    /// 用 <c>smoke_scratch</c>（见 <see cref="RealDbScratch"/>）而不是 AdventureWorks 业务表：
    /// 业务表有计算列/外键/CHECK，插数据会被约束挡住，测出来的是约束而不是 ORM 的 SQL。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SetOperationAppendTests
    {
        /// <summary>投影结果类型（对应 <see cref="Scratch"/> 的 Id / Name）。</summary>
        public sealed class ResultRow
        {
            public int Id { get; set; }

            public string Name { get; set; }
        }

        /// <summary>
        /// <b>右成员 top-1：结果必须是 3 + 1 = 4 行</b>。
        /// <para>
        /// 左成员取 <c>qty &lt;= 3</c>（n1/n2/n3），右成员取 <c>qty &gt; 3</c> 的 <c>Take(1)</c>
        /// （按 Id 升序 = n4）。两边不重叠，所以 <c>UNION</c>（去重）后仍是 4 行。
        /// </para>
        /// <para>
        /// ★ 若把右成员的 <c>ORDER BY + LIMIT</c> 直接拼进 compound 末尾（不加派生表），
        /// <c>LIMIT 1</c> 会作用于<b>合并后的整体</b> ⇒ 只返回 1 行。这条用例专门抓那个回退。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 成员TopN_包派生表后行数是三加一(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<ResultRow> left = db.From<Scratch>()
                    .Where(x => x.Qty <= 3m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });

                IProjection<ResultRow> right = db.From<Scratch>()
                    .Where(x => x.Qty > 3m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name })
                    .OrderBy(r => new object[] { r.Id })
                    .Take(1);

                // ① 数量：4 = 3 + 1（未包派生表时是 1）。
                Assert.Equal(4L, left.Union(right).Count());

                // ② 内容：按 Id 升序必须是 n1..n4 —— 证明右成员取的确实是「它自己的第一行」，
                //    而不是「整体合并后的唯一一行」（后者会是 n1，因为整体 ORDER BY Id 升序取 1）。
                List<ResultRow> rows = left.Union(right)
                    .OrderBy(r => new object[] { r.Id })
                    .ToList();

                Assert.Equal(4, rows.Count);

                // 逐行断言（不用 Assert.Equal(string[], string[])：本项目的断言解析会把它推成
                // 可空数组，与 xunit 的泛型约束冲突）。
                string[] expected = new string[] { "n1", "n2", "n3", "n4" };
                for (int i = 0; i < expected.Length; i++)
                {
                    Assert.True(rows[i].Name == expected[i],
                        RealDbTargets.DisplayName(engine) + "：第 " + (i + 1) + " 行期望 " + expected[i]
                        + "，实际 " + (rows[i].Name ?? "<null>"));
                }
            }
        }

        /// <summary>
        /// <b>匿名类型成员也能包</b>：证明「不强制写 <c>&lt;TResult&gt;</c>」在真库上同样成立，
        /// 而且<b>能真的物化出来</b>（P0-a 修复后）。
        /// <para>
        /// 修复前只能断言 <c>Count</c>：匿名类型没有可写属性 ⇒ 构造 <c>SetOperationBuilder</c> 时
        /// <c>_resultProperties</c> 为空 ⇒ <c>ReadOne</c> 把结果当标量、把 <c>Int32</c> 硬转成匿名类型
        /// ⇒ <c>InvalidCastException</c>。现在 <c>ReadOne</c> 多了一条「匿名类型 ⇒ 构造参数按列序」
        /// 的出口，所以这里连 <c>ToList</c> 一起断 —— 只断 Count 的话，物化层坏了也看不出来。
        /// </para>
        /// <para>
        /// 数据：<c>qty&lt;=3</c>（n1,n2,n3）+ <c>qty&gt;3</c> 的 <c>Take(1)</c>（n4）⇒ 4 行，按 Id 升序 n1..n4。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 匿名类型成员TopN_计数与物化都正确(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                var union = db.From<Scratch>()
                    .Where(x => x.Qty <= 3m)
                    .Select(x => new { x.Id, x.Name })
                    .Union(db.From<Scratch>()
                        .Where(x => x.Qty > 3m)
                        .Select(x => new { x.Id, x.Name })
                        .OrderBy(r => new object[] { r.Id })
                        .Take(1));

                Assert.Equal(4L, union.Count());

                var rows = union.OrderBy(r => new object[] { r.Id }).ToList();
                Assert.Equal(4, rows.Count);

                string[] expected = new string[] { "n1", "n2", "n3", "n4" };
                for (int i = 0; i < expected.Length; i++)
                {
                    Assert.True(rows[i].Name == expected[i],
                        RealDbTargets.DisplayName(engine) + "：第 " + (i + 1) + " 行期望 " + expected[i]
                        + "，实际 " + (rows[i].Name ?? "<null>"));
                }

                // 列序：Id 与 Name 必须各归各位。Id 不写死绝对值 —— DELETE FROM 不回退自增序列
                // （见 RealDbScratch 的约定），只断「严格递增」：若两列被对调，Name→int 会转换失败、
                // 或者顺序塌掉，两种都会在这里红。
                for (int i = 1; i < rows.Count; i++)
                {
                    Assert.True(rows[i - 1].Id < rows[i].Id,
                        RealDbTargets.DisplayName(engine) + "：Id 应严格递增，第 " + i + " 行 "
                        + rows[i - 1].Id + " → " + rows[i].Id);
                }
            }
        }

        /// <summary>
        /// <b>复合成员自带 top-N，再并第三个成员</b>：<c>Take</c> 必须留在<b>该成员</b>内。
        /// <para>
        /// 分组：<c>A = qty&lt;=2</c>（n1,n2）、<c>B = qty=3</c>（n3）、<c>C = qty&gt;=4</c>（n4,n5,n6）。
        /// <c>(A ∪ B)</c> 先取前 2 行（n1,n2），再并 C ⇒ 正确结果是 <b>2 + 3 = 5</b> 行。
        /// </para>
        /// <para>
        /// ★ 判别力：修复前 <c>Take(2)</c> 挂在 <c>SetOperationBuilder</c> 的字段上，
        /// <c>Combine</c> 只取 <c>_setNode</c> ⇒ 被静默丢弃，结果是 <b>2 + 1 + 3 = 6</b> 行。
        /// 5 与 6 的差就是这条用例要抓的东西。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 复合成员TopN_不丢分页(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<ResultRow> a = db.From<Scratch>()
                    .Where(x => x.Qty <= 2m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });

                IProjection<ResultRow> b = db.From<Scratch>()
                    .Where(x => x.Qty == 3m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });

                IProjection<ResultRow> c = db.From<Scratch>()
                    .Where(x => x.Qty >= 4m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });

                long count = a.Union(b)
                    .OrderBy(r => new object[] { r.Id })
                    .Take(2)
                    .UnionAll(c)
                    .Count();

                // 丢 Take 时这里是 6。
                Assert.Equal(5L, count);
            }
        }

        /// <summary>
        /// <b>compound 结尾的 <c>OrderBy</c> + <c>Take</c> 作用于整体</b>（V84 的新挂载点）。
        /// <para>
        /// 分组：左 <c>qty&lt;=3</c>（n1..n3）、右 <c>qty&gt;3</c>（n4..n6），两边不重叠 ⇒
        /// <c>UNION</c> 后 6 行，整体按 Id 升序取前 2 行 = <b>n1, n2</b>。
        /// </para>
        /// <para>
        /// ★ 判别力：分页若被成员规则吞掉（当成「成员自带排序而不带分页」）⇒ 构建期抛或行数变多。
        /// 另外顺带固定 <c>Count()</c> 的语义 —— 它数的是<b>整个集合运算</b>的行数，
        /// 与排序分页无关（SQL Server 会静默忽略派生表里的 <c>OFFSET … FETCH</c>，
        /// 详见 <c>SetOperationBuilder.BuildCompoundForCount</c>）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void compound结尾分页_作用于整体(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<ResultRow> left = db.From<Scratch>()
                    .Where(x => x.Qty <= 3m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });

                IProjection<ResultRow> right = db.From<Scratch>()
                    .Where(x => x.Qty > 3m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });

                // ① 行数：整体合并 6 行 ⇒ 取前 2。
                List<ResultRow> rows = left.Union(right)
                    .OrderBy(r => new object[] { r.Id })
                    .Take(2)
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.Equal("n1", rows[0].Name);
                Assert.Equal("n2", rows[1].Name);

                // ② 计数回答的是「整个集合运算多少行」，与排序分页无关（语义见
                //    SetOperationBuilder.BuildCompoundForCount 的注释）。Seed 灌了 6 行。
                Assert.Equal(6L, left.Union(right).Count());
            }
        }

        /// <summary>
        /// 灌 6 行（<c>qty</c> = 1..6，<c>name</c> = n1..n6）。
        /// <para>
        /// <b>不依赖 id 的绝对值</b>：<c>DELETE FROM</c> 不回退自增序列，第二次跑时 id 从更大的数开始。
        /// 所以过滤/排序一律用 <c>qty</c>，断言里只用 <c>name</c> 与「数量」。
        /// </para>
        /// </summary>
        /// <summary>
        /// 集合运算链的 <c>Any()</c>：compound 不能直接当 EXISTS 的子查询，必须先包派生表
        /// （<c>EXISTS (SELECT 1 FROM (A UNION B) AS "sq")</c>）。
        /// <para>
        /// <b>两个方向都断</b>：有结果 ⇒ true，两边都空 ⇒ false。只断 true 的话，
        /// 「渲染成恒真」或「WHERE 被丢掉」都会漏过 —— 后者正是 probe 只复制 From/Where
        /// 这条实现最容易出错的地方。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合运算Any_包派生表后语义正确(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<ResultRow> hitLeft = db.From<Scratch>()
                    .Where(x => x.Qty <= 3m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });
                IProjection<ResultRow> hitRight = db.From<Scratch>()
                    .Where(x => x.Qty > 3m)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });

                Assert.True(hitLeft.Union(hitRight).Any());

                IProjection<ResultRow> emptyLeft = db.From<Scratch>()
                    .Where(x => x.Id < 0)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });
                IProjection<ResultRow> emptyRight = db.From<Scratch>()
                    .Where(x => x.Id < 0)
                    .Select(x => new ResultRow { Id = x.Id, Name = x.Name });

                Assert.False(emptyLeft.Union(emptyRight).Any());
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
                            new Scratch { Name = "n" + i, Qty = i, Flag = false, Created = now }
                        })
                        .Execute();
                }
            }
        }
    }
}
