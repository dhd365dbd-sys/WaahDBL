using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// D194 的两处<b>公开 API 收缩</b>的形态守卫（反射断言 + 正向用例）。
    /// <para>
    /// <b>① INSERT 的单行值只有实体直传一种写法</b>：<c>Values(params object[])</c> 已删除。
    /// 位置对齐的写法要在两处各写一遍列序（<c>Columns(o =&gt; new { o.A, o.B })</c> 与
    /// <c>Values(a, b)</c>），任何一处漏写/写反都会把值灌进错误的列 —— 类型相同时连运行期都不报错。
    /// 这与本库「构建期否决、绝不静默降级」的铁律直接冲突，故整个重载删掉而不是加守卫。
    /// </para>
    /// <para>
    /// <b>② <c>Sql.Func</c> 一个能力只有一个名字</b>：<c>Len</c>（SQL Server 写法）/ <c>RTrim</c> /
    /// <c>LTrim</c> 三个方言名别名已删除，只留 <c>Length</c> / <c>TrimEnd</c> / <c>TrimStart</c>。
    /// 「该用哪个」这个问题本身就是方言概念泄漏到 API 层 —— 而这正是本库要消灭的东西。
    /// </para>
    /// </summary>
    public class ApiSurfaceRemovalTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────────── ① Insert.Values：只剩实体直传 ───────────────────

        /// <summary>
        /// <b>位置式重载不许回来</b>：<c>InsertBuilder&lt;T&gt;.Values</c> 的每个重载都必须收
        /// <c>T</c> 或 <c>IEnumerable&lt;T&gt;</c>。判据用「有没有 <c>object[]</c> / <c>params</c>」——
        /// 这两种形态正是「值不带类型、只能按位置猜列」的来源。
        /// </summary>
        [Fact]
        public void Insert的Values重载全部实体化_无object数组与params()
        {
            MethodInfo[] overloads = typeof(InsertBuilder<OrderProbe>)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "Values")
                .ToArray();

            Assert.True(overloads.Length == 2, "Values 应恰有 2 个重载（T / IEnumerable<T>），实际 " + overloads.Length);

            for (int i = 0; i < overloads.Length; i++)
            {
                ParameterInfo[] ps = overloads[i].GetParameters();
                Assert.Single(ps);

                Type pt = ps[0].ParameterType;
                Assert.True(pt == typeof(OrderProbe) || pt == typeof(IEnumerable<OrderProbe>),
                    "Values 只应接受 T 或 IEnumerable<T>，实际：" + pt);

                Assert.Empty(ps[0].GetCustomAttributes(typeof(ParamArrayAttribute), false));
            }
        }

        /// <summary>
        /// 单实体、不声明 <c>Columns</c>：列按<b>全部非自增列</b>推断（自增列不进列清单），
        /// 值按列从实体属性读取 —— 不需要第二处列序。
        /// </summary>
        [Fact]
        public void 单实体不声明Columns_按非自增列推断()
        {
            using (WaahDBLContext db = CreateContext())
            {
                OrderProbe row = new OrderProbe();
                row.LotNo = "L001";
                row.Qty = 12.5m;
                row.Status = "Open";

                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .Values(row)
                    .ToRendered();

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\", \"created_at\", \"status\")"
                    + " VALUES (@p0, @p1, @p2, @p3)",
                    rendered.Sql);

                // 自增列 Id 不出现在列清单里
                Assert.DoesNotContain("\"id\"", rendered.Sql);
                Assert.Equal("L001", rendered.Parameters[0].Value);
                Assert.Equal(12.5m, rendered.Parameters[1].Value);
                Assert.Equal("Open", rendered.Parameters[3].Value);
            }
        }

        /// <summary>
        /// 显式 <c>Columns</c> + 实体：<b>只渲染列清单里的列</b>，清单外的属性既不入 SQL
        /// 也不写 CLR 默认值（「不写这一列」与「写 0 / NULL」是两件事）。
        /// </summary>
        [Fact]
        public void 显式Columns加实体_只渲染清单内的列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                OrderProbe row = new OrderProbe();
                row.LotNo = "L002";
                row.Qty = 99m;            // 不在列清单里
                row.Status = "Closed";

                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Status })
                    .Values(row)
                    .ToRendered();

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"status\") VALUES (@p0, @p1)",
                    rendered.Sql);
                Assert.Equal("L002", rendered.Parameters[0].Value);
                Assert.Equal("Closed", rendered.Parameters[1].Value);
            }
        }

        /// <summary>
        /// 单实体与批量是<b>同一条取值路径</b>：逐行读各自的属性，不串行；
        /// 批量仍按 <c>BatchSize</c> 生效（此处只验单条语句的多组 VALUES）。
        /// </summary>
        [Fact]
        public void 单实体与批量共用取值路径_逐行不串值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                OrderProbe a = new OrderProbe();
                a.LotNo = "A";
                a.Status = "S-A";

                OrderProbe b = new OrderProbe();
                b.LotNo = "B";
                b.Status = "S-B";

                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Status })
                    .Values(new List<OrderProbe> { a, b })
                    .ToRendered();

                Assert.Equal("A", rendered.Parameters[0].Value);
                Assert.Equal("S-A", rendered.Parameters[1].Value);
                Assert.Equal("B", rendered.Parameters[2].Value);
                Assert.Equal("S-B", rendered.Parameters[3].Value);
            }
        }

        /// <summary>单实体为 null ⇒ 立刻 <see cref="ArgumentNullException"/>（不拖到渲染期）。</summary>
        [Fact]
        public void 单实体为null_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<ArgumentNullException>(delegate
                {
                    db.InsertInto<OrderProbe>().Values((OrderProbe)null);
                });
            }
        }

        // ─────────────────── ② Sql.Func：一个能力一个名字 ───────────────────

        /// <summary>
        /// <b>方言名别名不许回来</b>：<c>Len</c>（LEN）/ <c>RTrim</c>（RTRIM）/ <c>LTrim</c>（LTRIM）
        /// 都是「同一能力、两个名字」。留着就等于要求用户记「该用哪个」，而记住方言正是本库的职责。
        /// </summary>
        [Fact]
        public void SqlFunc不再暴露方言名别名()
        {
            Type func = typeof(Sql).GetNestedType("Func", BindingFlags.Public);

            Assert.NotNull(func);

            string[] banned = new string[] { "Len", "RTrim", "LTrim" };
            MethodInfo[] methods = func.GetMethods(BindingFlags.Public | BindingFlags.Static);

            for (int i = 0; i < banned.Length; i++)
            {
                Assert.DoesNotContain(
                    methods, m => string.Equals(m.Name, banned[i], StringComparison.Ordinal));
            }

            // 正名仍在（删别名不等于删能力）
            Assert.Contains(methods, m => m.Name == "Length");
            Assert.Contains(methods, m => m.Name == "TrimEnd");
            Assert.Contains(methods, m => m.Name == "TrimStart");
        }

        /// <summary>
        /// 正名照常翻译：<c>Sql.Func.Length</c> 与 <c>x.Col.Length</c> 产出<b>逐字节相同</b>
        /// （同一个 <c>SqlFunction</c> 收口，不存在「运算符一条分支、函数另一条」的漂移）。
        /// <para>
        /// <c>TrimEnd</c> / <c>TrimStart</c> 的渲染由方言金样覆盖（<c>SqlFunction.TrimEnd</c> 族），
        /// 本文件只钉 API 形态，故不在这里重复渲染断言。
        /// </para>
        /// </summary>
        [Fact]
        public void 正名函数仍可翻译_且与成员访问逐字节相同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string viaFunc = db.From<OrderProbe>()
                    .Where(o => Sql.Func.Length(o.LotNo) > 3)
                    .ToRendered().Sql;

                string viaMember = db.From<OrderProbe>()
                    .Where(o => o.LotNo.Length > 3)
                    .ToRendered().Sql;

                Assert.Equal(viaMember, viaFunc);
                Assert.Contains("LENGTH", viaFunc);
            }
        }
    }
}
