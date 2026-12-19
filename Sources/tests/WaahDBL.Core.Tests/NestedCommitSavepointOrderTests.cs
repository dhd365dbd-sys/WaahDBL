using System;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Execution;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>嵌套事务的「提交」与「回滚」必须用同一套保存点记账顺序</b>（P39）。
    /// <para>
    /// <b>缺陷形态</b>：内层 <c>Commit</c> 是 <c>PopSavepoint()</c> → 发
    /// <c>RELEASE SAVEPOINT</c>（<b>先弹栈、后发 SQL</b>）；而内层 <c>Rollback</c> 是
    /// <c>PeekSavepoint()</c> → 发 <c>ROLLBACK TO</c> → <c>PopSavepointOnly()</c>
    /// （<b>先执行成功才弹栈</b>，那正是 P23 Bug6 的修复要点）。
    /// </para>
    /// <para>
    /// <b>后果</b>（<c>RELEASE</c> 失败时——连接断开、驱动报「保存点不存在」）：
    /// 保存点已经被弹出、<c>_depth</c> 已经减了，但事务没结束（<c>_completed</c> 仍 false）。
    /// 调用方在 <c>catch</c> 里再 <c>Rollback()</c>：
    /// </para>
    /// <list type="bullet">
    /// <item>两层时 → 栈已空，<c>Stack.Peek()</c> 抛 <c>InvalidOperationException("Stack empty.")</c>，
    /// 真正该做的回滚没做，事务悬空；</item>
    /// <item>三层时 → 拿到的是<b>父层</b>的保存点，<c>ROLLBACK TO sp_1</c> 把父层已做的工作
    /// 一起滚掉（<b>回滚范围被放大</b>，静默丢数据）。</item>
    /// </list>
    /// </summary>
    public class NestedCommitSavepointOrderTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static bool HasSql(FakeConnection connection, string fragment)
        {
            for (int i = 0; i < connection.SqlLog.Count; i++)
            {
                if (connection.SqlLog[i].IndexOf(fragment, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// <b>两层：RELEASE 失败后再回滚，不能抛「栈空」</b>——必须仍然回滚到<b>本层</b>的保存点。
        /// <para>
        /// 旧实现在这里直接 <c>Stack empty.</c> 抛出：保存点早被弹出，栈里一个都不剩。
        /// </para>
        /// </summary>
        [Fact]
        public void 嵌套提交_RELEASE失败_再回滚仍打本层保存点()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction outer = db.BeginTransaction())
            using (WaahDBLTransaction inner = db.BeginTransaction())
            {
                Assert.True(HasSql(connection, "SAVEPOINT sp_1"), "内层 Begin 应该建 sp_1");

                // 只让 RELEASE 失败（模拟连接断开 / 驱动报「保存点不存在」）
                connection.ExecuteThrows = new InvalidOperationException("模拟：RELEASE 执行失败");
                Assert.Throws<InvalidOperationException>(delegate { inner.Commit(); });

                // 恢复连接：调用方在 catch 里回滚
                connection.ExecuteThrows = null;

                // ★ 旧实现：Stack.Peek() 抛 "Stack empty."（保存点已被弹掉）
                inner.Rollback();

                Assert.True(HasSql(connection, "ROLLBACK TO SAVEPOINT sp_1"),
                    "回滚必须打回本层的 sp_1，实际执行序列：" + string.Join(" | ", connection.SqlLog.ToArray()));

                // 内层已收尾，外层仍能正常提交（记账没有错位）
                outer.Commit();
            }
        }

        /// <summary>
        /// <b>三层：RELEASE 失败后回滚，不能越级滚到父层保存点</b>。
        /// <para>
        /// 旧实现：第三层提交失败时弹掉了 <c>sp_2</c>，随后 <c>PeekSavepoint()</c> 拿到
        /// <c>sp_1</c> ⇒ <c>ROLLBACK TO sp_1</c>，把第二层已做的工作一起滚掉。
        /// 这条用「回滚目标必须是 sp_2、且整个日志里不该出现 sp_1 的回滚」钉住它。
        /// </para>
        /// </summary>
        [Fact]
        public void 三层嵌套_RELEASE失败_本层回滚不越级()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction outer = db.BeginTransaction())
            using (WaahDBLTransaction middle = db.BeginTransaction())
            using (WaahDBLTransaction leaf = db.BeginTransaction())
            {
                Assert.True(HasSql(connection, "SAVEPOINT sp_2"), "第三层 Begin 应该建 sp_2");

                connection.ExecuteThrows = new InvalidOperationException("模拟：RELEASE 执行失败");
                Assert.Throws<InvalidOperationException>(delegate { leaf.Commit(); });
                connection.ExecuteThrows = null;

                leaf.Rollback();

                Assert.True(HasSql(connection, "ROLLBACK TO SAVEPOINT sp_2"),
                    "第三层回滚必须打 sp_2，实际序列：" + string.Join(" | ", connection.SqlLog.ToArray()));
                Assert.False(HasSql(connection, "ROLLBACK TO SAVEPOINT sp_1"),
                    "第三层的回滚不该碰父层的 sp_1 —— 那会把第二层的工作一起滚掉。");

                // 第二层仍可正常收尾（保存点栈与深度没有错位）
                middle.Rollback();
                Assert.True(HasSql(connection, "ROLLBACK TO SAVEPOINT sp_1"),
                    "第二层回滚应该打 sp_1，实际序列：" + string.Join(" | ", connection.SqlLog.ToArray()));

                outer.Rollback();
            }
        }

        /// <summary>
        /// <b>异步出口必须与同步一致</b>：<c>CommitAsync</c> 的 RELEASE 失败后，
        /// <c>RollbackAsync</c> 仍要打本层保存点。
        /// <para>
        /// 只改同步版 = 又是「同一件事两条路只修了一条」（D241 同一模式）。
        /// </para>
        /// </summary>
        [Fact]
        public async Task 异步嵌套提交_RELEASE失败_再回滚仍打本层保存点()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction outer = db.BeginTransaction())   // 只有同步开事务入口；异步只体现在 Commit/Rollback
            using (WaahDBLTransaction inner = db.BeginTransaction())
            {
                connection.ExecuteThrows = new InvalidOperationException("模拟：RELEASE 执行失败");
                await Assert.ThrowsAsync<InvalidOperationException>(
                    delegate { return inner.CommitAsync(); });

                connection.ExecuteThrows = null;

                await inner.RollbackAsync();

                Assert.True(HasSql(connection, "ROLLBACK TO SAVEPOINT sp_1"),
                    "异步回滚必须打回本层的 sp_1，实际序列：" + string.Join(" | ", connection.SqlLog.ToArray()));

                await outer.CommitAsync();
            }
        }

        /// <summary>
        /// <b>完整流程：内层 Commit 时连接断开 → 本层兜底回滚 + 外层照常回滚</b>（P39 的验收场景）。
        /// <para>
        /// 与上面两条的区别：这里<b>不显式回滚内层</b>，而是让 <c>using</c> 的 Dispose 走兜底
        /// （业务代码最常见的写法：内层失败就放弃整笔）。
        /// </para>
        /// <para>
        /// ★ <b>关键断言是「兜底回滚真的发生了」</b>：旧实现在这一步是
        /// <c>RollbackCore → PeekSavepoint → Stack empty</c>，而 <c>Dispose</c> 会<b>吞掉</b>异常 ——
        /// 于是<b>一条回滚 SQL 都没发</b>，内层那段工作既没提交也没回滚（在真实事务里就是"白做"）。
        /// 修复后保存点还在栈上，兜底回滚打的是<b>自己那层</b>的 <c>sp_1</c>。
        /// </para>
        /// <para>
        /// 还断言两件事：外层回滚不抛（第 1 层，走 ADO.NET 收尾）；失败路径没留下残渣 ——
        /// 同一 Context 再开一笔时保存点从 <c>sp_1</c> 重新编号（深度与栈都已复位）。
        /// </para>
        /// </summary>
        [Fact]
        public void 内层提交时连接断开_兜底回滚本层_外层照常回滚()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction outer = db.BeginTransaction())
                {
                    db.Ado.ExecuteSql("UPDATE t SET name = 'outer' WHERE id = 1");

                    using (WaahDBLTransaction inner = db.BeginTransaction())
                    {
                        db.Ado.ExecuteSql("UPDATE t SET name = 'inner' WHERE id = 1");

                        // 连接断开：只让这一刻的 RELEASE 失败
                        connection.ExecuteThrows = new InvalidOperationException("模拟：连接断开");
                        Assert.Throws<InvalidOperationException>(delegate { inner.Commit(); });
                        connection.ExecuteThrows = null;

                        // using 结束 → inner.Dispose() → 兜底回滚本层
                    }

                    // ★ 兜底回滚必须真的打到本层（旧实现：空栈异常被 Dispose 吞掉，这里一条都没有）
                    Assert.True(HasSql(connection, "ROLLBACK TO SAVEPOINT sp_1"),
                        "内层兜底回滚没发生，实际序列：" + string.Join(" | ", connection.SqlLog.ToArray()));

                    // 外层是第 1 层：回滚走 ADO.NET，不该抛、也不该再打保存点。
                    int before = connection.SqlLog.Count;
                    outer.Rollback();
                    Assert.Equal(before, connection.SqlLog.Count);
                }

                // 残渣检查：同一 Context 再开一笔，保存点编号从 sp_1 重新开始。
                using (WaahDBLTransaction again = db.BeginTransaction())
                using (WaahDBLTransaction nested = db.BeginTransaction())
                {
                    Assert.True(HasSql(connection, "SAVEPOINT sp_1"), "新事务的第一层应从 sp_1 重新编号");

                    nested.Commit();
                    again.Commit();
                }

                Assert.True(HasSql(connection, "RELEASE SAVEPOINT sp_1"), "新事务的嵌套层提交应释放 sp_1");
            }
        }

        /// <summary>
        /// <b>成功路径不能被改坏</b>：RELEASE 成功后保存点必须真的弹出。
        /// <para>
        /// 「先 Peek → 执行 → 再弹」的改法如果写成「只 Peek 不弹」，保存点栈就会一直涨，
        /// 后面同深度的层会拿到旧名 —— 这条钉住弹栈仍然发生。
        /// </para>
        /// </summary>
        [Fact]
        public void 嵌套提交成功_保存点仍被弹出()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction outer = db.BeginTransaction())
            {
                using (WaahDBLTransaction first = db.BeginTransaction())
                {
                    first.Commit();
                }

                Assert.True(HasSql(connection, "RELEASE SAVEPOINT sp_1"), "提交应释放 sp_1");

                // 第二层重新 Begin 会复用 sp_1 这个名字（深度回到 2）—— 前提是上一次真的弹了。
                using (WaahDBLTransaction second = db.BeginTransaction())
                {
                    Assert.True(HasSql(connection, "SAVEPOINT sp_1"), "第二层应重新建 sp_1");

                    int before = connection.SqlLog.Count;
                    second.Rollback();

                    Assert.Equal("ROLLBACK TO SAVEPOINT sp_1", connection.SqlLog[connection.SqlLog.Count - 1]);
                    Assert.True(connection.SqlLog.Count > before);
                }

                outer.Commit();
            }
        }
    }
}
