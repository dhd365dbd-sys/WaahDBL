using System;
using System.Collections.Generic;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>操作级 AOP</b>（V90）：一次逻辑操作（批量 DML 被拆成多条 SQL）只发一次汇总事件。
    /// <para>
    /// 修前只有命令级事件：250 行批量更新呈现为 <b>3 次</b> <c>Executed</c>，每次只带其中一块，
    /// 想记「这次操作到底发了什么」的人只能自己拼（或用 <c>ToRendered()</c>——那只给第一块）。
    /// </para>
    /// <para>
    /// 关键边界：<b>命令级必须原样保留</b>（慢 SQL 定位、单条失败、逐条审计都依赖它），
    /// 操作级是叠加在上面的一层汇总，不是替代。
    /// </para>
    /// </summary>
    public class AopOperationTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static List<OrderProbe> Rows(int count)
        {
            List<OrderProbe> rows = new List<OrderProbe>(count);
            for (int i = 1; i <= count; i++)
            {
                rows.Add(new OrderProbe { Id = i, Qty = i });
            }

            return rows;
        }

        /// <summary>250 行 / 默认 BatchSize 100 ⇒ 3 块 ⇒ 操作级只发 1 次，事件里带 3 条。</summary>
        [Fact]
        public void 批量更新_操作级只发一次且带全部语句()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 100;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopOperationEventArgs> operations = new List<AopOperationEventArgs>();
                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e) { operations.Add(e); };

                int total = db.Update<OrderProbe>().Set(o => o.Qty).Values(Rows(250)).Execute();

                Assert.Equal(300, total);
                Assert.Single(operations);

                AopOperationEventArgs op = operations[0];
                Assert.Equal(SqlStatementKind.Update, op.Kind);
                Assert.Equal(3, op.Statements.Count);
                Assert.True(op.IsBatched);
                Assert.Equal(300, op.TotalRowsAffected);
                Assert.Null(op.Exception);
                Assert.True(op.Elapsed > TimeSpan.Zero);

                // 三条语句各自带自己的 SQL（不是同一块重复三遍）。
                for (int i = 0; i < op.Statements.Count; i++)
                {
                    Assert.Contains("UPDATE", op.Statements[i].Sql);
                    Assert.Equal(100, op.Statements[i].RowsAffected);
                }
            }
        }

        /// <summary>
        /// <b>只订阅操作级也必须收到</b>：<c>AopDbCommand.End</c> 原先的判据是
        /// 「有 Executed 订阅者才继续」，只订阅操作级会拿到空汇总。
        /// </summary>
        [Fact]
        public void 只订阅操作级_也能收到汇总()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 100;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int opCount = 0;
                int executedCount = 0;
                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e) { opCount++; };
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executedCount++; };

                db.Update<OrderProbe>().Set(o => o.Qty).Values(Rows(250)).Execute();

                Assert.Equal(1, opCount);
                // 顺带验证：命令级仍然是 3 次，没有被"合并"掉。
                Assert.Equal(3, executedCount);
            }
        }

        /// <summary>
        /// <b>反向断言</b>：单条 SQL 的更新（Where 形态）<b>不</b>发操作级事件 ——
        /// 单条操作与单条命令等价，再发一次只会让同一件事被记两遍。
        /// </summary>
        [Fact]
        public void 单条更新_不发操作级事件()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int opCount = 0;
                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e) { opCount++; };

                db.Update<OrderProbe>().Set(o => o.Qty, 1m).Where(o => o.Id == 1).Execute();

                Assert.Equal(0, opCount);
            }
        }

        /// <summary>删除同构：250 行 ⇒ 3 块 ⇒ 1 次操作级事件。</summary>
        [Fact]
        public void 批量删除_操作级只发一次且带全部语句()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 100;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopOperationEventArgs> operations = new List<AopOperationEventArgs>();
                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e) { operations.Add(e); };

                int total = db.Delete<OrderProbe>().Values(Rows(250)).Execute();

                Assert.Equal(300, total);
                Assert.Single(operations);
                Assert.Equal(SqlStatementKind.Delete, operations[0].Kind);
                Assert.Equal(3, operations[0].Statements.Count);
            }
        }

        /// <summary>
        /// <b>零开销验证</b>：没有订阅者时 <c>BeginOperation</c> 返回 null，批量路径照常工作。
        /// （行为断言：不订阅也能正常执行，且不会因为 scope 为 null 而 NRE。）
        /// </summary>
        [Fact]
        public void 无订阅者时批量照常执行()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 100;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int total = db.Update<OrderProbe>().Set(o => o.Qty).Values(Rows(250)).Execute();
                Assert.Equal(300, total);
                Assert.Equal(3, connection.SqlLog.Count);
            }
        }

        /// <summary>批量插入同构：250 行 + BatchSize(100) ⇒ 3 块 ⇒ 1 次操作级事件。</summary>
        [Fact]
        public void 批量插入_操作级只发一次且带全部语句()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 100;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopOperationEventArgs> operations = new List<AopOperationEventArgs>();
                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e) { operations.Add(e); };

                int total = db.InsertInto<OrderProbe>()
                    .Values(Rows(250))
                    .BatchSize(100)
                    .Execute();

                Assert.Equal(300, total);
                Assert.Single(operations);
                Assert.Equal(SqlStatementKind.Insert, operations[0].Kind);
                Assert.Equal(3, operations[0].Statements.Count);
                Assert.Contains("INSERT", operations[0].Statements[0].Sql);
            }
        }

        /// <summary>
        /// <b>反向断言</b>：单行插入只有一条 SQL，操作级不发（否则同一件事被记两遍）。
        /// <para>
        /// 这条是「<c>OperationScope</c> 在 <c>Statements.Count &lt;= 1</c> 时不发事件」的直接验证。
        /// </para>
        /// </summary>
        [Fact]
        public void 单行插入_不发操作级事件()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int opCount = 0;
                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e) { opCount++; };

                db.InsertInto<OrderProbe>().Values(Rows(1)).Execute();

                Assert.Equal(0, opCount);
                Assert.Single(connection.SqlLog);
            }
        }
    }
}
