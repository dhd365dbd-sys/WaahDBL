using System;
using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>多表 DML 的四个执行入口必须有操作级 AOP 作用域</b>（B25 / D312）。
    /// <para>
    /// <b>缺陷</b>：<c>MultiTableUpdateDeleteBuilders</c> 的 <c>Execute</c> / <c>ExecuteAsync</c>
    /// （UPDATE 与 DELETE 各一对）内部只有 <c>Render() + CreateCommand + ExecuteNonQuery</c>，
    /// 没有 <c>BeginOperation</c>。而单表 Update / Delete / Insert / Upsert 全都有。
    /// </para>
    /// <para>
    /// <b>口径收窄</b>：<c>Aop</c> 在 <c>snapshot.Count &lt;= 1</c> 时<b>不发</b>操作级事件 ——
    /// 多表 DML 通常只有一条语句，所以本条的缺口<b>不是</b>「<c>OperationExecuted</c> 不发」，
    /// 而是<b>命令级事件的 <c>OperationId</c> / <c>StatementIndex</c> 恒为 null / -1</b>
    /// （<c>AopDbCommand</c> 只在 <c>CurrentScope != null</c> 时才 <c>AttachToOperation</c>）。
    /// 审计侧按 <c>OperationId</c> 聚合、以及 D288 的「这条走了哪台」标记，都依赖它。
    /// </para>
    /// </summary>
    public class MultiTableDmlOperationScopeTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            TestDialect dialect = new TestDialect();
            dialect.Capabilities.SupportsMultiTableUpdate = true;
            dialect.Capabilities.SupportsMultiTableDelete = true;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>多表 UPDATE 的语句级事件必须带 <c>OperationId</c></b>（修前恒为 null）。
        /// </summary>
        [Fact]
        public void 多表UPDATE_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> ids = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { ids.Add(e.OperationId); };

                db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .AllowAllRows()
                    .Execute();

                Assert.NotEmpty(connection.SqlLog);
                Assert.All(ids, delegate(string id) { Assert.NotNull(id); });
            }
        }

        /// <summary>
        /// <b>多表 UPDATE 的异步入口同样带 id</b>：<c>ExecuteAsync</c> 是独立实现，
        /// 只修同步就是 P-01 的老形状。
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task 多表UPDATE_异步_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> ids = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { ids.Add(e.OperationId); };

                await db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .AllowAllRows()
                    .ExecuteAsync();

                Assert.NotEmpty(connection.SqlLog);
                Assert.All(ids, delegate(string id) { Assert.NotNull(id); });
            }
        }

        /// <summary><b>多表 DELETE 的同步入口同样带 id</b>。</summary>
        [Fact]
        public void 多表DELETE_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 2;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> ids = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { ids.Add(e.OperationId); };

                db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Delete<OrderProbe>()
                    .AllowAllRows()
                    .Execute();

                Assert.NotEmpty(connection.SqlLog);
                Assert.All(ids, delegate(string id) { Assert.NotNull(id); });
            }
        }

        /// <summary><b>多表 DELETE 的异步入口同样带 id</b>（四个入口逐个覆盖，不靠「方法名像」）。</summary>
        [Fact]
        public async System.Threading.Tasks.Task 多表DELETE_异步_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 2;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> ids = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { ids.Add(e.OperationId); };

                await db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Delete<OrderProbe>()
                    .AllowAllRows()
                    .ExecuteAsync();

                Assert.NotEmpty(connection.SqlLog);
                Assert.All(ids, delegate(string id) { Assert.NotNull(id); });
            }
        }
    }
}
