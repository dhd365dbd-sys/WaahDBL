using System;
using System.Collections.Generic;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>分页必须参与「数行数 / 判存在」</b>（V90）。
    /// <para>
    /// 修前 <c>BuildCount</c> 把 <c>Skip</c> / <c>Take</c> 和 <c>ORDER BY</c> / <c>FOR UPDATE</c>
    /// 一起归成「结果集级操作，与数多少行无关」剥掉了。但 ORDER BY 与锁确实不改行数，
    /// <b>分页就是改行数的那个东西</b>：
    /// </para>
    /// <code>
    /// q.Take(10).ToList().Count   // 10
    /// q.Take(10).Count()          // 修前：全表行数（20000）—— 同一个对象，两个答案
    /// q.Take(0).Any()             // 修前：true（EXISTS 看到的是全表）
    /// </code>
    /// <para>
    /// 修法：<c>BuildCount</c> 的派生表判据加入分页；<c>CloneForDerivedAggregate(keepPaging)</c>
    /// 在保留分页的同时<b>必须保留 ORDER BY</b>（<c>OFFSET</c> 在五家都要求排序，剥了会语法错）；
    /// <c>ExistsProbe.BuildProbe</c> 同样搬 <c>Skip</c> / <c>Take</c> / <c>OrderBy</c>。
    /// </para>
    /// <para>
    /// 断言方式：用 AOP 捕获<b>真实发出</b>的 SQL（而不是 internal 的诊断出口）——
    /// 后者只证明「那个出口对」，证明不了「执行时发的就是它」。
    /// </para>
    /// </summary>
    public class PagingScalarTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>执行 action，返回它实际发出的第一条 SQL。</summary>
        private static string Capture(Action<WaahDBLContext> action)
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 10L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> sent = new List<string>();
                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e) { sent.Add(e.Sql); };

                action(db);

                Assert.Single(sent);
                return sent[0];
            }
        }

        [Fact]
        public void Count_带Take_包派生表且内层保留分页()
        {
            string sql = Capture(delegate(WaahDBLContext db)
            {
                db.From<OrderProbe>("t").Select(o => o).Take(10).Count();
            });

            Assert.Contains("COUNT(*) FROM (SELECT", sql);
            Assert.Contains("LIMIT 10", sql);
            Assert.Contains("__cnt", sql);
        }

        [Fact]
        public void Count_带Skip与排序_派生表保留ORDER_BY()
        {
            string sql = Capture(delegate(WaahDBLContext db)
            {
                db.From<OrderProbe>("t")
                    .Select(o => o)
                    .OrderBy(o => new object[] { o.Id })
                    .Skip(5)
                    .Take(10)
                    .Count();
            });

            Assert.Contains("COUNT(*) FROM (SELECT", sql);
            // OFFSET 必须配 ORDER BY，否则 SS/PG 直接语法错 —— 这是「保留分页就得保留排序」的原因。
            Assert.Contains("ORDER BY", sql);
            Assert.Contains("OFFSET 5", sql);
            Assert.Contains("LIMIT 10", sql);
        }

        [Fact]
        public void Count_去重加Take_派生表内层也带分页()
        {
            string sql = Capture(delegate(WaahDBLContext db)
            {
                db.From<OrderProbe>("t")
                    .Select(o => new { o.Status })
                    .Distinct()
                    .Take(10)
                    .Count();
            });

            Assert.Contains("COUNT(*) FROM (SELECT DISTINCT", sql);
            Assert.Contains("LIMIT 10", sql);
        }

        /// <summary><c>q.Take(0).Any()</c> 必须是 false —— EXISTS 子查询要带上分页。</summary>
        [Fact]
        public void Any_带Take_保留分页()
        {
            string sql = Capture(delegate(WaahDBLContext db)
            {
                db.From<OrderProbe>("t").Select(o => o).Take(0).Any();
            });

            Assert.Contains("EXISTS", sql);
            Assert.Contains("LIMIT 0", sql);
        }

        /// <summary>
        /// <b>反向断言</b>：没有分页的 Count 不应因为这次改动而多包一层派生表 ——
        /// 多包一层虽然结果对，但会让所有普通 Count 的 SQL 变形（以及多一次子查询开销）。
        /// </summary>
        [Fact]
        public void Count_无分页无分组_仍直接数原表()
        {
            string sql = Capture(delegate(WaahDBLContext db)
            {
                db.From<OrderProbe>("t").Where(o => o.Qty > 0).Count();
            });

            Assert.DoesNotContain("FROM (SELECT", sql);
            Assert.Contains("FROM \"dbo\".\"t_order\"", sql);
            Assert.Contains("WHERE", sql);
        }

        /// <summary>反向断言：无分页的 Any 也不该带 LIMIT。</summary>
        [Fact]
        public void Any_无分页_不带LIMIT()
        {
            string sql = Capture(delegate(WaahDBLContext db)
            {
                db.From<OrderProbe>("t").Where(o => o.Qty > 0).Any();
            });

            Assert.Contains("EXISTS", sql);
            Assert.DoesNotContain("LIMIT", sql);
        }

        /// <summary>
        /// <b>集合运算链 + 分页 + Count 构建期否决</b>。
        /// <para>
        /// 语义上应该是「分页后的行数」，做法是把分页放进派生表再包 <c>COUNT(*)</c>。但真库实测：
        /// <b>SQL Server 会消除派生表里的 <c>ORDER BY / OFFSET / FETCH</c></b>（外层只做聚合时
        /// 不保证子查询顺序生效），返回分页前的总行数；其余四家返回分页后的行数。
        /// 同一个 API 换库一个对一个错 —— 按铁律否决并指路，而不是给一个跨库不一致的结果。
        /// </para>
        /// <para>
        /// 出路在报文里：① 分页后的行数通常很小，直接 <c>ToList().Count</c>；
        /// ② 改用投影链 <c>db.From&lt;T&gt;().Select(...).Take(n).Count()</c>（那条已正确处理）。
        /// </para>
        /// </summary>
        [Fact]
        public void 集合运算分页_Count构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 6L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("t").Select(o => o)
                        .Union(db.From<OrderProbe>("t").Select(o => o))
                        .Take(2)
                        .Count();
                });

                Assert.Equal("集合运算分页与计数", ex.Feature);
                Assert.Contains("ToList", ex.Message);
                Assert.Contains("投影链", ex.Message);

                // 构建期否决 ⇒ 一条 SQL 都不该发。
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>反向断言</b>：集合运算<b>不</b>带分页时，Count 照常工作
        /// （包一层派生表数 compound，这条路径没问题）。
        /// </summary>
        [Fact]
        public void 集合运算无分页_Count照常()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 6L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                long counted = db.From<OrderProbe>("t").Select(o => o)
                    .Union(db.From<OrderProbe>("t").Select(o => o))
                    .Count();

                Assert.Equal(6L, counted);
                Assert.Single(connection.SqlLog);
                Assert.Contains("COUNT(*)", connection.SqlLog[0]);
            }
        }

        // ───────────────────── 负值分页：五家行为不收敛（V90） ─────────────────────

        /// <summary>
        /// <b>负值 <c>Take</c> 构建期否决</b>。
        /// <para>
        /// 修前是裸赋值，直接渲染成 <c>LIMIT -1</c>。而 <c>LIMIT -1</c> 在 SQLite 上
        /// <b>是合法语法、含义为「无限制」</b>（真库实测：6 行的表返回 6 行），
        /// 在 PostgreSQL / MySQL 上直接报错，SQL Server 的 <c>TOP (-1)</c> 语法错、
        /// Oracle 的 <c>FETCH FIRST -1</c> 报错 —— 同一个调用「一处静默返回全表、四处抛异常」。
        /// </para>
        /// <para>
        /// 这不是「参数校验洁癖」：它是<b>静默错值</b>（SQLite 上分页彻底失效）+
        /// <b>跨库不一致</b>，正是本库铁律要拦的形态。
        /// </para>
        /// </summary>
        [Fact]
        public void Take负值_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
                    delegate { db.From<OrderProbe>("t").Select(o => o).Take(-1); });

                Assert.Equal("count", ex.ParamName);
                Assert.Contains("LIMIT -1", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary><c>Skip</c> 负值同构：它的产物是 <c>OFFSET -5</c>，SQLite 上被当成 0（静默返回从头开始的行）。</summary>
        [Fact]
        public void Skip负值_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
                    delegate { db.From<OrderProbe>("t").Select(o => o).Skip(-1).Take(10); });

                Assert.Equal("count", ex.ParamName);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>集合运算链的两个入口同构（它们有自己的 <c>_skip</c>/<c>_take</c> 字段，不是同一份代码）。</summary>
        [Fact]
        public void 集合运算链_负值分页构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.From<OrderProbe>("t").Select(o => o)
                        .Union(db.From<OrderProbe>("t").Select(o => o))
                        .Take(-2);
                });

                Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.From<OrderProbe>("t").Select(o => o)
                        .Intersect(db.From<OrderProbe>("t").Select(o => o))
                        .Skip(-2)
                        .Take(5);
                });

                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>反向断言</b>：<c>Take(0)</c> 必须放行（它是「取 0 行」，不是错误），
        /// 且 <c>Skip(0)</c> 退化为 no-op —— 不产生多余的 <c>OFFSET 0</c>。
        /// <para>
        /// 两条都要断：只断「负值抛」很容易把守卫写成 <c>&lt;= 0</c>，
        /// 那样「取 0 行」这个合法请求会被一起砍掉。
        /// </para>
        /// </summary>
        [Fact]
        public void Take零_放行且Skip零退化为无分页()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 0L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.From<OrderProbe>("t").Select(o => o).Take(0).Count();
                Assert.Contains("LIMIT 0", connection.SqlLog[connection.SqlLog.Count - 1]);

                connection.SqlLog.Clear();
                db.From<OrderProbe>("t").Select(o => o).Skip(0).Take(5).ToList();

                string sql = connection.SqlLog[connection.SqlLog.Count - 1];
                Assert.Contains("LIMIT 5", sql);
                Assert.DoesNotContain("OFFSET", sql);
            }
        }
    }
}
