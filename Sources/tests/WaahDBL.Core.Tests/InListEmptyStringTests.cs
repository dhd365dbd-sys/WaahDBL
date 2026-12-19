using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>IN 列表里的空串必须在构建期挡住</b>（B31 / D314）。
    /// <para>
    /// <b>缺陷</b>：<c>BuildIn</c> 的元素循环只拦 <c>null</c>（"IN (NULL) 恒不匹配"），
    /// 不拦 <c>""</c> —— 而在 Oracle 上 <c>""</c> <b>就是</b> NULL，同一类陷阱的第二条腿。
    /// </para>
    /// <para>
    /// <b>后果比「丢数据」更狠</b>：
    /// </para>
    /// <list type="bullet">
    /// <item><c>col IN (NULL,'A')</c> 正面形式 <b>侥幸正确</b>（UNKNOWN OR TRUE = TRUE）；</item>
    /// <item><c>NOT (col IN (NULL,'A'))</c> 对<b>每一行</b>都得 UNKNOWN ⇒ <b>整表 0 行，不报错</b>。</item>
    /// </list>
    /// <para>
    /// 而 <c>!names.Contains(x.Col)</c> 正是「排除名单」的典型写法 ——
    /// 同一份代码正着写对、反着写错，比彻底错更难发现。
    /// </para>
    /// <para>
    /// <b>对照</b>：<c>x.Name == ""</c> 早在 D186 就被构建期拦下；
    /// 同一个陷阱两种写法、一个抛一个静默。
    /// </para>
    /// </summary>
    public class InListEmptyStringTests
    {
        private const string Feature = "IN 列表空串";

        /// <summary>模拟 Oracle：没有空字符串概念。</summary>
        private static WaahDBLContext CreateOracleLike()
        {
            TestDialect dialect = new TestDialect();
            dialect.Capabilities.SupportsEmptyString = false;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };
            return new WaahDBLContext(options);
        }

        /// <summary>模拟其余四家：支持空字符串（行为必须<b>不变</b>）。</summary>
        private static WaahDBLContext CreateEmptyStringCapable()
        {
            TestDialect dialect = new TestDialect();
            dialect.Capabilities.SupportsEmptyString = true;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>否定形式 <c>!names.Contains(x.Col)</c> ⇒ 抛</b>（这是最危险的那一种写法）。
        /// </summary>
        [Fact]
        public void 否定Contains_集合含空串_抛()
        {
            using (WaahDBLContext db = CreateOracleLike())
            {
                string[] names = new[] { "", "A" };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Where(o => !names.Contains(o.LotNo))
                        .ToRendered();
                });

                Assert.Equal(Feature, ex.Feature);
            }
        }

        /// <summary>
        /// <b>正面形式 <c>names.Contains(x.Col)</c> 同样抛</b>。
        /// <para>
        /// 正向虽然「侥幸正确」，但那是**偶然**——一旦集合再加一个元素、或者被人改成 NOT，
        /// 就变成静默 0 行。构建期一律拒绝，口径才一致。
        /// </para>
        /// </summary>
        [Fact]
        public void 正面Contains_集合含空串_也抛()
        {
            using (WaahDBLContext db = CreateOracleLike())
            {
                string[] names = new[] { "", "A" };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Where(o => names.Contains(o.LotNo))
                        .ToRendered();
                });

                Assert.Equal(Feature, ex.Feature);
            }
        }

        /// <summary>
        /// <b><c>x.Col.In(集合)</c> 写法同样抛</b>（三种入口都走 <c>BuildIn</c>）。
        /// </summary>
        [Fact]
        public void In扩展方法_集合含空串_抛()
        {
            using (WaahDBLContext db = CreateOracleLike())
            {
                List<string> names = new List<string> { "A", "" };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Where(o => o.LotNo.In(names))
                        .ToRendered();
                });

                Assert.Equal(Feature, ex.Feature);
            }
        }

        /// <summary>
        /// <b>非空集合不受影响</b>：照常渲染出 IN，且参数个数正确。
        /// <para>这条防「一刀切」——守卫只该拒绝空串元素。</para>
        /// </summary>
        [Fact]
        public void 非空集合_正常渲染()
        {
            using (WaahDBLContext db = CreateOracleLike())
            {
                string[] names = new[] { "A", "B" };

                string sql = db.From<OrderProbe>("o")
                    .Where(o => !names.Contains(o.LotNo))
                    .ToRendered().Sql;

                Assert.Contains("NOT", sql);
                Assert.Contains("IN (", sql);
            }
        }

        /// <summary>
        /// <b>支持空字符串的四家行为不变</b>：同一个集合照常渲染。
        /// <para>
        /// 这条是「只在 Oracle 触发」的直接证据 —— 也是「四家回归全绿、Oracle 静默错」
        /// 这类缺陷的护栏：修 Oracle 侧不能把其余四家一起改了。
        /// </para>
        /// </summary>
        [Fact]
        public void 支持空串的方言_不受影响()
        {
            using (WaahDBLContext db = CreateEmptyStringCapable())
            {
                string[] names = new[] { "", "A" };

                string sql = db.From<OrderProbe>("o")
                    .Where(o => !names.Contains(o.LotNo))
                    .ToRendered().Sql;

                Assert.Contains("IN (", sql);
            }
        }
    }
}
