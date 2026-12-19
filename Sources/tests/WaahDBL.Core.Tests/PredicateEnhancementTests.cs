using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 谓词增强测试（主计划 §4.17）：<c>.In()</c> / <c>.Between()</c> / <c>Sql.Func.Between</c>，
    /// 以及<b>集合 <c>Contains</c> 的四种形态</b>（数组 / <c>IEnumerable</c> / <c>List</c> / <c>ICollection</c>）。
    /// </summary>
    public class PredicateEnhancementTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 点In扩展方法_生成IN()
        {
            using (WaahDBLContext db = CreateContext())
            {
                int[] ids = new[] { 1, 2, 3 };
                string sql = db.From<OrderProbe>()
                    .Where(o => o.Id.In(ids))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"Id\" IN (@p0, @p1, @p2)",
                    sql);
            }
        }

        [Fact]
        public void 点Between扩展方法_生成BETWEEN()
        {
            using (WaahDBLContext db = CreateContext())
            {
                decimal from = 10m;
                decimal to = 100m;
                string sql = db.From<OrderProbe>()
                    .Where(o => o.Qty.Between(from, to))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"qty\" BETWEEN @p0 AND @p1",
                    sql);
            }
        }

        [Fact]
        public void SqlFuncBetween_表达式形态()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => Sql.Func.Between(o.Qty * 2, 100m, 1000m))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"qty\" * @p0 BETWEEN @p1 AND @p2",
                    sql);
            }
        }

        [Fact]
        public void Contains_生成LIKE_前后加百分号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => o.LotNo.Contains("AB"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }

        [Fact]
        public void StartsWith_生成LIKE_尾加百分号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => o.LotNo.StartsWith("AB"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }

        [Fact]
        public void EndsWith_生成LIKE_头加百分号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => o.LotNo.EndsWith("AB"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }

        // ═══════════════ 集合 Contains 的四种形态（V81b）═══════════════
        //
        // 同一个 `IN`，C# 侧有两条完全不同的调用形态：
        //   ① `arr.Contains(x)` / `seq.Contains(x)` —— `seq` 静态类型是 IEnumerable<T> 时走
        //      **静态扩展方法** `Enumerable.Contains`（DeclaringType = Enumerable，Object = null）；
        //   ② `list.Contains(x)` —— `List<T>` 自带**实例方法** `Contains`（DeclaringType = List<T>，
        //      Object = 集合本身），**不会**解析到 Enumerable 的扩展方法上。
        // 修前只认 ①，于是 ② 落到「不支持的方法调用 Contains()」兜底 —— 而 List<T> 是最常用的集合类型。

        [Fact]
        public void List的Contains_与数组形态产出相同SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                int[] array = new int[] { 1, 2, 3 };
                List<int> list = new List<int> { 1, 2, 3 };
                IEnumerable<int> seq = list;

                string viaArray = db.From<OrderProbe>().Where(o => array.Contains(o.Id)).ToRendered().Sql;
                string viaList = db.From<OrderProbe>().Where(o => list.Contains(o.Id)).ToRendered().Sql;
                string viaSeq = db.From<OrderProbe>().Where(o => seq.Contains(o.Id)).ToRendered().Sql;
                string viaIn = db.From<OrderProbe>().Where(o => o.Id.In(list)).ToRendered().Sql;

                // ★ 四种写法必须产出**逐字节相同**的 SQL：IN 只有一种翻译产物，
                //   不存在「List 走另一条渲染分支」的可能（那样迟早漂移）。
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"Id\" IN (@p0, @p1, @p2)",
                    viaList);

                Assert.Equal(viaArray, viaList);
                Assert.Equal(viaSeq, viaList);
                Assert.Equal(viaIn, viaList);
            }
        }

        /// <summary>
        /// <b>集合元素走参数，不内联字面量</b> —— 这是 IN 的核心决策，不是实现细节。
        /// <para>
        /// 内联（<c>IN (1, 2, 3)</c>）看着更"短"，但会同时丢掉四样东西：
        /// ① <b>类型</b>（decimal 精度 / DateTime / Guid / bool 的字面量形态五家不同）；
        /// ② <b>安全</b>（字符串元素要自己转义引号，一个漏就是注入）；
        /// ③ <b>计划缓存</b>（每条不同集合 = 一条新 SQL 文本，Oracle 硬解析、SQL Server 重编译）；
        /// ④ <b>与另三种写法的一致性</b>（<c>arr.Contains</c> / <c>.In()</c> 早就参数化了）。
        /// 而且内联<b>并不能</b>绕过 Oracle 的 <c>IN</c> 1000 表达式上限（那限的是表达式个数，不是参数个数）。
        /// </para>
        /// </summary>
        [Fact]
        public void List的Contains_元素参数化而非内联字面量()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<int> ids = new List<int> { 7, 8 };

                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(o => ids.Contains(o.Id))
                    .ToRendered();

                Assert.Contains("IN (@p0, @p1)", rendered.Sql);

                // 真值在参数清单里，且按声明顺序（列元数据 → 参数类型跟着列走）
                Assert.Equal(2, rendered.Parameters.Count);
                Assert.Equal(7, rendered.Parameters[0].Value);
                Assert.Equal(8, rendered.Parameters[1].Value);
            }
        }

        [Fact]
        public void HashSet的Contains_也生成IN()
        {
            using (WaahDBLContext db = CreateContext())
            {
                HashSet<string> statuses = new HashSet<string> { "paid", "shipped" };

                string sql = db.From<OrderProbe>()
                    .Where(o => statuses.Contains(o.Status))
                    .ToRendered().Sql;

                Assert.Contains("\"status\" IN (@p0, @p1)", sql);
            }
        }

        [Fact]
        public void ICollection接口变量的Contains_也生成IN()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 静态类型是接口：实例方法声明在 ICollection<T> 上（DeclaringType = ICollection<long>）
                ICollection<int> ids = new List<int> { 1, 2 };

                string sql = db.From<OrderProbe>()
                    .Where(o => ids.Contains(o.Id))
                    .ToRendered().Sql;

                Assert.Contains("\"Id\" IN (@p0, @p1)", sql);
            }
        }

        [Fact]
        public void List空集合_生成恒假而不是IN空括号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<int> ids = new List<int>();

                string sql = db.From<OrderProbe>()
                    .Where(o => ids.Contains(o.Id))
                    .ToRendered().Sql;

                // `IN ()` 是语法错误；`IN (NULL)` 恒不匹配且静默丢数据 ⇒ 一律 1 = 0
                Assert.Contains("WHERE 1 = 0", sql);
                Assert.DoesNotContain("IN (", sql);
            }
        }

        [Fact]
        public void List含null元素_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<int?> ids = new List<int?> { 1, null };

                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>().Where(o => ids.Contains(o.Id)).ToRendered();
                    });

                // 必须命中「IN 集合含 null」这条，而不是「不支持的方法调用 Contains」
                // —— 否则这条用例会在实例分支整个消失时靠错误的理由继续绿。
                Assert.Equal("IN", error.Feature);
                Assert.Contains("null", error.Message);
            }
        }

        /// <summary>
        /// <b><c>string.Contains</c> 不能被集合分支抢走</b>。
        /// <para>
        /// <c>string</c> 也实现了 <c>ICollection&lt;char&gt;</c> —— 若「实现了 ICollection&lt;T&gt;」
        /// 这条判据没有先排掉 <c>string</c>，<c>o.LotNo.Contains("A")</c> 会被翻成
        /// <c>"lot_no" IN (@p0, @p1)</c>（字符串当字符集合）：<b>语法合法、语义全错</b>，
        /// 而且只在真库上才看得出来。这条用例专门钉这个陷阱。
        /// </para>
        /// </summary>
        [Fact]
        public void 字符串Contains_仍出LIKE_不被集合分支抢走()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => o.LotNo.Contains("AB"))
                    .ToRendered().Sql;

                Assert.Contains("\"lot_no\" LIKE @p0 ESCAPE", sql);
                Assert.DoesNotContain("IN (", sql);
            }
        }

        /// <summary>
        /// <b>集合引用实体成员 → 构建期抛</b>（而不是抛 <c>Expression.Lambda</c> 的内部错误）。
        /// <para>
        /// <c>x.Tags.Contains(y)</c> 里 <c>x.Tags</c> 是「每行一列」，SQL 的 IN 列表必须是客户端
        /// 已确定的值集合 —— 这属于用法错误。修前会走到 <c>Evaluate</c>，抛
        /// <c>variable 'x' … referenced from scope ''</c>，用户完全看不出该怎么改。
        /// </para>
        /// </summary>
        [Fact]
        public void 集合引用实体列_构建期抛且提示明确()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<CollectionMemberProbe>().Where(o => o.Tags.Contains("x")).ToRendered();
                    });

                Assert.Equal("IN", error.Feature);
                Assert.Contains("不能引用实体成员", error.Message);
            }
        }

        /// <summary>
        /// <b>兜底文案必须提到集合 IN 的两条写法</b>。
        /// <para>
        /// 原文案只列「LIKE/IN/BETWEEN」—— 用户看到 "不支持的方法调用 Xxx()" 后，
        /// 照着 「IN」两个字改不出来（库里没有叫 <c>In</c> 的运算符）。
        /// 这条把「报错即文档」钉住：必须出现 <c>ids.Contains(x.Col)</c> 与 <c>x.Col.In(ids)</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 不支持的方法调用_文案给出集合IN的两种写法()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>().Where(o => o.LotNo.Normalize() == "x").ToRendered();
                    });

                Assert.Contains("Contains", error.Message);
                Assert.Contains(".In(", error.Message);
            }
        }

        // ═════ 元素数上限：上限是「整语句参数总数」时构建期抛；「每列表表达式数」时自动拆段（D192）═════════

        /// <summary>
        /// <b>超过上限 → 构建期抛</b>（替身方言 <c>MaxInParameterCount = 2100</c>，且<b>不是</b>
        /// per-list 形态 —— 即 SQL Server 那种「整语句参数总数」）。
        /// <para>
        /// 修前没有任何守卫：上限只在<b>执行时</b>由数据库报错，而且各家不同、都不可操作
        /// （Oracle <c>ORA-01795</c>、SQL Server <c>too many parameters</c>、
        /// SQLite <c>too many SQL variables</c>）—— 真库探针实测：Oracle 1200 个元素就炸。
        /// </para>
        /// <para>
        /// <b>D192 起文案分种类</b>：同样是超限，per-list 方言（Oracle）会被自动拆段而不是抛；
        /// 抛出来的这一条必须说清「拆了也没用，因为限的是整条语句的参数总数」，
        /// 否则用户会照 Oracle 的经验试「拆成两个 IN」然后继续撞墙。
        /// </para>
        /// </summary>
        [Fact]
        public void 超过IN上限_构建期抛并给出三条出路()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<int> ids = new List<int>(2101);
                for (int i = 0; i < 2101; i++)
                {
                    ids.Add(i);
                }

                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>().Where(o => ids.Contains(o.Id)).ToRendered();
                    });

                Assert.Equal("IN", error.Feature);
                Assert.Contains("2101", error.Message);     // 实际元素数
                Assert.Contains("2100", error.Message);     // 方言上限
                Assert.Contains("整条语句的参数总数", error.Message);   // 为什么拆段无用
                Assert.Contains("拆成多个 IN 用 OR 连起来也救不了", error.Message);
            }
        }

        /// <summary>
        /// <b>边界：正好等于上限时必须放行</b>（差一个就抛是典型的 off-by-one）。
        /// </summary>
        [Fact]
        public void 正好等于IN上限_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<int> ids = new List<int>(2100);
                for (int i = 0; i < 2100; i++)
                {
                    ids.Add(i);
                }

                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(o => ids.Contains(o.Id))
                    .ToRendered();

                Assert.Equal(2100, rendered.Parameters.Count);
            }
        }

        [Fact]
        public void Contains_通配符被转义_SQL仍带ESCAPE子句()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 关键字含通配符 % / _ 时，转义发生在参数值层面（%→\%，_→\_），
                // SQL 文本保持不变，仍带 ESCAPE 子句让转义生效。
                string sql = db.From<OrderProbe>()
                    .Where(o => o.LotNo.Contains("100%_done"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }

        [Fact]
        public void Contains_空关键字_仍生成LIKE百分号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => o.LotNo.Contains(""))
                    .ToRendered().Sql;

                // 空关键字合法：模式 = "%%"，等价于 col IS NOT NULL 的模糊匹配。
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\" WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }
    }

    /// <summary>
    /// 带「非列成员」的探针表：<c>Tags</c> 是实体上的本地集合，不是表列。
    /// <para>
    /// 用来验证 <c>o.Tags.Contains("x")</c> 会在<b>构建期</b>被明确否决 ——
    /// 在这之前它走 <c>Evaluate</c>，抛的是 <c>Expression.Lambda</c> 的内部错误
    /// （<c>variable 'o' … referenced from scope '' but it is not defined</c>），
    /// 用户完全看不出「集合不能是实体成员」这条约束。
    /// </para>
    /// </summary>
    [Table("t_collection_member", Schema = "dbo")]
    public class CollectionMemberProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>非列成员（<c>IsIgnore</c> 让它不参与表映射）。</summary>
        [Column(IsIgnore = true)]
        public List<string> Tags { get; set; }
    }
}
