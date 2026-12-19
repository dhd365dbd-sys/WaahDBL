using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>AOP 操作作用域必须按 Context 隔离、且并发安全</b>（P37）。
    /// <para>
    /// <b>缺陷形态</b>：作用域存在 <c>static AsyncLocal</c> 里 —— 它只按「异步流」分组，
    /// <b>不区分 Context</b>。于是同一个异步流里两个 Context 各自批量写时，
    /// 后者的语句会并入前者的作用域：汇总里混进别的 Context 的 SQL，
    /// <c>TotalRowsAffected</c> 也跟着加错。文档那句「另开 Context 写审计表可以避开」是假的。
    /// </para>
    /// <para>
    /// 另一半：作用域里的 <c>List&lt;AopExecutedEventArgs&gt;</c> 是裸 <c>List</c>，
    /// 多线程 <c>Add</c> 会丢元素或破坏内部数组 —— 丢的正是审计汇总本身，且不报错。
    /// </para>
    /// </summary>
    public class AopScopeIsolationTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>两个 Context 各自的操作作用域不得互相看见</b>：
        /// A 开着作用域时，B 上执行的语句<b>不能</b>落进 A 的汇总。
        /// </summary>
        [Fact]
        public void 操作作用域_不跨Context串台()
        {
            FakeConnection ca = new FakeConnection();
            ca.NonQueryResult = 1;

            FakeConnection cb = new FakeConnection();
            cb.NonQueryResult = 1;

            using (WaahDBLContext a = CreateContext(ca))
            using (WaahDBLContext b = CreateContext(cb))
            {
                List<AopOperationEventArgs> eventsOnA = new List<AopOperationEventArgs>();
                a.Aop.OperationExecuted += delegate(object sender, AopOperationEventArgs e) { eventsOnA.Add(e); };

                // B 也订阅（否则 B 的 BeginOperation 直接返回 null，串不串台都看不出来）。
                b.Aop.OperationExecuted += delegate(object sender, AopOperationEventArgs e) { };

                using (a.Aop.BeginOperation(SqlStatementKind.Update))
                {
                    // A 自己两条（>1 条才会发汇总）。
                    a.Ado.ExecuteNonQuery("UPDATE a1 SET x = 1");
                    a.Ado.ExecuteNonQuery("UPDATE a2 SET x = 2");

                    // 同一个异步流里，B 也发两条 —— 修复前它们会被 append 进 A 的作用域。
                    b.Ado.ExecuteNonQuery("UPDATE b1 SET x = 1");
                    b.Ado.ExecuteNonQuery("UPDATE b2 SET x = 2");
                }

                Assert.Single(eventsOnA);
                Assert.Equal(2, eventsOnA[0].Statements.Count);

                foreach (AopExecutedEventArgs statement in eventsOnA[0].Statements)
                {
                    Assert.StartsWith("UPDATE a", statement.Sql);
                }
            }
        }

        /// <summary>
        /// <b>并发 append 不丢元素</b>：8 个线程各追加 2000 条，最终汇总必须是 16000 条。
        /// <para>
        /// 直接调 <c>AppendStatement</c>（绕过 Ado）—— 要测的是<b>那个列表的并发安全</b>，
        /// 不是假连接的线程模型。裸 <c>List.Add</c> 在这种规模下几乎必然少元素（会红）。
        /// </para>
        /// </summary>
        [Fact]
        public void 操作作用域_并发追加不丢元素()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopOperationEventArgs> events = new List<AopOperationEventArgs>();
                db.Aop.OperationExecuted += delegate(object sender, AopOperationEventArgs e) { events.Add(e); };

                const int Threads = 8;
                const int PerThread = 2000;

                AopExecutingEventArgs before = new AopExecutingEventArgs(
                    SqlStatementKind.Update, "UPDATE t SET x = 1", CommandType.Text, null,
                    DateTimeOffset.Now, 0);

                AopExecutedEventArgs executed = new AopExecutedEventArgs(
                    before, TimeSpan.Zero, 1, null, null, null);

                using (db.Aop.BeginOperation(SqlStatementKind.Update))
                {
                    Thread[] workers = new Thread[Threads];

                    for (int t = 0; t < Threads; t++)
                    {
                        workers[t] = new Thread(delegate()
                        {
                            for (int i = 0; i < PerThread; i++)
                            {
                                db.Aop.AppendStatement(executed);
                            }
                        });
                        workers[t].Start();
                    }

                    for (int t = 0; t < Threads; t++)
                    {
                        workers[t].Join();
                    }
                }

                Assert.Single(events);
                Assert.Equal(Threads * PerThread, events[0].Statements.Count);
            }
        }
    }
}
