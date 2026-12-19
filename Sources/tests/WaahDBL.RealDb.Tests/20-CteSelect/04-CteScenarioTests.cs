using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.CteSelect
{
    /// <summary>
    /// <b>CTE 的场景覆盖</b>（D276）—— 专测「声明形态」而非递归深度。
    /// <para>
    /// 既有用例覆盖了递归（BOM 树）、单定义、多体 <c>UnionAll</c>、CTE 作 DML 目标。
    /// <b>没覆盖的是「多 CTE 之间的依赖」</b>：两个 CTE 谁先谁后、后一个引用前一个、
    /// 三个串成链 —— 这些一旦渲染顺序错，PG 直接报「relation does not exist」，
    /// 而其它方言可能静默给出空结果。
    /// </para>
    /// <para>
    /// 另一个重点是<b>整行投影的物化</b>：多 CTE 时渲染器给派生列加表前缀别名
    /// （<c>AS "x_Id"</c>），必须确认物化能落到 <c>Id</c> 属性上，而不是全 0。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CteScenarioTests
    {
        private static void WithTree(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTreeScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbTreeScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>两个 CTE，后一个引用前一个。</b>
        /// <para>
        /// 顺序错（c 渲染在 a 前面）时 PG 报 <c>relation "a" does not exist</c>；
        /// 其余方言可能一路执行到空结果 —— 所以要断言<b>具体行数与值</b>，不能只断言"不抛"。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两个CTE_后引用前(DbEngine engine)
        {
            WithTree(engine, db =>
            {
                CteSet<BomCteRow, BomCteRow> ctes = db.Ctes<BomCteRow, BomCteRow>("roots", "children");

                // a：根节点（parent_id 为空），Level 从 0 起。
                ctes["roots"].Body = db.From<BomTable>("b")
                    .Where(x => x.ParentId == null)
                    .Select(x => new BomCteRow { Id = x.Id, Level = 0 });

                // c：引用 a，Level + 1。
                ctes["children"].Body = db.From<BomCteRow>(ctes["roots", "r"])
                    .Select(x => new BomCteRow { Id = x.Id, Level = x.Level + 1 });

                List<BomCteRow> rows = db.From<BomCteRow>(ctes["children", "x"])
                    .Select(x => x)
                    .ToList();

                // 种子里只有一个根（id=1）。
                Assert.Single(rows);
                Assert.Equal(1, rows[0].Id);
                Assert.Equal(1, rows[0].Level);
            });
        }

        /// <summary>
        /// <b>三个 CTE 串成链（a → b → c）。</b>
        /// <para>
        /// 两层的顺序错还能被"恰好正确"掩盖，三层链更容易暴露：只要中间一层放错位置，
        /// 后两层都会解析失败。这条同时验证<b>依赖顺序不是按名字字典序</b>
        /// （<c>"a","b","c"</c> 恰好与声明序一致，所以再补一条名字反序的）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 三个CTE_链式引用_名字与声明序相反(DbEngine engine)
        {
            WithTree(engine, db =>
            {
                // 名字故意取 zz → yy → xx：若按名字排序渲染，依赖顺序会全反。
                CteSet<BomCteRow, BomCteRow, BomCteRow> ctes =
                    db.Ctes<BomCteRow, BomCteRow, BomCteRow>("zz", "yy", "xx");

                ctes["zz"].Body = db.From<BomTable>("b")
                    .Where(x => x.ParentId == null)
                    .Select(x => new BomCteRow { Id = x.Id, Level = 0 });

                ctes["yy"].Body = db.From<BomCteRow>(ctes["zz", "z"])
                    .Select(x => new BomCteRow { Id = x.Id, Level = x.Level + 1 });

                ctes["xx"].Body = db.From<BomCteRow>(ctes["yy", "y"])
                    .Select(x => new BomCteRow { Id = x.Id, Level = x.Level + 1 });

                List<BomCteRow> rows = db.From<BomCteRow>(ctes["xx", "x"])
                    .Select(x => x)
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(2, rows[0].Level);
            });
        }

        /// <summary>
        /// <b>整行投影的物化：多 CTE 时派生列带表前缀别名（<c>AS "x_Id"</c>），
        /// 必须仍能落到 <c>Id</c> 属性。</b>
        /// <para>
        /// 这条是上一轮探针里的<b>遗留疑点</b>：SQL 里出现 <c>SELECT "x"."Id" AS "x_Id"</c>，
        /// 而 <c>BomCteRow</c> 的属性叫 <c>Id</c>。如果物化按字面列名匹配，属性会保持默认 0
        /// —— 那种错误不抛异常，只是数据全错。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 整行投影_前缀别名仍能物化(DbEngine engine)
        {
            WithTree(engine, db =>
            {
                CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>("one");

                ctes["one"].Body = db.From<BomTable>("b")
                    .Where(x => x.ParentId == null)
                    .Select(x => new BomCteRow { Id = x.Id, Level = 7 });

                List<BomCteRow> rows = db.From<BomCteRow>(ctes["one", "x"])
                    .Select(x => x)
                    .ToList();

                Assert.Single(rows);

                // ★ 关键：Id 必须是 1（真实值），不是 0（物化失败的默认值）。
                Assert.Equal(1, rows[0].Id);
                Assert.Equal(7, rows[0].Level);
            });
        }

        /// <summary>
        /// <b>CTE 与真实表 JOIN —— 用「表位形态」的 <c>From</c> 就能做。</b>
        /// <para>
        /// <b>我一开始把它当成功能缺口，是错的</b>：多表链有两套入口 ——
        /// 字符串形态 <c>From&lt;T1, T2&gt;("c", "b")</c> 会拿 <c>[Table]</c> 造物理表位，
        /// 把 CTE 行类型（无 <c>[Table]</c>）喂进去当然抛；
        /// 而<b>表位形态</b> <c>From&lt;T1, T2&gt;(slot1, slot2)</c> 直接收 <c>TableSlot</c>，
        /// 从 V29 起就存在（1–8 表都有）。
        /// </para>
        /// <para>
        /// 正确写法：<c>db.From&lt;BomCteRow, BomTable&gt;(ctes["roots", "c"], TableSlot.Physical("b"))</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CTE与真实表JOIN_表位形态(DbEngine engine)
        {
            WithTree(engine, db =>
            {
                CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>("roots");

                ctes["roots"].Body = db.From<BomTable>("b")
                    .Where(x => x.ParentId == null)
                    .Select(x => new BomCteRow { Id = x.Id, Level = 0 });

                List<string> names = db.From<BomCteRow, BomTable>(
                        ctes["roots", "c"],
                        TableSlot.Physical("b"))
                    .InnerJoin<BomCteRow, BomTable>((c, b) => c.Id == b.Id)
                    .Select((c, b) => new { b.Name })
                    .ToList()
                    .Select(x => x.Name)
                    .ToList();

                Assert.Single(names);
                Assert.False(string.IsNullOrEmpty(names[0]));
            });
        }

        /// <summary><b>CTE 上做聚合与排序。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CTE上做聚合与排序(DbEngine engine)
        {
            WithTree(engine, db =>
            {
                CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>("all");

                ctes["all"].Body = db.From<BomTable>("b")
                    .Select(x => new BomCteRow { Id = x.Id, Level = 1 });

                // 聚合：种子是 7 行。
                Assert.Equal(7L, db.From<BomCteRow>(ctes["all", "x"]).Count());

                // 排序 + 取前 3：Id 必须递增。
                List<int> ids = db.From<BomCteRow>(ctes["all", "y"])
                    .Select(x => new { x.Id })
                    .OrderBy(x => new object[] { x.Id })
                    .Take(3)
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal(3, ids.Count);
                Assert.True(ids[0] < ids[1] && ids[1] < ids[2]);
            });
        }

        /// <summary>
        /// <b>CTE 里再嵌子查询</b>（CTE 的身体不是裸表选择，而是带 <c>IN</c> 子查询的查询）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CTE体内嵌子查询(DbEngine engine)
        {
            WithTree(engine, db =>
            {
                CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>("filtered");

                // CTE 体 = 「id 属于根节点集合」的节点（IN 子查询在 CTE 内部）。
                ctes["filtered"].Body = db.From<BomTable>("b")
                    .Where(x => x.Id.In(db.From<BomTable>("r").Where(r => r.ParentId == null).Select(r => r.Id)))
                    .Select(x => new BomCteRow { Id = x.Id, Level = 9 });

                List<BomCteRow> rows = db.From<BomCteRow>(ctes["filtered", "f"])
                    .Select(x => x)
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(9, rows[0].Level);
            });
        }
    }
}
