using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 异步 API 测试（主计划 §4.18）。用内存假连接验证 8 个查询终态异步孪生 + DML ExecuteAsync
    /// 的 SQL 构建与返回物化正确，并确认同步方法仍可用、CancellationToken 正常传递。
    /// </summary>
    public class AsyncApiTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        private static DataTable BuildOrderRows()
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("lot_no", typeof(string));
            table.Columns.Add("qty", typeof(decimal));
            table.Columns.Add("created_at", typeof(DateTime));
            table.Columns.Add("status", typeof(string));

            table.Rows.Add(1, "A", 10m, new DateTime(2026, 1, 1), "Pending");
            table.Rows.Add(2, "B", 20m, new DateTime(2026, 1, 2), "Paid");

            return table;
        }

        [Fact]
        public async Task ToListAsync_物化实体列表()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<OrderProbe> list = await db.From<OrderProbe>().ToListAsync();

                Assert.Equal(2, list.Count);
                Assert.Equal(1, list[0].Id);
                Assert.Equal("B", list[1].LotNo);
                Assert.Equal(20m, list[1].Qty);
            }
        }

        [Fact]
        public async Task FirstAsync_返回第一行()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                OrderProbe first = await db.From<OrderProbe>().FirstAsync();
                Assert.Equal(1, first.Id);
            }
        }

        [Fact]
        public async Task FirstOrDefaultAsync_空结果返回null()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = new DataTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                OrderProbe result = await db.From<OrderProbe>().FirstOrDefaultAsync();
                Assert.Null(result);
            }
        }

        [Fact]
        public async Task SingleOrDefaultAsync_多行抛异常()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => db.From<OrderProbe>().SingleOrDefaultAsync());
            }
        }

        [Fact]
        public async Task CountAsync_渲染COUNT_STAR()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 42L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                long count = await db.From<OrderProbe>().Where(o => o.Status == "Paid").CountAsync();

                Assert.Equal(42L, count);
                Assert.Equal(
                    "SELECT COUNT(*) FROM \"dbo\".\"t_order\" WHERE \"status\" = @p0",
                    connection.LastSql);
            }
        }

        [Fact]
        public async Task AnyAsync_返回真()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 3L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                bool any = await db.From<OrderProbe>().AnyAsync();
                Assert.True(any);
            }
        }

        [Fact]
        public async Task ToDictionaryAsync_按键物化字典()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                Dictionary<int, OrderProbe> dict = await db.From<OrderProbe>().ToDictionaryAsync(o => o.Id);

                Assert.Equal(2, dict.Count);
                Assert.Equal("A", dict[1].LotNo);
                Assert.Equal("Paid", dict[2].Status);
            }
        }

        [Fact]
        public async Task ToScalarAsync_投影单值返回标量()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 88L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                long value = await db.From<OrderProbe>().ToScalarAsync(o => o.Id);

                Assert.Equal(88L, value);
                // ★ 与同步版同一条行集定义：只取一行 ⇒ SQL 带 LIMIT 1（见 QueryBuilder.ToScalar）。
                Assert.Equal(
                    "SELECT \"Id\" FROM \"dbo\".\"t_order\" LIMIT 1",
                    connection.LastSql);
            }
        }

        [Fact]
        public async Task ToListAsync_传递CancellationToken()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    List<OrderProbe> list = await db.From<OrderProbe>().ToListAsync(cts.Token);
                    Assert.Equal(2, list.Count);
                }
            }
        }

        [Fact]
        public async Task ExecuteAsync_Insert返回影响行数()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                int affected = await db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty, o.Status })
                    .Values(new OrderProbe { LotNo = "A", Qty = 10m, Status = "Pending" })
                    .ExecuteAsync();

                Assert.Equal(0, affected);
                Assert.StartsWith("INSERT INTO \"dbo\".\"t_order\"", connection.LastSql);
            }
        }

        [Fact]
        public async Task ExecuteAsync_Update()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                await db.Update<OrderProbe>()
                    .Set(o => o.Status, "Paid")
                    .Where(o => o.Id == 1)
                    .ExecuteAsync();

                Assert.StartsWith("UPDATE \"dbo\".\"t_order\"", connection.LastSql);
            }
        }

        [Fact]
        public async Task ExecuteAsync_Delete()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                await db.Delete<OrderProbe>()
                    .Where(o => o.Status == "Cancelled")
                    .ExecuteAsync();

                Assert.StartsWith("DELETE FROM \"dbo\".\"t_order\"", connection.LastSql);
            }
        }

        [Fact]
        public async Task 投影链_ToListAsync()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = new DataTable();
            table.Columns.Add("LotNo", typeof(string));
            table.Columns.Add("Qty", typeof(decimal));
            table.Rows.Add("A", 10m);
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                var list = await db.From<OrderProbe>()
                    .Select(o => new { o.LotNo, o.Qty })
                    .ToListAsync();

                Assert.Single(list);
                Assert.Equal("A", list[0].LotNo);
            }
        }

        [Fact]
        public void 同步方法_仍然可用()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            // Count() 走 ExecuteScalar（不是读器）⇒ 假连接必须同时给出标量结果，
            // 否则它返回默认 null、Count() 折成 0L —— 这正是原来那条 `count >= 0` 恒真的原因。
            connection.ScalarResult = 2L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<OrderProbe> list = db.From<OrderProbe>().ToList();
                OrderProbe first = db.From<OrderProbe>().First();
                long count = db.From<OrderProbe>().Count();

                Assert.Equal(2, list.Count);
                Assert.Equal(1, first.Id);

                // ★ 原来写 `Assert.True(count >= 0)` —— long 恒 ≥ 0，这条断言永远不会红。
                //    Count() 是三件套里的第三件，不钉住值就等于没测。
                Assert.Equal(2L, count);
            }
        }
    }
}
