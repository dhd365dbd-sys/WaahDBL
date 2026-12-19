using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.6 集合运算</b> —— <c>UNION</c> / <c>INTERSECT</c> / <c>EXCEPT</c>。
    /// <para>
    /// 这一族的语义只有两条：<b>去不去重</b>、<b>行从哪来</b>。两条都错得很隐蔽 ——
    /// 少了 <c>DISTINCT</c> 只是行数翻倍，交集写成并集则完全看不出来。所以断言必须包含
    /// 「行数」「首」「尾」「去重后仍等于行数」四件事。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SetOperationTests
    {
        /// <summary>
        /// §1.6 <c>UNION</c> + <b>匿名类型</b>投影 —— <b>物化按构造参数序接值</b>（P0-a 修复后的正向用例）。
        /// <para>
        /// 修复前这里是「特征化测试」：匿名类型没有可写属性 ⇒ <c>SetOperationBuilder._resultProperties</c>
        /// 为空 ⇒ <c>ReadOne</c> 落进标量分支，把 <c>Int32</c> 硬转成匿名类型 ⇒ <c>InvalidCastException</c>。
        /// 修复后 <c>ReadOne</c> 多了一条「匿名类型 ⇒ 构造参数按列序」的出口（与
        /// <c>ProjectionBuilder</c> 的 ③ 分支同源），因此这条断言必须与
        /// <see cref="并集_UNION_实体投影"/> 完全一致 —— 同一份数据、同一个行数、同一个首尾。
        /// </para>
        /// <para>
        /// 为什么断言「去重后仍等于行数」：<c>UNION</c> 若被渲染成 <c>UNION ALL</c>，
        /// 行数会翻倍而行首行尾仍可能碰巧对上。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 并集_UNION_匿名投影(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var left = db.From<Person>().Where(p => p.BusinessEntityId <= 3)
                    .Select(p => new { p.BusinessEntityId });
                var right = db.From<Person>().Where(p => p.BusinessEntityId >= 10)
                    .Select(p => new { p.BusinessEntityId });
                var union = left.Union(right).OrderBy(r => new object[] { r.BusinessEntityId });

                // SQL 本身从来都是好的，坏的是物化 —— 两者都断，避免「能渲染就算过」。
                Assert.Contains("UNION", union.ToRendered().Sql);

                var rows = union.ToList();
                Assert.Equal(6, rows.Count);
                Assert.Equal(1, rows[0].BusinessEntityId);
                Assert.Equal(12, rows[rows.Count - 1].BusinessEntityId);
                Assert.Equal(rows.Count, rows.Select(x => x.BusinessEntityId).Distinct().Count());
            }
        }

        /// <summary>
        /// §1.6 <c>UNION</c> + 匿名类型<b>多列、含可空列</b> —— 钉死「列序」与「NULL 不打成 default」。
        /// <para>
        /// 两件事只能靠真库暴露：① 构造参数必须按<b>列序</b>接值（对调任意两列都会读出错值，
        /// 而单列用例看不出来）；② 可空列读到 NULL 时必须真的把 <c>null</c> 传进形参，
        /// 而不是拆箱成 <c>default</c>。自建种子表的 <c>title</c> 在 id 3–12 上为 NULL，
        /// 在自建种子里同样大面积 NULL（id 3–12），正好用来验第二件事。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 并集_UNION_匿名投影_多列含可空列(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var left = db.From<Person>().Where(p => p.BusinessEntityId <= 3)
                    .Select(p => new { p.BusinessEntityId, p.Title, p.FirstName });
                var right = db.From<Person>().Where(p => p.BusinessEntityId >= 10)
                    .Select(p => new { p.BusinessEntityId, p.Title, p.FirstName });
                var rows = left.Union(right).OrderBy(r => new object[] { r.BusinessEntityId }).ToList();

                Assert.Equal(6, rows.Count);
                Assert.Equal(1, rows[0].BusinessEntityId);

                // 列序：FirstName 是必填列，Title 是空列。若物化按属性名而非列序接值，
                // 这两列会互换（Title 拿到名字、FirstName 拿到 null）。
                Assert.False(string.IsNullOrEmpty(rows[0].FirstName));
                // 自建种子里 id 10–12 的 title 为 NULL —— 6 行里必有 NULL。
                Assert.True(rows.Exists(r => r.Title == null),
                    RealDbTargets.DisplayName(engine) + "：6 行里应有 Title 为 NULL 的行");
            }
        }

        /// <summary>
        /// §1.6 <c>UNION</c> + <b>实体</b>投影（上一条的正确对照）：1..3 与 10..12 去重合并，共 6 行。
        /// <para>
        /// 最后一条断言是「<c>UNION</c> 必须去重」：两段查询若有交集，重复行会让行数翻倍，
        /// 而行数、首尾都还能碰巧对上 —— 只有「去重后仍等于行数」能抓到。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 并集_UNION_实体投影(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var left = db.From<Person>().Where(p => p.BusinessEntityId <= 3).Select(p => p);
                var right = db.From<Person>().Where(p => p.BusinessEntityId >= 10).Select(p => p);
                var union = left.Union(right).OrderBy(r => new object[] { r.BusinessEntityId });

                List<int> ids = union.ToList().Select(x => x.BusinessEntityId).ToList();

                Assert.Equal(6, ids.Count);
                Assert.Equal(1, ids[0]);
                Assert.Equal(12, ids[ids.Count - 1]);
                Assert.Equal(ids.Count, ids.Distinct().Count());
            }
        }

        /// <summary>
        /// <b><c>UNION ALL</c> 不去重</b>：与 <c>UNION</c> 只差这一点，而差别只能靠「重复行」验出来。
        /// <para>
        /// 两段刻意<b>有交集</b>：<c>id ≤ 3</c>（3 行）与 <c>id ≤ 5</c>（5 行）。
        /// <list type="bullet">
        /// <item><c>UNION ALL</c> ⇒ 8 行，其中 1/2/3 各出现两次；</item>
        /// <item><c>UNION</c> ⇒ 5 行，每个 id 一次。</item>
        /// </list>
        /// 仅断言「行数 = 8」是不够的：若把 <c>UNION ALL</c> 渲染成 <c>UNION</c>，行数会变成 5；
        /// 反过来若 <c>UNION</c> 被渲染成 <c>UNION ALL</c>，行数会变成 8 —— 所以<b>两条都要断</b>，
        /// 且必须逐 id 断出「重复了哪几个」，否则「8 行但重复的是别的 id」也会蒙混过关。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 并集_UNION_ALL_保留重复(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var left = db.From<Person>().Where(p => p.BusinessEntityId <= 3).Select(p => p);
                var right = db.From<Person>().Where(p => p.BusinessEntityId <= 5).Select(p => p);

                List<int> all = left.UnionAll(right)
                    .OrderBy(r => new object[] { r.BusinessEntityId })
                    .ToList()
                    .Select(x => x.BusinessEntityId)
                    .ToList();

                List<int> distinct = db.From<Person>().Where(p => p.BusinessEntityId <= 3).Select(p => p)
                    .Union(db.From<Person>().Where(p => p.BusinessEntityId <= 5).Select(p => p))
                    .OrderBy(r => new object[] { r.BusinessEntityId })
                    .ToList()
                    .Select(x => x.BusinessEntityId)
                    .ToList();

                // ALL：3 + 5 = 8 行，重复的是交集部分（1、2、3 各两次）。
                Assert.Equal(8, all.Count);
                Assert.Equal("1,1,2,2,3,3,4,5", string.Join(",", all));

                // 去重版：5 行，且不重复。
                Assert.Equal(5, distinct.Count);
                Assert.Equal("1,2,3,4,5", string.Join(",", distinct));

                // 两条一起看：ALL 的行数必须严格大于去重版（否则说明 ALL 被悄悄去重了）。
                Assert.True(all.Count > distinct.Count,
                    "UNION ALL 必须保留重复行：ALL=" + all.Count + "，UNION=" + distinct.Count);
            }
        }

        /// <summary>
        /// §1.6 <c>INTERSECT</c>：<c>id ≤ 100</c> 与 <c>id ≤ 200</c> 的交集 = 自建表的全部 12 行。
        /// <para>
        /// <b>关键在「交集」不是「并集」</b>：若 <c>INTERSECT</c> 被渲染成 <c>UNION</c>，
        /// 结果会是 1..12 共 12 行（并集）—— 首行都是 1，只有<b>行数</b>能区分。所以行数必须断死。
        /// </para>
        /// <para>
        /// 容量位是 <c>SupportsIntersect</c>：MySQL 历史上不支持（8.0.31+ 才补齐），
        /// 所以这条在 MySQL 上是否成立取决于服务端版本 —— 不成立时应当是<b>构建期否决</b>，
        /// 而不是静默出一个跑不通的 SQL。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 交集_INTERSECT(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var left = db.From<Person>().Where(p => p.BusinessEntityId <= 100).Select(p => p);
                var right = db.From<Person>().Where(p => p.BusinessEntityId <= 200).Select(p => p);

                var intersected = left.Intersect(right)
                    .OrderBy(r => new object[] { r.BusinessEntityId });

                List<int> ids = intersected.ToList().Select(x => x.BusinessEntityId).ToList();

                Assert.Equal(12, ids.Count);
                Assert.Equal(1, ids[0]);
                Assert.Equal(12, ids[ids.Count - 1]);
                Assert.Contains("INTERSECT", intersected.ToRendered().Sql);
            }
        }

        /// <summary>
        /// §1.6 <c>EXCEPT</c>：<c>id ≤ 9</c> 减 <c>id ≤ 5</c> = 6..9，共 4 行。
        /// <para>
        /// 差集的<b>方向</b>最容易写反（左右互换后行数是 0 而不是 4，或者完全不同），
        /// 所以同时断首尾：只断行数的话，「反向差集」碰巧同尺寸时抓不到。
        /// </para>
        /// <para>
        /// Oracle 上这条渲染成 <c>MINUS</c> —— 断言 SQL 文本时按方言分支，不写死关键字。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 差集_EXCEPT(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var left = db.From<Person>().Where(p => p.BusinessEntityId <= 9).Select(p => p);
                var right = db.From<Person>().Where(p => p.BusinessEntityId <= 5).Select(p => p);

                var excepted = left.Except(right)
                    .OrderBy(r => new object[] { r.BusinessEntityId });

                List<int> ids = excepted.ToList().Select(x => x.BusinessEntityId).ToList();

                Assert.Equal(4, ids.Count);
                Assert.Equal(6, ids[0]);
                Assert.Equal(9, ids[ids.Count - 1]);
                // Oracle 用 MINUS（无 EXCEPT 关键字），其余四家用 EXCEPT。
                Assert.Contains(
                    engine == DbEngine.Oracle ? "MINUS" : "EXCEPT",
                    excepted.ToRendered().Sql);
            }
        }
    }
}
