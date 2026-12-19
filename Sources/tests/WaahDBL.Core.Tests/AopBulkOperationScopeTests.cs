using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>批量插入的三个入口必须有操作级 AOP 作用域</b>（B21 / D311）。
    /// <para>
    /// <b>缺陷</b>：全库 <c>BeginOperation</c> 的 8 个调用点里，
    /// <c>ExecuteBulk()</c> / <c>ExecuteBulkAsync()</c> / <c>ExecuteBulkInTransaction()</c>
    /// <b>一个都不在</b>。没有作用域 ⇒
    /// </para>
    /// <list type="bullet">
    /// <item>命令级事件的 <c>OperationId</c> 恒为 <c>null</c>（<c>AopDbCommand</c> 从 <c>CurrentScope</c> 取）；</item>
    /// <item>操作级 <c>OperationExecuted</c> <b>一次都不发</b>（<c>Aop</c> 在 <c>snapshot.Count &lt;= 1</c> 时直接 return，
    /// 而没有 scope 时连 snapshot 都不存在）；</item>
    /// <item><c>AuditValue</c> 的「行 × 列」回调没有 id ⇒ 恰恰在最需要聚合的地方失效。</item>
    /// </list>
    /// <para>
    /// ⇒ 同一次「批量插入 N 行」，走 <c>Execute()</c> 有完整审计，走 <c>ExecuteBulk()</c> 审计链静默断一截。
    /// </para>
    /// <para>
    /// <b>为什么测试没抓到</b>：<c>AopOperationTests</c> 的批量用例用的是
    /// <c>.Values(Rows(250)).BatchSize(100).Execute()</c> —— 走 <c>Execute()</c>；
    /// 全仓 <c>Aop*</c> 测试里 <c>ExecuteBulk</c> 零命中。
    /// </para>
    /// </summary>
    public class AopBulkOperationScopeTests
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
                rows.Add(new OrderProbe { LotNo = "LOT-" + i, Qty = 1m });
            }

            return rows;
        }

        /// <summary>
        /// <b>ExecuteBulk 的语句级事件必须带 OperationId</b>。
        /// <para>
        /// 这是缺陷最直接的判据：修前每条 SQL 的 <c>OperationId</c> 都是 <c>null</c>，
        /// 于是「把 N 条 SQL 聚成一次审计」（<c>Aop</c> 明文声明支持的能力）在批量路径上做不到。
        /// </para>
        /// <para>
        /// 用 <c>MultiRowValues</c> 通道：它走 <c>CreateCommand</c>，**有**语句级事件
        /// （原生通道没有，那一条是 <c>Aop</c> 已声明的设计，不在本缺陷范围内）。
        /// </para>
        /// </summary>
        [Fact]
        public void ExecuteBulk_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 100;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> operationIds = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { operationIds.Add(e.OperationId); };

                db.InsertInto<OrderProbe>()
                    .Values(Rows(250))
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow });

                Assert.NotEmpty(connection.SqlLog);

                // ★ 修前：全是 null。修后：全部同一个非 null id（整批属于同一次操作）。
                Assert.All(operationIds, delegate(string id) { Assert.NotNull(id); });
                Assert.Single(new HashSet<string>(operationIds));
            }
        }

        /// <summary>
        /// <b>ExecuteBulk 会发操作级事件</b>（只要这一批产生了多条语句）。
        /// <para>
        /// 300 行 + BatchSize 100 ⇒ 多条语句 ⇒ <c>OperationExecuted</c> 应当发一次且只有一次。
        /// 修前这个计数恒为 0（没有 scope 就没有「操作」这个概念）。
        /// </para>
        /// </summary>
        [Fact]
        public void ExecuteBulk_发一次操作级事件()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 100;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopOperationEventArgs> operations = new List<AopOperationEventArgs>();
                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e) { operations.Add(e); };

                db.InsertInto<OrderProbe>()
                    .Values(Rows(300))
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow, BatchSize = 100 });

                Assert.Single(operations);
                Assert.Equal(SqlStatementKind.Insert, operations[0].Kind);
                Assert.True(operations[0].Statements.Count > 1);
            }
        }

        /// <summary>
        /// <b>异步入口同样有作用域</b>：<c>ExecuteBulkAsync</c> 是独立实现（不是包装），
        /// 所以两处都必须挂 —— 只修同步就是 P-01 的老形状。
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task ExecuteBulkAsync_语句级事件带OperationId()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 100;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> operationIds = new List<string>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { operationIds.Add(e.OperationId); };

                await db.InsertInto<OrderProbe>()
                    .Values(Rows(50))
                    .ExecuteBulkAsync(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow });

                Assert.NotEmpty(connection.SqlLog);
                Assert.All(operationIds, delegate(string id) { Assert.NotNull(id); });
            }
        }
    }
}
