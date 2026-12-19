using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>8 元 <c>Ctes</c> 与 7 表 <c>From</c> 的样板验证</b>（D336）。
    /// <para>
    /// <b>为什么单独立这一条</b>：<c>CteSet4~8.cs</c>（295 行）与
    /// <c>MultiTableBuilder5/6/7.cs</c>（1,107 行）都是<b>生成产物</b>（按元数展开的样板），
    /// 覆盖率报告里是 <b>0%</b> —— 测试只用 1–3 元。
    /// </para>
    /// <para>
    /// <b>真实风险</b>：不是「每份都要测」，而是<b>生成器把 <c>Declare(index, …)</c> 的 index
    /// 或泛型参数顺序写错</b> —— 那会让第 5 个 CTE 拿到第 4 个的行类型，
    /// 编译能过、渲染出来的列却是别人的。<b>测最高元数能一次性验证整条映射链</b>。
    /// </para>
    /// <para>
    /// ★ 8 元 CTE 有两个容易踩的契约（本文件是新用例，记下来供后人）：
    /// ① <b>锚点列必须覆盖行类型的全部成员</b> —— <c>Select(x => x)</c> 给的是
    /// <c>t1_Id</c> 这种带前缀的别名，锚点对不上；要用对象初始化器
    /// <c>Select(x => new E1 { Id = x.Id })</c>。
    /// ② <b>从 CTE 读要走表位形态</b> <c>db.From&lt;E8&gt;(ctes["c8", "c8"])</c>；
    /// 用 <c>db.From&lt;E8&gt;("c8")</c> 会被 <c>SubQuerySourceGuard</c> 当成
    /// 「没有 [Table] 的投影链占位符」而拒绝。
    /// </para>
    /// </summary>
    public class HighArityTemplateTests
    {
        // ── 8 个互不相同的实体（CTE 用）──
        public class E1 { public int Id { get; set; } }
        public class E2 { public int Id { get; set; } }
        public class E3 { public int Id { get; set; } }
        public class E4 { public int Id { get; set; } }
        public class E5 { public int Id { get; set; } }
        public class E6 { public int Id { get; set; } }
        public class E7 { public int Id { get; set; } }
        public class E8 { public int Id { get; set; } }

        // ── 7 表 From 用的实体 ──
        [Table("ha_a", Schema = "dbo")] public class A { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("ha_b", Schema = "dbo")] public class B { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("ha_c", Schema = "dbo")] public class C { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("ha_d", Schema = "dbo")] public class D { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("ha_e", Schema = "dbo")] public class E { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("ha_f", Schema = "dbo")] public class F { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("ha_g", Schema = "dbo")] public class G { [Column(IsPrimary = true)] public int Id { get; set; } }

        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>8 元 CTE：8 个位置各自用自己的子查询</b>。
        /// <para>
        /// 断言 <c>t1</c> … <c>t8</c> 全部出现在渲染结果里 ——
        /// 若 <c>Declare(index)</c> 的映射错位，某个源表就会缺失或重复。
        /// </para>
        /// </summary>
        [Fact]
        public void 八元CTE_每个位置用对的子查询()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<E1, E2, E3, E4, E5, E6, E7, E8> ctes =
                    db.Ctes<E1, E2, E3, E4, E5, E6, E7, E8>(
                        "c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8");

                ctes["c1"].Body = db.From<E1>("t1").Select(x => new E1 { Id = x.Id });
                ctes["c2"].Body = db.From<E2>("t2").Select(x => new E2 { Id = x.Id });
                ctes["c3"].Body = db.From<E3>("t3").Select(x => new E3 { Id = x.Id });
                ctes["c4"].Body = db.From<E4>("t4").Select(x => new E4 { Id = x.Id });
                ctes["c5"].Body = db.From<E5>("t5").Select(x => new E5 { Id = x.Id });
                ctes["c6"].Body = db.From<E6>("t6").Select(x => new E6 { Id = x.Id });
                ctes["c7"].Body = db.From<E7>("t7").Select(x => new E7 { Id = x.Id });
                ctes["c8"].Body = db.From<E8>("t8").Select(x => new E8 { Id = x.Id });

                Assert.Equal(8, ctes.Count);

                // ★ 从 CTE 读要走表位形态（见类注释 ②）。
                string sql = db.From<E8>(ctes["c8", "c8"])
                    .Select(x => new E8 { Id = x.Id })
                    .ToRendered().Sql;

                for (int i = 1; i <= 8; i++)
                {
                    Assert.Contains("\"" + "c" + i + "\"", sql);
                    Assert.Contains("t" + i, sql);
                }
            }
        }

        /// <summary>
        /// <b>7 表 <c>From</c> 能渲染</b>（<c>MultiTableBuilder7</c>，420 行）。
        /// <para>
        /// 7 元需要一个能把 7 张表都接起来的关联条件 —— 用「全部与第一张表等值」，
        /// 这样每张表都真的进了 FROM（<c>MultiTableShapeClassifier</c> 会拒掉
        /// 「声明 7 张但 WHERE 里没接上」的笛卡尔积）。
        /// </para>
        /// </summary>
        [Fact]
        public void 七表From_能渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<A, B, C, D, E, F, G>("a", "b", "c", "d", "e", "f", "g")
                    .Where((a, b, c, d, e, f, g) =>
                        a.Id == b.Id && a.Id == c.Id && a.Id == d.Id
                        && a.Id == e.Id && a.Id == f.Id && a.Id == g.Id)
                    .Select((a, b, c, d, e, f, g) => a.Id)
                    .ToRendered().Sql;

                // 7 张表都要出现 —— 少一张说明某个泛型槽位被生成器漏掉了。
                string[] aliases = new string[] { "ha_a", "ha_b", "ha_c", "ha_d", "ha_e", "ha_f", "ha_g" };
                for (int i = 0; i < aliases.Length; i++)
                {
                    Assert.Contains(aliases[i], sql);
                }
            }
        }
    }
}
