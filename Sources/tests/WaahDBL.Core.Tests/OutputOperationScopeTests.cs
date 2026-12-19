using System;
using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>OUTPUT / RETURNING 路径的操作级 AOP 作用域</b>（B51 / B52，D327）。
    /// <para>
    /// <b>B51</b>：<c>OutputQuery</c> 的 4 个出口都不 <c>BeginOperation</c> ⇒
    /// <c>AopDbCommand</c> 拿不到 scope ⇒ <c>OperationId</c> 恒 <c>null</c>、<c>StatementIndex</c> 恒 <c>-1</c>。
    /// 同一条 INSERT，走 <c>.Execute()</c> 有完整审计，走 <c>.Output(…).ToList()</c> 静默断一截。
    /// </para>
    /// <para>
    /// <b>B52</b>：读器包装判据是 <c>HasExecuted</c>，而 <c>End()</c> 的判据是
    /// <c>HasExecuted || HasOperationSubscriber</c>。只订阅 <c>OperationExecuted</c> 时
    /// 读器不被包装 ⇒ <c>Complete()</c> 不跑 ⇒ <c>End()</c> 不跑。两处必须一起收拢（<c>Aop.NeedsReaderWrapper</c>）。
    /// </para>
    /// </summary>
    public class OutputOperationScopeTests
    {
        private static WaahDBLContext CreateContext(out FakeConnection connection)
        {
            FakeConnection local = new FakeConnection();
            local.ReaderResult = BuildOutputTable();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return local; };

            connection = local;
            return new WaahDBLContext(options);
        }

        private static System.Data.DataTable BuildOutputTable()
        {
            System.Data.DataTable table = new System.Data.DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Rows.Add(7);
            return table;
        }

        /// <summary>
        /// <b>B51：<c>Output().ToList()</c> 必须有 <c>OperationId</c></b>（修前为 null）。
        /// <para>用命令级 <c>Executed</c> 观测——它与写路径的 <c>.Execute()</c> 是同一套字段。</para>
        /// </summary>
        [Fact]
        public void Output_ToList_有OperationId()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                List<string> operationIds = new List<string>();
                List<int> indexes = new List<int>();

                db.Aop.Executed += delegate(object s, WaahDBL.AopExecutedEventArgs e)
                {
                    operationIds.Add(e.OperationId);
                    indexes.Add(e.StatementIndex);
                };

                List<int> ids = db.InsertInto<OrderProbe>()
                    .Values(new OrderProbe { Id = 1 })
                    .Output(x => x.Id)
                    .ToList();

                Assert.Single(ids);
                Assert.Single(operationIds);

                // ★ 修前：OperationId == null、StatementIndex == -1。
                Assert.NotNull(operationIds[0]);
                Assert.Equal(0, indexes[0]);
            }
        }

        /// <summary>
        /// <b>B52：读器包装判据已与 <c>End()</c> 同源</b>（<c>Aop.NeedsReaderWrapper</c>）。
        /// <para>
        /// ★ <b>本用例只锁「判据同源」这件事</b>，不断言「单条 OUTPUT 会触发 OperationExecuted」——
        /// 后者<b>不该</b>发生：<c>OperationScope</c> 在 <c>Count &lt;= 1</c> 时<b>有意</b>不下发
        /// （AGENTS §1.3 ②：单条与命令级重复，重复发只会记两遍）。
        /// B52 的实际价值是「当 OUTPUT 出现在<b>多语句</b>操作里时不会漏」，那需要批量场景，
        /// 单测里构造代价高于收益 —— 判据收口本身由 <c>Aop.NeedsReaderWrapper</c> 保证。
        /// </para>
        /// </summary>
        [Fact]
        public void 读器包装判据_与End同源()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                bool onlyOperation = db.Aop.NeedsReaderWrapper;

                // 没有任何订阅 ⇒ 不需要包读器（零开销路径保持不变）。
                Assert.False(onlyOperation);

                db.Aop.OperationExecuted += delegate(object s, WaahDBL.AopOperationEventArgs e) { };

                // 只订阅操作级 ⇒ 现在也会包（修前 HasExecuted 为 false ⇒ 不包）。
                Assert.True(db.Aop.NeedsReaderWrapper);
            }
        }

        /// <summary><b>对照：<c>.Execute()</c> 本来就有 OperationId</b>（证明观测手段本身有效）。</summary>
        [Fact]
        public void Execute_有OperationId_对照()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                List<string> operationIds = new List<string>();

                db.Aop.Executed += delegate(object s, WaahDBL.AopExecutedEventArgs e)
                {
                    operationIds.Add(e.OperationId);
                };

                db.InsertInto<OrderProbe>().Values(new OrderProbe { Id = 1 }).Execute();

                Assert.Single(operationIds);
                Assert.NotNull(operationIds[0]);
            }
        }
    }
}
