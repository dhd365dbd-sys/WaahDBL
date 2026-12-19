using System;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 构建期<b>求值</b>一条含查询标记的表达式时，必须给出针对性报文（D213）。
    /// <para>
    /// 背景：<c>Sql.Func.*</c> / <c>Sql.Case</c> / <c>Sql.Default</c> / <c>Sql.Raw</c> 都是「翻译期才生效」的桩，
    /// 正常运行路径由 <c>VisitMethodCall</c> 识别，永远不会被执行。但如果整段表达式<b>不引用任何列</b>
    /// （<c>Sql.Func.Substring("ABCDEF", 1, 3).Length</c>），它会落入「常量求值」分支 —— 编译并执行，
    /// 命中桩，抛出「运行期被调用说明误用」。
    /// </para>
    /// <para>
    /// 那句报文恰好<b>指错方向</b>：用户就写在查询表达式里。真正的问题是「这段不引用列，被当常量了」。
    /// </para>
    /// </summary>
    public class QueryMarkerEvaluationTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 常量表达式里嵌标记_报文指向没引用列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(x => new { V = Sql.Func.Substring("ABCDEF", 1, 3).Length })
                        .ToRendered();
                });

                Assert.Equal("表达式求值", error.Feature);
                Assert.Contains("没有引用任何列", error.Message);

                // 关键：不能再出现那句会把人引向「我是不是在查询外调用了」的旧文案。
                Assert.DoesNotContain("运行期被调用", error.Message);
            }
        }

        [Fact]
        public void 常量表达式里嵌Case标记_同样拦下()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(x => new { V = Sql.CaseWhen(1 > 0, "A").End().Length })
                        .ToRendered();
                });
            }
        }

        // ───────────── 反向：守卫不能误伤正常路径 ─────────────

        [Fact]
        public void 引用列的标记_照常翻译()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => new { V = Sql.Func.Length(x.LotNo) })
                    .ToRendered().Sql;

                Assert.Contains("LEN", sql.Replace("LENGTH", "LEN"));
            }
        }

        /// <summary>
        /// <c>Sql.Param</c> 是<b>真工厂</b>（返回 <see cref="ParamNode"/>），不是标记 ——
        /// 守卫若把它一起拦下，<c>Sql.Raw</c> 的参数位会当场失效（P79 踩过）。
        /// </summary>
        [Fact]
        public void SqlParam不被当成标记()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("qty > @a", Sql.Param("a", 1m)))
                    .ToRendered().Sql;

                Assert.Contains("@a", sql);
            }
        }
    }
}
