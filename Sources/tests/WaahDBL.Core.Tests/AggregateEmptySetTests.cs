using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>空集上的标量聚合</b>（V89）：<c>Sum</c> 返回 0，<c>Min</c>/<c>Max</c>/<c>Average</c> 抛。
    /// <para>
    /// 修前一律返回 <c>0m</c> —— 于是「表里没有数据」被读成「最小值是 0」「均值是 0」，
    /// 调用方无法区分。LINQ 的 <c>Enumerable.Min/Max/Average</c> 对空序列抛
    /// <c>InvalidOperationException</c>，而 <c>Sum</c> 返回 0；本库 P32 也立过同一条规矩
    /// （NULL 不得静默变成非空值类型的默认值，见 <c>OuterJoinNullGuard</c>）。
    /// </para>
    /// <para>
    /// 这里用 <see cref="FakeConnection.ScalarResult"/> = <c>null</c> 模拟「SQL 返回 NULL」，
    /// 与空集 / 所选列全 NULL 在驱动层看到的东西完全一致。
    /// </para>
    /// </summary>
    public class AggregateEmptySetTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static FakeConnection EmptySet()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = null;   // 驱动读到的 NULL
            return connection;
        }

        [Theory]
        [InlineData("Min")]
        [InlineData("Max")]
        [InlineData("Average")]
        public void 空集上的Min_Max_Average_抛异常(string op)
        {
            FakeConnection connection = EmptySet();
            using (WaahDBLContext db = CreateContext(connection))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    if (op == "Min")
                    {
                        db.From<OrderProbe>("t").Min(o => o.Qty);
                    }
                    else if (op == "Max")
                    {
                        db.From<OrderProbe>("t").Max(o => o.Qty);
                    }
                    else
                    {
                        db.From<OrderProbe>("t").Average(o => o.Qty);
                    }
                });

                Assert.Contains(op, ex.Message);
                Assert.Contains("空集", ex.Message);
                Assert.Contains("NULL", ex.Message);
                // 报文必须给出路，不能只说「不行」。
                Assert.Contains("Any()", ex.Message);
            }
        }

        /// <summary>
        /// <b>反向断言</b>：<c>Sum</c> 在空集上必须仍然返回 0 —— LINQ 的 <c>Enumerable.Sum</c>
        /// 对空序列就是 0，不是抛。若把守卫写成「空集一律抛」，这条会红。
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void 空集上的Sum_返回0(bool distinct)
        {
            FakeConnection connection = EmptySet();
            using (WaahDBLContext db = CreateContext(connection))
            {
                decimal sum = distinct
                    ? db.From<OrderProbe>("t").SumDistinct(o => o.Qty)
                    : db.From<OrderProbe>("t").Sum(o => o.Qty);

                Assert.Equal(0m, sum);
            }
        }

        /// <summary>去重均值与普通均值同规：空集抛。</summary>
        [Fact]
        public void 空集上的AvgDistinct_抛异常()
        {
            FakeConnection connection = EmptySet();
            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<OrderProbe>("t").AvgDistinct(o => o.Qty); });
            }
        }

        /// <summary>
        /// <b>反向断言</b>：非空结果集不受影响。守卫只该在「驱动读到 NULL」时触发，
        /// 不能把正常聚合一起拦掉。
        /// </summary>
        [Fact]
        public void 非空集上各聚合_正常返回()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 5m;

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Equal(5m, db.From<OrderProbe>("t").Min(o => o.Qty));
                Assert.Equal(5m, db.From<OrderProbe>("t").Max(o => o.Qty));
                Assert.Equal(5m, db.From<OrderProbe>("t").Average(o => o.Qty));
                Assert.Equal(5m, db.From<OrderProbe>("t").Sum(o => o.Qty));
            }
        }
    }
}
