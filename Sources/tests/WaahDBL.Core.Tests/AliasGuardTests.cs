using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>表别名必须是单个标识符</b>（B19）。
    /// <para>
    /// <b>缺陷</b>：<c>db.From&lt;T&gt;("a.b")</c> / <c>db["a b"]</c> 这类别名此前<b>不做校验</b>。
    /// 别名会被整体加引号渲染（<c>[a.b]</c> / <c>"a b"</c>），于是它变成一个
    /// <b>名字里含点号/空格的表</b>，而不是「schema 限定」或「两个词」——
    /// 渲染不报错，数据库要到运行期才说「对象不存在」。
    /// </para>
    /// <para>
    /// <b>修法</b>：两处收口 ——
    /// ① <c>TableSlot</c> 全参私有构造（三个公开构造都委托到它 ⇒ 表位入口全覆盖）；
    /// ② <c>QueryBuilder(context, alias)</c>（字符串别名入口，不经 TableSlot）。
    /// 判据复用 <c>IdentifierGuard.EnsureAlias</c>（已用于 <c>db.Table</c> / <c>TempTable.As</c>）。
    /// </para>
    /// </summary>
    public class AliasGuardTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };
            return new WaahDBLContext(options);
        }

        /// <summary>断言是 <c>ArgumentException</c> 且报文说了「别名」（而不是别的原因）。</summary>
        private static void AssertAliasRejected(Action action)
        {
            ArgumentException ex = Assert.Throws<ArgumentException>(action);
            Assert.Contains("别名", ex.Message);
        }

        /// <summary>
        /// <b><c>db.From&lt;T&gt;("a.b")</c> ⇒ 抛</b>：点号让人以为是 schema 限定，
        /// 实际会被整体加引号渲染成一个「名字里带点」的表。
        /// </summary>
        [Fact]
        public void From单表_别名含点号_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                AssertAliasRejected(delegate { db.From<OrderProbe>("a.b"); });
            }
        }

        /// <summary><b><c>db["a b"]</c> ⇒ 抛</b>：空格同理（走 <c>TableSlot.Physical</c>）。</summary>
        [Fact]
        public void 索引器取表位_别名含空格_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 索引器返回 TableSlot，不能单独作语句；用 Assert.NotNull 消耗返回值
                // （守卫在构造里抛，所以这一句实际执行不到）。
                AssertAliasRejected(delegate { Assert.NotNull(db["a b"]); });
            }
        }

        /// <summary>
        /// <b>多表链的别名同样被拦</b>：<c>db.From&lt;A,B&gt;("a.b", "c")</c>。
        /// <para>
        /// 这条是「同一个不变式多个入口」的必查项 —— 如果多表链自己存别名、不造
        /// <c>TableSlot</c>，那第一处收口就覆盖不到它。
        /// </para>
        /// </summary>
        [Fact]
        public void From多表_别名含点号_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                AssertAliasRejected(delegate { db.From<OrderProbe, RefundProbe>("a.b", "c"); });
            }
        }

        /// <summary>
        /// <b>合法别名不误杀</b>：字母、数字、下划线、<c>$</c>、<c>#</c>、<c>@</c>、Unicode 字母。
        /// <para>
        /// 这条防「一刀切」—— 守卫只该拒绝「不是单个标识符」的字符串。
        /// </para>
        /// </summary>
        [Fact]
        public void 合法别名_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 不应抛（构造即完成校验）。
                db.From<OrderProbe>("o");
                db.From<OrderProbe>("t_1");
                db.From<OrderProbe>("$o");
                db.From<OrderProbe>("#o");
                db.From<OrderProbe>("@o");
                db.From<OrderProbe>("订单");

                Assert.NotNull(db["x"]);
                db.From<OrderProbe, RefundProbe>("o", "r");
            }
        }
    }
}
