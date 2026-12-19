using System;
using System.Collections.Generic;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>与「值为 null 的变量」比较时必须渲染成 <c>IS NULL</c></b>（V90）。
    /// <para>
    /// <b>此前是什么样</b>：判据只看<b>字面量</b> <c>null</c>，所以
    /// <c>string s = null; ...Where(x =&gt; x.Status == s)</c> 会渲染成
    /// <c>"status" = @p0</c>（参数值 NULL）—— SQL 三值逻辑让整条 WHERE 恒不成立，
    /// <b>静默返回空集</b>。而这正是「按可选筛选项查询」最常见的写法：
    /// </para>
    /// <code>
    /// string status = filter.Status;   // 可能是 null
    /// db.From&lt;Order&gt;().Where(o =&gt; o.Status == status)
    /// </code>
    /// <para>
    /// C# 语义里 <c>null == null</c> 是 true，SQL 里 <c>col = NULL</c> 是 UNKNOWN ——
    /// 两者不是同一个答案。翻译器自己的注释早就写着「直译会让『查无此人』变成『永远查不到』」，
    /// 只是这条判据没覆盖到变量，属于<b>承诺了但没做到</b>。
    /// </para>
    /// </summary>
    public class NullVariableComparisonTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static string RenderWhere(Func<WaahDBLContext, string> render)
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                return render(db);
            }
        }

        /// <summary>核心修复：闭包变量为 null ⇒ <c>IS NULL</c>，不发参数。</summary>
        [Fact]
        public void 变量为null_等于号渲染IS_NULL()
        {
            string status = null;

            string sql = RenderWhere(db => db.From<OrderProbe>()
                .Where(o => o.Status == status)
                .ToRendered().Sql);

            Assert.Contains("\"status\" IS NULL", sql);
            Assert.DoesNotContain("= @p0", sql);
        }

        /// <summary>反向：变量为 null 且用 <c>!=</c> ⇒ <c>IS NOT NULL</c>。</summary>
        [Fact]
        public void 变量为null_不等号渲染IS_NOT_NULL()
        {
            string status = null;

            string sql = RenderWhere(db => db.From<OrderProbe>()
                .Where(o => o.Status != status)
                .ToRendered().Sql);

            Assert.Contains("\"status\" IS NOT NULL", sql);
        }

        /// <summary>成员访问链（<c>filter.Status</c>）为 null 时的行为必须一致 —— 这是最贴近真实用法的形态。</summary>
        [Fact]
        public void 成员链为null_同样渲染IS_NULL()
        {
            FilterProbe filter = new FilterProbe();

            string sql = RenderWhere(db => db.From<OrderProbe>()
                .Where(o => o.Status == filter.Status)
                .ToRendered().Sql);

            Assert.Contains("\"status\" IS NULL", sql);
        }

        /// <summary>反向断言：变量<b>非</b> null 时必须仍然是参数化比较（别把判据写成恒真）。</summary>
        [Fact]
        public void 变量非null_仍然参数化()
        {
            string status = "New";

            string sql = RenderWhere(db => db.From<OrderProbe>()
                .Where(o => o.Status == status)
                .ToRendered().Sql);

            Assert.Contains("\"status\" = @p0", sql);
            Assert.DoesNotContain("IS NULL", sql);
        }

        /// <summary>
        /// 反向断言：<b>两侧都是 null</b> 时不改写。SQL 里没有与
        /// <c>nullVar == otherNullVar</c>（C# 恒 true）等价的形态，
        /// 假装成 <c>IS NULL</c> 反而会引入新的错值 —— 保持原样，由用户自己写清。
        /// </summary>
        [Fact]
        public void 两侧都是null_不改写()
        {
            string left = null;
            string right = null;

            string sql = RenderWhere(db => db.From<OrderProbe>()
                .Where(o => left == right)
                .ToRendered().Sql);

            Assert.DoesNotContain("IS NULL", sql);
        }

        /// <summary>
        /// <b>安全阀</b>：判据不许在构建期求值<b>查询链</b>。
        /// 右侧是不含 lambda 参数的子查询（<c>db.From&lt;U&gt;().Sum(…)</c>）——
        /// 如果实现对任意「可求值表达式」都 <c>Compile().DynamicInvoke()</c>，
        /// 一次 <c>ToRendered()</c> 就会<b>真的去查一次数据库</b>。
        /// 这条用例断言：渲染过程一条 SQL 都没发出去。
        /// </summary>
        [Fact]
        public void 子查询右侧_构建期不触发数据库()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                try
                {
                    db.From<OrderProbe>()
                        .Where(o => o.Qty == db.From<OrderProbe>((string)null).Sum(p => p.Qty))
                        .ToRendered();
                }
                catch (NotSupportedException)
                {
                    // 该形态是否受支持不在本用例范围；关键是**不许偷偷执行**。
                }

                Assert.Empty(connection.SqlLog);
            }
        }

        private sealed class FilterProbe
        {
            public string Status { get; set; }
        }
    }
}
