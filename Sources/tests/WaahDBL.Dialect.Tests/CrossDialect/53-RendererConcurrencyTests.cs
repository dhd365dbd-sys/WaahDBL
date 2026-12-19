using System;
using System.Threading;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Providers.SqlServer;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>同一渲染器实例的并发使用必须被显式拒绝</b>（V90 追加扫描 / A5）。
    /// <para>
    /// <b>此前是什么样</b>：渲染器实例挂在 <c>WaahDBLContext</c> 上复用，
    /// <c>_sql</c> / <c>_parameters</c> / <c>_statementDepth</c> / <c>_upsertTargetAlias</c>
    /// 全是实例字段。两个线程同时渲染会互相覆盖 —— 实测结果<b>不是</b>「拿到一条错 SQL」
    /// 那么温和：它会把 <c>StringBuilder</c> 的内部状态搞坏，抛
    /// <c>ArgumentOutOfRangeException: chunkLength</c>。
    /// </para>
    /// <para>
    /// 那条报文对使用者毫无帮助 —— 既没提「并发」也没提「Context」，
    /// 只会让人以为库有 bug 去翻源码。<b>误导性的错误信息比错误数据更难排查</b>，
    /// 所以把这条隐式约束变成显式契约。
    /// </para>
    /// <para>
    /// <b>为什么不加锁自动串行化</b>：Context 按 DbContext 语义设计为单线程使用 ——
    /// 事务、临时表、连接状态都绑在它上面。悄悄加锁会让人误以为「并发共享是受支持的」，
    /// 而事务跨线程时照样出错。显式报错比假装支持安全。
    /// </para>
    /// <para>
    /// ★ <b>为什么这条用例在方言测试项目、而不是 Core</b>：守卫写在
    /// <c>src/Shared/RendererBase</c> 上，只有五个真实 provider 的渲染器继承它；
    /// Core 单测用的 <c>TestQueryRenderer</c> 直接实现 <c>IQueryRenderer</c>、不继承基类，
    /// 在那边测等于什么都没验证（第一版就是这么写错的）。
    /// </para>
    /// <para>
    /// ★ <b>为什么直接喂 AST、不用 <c>db.From&lt;T&gt;()</c> 构建</b>：
    /// 构建占整条链 99% 的时间，而守卫只在<b>渲染</b>那一段生效 ——
    /// 两个线程几乎总在「构建」阶段错开，实测 50 次尝试一次都撞不上。
    /// 把构建挪到循环外、只循环 <c>Render</c>，「必然有一方在临界区内」才成立。
    /// </para>
    /// </summary>
    public class RendererConcurrencyTests
    {
        /// <summary>
        /// <b>一边持续渲染、另一边去抢 ⇒ 必须抛「并发渲染」否决</b>，且零个非预期异常。
        /// <para>
        /// 断言后者比断言前者更重要：它保证失败模式是<b>说人话的否决</b>，
        /// 而不是从 <c>StringBuilder</c> 里漏出来的 <c>ArgumentOutOfRangeException</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 同一渲染器并发渲染_抛明确的并发否决()
        {
            IQueryRenderer renderer = new SqlServerDialect().CreateRenderer();
            SelectNode node = BuildNode();

            int rejected = 0;
            int unexpected = 0;
            int stop = 0;

            Thread worker = new Thread(delegate()
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    TryRender(renderer, node, ref rejected, ref unexpected);
                }
            });

            worker.IsBackground = true;
            worker.Start();

            try
            {
                for (int i = 0; i < 200 && Volatile.Read(ref rejected) == 0; i++)
                {
                    TryRender(renderer, node, ref rejected, ref unexpected);
                    Thread.Sleep(1);
                }
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                worker.Join(3000);
            }

            Assert.True(rejected > 0, "并发渲染没有被拒绝 —— 守卫失效，会静默产出错 SQL 或抛内部异常。");
            Assert.Equal(0, unexpected);
        }

        /// <summary>
        /// <b>串行渲染完全不受影响</b>：守卫不能误伤正常用法。
        /// <para>
        /// 断言「产物逐字相同」而不只是「没抛」—— 渲染器每次重置状态，
        /// 连续渲染必须得到同一条 SQL（残留状态会让第二次变形）。
        /// </para>
        /// </summary>
        [Fact]
        public void 串行渲染_不受守卫影响()
        {
            IQueryRenderer renderer = new SqlServerDialect().CreateRenderer();
            SelectNode node = BuildNode();

            string expected = null;

            for (int i = 0; i < 20; i++)
            {
                string sql = renderer.Render(node, null).Sql;

                if (expected == null)
                {
                    expected = sql;
                }

                Assert.Equal(expected, sql);
            }

            Assert.Contains("[c0]", expected, StringComparison.Ordinal);
        }

        /// <summary>
        /// <b>被拒之后仍然可用</b>：守卫的占用标记必须释放干净。
        /// <para>
        /// 如果 <c>EnterRender</c> 抛异常时把占用者标写坏了，这个渲染器就永久哑了 ——
        /// 那种 bug 只在并发之后才显形，是最难排查的一类。
        /// </para>
        /// </summary>
        [Fact]
        public void 并发被拒之后_串行仍可继续()
        {
            IQueryRenderer renderer = new SqlServerDialect().CreateRenderer();
            SelectNode node = BuildNode();

            int rejected = 0;
            int unexpected = 0;
            int stop = 0;

            Thread worker = new Thread(delegate()
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    TryRender(renderer, node, ref rejected, ref unexpected);
                }
            });

            worker.IsBackground = true;
            worker.Start();

            try
            {
                for (int i = 0; i < 200 && Volatile.Read(ref rejected) == 0; i++)
                {
                    TryRender(renderer, node, ref rejected, ref unexpected);
                    Thread.Sleep(1);
                }
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                worker.Join(3000);
            }

            // 并发折腾完之后，单线程必须照常工作。
            string sql = renderer.Render(node, null).Sql;
            Assert.Contains("[c0]", sql, StringComparison.Ordinal);
        }

        private static void TryRender(
            IQueryRenderer renderer, SelectNode node, ref int rejected, ref int unexpected)
        {
            try
            {
                renderer.Render(node, null);
            }
            catch (WaahDBL.NotSupportedException ex)
            {
                if (ex.Message.IndexOf("并发", StringComparison.Ordinal) >= 0)
                {
                    Interlocked.Increment(ref rejected);
                }
                else
                {
                    Interlocked.Increment(ref unexpected);
                }
            }
            catch (Exception)
            {
                // 任何别的异常都是失败：说明守卫没拦住，错误从底层漏了出来。
                Interlocked.Increment(ref unexpected);
            }
        }

        /// <summary>200 列 + 200 个 AND 条件：单次渲染足够长，抢的时候几乎必然撞上。</summary>
        private static SelectNode BuildNode()
        {
            SelectNode node = new SelectNode();
            node.From = new FromNode("dbo", "t_order", null);

            for (int i = 0; i < 200; i++)
            {
                node.Items.Add(new SelectItem(new ColumnNode(null, "c" + i), "c" + i));
            }

            SqlNodeBase where = null;

            for (int i = 0; i < 200; i++)
            {
                BinaryNode comparison = new BinaryNode(
                    BinaryOperator.GreaterThan,
                    new ColumnNode(null, "c0"),
                    new LiteralNode(i));

                where = where == null
                    ? (SqlNodeBase)comparison
                    : new BinaryNode(BinaryOperator.And, where, comparison);
            }

            node.Where = where;
            return node;
        }
    }
}
