using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// V37 定版「分组族插槽式」+「排序族补自然形态」的形态测试。
    /// <para>
    /// 定版形态只有一种容器：<c>new object[]{ … }</c> —— 数组里每个元素 = 一个键。
    /// 单列也必须写数组；匿名对象容器与裸标量写法在<b>编译期</b>就被排除，无需门禁。
    /// </para>
    /// <para>
    /// 本文件覆盖四块：
    /// <list type="number">
    /// <item>分组键形态守卫（非数组字面量 / 空数组 ⇒ 构建期抛）；</item>
    /// <item>重载集合：单表链自然形态 ≡ 显式形态（V22 R1：n=1 也要有显式形态）；多表链自然形态与显式族产出的 SQL 逐字节相同；</item>
    /// <item>排序族补自然形态后与显式形态逐字节等价（单表链 / 多表链 / 分组链三条）；</item>
    /// <item>V37 门禁「投影裸列 ∈ GROUP BY」（<c>GroupKeyProjectionGuard</c>）。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ⚠️ 编译期天然被排除的写法（<c>.GroupBy(x =&gt; x.LotNo)</c>、<c>.GroupBy(x =&gt; new {{ … }})</c>）
    /// **无法写成测试**（编译不过就是证据），实证留在 <c>.probe/probe_gb_slot</c>。
    /// </para>
    /// </summary>
    public class GroupBySlotFamilyTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────────── ① 分组键形态守卫 ───────────────────

        [Fact]
        public void 分组键不是数组字面量_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 运行期才确定的数组：拿不到「编译期数组字面量」这个形态。
                object[] runtimeKeys = new object[0];

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o").GroupBy(x => runtimeKeys).Select(x => new { x.LotNo });
                });

                Assert.Equal("分组键形态", ex.Feature);
            }
        }

        [Fact]
        public void 分组键是空数组_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o").GroupBy(x => new object[] { }).Select(x => new { x.LotNo });
                });

                Assert.Equal("分组键形态", ex.Feature);
            }
        }

        [Fact]
        public void 分组键数组_逐元素成为GROUP_BY键()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo, x.Status })
                    .Select(x => new { x.LotNo, x.Status, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY \"o\".\"lot_no\", \"o\".\"status\"", sql);
            }
        }

        // ─────────────────── ② 多表链：自然形态 ≡ 显式族 ───────────────────

        [Fact]
        public void 多表链_自然形态与显式族_渲染同一SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string natural = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .GroupBy((o, c) => new object[] { o.Status, c.Name })
                    .Select((o, c) => new { o.Status, c.Name, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                string explicitForm = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .GroupBy<OrderProbe, CustomerProbe>((o, c) => new object[] { o.Status, c.Name })
                    //.Select((o, c) => new { o.Status, c.Name, Cnt = Sql.Count() })
                    .Select<OrderProbe, CustomerProbe, object>((o, c) => new { o.Status, c.Name, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Equal(natural, explicitForm);
                Assert.Contains("GROUP BY \"o\".\"status\", \"c\".\"name\"", natural);
            }
        }

        [Fact]
        public void 多表链_只指派一张表的分组_只渲染该表的键()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .GroupBy<CustomerProbe>(c => new object[] { c.Name })
                    .Select((o, c) => new { c.Name, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY \"c\".\"name\"", sql);
            }
        }

        // ─────────────────── ②b 单表链：自然形态 ≡ 显式形态（V22 R1：n=1 也要有显式形态） ───────────────────

        [Fact]
        public void 单表链_GroupBy自然形态与显式形态_渲染同一SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string natural = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo, x.Status })
                    .Select(x => new { x.LotNo, x.Status, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                string explicitForm = db.From<OrderProbe>("o")
                    .GroupBy<OrderProbe>(x => new object[] { x.LotNo, x.Status })
                    .Select(x => new { x.LotNo, x.Status, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Equal(natural, explicitForm);
                Assert.Contains("GROUP BY \"o\".\"lot_no\", \"o\".\"status\"", natural);
            }
        }

        [Fact]
        public void 单表链_GroupBy显式形态_泛型实参不是本表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 单表链的表集合只有一个元素 T ⇒ 指派别的表必须构建期否决，不静默降级。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy<CustomerProbe>(c => new object[] { c.Name });
                });

                Assert.Equal("GroupBy", ex.Feature);
                Assert.Contains("OrderProbe", ex.Message);
                Assert.Contains("CustomerProbe", ex.Message);
            }
        }

        // ─────────────────── ③ 排序族补自然形态（V37） ───────────────────

        [Fact]
        public void 单表链_按结果列与按源表列_两条路各渲染各的()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ V46：原「自然形态 vs 显式形态逐字节相同」已不成立 —— 排序移到投影链后，
                //   按结果列走 SELECT 别名（"Status"）、按源表列走物理列（"status"），本就是两条路。
                string byResultColumn = db.From<OrderProbe>()
                    .Select(o => new { o.Id, o.Status })
                    .OrderBy(r => new object[] { r.Status, r.Id.Desc() })
                    .ToRendered().Sql;

                string bySourceColumn = db.From<OrderProbe>()
                    .Select(o => new { o.Id, o.Status })
                    .OrderBy<OrderProbe>(o => new object[] { o.Status, o.Id.Desc() })
                    .ToRendered().Sql;

                Assert.Contains("ORDER BY \"Status\", \"Id\" DESC", byResultColumn);
                Assert.Contains("ORDER BY \"status\", \"Id\" DESC", bySourceColumn);
            }
        }

        [Fact]
        public void 多表链_按指定表排序_连调多表可用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ V46：多表链的「全 tuple 自然形态」OrderBy 已退役 —— 按哪张表排就写哪个泛型实参，
                //   多张表连调即可。
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Select((o, c) => new { o.Id, c.Name })
                    .OrderBy<OrderProbe>(o => new object[] { o.Id })
                    .OrderBy<CustomerProbe>(c => new object[] { c.Name })
                    .ToRendered().Sql;

                Assert.Contains("ORDER BY \"o\".\"Id\", \"c\".\"name\"", sql);
            }
        }

        [Fact]
        public void 分组链_按源表列排序_可写聚合表达式()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ V46：分组后排序也走投影链；聚合表达式仍可写（源表列形态）。
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, Total = Sql.Sum(x.Qty) })
                    .OrderBy<OrderProbe>(x => new object[] { Sql.Sum(x.Qty).Desc() })
                    .ToRendered().Sql;

                Assert.Contains("ORDER BY SUM(\"o\".\"qty\") DESC", sql);
            }
        }

        // ─────────────────── ④ V37 门禁：投影裸列 ∈ GROUP BY ───────────────────

        [Fact]
        public void 投影裸列不在分组键里_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IGroupResult<OrderProbe> grouped = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    grouped.Select(x => new { x.Status });
                });

                Assert.Equal("分组键与投影", ex.Feature);
                Assert.Contains("OrderProbe.Status", ex.Message);
            }
        }

        [Fact]
        public void 投影裸列是分组键_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo, x.Status })
                    .Select(x => new { x.LotNo, x.Status })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY \"o\".\"lot_no\", \"o\".\"status\"", sql);
            }
        }

        [Fact]
        public void 投影裸列被改名_判据按类型加成员名_仍放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 判据是「表实体类型 + 成员名」，与投影别名无关 ⇒ 改名不影响判定。
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { No = x.LotNo, Total = Sql.Sum(x.Qty) })
                    .ToRendered().Sql;

                Assert.Contains("AS \"No\"", sql);
            }
        }

        [Fact]
        public void 投影裸列只在聚合内部_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // Qty 不在分组键里，但它只出现在聚合内部 —— 这是合法 SQL。
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new
                    {
                        x.LotNo,
                        MaxQty = Sql.Max(x.Qty),
                        AvgQty = Sql.Avg(x.Qty),
                        DistinctStatus = Sql.CountDistinct(x.Status)
                    })
                    .ToRendered().Sql;

                Assert.Contains("MAX(\"o\".\"qty\") AS \"MaxQty\"", sql);
                Assert.Contains("COUNT(DISTINCT \"o\".\"status\") AS \"DistinctStatus\"", sql);
            }
        }

        [Fact]
        public void 投影裸列在非聚合函数里且不在分组键_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 普通函数不豁免：它的实参照样得是分组键或聚合。
                IGroupResult<OrderProbe> grouped = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    grouped.Select(x => new { U = Sql.Func.Upper(x.Status) });
                });

                Assert.Equal("分组键与投影", ex.Feature);
                Assert.Contains("OrderProbe.Status", ex.Message);
            }
        }

        [Fact]
        public void 投影分组键本身包在函数里_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { U = Sql.Func.Upper(x.LotNo) })
                    .ToRendered().Sql;

                Assert.Contains("UPPER(\"o\".\"lot_no\")", sql);
            }
        }

        [Fact]
        public void 投影整实体_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IGroupResult<OrderProbe> grouped = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    grouped.Select(x => x);
                });

                Assert.Equal("分组键与投影", ex.Feature);
                Assert.Contains("整实体", ex.Message);
            }
        }

        [Fact]
        public void 多表链_投影裸列不在分组键里_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IGroupResult<OrderProbe, CustomerProbe> grouped =
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .GroupBy((o, c) => new object[] { c.Name });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    grouped.Select((o, c) => new { o.Id, c.Name });
                });

                Assert.Equal("分组键与投影", ex.Feature);
                Assert.Contains("OrderProbe.Id", ex.Message);
            }
        }

        [Fact]
        public void 未分组查询_投影不受分组门禁影响()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 没有 GroupBy ⇒ _groupKeyElements 为空 ⇒ 门禁整体不生效。
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new { x.LotNo, x.Status, x.Qty })
                    .ToRendered().Sql;

                Assert.Contains("\"o\".\"status\"", sql);
            }
        }
    }
}
