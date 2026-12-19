using System;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// V29 表位统一：<b>CTE = 表位的一种</b>；V32 三段式（声明 / 装载 / 消费）。
    /// <para>
    /// 与 <see cref="CteTests"/> 的分工：那边钉<b>渲染细节</b>（逐字金样、UNION ALL 结构、
    /// 拼接参数化），这边钉<b>表位 API 与守卫</b>（两入口等价、三态守卫、幂等与重名）。
    /// </para>
    /// </summary>
    public class CteTableSlotTests
    {
        /// <summary>物理表（有 [Table]）。</summary>
        [Table("t_material", Schema = "dbo")]
        public class MaterialRow
        {
            [Column(IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name", Length = 50)]
            public string Name { get; set; }

            [Column(Name = "parent_id")]
            public int? ParentId { get; set; }
        }

        /// <summary>
        /// CTE 的行类型（<b>故意不带 [Table]</b>）—— 这正是「表位必须能承载 CTE 名」的原因：
        /// 没有 CTE 名时，库只能拿类名兜底当表名。
        /// </summary>
        public class TreeRow
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public int Depth { get; set; }
        }

        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>锚点：顶层物料。</summary>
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

        [Fact]
        public void 表位_CTE作主表_渲染CTE名而非类名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                string sql = db.From<TreeRow>(ctes["CTE_TREE", "t"])
                    .Where<TreeRow>(t => t.Depth > 1)
                    .Select<TreeRow, TreeRow>(t => new TreeRow { Id = t.Id, Name = t.Name, Depth = t.Depth })
                    .ToRendered().Sql;

                Assert.Contains("WITH \"CTE_TREE\" AS (", sql);

                // ★ D1 修复点：FROM 后面是 CTE 名，**不是**类名（旧路径会渲染成 "TreeRow"）。
                Assert.Contains("FROM \"CTE_TREE\" AS \"t\"", sql);
                Assert.DoesNotContain("TreeRow", sql);
                Assert.Contains("\"Depth\" > @p1", sql);
            }
        }

        [Fact]
        public void 表位_定义区随表位带入_无需链上Ctes()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 只给表位带定义区，全程不写任何「显式挂 WITH」的调用。
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                string sql = db.From<TreeRow>(ctes["CTE_TREE", "t"])
                    .Select<TreeRow, TreeRow>(t => new TreeRow { Id = t.Id, Name = t.Name, Depth = t.Depth })
                    .ToRendered().Sql;

                Assert.Contains("WITH \"CTE_TREE\" AS (", sql);
                Assert.Contains("FROM \"CTE_TREE\" AS \"t\"", sql);
            }
        }

        [Fact]
        public void 表位_物理表位与字符串形态等价()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string bySlot = db.From<MaterialRow>(db["m"])
                    .Where<MaterialRow>(m => m.Id > 0)
                    .Select<MaterialRow, MaterialRow>(m => new MaterialRow { Id = m.Id, Name = m.Name })
                    .ToRendered().Sql;

                string byString = db.From<MaterialRow>("m")
                    .Where<MaterialRow>(m => m.Id > 0)
                    .Select<MaterialRow, MaterialRow>(m => new MaterialRow { Id = m.Id, Name = m.Name })
                    .ToRendered().Sql;

                Assert.Equal(byString, bySlot);
                Assert.Contains("FROM \"dbo\".\"t_material\" AS \"m\"", bySlot);
            }
        }

        [Fact]
        public void 递归_自引用检测_体里引用自己名字即为递归()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);
                Assert.False(ctes["CTE_TREE"].IsRecursive);

                // 自引用：定义体里用本集合的表位引用本 CTE 自己的名字（无 prev、无 CteRecursive）。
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

                CteBody body = ctes["CTE_TREE"];
                Assert.True(body.IsRecursive);
                Assert.Equal(2, body.Parts.Count);
                Assert.Single(body.Ops);
                Assert.Equal(SetOperation.UnionAll, body.Ops[0]);
            }
        }

        [Fact]
        public void 递归_渲染UNIONALL且FROM含自引用CTE名()
        {
            using (WaahDBLContext db = CreateContext())
            {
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

                string sql = db.From<TreeRow>(ctes["CTE_TREE", "t"])
                    .Select<TreeRow, TreeRow>(t => new TreeRow { Id = t.Id, Name = t.Name, Depth = t.Depth })
                    .ToRendered().Sql;

                // ★ 自引用 → 判定为递归 → 渲染器必须补 RECURSIVE（PG / MySQL / SQLite 写法）。
                Assert.Contains("WITH RECURSIVE \"CTE_TREE\" AS (", sql);
                Assert.Contains("UNION ALL", sql);
                Assert.Contains("\"CTE_TREE\" AS \"p\"", sql);   // 自引用：CTE 名出现在定义体内部
            }
        }

        [Fact]
        public void 守卫_已声明但未装载_渲染前抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // V32：表位只有一个入口（ctes[名, 别名]），**永远**携带定义区 ——
                // 但定义区里「已声明、未装载」的槽<b>不是定义</b>（见 CollectDeclaredNodes
                // 只收 IsLoaded 的槽），所以它进不了 WITH ⇒ 表位引用它 = 悬空引用。
                //
                // 抛点：渲染前守卫 RequireAllReferencesDefined（在 Render() 里，
                // 即 ToRendered()/ToList() 那一刻）—— 仍是构建期，不留给数据库。
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_MISSING");

                IProjection<TreeRow> query = db.From<TreeRow>(ctes["CTE_MISSING", "t"])
                    .Select<TreeRow, TreeRow>(t => new TreeRow { Id = t.Id, Name = t.Name, Depth = t.Depth });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { query.ToRendered(); });

                Assert.Contains("CTE_MISSING", ex.Message);
                Assert.Contains("没有它的定义", ex.Message);
            }
        }

        /// <summary>
        /// 守卫：<b>用户直接调 <c>ToCteNode()</c></b> 而槽还没装载 ⇒ 抛，措辞指向「装上锚点」。
        /// <para>
        /// <b>为什么必须单独钉一条</b>：<c>CollectDeclaredNodes</c> 只收 <c>IsLoaded</c> 的槽
        /// （否则「b 引用 a」写不出来），所以<b>内部路径</b>永远不会把未装载的槽送进
        /// <c>ToCteNode()</c> —— 上面那条 <see cref="守卫_已声明但未装载_渲染前抛"/> 走的是
        /// <c>RequireAllReferencesDefined</c> 的「悬空引用」路径，<b>摘掉</b> <c>ToCteNode</c>
        /// 里的这条守卫它照样绿。可 <c>ToCteNode()</c> 是 <b>public</b>，用户能直接调它
        /// —— 这条用例才是那道守卫的负向出口。
        /// </para>
        /// </summary>
        [Fact]
        public void 守卫_直接调ToCteNode而体未装载_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_RAW");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { ctes["CTE_RAW"].ToCteNode(); });

                Assert.Contains("CTE_RAW", ex.Message);
                Assert.Contains("还没有装载定义体", ex.Message);
                Assert.Contains("装上锚点", ex.Message);
            }
        }

        [Fact]
        public void 守卫_已装载后不再抛_且定义进WITH()
        {            using (WaahDBLContext db = CreateContext())
            {
                // 正对照：同一条链，装载之后必须放行 —— 守卫不能把「先声明后装载」误伤。
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_MISSING");
                ctes["CTE_MISSING"].Body = Anchor(db);

                string sql = db.From<TreeRow>(ctes["CTE_MISSING", "t"])
                    .Select<TreeRow, TreeRow>(t => new TreeRow { Id = t.Id, Name = t.Name, Depth = t.Depth })
                    .ToRendered().Sql;

                Assert.Contains("WITH \"CTE_MISSING\" AS (", sql);
                Assert.Contains("FROM \"CTE_MISSING\" AS \"t\"", sql);
            }
        }

        [Fact]
        public void 守卫_用带定义区的表位引用未声明的名字_渲染前抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 定义区里只有 CTE_TREE，表位却写成 CTE_TYPO —— 组装语句时
                // RequireAllReferencesDefined 扫出悬空引用（构建期，不留给数据库）。
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                IProjection<TreeRow> query = db.From<TreeRow>(ctes["CTE_TYPO", "t"])
                    .Select<TreeRow, TreeRow>(t => new TreeRow { Id = t.Id, Name = t.Name, Depth = t.Depth });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate { query.ToRendered(); });
                Assert.Contains("CTE_TYPO", ex.Message);
            }
        }

        [Fact]
        public void 守卫_无Table的类型当物理表位_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // TreeRow 是 CTE 行类型，没有 [Table] —— 当物理表位用必须拦下，
                // 否则 EntityMapper 会拿类名当表名，静默生成 FROM "TreeRow"。
                Assert.Throws<NotSupportedException>(delegate { db.From<TreeRow>(db["t"]); });
            }
        }

        [Fact]
        public void 守卫_CTE表位缺别名_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");

                // 别名不只是列限定用的简写 —— 它是「这是一个 CTE 表位」的唯一标记，缺了不行。
                Assert.Throws<ArgumentException>(delegate { TableSlot slot = ctes["CTE_TREE", ""]; });
            }
        }

        [Fact]
        public void 守卫_同名异体定义_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 同一个集合里给同一个名字装两次锚点 —— 第二次装载当场抛。
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { ctes["CTE_TREE"].Body = Anchor(db); });
                Assert.Contains("已经装载过定义了", ex.Message);
            }
        }

        [Fact]
        public void 守卫_一条语句里同名两集合_同名异体_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 两个集合各自声明同名 CTE_TREE、体不同 —— 消费时两个表位进同一条语句，
                // 第一个把它的定义挂进 WITH，第二个并入时按名撞上、体不同 ⇒ 构建期抛。
                //
                // ★ 这是 V32 修掉的一个**静默丢弃**：MergeInto 修前只比名字、不比体，
                //   后到的那份定义被悄悄扔掉，SQL 里只剩先到的那份 —— 铁律禁止的静默降级。
                CteSet<TreeRow> a = db.Ctes<TreeRow>("CTE_TREE");
                a["CTE_TREE"].Body = Anchor(db);

                CteSet<TreeRow> b = db.Ctes<TreeRow>("CTE_TREE");
                b["CTE_TREE"].Body = db.From<MaterialRow>(db["r2"])
                    .Where<MaterialRow>(r => r.ParentId == null)
                    .Select<MaterialRow, TreeRow>(r => new TreeRow
                    {
                        Id = r.Id,
                        Name = r.Name,
                        Depth = 2
                    });

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.From<TreeRow, TreeRow>(a["CTE_TREE", "x"], b["CTE_TREE", "y"]); });
                Assert.Contains("两种不同的定义体", ex.Message);
            }
        }

        [Fact]
        public void 守卫_一条语句里同名两集合_同体_幂等不抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 正对照：两个集合的同名定义**指向同一份体实例**（同一个 CteBody 的同一个
                // CteNode）时，必须幂等放行 —— 守卫只该拦「两种定义」，不该拦「同一份定义复用」。
                CteSet<TreeRow> a = db.Ctes<TreeRow>("CTE_TREE");
                a["CTE_TREE"].Body = Anchor(db);

                // 同一个 CteNode 实例：a 的定义被 b 用同名表位复用（b 只是搬运者）。
                string sql = db.From<TreeRow, TreeRow>(a["CTE_TREE", "x"], a["CTE_TREE", "y"])
                    .Where<TreeRow, TreeRow>((x, y) => x.Id == y.Id)
                    .Select<TreeRow, TreeRow, TreeRow>((x, y) => new TreeRow
                    {
                        Id = x.Id,
                        Name = y.Name,
                        Depth = x.Depth
                    })
                    .ToRendered().Sql;

                Assert.Equal(1, CountOccurrences(sql, "\"CTE_TREE\" AS ("));
            }
        }

        [Fact]
        public void 守卫_同一集合复用表位_幂等不抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<TreeRow> ctes = db.Ctes<TreeRow>("CTE_TREE");
                ctes["CTE_TREE"].Body = Anchor(db);

                // 同一个集合的两个表位（不同别名）指向同一个定义实例 → 幂等。
                Assert.Equal(1, ctes.Count);

                string sql = db.From<TreeRow, TreeRow>(ctes["CTE_TREE", "a"], ctes["CTE_TREE", "b"])
                    .Where<TreeRow, TreeRow>((a, b) => a.Id == b.Id)
                    .Select<TreeRow, TreeRow, TreeRow>((a, b) => new TreeRow
                    {
                        Id = a.Id,
                        Name = b.Name,
                        Depth = a.Depth
                    })
                    .ToRendered().Sql;

                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.Equal(1, CountOccurrences(sql, "\"CTE_TREE\" AS ("));
            }
        }

        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }

            return count;
        }
    }
}
