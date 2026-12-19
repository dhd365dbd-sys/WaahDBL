using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 排序族的形态测试（V36 定版数组形；<b>V46 起排序统一到投影链</b>）。
    /// <para>
    /// ★ <b>V46 变更</b>：表链（<c>Select</c> 之前）与分组链的 <c>OrderBy</c> 已硬删 ——
    /// 「没有 Select，哪来的 ORDER BY」。排序只在投影链上，两个入口：
    /// <list type="bullet">
    /// <item><c>OrderBy(r =&gt; …)</c> —— 按<b>结果列</b>（<c>TResult</c> 属性），
    /// 渲染成 SELECT 列表里的<b>真实别名</b>；</item>
    /// <item><c>OrderBy&lt;表&gt;(x =&gt; …)</c> —— 按<b>源表列</b>，渲染成 <c>表别名.列</c>。</item>
    /// </list>
    /// 两者可混用、可连调，按调用顺序拼接。
    /// </para>
    /// <para>
    /// 本文件覆盖：① 数组形基本语义（源表列形态）；② 结果列 / 源表列两条路与泛型实参校验、
    /// Distinct 降级；③ 窗口 <c>OVER(ORDER BY …)</c> 的容器；④ 投影链与集合运算链。
    /// </para>
    /// </summary>
    public class OrderByArrayFamilyTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────────── ① 数组形的基本语义（投影链 · 源表列） ───────────────────

        [Fact]
        public void 一个数组里的多列_按书写顺序渲染成多个键()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.Status, o.Qty.Desc(), o.Id })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"status\", \"qty\" DESC, \"Id\"", sql);
            }
        }

        [Fact]
        public void 连调两次OrderBy_拼成四个键_不是覆盖()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.Status, o.Id })
                    .OrderBy<OrderProbe>(o => new object[] { o.Qty.Desc(), o.CreatedAt })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"status\", \"Id\", \"qty\" DESC, \"created_at\"", sql);
            }
        }

        [Fact]
        public void 结果列与源表列混排_两种写法可连调()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ V46 核心：按结果列（r.Qty → SELECT 里的真实别名）与按源表列（o.Id → 物理列）
                //   可以写在同一条链上，按调用顺序拼接。
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.LotNo, o.Qty })
                    .OrderBy(r => new object[] { r.Qty.Desc() })
                    .OrderBy<OrderProbe>(o => new object[] { o.Id })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"Qty\" DESC, \"Id\"", sql);
            }
        }

        // ─────────────────── ② 泛型实参校验 / Distinct 降级 ───────────────────

        [Fact]
        public void 泛型实参必须是From声明的那张表_写别的表构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IProjection<OrderProbe> projection = db.From<OrderProbe>().Select(x => x);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    projection.OrderBy<CustomerProbe>(c => new object[] { c.Id });
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("不是本链 From 声明过的表", ex.Message);
            }
        }

        [Fact]
        public void Distinct之后按源表列排序_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // DISTINCT 的结果集里没有源表列（SQL 标准限制、五库一致）⇒ 构建期否决。
                IProjection<OrderProbe> projection = db.From<OrderProbe>().Select(x => x).Distinct();

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    projection.OrderBy<OrderProbe>(o => new object[] { o.Id });
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("Distinct", ex.Message);
            }
        }

        [Fact]
        public void Distinct之后按结果列排序_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.LotNo, o.Qty })
                    .Distinct()
                    .OrderBy(r => new object[] { r.Qty.Desc() })
                    .ToRendered().Sql;

                Assert.Contains("SELECT DISTINCT", sql);
                Assert.EndsWith("ORDER BY \"Qty\" DESC", sql);
            }
        }

        [Fact]
        public void 多表链_按指定表排序_渲染表别名限定列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Select((o, c) => new { o.Id, CustomerId = c.Id })
                    .OrderBy<CustomerProbe>(c => new object[] { c.Id })
                    .ToRendered().Sql;

                Assert.Contains("ORDER BY \"c\".\"Id\"", sql);
            }
        }

        // ─────────────────── ③ 窗口 OVER(ORDER BY …) 的容器 ───────────────────

        [Fact]
        public void 窗口排序_数组容器_展开成多个键()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { Rn = Sql.Window.RowNumber(null, new object[] { o.Status, o.Qty.Desc() }) })
                    .ToRendered().Sql;

                Assert.Contains("OVER (ORDER BY \"status\", \"qty\" DESC)", sql);
            }
        }

        [Fact]
        public void 窗口排序_匿名容器与数组容器_同一段展开()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 两个容器形态（V36 定版用数组；匿名是历史写法）必须走同一段展开代码 ⇒ 逐字节相同。
                string byArray = db.From<OrderProbe>()
                    .Select(o => new { Rn = Sql.Window.RowNumber(null, new object[] { o.Status, o.Qty.Desc() }) })
                    .ToRendered().Sql;

                string byAnonymous = db.From<OrderProbe>()
                    .Select(o => new { Rn = Sql.Window.RowNumber(null, new { A = o.Status, B = o.Qty.Desc() }) })
                    .ToRendered().Sql;

                Assert.Equal(byAnonymous, byArray);
            }
        }

        // ─────────────────── ④ 投影链 IProjection.OrderBy（结果列） ───────────────────

        [Fact]
        public void 投影后排序_排序项是结果列_渲染裸别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 投影列在 SELECT 列表里已有 AS 别名 ⇒ 同层 ORDER BY 直接引用它（无表限定）。
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.LotNo, o.Qty })
                    .OrderBy(r => new object[] { r.Qty.Desc(), r.LotNo })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"Qty\" DESC, \"LotNo\"", sql);
                Assert.Contains("FROM \"dbo\".\"t_order\"", sql);
            }
        }

        [Fact]
        public void 投影后排序_连调也是拼接()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.LotNo, o.Qty })
                    .OrderBy(r => new object[] { r.LotNo })
                    .OrderBy(r => new object[] { r.Qty.Desc() })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"LotNo\", \"Qty\" DESC", sql);
            }
        }

        [Fact]
        public void 标量投影上没有可排序的结果列_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IProjection<int> projection = db.From<OrderProbe>().Select(o => o.Id);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    projection.OrderBy(r => new object[] { r });
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("没有属性", ex.Message);
            }
        }

        // ─────────────────── ⑤ 整实体投影后的排序（V46 修的别名缺陷） ───────────────────

        [Fact]
        public void 整实体投影_按结果列排序_引用真实别名不是属性名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ V46 缺陷修复：整实体投影的 SELECT 别名是「源别名_属性名」（t_Qty），
                //   不是属性名（Qty）。修正前生成 ORDER BY "Qty" ⇒ 引用一个不存在的列。
                string sql = db.From<OrderProbe>("t")
                    .Select(x => x)
                    .OrderBy(r => new object[] { r.Qty.Desc() })
                    .ToRendered().Sql;

                Assert.Contains("AS \"t_Qty\"", sql);
                Assert.EndsWith("ORDER BY \"t_Qty\" DESC", sql);
                Assert.DoesNotContain("ORDER BY \"Qty\"", sql);
            }
        }

        [Fact]
        public void 整实体投影_按源表列排序_引用物理列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("t")
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.Qty.Desc() })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"t\".\"qty\" DESC", sql);
            }
        }

        // ─────────────────── ⑥ 集合运算链 ISetQuery.OrderBy ───────────────────

        [Fact]
        public void 集合运算后排序_多键混向_裸列名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.LotNo, o.Qty });
                var b = db.From<OrderProbe>().Select(o => new { o.LotNo, o.Qty });

                string sql = a.Union(b)
                    .OrderBy(x => new object[] { x.Qty.Desc(), x.LotNo })
                    .ToRendered().Sql;

                // ★ V84：compound 结尾的排序项是裸列名（无表别名空间），不再带 "sq" 限定符。
                Assert.Contains("ORDER BY \"Qty\" DESC, \"LotNo\"", sql);
            }
        }

        [Fact]
        public void 集合运算后排序_连调也是拼接()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.LotNo, o.Qty });
                var b = db.From<OrderProbe>().Select(o => new { o.LotNo, o.Qty });

                string sql = a.Union(b)
                    .OrderBy(x => new object[] { x.LotNo })
                    .OrderBy(x => new object[] { x.Qty.Desc() })
                    .ToRendered().Sql;

                // ★ V84：compound 结尾的排序项是裸列名，不再带 "sq" 限定符。
                Assert.Contains("ORDER BY \"LotNo\", \"Qty\" DESC", sql);
            }
        }
    }
}
