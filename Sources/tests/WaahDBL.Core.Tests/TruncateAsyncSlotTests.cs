using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>TRUNCATE 的同步与异步必须同一套门禁</b>（P37）：表位失效时两个出口都在发 SQL 前拒绝。
    /// </summary>
    public class TruncateAsyncSlotTests
    {
        private sealed class DroppedGuard : ITempTableGuard
        {
            public bool IsDropped
            {
                get { return true; }
            }

            public void VerifyExists()
            {
                // IsDropped 已经为真，不会走到这里。
            }
        }

        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>同步与异步必须同一套门禁</b>：临时表表位已失效时，两个出口都要在<b>发 SQL 之前</b>拒绝。
        /// <para>
        /// 此前异步版只 <c>ThrowIfDisposed</c>，于是同一个失效表位：同步说"表位已失效"，
        /// 异步一路走到数据库报"对象不存在"——成因被埋掉。
        /// </para>
        /// </summary>
        [Fact]
        public async Task Truncate_失效表位_同步与异步都拒绝()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            TableSlot slot = TableSlot.Temp("tmp_x", null, "t", new DroppedGuard());

            using (WaahDBLContext db = CreateContext(connection))
            {
                InvalidOperationException sync = Assert.Throws<InvalidOperationException>(
                    delegate { db.Truncate<OrderProbe>(slot); });

                Assert.Contains("已失效", sync.Message);

                InvalidOperationException asyncEx = await Assert.ThrowsAsync<InvalidOperationException>(
                    delegate { return db.TruncateAsync<OrderProbe>(slot); });

                Assert.Contains("已失效", asyncEx.Message);

                // ★ 关键：一条 SQL 都不该发出去（门禁在执行之前）。
                Assert.Empty(connection.SqlLog);
            }
        }
    }
}
