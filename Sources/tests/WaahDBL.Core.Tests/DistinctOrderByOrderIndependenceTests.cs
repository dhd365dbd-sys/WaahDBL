using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>「DISTINCT 的 ORDER BY 只能引用结果列」这条不变式与调用顺序无关</b>（P48）。
    /// <para>
    /// <b>缺陷形态</b>：判据只挂在 <c>OrderBy</c> <b>入口</b>上，并且只看「本次新增的排序项」
    /// （<c>RequirePortableDistinctKeys(fromIndex)</c>）⇒ 只要把顺序写成「先排序、后去重」，
    /// 两个入口都拦不住：
    /// <code>
    /// .OrderBy(r =&gt; new object[]{ Sql.CaseWhen(…).End() }).Distinct()   // 不抛
    /// .OrderBy&lt;T&gt;(o =&gt; new object[]{ o.Id }).Distinct()               // 不抛
    /// </code>
    /// 产出 <c>SELECT DISTINCT … ORDER BY CASE WHEN … END</c> / <c>ORDER BY "o"."Id"</c>，
    /// 而 SQL Server 145 / Oracle ORA-01791 / PG「must appear in select list」/ MySQL 3065
    /// 四家在运行期都会拒绝（只有 SQLite 放行）。
    /// </para>
    /// <para>
    /// ★ <b>为什么既有用例没抓到</b>：两组单测（<c>OrderByExpressionRenderingTests</c> /
    /// <c>OrderByArrayFamilyTests</c>）与真库用例（<c>40-OrderByExpressions</c>）都只覆盖
    /// 「Distinct 在前」这一个方向 —— 反向顺序零用例。所以本文件把两个方向写成**成对**的用例：
    /// 每个方向都先钉「抛」，再钉「报文里的改法」，防止将来只修一半。
    /// </para>
    /// <para>
    /// <b>判据为什么不能只看节点类型</b>：两种键渲染出来都是 <c>ColumnNode</c>
    /// （结果列键 <c>Alias = null</c>、源表列键带表别名），所以「按源表列」的键在上面登记，
    /// <c>Distinct()</c> 回扫时据此给出正确的改法（改成结果列 vs 去掉表达式）。
    /// </para>
    /// </summary>
    public class DistinctOrderByOrderIndependenceTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ───────────── ① 反向顺序：先排序、后去重 ─────────────

        /// <summary>
        /// <c>.OrderBy(表达式).Distinct()</c> —— <b>修前静默产出</b>
        /// <c>SELECT DISTINCT … ORDER BY CASE WHEN … END</c>。
        /// </summary>
        [Fact]
        public void 先按表达式排序_后去重_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(o => new { o.Status })
                        .OrderBy(r => new object[]
                        {
                            Sql.CaseWhen(r.Status == "Paid", 0).Else(1).End()
                        })
                        .Distinct()
                        .ToRendered();
                });

                Assert.Equal("投影排序", ex.Feature);

                // 四家的报错号 + 两条出路，一个都不能少（报文是给人改代码用的）。
                Assert.Contains("ORA-01791", ex.Message);
                Assert.Contains("Select 里起个别名", ex.Message);
                Assert.Contains("顺序不影响结论", ex.Message);
            }
        }

        /// <summary>
        /// <c>.OrderBy&lt;T&gt;(源表列).Distinct()</c> —— <b>修前静默产出</b>
        /// <c>SELECT DISTINCT … ORDER BY "o"."Id"</c>。
        /// <para>
        /// 这条的报文必须是「不能按源表列排」，而不是「不能用表达式」——
        /// 源表列键的节点同样是 <c>ColumnNode</c>，只看类型会给出**错的改法**。
        /// </para>
        /// </summary>
        [Fact]
        public void 先按源表列排序_后去重_构建期抛_且报文说的是源表列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(o => o)
                        .OrderBy<OrderProbe>(o => new object[] { o.Id })
                        .Distinct()
                        .ToRendered();
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("源表列", ex.Message);
                Assert.Contains("OrderBy(r => new object[]", ex.Message);
            }
        }

        /// <summary>
        /// 混排时也一样：只要**有**一个源表列键，去重就推翻整条链。
        /// </summary>
        [Fact]
        public void 结果列与源表列混排_后去重_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(o => new { o.LotNo, o.Qty })
                        .OrderBy(r => new object[] { r.Qty.Desc() })
                        .OrderBy<OrderProbe>(o => new object[] { o.Id })
                        .Distinct()
                        .ToRendered();
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("源表列", ex.Message);
            }
        }

        // ───────────── ② 正向顺序仍放行（别把守卫做成一刀切）─────────────

        /// <summary>
        /// 先按<b>结果列</b>排、再去重 —— 合法形态，必须继续放行。
        /// </summary>
        [Fact]
        public void 先按结果列排序_后去重_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.LotNo, o.Qty })
                    .OrderBy(r => new object[] { r.Qty.Desc() })
                    .Distinct()
                    .ToRendered().Sql;

                Assert.Contains("SELECT DISTINCT", sql);
                Assert.EndsWith("ORDER BY \"Qty\" DESC", sql);
            }
        }

        /// <summary>
        /// 没有排序项时 <c>Distinct()</c> 照常放行（回扫遇到空列表就退出）。
        /// </summary>
        [Fact]
        public void 没有排序项_去重放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.LotNo })
                    .Distinct()
                    .ToRendered().Sql;

                Assert.Contains("SELECT DISTINCT", sql);
                Assert.DoesNotContain("ORDER BY", sql);
            }
        }

        /// <summary>
        /// 重复调用 <c>Distinct()</c> 仍然幂等放行：第二次回扫时排序项都已是合法的结果列键。
        /// <para>
        /// 这条看着多余，其实钉住的是「回扫不能把合法链误杀」—— 守卫改成扫**全部**之后，
        /// 最容易出的新事故是「原本能跑的链开始抛」。
        /// </para>
        /// </summary>
        [Fact]
        public void 重复去重_回扫不误杀合法链()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.LotNo, o.Qty })
                    .OrderBy(r => new object[] { r.Qty })
                    .Distinct()
                    .Distinct()
                    .ToRendered().Sql;

                Assert.Contains("SELECT DISTINCT", sql);
                Assert.EndsWith("ORDER BY \"Qty\"", sql);
            }
        }

        /// <summary>
        /// 去重后追加合法的结果列键 —— 走 <c>OrderBy</c> 入口的那条判据（与回扫是同一份实现）。
        /// </summary>
        [Fact]
        public void 去重后追加结果列键_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.LotNo, o.Qty })
                    .Distinct()
                    .OrderBy(r => new object[] { r.LotNo })
                    .OrderBy(r => new object[] { r.Qty.Desc() })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"LotNo\", \"Qty\" DESC", sql);
            }
        }
    }
}
