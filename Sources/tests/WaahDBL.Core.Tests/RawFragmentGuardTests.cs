using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// P82：<c>Sql.Raw&lt;T&gt;</c> 单泛型入口的<b>六条构建期否决</b> + 片段文本装配（<c>RawFragmentWriter</c>）。
    /// <para>
    /// P80 曾用「三通道」（<c>Cond</c> / <c>Number&lt;T&gt;</c> / <c>Value&lt;T&gt;</c>）承载位置语义；
    /// P82 硬切换为单泛型入口 —— 谓词位改由 C# 类型系统天然守卫（<c>Where</c> 要求 <c>bool</c>），
    /// 值位则靠守卫⑥ 守「是不是标量」、靠调用方守「与真实返回类型是否相符」。
    /// </para>
    /// <para>
    /// 与跨方言金样（Dialect 侧）分工：那边验「渲染成什么」，这边验「什么时候<b>不许</b>渲染」。
    /// 每条断言都<b>同时钉 <c>ex.Feature</c></b> —— 只断异常类型的话，翻译器兜底异常
    /// （Feature = "方法调用"）会把六条守卫一起混过去，负向验证也就分不出是哪一层拦的。
    /// </para>
    /// <para>
    /// 六条守卫的<b>次序</b>本身也是被测对象：⓪ 是纯类型判断、最便宜，放最前；
    /// ② 必须在<b>求值之前</b>判，否则
    /// <c>Sql.Raw&lt;bool&gt;("…", Sql.Param("n", x.Qty))</c> 会在 <c>Evaluate</c> 里炸出
    /// "variable 'x' … not defined"（库内部错误），而不是我们那条「实参引用了列」。
    /// </para>
    /// </summary>
    /// <summary>守卫⑥「白名单放行枚举」用例用的枚举（<c>TypeRegistry</c> 把它映射成 int）。</summary>
    public enum RawProbeStatus
    {
        Open = 0,
        Closed = 1
    }

    public class RawFragmentGuardTests
    {
        private static WaahDBLContext Create()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ═══════════ 守卫①：片段文本必须编译期常量 ═══════════

        /// <summary>
        /// 片段来自变量/拼接 ⇒ 构建期抛。
        /// <para>
        /// 判据的由来：片段是「这条语句的 SQL 形态」，形态必须能在代码里一眼看到；
        /// 运行期才拼出来的形态没法在构建期核对，也躲开了本项目「不静默降级」的整套校验。
        /// </para>
        /// </summary>
        [Fact]
        public void 片段不是编译期常量_构建期抛()
        {
            string fragment = "dbo.Fn_Score(lot_no) > 5";

            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>(fragment));
                });

                Assert.Equal("Raw 片段形态", ex.Feature);
                Assert.Contains("编译期常量", ex.Message);
            }
        }

        /// <summary>值位共用同一条片段形态判据（值位片段同样必须是编译期常量）。</summary>
        [Fact]
        public void 值位通道的片段也必须是编译期常量()
        {
            string fragment = "dbo.Fn_Score(lot_no)";

            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Select(x => new { S = Sql.Raw<decimal>(fragment) });
                });

                Assert.Equal("Raw 片段形态", ex.Feature);
                Assert.Contains("Sql.Raw<T>", ex.Message);
            }
        }

        // ═══════════ 守卫②：实参不能引用列 / 必须是载体 ═══════════

        /// <summary>
        /// 实参引用了表的列 ⇒ 构建期抛，且消息必须是「引用了表的列」，
        /// <b>不能</b>是 <c>Expression.Lambda</c> 抛出的作用域异常（那说明判据次序反了：先求值后判）。
        /// </summary>
        [Fact]
        public void 实参引用了列_构建期抛_且是点名实参的那条消息()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > @n", Sql.Param("n", x.Qty)));
                });

                Assert.Equal("Raw 参数值", ex.Feature);
                Assert.Contains("引用了表的列", ex.Message);
                Assert.Contains("第 1 个实参", ex.Message);
            }
        }

        /// <summary>
        /// 「把 null 当成整个载体数组」：<c>null</c> 可转 <c>ParamNode[]</c>，
        /// 于是 <c>Arguments[1]</c> 退化成常量而不是数组字面量。
        /// <b>消息必须点名这个成因</b> —— 否则用户看到的是「期望 params 数组字面量」这种对不上号的话。
        /// </summary>
        [Fact]
        public void 载体列表整体是null_构建期抛_且点名成因()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > 5", null));
                });

                Assert.Equal("Raw 参数值", ex.Feature);
                Assert.Contains("null", ex.Message);
            }
        }

        /// <summary>数组里夹了一个 <c>null</c> 元素 ⇒ 求值得到 null ⇒ 构建期抛（不等到运行期 NRE）。</summary>
        [Fact]
        public void 数组中夹了null元素_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > @a", Sql.Param("a", 1m), null));
                });

                Assert.Equal("Raw 参数值", ex.Feature);
                Assert.Contains("不是参数载体", ex.Message);
                Assert.Contains("第 2 个实参", ex.Message);
            }
        }

        /// <summary>闭包变量是合法值——守卫只拦「引用列」，不能把正常用法一起拦掉。</summary>
        [Fact]
        public void 载体值是闭包变量_正常通过()
        {
            decimal threshold = 5m;

            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("qty > @n", Sql.Param("n", threshold)))
                    .Select(x => x)
                    .ToRendered();

                Assert.Contains("(qty > @n)", rendered.Sql);
                Assert.Single(rendered.Parameters);
                Assert.Equal("@n", rendered.Parameters[0].Name);
                Assert.Equal(5m, rendered.Parameters[0].Value);
            }
        }

        // ═══════════ 守卫② 的求值侧：标记方法 vs 普通方法（P82-s）═══════════
        // 守卫② 只扫「列引用」(ParameterExpression)，管不到「表达式树标记」。
        // 标记误放到载体值位后，会在 Evaluate 里被**真调起来** ⇒ 体内 throw ⇒ 被 DynamicInvoke 包壳。

        /// <summary>
        /// ★ 载体值位误放<b>表达式树标记</b>（<c>Sql.Func.Now()</c>）⇒ 构建期抛，且抛出的必须是
        /// <b>库自己的提示</b>，<b>不是</b> <c>TargetInvocationException</c>。
        /// <para>
        /// 由来（P82-m 缺口 / P82-s 收口）：<c>Evaluate</c> 走
        /// <c>Expression.Lambda(node).Compile().DynamicInvoke()</c>，而 <c>DynamicInvoke</c> 会把
        /// 被调目标抛出的异常包一层 <see cref="TargetInvocationException"/>，外壳文本恒为
        /// 「Exception has been thrown by the target of an invocation.」——
        /// 库自己那句「<c>Sql.Func.* 只能在查询表达式里使用…</c>」被整层掩盖，
        /// 读起来像「库没给出报错原因」。
        /// </para>
        /// <para>
        /// 断言方式本身就是判据：<c>Assert.Throws&lt;…&gt;</c> 要求 <b>精确类型</b>，
        /// 若仍抛 <c>TargetInvocationException</c>，本用例必红。
        /// </para>
        /// <para>
        /// ★ <b>D213 起提前了一层</b>：现在 <c>Evaluate</c> 在编译执行之前先扫一遍表达式树，
        /// 发现查询标记就直接抛（<c>Feature = "表达式求值"</c>）—— 根本不会真的调用到桩上，
        /// 也就没有 <c>TargetInvocationException</c> 可剥。因此断言从
        /// <c>InvalidOperationException</c> +「只能在查询表达式里使用」改为
        /// <c>NotSupportedException</c> +「查询标记」。
        /// <b>不变的是这条用例的判据</b>：报错必须来自本库、且说清原因。
        /// </para>
        /// </summary>
        [Fact]
        public void 载体值位误放表达式树标记_抛库自己的提示_而不是TargetInvocationException()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > @p", Sql.Param("p", Sql.Func.Now())));
                });

                Assert.Equal("表达式求值", ex.Feature);
                Assert.Contains("查询标记", ex.Message);
                Assert.DoesNotContain("target of an invocation", ex.Message);
            }
        }

        /// <summary>
        /// ★ 对照组（P82-s）：载体值位放<b>普通静态方法</b>是<b>合法</b>用法 —— 它会被如实求值采用。
        /// <para>
        /// 这一格是「只解包」这条修法的边界：若有人图省事改为「非字面量载体一律拦下」，
        /// 本用例会变红 —— 那正是<b>不能</b>误伤的那类写法（载体值可以是任意求值表达式）。
        /// </para>
        /// </summary>
        [Fact]
        public void 载体值位放普通静态方法_被如实求值采用()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("qty > @p", Sql.Param("p", RawCarrierHelper.Next())))
                    .Select(x => x)
                    .ToRendered();

                Assert.Contains("(qty > @p)", rendered.Sql);
                Assert.Single(rendered.Parameters);
                Assert.Equal("@p", rendered.Parameters[0].Name);
                Assert.Equal(7, rendered.Parameters[0].Value);
            }
        }

        // ═══════════ 守卫③：载体名必须合法 ═══════════

        /// <summary>空名 ⇒ 构建期抛（名字是片段 ↔ 载体之间唯一的连接键，空了就没法核对）。</summary>
        [Fact]
        public void 载体名为空_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > @n", Sql.Param(null, 1m)));
                });

                Assert.Equal("Raw 参数名", ex.Feature);
                Assert.Contains("没有名字", ex.Message);
            }
        }

        /// <summary>
        /// 载体名形如 <c>p0</c> ⇒ 撞上渲染期给常规参数自动编号的空间
        /// （<c>@p0</c> / <c>@p1</c> …）。同名不同值 = 静默串值，故构建期否决。
        /// </summary>
        [Fact]
        public void 载体名撞常规参数空间_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > @p0", Sql.Param("p0", 1m)));
                });

                Assert.Equal("Raw 参数名", ex.Feature);
                Assert.Contains("p0", ex.Message);
                Assert.Contains("常规参数空间", ex.Message);
            }
        }

        /// <summary>名字里带字母的（<c>p_qty</c> / <c>raw0</c>）不属编号空间，必须放行。</summary>
        [Fact]
        public void 载体名以p开头但非纯数字_正常通过()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("qty > @p_qty", Sql.Param("p_qty", 1m)))
                    .Select(x => x)
                    .ToRendered();

                Assert.Contains("(qty > @p_qty)", rendered.Sql);
            }
        }

        /// <summary>
        /// 同一次调用里登记两条同名载体 ⇒ 构建期抛（值会互相覆盖）。
        /// <para>
        /// ★ 与「片段里重复引用同一个名字」是<b>两件事</b>：后者合法（一个值用多处，
        /// 载体只登记一条），前者是登记冗余。
        /// </para>
        /// </summary>
        [Fact]
        public void 同一次调用登记两条同名载体_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > @q", Sql.Param("q", 1m), Sql.Param("q", 2m)));
                });

                Assert.Equal("Raw 参数名", ex.Feature);
                Assert.Contains("同名载体", ex.Message);
            }
        }

        // ═══════════ 守卫④：占位符 ↔ 载体 必须双向对得上 ═══════════

        /// <summary>
        /// 片段里写了 <c>@n</c> 却没登记载体 ⇒ 构建期抛。
        /// 不拦的话它会原样渲染成裸文本 <c>(qty > @n)</c>，参数清单里 0 条 —— 执行期才炸。
        /// </summary>
        [Fact]
        public void 片段里有占位符但没给载体_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > @n"));
                });

                Assert.Equal("Raw 占位符", ex.Feature);
                Assert.Contains("@n", ex.Message);
            }
        }

        /// <summary>给了载体却没在片段里出现 ⇒ 构建期抛（这个值永远不会被用到）。</summary>
        [Fact]
        public void 给了载体但片段里没占位符_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > 5", Sql.Param("n", 1m)));
                });

                Assert.Equal("Raw 占位符", ex.Feature);
                Assert.Contains("不会被用到", ex.Message);
            }
        }

        /// <summary>
        /// 名字大小写必须逐字一致（<c>@Qty</c> vs 载体 <c>qty</c> 是两个名字）。
        /// 这里断言它<b>被拦</b>而不是被折叠 —— 折叠会把「用户写错大小写」这条真错误藏起来。
        /// </summary>
        [Fact]
        public void 名字大小写不一致_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("qty > @Qty", Sql.Param("qty", 1m)));
                });

                Assert.Equal("Raw 占位符", ex.Feature);
                Assert.Contains("@Qty", ex.Message);
            }
        }

        /// <summary>
        /// <c>@@变量</c>（系统变量）不是参数占位 ⇒ 不该被要求配载体。
        /// 这是扫描器「排 <c>@@</c>」这条规则的回归网：摘掉它，本用例会因「用到了 @version 但没有载体」变红。
        /// </summary>
        [Fact]
        public void 系统变量不被当成占位符_正常通过()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("@@version IS NOT NULL AND qty > @n", Sql.Param("n", 1m)))
                    .Select(x => x)
                    .ToRendered();

                Assert.Contains("(@@version IS NOT NULL AND qty > @n)", rendered.Sql);
                Assert.Single(rendered.Parameters);
            }
        }

        // ═══════════ 守卫⑤：引号 / 注释区内不得出现与载体同名的占位符 ═══════════

        /// <summary>
        /// 字符串字面量里出现与载体同名的 <c>@n</c> ⇒ 构建期抛。
        /// <para>
        /// 渲染期的替换是朴素 <c>string.Replace</c>，看不见上下文 —— 它会把这个字面量里的
        /// <c>@n</c> 一并改写成参数前缀（Oracle 下 <c>'@n'</c> 静默变 <c>':n'</c>，直接改了用户的字符串内容）。
        /// 这一格渲染期拦不住，只能在构建期拦。
        /// </para>
        /// </summary>
        [Fact]
        public void 字符串字面量里出现同名占位符_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Where(x => Sql.Raw<bool>("status = '@n' OR qty > @n", Sql.Param("n", "X")));
                });

                Assert.Equal("Raw 片段字面量", ex.Feature);
                Assert.Contains("字符串", ex.Message);
            }
        }

        /// <summary>字面量里的 <c>@</c> 只要<b>不与载体同名</b>就不受影响（如邮箱），必须放行。</summary>
        [Fact]
        public void 字面量里的at不与载体同名_正常通过()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("mail = 'a@b.com' AND qty > @n", Sql.Param("n", 1m)))
                    .Select(x => x)
                    .ToRendered();

                Assert.Contains("(mail = 'a@b.com' AND qty > @n)", rendered.Sql);
            }
        }

        // ═══════════ 守卫⑥：泛型实参 T 必须在值类型白名单内（P82 新增）═══════════

        /// <summary>
        /// 容器类型冒充标量位 ⇒ 构建期抛。
        /// <para>
        /// P82 实测：<c>Sql.Raw&lt;IEnumerable&lt;int&gt;&gt;</c> <b>编译期能过</b>，
        /// 且渲染产出与合法格<b>逐字相同</b> —— 它不提供任何能力，只提供「误用而不自知」。
        /// </para>
        /// </summary>
        [Fact]
        public void 值类型是容器_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Select(x => new { S = Sql.Raw<IEnumerable<int>>("dbo.Fn_Score(id)") });
                });

                Assert.Equal("Raw 值类型", ex.Feature);
                Assert.Contains("IEnumerable", ex.Message);
            }
        }

        /// <summary>
        /// <c>char</c> ⇒ 构建期抛。
        /// <para>
        /// 由来：P80 的 <c>Number&lt;char&gt;</c> 曾因 <c>char : INumber&lt;char&gt;</c> 混进数字通道。
        /// 换成单泛型入口后，靠白名单把它挡回去。
        /// </para>
        /// </summary>
        [Fact]
        public void 值类型是char_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Select(x => new { S = Sql.Raw<char>("dbo.Fn_Label(id)") });
                });

                Assert.Equal("Raw 值类型", ex.Feature);
                // 消息里报的是 CLR 类型名（typeof(char).Name == "Char"），不是 C# 别名。
                Assert.Contains("Char", ex.Message);
            }
        }

        /// <summary>自定义类 ⇒ 构建期抛（白名单制：表外一律否决，不猜）。</summary>
        [Fact]
        public void 值类型是自定义类_构建期抛()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Select(x => new { S = Sql.Raw<System.Text.StringBuilder>("dbo.Fn_Label(id)") });
                });

                Assert.Equal("Raw 值类型", ex.Feature);
                Assert.Contains("StringBuilder", ex.Message);
            }
        }

        /// <summary>
        /// 消息必须点名两条出路（本项目口径：报错文案也是产品面）。
        /// </summary>
        [Fact]
        public void 值类型不在白名单_消息给出两条出路()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    // D184 / P37：uint、ulong、byte、sbyte、ushort 都已进白名单，
                    // 反例改用 char（没有任何跨方言的公共载体）。
                    db.From<OrderProbe>().Select(x => new { S = Sql.Raw<char>("dbo.Fn_Score(id)") });
                });

                Assert.Equal("Raw 值类型", ex.Feature);
                Assert.Contains("受支持的值类型", ex.Message);
                Assert.Contains("db.Ado.SqlQuery", ex.Message);
            }
        }

        /// <summary>白名单内的标量必须放行。</summary>
        [Fact]
        public void 值类型是白名单标量_正常通过()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Select(x => new { S = Sql.Raw<decimal>("dbo.Fn_Score(id)") })
                    .ToRendered();

                Assert.Contains("(dbo.Fn_Score(id))", rendered.Sql);
            }
        }

        /// <summary>
        /// 白名单的两个<b>特例</b>：<c>DateTimeOffset</c> 与 <c>TimeSpan</c> 推不出 <c>DbType</c>、
        /// 不在 <c>TypeRegistry</c> 里，但作为<b>值位</b>类型是 SQL 标准标量，故放行。
        /// </summary>
        [Fact]
        public void 值类型是DateTimeOffset与TimeSpan_正常通过()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Select(x => new { A = Sql.Raw<DateTimeOffset>("t1"), B = Sql.Raw<TimeSpan>("t2") })
                    .ToRendered();

                Assert.Contains("(t1)", rendered.Sql);
                Assert.Contains("(t2)", rendered.Sql);
            }
        }

        /// <summary>
        /// <c>Nullable&lt;T&gt;</c> 剥皮后再判（与 <c>TypeRegistry</c> 同口径）：
        /// 值位类型是 <c>decimal?</c> 还是 <c>decimal</c> 由列定义决定，不由 CLR 外壳决定。
        /// </summary>
        [Fact]
        public void 值类型是可空标量_正常通过()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Select(x => new { S = Sql.Raw<decimal?>("dbo.Fn_Score(id)") })
                    .ToRendered();

                Assert.Contains("(dbo.Fn_Score(id))", rendered.Sql);
            }
        }

        /// <summary>枚举按 <c>int</c> 映射，属白名单内。</summary>
        [Fact]
        public void 值类型是枚举_正常通过()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Select(x => new { S = Sql.Raw<RawProbeStatus>("status") })
                    .ToRendered();

                Assert.Contains("(status)", rendered.Sql);
            }
        }

        // ═══════════ 零载体：纯文本片段 ═══════════

        /// <summary>
        /// 零载体的片段 = 纯文本逃生口（不扫、不参数化、原样透传）。
        /// 这是方言专有语法（MySQL 用户变量、Oracle 的 <c>:=</c>）的唯一出路。
        /// </summary>
        [Fact]
        public void 零载体的纯文本片段_正常通过()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("qty > 5 AND ext->>'k' = 'v'"))
                    .Select(x => x)
                    .ToRendered();

                Assert.Contains("(qty > 5 AND ext->>'k' = 'v')", rendered.Sql);
                Assert.Empty(rendered.Parameters);
            }
        }

        // ═══════════ 渲染期装配：括号 + 前缀替换 + 长名优先 ═══════════

        /// <summary>片段一律套括号（谓词位与值位都靠它挡住运算符优先级）。</summary>
        [Fact]
        public void 片段装配_一律带括号()
        {
            List<ParamNode> parameters = new List<ParamNode>();

            Assert.Equal("(a = 1)", RawFragmentWriter.Render("a = 1", parameters, "@"));
            Assert.Equal("((a = 1))", RawFragmentWriter.Render("(a = 1)", parameters, "@"));
        }

        /// <summary>
        /// 替换按名字<b>长度降序</b>：短名是长名前缀时（<c>q1</c> / <c>q10</c>），
        /// 必须先换长的那条，否则短名会抢先吃掉长名的开头。
        /// </summary>
        [Fact]
        public void 片段装配_长名先替换_不被短名截断()
        {
            List<ParamNode> parameters = new List<ParamNode>();
            for (int i = 0; i <= 10; i++)
            {
                parameters.Add(new ParamNode("q" + i, i, null, null, null, null));
            }

            Assert.Equal(
                "(f(:q1, :q10))",
                RawFragmentWriter.Render("f(@q1, @q10)", parameters, ":"));
        }

        /// <summary>
        /// 前缀替换<b>不得</b>退化成「全量 @ → :」：片段里的 <c>@@变量</c> 与字符串字面量中的 <c>@</c>
        /// 都不是参数占位，动了就是改用户的 SQL。
        /// </summary>
        [Fact]
        public void 片段装配_非占位符的at符号不被改动()
        {
            List<ParamNode> parameters = new List<ParamNode>();
            parameters.Add(new ParamNode("q", 1, null, null, null, null));

            Assert.Equal(
                "(mail = 'a@b.com' AND @@version IS NOT NULL AND n > :q)",
                RawFragmentWriter.Render("mail = 'a@b.com' AND @@version IS NOT NULL AND n > @q", parameters, ":"));
        }

        /// <summary>没有登记的占位符（拼错的 <c>@w</c>）原样留着 —— 不猜、不静默改写。</summary>
        [Fact]
        public void 片段装配_未登记的占位符原样保留()
        {
            List<ParamNode> parameters = new List<ParamNode>();
            parameters.Add(new ParamNode("q", 1, null, null, null, null));

            Assert.Equal("(a > :q AND b > @w)", RawFragmentWriter.Render("a > @q AND b > @w", parameters, ":"));
        }
    }

    /// <summary>
    /// P82-s 对照组用的<b>普通静态方法</b>：它<b>不是</b>本库的表达式树标记，
    /// 放进 <c>Sql.Param</c> 的值位应当被如实求值采用
    /// （对照：<c>Sql.Func.Now()</c> 这类标记会被库拒绝，见
    /// <c>载体值位误放表达式树标记_抛库自己的提示_而不是TargetInvocationException</c>）。
    /// </summary>
    internal static class RawCarrierHelper
    {
        public static int Next()
        {
            return 7;
        }
    }
}
