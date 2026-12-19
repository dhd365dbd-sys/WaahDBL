using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// V38（P32-D）「动态条件 <c>WhereIf</c>」与「分页糖 <c>Page</c>」的形态与边界测试。
    /// <para>
    /// 两条硬判据（也是负向验证的靶点）：
    /// <list type="number">
    /// <item><c>WhereIf</c> 的两个分支<b>逐字节</b>等价于「写 Where」与「完全不写 Where」——
    /// 它不是"追加恒真条件"的实现；</item>
    /// <item><c>Page(k, n)</c> 是纯糖：<c>Page(1, n) ≡ Take(n)</c>、<c>Page(k, n) ≡ Skip((k-1)*n).Take(n)</c>，
    /// 且第 1 页<b>不产生</b>多余的 <c>OFFSET 0</c>。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 用 <see cref="TestDialect"/>（不实现 <c>IPaginationOrderByDialect</c>）⇒ 分页门禁在本文件不介入，
    /// 「分页缺 <c>ORDER BY</c>」的方言差异测试在 Dialect 侧的 <c>26-PageRenderingTests</c>。
    /// </para>
    /// <para>
    /// ★ <b>V46 起分页落在投影链</b>（<c>IProjection</c>）：<c>IFrom</c> / <c>IGroupResult</c> 上的
    /// <c>Skip</c> / <c>Take</c> / <c>Page</c> 已硬删 ⇒ 本文件所有分页用例都先 <c>Select</c> 再分页
    /// （与 SQL 文本同序：<c>SELECT … ORDER BY … LIMIT/OFFSET …</c>）。
    /// </para>
    /// </summary>
    public class WhereIfPageTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────────── ① WhereIf：两分支的逐字节等价 ───────────────────

        [Fact]
        public void WhereIf条件为true_与Where逐字节相同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string dynamicSql = db.From<OrderProbe>("o")
                    .WhereIf(true, x => x.LotNo == "L1")
                    .ToRendered().Sql;

                string plain = db.From<OrderProbe>("o")
                    .Where(x => x.LotNo == "L1")
                    .ToRendered().Sql;

                Assert.Equal(plain, dynamicSql);
            }
        }

        [Fact]
        public void WhereIf条件为false_与完全不写Where逐字节相同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string skipped = db.From<OrderProbe>("o")
                    .WhereIf(false, x => x.LotNo == "L1")
                    .ToRendered().Sql;

                string noneAtAll = db.From<OrderProbe>("o").ToRendered().Sql;

                Assert.Equal(noneAtAll, skipped);
            }
        }

        [Fact]
        public void WhereIf条件为false_谓词传null也不抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // false 分支根本不碰 predicate ⇒ null 也不该抛（与既有 HavingIf 同型）。
                string skipped = db.From<OrderProbe>("o").WhereIf(false, null).ToRendered().Sql;
                string noneAtAll = db.From<OrderProbe>("o").ToRendered().Sql;

                Assert.Equal(noneAtAll, skipped);
            }
        }

        [Fact]
        public void WhereIf条件为true_谓词传null_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<ArgumentNullException>(delegate
                {
                    db.From<OrderProbe>("o").WhereIf(true, null);
                });
            }
        }

        [Fact]
        public void WhereIf多次调用_按AND叠加()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string chained = db.From<OrderProbe>("o")
                    .WhereIf(true, x => x.LotNo == "L1")
                    .WhereIf(true, x => x.Status == "S1")
                    .ToRendered().Sql;

                string plain = db.From<OrderProbe>("o")
                    .Where(x => x.LotNo == "L1")
                    .Where(x => x.Status == "S1")
                    .ToRendered().Sql;

                Assert.Equal(plain, chained);
            }
        }

        [Fact]
        public void WhereIf一次true一次false_等价于只写那次true()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string mixed = db.From<OrderProbe>("o")
                    .WhereIf(true, x => x.LotNo == "L1")
                    .WhereIf(false, x => x.Status == "S1")
                    .ToRendered().Sql;

                string onlyTrue = db.From<OrderProbe>("o")
                    .Where(x => x.LotNo == "L1")
                    .ToRendered().Sql;

                Assert.Equal(onlyTrue, mixed);
            }
        }

        // ─────────────────── ② WhereIf：与 Where 同构的显式泛型形态 ───────────────────

        [Fact]
        public void 单表链_WhereIf显式形态与自然形态_渲染同一SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string natural = db.From<OrderProbe>("o")
                    .WhereIf(true, x => x.LotNo == "L1")
                    .ToRendered().Sql;

                string explicitForm = db.From<OrderProbe>("o")
                    .WhereIf<OrderProbe>(true, x => x.LotNo == "L1")
                    .ToRendered().Sql;

                Assert.Equal(natural, explicitForm);
            }
        }

        [Fact]
        public void 单表链_WhereIf显式形态_泛型实参不是本表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .WhereIf<CustomerProbe>(true, c => c.Name == "N1");
                });

                Assert.Equal("WhereIf", ex.Feature);
                Assert.Contains("OrderProbe", ex.Message);
                Assert.Contains("CustomerProbe", ex.Message);
            }
        }

        [Fact]
        public void 多表链_WhereIf条件为false_不追加WHERE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string skipped = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .WhereIf(false, (o, c) => o.Status == "S1")
                    .ToRendered().Sql;

                string noneAtAll = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .ToRendered().Sql;

                Assert.Equal(noneAtAll, skipped);
            }
        }

        [Fact]
        public void 多表链_WhereIf条件为true_与Where逐字节相同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string dynamicSql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .WhereIf(true, (o, c) => o.Status == c.Name)
                    .ToRendered().Sql;

                string plain = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Where((o, c) => o.Status == c.Name)
                    .ToRendered().Sql;

                Assert.Equal(plain, dynamicSql);
            }
        }

        [Fact]
        public void 多表链_WhereIf自然形态与显式族_渲染同一SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string natural = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .WhereIf(true, (o, c) => o.Status == c.Name)
                    .ToRendered().Sql;

                string explicitForm = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .WhereIf<OrderProbe, CustomerProbe>(true, (o, c) => o.Status == c.Name)
                    .ToRendered().Sql;

                Assert.Equal(natural, explicitForm);
            }
        }

        // ─────────────────── ③ Page：纯糖等价（V46 起落在投影链） ───────────────────

        [Fact]
        public void Page第一页_与Take逐字节相同_且不产生OFFSET()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string paged = db.From<OrderProbe>("o").Select(x => x).Page(1, 10).ToRendered().Sql;
                string taken = db.From<OrderProbe>("o").Select(x => x).Take(10).ToRendered().Sql;

                Assert.Equal(taken, paged);
            }
        }

        [Fact]
        public void Page第二页_与Skip加Take逐字节相同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string paged = db.From<OrderProbe>("o").Select(x => x).Page(2, 10).ToRendered().Sql;
                string skipTake = db.From<OrderProbe>("o").Select(x => x).Skip(10).Take(10).ToRendered().Sql;

                Assert.Equal(skipTake, paged);
            }
        }

        [Fact]
        public void Page第三页_偏移量等于页减一乘每页行数()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string paged = db.From<OrderProbe>("o").Select(x => x).Page(3, 20).ToRendered().Sql;
                string skipTake = db.From<OrderProbe>("o").Select(x => x).Skip(40).Take(20).ToRendered().Sql;

                Assert.Equal(skipTake, paged);
            }
        }

        /// <summary>
        /// <b>D210：第 1 页必须清掉已设置的 Skip</b>（覆盖是双向的）。
        /// <para>
        /// 修复前渲染成 <c>LIMIT 10 OFFSET 50</c> —— 调用方要第 1 页，拿到第 51–60 行，
        /// 且没有任何异常。这条钉的是「后写生效」这个承诺本身，不是某个 SQL 方言的形态。
        /// </para>
        /// </summary>
        [Fact]
        public void Page第一页_清掉已设置的Skip()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string overridden = db.From<OrderProbe>("o").Select(x => x).Skip(50).Page(1, 10).ToRendered().Sql;
                string taken = db.From<OrderProbe>("o").Select(x => x).Take(10).ToRendered().Sql;

                Assert.Equal(taken, overridden);
                Assert.DoesNotContain("OFFSET", overridden);
            }
        }

        /// <summary>反向：第 N 页（N&gt;1）覆盖旧 Skip，而不是叠加。</summary>
        [Fact]
        public void Page后续页_覆盖而非叠加已设置的Skip()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string overridden = db.From<OrderProbe>("o").Select(x => x).Skip(50).Page(2, 10).ToRendered().Sql;
                string skipTake = db.From<OrderProbe>("o").Select(x => x).Skip(10).Take(10).ToRendered().Sql;

                Assert.Equal(skipTake, overridden);
            }
        }

        /// <summary>连续两次 Page：最后一次说了算（含从第 3 页退回第 1 页）。</summary>
        [Fact]
        public void Page连续调用_最后一次生效_退回第一页也清Skip()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string backToFirst = db.From<OrderProbe>("o")
                    .Select(x => x)
                    .Page(3, 20)
                    .Page(1, 5)
                    .ToRendered().Sql;

                string taken = db.From<OrderProbe>("o").Select(x => x).Take(5).ToRendered().Sql;

                Assert.Equal(taken, backToFirst);
                Assert.DoesNotContain("OFFSET", backToFirst);
            }
        }

        [Fact]
        public void 多表链_Page第二页_与Skip加Take逐字节相同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string paged = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Select((o, c) => new { o.Id, c.Name })
                    .Page(2, 10)
                    .ToRendered().Sql;

                string skipTake = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Select((o, c) => new { o.Id, c.Name })
                    .Skip(10).Take(10)
                    .ToRendered().Sql;

                Assert.Equal(skipTake, paged);
            }
        }

        [Fact]
        public void Page覆盖已调的Skip与Take()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string overwritten = db.From<OrderProbe>("o")
                    .Select(x => x)
                    .Skip(999).Take(999)
                    .Page(2, 10)
                    .ToRendered().Sql;

                string plain = db.From<OrderProbe>("o").Select(x => x).Page(2, 10).ToRendered().Sql;

                Assert.Equal(plain, overwritten);
            }
        }

        // ─────────────────── ④ Page：边界（构建期抛，与落点无关） ───────────────────

        [Fact]
        public void Page页码小于1_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.From<OrderProbe>("o").Select(x => x).Page(0, 10);
                });
            }
        }

        [Fact]
        public void Page每页行数小于1_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.From<OrderProbe>("o").Select(x => x).Page(1, 0);
                });
            }
        }

        [Fact]
        public void Page换算偏移量溢出int_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // (200000 - 1) * 20000 ≈ 4.0e9 > int.MaxValue(2.1e9)
                // —— 不拦就会静默溢出成一个"看起来合法"的小偏移量。
                Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.From<OrderProbe>("o").Select(x => x).Page(200000, 20000);
                });
            }
        }

        // ─────────────────── ⑤ Page：分组链的落点（V46 起在 Select 之后） ───────────────────

        [Fact]
        public void 分组链_Page第二页_与Skip加Take逐字节相同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string paged = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                    .Page(2, 5)
                    .ToRendered().Sql;

                string skipTake = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                    .Skip(5).Take(5)
                    .ToRendered().Sql;

                Assert.Equal(skipTake, paged);
            }
        }
    }
}
