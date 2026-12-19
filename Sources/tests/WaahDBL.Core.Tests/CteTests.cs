using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>CTE 测试用的物料实体（BOM 树，有父子关系）。</summary>
    [Table("t_material", Schema = "dbo")]
    public class MaterialProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }

        [Column(Name = "parent_id")]
        public int? ParentId { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }
    }

    /// <summary>BOM 树投影类型（递归 CTE 的固定投影）。</summary>
    public class BomTreeView
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int? ParentId { get; set; }
        public string Path { get; set; }
        public int Level { get; set; }
    }

    /// <summary>CTE 行类型：退款单号 + 金额（<b>故意不带 [Table]</b> —— CTE 行类型不该有表名）。</summary>
    public class CteRefundRow
    {
        public int OrderId { get; set; }
        public decimal Amount { get; set; }
    }

    /// <summary>CTE 行类型：退款单 Id（<b>故意不带 [Table]</b>）。</summary>
    public class CteRefundIdRow
    {
        public int Id { get; set; }
    }

    /// <summary>
    /// CTE 行类型：Id + Name + ParentId <b>三列</b>（P32 新增）。
    /// <para>
    /// 与 <see cref="BomTreeView"/>（5 属性）的差别<b>只在列数</b>。P32 的锚点列集守卫要求
    /// 「锚点暴露的列名<b>恰好等于</b>行类型的列名」，于是「故意少给几列」的用例必须换一个
    /// <b>真正的三列行类型</b> —— 否则连锚点都装不进去（先撞「CTE 锚点列集」），
    /// 就再也测不到「体之间列对齐」这条防线了。
    /// </para>
    /// </summary>
    public class CteThreeColRow
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int? ParentId { get; set; }
    }

    /// <summary>
    /// <summary>
    /// CTE 行类型：属性名与数据库列名<b>故意不同</b>（P32 结论固化用）。
    /// <para>
    /// CTE 消费端的列名走 <c>TableInfo.ForProjection</c> ⇒ 恒为<b>属性名</b>，
    /// <c>[Column(Name = …)]</c> 不参与（<c>TableSlotResolver</c> 对 CTE 表位不读特性）。
    /// 所以锚点列集守卫也必须按<b>属性名</b>比对，两边才同源 —— 本类型就是那条结论的回归钉子。
    /// </para>
    /// </summary>
    public class CteAttrNamedRow
    {
        [Column(Name = "ORDER_ID")]
        public int OrderId { get; set; }

        [Column(Name = "TOTAL_AMOUNT")]
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// CTE 渲染测试（主计划 §4.7）：普通 CTE + 递归 CTE。<b>V32 三段式</b>写法。
    /// <para>
    /// 三件套（逐字对应 SQL 的 <c>WITH 名 AS (体1 UNION ALL 体2 …)</c>）：
    /// <list type="number">
    /// <item><b>声明</b> <c>CteSet&lt;行类型&gt; ctes = db.Ctes&lt;行类型&gt;("名")</c>
    ///   —— 泛型实参按<b>位置</b>给每个名字的行类型；</item>
    /// <item><b>装载</b> <c>ctes["名"].Body = 锚点</c> → <c>ctes["名"].UnionAll(成员)</c>；</item>
    /// <item><b>消费</b> <c>db.From&lt;行类型&gt;(ctes["名", "别名"])</c> —— 定义区随表位带入。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ⚠️ <b>顺序要紧</b>：声明必须先于装载（否则拿不到 <c>ctes["名"]</c>）。递归 CTE 的自引用
    /// 正因为如此才写得出来 —— 集合先存在，<c>ctes[本名, 别名]</c> 就在成员体里可用。
    /// </para>
    /// <para>
    /// ⚠️ <b>递归成员怎么写 JOIN</b>：单表链上没有「JOIN 一个表位」的入口。接入 CTE 表位要用
    /// <b>多表表池 + ON 谓词</b>：<c>db.From&lt;T1, T2&gt;(db["c"], ctes[本名, "t"]).InnerJoin&lt;T1, T2&gt;((c, t) =&gt; …)</c>。
    /// 只用 <c>From&lt;T1, T2&gt; + Where</c> 会渲染成<b>逗号形态</b>（FROM a, b WHERE …），
    /// 与 <c>INNER JOIN … ON</c> 不是同一条 SQL —— 想保留 JOIN 形状就必须显式调 <c>InnerJoin</c>。
    /// </para>
    /// </summary>
    public class CteTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 普通CTE_后置过滤_渲染WITH()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRefundRow> ctes = db.Ctes<CteRefundRow>("big_refunds");
                ctes["big_refunds"].Body = db.From<RefundProbe>(db["r"])
                    .Where<RefundProbe>(r => r.Amount > 1000m)
                    .Select<RefundProbe, CteRefundRow>(r => new CteRefundRow
                    {
                        OrderId = r.OrderId,
                        Amount = r.Amount
                    });

                string sql = db.From<CteRefundRow>(ctes["big_refunds", "b"])
                    .Where<CteRefundRow>(x => x.Amount > 2000m)
                    .ToRendered().Sql;

                Assert.Contains("WITH \"big_refunds\" AS (", sql);

                // ★ D1 修复点：FROM 后面是 **CTE 名 + 表位别名**，不是行类型的类名。
                Assert.Contains("FROM \"big_refunds\" AS \"b\"", sql);
                Assert.DoesNotContain("CteRefundRow", sql);
                Assert.Contains("WHERE \"b\".\"Amount\" > @p1", sql);
            }
        }

        [Fact]
        public void 普通CTE_多个体_UnionAll按书写顺序堆叠()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 体是**扁平算子链**：装载锚点之后可任意次追加算子，
                // 逐字对应 SQL 里的算子个数（U1：所以「多个 UNION ALL」写得出来）。
                CteSet<CteRefundIdRow> ctes = db.Ctes<CteRefundIdRow>("refund_ids");
                ctes["refund_ids"].Body = db.From<RefundProbe>(db["r"])
                    .Select<RefundProbe, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id });

                ctes["refund_ids"].UnionAll(db.From<RefundProbe>(db["r2"])
                    .Select<RefundProbe, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id }));

                CteBody body = ctes["refund_ids"];
                Assert.Equal(2, body.Parts.Count);
                Assert.Single(body.Ops);

                string sql = db.From<CteRefundIdRow>(ctes["refund_ids", "x"]).ToRendered().Sql;

                Assert.Contains("WITH \"refund_ids\" AS (", sql);
                Assert.Contains("UNION ALL", sql);
            }
        }

        [Fact]
        public void 递归CTE_BOM树_渲染RecursiveUnionAll()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<BomTreeView> ctes = db.Ctes<BomTreeView>("bom_tree");
                ctes["bom_tree"].Body = db.From<MaterialProbe>(db["m"])
                    .Where<MaterialProbe>(m => m.ParentId == null)
                    .Select<MaterialProbe, BomTreeView>(m => new BomTreeView
                    {
                        Id = m.Id,
                        Name = m.Name,
                        ParentId = m.ParentId,
                        Path = m.Name,
                        Level = 1
                    });

                // 自引用用**本集合的表位** ctes[本CTE名, 别名] —— 无 prev 形参、无 CteRecursive，
                // 「体里引用了自己的名字」即判定为递归（V29 R5）。
                ctes["bom_tree"].UnionAll(
                    db.From<MaterialProbe, BomTreeView>(db["c"], ctes["bom_tree", "t"])
                        .InnerJoin<MaterialProbe, BomTreeView>((c, t) => c.ParentId == t.Id)
                        .Where<MaterialProbe, BomTreeView>((c, t) => t.Level < 10)
                        .Select<MaterialProbe, BomTreeView, BomTreeView>((c, t) => new BomTreeView
                        {
                            Id = c.Id,
                            Name = c.Name,
                            ParentId = c.ParentId,
                            Path = t.Path + " / " + c.Name,
                            Level = t.Level + 1
                        }));

                Assert.True(ctes["bom_tree"].IsRecursive);

                string sql = db.From<BomTreeView>(ctes["bom_tree", "x"])
                    .Where<BomTreeView>(b => b.Level <= 5)
                    .ToRendered().Sql;

                // ① 结构：CTE 定义只允许出现一次。递归 CTE 若把定义重复渲染进
                //    UNION ALL 右侧，会出现嵌套的第二个 WITH RECURSIVE —— 必须用计数锁死。
                Assert.Equal(1, CountOccurrences(sql, "WITH RECURSIVE"));

                // ② 自引用：recursive 部分 JOIN bom_tree t（只允许出现一次）。
                //    ★ 这里同时钉住「JOIN 右表的 CTE 表位不得退化成行类型的类名」
                //      （P3 补的 BuildJoinTarget CTE 分支：修前会渲染成 "BomTreeView"）。
                Assert.Equal(1, CountOccurrences(sql, "INNER JOIN \"bom_tree\" AS \"t\""));

                // ③ Golden：完整 SQL 逐字比对。局部 Assert.Contains 会放过"结构对了但内容错了"的产物。
                Assert.Equal(
                    "WITH RECURSIVE \"bom_tree\" AS ("
                    + "SELECT \"m\".\"Id\", \"m\".\"name\" AS \"Name\", \"m\".\"parent_id\" AS \"ParentId\","
                    + " \"m\".\"name\" AS \"Path\", @p0 AS \"Level\""
                    + " FROM \"dbo\".\"t_material\" AS \"m\" WHERE \"m\".\"parent_id\" IS NULL"
                    + " UNION ALL "
                    + "SELECT \"c\".\"Id\", \"c\".\"name\" AS \"Name\", \"c\".\"parent_id\" AS \"ParentId\","
                    // ★ 字符串拼接译成 CONCAT（V81）：SQL 的 `+` 是数值加法，只有 SQL Server
                    //   恰好也当拼接 —— 直译会让 4/5 库报错或静默算 0。
                    //   同一行右侧的 `"t"."Level" + @p2` 是数值加法，必须保持 `+`：
                    //   这一条同时钉住「两种 + 被正确分流」。
                    + " CONCAT(CONCAT(\"t\".\"Path\", @p1), \"c\".\"name\") AS \"Path\","
                    + " \"t\".\"Level\" + @p2 AS \"Level\""
                    + " FROM \"dbo\".\"t_material\" AS \"c\""
                    + " INNER JOIN \"bom_tree\" AS \"t\" ON \"c\".\"parent_id\" = \"t\".\"Id\""
                    + " WHERE \"t\".\"Level\" < @p3"
                    + ") SELECT"
                    // 外层：表位别名 x，默认投影 = 行类型的全部列
                    + " \"x\".\"Id\", \"x\".\"Name\", \"x\".\"ParentId\", \"x\".\"Path\", \"x\".\"Level\""
                    + " FROM \"bom_tree\" AS \"x\" WHERE \"x\".\"Level\" <= @p4",
                    sql);
            }
        }

        [Fact]
        public void 递归CTE_字符串拼接_常量为参数而两侧都是列引用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 锁 `t.Path + " / " + c.Name` 的翻译形态。`+` 左结合，表达式树是
                // `(t.Path + " / ") + c.Name`，两侧操作数都必须落在列引用上。
                //
                // ⚠️ 注意区分两种引号：`"c"."name"` 里的双引号是【标识符引号】
                // （TestDialect 的 QuoteIdentifier），它是**列引用**；
                // 真正的字符串字面量会形如 `'c.name'`（单引号）或参数化。
                // 不要误把前者读成后者。
                CteSet<BomTreeView> ctes = db.Ctes<BomTreeView>("bom");
                ctes["bom"].Body = db.From<MaterialProbe>(db["m"])
                    .Where<MaterialProbe>(m => m.ParentId == null)
                    .Select<MaterialProbe, BomTreeView>(m => new BomTreeView
                    {
                        Id = m.Id, Name = m.Name, ParentId = m.ParentId,
                        Path = m.Name, Level = 1
                    });

                ctes["bom"].UnionAll(
                    db.From<MaterialProbe, BomTreeView>(db["c"], ctes["bom", "t"])
                        .InnerJoin<MaterialProbe, BomTreeView>((c, t) => c.ParentId == t.Id)
                        .Select<MaterialProbe, BomTreeView, BomTreeView>((c, t) => new BomTreeView
                        {
                            Id = c.Id, Name = c.Name, ParentId = c.ParentId,
                            Path = t.Path + " / " + c.Name, Level = t.Level + 1
                        }));

                string sql = db.From<BomTreeView>(ctes["bom", "x"]).ToRendered().Sql;

                // ① 常量 `" / "` 走参数（账本 P10：常量一律参数化），
                //    且拼接被译成 CONCAT（V81：SQL 的 `+` 是数值加法）。
                Assert.Contains("CONCAT(CONCAT(\"t\".\"Path\", @p1), \"c\".\"name\")", sql);

                // ② 两侧操作数都是带别名的列引用 —— 不能被降级成字符串字面量。
                Assert.DoesNotContain("'c.name'", sql);
                Assert.DoesNotContain("c.name", sql);
            }
        }

        [Fact]
        public void 字符串拼接_列常量列_三操作数形态()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 与 CTE 无关的隔离用例：把 `列 + 常量 + 列` 的翻译形态钉死。
                // 这里刻意不用 CTE，避免 CTE 的其它问题干扰对本形态的判断。
                // ★ V81 起 `+` 拼接译成 CONCAT（左结合 ⇒ 自然嵌套两层）；
                //   常量仍参数化，两侧仍是列引用。
                string sql = db.From<MaterialProbe>("c")
                    .Where(c => c.ParentId != null)
                    .Select(c => new { A = c.Name + " / " + c.Name })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT CONCAT(CONCAT(\"c\".\"name\", @p0), \"c\".\"name\") AS \"A\""
                    + " FROM \"dbo\".\"t_material\" AS \"c\" WHERE \"c\".\"parent_id\" IS NOT NULL",
                    sql);
            }
        }

        [Fact]
        public void 递归CTE_成员列错位_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // G2（V29 §13 / V27 P0-b）：行类型一致性编译器已经管了（每个算子都收
                // IProjection<T>，不同型 = CS1503），但**列顺序**编译器管不了 ——
                // 列顺序 = 对象初始化器的书写顺序（实测），换成别的顺序仍是合法的 T，
                // 产出的却是错位 SQL。只有构建期逐位比对拦得住。
                CteSet<BomTreeView> ctes = db.Ctes<BomTreeView>("bom_tree");
                ctes["bom_tree"].Body = db.From<MaterialProbe>(db["m"])
                    .Select<MaterialProbe, BomTreeView>(m => new BomTreeView
                    {
                        Id = m.Id,
                        Name = m.Name,
                        ParentId = m.ParentId,
                        Path = m.Name,
                        Level = 1
                    });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["bom_tree"].UnionAll(
                        db.From<MaterialProbe, BomTreeView>(db["c"], ctes["bom_tree", "t"])
                            .InnerJoin<MaterialProbe, BomTreeView>((c, t) => c.ParentId == t.Id)
                            // 同样的 5 列，只把 Path 提到 Name 前面 —— 静默错位的典型形态。
                            .Select<MaterialProbe, BomTreeView, BomTreeView>((c, t) => new BomTreeView
                            {
                                Id = c.Id,
                                Path = t.Path + " / " + c.Name,
                                Name = c.Name,
                                ParentId = c.ParentId,
                                Level = t.Level + 1
                            }));
                });

                Assert.Equal("CTE 列对齐", ex.Feature);
                Assert.Contains("第 2 列", ex.Message);
                Assert.Contains("首个体是 Name", ex.Message);
                Assert.Contains("第 2 个体是 Path", ex.Message);

                // 守卫在构建期抛 ⇒ 链没被改动（那个体根本没进链）。
                Assert.Single(ctes["bom_tree"].Parts);
            }
        }

        [Fact]
        public void 集合体_列数不等_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 列数不等是各库宽容度最不一致的一种：有的直接报错，有的拿 NULL 补齐后
                // 继续跑 —— 后者不报错、不告警，是纯粹的静默错，构建期拦下。
                // 顺带证明守卫**不在「递归」这条路上**，而在所有体入链的地方
                // （CteBody.Combine）：这个用例完全非递归。
                CteSet<CteRefundRow> ctes = db.Ctes<CteRefundRow>("refunds");
                ctes["refunds"].Body = db.From<RefundProbe>(db["r"])
                    .Select<RefundProbe, CteRefundRow>(r => new CteRefundRow
                    {
                        OrderId = r.OrderId,
                        Amount = r.Amount
                    });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["refunds"].UnionAll(
                        db.From<RefundProbe>(db["r2"])
                            .Select<RefundProbe, CteRefundRow>(r => new CteRefundRow
                            {
                                OrderId = r.OrderId
                            }));
                });

                Assert.Equal("CTE 列对齐", ex.Feature);
                Assert.Contains("\"refunds\"", ex.Message);
                Assert.Contains("首个体 2 列", ex.Message);
                Assert.Contains("第 2 个体 1 列", ex.Message);
            }
        }

        [Fact]
        public void 集合体_链上第三段错位_报出正确序号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 体是扁平链（Parts 扁平、Ops 少 1）。比对基准是**首个体**（锚点），
                // 不是上一段：SQL 的集合链左结合、结果列名取左侧，所以「逐段与首体一致
                // ⇔ 全体一致」。第三段错位必须报「第 3 个体」。
                //
                // ⚠️ 行类型用 CteThreeColRow（3 列），**不能**用 BomTreeView（5 列）：
                // P32 的锚点列集守卫会先发现「锚点只给 3 列 ≠ 行类型 5 列」并抛，
                // 本用例就测不到「体之间列对齐」这条防线了。两条防线各测各的。
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = db.From<MaterialProbe>(db["m"])
                    .Select<MaterialProbe, CteThreeColRow>(m => new CteThreeColRow
                    {
                        Id = m.Id,
                        Name = m.Name,
                        ParentId = m.ParentId
                    });

                // 第二段同序 → 通过（链长 2）。
                ctes["tree"].UnionAll(db.From<MaterialProbe>(db["c1"])
                    .Select<MaterialProbe, CteThreeColRow>(c => new CteThreeColRow
                    {
                        Id = c.Id,
                        Name = c.Name,
                        ParentId = c.ParentId
                    }));

                Assert.Equal(2, ctes["tree"].Parts.Count);
                Assert.Single(ctes["tree"].Ops);

                // 第三段只有 2 列 → 抛，且序号要说成「第 3 个」。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(db.From<MaterialProbe>(db["c2"])
                        .Select<MaterialProbe, CteThreeColRow>(c => new CteThreeColRow
                        {
                            Id = c.Id,
                            Name = c.Name
                        }));
                });

                Assert.Equal("CTE 列对齐", ex.Feature);
                Assert.Contains("第 3 个体 2 列", ex.Message);
                Assert.Contains("首个体 3 列", ex.Message);
                Assert.Contains("1=Id, 2=Name, 3=ParentId", ex.Message);
            }
        }

        [Fact]
        public void 锚点列集_少于行类型成员_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // P32（G3 收口）：**锚点暴露的列名必须恰好等于行类型暴露的列名**。
                //
                // 修前 CteBody 只有两道校验：RequireColumnAlignment（体**之间**逐位对齐，
                // 且**跳过锚点**）与 RequireRowType（只比**类型身份**）。**没有任何地方看
                // 「锚点暴露了几列」**。于是 P31「读法 B」（`new 具名实体 { A = x }` 只按
                // lambda 赋值、没写的成员不补列）一落地，下面这种写法就能一路合法地构造出来：
                // 行类型 5 列、锚点只给 3 列。而消费端的默认投影是「行类型的每一列一个列引用」，
                // 它会去找 x.Path / x.Level —— CTE 里根本没有这两列。
                // 错被留给了数据库（invalid column name），正是「构建期否决、不静默降级」要消掉的东西。
                CteSet<BomTreeView> ctes = db.Ctes<BomTreeView>("tree");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].Body = db.From<MaterialProbe>(db["m"])
                        .Select<MaterialProbe, BomTreeView>(m => new BomTreeView
                        {
                            Id = m.Id,
                            Name = m.Name,
                            ParentId = m.ParentId
                            // 少了 Path / Level —— 而行类型是 5 列。
                        });
                });

                Assert.Equal("CTE 锚点列集", ex.Feature);
                Assert.Contains("\"tree\"", ex.Message);
                Assert.Contains("BomTreeView", ex.Message);
                Assert.Contains("行类型暴露 5 列", ex.Message);
                Assert.Contains("锚点暴露 3 列（1=Id, 2=Name, 3=ParentId）", ex.Message);
                Assert.Contains("锚点缺少 2 列", ex.Message);

                // 守卫在构建期抛 ⇒ 锚点根本没进链（连 _loaded 都还是 false）。
                Assert.Empty(ctes["tree"].Parts);
            }
        }

        [Fact]
        public void 锚点列集_成员书写顺序不同_放行且消费端按名引用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 守卫**按名比、不按序** —— SQL 里没有「CTE 列序 = 行类型属性序」这条要求，
                // 消费端也是按列名引用（x.OrderId）。强求顺序会拦掉一批本来正确的写法。
                // 本用例同时充当「齐备 ⇒ 放行」的正对照，防止守卫误伤。
                CteSet<CteRefundRow> ctes = db.Ctes<CteRefundRow>("refunds");
                ctes["refunds"].Body = db.From<RefundProbe>(db["r"])
                    .Select<RefundProbe, CteRefundRow>(r => new CteRefundRow
                    {
                        Amount = r.Amount,      // 故意倒过来写：先 Amount 再 OrderId
                        OrderId = r.OrderId
                    });

                Assert.Single(ctes["refunds"].Parts);

                string sql = db.From<CteRefundRow>(ctes["refunds", "x"]).ToRendered().Sql;

                // 定义体按**书写顺序**产列（Amount 在前）……
                Assert.Contains(
                    "SELECT \"r\".\"amount\" AS \"Amount\", \"r\".\"order_id\" AS \"OrderId\"", sql);

                // ……消费端按**行类型的属性序**引用（OrderId 在前）—— 两边靠列名对齐，不靠列序。
                Assert.Contains(
                    "SELECT \"x\".\"OrderId\", \"x\".\"Amount\" FROM \"refunds\" AS \"x\"", sql);
            }
        }

        [Fact]
        public void 锚点列集_行类型带列名特性_仍按属性名比对()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // P32 实证（推翻了此前「CTE 体列名 ≠ 消费端列名、带 [Column(Name=…)] 必失配」的判断）：
                // CTE 消费端的列名走 TableInfo.ForProjection ⇒ 恒为**属性名**，
                // [Column(Name = …)] 不参与（TableSlotResolver 对 CTE 表位不读特性）。
                // 所以锚点列集守卫也必须按属性名比对，两边才同源：
                // 若守卫去比 ORDER_ID / TOTAL_AMOUNT，这条本来正确的 CTE 会被误杀。
                CteSet<CteAttrNamedRow> ctes = db.Ctes<CteAttrNamedRow>("refunds");
                ctes["refunds"].Body = db.From<RefundProbe>(db["r"])
                    .Select<RefundProbe, CteAttrNamedRow>(r => new CteAttrNamedRow
                    {
                        OrderId = r.OrderId,
                        Amount = r.Amount
                    });

                Assert.Single(ctes["refunds"].Parts);

                string sql = db.From<CteAttrNamedRow>(ctes["refunds", "x"]).ToRendered().Sql;

                // 定义体的列别名 = 属性名（不是特性里的 ORDER_ID / TOTAL_AMOUNT）。
                Assert.Contains("AS \"OrderId\"", sql);
                Assert.Contains("AS \"Amount\"", sql);

                // 消费端同样按属性名引用。
                Assert.Contains("\"x\".\"OrderId\"", sql);
                Assert.Contains("\"x\".\"Amount\"", sql);

                Assert.DoesNotContain("ORDER_ID", sql);
                Assert.DoesNotContain("TOTAL_AMOUNT", sql);
            }
        }

        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while (true)
            {
                index = text.IndexOf(token, index, StringComparison.Ordinal);
                if (index < 0)
                {
                    return count;
                }

                count++;
                index += token.Length;
            }
        }
    }
}
