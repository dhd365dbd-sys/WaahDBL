using System;
using System.Collections.Generic;
using System.Data;
using WaahDBL.Execution;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 事务 API 测试（主计划 §4.12）：嵌套 SAVEPOINT 仿真 + 隔离级别校验。
    /// </summary>
    public class TransactionTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// ★ <b>P22（Bug1 甲案）核心断言</b>：「开启事务」<b>不下发任何 SQL</b> ——
        /// 由 <c>DbConnection.BeginTransaction</c> 权威开启（本替身里是
        /// <c>FakeConnection.BeginDbTransaction</c>，它走的是 ADO.NET 那条路、
        /// <b>不写 <c>SqlLog</c></b>）。
        /// <para>
        /// 此前的用例名是「发出BEGIN」、断言 <c>SqlLog[0] == "BEGIN"</c> ——
        /// 那正是<b>把 bug 写成了断言</b>：双开事务时手工下发的那条 <c>BEGIN</c> 被当成契约锁住了。
        /// 现在反向断言：<c>SqlLog</c> 里<b>既没有 BEGIN</b>、第一条就是业务语句。
        /// </para>
        /// </summary>
        /// <summary>
        /// ★ <b>P22 + P24 核心断言</b>：事务的<b>开启与收尾都不由本框架出 SQL</b> ——
        /// <c>BeginTransaction</c> 与 <c>Commit</c>/<c>Rollback</c> 全归 ADO.NET。
        /// <para>
        /// 此前的用例名是「发出BEGIN」，断言 <c>SqlLog[0] == "BEGIN"</c> ——
        /// 那正是<b>把 bug 写成了断言</b>：双开事务时手工下发的那条 <c>BEGIN</c> 被当成契约锁住了。
        /// P24 又发现收尾侧是同型错误（裸 <c>COMMIT</c> 把驱动侧事务提前终结），
        /// 故这里把 <b>BEGIN / COMMIT 都不该出现</b> 一并钉死。
        /// </para>
        /// </summary>
        [Fact]
        public void 事务开启与收尾_都不下发TCL语句_由ADO_NET接管()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction tran = db.BeginTransaction())
            {
                Assert.DoesNotContain("BEGIN", connection.SqlLog);

                tran.Commit();

                // ★ P24：Commit 也不该往 SqlLog 里塞任何东西（收尾归 DbTransaction.Commit()）。
                Assert.DoesNotContain("COMMIT", connection.SqlLog);
                Assert.DoesNotContain("BEGIN", connection.SqlLog);
                Assert.Empty(connection.SqlLog);   // ADO.NET 那条不收进 SqlLog
            }
        }

        [Fact]
        public void Rollback_不下发ROLLBACK_由ADO_NET接管()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction tran = db.BeginTransaction())
            {
                tran.Rollback();
                // P24：回滚同样归 DbTransaction.Rollback()，框架不发裸 SQL。
                Assert.DoesNotContain("ROLLBACK", connection.SqlLog);
            }
        }

        // ─────────────── P23：真库逼出来的「提交/回滚之后事务状态没清」 ───────────────
        //
        // 这三条是 P22 补真库冒烟时**真库报错逼出来的**（Core 与 Dialect 当时全绿）：
        //   ① 显式 Commit 之后，_transaction / ActiveTransaction 没清 ⇒
        //      Dispose 时 `_transaction.Dispose()` 对**已提交**的事务又调一次 RollbackInternal()
        //      ⇒ SQLite 硬报错 `cannot rollback - no transaction is active`。
        //   ② 内层 Rollback 把**整个**事务状态清掉（TransactionState.Close()），
        //      导致外层再 Commit 时 `cannot commit - no transaction is active`。
        // 假连接此前**看得见** ① 却没拦住，是因为 FakeTransaction.Commit/Rollback 幂等、
        // 而 Dispose 这条路当时没有断言盯；这里把两条都钉死。

        /// <summary>
        /// 显式 <c>Commit()</c> 之后，<b>Context 上不能再持有那个已提交的事务</b> ——
        /// 否则 <c>Dispose()</c> 会对已提交的事务再 Dispose 一次（真库上 = 触发 RollbackInternal = 硬报错）。
        /// </summary>
        [Fact]
        public void Commit之后_连接不再持事务_Dispose不重复收尾()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                WaahDBLTransaction tran = db.BeginTransaction();
                tran.Commit();

                Assert.Null(connection.ActiveTransaction);   // 假事务自己已让位

                // 关键：Context 这一侧也必须已经松手。
                Assert.Null(GetContextTransaction(db));

                // Dispose 不得对已收尾的事务再动一次手（真库上这就是那条硬报错）。
                db.Dispose();
                Assert.True(connection.ActiveTransaction == null);
            }
        }

        /// <summary>显式 <c>Rollback()</c> 之后同理。</summary>
        [Fact]
        public void Rollback之后_连接不再持事务_Dispose不重复收尾()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                WaahDBLTransaction tran = db.BeginTransaction();
                tran.Rollback();

                Assert.Null(GetContextTransaction(db));

                db.Dispose();
                Assert.True(connection.ActiveTransaction == null);
            }
        }

        /// <summary>
        /// 事务里跑的命令必须<b>挂上</b>当前事务 —— 没挂上就是「命令在事务外执行」，
        /// 真库上表现为 Commit/Rollback 时 `no transaction is active`，并伴随数据丢失。
        /// </summary>
        [Fact]
        public void 事务内命令_必须绑定当前事务()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction tran = db.BeginTransaction())
            {
                connection.SqlLog.Clear();

                db.From<OrderProbe>().Where(x => x.Id == 1).ToList();

                Assert.NotEmpty(connection.SqlLog);
                Assert.NotNull(connection.LastCommandTransaction);   // 绑上了
                Assert.Same(connection.ActiveTransaction, connection.LastCommandTransaction);
            }
        }

        /// <summary>反射读 <see cref="WaahDBLContext"/> 私有字段 <c>_transaction</c>（P23 断言用）。</summary>
        private static object GetContextTransaction(WaahDBLContext context)
        {
            System.Reflection.FieldInfo field = typeof(WaahDBLContext).GetField(
                "_transaction",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return field == null ? null : field.GetValue(context);
        }

        [Fact]
        public void 嵌套事务_内层自动SAVEPOINT_内层Commit释放()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction outer = db.BeginTransaction())
                {
                    // depth=1：真事务由 ADO.NET 开，SqlLog 里没有 BEGIN。
                    Assert.Empty(connection.SqlLog);

                    using (WaahDBLTransaction inner = db.BeginTransaction())
                    {
                        // depth=2：自动 SAVEPOINT sp_1
                        Assert.Equal("SAVEPOINT sp_1", connection.SqlLog[0]);

                        inner.Commit();  // RELEASE SAVEPOINT sp_1
                        Assert.Equal("RELEASE SAVEPOINT sp_1", connection.SqlLog[1]);
                    }

                    outer.Commit();  // P24：真 COMMIT 归 ADO.NET，不再进 SqlLog
                    Assert.Equal(2, connection.SqlLog.Count);
                }
            }
        }

        [Fact]
        public void 嵌套事务_内层Rollback_回滚到SAVEPOINT()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction outer = db.BeginTransaction())
                {
                    WaahDBLTransaction inner = db.BeginTransaction();
                    inner.Rollback();  // 回滚到 sp_1

                    Assert.Equal("SAVEPOINT sp_1", connection.SqlLog[0]);
                    Assert.Equal("ROLLBACK TO SAVEPOINT sp_1", connection.SqlLog[1]);

                    // ★ P23（Bug6）：内层回滚**不得**清掉整个事务状态 ——
                    // 外层仍是 depth=1，它的 Commit 必须照常走到 ADO.NET 收尾。
                    outer.Commit();
                    Assert.Null(GetContextTransaction(db));
                }
            }
        }

        [Fact]
        public void SavePoint_命名保存点_三动作()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    tran.SavePoint("after_order");
                    Assert.Equal("SAVEPOINT after_order", connection.SqlLog[0]);

                    tran.RollbackToSavepoint("after_order");
                    Assert.Equal("ROLLBACK TO SAVEPOINT after_order", connection.SqlLog[1]);

                    tran.ReleaseSavepoint("after_order");
                    Assert.Equal("RELEASE SAVEPOINT after_order", connection.SqlLog[2]);
                }
            }
        }

        [Fact]
        public void Commit_语法糖_直接在db上调()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                db.BeginTransaction();
                db.Commit();
                // P24：COMMIT 归 ADO.NET ⇒ SqlLog 里什么都不该有。
                Assert.Empty(connection.SqlLog);
                Assert.Null(GetContextTransaction(db));   // 且 Context 已松手
            }
        }

        [Fact]
        public void Rollback_语法糖()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                db.BeginTransaction();
                db.Rollback();
                Assert.Empty(connection.SqlLog);
                Assert.Null(GetContextTransaction(db));
            }
        }

        [Fact]
        public void 无活动事务时Commit_抛异常()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<InvalidOperationException>(delegate { db.Commit(); });
            }
        }

        [Fact]
        public void 事务已提交后再Commit_抛异常()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                WaahDBLTransaction tran = db.BeginTransaction();
                tran.Commit();
                Assert.Throws<InvalidOperationException>(delegate { tran.Commit(); });
            }
        }

        [Fact]
        public void Dispose_未提交时自动回滚()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    // 不提交也不回滚，Dispose 兜底回滚
                }

                // P24：兜底回滚同样归 ADO.NET ⇒ 框架不发裸 ROLLBACK。
                Assert.Empty(connection.SqlLog);
                Assert.Null(connection.ActiveTransaction);   // 驱动侧事务已收尾
            }
        }

        [Fact]
        public void 事务内DML命令自动挂事务()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            using (WaahDBLContext db = CreateContext(connection))
            {
                using (WaahDBLTransaction tran = db.BeginTransaction())
                {
                    db.InsertInto<OrderProbe>()
                        .Columns(o => new { o.LotNo, o.Qty })
                        .Values(new OrderProbe { LotNo = "L001", Qty = 100m })
                        .Execute();

                    tran.Commit();
                }
            }

            // P22+P24：BEGIN / COMMIT 都不下发 ⇒ SqlLog 里只有业务语句这一条。
            Assert.Single(connection.SqlLog);
            Assert.Contains("INSERT INTO", connection.SqlLog[0]);
        }

        // ─────────────────── D228：提交/回滚失败必须冒泡 ───────────────────

        /// <summary>模拟驱动在提交期抛出的异常（延迟约束 / 串行化失败 / 死锁）。</summary>
        private sealed class FakeDbException : System.Data.Common.DbException
        {
            public FakeDbException(string message) : base(message) { }
        }

        /// <summary>
        /// ★ <b>D228 核心断言</b>：<c>Commit()</c> 抛异常时<b>必须原样冒泡</b>。
        /// <para>
        /// 缺陷形态：<c>OnTransactionEnded</c> 里曾有一句 <c>catch (DbException) { }</c>
        /// （P24 之前的遗留兜底，当时本框架会自己发裸 <c>COMMIT</c>）——
        /// 它的粒度是<b>整个</b> <c>DbException</c>，于是「约束冲突 / 串行化失败 / 死锁」
        /// 这些真正发生在提交期的失败被一起吞掉：事务实际回滚、数据一行没落盘，
        /// 调用方却以为提交成功。真库实测（PG 延迟唯一约束）：
        /// 裸 ADO 抛 <c>23505</c>，本库<b>不抛</b>，表里 0 行。
        /// </para>
        /// </summary>
        [Fact]
        public void 提交期失败_必须冒泡_不能静默当成成功()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction tran = db.BeginTransaction())
            {
                FakeTransaction raw = (FakeTransaction)connection.ActiveTransaction;
                raw.CommitFailure = new FakeDbException("commit failed: 23505");

                FakeDbException ex = Assert.Throws<FakeDbException>(delegate { tran.Commit(); });
                Assert.Contains("23505", ex.Message);

                // 绝不能因为吞了异常就把这层记成「已提交」
                Assert.False(raw.Committed);
            }
        }

        /// <summary>
        /// 显式 <c>Rollback()</c> 失败同样必须冒泡 —— 否则调用方以为已经回滚，
        /// 而底层事务可能还在挂起。
        /// </summary>
        [Fact]
        public void 回滚期失败_显式回滚必须冒泡()
        {
            FakeConnection connection = new FakeConnection();
            WaahDBLContext db = CreateContext(connection);
            WaahDBLTransaction tran = db.BeginTransaction();

            ((FakeTransaction)connection.ActiveTransaction).RollbackFailure =
                new InvalidOperationException("connection broken");

            Assert.Throws<InvalidOperationException>(delegate { tran.Rollback(); });

            tran.Dispose();   // Dispose 内部的兜底吞掉重试
            db.Dispose();
        }

        /// <summary>
        /// 但 <c>Dispose()</c> 路径必须<b>仍然吞掉</b>回滚异常 —— 那里的兜底是为了
        /// 不掩盖原始异常（<c>using</c> 正在展开一个已有异常时，Dispose 再抛会把它顶掉）。
        /// 这条与上一条一起把「该抛的抛、该吞的吞」钉成一对。
        /// </summary>
        [Fact]
        public void Dispose时回滚失败_不抛_以免掩盖原始异常()
        {
            FakeConnection connection = new FakeConnection();
            WaahDBLContext db = CreateContext(connection);

            using (WaahDBLTransaction tran = db.BeginTransaction())
            {
                ((FakeTransaction)connection.ActiveTransaction).RollbackFailure =
                    new InvalidOperationException("connection broken");

                // 不 Commit、不 Rollback —— 让 Dispose 走兜底回滚。
            }

            db.Dispose();   // 走到这里没抛即通过
        }

        // ─────────────── D230：异步出口必须真异步 ───────────────

        /// <summary><c>CommitAsync</c> 必须命中驱动的 <c>CommitAsync</c>（不是 <c>Commit</c>）。</summary>
        [Fact]
        public async System.Threading.Tasks.Task CommitAsync_标志位证明走了异步()
        {
            FakeConnection connection = new FakeConnection();
            WaahDBLContext db = CreateContext(connection);
            WaahDBLTransaction tran = db.BeginTransaction();

            FakeTransaction raw = (FakeTransaction)connection.ActiveTransaction;
            await tran.CommitAsync();

                Assert.True(raw.CommittedAsync, "CommitAsync 走了同步的 Commit() —— 异步 API 在阻塞");

                // ★ D348：<b>不再断言 Committed</b> —— 与 D346 对 Rollback 的修法一致：
                //   两个字段现在各自只代表一条路径，否则「同步还是异步」在替身上无法区分。

            db.Dispose();
        }

        /// <summary><c>RollbackAsync</c> 同理：必须命中驱动的 <c>RollbackAsync</c>。</summary>
        [Fact]
        public async System.Threading.Tasks.Task RollbackAsync_标志位证明走了异步()
        {
            FakeConnection connection = new FakeConnection();
            WaahDBLContext db = CreateContext(connection);
            WaahDBLTransaction tran = db.BeginTransaction();

            FakeTransaction raw = (FakeTransaction)connection.ActiveTransaction;
            await tran.RollbackAsync();

                Assert.True(raw.RolledBackAsync, "RollbackAsync 走了同步的 Rollback() —— 异步 API 在阻塞");

                // ★ D346：<b>不再断言 RolledBack</b> —— 那两个字段现在各自只代表一条路径
                //   （与 Committed / CommittedAsync 对称）。此前 RollbackAsync 内部也设 RolledBack，
                //   导致「同步还是异步」在替身上无法区分（D344 的假警报就是这么来的）。

            db.Dispose();
        }

        /// <summary>
        /// 异步路径同样是「失败必须冒泡」（D228 的铁律对异步版一字不改）。
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task CommitAsync_失败也必须冒泡()
        {
            FakeConnection connection = new FakeConnection();
            WaahDBLContext db = CreateContext(connection);
            WaahDBLTransaction tran = db.BeginTransaction();

            ((FakeTransaction)connection.ActiveTransaction).CommitFailure =
                new FakeDbException("commit failed: 23505");

            FakeDbException ex = await Assert.ThrowsAsync<FakeDbException>(
                delegate { return tran.CommitAsync(); });
            Assert.Contains("23505", ex.Message);

            tran.Dispose();
            db.Dispose();
        }

        /// <summary>取消令牌必须真的透传给驱动（而不是被忽略）。</summary>
        [Fact]
        public async System.Threading.Tasks.Task CommitAsync_取消令牌透传给驱动()
        {
            FakeConnection connection = new FakeConnection();
            WaahDBLContext db = CreateContext(connection);
            WaahDBLTransaction tran = db.BeginTransaction();

            FakeTransaction raw = (FakeTransaction)connection.ActiveTransaction;

            using (System.Threading.CancellationTokenSource cts =
                new System.Threading.CancellationTokenSource())
            {
                await tran.CommitAsync(cts.Token);
            }

            Assert.True(raw.CommittedAsync);
            db.Dispose();
        }

        // ─────────────────── 流式读器 × 事务生命周期（D241）───────────────────

        /// <summary>造单行数据（守卫用例只需要「读器开着」，内容无关）。</summary>
        private static DataTable BuildOneRow()
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("lot_no", typeof(string));
            table.Columns.Add("qty", typeof(decimal));
            table.Columns.Add("created_at", typeof(DateTime));
            table.Columns.Add("status", typeof(string));
            table.Rows.Add(1, "A", 10m, new DateTime(2026, 1, 1), "Pending");
            return table;
        }

        /// <summary>
        /// <b>★ D241</b>：流式读器开着时，事务生命周期的五个方法<b>全部</b>必须否决。
        /// <para>
        /// <b>为什么最外层 <c>Commit</c> / <c>Rollback</c> 是重灾区</b>：它们<b>不发 SQL</b>
        /// （直接调 <c>DbTransaction.Commit()</c> / <c>Rollback()</c>，见 P24），
        /// 所以走不到 <c>CreateCommand</c> —— 而那个守卫是唯一的拦截点。
        /// 后果在五家驱动上不同：SQL Server 报「已有打开的 DataReader」，
        /// 而 <b>MySQL / Oracle 往往直接提交成功、读器继续读旧快照</b> —— 数据已提交、
        /// 枚举却还在，属于「静默不一致」，比报错严重得多。
        /// </para>
        /// <para>
        /// SAVEPOINT 系列本来就会发 SQL（`_state.Execute` → `CreateCommand`），
        /// 间接已经被拦住；这里加显式守卫是为了**报文准确**（否则会说「不能再发命令」，
        /// 而用户调的是 `SavePoint`），并且提前到建命令之前。
        /// </para>
        /// </summary>
        [Fact]
        public void 事务生命周期方法_流式读器开着时_全部否决()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOneRow();

            WaahDBLContext db = CreateContext(connection);

            try
            {
                db.BeginTransaction();

                IEnumerator<OrderProbe> enumerator = db.From<OrderProbe>().Stream().GetEnumerator();

                try
                {
                    Assert.True(enumerator.MoveNext());

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(delegate { db.Commit(); }).Message);

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(delegate { db.Rollback(); }).Message);

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(delegate { db.SavePoint("sp1"); }).Message);

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { db.RollbackToSavepoint("sp1"); }).Message);

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { db.ReleaseSavepoint("sp1"); }).Message);
                }
                finally
                {
                    enumerator.Dispose();
                }

                // 读器关了 ⇒ 同一个事务可以正常提交（守卫只拦「读器还开着」）。
                db.Commit();
            }
            finally
            {
                db.Dispose();
            }
        }

        // ─────────────────── 事务句柄（Transaction 风格）的守卫（D242）───────────────────

        /// <summary>
        /// <b>★ D242</b>：<c>WaahDBLTransaction</c> 的显式方法在读器开着时全部否决。
        /// <para>
        /// <b>为什么这是上一轮的直接遗漏</b>：D241 只给 <c>WaahDBLContext</c> 的 6 处加了守卫，
        /// 而同一个事务还有第二种用法 —— <c>using var tx = db.BeginTransaction(); tx.Commit();</c>，
        /// 这才是 ADO.NET 的标准写法、也更常见。那 8 个出口当时全是裸的。
        /// </para>
        /// <para>
        /// <b>为什么 <c>Dispose</c> 不在这一条里</b>：它在 <c>using</c> 的 finally 里，
        /// 抛异常会掩盖块内的原始异常；更糟的是守卫一抛就会跳过真正的回滚，留下悬空事务。
        /// 所以 <c>Dispose</c> 走无守卫的 <c>RollbackCore</c>（见下一条用例）。
        /// </para>
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task 事务句柄的方法_流式读器开着时_全部否决()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOneRow();

            WaahDBLContext db = CreateContext(connection);

            try
            {
                WaahDBLTransaction transaction = db.BeginTransaction();

                IEnumerator<OrderProbe> enumerator = db.From<OrderProbe>().Stream().GetEnumerator();

                try
                {
                    Assert.True(enumerator.MoveNext());

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { transaction.Commit(); }).Message);

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { transaction.Rollback(); }).Message);

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { transaction.SavePoint("sp1"); }).Message);

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { transaction.RollbackToSavepoint("sp1"); }).Message);

                    // ★ 这一条最容易被漏：不支持 RELEASE SAVEPOINT 的方言直接 no-op、不发 SQL，
                    //   守卫若写在 no-op 判断里面，那条分支就完全不设防。
                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { transaction.ReleaseSavepoint("sp1"); }).Message);

                    await Assert.ThrowsAsync<InvalidOperationException>(
                        delegate { return transaction.CommitAsync(); });

                    await Assert.ThrowsAsync<InvalidOperationException>(
                        delegate { return transaction.RollbackAsync(); });
                }
                finally
                {
                    enumerator.Dispose();
                }

                // 读器关了 ⇒ 同一个句柄可以正常提交。
                transaction.Commit();
            }
            finally
            {
                db.Dispose();
            }
        }

        /// <summary>
        /// <b>★ D242</b>：<c>Dispose</c> 在读器开着时<b>不抛</b>，但仍要尽力回滚。
        /// <para>
        /// 两个要求互相冲突：抛能提示用户，但会掩盖原始异常、并跳过回滚留下悬空事务。
        /// 取舍是<b>保住回滚</b> —— 已知代价是「流式读器还开着时静默回滚」，
        /// 该场景的提示交给显式的 <c>Commit()</c> / <c>Rollback()</c>（它们有守卫）。
        /// </para>
        /// </summary>
        [Fact]
        public void 事务句柄Dispose_流式读器开着时_不抛且仍回滚()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOneRow();

            WaahDBLContext db = CreateContext(connection);

            try
            {
                WaahDBLTransaction transaction = db.BeginTransaction();
                FakeTransaction raw = (FakeTransaction)connection.ActiveTransaction;

                IEnumerator<OrderProbe> enumerator = db.From<OrderProbe>().Stream().GetEnumerator();
                Assert.True(enumerator.MoveNext());

                // 不抛（finally 里不能掩盖原异常），但事务必须真的回滚掉。
                transaction.Dispose();

                Assert.True(raw.RolledBack);

                enumerator.Dispose();
            }
            finally
            {
                db.Dispose();
            }
        }

        // ─────────────────── 第三组入口：批量通道的裸连接（D243）───────────────────

        /// <summary>
        /// <b>★ D243</b>：驱动级批量通道的<b>唯一连接入口</b>也必须被流式读器守卫住。
        /// <para>
        /// <b>为什么这是第三组</b>：守卫先是只挂在 <c>CreateCommand</c> 上（D236），
        /// D241 补了 Context 的事务方法、D242 补了事务句柄 —— 但
        /// <c>SqlBulkCopy</c> / <c>COPY</c> / <c>LOAD DATA</c> / 数组绑定这<b>一整族驱动级通道
        /// 根本不经过 <c>CreateCommand</c></b>：它们从 <c>GetOpenConnection()</c> 直接拿裸连接
        /// （8 个调用点）。守卫若只挂在命令出口上，这一族就是缺口。
        /// </para>
        /// <para>
        /// <b>为什么直接测入口而不是端到端</b>：<c>ExecuteBulk</c> 在无事务时会先
        /// <c>BeginTransaction()</c>（D241 已有守卫），会先撞那道门；
        /// 要走到这里必须先开事务。直接测入口既精确又不依赖批量方言能力。
        /// </para>
        /// </summary>
        [Fact]
        public void GetOpenConnection_流式读器开着时_否决()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOneRow();

            WaahDBLContext db = CreateContext(connection);

            try
            {
                IEnumerator<OrderProbe> enumerator = db.From<OrderProbe>().Stream().GetEnumerator();

                try
                {
                    Assert.True(enumerator.MoveNext());

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { db.GetOpenConnection(); }).Message);
                }
                finally
                {
                    enumerator.Dispose();
                }

                // 读器关了 ⇒ 正常拿到连接。
                Assert.NotNull(db.GetOpenConnection());
            }
            finally
            {
                db.Dispose();
            }
        }

        /// <summary>
        /// <b>★ D241</b>：流式读器开着时不能再开事务。
        /// <para>
        /// 读器是在「开事务之前」那条隐式边界上打开的，之后发出的命令却挂在事务上 ——
        /// 两套边界并存，用户以为自己在同一个事务里，实际不是。
        /// 这个场景比 Commit 更隐蔽：没有任何驱动会报错。
        /// </para>
        /// </summary>
        [Fact]
        public void BeginTransaction_流式读器开着时_否决()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOneRow();

            WaahDBLContext db = CreateContext(connection);

            try
            {
                IEnumerator<OrderProbe> enumerator = db.From<OrderProbe>().Stream().GetEnumerator();

                try
                {
                    Assert.True(enumerator.MoveNext());

                    Assert.Contains("流式读器",
                        Assert.Throws<InvalidOperationException>(
                            delegate { db.BeginTransaction(); }).Message);
                }
                finally
                {
                    enumerator.Dispose();
                }

                // 读器关了 ⇒ 可以开事务。
                WaahDBLTransaction transaction = db.BeginTransaction();
                transaction.Rollback();
            }
            finally
            {
                db.Dispose();
            }
        }
    }
}
