using System;
using System.Data;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>DML OUTPUT 的标量出口：多行必须抛</b>（#141）。
    /// <para>
    /// <b>此前是什么样</b>：<c>OutputQuery.ToScalar()</c> 走 <c>ExecuteScalar()</c>，
    /// <c>UPDATE … OUTPUT …</c> 命中多行时只返回第一行的值，<b>不报警</b>。
    /// 多出来的行不会消失 —— 它们对应的数据<b>已经被这条 DML 改掉了</b>，
    /// 静默丢结果会让调用方误判「影响了多少行」。
    /// </para>
    /// <para>
    /// ★ <b>为什么不能像查询链的 <c>ToScalar</c> 那样在 SQL 上补 <c>TOP (1)</c></b>：
    /// 查询链那条是 <c>SELECT</c>，限行只改变<b>读多少行</c>；
    /// 这一条是 <c>UPDATE / DELETE / INSERT</c>，限行等于限<b>改多少行</b>
    /// （<c>UPDATE TOP (1) …</c> 只会改一行）。那是把「取一行的值」偷偷变成
    /// 「只影响一行」，属于语义偷换。所以这里只能是<b>读出来再判断</b>。
    /// </para>
    /// </summary>
    public class OutputScalarMultiRowTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection, DataTable readerResult)
        {
            connection.ReaderResult = readerResult;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        private static DataTable Rows(params object[] ids)
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(long));
            for (int i = 0; i < ids.Length; i++)
            {
                table.Rows.Add(ids[i]);
            }

            return table;
        }

        /// <summary>多行 ⇒ 抛，报文必须说清「数据已经被改了，不能静默丢行」并给出两条出路。</summary>
        [Fact]
        public void OUTPUT_多行_ToScalar抛()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, Rows(1L, 2L, 3L)))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    // 用 DELETE 而不是 UPDATE：Update 的 Output 只有双参（inserted/deleted）重载，
                    // 这里只想验「标量出口读到多行」，用单参更直接。
                    db.Delete<OrderProbe>()
                        .Where(o => o.Qty > 0)
                        .Output(o => o.Id)
                        .ToScalar();
                });

                Assert.Equal("多行 OUTPUT 标量", ex.Feature);
                Assert.Contains("多行", ex.Message);
                // 两条出路都要在：ToList() 拿全量 / Where 收窄到一行。
                Assert.Contains("ToList", ex.Message);
                Assert.Contains("Where", ex.Message);
                // ★ 必须解释「为什么不能加 TOP(1)」——否则用户的第一反应就是「那你加个限行不就行了」。
                Assert.Contains("TOP", ex.Message);
            }
        }

        /// <summary>反向断言：恰好一行的时候必须正常返回（守卫不能把常规自增回填砍掉）。</summary>
        [Fact]
        public void OUTPUT_恰好一行_正常返回()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, Rows(42L)))
            {
                int id = db.Delete<OrderProbe>()
                    .Where(o => o.Id == 42)
                    .Output(o => o.Id)
                    .ToScalar();

                Assert.Equal(42, id);
            }
        }

        /// <summary>
        /// 反向断言：<b>0 行</b>不能变成「多行抛」，也不能变成假的 0。
        /// 目标类型可空时如实体为 <c>null</c>（与 <c>ExecuteScalar</c> 的 NULL 语义一致）。
        /// </summary>
        [Fact]
        public void OUTPUT_零行_可空类型返回null()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, Rows()))
            {
                int? id = db.Delete<OrderProbe>()
                    .Where(o => o.Id == 42)
                    .Output(o => (int?)o.Id)
                    .ToScalar();

                Assert.False(id.HasValue);
            }
        }
    }
}
