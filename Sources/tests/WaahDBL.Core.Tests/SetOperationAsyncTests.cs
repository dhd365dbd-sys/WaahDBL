using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 集合运算链的异步终态（D166）。
    /// <para>
    /// <b>这三条断的是「真的走了异步通道」，不是「结果对」</b>：结果对只能证明逻辑没错，
    /// 证明不了实现没有在 <c>async</c> 方法里悄悄调同步方法。判据是
    /// <see cref="FakeCommand"/> 上的异步调用计数 —— 基类的 <c>ExecuteScalarAsync</c> /
    /// <c>ExecuteReaderAsync</c> 默认就是「同步跑完包一个已完成 Task」，
    /// 不记账的话两种实现完全无法区分。
    /// </para>
    /// <para>
    /// ★ 关于 SQLite：它的驱动没有真异步（<c>SupportsTrueAsyncExecution = false</c>），
    /// 这是驱动事实，库不拦截也不模拟 —— 所以这里只验证 Core 的接线，不验证驱动行为。
    /// </para>
    /// </summary>
    public class SetOperationAsyncTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        private static DataTable BuildRows()
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("LotNo", typeof(string));

            table.Rows.Add(1, "A");
            table.Rows.Add(2, "B");
            return table;
        }

        private static IProjection<OrderProbe> Left(WaahDBLContext db)
        {
            return db.From<OrderProbe>().Select(o => new OrderProbe { Id = o.Id, LotNo = o.LotNo });
        }

        private static IProjection<OrderProbe> Right(WaahDBLContext db)
        {
            return db.From<OrderProbe>().Select(o => new OrderProbe { Id = o.Id, LotNo = o.LotNo });
        }

        [Fact]
        public async Task ToListAsync_走真异步读器()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<OrderProbe> rows = await Left(db).Union(Right(db)).ToListAsync();

                Assert.Equal(2, rows.Count);
                Assert.Equal(1, rows[0].Id);
                Assert.Equal("B", rows[1].LotNo);
            }

            Assert.True(connection.AsyncReaderCalls > 0, "ToListAsync 没有走 ExecuteReaderAsync 通道。");
        }

        [Fact]
        public async Task CountAsync_走真异步标量()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 9L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                long count = await Left(db).Union(Right(db)).CountAsync();
                Assert.Equal(9L, count);
            }

            Assert.True(connection.AsyncScalarCalls > 0, "CountAsync 没有走 ExecuteScalarAsync 通道。");
        }

        [Fact]
        public async Task AnyAsync_走真异步标量()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.True(await Left(db).Union(Right(db)).AnyAsync());
            }

            Assert.True(connection.AsyncScalarCalls > 0, "AnyAsync 没有走 ExecuteScalarAsync 通道。");
        }

        /// <summary>
        /// 取消令牌要真的传下去：已取消的令牌必须在<b>不执行任何 SQL</b> 的前提下抛
        /// （替身在异步入口的第一步就 <c>ThrowIfCancellationRequested</c>）。
        /// </summary>
        [Fact]
        public async Task 异步终态_传递取消令牌()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildRows();
            connection.ScalarResult = 1L;

            CancellationToken cancelled = new CancellationToken(canceled: true);

            using (WaahDBLContext db = CreateContext(connection))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => Left(db).Union(Right(db)).ToListAsync(cancelled));

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => Left(db).Union(Right(db)).CountAsync(cancelled));

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => Left(db).Union(Right(db)).AnyAsync(cancelled));
            }
        }
    }
}
