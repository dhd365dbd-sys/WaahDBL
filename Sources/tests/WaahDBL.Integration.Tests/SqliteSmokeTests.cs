using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Integration.Tests
{
    /// <summary>物理表（有 [Table]）—— 默认投影走 <c>EntityReader</c>（按列序号）。</summary>
    [Table("t_material")]
    public class MaterialRow
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }

        [Column(Name = "parent_id")]
        public int? ParentId { get; set; }
    }

    /// <summary>CTE 行类型（<b>故意不带 [Table]</b>）—— 显式投影走 <c>ProjectionBuilder</c>。</summary>
    public class TreeRow
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int Depth { get; set; }
    }

    /// <summary>
    /// CTE 行类型：属性名与物理列名<b>故意不同</b>（P32 真库实证用）。
    /// <para>
    /// CTE 是一张「结果表」，它的列名由<b>行类型的属性名</b>决定 —— 消费端走
    /// <c>TableInfo.ForProjection</c>，而它的列元数据是 <c>ColumnInfo.ForProjection(property)</c>
    /// （<c>attribute = null</c>）⇒ <c>ColumnName = 属性名</c>，<c>[Column(Name = …)]</c> <b>不参与</b>。
    /// 也就是说 CTE 的列名与物理表列名没有任何关系。
    /// </para>
    /// <para>
    /// 这条结论此前只有推演（甚至一度被误判成「带 <c>[Column(Name=…)]</c> 的行类型必失配」），
    /// 本类型把它按到真库上：若消费端真去引用 <c>NAME_COL</c>，SQLite 会直接报「no such column」。
    /// </para>
    /// </summary>
    public class TreeNamedRow
    {
        [Column(Name = "PHYS_ID")]
        public int Id { get; set; }

        [Column(Name = "NAME_COL")]
        public string Name { get; set; }

        [Column(Name = "DEPTH_COL")]
        public int Depth { get; set; }
    }

    /// <summary>
    /// SQLite 真库冒烟：把「渲染正确」升级为「<b>真跑正确</b>」。
    /// <para>
    /// 与 Core/Dialect 测试的分工：那边断言 <c>ToRendered()</c> 渲染出的字符串；这边让数据库<b>真的执行</b>
    /// 并断言返回的数据。两者不可互相替代——G1 就是反例：四家方言一直在产非法 <c>CAST</c>，
    /// 而 848 条只断言字符串的测试<b>全绿</b>，因为没有一条让数据库真正执行过。
    /// </para>
    /// <para>
    /// 覆盖重点（此前只测过渲染、从未真跑的部分）：CTE（非递归 + 递归）、多表 JOIN、
    /// 两条物化路径（<c>EntityReader</c> 按表列序号 / <c>ProjectionBuilder</c> 按投影序号）。
    /// </para>
    /// </summary>
    public class SqliteSmokeTests : IClassFixture<SqliteFixture>
    {
        private readonly SqliteFixture _fixture;

        public SqliteSmokeTests(SqliteFixture fixture)
        {
            _fixture = fixture;
        }

        // ─────────────────── ① 默认投影：EntityReader 按表列序号 ───────────────────

        [Fact]
        public void 默认投影_物化顶层物料_真实执行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<MaterialRow> rows = db.From<MaterialRow>()
                    .Where(x => x.ParentId == null)
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal("ROOT-A", rows[0].Name);
                Assert.False(rows[0].ParentId.HasValue);
                Assert.Equal(1, rows[0].Id);
            }
        }

        [Fact]
        public void 默认投影_可空列往返_非空值与空值都正确()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<MaterialRow> rows = db.From<MaterialRow>()
                    .Where(x => x.Id > 0)
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(4, rows.Count);
                Assert.Equal("ROOT-A", rows[0].Name);
                Assert.False(rows[0].ParentId.HasValue);       // 根：NULL 往返
                Assert.True(rows[1].ParentId.HasValue);         // 子：有值往返
                Assert.Equal(1, rows[1].ParentId.Value);
            }
        }

        // ─────────────────── ② 显式投影：ProjectionBuilder 按投影序号 ───────────────────

        [Fact]
        public void 显式投影_具名类型物化_真实执行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<MaterialRow> rows = db.From<MaterialRow>(db["m"])
                    .Where<MaterialRow>(m => m.ParentId == null)
                    .Select<MaterialRow, MaterialRow>(m => new MaterialRow
                    {
                        Id = m.Id,
                        Name = m.Name,
                        ParentId = m.ParentId
                    })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal("ROOT-A", rows[0].Name);
            }
        }

        [Fact]
        public void 显式投影_匿名类型_按列序构造物化()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 匿名类型走 ProjectionBuilder 的「构造函数参数按列序匹配」分支
                // （既不是标量、也不是可写属性 DTO），这条路径此前只有 FakeConnection 的预设表覆盖。
                var rows = db.From<MaterialRow>(db["m"])
                    .Where<MaterialRow>(m => m.ParentId == null)
                    .Select<MaterialRow, object>(m => new { m.Id, m.Name })
                    .ToList();

                Assert.Single(rows);
            }
        }

        // ─────────────────── ③ 多表：JOIN 形态真跑 ───────────────────

        [Fact]
        public void 多表_JOIN形态_父子对真跑()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // ★ V46：排序在投影链上 ⇒ 先 Select 再 OrderBy。
                //   此处是**自连接**（MaterialRow 出现两次，别名 p / c）—— 形参名 `c` 即目标别名，
                //   故排序落在子表侧（"c"."Id"），与迁移前一致。
                var rows = db.From<MaterialRow, MaterialRow>("p", "c")
                    .InnerJoin<MaterialRow, MaterialRow>((p, c) => p.Id == c.ParentId)
                    .Where((p, c) => p.Id > 0)
                    .Select((p, c) => new { ParentId = p.Id, ChildId = c.Id })
                    .OrderBy<MaterialRow>(c => new object[] { c.Id })
                    .ToList();

                // (1,2) (1,3) (2,4) —— 与探针实测一致
                Assert.Equal(3, rows.Count);
                Assert.Equal(1, rows[0].ParentId);
                Assert.Equal(2, rows[0].ChildId);
                Assert.Equal(2, rows[2].ParentId);
                Assert.Equal(4, rows[2].ChildId);
            }
        }

        // ─────────────────── ④ CTE：非递归（表位统一新写法） ───────────────────

        [Fact]
        public void CTE_非递归_表位引用_真实执行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                List<TreeRow> rows = db.From<TreeRow>(ctes["CTE_TREE", "t"])
                    .Where<TreeRow>(t => t.Depth > 0)
                    .Select<TreeRow, TreeRow>(t => new TreeRow
                    {
                        Id = t.Id,
                        Name = t.Name,
                        Depth = t.Depth
                    })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal("ROOT-A", rows[0].Name);
                Assert.Equal(1, rows[0].Depth);
            }
        }

        // ─────────────────── ⑤ CTE：递归（BOM 树展开 —— 本批最重要的新增覆盖） ───────────────────

        [Fact]
        public void CTE_递归_BOM树展开_真实执行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 递归成员用 ctes[本CTE名, 别名] 自引用 —— 无 prev、无 CteRecursive。
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                ctes["CTE_TREE"].UnionAll(
                    db.From<MaterialRow, TreeRow>(db["c"], ctes["CTE_TREE", "p"])
                        .Where<MaterialRow, TreeRow>((c, p) => c.ParentId == p.Id)
                        .Where<MaterialRow, TreeRow>((c, p) => p.Depth < 10)
                        .Select<MaterialRow, TreeRow, TreeRow>((c, p) => new TreeRow
                        {
                            Id = c.Id,
                            Name = c.Name,
                            Depth = p.Depth + 1
                        }));

                List<TreeRow> rows = db.From<TreeRow>(ctes["CTE_TREE", "t"])
                    .Select<TreeRow, TreeRow>(t => new TreeRow
                    {
                        Id = t.Id,
                        Name = t.Name,
                        Depth = t.Depth
                    })
                    .OrderBy<TreeRow>(t => new object[] { t.Depth })
                    .ToList();

                // 根(1) + 2 子 + 1 孙 = 4 行，最深 3 层。
                Assert.Equal(4, rows.Count);
                Assert.Equal("ROOT-A", rows[0].Name);
                Assert.Equal(1, rows[0].Depth);
                Assert.Equal(3, rows[3].Depth);
                Assert.Equal("LEAF-A11", rows[3].Name);
            }
        }

        // ─────────────────── ⑥ CTE 行类型带 [Column(Name=…)]：真库实证 ───────────────────

        [Fact]
        public void CTE_行类型带列名特性_真库执行_列名仍按属性名()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // P32 实证（推翻此前的「缺口①必错」判断）：CTE 消费端的列名走
                // TableInfo.ForProjection ⇒ 恒为**属性名**，[Column(Name = …)] 不参与。
                // 于是「CTE 体的列别名（属性名）」与「消费端引用的列名（属性名）」天然一致 ——
                // 「带 [Column(Name=…)] 的 CTE 行类型必失配」这个担心并不存在。
                //
                // 真库执行是这里的要害：TreeNamedRow 的 Name 映射到 NAME_COL，
                // 若消费端真去引用 t."NAME_COL"，SQLite 会当场报 no such column。
                CteSet<TreeNamedRow> ctes = db.Ctes<TreeNamedRow>("CTE_NAMED");
                ctes["CTE_NAMED"].Body = db.From<MaterialRow>(db["r"])
                    .Where<MaterialRow>(r => r.ParentId == null)
                    .Select<MaterialRow, TreeNamedRow>(r => new TreeNamedRow
                    {
                        Id = r.Id,
                        Name = r.Name,
                        Depth = 1
                    });

                List<TreeNamedRow> rows = db.From<TreeNamedRow>(ctes["CTE_NAMED", "t"])
                    .Select<TreeNamedRow, TreeNamedRow>(t => new TreeNamedRow
                    {
                        Id = t.Id,
                        Name = t.Name,
                        Depth = t.Depth
                    })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal("ROOT-A", rows[0].Name);
                Assert.Equal(1, rows[0].Depth);
            }
        }

        // ─────────────────── ⑦ V36 排序族：数组形真库执行 ───────────────────

        [Fact]
        public void 数组形排序_多键加降序加NULL排最后_真库执行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 种子数据：Id 1..4，parent_id = NULL / 1 / 1 / 2。
                // 期望顺序 = parent_id DESC NULLS LAST，同值内再按 Id 升序：
                //   2（LEAF-A11, Id4） → 1（CHILD-A1, Id2）→ 1（CHILD-A2, Id3）→ NULL（ROOT-A, Id1）
                // 一个数组三个"能力"同时上真库：多键、方向、NULL 排位。
                List<MaterialRow> rows = db.From<MaterialRow>()
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[]
                    {
                        x.ParentId.Desc(NullPosition.Last),
                        x.Id
                    })
                    .ToList();

                Assert.Equal(4, rows.Count);
                Assert.Equal("LEAF-A11", rows[0].Name);
                Assert.Equal("CHILD-A1", rows[1].Name);
                Assert.Equal("CHILD-A2", rows[2].Name);
                Assert.Equal("ROOT-A", rows[3].Name);
                Assert.False(rows[3].ParentId.HasValue);
            }
        }

        [Fact]
        public void 投影后排序_排序键是结果列_真库执行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 投影链上的 OrderBy：ORDER BY 引用 SELECT 列表里的结果列名（无表限定）。
                // 真库执行才能证明这种写法在各家的解析规则下真的成立。
                var rows = db.From<MaterialRow>()
                    .Select(x => new { x.Name, x.ParentId, x.Id })
                    .OrderBy(r => new object[]
                    {
                        r.ParentId.Desc(NullPosition.Last),
                        r.Id
                    })
                    .ToList();

                Assert.Equal(4, rows.Count);
                Assert.Equal("LEAF-A11", rows[0].Name);
                Assert.Equal("CHILD-A1", rows[1].Name);
                Assert.Equal("CHILD-A2", rows[2].Name);
                Assert.Equal("ROOT-A", rows[3].Name);
            }
        }

        // ─────────────────── ⑧ V37：分组族真库执行 ───────────────────

        [Fact]
        public void 分组聚合_真库执行_按父键计数()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // V37 的两件事一起上真库：① 分组键按数组给（单列也写数组）；
                // ② 投影链上的 OrderBy 走 V37 补的自然形态（不写泛型实参）。
                var rows = db.From<MaterialRow>()
                    .GroupBy(x => new object[] { x.ParentId })
                    .Select(x => new { x.ParentId, Cnt = Sql.Count() })
                    .OrderBy(r => new object[] { r.ParentId.Asc(NullPosition.Last) })
                    .ToList();

                // 数据：ROOT-A(ParentId NULL) / CHILD-A1、CHILD-A2(ParentId 1) / LEAF-A11(ParentId 2)
                // ⇒ 三个组：1→2 行、2→1 行、NULL→1 行。
                Assert.Equal(3, rows.Count);
                Assert.Equal(1, rows[0].ParentId.Value);
                Assert.Equal(2L, rows[0].Cnt);
                Assert.Equal(2, rows[1].ParentId.Value);
                Assert.Equal(1L, rows[1].Cnt);
                Assert.False(rows[2].ParentId.HasValue);
                Assert.Equal(1L, rows[2].Cnt);
            }
        }

        // ─────────────────── ⑨ V38：动态条件与分页糖真库执行 ───────────────────

        [Fact]
        public void 动态条件_真库执行_条件为false时不缩小结果集()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                var all = db.From<MaterialRow>()
                    .WhereIf(false, x => x.Name == "CHILD-A1")
                    .ToList();

                Assert.Equal(4, all.Count);
            }
        }

        [Fact]
        public void 动态条件_真库执行_条件为true时与Where同效()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                var filtered = db.From<MaterialRow>()
                    .WhereIf(true, x => x.Name == "CHILD-A1")
                    .ToList();

                MaterialRow only = Assert.Single(filtered);
                Assert.Equal("CHILD-A1", only.Name);
            }
        }

        [Fact]
        public void 分页糖_真库执行_取回第二页()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 数据 Id 升序：1 ROOT-A / 2 CHILD-A1 / 3 CHILD-A2 / 4 LEAF-A11
                // ⇒ Page(2, 2) 跳过前 2 行，取回 Id3、Id4。
                var page2 = db.From<MaterialRow>()
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .Page(2, 2)
                    .ToList();

                Assert.Equal(2, page2.Count);
                Assert.Equal(3, page2[0].Id);
                Assert.Equal("CHILD-A2", page2[0].Name);
                Assert.Equal(4, page2[1].Id);
                Assert.Equal("LEAF-A11", page2[1].Name);
            }
        }

        [Fact]
        public void 分页糖_真库执行_第一页不出多余的OFFSET()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                string sql = db.From<MaterialRow>()
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .Page(1, 2)
                    .ToRendered().Sql;

                // SQLite 的 take-only 形态是裸 LIMIT 2（Page(1,·) 不设 Skip）。
                Assert.DoesNotContain("OFFSET", sql);

                var page1 = db.From<MaterialRow>()
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .Page(1, 2)
                    .ToList();

                Assert.Equal(2, page1.Count);
                Assert.Equal(1, page1[0].Id);
                Assert.Equal(2, page1[1].Id);
            }
        }

        // ─────────────────── ⑩ V39：CASE 双形态与裸 LIKE 真库执行 ───────────────────

        [Fact]
        public void 简单式CASE_真库执行_按名称映射类别()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                var rows = db.From<MaterialRow>()
                    .Select(x => new
                    {
                        x.Name,
                        Kind = Sql.Case(x.Name).When("ROOT-A", "根").Else("叶").End()
                    })
                    .OrderBy(r => new object[] { r.Name.Asc(NullPosition.Last) })
                    .ToList();

                // 数据：CHILD-A1 / CHILD-A2 / LEAF-A11 / ROOT-A。
                // 只有简单式能表达「拿列值去等值匹配」；等值不命中的一律落到 ELSE。
                Assert.Equal(4, rows.Count);
                Assert.Equal("CHILD-A1", rows[0].Name);
                Assert.Equal("叶", rows[0].Kind);
                Assert.Equal("ROOT-A", rows[3].Name);
                Assert.Equal("根", rows[3].Kind);
            }
        }

        [Fact]
        public void 裸LIKE_真库执行_下划线保持通配符()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                string pattern = "CHILD-A_";

                // 裸 LIKE：`_` 匹配任意单字符 ⇒ 命中 CHILD-A1 / CHILD-A2，但不命中 9 字符的 CHILD-A11。
                List<MaterialRow> wildcard = db.From<MaterialRow>()
                    .Where(x => Sql.Func.Like(x.Name, pattern))
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(2, wildcard.Count);
                Assert.Equal("CHILD-A1", wildcard[0].Name);
                Assert.Equal("CHILD-A2", wildcard[1].Name);

                // 同一 pattern 走 Contains（转义路径）：`_` 变成字面量 ⇒ 一条都不命中。
                // 这一对是「转义 / 不转义」在真库上的直接证据，光断言字符串区分不出来。
                List<MaterialRow> escaped = db.From<MaterialRow>()
                    .Where(x => x.Name.Contains(pattern))
                    .ToList();

                Assert.Empty(escaped);
            }
        }

        // ─────────────── ⑪ V40：CASE WHEN 条件位子查询真库执行 ───────────────

        [Fact]
        public void CASE_WHEN条件位子查询_真库执行_EXISTS与NOT_EXISTS都正确()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // V40 反转：条件位子查询此前被守卫拦死（构建期抛），现整条放行。
                // 真库执行是这里的要害 —— 相关子查询必须引用外层**表别名** p（形参名故意取 x），
                // 若别名回填写错，SQLite 会当场报 no such column。
                //
                // 数据：1 ROOT-A(parent NULL) / 2 CHILD-A1(1) / 3 CHILD-A2(1) / 4 LEAF-A11(2)
                //   ⇒ 有子的是 1、2；无子的是 3、4。
                var rows = db.From<MaterialRow>("p")
                    .Select(x => new
                    {
                        x.Id,
                        x.Name,
                        HasChild = Sql.CaseWhen(
                                db.From<MaterialRow>("c").Where(c => c.ParentId == x.Id).Any(),
                                "有子")
                            .Else("无子")
                            .End(),
                        NoChild = Sql.CaseWhen(
                                !db.From<MaterialRow>("c").Where(c => c.ParentId == x.Id).Any(),
                                "叶")
                            .Else("枝")
                            .End()
                    })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList();

                Assert.Equal(4, rows.Count);

                Assert.Equal("ROOT-A", rows[0].Name);
                Assert.Equal("有子", rows[0].HasChild);
                Assert.Equal("枝", rows[0].NoChild);

                Assert.Equal("CHILD-A1", rows[1].Name);
                Assert.Equal("有子", rows[1].HasChild);
                Assert.Equal("枝", rows[1].NoChild);

                Assert.Equal("CHILD-A2", rows[2].Name);
                Assert.Equal("无子", rows[2].HasChild);
                Assert.Equal("叶", rows[2].NoChild);

                Assert.Equal("LEAF-A11", rows[3].Name);
                Assert.Equal("无子", rows[3].HasChild);
                Assert.Equal("叶", rows[3].NoChild);
            }
        }

        // ─────────────────── ⑫ 递归 CTE：边界用去重 UNION（V41 · R2 的真库对照） ───────────────────

        [Fact]
        public void 递归CTE_边界用去重UNION_真库执行_结果正确()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // V41 · R2 白名单：SQLite 允许**去重 UNION** 作递归边界
                //（官方原文「separated … by the UNION or UNION ALL operators」）——
                // 故这里构建期**不抛**，且真库必须跑得出正确结果。
                // 对照面：SS / Oracle 写同样的去重 UNION 会在构建期抛「CTE 递归边界算子」。
                //
                // ★ 这条是 R2 的「不抛那半边」的真库实证 —— 守卫若把 UNION 一刀切禁掉，
                //   本用例在构建期就抛了，真库永远跑不到。
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                ctes["CTE_TREE"].Union(
                    db.From<MaterialRow, TreeRow>(db["c"], ctes["CTE_TREE", "p"])
                        .Where<MaterialRow, TreeRow>((c, p) => c.ParentId == p.Id)
                        .Where<MaterialRow, TreeRow>((c, p) => p.Depth < 10)
                        .Select<MaterialRow, TreeRow, TreeRow>((c, p) => new TreeRow
                        {
                            Id = c.Id,
                            Name = c.Name,
                            Depth = p.Depth + 1
                        }));

                List<TreeRow> rows = db.From<TreeRow>(ctes["CTE_TREE", "t"])
                    .Select<TreeRow, TreeRow>(t => new TreeRow
                    {
                        Id = t.Id,
                        Name = t.Name,
                        Depth = t.Depth
                    })
                    .OrderBy<TreeRow>(t => new object[] { t.Depth })
                    .ToList();

                // 本树每行 (Id, Name, Depth) 都唯一 ⇒ 去重不改变行集，仍是 4 行。
                // 要害在于：这条 SQL 被数据库**接受**了 —— 而 UNION ALL 版也一并跑通。
                Assert.Equal(4, rows.Count);
                Assert.Equal("ROOT-A", rows[0].Name);
                Assert.Equal(1, rows[0].Depth);
                Assert.Equal("LEAF-A11", rows[3].Name);
                Assert.Equal(3, rows[3].Depth);
            }
        }

        // ─────────────────── ⑬ 递归 CTE：多个递归成员（V43 · R4 的真库对照） ───────────────────

        /// <summary>
        /// V43 · R4 + V44 端到端：SQLite 官方允许<b>多个递归成员</b>（原文「more than one of each is allowed」；
        /// 复合 recursive-select 自 <b>3.34.0</b> 起支持），且 3 体 CTE 现在能<b>端到端</b>跑通。
        /// <para>
        /// ★ 这是 R4「<b>不抛那半边</b>」的真库依据。对照面：PG / Oracle 写同样的两个递归成员
        /// 会在构建期抛「CTE 递归成员个数」。
        /// </para>
        /// <para>
        /// ★★ V44 修掉了原来的<b>缺陷 A</b>：CTE 体是<b>左倾</b>组装（<c>CteBody.ToCteNode</c> 的
        /// <c>((b1 OP b2) OP b3)</c>），旧判据给任何嵌套操作数一律加括号 ⇒ 3 体渲染成
        /// <c>AS ((a UNION ALL b) UNION ALL c)</c>，SQLite 当场报 <c>near "(": syntax error</c>。
        /// 新判据「左侧恒可平铺」（左结合把分组固定在最左）⇒ <c>AS (a UNION ALL b UNION ALL c)</c>。
        /// 故本用例由「两步式（本库证明构建期 + 原生 SQL 证明方言事实）」<b>改回端到端</b>。
        /// </para>
        /// <para>
        /// <b>形态刻意做成「两个成员缺一不可」</b>，否则无法证明第二个成员真的被执行了：
        /// <list type="bullet">
        /// <item>成员 1：<c>p.Depth &lt; 2</c> ⇒ 只展开根的直接子节点；</item>
        /// <item>成员 2：<c>p.Depth &gt;= 2</c> ⇒ 只从第 2 层继续往下。</item>
        /// </list>
        /// 缺成员 1 ⇒ 只剩 1 行（根）；缺成员 2 ⇒ 只剩 3 行（根 + 两子）⇒
        /// <b>只有两条都生效才得到 4 行</b>。
        /// </para>
        /// </summary>
        [Fact]
        public void 递归CTE_多个递归成员_真库接受()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                // 递归成员 1 —— 只展开第 1 层。
                ctes["CTE_TREE"].UnionAll(
                    db.From<MaterialRow, TreeRow>(db["c"], ctes["CTE_TREE", "p"])
                        .Where<MaterialRow, TreeRow>((c, p) => c.ParentId == p.Id)
                        .Where<MaterialRow, TreeRow>((c, p) => p.Depth < 2)
                        .Select<MaterialRow, TreeRow, TreeRow>((c, p) => new TreeRow
                        {
                            Id = c.Id,
                            Name = c.Name,
                            Depth = p.Depth + 1
                        }));

                // 递归成员 2 —— 只从第 2 层继续往下。
                ctes["CTE_TREE"].UnionAll(
                    db.From<MaterialRow, TreeRow>(db["c"], ctes["CTE_TREE", "p"])
                        .Where<MaterialRow, TreeRow>((c, p) => c.ParentId == p.Id)
                        .Where<MaterialRow, TreeRow>((c, p) => p.Depth >= 2)
                        .Select<MaterialRow, TreeRow, TreeRow>((c, p) => new TreeRow
                        {
                            Id = c.Id,
                            Name = c.Name,
                            Depth = p.Depth + 1
                        }));

                Assert.Equal(3, ctes["CTE_TREE"].Parts.Count);

                // ★ 端到端：本库渲染的串直接交给 SQLite（V44 修复后不再需要绕原生 SQL）。
                IProjection<TreeRow> query = db.From<TreeRow>(ctes["CTE_TREE", "t"])
                    .Select<TreeRow, TreeRow>(t => new TreeRow
                    {
                        Id = t.Id,
                        Name = t.Name,
                        Depth = t.Depth
                    })
                    .OrderBy<TreeRow>(t => new object[] { t.Depth });

                // 3 体左倾链 ⇒ 左侧平铺、右侧是叶子 ⇒ 全裸（不再有 AS ((…)) 的非法嵌套）。
                Assert.DoesNotContain("AS ((", query.ToRendered().Sql);

                List<TreeRow> rows = query.ToList();

                // 根(1) + 2 子(2) + 1 孙(3) = 4 行 —— 两个递归成员都必须生效才拿得到。
                Assert.Equal(4, rows.Count);
                Assert.Equal(1, rows[0].Depth);
                Assert.Equal("ROOT-A", rows[0].Name);
                Assert.Equal(3, rows[3].Depth);
                Assert.Equal("LEAF-A11", rows[3].Name);
            }
        }

        // ─────────────────── ⑭ 集合运算：多 select 并集（V44 的真库对照） ───────────────────

        /// <summary>
        /// V44：多 select 并集（复合 op 复合）在 SQLite 上端到端跑通。
        /// <para>
        /// ★ 形态事实：<c>IProjection.XXX(IProjection)</c> 与 <c>ISetQuery.XXX(ISetQuery)</c>
        /// 形参不同、不可混用 ⇒ API 只能构造「叶 op 叶」与「复合 op 复合」。这里取后者。
        /// </para>
        /// <para>
        /// 旧渲染：两侧都加括号 ⇒ <c>FROM ((a) UNION ALL (b)) UNION ALL ((c) UNION ALL (d))</c>
        /// ⇒ SQLite 语法错（文法里没有括号档）；新渲染：同族可结合 ⇒ 全平铺。
        /// </para>
        /// </summary>
        [Fact]
        public void V44_多select并集_端到端真库()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                var a = db.From<MaterialRow>("m1").Select<MaterialRow, TreeRow>(
                    r => new TreeRow { Id = r.Id, Name = r.Name, Depth = 1 });
                var b = db.From<MaterialRow>("m2").Select<MaterialRow, TreeRow>(
                    r => new TreeRow { Id = r.Id, Name = r.Name, Depth = 2 });
                var c = db.From<MaterialRow>("m3").Select<MaterialRow, TreeRow>(
                    r => new TreeRow { Id = r.Id, Name = r.Name, Depth = 3 });
                var d = db.From<MaterialRow>("m4").Select<MaterialRow, TreeRow>(
                    r => new TreeRow { Id = r.Id, Name = r.Name, Depth = 4 });

                var query = a.UnionAll(b).UnionAll(c.UnionAll(d));

                string sql = query.ToRendered().Sql;

                // 同族可结合 ⇒ 两侧全平铺（无嵌套括号）
                Assert.DoesNotContain(") UNION ALL ", sql);
                Assert.DoesNotContain("UNION ALL (", sql);

                List<TreeRow> rows = query.ToList();

                // 4 个 select × 4 行；UNION ALL 不去重。
                Assert.Equal(16, rows.Count);
            }
        }

        // ─────────────────── ⑮ 美化不改语义（V45 的真库等价锁） ───────────────────

        /// <summary>
        /// V45：<b>单行出口与美化出口的 SQL 必须语义等价</b> —— 用真库执行结果锁定。
        /// <para>
        /// 背景：括号形态由 <c>SqlFormatOptions.ReadableParentheses</c> 微调（默认开），
        /// 而单行出口（<c>ToRendered()</c>）恒传 <c>null</c> 配置、读不到该开关 ⇒
        /// 两条出口<b>故意</b>产出不同文本（都严格语义等价，只动括号、不动运算顺序）：
        /// ① OR 侧顶层是 AND：美化加括号 <c>(a AND b) OR (c AND d)</c>，单行不加；
        /// ② NOT 后接单条件比较：美化去括号 <c>NOT col &gt; @p0</c>，单行保留。
        /// </para>
        /// <para>
        /// 本用例把两条 SQL <b>分别喂给真库</b>，断言返回的<b>结果集逐行相同</b> ——
        /// 这是「美化不许把 SQL 搞成不能执行、也不许改语义」的可回归硬保证；
        /// 只断言字符串形态的测试抓不到这类问题。
        /// </para>
        /// </summary>
        [Fact]
        public void V45_美化不改语义_两条出口结果集逐行相同()
        {
            RenderedSql single;
            RenderedSql pretty;

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // (Id > 0 AND name = 'ROOT-A') OR (parent_id = 1 AND Id > 2)
                // ⇒ 命中 Id=1（ROOT-A）与 Id=3（CHILD-A2）⇒ 期望 {1, 3}
                single = db.From<MaterialRow>()
                    .Where(x => (x.Id > 0 && x.Name == "ROOT-A") || (x.ParentId == 1 && x.Id > 2))
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .ToRendered();
            }

            using (WaahDBLContext db = _fixture.CreatePrettyContext())
            {
                pretty = db.From<MaterialRow>()
                    .Where(x => (x.Id > 0 && x.Name == "ROOT-A") || (x.ParentId == 1 && x.Id > 2))
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .ToRenderedPretty();
            }

            // ① 两条出口的措辞确实不同 —— 单行 = 机械形态（零括号），美化 = 显式分组。
            string flatSingle = Flatten(single.Sql);
            string flatPretty = Flatten(pretty.Sql);

            Assert.DoesNotContain("(", flatSingle);
            Assert.Contains("(", flatPretty);

            // ② 参数清单完全一致（美化不产生、不吞掉任何参数）。
            Assert.Equal(single.Parameters.Count, pretty.Parameters.Count);

            // ③ 真库执行：两条 SQL 的结果集逐行相同，且确实是 {1, 3}。
            List<int> singleIds = ExecIds(single);
            List<int> prettyIds = ExecIds(pretty);

            Assert.Equal(new List<int> { 1, 3 }, singleIds);
            Assert.Equal(singleIds, prettyIds);
        }

        /// <summary>
        /// V45（第二靶）：<b>优先级强制括号区</b> —— 这里的括号是语义红线，不是可读性偏好。
        /// <para>
        /// <c>(a OR b) AND c</c> 里 OR 子树那层括号<b>删不得</b>：删掉后
        /// <c>a OR b AND c</c> 会被解析成 <c>a OR (b AND c)</c>（AND 优先级高于 OR），
        /// 结果集直接改变。本用例用真库结果锁死这一点。
        /// </para>
        /// <para>
        /// 与上一个用例的分工：那边锁「可读性微调区」（两条出口文本不同、结果必须相同）；
        /// 这边锁「红线区」—— 两条出口<b>压平后必须逐字符相同</b>（美化在此处只有排版差异）。
        /// </para>
        /// </summary>
        [Fact]
        public void V45_美化不改语义_优先级强制括号区_压平后完全一致()
        {
            RenderedSql single;
            RenderedSql pretty;

            // (name = 'ROOT-A' OR parent_id = 1) AND Id > 2
            // ⇒ 左半命中 {1,2,3}，再 AND Id>2 ⇒ 只剩 Id=3
            // ⇒ 若 OR 那层括号丢了，会变成 name='ROOT-A' OR (parent_id=1 AND Id>2) ⇒ {1,3}
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                single = db.From<MaterialRow>()
                    .Where(x => (x.Name == "ROOT-A" || x.ParentId == 1) && x.Id > 2)
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .ToRendered();
            }

            using (WaahDBLContext db = _fixture.CreatePrettyContext())
            {
                pretty = db.From<MaterialRow>()
                    .Where(x => (x.Name == "ROOT-A" || x.ParentId == 1) && x.Id > 2)
                    .Select(x => x).OrderBy<MaterialRow>(x => new object[] { x.Id })
                    .ToRenderedPretty();
            }

            // ① 该形态下两条出口只有排版差异：压平后逐字符相同（括号分毫不差）。
            Assert.Equal(Flatten(single.Sql), Flatten(pretty.Sql));

            // ② 真库执行：结果集相同，且确实是单行 {3}。
            List<int> singleIds = ExecIds(single);
            List<int> prettyIds = ExecIds(pretty);

            Assert.Equal(new List<int> { 3 }, singleIds);
            Assert.Equal(singleIds, prettyIds);
        }

        /// <summary>把多行 SQL 压成单行（换行→空格、连续空格归一），只用于文本形态断言。</summary>
        private static string Flatten(string sql)
        {
            string flat = sql.Replace("\r", " ").Replace("\n", " ");
            while (flat.Contains("  "))
            {
                flat = flat.Replace("  ", " ");
            }

            return flat;
        }

        /// <summary>
        /// 把一份渲染产物（SQL + 参数）交给真库执行，取第 1 列（Id）按行收集。
        /// <para>
        /// 手工喂是为了能执行<b>任意一条</b>渲染产物 —— 上下文自带的执行入口只会走单行出口。
        /// 参数名（<c>@p0</c>…）两条出口一致，故可直接复用同一份
        /// <see cref="ParameterSpec"/> 列表。
        /// </para>
        /// </summary>
        private List<int> ExecIds(RenderedSql rendered)
        {
            using (SqliteConnection connection = new SqliteConnection(_fixture.ConnectionString))
            {
                connection.Open();

                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = rendered.Sql;
                    for (int i = 0; i < rendered.Parameters.Count; i++)
                    {
                        ParameterSpec parameter = rendered.Parameters[i];
                        command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
                    }

                    List<int> ids = new List<int>();
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            ids.Add(reader.GetInt32(0));
                        }
                    }

                    return ids;
                }
            }
        }

        // ─────────────────── 共用锚点 ───────────────────

        /// <summary>锚点：顶层物料，投影成 CTE 的行类型。</summary>
        private static IProjection<TreeRow> Anchor(WaahDBLContext db)
        {
            return db.From<MaterialRow>(db["r"])
                .Where<MaterialRow>(r => r.ParentId == null)
                .Select<MaterialRow, TreeRow>(r => new TreeRow
                {
                    Id = r.Id,
                    Name = r.Name,
                    Depth = 1
                });
        }
    }
}
