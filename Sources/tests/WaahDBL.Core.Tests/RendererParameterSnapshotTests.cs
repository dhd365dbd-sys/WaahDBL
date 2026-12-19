using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// P13 / Bug3 回归：<c>RenderedSql.Parameters</c> 不得是渲染器内部<b>复用列表</b>的活引用。
    /// <para>
    /// 渲染器实例在 Context 上<b>被缓存复用</b>（<c>WaahDBLContext</c> 注释：「渲染器持有缓冲与参数表，
    /// 一次 Context 生命周期内复用同一个实例」）。修复前 <c>Render()</c> 开头走
    /// <c>_parameters.Clear()</c>，而 <c>RenderedSql</c>（<b>公开类型</b>，<c>Parameters</c> 是公开属性）
    /// 直接持有<b>同一个 List 实例</b> ⇒ 同 Context 内<b>第二次渲染会就地清空并重填</b>
    /// 第一次已经交出去的参数表 —— 即「静默错参数」。
    /// </para>
    /// <para>
    /// 这是项目笔记「渲染器重入」那条教训的<b>第二次成立</b>：<c>_shape</c> 已被 P1a 改成局部变量，
    /// <c>_parameters</c> 当时漏掉了。修法与同文件里 <c>_sql = new SqlWriter(…)</c> 的既有写法一致 ——
    /// 每次渲染换<b>新实例</b>，而不是 Clear 复用。
    /// </para>
    /// <para>
    /// 为什么此前没露出来：库内执行路径都是「渲染一次 → 立刻消费参数建 <c>DbParameter</c>」，
    /// 中间没有第二次渲染。但只要有人<b>把 <c>RenderedSql</c> 存起来</b>（<c>ToRendered()</c> 正是为此存在），
    /// 或者在两次渲染之间做别的事，参数就会被换掉。
    /// </para>
    /// </summary>
    public class RendererParameterSnapshotTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 连续两次渲染_先交出的参数表不被篡改()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql first = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo })
                    .Values(new OrderProbe { LotNo = "FIRST" })
                    .ToRendered();

                RenderedSql second = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo })
                    .Values(new OrderProbe { LotNo = "SECOND" })
                    .ToRendered();

                // 修复前：first.Parameters 与 second.Parameters 是同一个 List，first 会读到 "SECOND"。
                Assert.Equal("FIRST", first.Parameters[0].Value);
                Assert.Equal("SECOND", second.Parameters[0].Value);
                Assert.Single(first.Parameters);
            }
        }

        [Fact]
        public void 连续两次渲染_查询链的参数表也不被篡改()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql a = db.From<OrderProbe>()
                    .Where(o => o.Status == "A")
                    .ToRendered();

                RenderedSql b = db.From<OrderProbe>()
                    .Where(o => o.Status == "B")
                    .ToRendered();

                Assert.Equal("A", a.Parameters[0].Value);
                Assert.Equal("B", b.Parameters[0].Value);
            }
        }

        [Fact]
        public void 先渲染再执行另一条语句_先交出的参数表不被清空()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql snapshot = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty })
                    .Values(new OrderProbe { LotNo = "SNAP", Qty = 5m })
                    .ToRendered();

                // 中间插一次完全不同的渲染（列数也不同）。
                db.From<OrderProbe>().Where(o => o.Id == 7).ToRendered();

                Assert.Equal(2, snapshot.Parameters.Count);
                Assert.Equal("SNAP", snapshot.Parameters[0].Value);
                Assert.Equal(5m, snapshot.Parameters[1].Value);
            }
        }
    }
}
