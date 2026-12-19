using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 排序的「形态 + 方向 + NULL 排位」标记（W32 / Q32 / V36 定版；<b>V46 起排序在投影链</b>）。
    /// <para>
    /// 排序链只有一种形态：<c>OrderBy&lt;表&gt;(x =&gt; new object[]{ … })</c>（源表列）或
    /// <c>OrderBy(r =&gt; …)</c>（结果列），<b>方向与 NULL 排位全部由元素上的
    /// <c>.Asc()</c> / <c>.Desc(NullPosition)</c> 标记给</b>。
    /// </para>
    /// <para>
    /// ★ <b>V46</b>：表链 <c>OrderBy</c> 已退役 ⇒ 每条链先 <c>Select(x =&gt; x)</c> 再排序
    /// （「没有 Select，哪来的 ORDER BY」）。
    /// </para>
    /// <para>
    /// 本文件钉死四件事：① 排序键形态非法（不是编译期数组字面量 / 空数组）构建期抛；
    /// ② 排位非编译期常量构建期抛；③ <see cref="NullPosition.Default"/> 路径零漂移；
    /// ④ 一个数组里的多元素 = 多键（含混向）。
    /// 五方言的渲染写法（原生 NULLS / CASE 改写）由 <c>CrossDialect/23-OrderByNullsPositionTests</c> 覆盖。
    /// </para>
    /// </summary>
    public class OrderByNullsPositionTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────────────── ① 排序键形态 = 编译期数组字面量 ───────────────────────

        [Fact]
        public void 排序键不是数组字面量_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 形态上通过编译（体是 object[] 类型的变量），但不是编译期数组字面量 ⇒ 构建期否决。
                object[] runtimeKeys = new object[] { "x" };

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Select(x => x).OrderBy<OrderProbe>(o => runtimeKeys);
                });

                Assert.Equal("排序键形态", ex.Feature);
                Assert.Contains("编译期数组字面量", ex.Message);
            }
        }

        [Fact]
        public void 排序键是空数组_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Select(x => x).OrderBy<OrderProbe>(o => new object[] { });
                });

                Assert.Equal("排序键形态", ex.Feature);
                Assert.Contains("不能为空", ex.Message);
            }
        }

        // ─────────────────────── ② 方向只有一个来源：元素上的标记 ───────────────────────

        [Fact]
        public void 方向由元素标记给_标记与方法名不再有两套来源()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string ascending = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Asc() })
                    .ToRendered().Sql;

                string descending = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Desc() })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"created_at\"", ascending);
                Assert.EndsWith("ORDER BY \"created_at\" DESC", descending);
            }
        }

        [Fact]
        public void 一个数组里的多个元素_渲染成多个键_可混向()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Desc(), o.LotNo })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"created_at\" DESC, \"lot_no\"", sql);
            }
        }

        // ─────────────────────── ③ NULL 排位必须是编译期常量 ───────────────────────

        [Fact]
        public void 排序的NULL排位不是编译期常量_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NullPosition runtimePosition = NullPosition.First;

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(x => x)
                        .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Asc(runtimePosition) });
                });

                Assert.Equal("排序 NULL 排位", ex.Feature);
                Assert.Contains("编译期常量", ex.Message);
            }
        }

        // ─────────────────────── ④ 默认排位零漂移 ───────────────────────

        [Fact]
        public void 默认排位_写不写Asc标记_渲染结果逐字节相同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string plain = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt })
                    .ToRendered().Sql;

                string bareMarker = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Asc() })
                    .ToRendered().Sql;

                string explicitDefault = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Asc(NullPosition.Default) })
                    .ToRendered().Sql;

                Assert.Equal(plain, bareMarker);
                Assert.Equal(plain, explicitDefault);
            }
        }

        // ─────────────────────── ⑤ 排位真的传到渲染器 ───────────────────────

        [Fact]
        public void 查询级排序_带NULL排位_渲染出NULLS子句()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string first = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Asc(NullPosition.First) })
                    .ToRendered().Sql;

                string last = db.From<OrderProbe>()
                    .Select(x => x)
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Desc(NullPosition.Last) })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"created_at\" NULLS FIRST", first);
                Assert.EndsWith("ORDER BY \"created_at\" DESC NULLS LAST", last);
            }
        }

        [Fact]
        public void 窗口排序_带NULL排位_不再被静默吞掉()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string withoutPosition = db.From<OrderProbe>()
                    .Select(o => new { Rn = Sql.Window.RowNumber(null, o.CreatedAt.Desc()) })
                    .ToRendered().Sql;

                string withPosition = db.From<OrderProbe>()
                    .Select(o => new { Rn = Sql.Window.RowNumber(null, o.CreatedAt.Desc(NullPosition.Last)) })
                    .ToRendered().Sql;

                // 修复前这两条渲染结果逐字节相同（第二个实参根本没被读）。
                Assert.NotEqual(withoutPosition, withPosition);
                Assert.Contains("DESC NULLS LAST", withPosition);
            }
        }

        // ─────────────────────── ⑥ 投影链的两个入口都要认标记 ───────────────────────

        [Fact]
        public void 多表链排序_带NULL排位_渲染出NULLS子句()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Select((o, c) => new { o.Id, CustomerName = c.Name })
                    .OrderBy<OrderProbe>(o => new object[] { o.CreatedAt.Asc(NullPosition.First) })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"o\".\"created_at\" NULLS FIRST", sql);
            }
        }

        [Fact]
        public void 集合运算后排序_带NULL排位_渲染出NULLS子句()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.LotNo });
                var b = db.From<OrderProbe>().Select(o => new { o.LotNo });

                string sql = a.Union(b)
                    .OrderBy(x => new object[] { x.LotNo.Asc(NullPosition.First) })
                    .ToRendered().Sql;

                // ★ V84：compound 结尾的排序项是裸列名，不再带 "sq" 限定符。
                Assert.EndsWith("ORDER BY \"LotNo\" NULLS FIRST", sql);
            }
        }
    }
}
