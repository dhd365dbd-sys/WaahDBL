using System;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// V46「结果集级操作统一到 <c>Select</c> 之后」的<b>形态守卫</b>与<b>门禁</b>测试。
    /// <para>
    /// 用户判据（逐字）：<i>「Skip/Take/Page/Distinct全都只能在.Select之后」</i>。
    /// 一句话展开：<c>Select</c> 是唯一分水岭 —— 它定义结果集，
    /// 而 <c>Distinct</c> / <c>OrderBy</c> / <c>Skip</c> / <c>Take</c> / <c>Page</c>
    /// 全是<b>对结果集</b>动手的操作 ⇒ 只能写在 <c>Select</c> 之后（<see cref="IProjection{T}"/> 上）。
    /// </para>
    /// <para>
    /// 三块：
    /// <list type="number">
    /// <item><b>① 形态守卫</b>（反射）：表链 / 分组链上的旧入口是<b>硬删</b>，不是一个都看不到，
    /// 而且删得掉不等于回不来 —— 反射能当场戳穿「悄悄加回来」；</item>
    /// <item><b>② <c>OrderBy&lt;表&gt;</c> 的表定位</b>：自连接（同类型两表）必须靠 <b>lambda 形参名 = 表别名</b>
    /// 指定，形参名没命中就<b>构建期抛</b>，绝不静默取第一张（取错表 = 静默生成"看起来对、实际按另一张排"的 SQL）；</item>
    /// <item><b>③ 子查询链尾</b>：链尾不再是必然的「形状终态」，排序/分页/DISTINCT 会被先剥下、
    /// 建好子查询节点后再按原链序补回（见 <c>SqlExpressionTranslator.ApplyResultSetModifiers</c>）。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ★ 本文件替代被删的两条用例（<c>SubqueryTests.LeftJoinSub_左链带OrderBy/Distinct_构建期抛</c>）：
    /// 那两条测的是「表链上的 OrderBy / Distinct 被 <c>LeftJoinSub</c> 守卫拦下」，
    /// 而 V46 之后表链上<b>根本没有</b>这两个入口 —— 场景不复存在，守卫方式也随之换成"接口层面不存在"。
    /// </para>
    /// </summary>
    public class ResultSetApiShapeTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────── ① 形态守卫：结果集级成员只许长在 IProjection 上 ───────────────

        /// <summary>五个结果集级操作 + 一个<b>刻意不存在</b>的反例名（V36 定版：方向由元素上的 .Desc() 给）。</summary>
        private static readonly string[] ResultSetMemberNames =
            new string[] { "Distinct", "OrderBy", "OrderByDescending", "Skip", "Take", "Page" };

        private static readonly Type[] FromFamily = new Type[]
        {
            typeof(IFrom<>), typeof(IFrom<,>), typeof(IFrom<,,>), typeof(IFrom<,,,>),
            typeof(IFrom<,,,,>), typeof(IFrom<,,,,,>), typeof(IFrom<,,,,,,>), typeof(IFrom<,,,,,,,>),
        };

        private static readonly Type[] GroupFamily = new Type[]
        {
            typeof(IGroupResult<>), typeof(IGroupResult<,>), typeof(IGroupResult<,,>), typeof(IGroupResult<,,,>),
            typeof(IGroupResult<,,,,>), typeof(IGroupResult<,,,,,>), typeof(IGroupResult<,,,,,,>),
            typeof(IGroupResult<,,,,,,,>),
        };

        /// <summary>
        /// 接口（含<b>基接口</b>）上出现的「结果集级成员」名字，去重且有序。
        /// <para>
        /// ★ <b>为什么要自己走一遍基接口</b>：探针实测（`.probe/v46probe`）——
        /// <c>typeof(IFrom&lt;&gt;).GetMethods()</c> 只有 11 个成员、<b>看不见继承来的</b>
        /// <c>ToRendered</c>；而同样的调用在 <c>ITerminal&lt;&gt;</c> 上能看到 27 个。
        /// 即：<b>开放泛型接口类型定义上的 <c>GetMethods()</c> 是「只列自己声明的」</b>，
        /// 不展开基接口。若只扫本类型，就抓不到「把 OrderBy 加到 <c>ITerminal&lt;T&gt;</c>
        /// ⇒ 顺着继承漏到 <c>IFrom</c> 族」这条路径。
        /// </para>
        /// <para>
        /// 顺带：本判据**只看声明位置**（declared-only），不看可达性 —— 这正是要的语义：
        /// 「结果集级成员只许长在 <c>IProjection</c> 上」是一条<b>声明位置</b>的规则。
        /// </para>
        /// </summary>
        private static List<string> ResultSetMembersOn(Type iface)
        {
            List<string> found = new List<string>();
            List<Type> scanned = new List<Type>();
            scanned.Add(iface);

            Type[] bases = iface.GetInterfaces();
            for (int i = 0; i < bases.Length; i++)
            {
                scanned.Add(bases[i]);
            }

            for (int i = 0; i < scanned.Count; i++)
            {
                MethodInfo[] methods = scanned[i].GetMethods();
                for (int j = 0; j < methods.Length; j++)
                {
                    for (int k = 0; k < ResultSetMemberNames.Length; k++)
                    {
                        if (methods[j].Name == ResultSetMemberNames[k]
                            && !found.Contains(methods[j].Name))
                        {
                            found.Add(methods[j].Name);
                        }
                    }
                }
            }

            found.Sort(StringComparer.Ordinal);
            return found;
        }

        private static void AssertNoResultSetMembers(string label, Type iface)
        {
            List<string> found = ResultSetMembersOn(iface);
            Assert.True(
                found.Count == 0,
                label + " 上仍有结果集级成员：" + string.Join("、", found.ToArray())
                + "。V46：Distinct / OrderBy / Skip / Take / Page 只能写在 Select 之后（IProjection）。");
        }

        [Fact]
        public void 投影链接口_声明了五个结果集级成员()
        {
            List<string> found = ResultSetMembersOn(typeof(IProjection<>));

            Assert.Contains("Distinct", found);
            Assert.Contains("OrderBy", found);
            Assert.Contains("Skip", found);
            Assert.Contains("Take", found);
            Assert.Contains("Page", found);

            // 反证：V36 定版没有 OrderByDescending —— 方向由排序元素上的 .Desc() / .Asc() 标记给。
            Assert.DoesNotContain("OrderByDescending", found);
        }

        [Fact]
        public void 表链接口族_八档全都没有结果集级成员()
        {
            for (int i = 0; i < FromFamily.Length; i++)
            {
                AssertNoResultSetMembers("IFrom<" + (i + 1) + " 表>", FromFamily[i]);
            }
        }

        [Fact]
        public void 分组链接口族_八档全都没有结果集级成员()
        {
            for (int i = 0; i < GroupFamily.Length; i++)
            {
                AssertNoResultSetMembers("IGroupResult<" + (i + 1) + " 表>", GroupFamily[i]);
            }
        }

        [Fact]
        public void 标量终态接口_也没有结果集级成员()
        {
            // ITerminal / IMultiTerminal 是"直接执行"型终态（First / Count / Any / ToRendered），
            // 上面出现排序分页会让"终态"这个概念失效。
            AssertNoResultSetMembers("ITerminal<T>", typeof(ITerminal<>));
            AssertNoResultSetMembers("IMultiTerminal", typeof(IMultiTerminal));
        }

        [Fact]
        public void 集合运算链_是Select之后就有排序分页的既有先例()
        {
            // ★ 这条是 V46 判据的既有先例：Union() 等产生的 ISetQuery<T> 本就在 Select 之后，
            //   它一直同时有 OrderBy / Skip / Take —— 唯独 IProjection 缺，V46 补齐即对称。
            List<string> found = ResultSetMembersOn(typeof(ISetQuery<>));

            Assert.Contains("OrderBy", found);
            Assert.Contains("Skip", found);
            Assert.Contains("Take", found);
        }

        // ─────────────── ② OrderBy<表> 的表定位（自连接必须给形参名） ───────────────

        [Fact]
        public void 单表链_形参名任意也能定位到唯一那张表()
        {
            // 单表链上 TTable 只有一张 ⇒ 不必靠形参名；这里形参名故意用 o，而表别名是 t。
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("t").Select(x => new { x.Id })
                    .OrderBy<OrderProbe>(o => new object[] { o.Qty })
                    .ToRendered().Sql;

                Assert.Contains("ORDER BY \"t\".\"qty\"", sql);
            }
        }

        [Fact]
        public void 自连接两表_形参名命中子表_按子表列排()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, OrderProbe>("p", "c")
                    .InnerJoin<OrderProbe, OrderProbe>((p, c) => p.Id == c.Id)
                    .Select((p, c) => new { P = p.Id, C = c.Id })
                    .OrderBy<OrderProbe>(c => new object[] { c.Qty })
                    .ToRendered().Sql;

                // 形参名 c = 别名 c ⇒ 排序落在子表侧，而不是静默取链上的第一张（p）。
                Assert.Contains("ORDER BY \"c\".\"qty\"", sql);
            }
        }

        [Fact]
        public void 自连接两表_形参名没命中任何别名_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 形参名写成 x —— 既不是 p 也不是 c。同类型出现两次 ⇒ 无从判断按哪张排。
                // 静默取第一张会生成"看起来对、实际按 p 排"的 SQL，属静默降级 ⇒ 必须构建期否决。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, OrderProbe>("p", "c")
                        .InnerJoin<OrderProbe, OrderProbe>((p, c) => p.Id == c.Id)
                        .Select((p, c) => new { P = p.Id, C = c.Id })
                        .OrderBy<OrderProbe>(x => new object[] { x.Qty });
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("出现了 2 次", ex.Message);
                Assert.Contains("别名", ex.Message);
            }
        }

        [Fact]
        public void 泛型实参不是本链的表_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o").Select(x => new { x.Id })
                        .OrderBy<CustomerProbe>(c => new object[] { c.Name });
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("不是本链 From 声明过的表", ex.Message);
            }
        }

        [Fact]
        public void Distinct之后_不得按源表列排序_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 五家数据库一致：DISTINCT 的结果集里没有源表列 ⇒ ORDER BY 只能引用结果列。
                // ★ 这正是 V36「排序键 ∈ 投影列表」门禁退役后的<b>等价替代</b>：
                //   判据从"键是否在投影里"收敛成"链上有没有 Distinct"，比原来那条不再过宽。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o").Select(x => new { x.Id }).Distinct()
                        .OrderBy<OrderProbe>(o => new object[] { o.Qty });
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("Distinct", ex.Message);
            }
        }

        [Fact]
        public void Distinct之后_按结果列排序_照常放行()
        {
            // 正对照：门禁只拦"按源表列"，不能误伤"按结果列"这条唯一合法出路。
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o").Select(x => new { x.Id }).Distinct()
                    .OrderBy(r => new object[] { r.Id })
                    .ToRendered().Sql;

                Assert.Contains("SELECT DISTINCT", sql);
                Assert.Contains("ORDER BY \"Id\"", sql);
            }
        }

        // ─────────────── ③ 子查询链尾：修饰先剥下、建好节点后补回 ───────────────

        [Fact]
        public void 子查询链尾_先投影再排序分页_仍能翻译()
        {
            // V46 之前链尾必然被当成"形状终态"，`.Select(…).OrderBy(…).Take(1)` 会被判成
            // "终态 = Take" 而抛 —— 一个原本可表达的能力被无声取消。探针实测到的真缺口。
            using (WaahDBLContext outer = CreateContext())
            using (WaahDBLContext inner = CreateContext())
            {
                string sql = outer.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        Late = inner.From<RefundProbe>("r")
                            .Where(r => r.Amount > 5m)
                            .Select(r => r.Amount)
                            .OrderBy<RefundProbe>(r => new object[] { r.Amount.Desc() })
                            .Page(2, 1)
                    })
                    .ToRendered().Sql;

                Assert.Contains("(SELECT \"r\".\"amount\"", sql);
                Assert.Contains("ORDER BY \"r\".\"amount\" DESC", sql);
                // Page(2, 1) ≡ Skip(1).Take(1)：补回的修饰必须按原链序（先 ORDER BY 再分页）。
                Assert.Contains("LIMIT 1 OFFSET 1", sql);
            }
        }

        [Fact]
        public void 子查询链尾_Distinct写在Select之后_仍能翻译()
        {
            using (WaahDBLContext outer = CreateContext())
            using (WaahDBLContext inner = CreateContext())
            {
                string sql = outer.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        Amt = inner.From<RefundProbe>("r")
                            .Where(r => r.Amount > 5m)
                            .Select(r => r.Amount)
                            .Distinct()
                    })
                    .ToRendered().Sql;

                Assert.Contains("(SELECT DISTINCT \"r\".\"amount\"", sql);
            }
        }
    }
}
