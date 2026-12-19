using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>V41 递归 CTE 形状守卫</b>（R1 / R2 / R3）—— 判据 = 「目标方言执行时会不会报错」。
    /// <para>
    /// 三条都是<b>五家一致</b>的硬规则（逐条原文引用见 <c>CteBody.RequireRecursiveShape</c>）：
    /// <list type="number">
    /// <item><b>R1</b> 非递归体不得排在递归体之后；</item>
    /// <item><b>R2</b> 连接递归体的算子只能是 <c>UNION ALL</c>（PG / MySQL / SQLite 还允许去重 <c>UNION</c>，
    ///   由能力位 <c>RecursiveUnionDistinct</c> 判）；</item>
    /// <item><b>R3</b> 单个递归体的 FROM 子句里自引用必须<b>恰好一次</b>。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ★★ <b>关键反面</b>：<b>锚点之间</b>用 <c>UNION</c> / <c>INTERSECT</c> / <c>EXCEPT</c>
    /// <b>五家全合法</b>（SS 原文：<i>Anchor members must be combined by … UNION ALL, UNION,
    /// INTERSECT, or EXCEPT</i>），拦了就是误杀 —— 本文件特意留两条阴性对照把这条钉死。
    /// </para>
    /// <para>
    /// ⚠️ 所有断言<b>必须同时钉 <c>ex.Feature</c></b>：只断异常类型会被翻译器兜底异常
    /// （<c>Feature = "方法调用"</c>）顶包，守卫全坏也照绿（V39 教训）。
    /// </para>
    /// </summary>
    public class CteRecursiveShapeTests
    {
        /// <summary>
        /// 建上下文。<paramref name="recursiveUnionDistinct"/> 控制递归边界能否用去重 <c>UNION</c>：
        /// <c>false</c> = SS / Oracle 形态；<c>true</c> = PG / MySQL / SQLite 形态。
        /// <paramref name="multipleRecursiveMembers"/> 控制能否出现<b>多个递归成员</b>
        /// （V43 · R4）：<c>false</c> = PG / Oracle 形态；<c>true</c> = SS / MySQL / SQLite 形态。
        /// 两位默认都取「能力齐备」⇒ 既有用例行为不变。
        /// </summary>
        private static WaahDBLContext CreateContext(
            bool recursiveUnionDistinct, bool multipleRecursiveMembers = true)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(
                true, 30, false, recursiveUnionDistinct, multipleRecursiveMembers);
            return new WaahDBLContext(options);
        }

        /// <summary>普通锚点（3 列、不引用 CTE 名）。</summary>
        private static IProjection<CteThreeColRow> Anchor(WaahDBLContext db, string alias)
        {
            return db.From<MaterialProbe>(db[alias])
                .Select<MaterialProbe, CteThreeColRow>(m => new CteThreeColRow
                {
                    Id = m.Id,
                    Name = m.Name,
                    ParentId = m.ParentId
                });
        }

        /// <summary>递归体：自引用<b>恰好一次</b>（合法形态）。</summary>
        private static IProjection<CteThreeColRow> RecursiveOnce(
            WaahDBLContext db, CteSet<CteThreeColRow> ctes)
        {
            return db.From<MaterialProbe, CteThreeColRow>(db["c"], ctes["tree", "t"])
                .InnerJoin<MaterialProbe, CteThreeColRow>((c, t) => c.ParentId == t.Id)
                .Select<MaterialProbe, CteThreeColRow, CteThreeColRow>((c, t) => new CteThreeColRow
                {
                    Id = c.Id,
                    Name = c.Name,
                    ParentId = c.ParentId
                });
        }

        /// <summary>递归体：把 CTE <b>自连接</b> ⇒ FROM 里自引用 2 次（五家全非法）。</summary>
        private static IProjection<CteThreeColRow> RecursiveTwice(
            WaahDBLContext db, CteSet<CteThreeColRow> ctes)
        {
            return db.From<MaterialProbe, CteThreeColRow, CteThreeColRow>(
                    db["c"], ctes["tree", "t1"], ctes["tree", "t2"])
                .InnerJoin<MaterialProbe, CteThreeColRow, CteThreeColRow>(
                    (c, t1, t2) => c.ParentId == t1.Id && t2.Id == t1.Id)
                .Select<MaterialProbe, CteThreeColRow, CteThreeColRow, CteThreeColRow>(
                    (c, t1, t2) => new CteThreeColRow
                    {
                        Id = c.Id,
                        Name = c.Name,
                        ParentId = c.ParentId
                    });
        }

        // ══════════════════ R1 · 非递归项不得排在递归项之后 ══════════════════

        [Fact]
        public void R1_递归体之后追加非递归体_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));

                Assert.True(ctes["tree"].IsRecursive);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(Anchor(db, "c9"));    // 非递归体排到了递归体之后
                });

                Assert.Equal("CTE 递归锚点", ex.Feature);
                Assert.Contains("非递归体", ex.Message);
                Assert.Contains("\"tree\"", ex.Message);

                // 抛在入链之前 ⇒ 链没被改动。
                Assert.Equal(2, ctes["tree"].Parts.Count);
            }
        }

        [Fact]
        public void R1_两个锚点后接递归体_放行()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                // ★ 阴性对照：多个锚点是五家一致的合法形态（V29 U3）。
                //   判据若误写成「体数 > 1」，或挂在「追加时 op 不是 UnionAll」上，这条必红。
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(Anchor(db, "c1"));            // 第二个锚点
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));     // 递归体

                Assert.Equal(3, ctes["tree"].Parts.Count);
                Assert.Equal(2, ctes["tree"].Ops.Count);
                Assert.True(ctes["tree"].IsRecursive);
            }
        }

        // ══════════════════ R2 · 连接递归体的算子白名单 ══════════════════

        [Fact]
        public void R2_边界用Union_位关闭_构建期抛()
        {
            // RecursiveUnionDistinct = false ⇒ SS / Oracle 形态：去重 UNION 作递归边界非法。
            using (WaahDBLContext db = CreateContext(false))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].Union(RecursiveOnce(db, ctes));
                });

                Assert.Equal("CTE 递归边界算子", ex.Feature);
                Assert.Contains("UNION", ex.Message);

                Assert.Single(ctes["tree"].Parts);
            }
        }

        [Fact]
        public void R2_边界用Union_位打开_放行且渲染UNION()
        {
            // RecursiveUnionDistinct = true ⇒ PG / MySQL / SQLite 形态：去重 UNION 合法。
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].Union(RecursiveOnce(db, ctes));

                Assert.Equal(2, ctes["tree"].Parts.Count);

                string sql = db.From<CteThreeColRow>(ctes["tree", "x"]).ToRendered().Sql;

                Assert.Contains("WITH RECURSIVE", sql);
                Assert.Contains(" UNION ", sql);
                Assert.DoesNotContain("UNION ALL", sql);
            }
        }

        [Fact]
        public void R2_边界用Intersect_构建期抛()
        {
            // ★ 与位值无关：INTERSECT 作递归边界五家全非法（SQLite 真库否证）。
            //   故这里**位打开**也照样抛。
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].Intersect(RecursiveOnce(db, ctes));
                });

                Assert.Equal("CTE 递归边界算子", ex.Feature);
                Assert.Contains("INTERSECT", ex.Message);
            }
        }

        [Fact]
        public void R2_边界用Except_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].Except(RecursiveOnce(db, ctes));
                });

                Assert.Equal("CTE 递归边界算子", ex.Feature);
                Assert.Contains("EXCEPT", ex.Message);
            }
        }

        [Fact]
        public void R2_锚点之间用Intersect_放行()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                // ★★ 关键阴性对照：锚点之间用 INTERSECT **五家全合法**
                //   （SS 原文：Anchor members must be combined by … UNION ALL, UNION, INTERSECT, or EXCEPT）。
                //   判据若挂成「链上出现过非 UnionAll 的算子」，这条必红 —— 那会把合法 SQL 误杀。
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].Intersect(Anchor(db, "c1"));

                Assert.Equal(2, ctes["tree"].Parts.Count);
                Assert.False(ctes["tree"].IsRecursive);
            }
        }

        [Fact]
        public void R2_锚点之间用Union_位关闭_放行()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                // ★ 阴性对照的加强版：能力位**关闭**时，锚点之间的 UNION 仍须放行 ——
                //   该位管的是「连接递归体的算子」，与锚点之间无关。
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].Union(Anchor(db, "c1"));

                Assert.Equal(2, ctes["tree"].Parts.Count);
                Assert.False(ctes["tree"].IsRecursive);
            }
        }

        // ══════════════════ R3 · 递归体 FROM 里自引用恰好一次 ══════════════════

        [Fact]
        public void R3_递归体自引用两次_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(RecursiveTwice(db, ctes));
                });

                Assert.Equal("CTE 递归自引用次数", ex.Feature);
                Assert.Contains("2 次", ex.Message);
                Assert.Contains("\"tree\"", ex.Message);

                Assert.Single(ctes["tree"].Parts);
            }
        }

        [Fact]
        public void R3_递归体自引用一次_放行()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                // ★ 阴性对照，同时是**表池 / JOIN 右表双重描述**的回归钉：
                //   FromNode.DeclaredTables（表池）与 Joins[i].Target 是同一批表的两种视图
                //   ⇒ 若判据改去数 SqlNodeInspector.WalkCteReferences 的回调次数，
                //     这条合法形态会被数成 2 次而误抛（V41 实测）。
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));

                Assert.Equal(2, ctes["tree"].Parts.Count);
                Assert.True(ctes["tree"].IsRecursive);
            }
        }

        // ══════════════ R0 · 必须有非递归的锚点，且在最前（V43） ══════════════

        [Fact]
        public void R0_首体即自引用_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");

                // ★ 没有锚点：第一个体就引用了自己的名字。
                //   探针 P1 实证：这条形态**构造得出来**，且此刻 RequireRecursiveShape 里
                //   _parts.Count == 0（判据挂在入链之前）⇒ 判据可达、不是死代码。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].Body = RecursiveOnce(db, ctes);
                });

                Assert.Equal("CTE 递归锚点", ex.Feature);
                Assert.Contains("第一个体", ex.Message);
                Assert.Contains("\"tree\"", ex.Message);

                // 抛在入链之前 ⇒ 链仍然是空的。
                Assert.Empty(ctes["tree"].Parts);
            }
        }

        [Fact]
        public void R0_首体是锚点再接递归体_放行()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                // ★ 阴性对照（兼 R0 / R1 分工钉）：首体**不是**自引用 ⇒ R0 不该触发。
                //   判据若误写成「链上出现自引用就抛」，这条必红。
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));

                Assert.Equal(2, ctes["tree"].Parts.Count);
                Assert.True(ctes["tree"].IsRecursive);
            }
        }

        // ══════════════ R4 · 多个递归成员（V43，逐家不同） ══════════════

        [Fact]
        public void R4_第二个递归体_位关闭_构建期抛()
        {
            // 位关闭 = PG / Oracle 形态：只允许一个递归成员。
            using (WaahDBLContext db = CreateContext(true, false))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));      // 第 1 个递归成员 —— 合法

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(RecursiveOnce(db, ctes));  // 第 2 个递归成员
                });

                Assert.Equal("CTE 递归成员个数", ex.Feature);
                Assert.Contains("\"tree\"", ex.Message);

                // 抛在入链之前 ⇒ 链停在 2 个体。
                Assert.Equal(2, ctes["tree"].Parts.Count);
            }
        }

        [Fact]
        public void R4_第二个递归体_位打开_放行()
        {
            // 位打开 = SS / MySQL / SQLite 形态：允许多个递归成员。
            using (WaahDBLContext db = CreateContext(true, true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));      // 第 1 个递归成员
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));      // 第 2 个递归成员 —— 合法

                Assert.Equal(3, ctes["tree"].Parts.Count);
                Assert.Equal(2, ctes["tree"].Ops.Count);
                Assert.True(ctes["tree"].IsRecursive);
            }
        }

        [Fact]
        public void R4_多个锚点后接一个递归体_放行()
        {
            using (WaahDBLContext db = CreateContext(true, false))
            {
                // ★★ 关键阴性对照：**多个锚点**不是「多个递归成员」——
                //    位关闭（PG / Oracle 形态）下也必须放行。
                //    判据若用「链上体数 > 1」之类的粗判，这条必红（多锚点是五家一致的合法形态）。
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(Anchor(db, "c1"));             // 第 2 个锚点
                ctes["tree"].UnionAll(Anchor(db, "c2"));             // 第 3 个锚点
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));      // 唯一的递归成员

                Assert.Equal(4, ctes["tree"].Parts.Count);
                Assert.True(ctes["tree"].IsRecursive);
            }
        }

        [Fact]
        public void R4_单个递归体_位关闭_放行()
        {
            using (WaahDBLContext db = CreateContext(true, false))
            {
                // ★ 阴性对照：位关闭只禁「第 2 个」递归成员 —— 普通的单递归成员 CTE
                //   在 PG / Oracle 上完全合法，拦了就把最常见的递归写法定死。
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));

                Assert.Equal(2, ctes["tree"].Parts.Count);
                Assert.True(ctes["tree"].IsRecursive);

                // 且**能渲染出来**（不是「构建期过了、渲染期崩」）。
                string sql = db.From<CteThreeColRow>(ctes["tree", "x"]).ToRendered().Sql;
                Assert.Contains("WITH RECURSIVE", sql);
                Assert.Contains("UNION ALL", sql);
            }
        }

        // ══════════ R5 · 自引用必须直接落在 FROM 子句（五家一致，2026-11-11） ══════════

        /// <summary>
        /// <b>R5 正例（要拦）</b>：自引用只出现在 WHERE 的子查询里。
        /// <para>
        /// 形态：<c>FROM c WHERE c.id IN (SELECT t.id FROM cte t)</c> ——
        /// 自引用<b>一次</b>，但<b>不在顶层 FROM</b>。R3 的判断依据是「顶层 FROM 里几次」，
        /// 数出来是 <b>0</b>（不触发 <c>&gt; 1</c>）⇒ R3 拦不住，必须靠 R5。
        /// 五家真库实测全部执行期报错（SS「Recursive references are not allowed in
        /// subqueries」/ PG 42P19 / MySQL「not in any subquery」/ Oracle ORA-32042 /
        /// SQLite「circular reference」），探针 <c>.probe/cte-edges.txt</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void R5_自引用只在WHERE子查询里_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(
                        db.From<MaterialProbe>("c")
                            .Where<MaterialProbe>(c => c.Id.In(
                                db.From<CteThreeColRow>(ctes["tree", "t"])
                                    .Select<CteThreeColRow, int>(t => t.Id)))
                            .Select<MaterialProbe, CteThreeColRow>(c => new CteThreeColRow
                            {
                                Id = c.Id,
                                Name = c.Name,
                                ParentId = c.ParentId
                            }));
                });

                // ★ 必须钉能力名：只断类型会被翻译器兜底异常顶包（V39 教训）。
                Assert.Equal("CTE 递归自引用位置", ex.Feature);
                Assert.Contains("子查询", ex.Message);
                Assert.Contains("\"tree\"", ex.Message);

                // 未入链：抛在「入链之前」，链上仍只有锚点。
                Assert.Single(ctes["tree"].Parts);
            }
        }

        /// <summary>
        /// <b>R5 正例（要拦）</b>：顶层 FROM 已经合法引用一次，<b>同时又</b>在子查询里引用一次。
        /// <para>
        /// 这条与 R3 正交：顶层恰好 1 次（R3 放行），但多出来的那次在子查询里（R5 拦）。
        /// 少了这条，「只在子查询里的引用」与「顶层 + 嵌套混合」会被当成两种不同情况
        /// 处理 —— 而五家对两者的态度是一样的。
        /// </para>
        /// </summary>
        [Fact]
        public void R5_顶层一次_子查询再一次_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(
                        db.From<MaterialProbe, CteThreeColRow>(db["c"], ctes["tree", "t"])
                            .InnerJoin<MaterialProbe, CteThreeColRow>(
                                (c, t) => c.ParentId == t.Id)
                            .Where<MaterialProbe, CteThreeColRow>((c, t) => c.Id.In(
                                db.From<CteThreeColRow>(ctes["tree", "u"])
                                    .Select<CteThreeColRow, int>(u => u.Id)))
                            .Select<MaterialProbe, CteThreeColRow, CteThreeColRow>(
                                (c, t) => new CteThreeColRow
                                {
                                    Id = c.Id,
                                    Name = c.Name,
                                    ParentId = c.ParentId
                                }));
                });

                Assert.Equal("CTE 递归自引用位置", ex.Feature);
                Assert.Single(ctes["tree"].Parts);
            }
        }

        /// <summary>
        /// <b>R5 阴性对照（不能拦）</b>：自引用正好一次、且就在顶层 FROM —— 最常见也最合法的递归写法。
        /// <para>
        /// ★ 这条与 <c>R3_递归体自引用一次_放行</c> 的区别是<b>它同时钉 R5 不误伤</b>：
        /// 表池与 JOIN 右表是同一批表的两种视图（<c>pool[1].CteName</c> 与
        /// <c>joins[0].Target.CteName</c> 指同一处），若「嵌套计数」直接用
        /// <c>GetChildren</c> 无脑递归，就会把这里的<b>一次</b>引用数成两次 ⇒ 每条正常
        /// 递归体都被判成 R5（首版即如此，14 条既有用例当场红）。
        /// </para>
        /// </summary>
        [Fact]
        public void R5_顶层FROM正好引用一次_放行且能渲染()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));

                Assert.Equal(2, ctes["tree"].Parts.Count);

                string sql = db.From<CteThreeColRow>(ctes["tree", "x"]).ToRendered().Sql;
                Assert.Contains("WITH RECURSIVE", sql);
                Assert.Contains("UNION ALL", sql);
            }
        }

        /// <summary>
        /// <b>R5 阴性对照（不能拦）</b>：<b>多个递归成员</b>时，第二条也不能被误判。
        /// <para>
        /// ★ 这条守的是一个具体陷阱：本 CTE 的定义（锚点 + 已有递归体）会挂在体的
        /// <c>SelectNode.With</c> 上一起带着走 —— 「嵌套计数」若不跳过 <c>With</c>，
        /// 第 2 个递归成员就会把<b>第 1 个递归成员里的自引用</b>算成自己的嵌套引用
        /// （实测 <c>parts=1</c> 时 total=1、<c>parts=2</c> 时 total=2）。
        /// 位打开 = SS / MySQL / SQLite 形态。
        /// </para>
        /// </summary>
        [Fact]
        public void R5_多个递归成员_每条都只算自己_放行()
        {
            using (WaahDBLContext db = CreateContext(true, true))
            {
                CteSet<CteThreeColRow> ctes = db.Ctes<CteThreeColRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));

                Assert.Equal(3, ctes["tree"].Parts.Count);
            }
        }
    }
}
