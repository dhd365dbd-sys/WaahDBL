using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>「查询表达式里的空串」门禁</b>（P49 静态扫描发现的零覆盖守卫）。
    /// <para>
    /// <b>为什么需要</b>：Oracle 把 <c>''</c> 当 <c>NULL</c>，于是 <c>WHERE x = ''</c> 恒不匹配
    /// （= 与 &lt;&gt; 都是 0 行）。<see cref="EmptyStringComparisonGuard"/> 管的是「比较运算」这一个入口，
    /// <see cref="EmptyStringValueGuard"/> 管的是「即将参数化的常量」另一端 —— 两者是同一类问题的两个出口
    /// （P-01）。后者此前<b>零测试引用</b>，也就是说：它到底拦哪些形态、放行哪些形态，没有任何证据。
    /// </para>
    /// <para>
    /// ★ <b>与「比较」那条的分工</b>（实测确认）：<c>Where(x =&gt; x.Status == "")</c> 先撞的是
    /// <see cref="EmptyStringComparisonGuard"/>（Feature = <c>空字符串比较</c>，它管 <c>= / &lt;&gt;</c> 恒不匹配），
    /// 本守卫管的是<b>其它位置</b>的常量空串（投影、CASE 分支、函数参数……）—— 那些位置空串会变成 NULL，
    /// 表现为「看着有值、实际没有」。两组用例各测一条，别混。
    /// </para>
    /// <para>
    /// <b>语义边界（本组要钉死的三件事）</b>：
    /// <list type="bullet">
    /// <item>不支持空串的方言 + 表达式里的常量 <c>""</c>（非比较位置）⇒ 抛（Feature = <c>空字符串值</c>）；</item>
    /// <item>支持空串的方言 ⇒ 放行（不能过度门禁）；</item>
    /// <item><b>字符串拼接里放行</b>（<c>x.Status + ""</c>）—— 拼出来的是「原值」，语义没变，
    /// 不属于「把 '' 当值」的陷阱。</item>
    /// </list>
    /// </para>
    /// </summary>
    public class EmptyStringValueGuardTests
    {
        private static WaahDBLContext CreateContext(bool supportsEmptyString)
        {
            TestDialect dialect = new TestDialect();
            dialect.Capabilities.SupportsEmptyString = supportsEmptyString;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>不支持空串的方言：表达式里的 <c>""</c> 构建期否决</b>。
        /// <para>
        /// 判据：抛在 <c>ToRendered()</c>（翻译期），报文给出三条出路，且 Feature 固定 ——
        /// 用户按 Feature 就能搜到账本里的解释。
        /// </para>
        /// </summary>
        [Fact]
        public void 不支持空串_常量空串被否决()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(x => new { Tag = "" })
                        .ToRendered();
                });

                Assert.Equal("空字符串值", ex.Feature);
                Assert.Contains("'' 就是 NULL", ex.Message);
                Assert.Contains("直接写 null", ex.Message);
            }
        }

        /// <summary>闭包变量求值成 <c>""</c> 同样要拦（与字面量同一条口径）。</summary>
        [Fact]
        public void 不支持空串_闭包变量求值成空串也被否决()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                string empty = string.Empty;

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(x => new { Tag = empty })
                        .ToRendered();
                });

                Assert.Equal("空字符串值", ex.Feature);
            }
        }

        /// <summary>
        /// <b>字符串拼接里放行</b>：<c>x.Status + ""</c> 拼出来的就是原值，语义没变 ——
        /// 拦它属于过度门禁（会让一段本来正确的跨库代码跑不动）。
        /// </summary>
        [Fact]
        public void 不支持空串_拼接里的空串放行()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => new { Value = x.Status + "" })
                    .ToRendered().Sql;

                Assert.Contains("SELECT", sql);
            }
        }

        /// <summary>
        /// <b>支持空串的方言一律放行</b>（其余四家）—— 门禁只该按能力位裁决，
        /// 不能变成「所有方言都拒绝空串」。
        /// </summary>
        [Fact]
        public void 支持空串_同样写法放行()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => new { Tag = "" })
                    .ToRendered().Sql;

                // 放行 = 真的渲染出一条 SQL（空串在这里是合法的字面量参数）。
                Assert.Contains("@p0", sql);
            }
        }
    }
}
