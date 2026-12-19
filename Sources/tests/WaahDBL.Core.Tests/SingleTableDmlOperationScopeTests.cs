using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>单表 UPDATE / DELETE 的单语句分支也要有操作级作用域</b>（B34 / D316）。
    /// <para>
    /// <b>缺陷</b>：<c>UpdateDeleteBuilders</c> 里 4 处 <c>BeginOperation</c> 全部在
    /// <c>_rows != null</c> 的<b>批量</b>分支内；单语句分支直接
    /// <c>CreateCommand(rendered, kind) + ExecuteNonQuery()</c>，没有作用域。
    /// </para>
    /// <para>
    /// <b>后果不是「OperationExecuted 不发」</b>（单条语句 <c>snapshot.Count &lt;= 1</c>，按设计就不发），
    /// 而是<b>命令级事件的 <c>OperationId</c> / <c>StatementIndex</c> 恒为 null / -1</b> ——
    /// <c>AopDbCommand</c> 只在 <c>CurrentScope != null</c> 时才 <c>AttachToOperation</c>。
    /// 审计侧按 id 聚合、D288 的「这条走了哪台」标记都依赖它。
    /// </para>
    /// <para>
    /// <b>P-09 的另一半</b>：多表 DML 的注释（D312）写着「与单表 Update / Delete 一致」，
    /// 而单表实际没挂 —— 注释与实现不符。
    /// </para>
    /// </summary>
    public class SingleTableDmlOperationScopeTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary><b>单表 UPDATE（同步）的命令级事件必须带 <c>OperationId</c></b>。</summary>
        [Fact]
        public void 单表UPDATE_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> ids = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { ids.Add(e.OperationId); };

                db.Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .Where(o => o.Id == 1)
                    .Execute();

                Assert.NotEmpty(ids);
                Assert.All(ids, delegate(string id) { Assert.NotNull(id); });
            }
        }

        /// <summary><b>单表 UPDATE（异步）</b>—— 异步是独立实现，两处都得挂。</summary>
        [Fact]
        public async Task 单表UPDATE_异步_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> ids = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { ids.Add(e.OperationId); };

                await db.Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .Where(o => o.Id == 1)
                    .ExecuteAsync();

                Assert.NotEmpty(ids);
                Assert.All(ids, delegate(string id) { Assert.NotNull(id); });
            }
        }

        /// <summary><b>单表 DELETE（同步）</b>。</summary>
        [Fact]
        public void 单表DELETE_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> ids = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { ids.Add(e.OperationId); };

                db.Delete<OrderProbe>()
                    .Where(o => o.Id == 1)
                    .Execute();

                Assert.NotEmpty(ids);
                Assert.All(ids, delegate(string id) { Assert.NotNull(id); });
            }
        }

        /// <summary><b>单表 DELETE（异步）</b>。</summary>
        [Fact]
        public async Task 单表DELETE_异步_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> ids = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { ids.Add(e.OperationId); };

                await db.Delete<OrderProbe>()
                    .Where(o => o.Id == 1)
                    .ExecuteAsync();

                Assert.NotEmpty(ids);
                Assert.All(ids, delegate(string id) { Assert.NotNull(id); });
            }
        }
    }
}
