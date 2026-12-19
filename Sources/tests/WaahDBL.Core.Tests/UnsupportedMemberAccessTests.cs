using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>列属性上的成员访问</b>（<c>x.Name.Length</c> / <c>x.CreatedAt.Year</c>）的构建期否决（V81d）。
    /// <para>
    /// <b>修前是什么样</b>：<c>VisitMember</c> 只认「<c>node.Expression</c> 是 lambda 参数」这一层
    /// （<c>x.Name</c>），两层成员（<c>x.Name.Length</c>）落到 <c>Evaluate(node)</c> 兜底；
    /// <c>Expression.Lambda(node).Compile()</c> 因为 <c>x</c> 成了自由参数抛
    /// <c>InvalidOperationException: variable 'x' of type 'PpLotDetail' referenced from scope ''</c> ——
    /// 而 <c>Evaluate</c> 只捕 <c>TargetInvocationException</c>，这句内部错误直接穿透给用户。
    /// <b>用户看到这句话不可能想到「是我写了个库不支持的写法」</b>。
    /// </para>
    /// <para>
    /// 对照组：同一个「不支持」，<c>x.Name.ToUpper()</c> 走方法调用链，报的是
    /// <c>Feature = "方法调用"</c> + 出路文案。修完两条链各自说清自己是什么，
    /// 而不是一条说人话、一条漏 .NET 编译器的话。
    /// </para>
    /// <para>
    /// ★ <b>V81e 起 <c>.Length</c> 不再走这条路</b>：<c>x.Col.Length</c>（<b>string 列</b>）已经
    /// <b>直接翻译</b>成 <c>LEN / LENGTH / CHAR_LENGTH</c> 了（见本文件下半部分的正例）；
    /// 这里保留的 <c>.Length</c> 否决只针对「不是纯列」的形态（如 <c>x.Col.Substring(0,2).Length</c>）。
    /// </para>
    /// </summary>
    public class UnsupportedMemberAccessTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>报错里绝不能出现 .NET 编译器那句内部错误 —— 那是本次要消灭的东西。</summary>
        private static void AssertNotInternalError(string message)
        {
            Assert.DoesNotContain("referenced from scope", message);
            Assert.DoesNotContain("variable '", message);
        }

        // ───────────────────── ① .Length ─────────────────────

        /// <summary>
        /// <b><c>x.Col.Length</c>（string 列）直接翻译</b>（V81e），不再抛错。
        /// <para>
        /// 判据是「内层成员解析成 <b>string</b> 列」；翻成 <see cref="SqlFunction.Length"/>，
        /// 由各方言翻成 <c>LEN</c>（SQL Server）/ <c>LENGTH</c>（PG / Oracle / SQLite）/
        /// <c>CHAR_LENGTH</c>（MySQL，避开按字节）。
        /// </para>
        /// </summary>
        [Fact]
        public void 字符串Length_在谓词位直接翻译()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => o.LotNo.Length > 3)
                    .ToRendered().Sql;

                Assert.Contains("LENGTH(\"lot_no\") > @p0", sql);
            }
        }

        /// <summary><b>投影位同样直接翻译</b>（值位与谓词位没有区别）。</summary>
        [Fact]
        public void 字符串Length_在投影位直接翻译()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { N = o.LotNo.Length })
                    .ToRendered().Sql;

                Assert.Contains("LENGTH(\"lot_no\") AS \"N\"", sql);
            }
        }

        /// <summary>
        /// <b>只有 string 列才翻</b>：<c>.Length</c> 的 C# 语义随接收者而变
        /// （数组 = 元素数、<c>byte[]</c> = 字节数），SQL 的长度函数只对字符串有定义。
        /// 这里用「表达式的 Length」验证守卫仍在：<c>x.LotNo.Substring(0, 2).Length</c>
        /// 的接收者是方法调用结果（不是列），不能被当作「列长度」直接下推。
        /// </summary>
        [Fact]
        public void 非纯列的Length_仍构建期抛并指路()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => o.LotNo.Substring(0, 2).Length > 1)
                            .ToRendered();
                    });

                Assert.Equal("成员访问", error.Feature);
                Assert.Contains("Sql.Func.Length", error.Message);
                AssertNotInternalError(error.Message);
            }
        }

        // ───────────────────── ② .Year / .Month / .Day：直接翻译（V81f）─────────────────────

        /// <summary>
        /// <b><c>x.CreatedAt.Year</c> 直接翻译</b>成 <c>DatePart</c> 的等价形态，不再抛错。
        /// <para>
        /// 判据 = 成员名 ∈ {Year, Month, Day} + 内层解析成 <b>DateTime</b> 列。单位走
        /// <c>MetaArguments</c>（语义标记，不参数化），所以 SQL 里应出现 <c>DATEPART(year, …)</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 日期Year_直接翻译成DatePart()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => o.CreatedAt.Year == 2026)
                    .ToRendered().Sql;

                Assert.Contains("DATEPART(year, \"created_at\") = @p0", sql);
            }
        }

        /// <summary>
        /// <b>Month / Day 各自翻到自己的单位</b>：写死成 <c>year</c> 的实现会在这里红
        /// （替身方言 V81f 起会渲染单位，之前看不见）。
        /// </summary>
        [Fact]
        public void 日期Month与Day_各自翻到自己的单位()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Contains(
                    "DATEPART(month, \"created_at\") = @p0",
                    db.From<OrderProbe>().Where(o => o.CreatedAt.Month == 3).ToRendered().Sql);

                Assert.Contains(
                    "DATEPART(day, \"created_at\") = @p0",
                    db.From<OrderProbe>().Where(o => o.CreatedAt.Day == 15).ToRendered().Sql);
            }
        }

        /// <summary><b>投影位同样直接翻译</b>（值位与谓词位没有区别）。</summary>
        [Fact]
        public void 日期Year_在投影位直接翻译()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { Y = o.CreatedAt.Year })
                    .ToRendered().Sql;

                Assert.Contains("DATEPART(year, \"created_at\") AS \"Y\"", sql);
            }
        }

        /// <summary>
        /// <b>小时/分/秒各自翻到自己的单位</b>（D138）。
        /// <para>
        /// 修 D138 之前这三个是<b>刻意否决</b>的：本库 <c>Sql.Func.DatePart</c> 在 SQL Server 上
        /// 只映射了 Year/Month/Day，翻过去会「4 家能跑、SS 构建期炸」。
        /// 把 SQL Server 的时/分/秒接上 <c>DATEPART</c> 之后，六个分量五家都有原生能力，才一起开放。
        /// </para>
        /// <para>
        /// 断言各自落对单位：写死成 hour 的实现会在这里红（替身方言会渲染单位）。
        /// </para>
        /// </summary>
        [Fact]
        public void 日期Hour与Minute与Second_各自翻到自己的单位()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Contains(
                    "DATEPART(hour, \"created_at\") = @p0",
                    db.From<OrderProbe>().Where(o => o.CreatedAt.Hour == 10).ToRendered().Sql);

                Assert.Contains(
                    "DATEPART(minute, \"created_at\") = @p0",
                    db.From<OrderProbe>().Where(o => o.CreatedAt.Minute == 20).ToRendered().Sql);

                Assert.Contains(
                    "DATEPART(second, \"created_at\") = @p0",
                    db.From<OrderProbe>().Where(o => o.CreatedAt.Second == 30).ToRendered().Sql);
            }
        }

        /// <summary>
        /// <b>非纯列的分量仍否决</b>：<c>o.CreatedAt.Date.Year</c> 的接收者是
        /// <c>o.CreatedAt.Date</c>（不是纯列），不能被当成「列的年」直接下推。
        /// </summary>
        [Fact]
        public void 非纯列的日期分量_仍构建期抛并指路()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>().Where(o => o.CreatedAt.Date.Year == 2026).ToRendered();
                    });

                Assert.Equal("成员访问", error.Feature);
                Assert.Contains("Sql.Func.DatePart", error.Message);
                AssertNotInternalError(error.Message);
            }
        }

        // ───────────────────── ③ 对照组：方法调用 ─────────────────────

        /// <summary>
        /// <b>对照组：<c>x.Name.ToUpper()</c> 必须是「方法调用」而不是「成员访问」</b>。
        /// <para>
        /// 两条链各说各话才分得清「我写的是方法还是属性」。这条同时防「新守卫把方法调用也吞了」
        /// （吞了就会给出 <c>Sql.Func.Length</c> 这种牛头不对马嘴的提示）。
        /// </para>
        /// </summary>
        [Fact]
        public void 方法调用_仍报方法调用Feature()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>().Where(o => o.LotNo.ToUpper() == "AB").ToRendered();
                    });

                Assert.Equal("方法调用", error.Feature);
                Assert.Contains("ToUpper", error.Message);
                AssertNotInternalError(error.Message);
            }
        }

        // ───────────────────── ④ 可空列的 .HasValue / .Value：直接翻译（V81g）─────────────────────

        /// <summary>
        /// <b><c>o.ParentId.HasValue</c>（谓词位）→ <c>col IS NOT NULL</c></b>。
        /// </summary>
        [Fact]
        public void 可空HasValue_在谓词位翻成IS_NOT_NULL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Where(c => c.ParentId.HasValue)
                    .ToRendered().Sql;

                Assert.Contains("\"parent_id\" IS NOT NULL", sql);
            }
        }

        /// <summary><b>取反也成立</b>：<c>!x.HasValue</c> → <c>NOT (col IS NOT NULL)</c>。</summary>
        [Fact]
        public void 可空HasValue_取反()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Where(c => !c.ParentId.HasValue)
                    .ToRendered().Sql;

                Assert.Contains("NOT (\"c\".\"parent_id\" IS NOT NULL)", sql);
            }
        }

        /// <summary>
        /// <b><c>o.ParentId.Value</c> → 就是该列本身</b>（可空列在 SQL 里没有第二层包装）。
        /// </summary>
        [Fact]
        public void 可空Value_翻成列本身()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<MaterialProbe>("c")
                    .Where(c => c.ParentId.Value > 3)
                    .ToRendered().Sql;

                Assert.Contains("\"parent_id\" > @p0", sql);
            }
        }

        /// <summary>
        /// <b><c>o.Dt.Value.Year</c>（可空时间列先 <c>.Value</c> 再取分量）也能翻</b>。
        /// <para>
        /// 这条覆盖「内层解析要允许夹一层 <c>Nullable.Value</c>」——否则可空时间列取年份这种
        /// 常见写法会掉进否决分支（C# 里 <c>DateTime?</c> 必须先 <c>.Value</c> 才能写 <c>.Year</c>）。
        /// </para>
        /// </summary>
        [Fact]
        public void 可空时间列的ValueYear_也能翻()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<NullableColumnProbe>("c")
                    .Where(c => c.Dt.Value.Year == 2026)
                    .ToRendered().Sql;

                Assert.Contains("DATEPART(year, \"c\".\"dt\") = @p0", sql);
            }
        }

        /// <summary>
        /// <b><c>.HasValue</c> 出现在值位 → 构建期抛并指路 CaseWhen</b>。
        /// <para>
        /// SQL Server 不接受 <c>SELECT col IS NOT NULL</c>，所以「把条件当值」没有五库通用形态；
        /// 这里不猜、也不让它在渲染期漏成非法 SQL。
        /// </para>
        /// </summary>
        [Fact]
        public void 可空HasValue_在值位构建期抛并指路CaseWhen()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<MaterialProbe>("c")
                            .Where(c => c.ParentId.HasValue == true)
                            .ToRendered();
                    });

                Assert.Equal("成员访问", error.Feature);
                Assert.Contains("Sql.CaseWhen", error.Message);
                AssertNotInternalError(error.Message);
            }
        }

        /// <summary><b>投影里用 <c>.HasValue</c> 同样否决</b>（与上一条同一类问题，位置不同）。</summary>
        [Fact]
        public void 可空HasValue_在投影里构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<MaterialProbe>("c")
                            .Select(c => new { H = c.ParentId.HasValue })
                            .ToRendered();
                    });

                Assert.Equal("成员访问", error.Feature);
                Assert.Contains("Sql.CaseWhen", error.Message);
            }
        }

        /// <summary>不走 <c>Nullable&lt;T&gt;</c> 的 <c>.Value</c> 不该被误判成可空列（如 <c>KeyValuePair.Value</c>）。</summary>
        [Fact]
        public void 非可空类型的Value_不被当成可空列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // Holder.Value 是普通 int 属性（不是 Nullable<T>.Value）⇒ 走闭包求值，正常参数化
                Holder holder = new Holder { Value = 9 };

                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(o => o.Id == holder.Value)
                    .ToRendered();

                Assert.Contains("\"Id\" = @p0", rendered.Sql);
                Assert.Equal(9, rendered.Parameters[0].Value);
            }
        }

        // ───────────────────── ⑤ 反向守卫：闭包成员访问不能被误伤 ─────────────────────        // ───────────────────── ⑤ 反向守卫：闭包成员访问不能被误伤 ─────────────────────

        /// <summary>
        /// <b>闭包对象的成员访问必须照旧能参数化</b>：<c>x.Id == holder.Value</c> 里
        /// <c>holder</c> 是捕获的实例（表达式树里是 <c>ConstantExpression</c>，不含
        /// <c>ParameterExpression</c>），所以守卫<b>不能命中</b>。
        /// <para>
        /// 这条是「误伤」守卫：把判据写成「只要是两层 MemberExpression 就抛」的实现会在这里红
        /// —— 而那会把「用局部对象传参」这种再正常不过的写法一起砍掉。
        /// </para>
        /// </summary>
        [Fact]
        public void 闭包对象的成员访问_仍正常参数化()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Holder holder = new Holder { Value = 7 };

                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(o => o.Id == holder.Value)
                    .ToRendered();

                Assert.Contains("\"Id\" = @p0", rendered.Sql);
                Assert.Equal(7, rendered.Parameters[0].Value);
            }
        }

        /// <summary>
        /// <b>闭包里先算好长度再比较</b>：<c>o.Id == local.Ids.Count</c> 这类「客户端算好、只传值」
        /// 的写法也必须照旧成立（<c>Count</c> 是属性访问，但根是捕获实例）。
        /// </summary>
        [Fact]
        public void 闭包集合的Count_仍正常参数化()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<int> ids = new List<int> { 1, 2, 3 };

                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(o => o.Id == ids.Count)
                    .ToRendered();

                Assert.Contains("\"Id\" = @p0", rendered.Sql);
                Assert.Equal(3, rendered.Parameters[0].Value);
            }
        }

        /// <summary>供上面用例捕获的普通对象。</summary>
        private sealed class Holder
        {
            public int Value { get; set; }
        }
    }

    /// <summary>
    /// 含<b>可空时间列</b>的探针表：用来验 <c>x.Dt.Value.Year</c>（可空列先 <c>.Value</c> 再取分量）
    /// 也能翻 —— C# 里 <c>DateTime?</c> 必须先 <c>.Value</c> 才能写 <c>.Year</c>，
    /// 所以「内层解析」必须允许夹一层 <c>Nullable.Value</c>。
    /// </summary>
    [Table("t_nullable_col", Schema = "dbo")]
    public class NullableColumnProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>可空时间列。</summary>
        [Column(Name = "dt")]
        public DateTime? Dt { get; set; }
    }
}
