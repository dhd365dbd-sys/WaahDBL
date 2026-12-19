using System;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 集合运算渲染测试（主计划 §4.6）：UNION / UNION ALL / INTERSECT / EXCEPT。
    /// </summary>
    public class SetOperationTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 指定集合运算分组模型（V44）的上下文 ——
        /// 用 <c>FlatNoParentheses</c> 构造「不许括号的方言」形态，验证构建期否决。
        /// </summary>
        private static WaahDBLContext CreateContext(SetOperationGroupingModel grouping)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, 30, false, true, true, grouping);
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 去括号开关打开的上下文（V44）：<c>ReadableParentheses</c> 默认为 true。
        /// <para>
        /// 旧判据只有"开关打开"时才走"同算子平铺"分支，故这个入口专门用来暴露
        /// 「EXCEPT 自嵌套被错误平铺」—— 那是旧判据的静默语义变更点。
        /// </para>
        /// </summary>
        private static WaahDBLContext CreatePrettyContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.Format = new SqlFormatOptions();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void Union_去重合并()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var active = db.From<OrderProbe>("u").Where(u => u.Status == "A").Select(u => new { u.Id });
                var archived = db.From<OrderProbe>("u").Where(u => u.Status == "B").Select(u => new { u.Id });

                string sql = active.Union(archived).ToRendered().Sql;

                // ★ V84：不再外套 SELECT * FROM (…) AS "sq" —— 排序分页挂在 compound 自身上。
                Assert.Equal(
                    "SELECT \"u\".\"Id\" FROM \"dbo\".\"t_order\" AS \"u\" WHERE \"u\".\"status\" = @p0"
                    + " UNION "
                    + "SELECT \"u\".\"Id\" FROM \"dbo\".\"t_order\" AS \"u\" WHERE \"u\".\"status\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void UnionAll_不去重()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });

                string sql = a.UnionAll(b).ToRendered().Sql;

                Assert.Contains(" UNION ALL ", sql);
            }
        }

        [Fact]
        public void 链式混用_嵌套加括号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var q1 = db.From<OrderProbe>().Select(o => new { o.Id });
                var q2 = db.From<OrderProbe>().Select(o => new { o.Id });
                var q3 = db.From<OrderProbe>().Select(o => new { o.Id });
                var q4 = db.From<OrderProbe>().Select(o => new { o.Id });

                string sql = q1.Union(q2).Intersect(q3.Except(q4)).ToRendered().Sql;

                // (q1 UNION q2) INTERSECT (q3 EXCEPT q4)
                Assert.Contains(" UNION ", sql);
                Assert.Contains(") INTERSECT (", sql);
                Assert.Contains(" EXCEPT ", sql);
            }
        }

        [Fact]
        public void OrderBy_作用在整体()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });

                string sql = a.Union(b).OrderBy(x => new object[] { x.Id }).Take(10).ToRendered().Sql;

                // ★ V84：排序项是**裸列名**（compound 层没有表别名空间），
                //   整条语句也不再包 SELECT * FROM (…) AS "sq"。
                Assert.EndsWith(" ORDER BY \"Id\" LIMIT 10", sql);
            }
        }

        /// <summary>
        /// <c>Page(k, n)</c> 在 <see cref="ISetQuery{T}"/> 上<b>可达</b>，且与
        /// <c>Skip((k-1)*n).Take(n)</c> 等价。
        /// <para>
        /// ★ 这条用例的<b>编译</b>本身就是断言：此前的 <c>Page</c> 只写在 <c>internal</c> 的
        /// <c>SetOperationBuilder</c> 上，接口没有 ⇒ 用户拿 <see cref="ISetQuery{T}"/> 根本调不到，
        /// 等同于死代码。
        /// </para>
        /// <para>
        /// 第 1 页不留 <c>OFFSET 0</c>（与投影链同口径）。
        /// </para>
        /// </summary>
        [Fact]
        public void Page_接口上可达_第一页不留多余OFFSET()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });

                // Page(1, 3) ≡ Take(3)
                Assert.EndsWith(" LIMIT 3", a.Union(b).Page(1, 3).ToRendered().Sql);

                // Page(2, 3) ≡ Skip(3).Take(3)
                Assert.EndsWith(" LIMIT 3 OFFSET 3", a.Union(b).Page(2, 3).ToRendered().Sql);
            }
        }

        /// <summary>
        /// <b>D210：集合运算链上第 1 页同样清掉已设置的 Skip</b>。
        /// <para>
        /// 与投影链是两个独立的实现（<c>SetOperationBuilder.Page</c>），此前是同一个
        /// <c>if (skip &gt; 0)</c> 写法、同一个漏洞 —— 所以两边各钉一条，防止只修一处。
        /// </para>
        /// </summary>
        [Fact]
        public void Page_第一页清掉已设置的Skip()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });

                Assert.EndsWith(" LIMIT 3", a.Union(b).Skip(50).Page(1, 3).ToRendered().Sql);
                Assert.EndsWith(" LIMIT 3 OFFSET 3", a.Union(b).Skip(50).Page(2, 3).ToRendered().Sql);
            }
        }

        /// <summary>页码 / 页大小的边界：1-based、非零，越界在<b>调用当下</b>抛。</summary>
        [Fact]
        public void Page_页码或页大小越界_立即抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });

                Assert.Throws<ArgumentOutOfRangeException>(() => a.Union(b).Page(0, 10));
                Assert.Throws<ArgumentOutOfRangeException>(() => a.Union(b).Page(1, 0));
                Assert.Throws<ArgumentOutOfRangeException>(() => a.Union(b).Page(-1, 10));
            }
        }

        // ────────────── D165：不可变链 / 叶×链 / Select 投影 ──────────────

        /// <summary>
        /// <b>中间结果可以安全复用</b>：<c>Take</c> / <c>Skip</c> / <c>Page</c> / <c>OrderBy</c>
        /// 返回的是<b>新实例</b>，不修改接收者。
        /// <para>
        /// 这条专门抓「就地改状态」的回归：此前它们都是 <c>_take = n; return this;</c>，
        /// 于是下面第二行会把 <c>five</c> 也改成 10 —— 而且不报错，只有 SQL 里悄悄变成 LIMIT 10。
        /// </para>
        /// </summary>
        [Fact]
        public void 分页与排序_不修改原链()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });

                var chain = a.Union(b);
                var five = chain.Take(5);
                var ten = chain.Take(10);

                Assert.EndsWith(" LIMIT 5", five.ToRendered().Sql);
                Assert.EndsWith(" LIMIT 10", ten.ToRendered().Sql);

                var ordered = chain.OrderBy(x => new object[] { x.Id });
                Assert.DoesNotContain("ORDER BY", chain.ToRendered().Sql);
                Assert.Contains("ORDER BY", ordered.ToRendered().Sql);
            }
        }

        /// <summary>
        /// <b>叶 × 链</b>（D165）：<c>a.Except(b.Except(c))</c> 以前<b>写不出来</b>
        /// （<c>IProjection.Except</c> 只收 <c>IProjection</c>，而 <c>b.Except(c)</c> 是 <c>ISetQuery</c>）。
        /// <para>
        /// 差集不满足结合律 ⇒ 右操作数必须带括号。这条断言的是括号确实补上了 ——
        /// 若被平铺成 <c>a EXCEPT b EXCEPT c</c>，语义会变成 <c>(a−b)−c</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 叶与链做差集_可写且右侧保留括号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });
                var c = db.From<OrderProbe>().Select(o => new { o.Id });

                string sql = a.Except(b.Except(c)).ToRendered().Sql;

                Assert.Contains("EXCEPT (", sql);
            }
        }

        /// <summary>
        /// 集合运算结果上再 <c>Select</c>：必须包一层派生表
        /// （<c>SELECT … FROM (A UNION B) AS "sq"</c>）—— compound 没有表别名空间，
        /// 投影要引用「结果列」就只能包。
        /// </summary>
        [Fact]
        public void Select_在集合运算结果上再投影_包派生表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });

                string sql = a.Union(b).Select(x => new { x.Id }).ToRendered().Sql;

                Assert.Contains(" UNION ", sql);
                Assert.Contains("FROM (", sql);
                Assert.Contains("AS \"sq\"", sql);
            }
        }

        /// <summary>
        /// <b>Select 与尚未落地的排序/分页互斥</b>：投影会改列名，而排序键是按旧列名翻译的，
        /// 落到新一层会引用不存在的列。构建期否决并指路（先投影、再排序）。
        /// </summary>
        [Fact]
        public void Select_与挂起的排序分页同时用_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });

                Assert.Throws<NotSupportedException>(
                    () => a.Union(b).OrderBy(x => new object[] { x.Id }).Select(x => new { x.Id }));

                Assert.Throws<NotSupportedException>(
                    () => a.Union(b).Take(3).Select(x => new { x.Id }));
            }
        }

        // ────────────── V44：括号判据 =「子算子 / 父算子 / 哪一侧」+ 方言分组模型 ──────────────        // 替身默认走 IntersectTighter 档（SQL 标准形态）。
        // ★★ 接口边界（编译期钉死）：IProjection.XXX(IProjection) 与 ISetQuery.XXX(ISetQuery)
        //    形参不同、不可混用 ⇒ API 只能构造「叶 op 叶」与「复合 op 复合」；
        //    「左倾链」只在 CteBody 内部出现，其验证交给 Integration 侧的 3 体 CTE。

        [Fact]
        public void V44_双侧复合_同族_两侧平铺()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });
                var c = db.From<OrderProbe>().Select(o => new { o.Id });
                var d = db.From<OrderProbe>().Select(o => new { o.Id });

                // (a ∪all b) ∪all (c ∪all d) —— 同族可结合 ⇒ 两侧都平铺
                string sql = a.UnionAll(b).UnionAll(c.UnionAll(d)).ToRendered().Sql;

                Assert.DoesNotContain(") UNION ALL ", sql);
                Assert.DoesNotContain("UNION ALL (", sql);
                Assert.Contains(" UNION ALL ", sql);
            }
        }

        [Fact]
        public void V44_双侧复合_异族_左平铺右括号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });
                var c = db.From<OrderProbe>().Select(o => new { o.Id });
                var d = db.From<OrderProbe>().Select(o => new { o.Id });

                // (a ∪ b) ∪all (c ∪ d)
                //   左：同级 + 左结合 ⇒ 平铺（旧判据把 ∪ 与 ∪all 当"不同族"，左侧也加括号）
                //   右：同级但不同族（去重语义不同）⇒ 必须括号
                string sql = a.Union(b).UnionAll(c.Union(d)).ToRendered().Sql;

                Assert.DoesNotContain(") UNION ALL ", sql);
                Assert.Contains(" UNION ALL (", sql);
            }
        }

        [Fact]
        public void V44_Except作右侧_去括号开关打开也保留括号()
        {
            using (WaahDBLContext db = CreatePrettyContext())
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });
                var c = db.From<OrderProbe>().Select(o => new { o.Id });
                var d = db.From<OrderProbe>().Select(o => new { o.Id });

                string sql = a.Except(b).Except(c.Except(d)).ToRenderedPretty().Sql;

                // ★★ 差集不满足结合律：a − (b − c) ≠ (a − b) − c。
                //    旧判据把"同算子"一律当可平铺 —— 去括号开关打开时会静默产出
                //    a EXCEPT b EXCEPT c EXCEPT d（= ((a−b)−c)−d），语义已变。
                //    新判据把 EXCEPT 排除在"同族可结合"之外：左侧平铺、右侧保留括号。
                Assert.Contains(" EXCEPT (", sql);
                Assert.DoesNotContain(") EXCEPT ", sql);
            }
        }

        // ────────── 不许括号的方言（SQLite 形态）：构建期否决，绝不产出坏 SQL ──────────

        [Fact]
        public void V44_不许括号方言_同族可结合_放行()
        {
            using (WaahDBLContext db = CreateContext(SetOperationGroupingModel.FlatNoParentheses))
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });
                var c = db.From<OrderProbe>().Select(o => new { o.Id });
                var d = db.From<OrderProbe>().Select(o => new { o.Id });

                // ★ 关键阴性对照：不许括号 ≠ 不能用集合链 —— 同族可结合的形态本就不需要括号。
                string sql = a.UnionAll(b).UnionAll(c.UnionAll(d)).ToRendered().Sql;

                Assert.DoesNotContain(") UNION ALL ", sql);
                Assert.DoesNotContain("UNION ALL (", sql);
            }
        }

        [Fact]
        public void V44_不许括号方言_异族右侧_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(SetOperationGroupingModel.FlatNoParentheses))
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });
                var c = db.From<OrderProbe>().Select(o => new { o.Id });
                var d = db.From<OrderProbe>().Select(o => new { o.Id });

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { a.Union(b).UnionAll(c.Union(d)); });

                Assert.Equal("集合运算括号", ex.Feature);
            }
        }

        [Fact]
        public void V44_不许括号方言_Except右侧_构建期抛()
        {
            using (WaahDBLContext db = CreateContext(SetOperationGroupingModel.FlatNoParentheses))
            {
                var a = db.From<OrderProbe>().Select(o => new { o.Id });
                var b = db.From<OrderProbe>().Select(o => new { o.Id });
                var c = db.From<OrderProbe>().Select(o => new { o.Id });
                var d = db.From<OrderProbe>().Select(o => new { o.Id });

                // ★ EXCEPT 是"同算子但不可结合" ⇒ 右侧必须括号 ⇒ 本方言上无解 ⇒ 构建期抛。
                //   若判据只比"子 == 父"就会漏掉这一格（那正是旧判据的语义错）。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { a.Except(b).Except(c.Except(d)); });

                Assert.Equal("集合运算括号", ex.Feature);
            }
        }
    }
}
