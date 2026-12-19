using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>批量 Update / Delete 的分块上限必须用「语句参数上限」</b>（P37）。
    /// <para>
    /// <b>缺陷形态</b>：两处 <c>ComputeChunkSize</c> 都用 <c>IDialect.MaxInParameterCount</c> ——
    /// 那是 <b>IN 列表元素上限</b>（Oracle 1000 / SQLite 999），与「整条语句能带多少绑定参数」
    /// （Oracle 65535 / SQLite 32766）是两个约束，见
    /// <see cref="WaahDBL.Dialect.IStatementParameterLimitDialect"/> 的逐条理由。
    /// 用 IN 上限切分块 = <b>过度切块</b>：条数变多、每条更小，性能白掉。
    /// Insert / Upsert 早就是用语句上限，只有这两处漏了。
    /// </para>
    /// <para>
    /// <b>怎么让它可判</b>：<see cref="ChunkLimitTestDialect"/> 把两个上限设成
    /// IN=100 / 语句=300。Update 每行吃 <c>2×主键 + Set</c> = 3 个参数 ⇒
    /// 语句上限给 100 行/块（100 行 = 1 条语句），IN 上限给 33 行/块（4 条语句）。
    /// </para>
    /// </summary>
    public class ChunkLimitTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection, int inLimit, int statementLimit)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new ChunkLimitTestDialect(inLimit, statementLimit);
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        private static List<OrderProbe> BuildRows(int count)
        {
            List<OrderProbe> rows = new List<OrderProbe>(count);

            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderProbe
                {
                    Id = i + 1,
                    LotNo = "L" + (i + 1),
                    Qty = 1m,
                    Status = "Paid",
                });
            }

            return rows;
        }

        /// <summary>
        /// <b>Update：100 行只该发 1 条语句</b>（语句上限 300 / 每行 3 个参数）。
        /// <para>用错 IN 上限（100）会切成 4 条 —— 这条用例会立刻红。</para>
        /// </summary>
        [Fact]
        public void 批量Update_按语句参数上限分块()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection, 100, 300))
            {
                db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .Values(BuildRows(100))
                    .Execute();

                // xUnit2013：判「只发了一条」用 Assert.Single，别用 Assert.Equal(1, Count)。
                Assert.Single(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>Delete：200 行只该发 1 条语句</b>（每行 1 个主键参数，语句上限 300）。
        /// <para>用错 IN 上限会切成 2 条。</para>
        /// </summary>
        [Fact]
        public void 批量Delete_按语句参数上限分块()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection, 100, 300))
            {
                db.Delete<OrderProbe>()
                    .Values(BuildRows(200))
                    .BatchSize(300)          // ★ 默认 BatchSize=100 会先按它切，把上限差异盖住
                    .Execute();

                // xUnit2013：判「只发了一条」用 Assert.Single，别用 Assert.Equal(1, Count)。
                Assert.Single(connection.SqlLog);
            }
        }

        /// <summary>
        /// 方言<b>不声明</b>语句上限（返回 0）时：不做按参数的切块，只按 <c>BatchSize</c>。
        /// <para>这条防「0 被当成除数」—— 0 是"无限制"的约定值，不是"每块 0 行"。</para>
        /// </summary>
        [Fact]
        public void 方言不声明语句上限_只按BatchSize分块()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection, 100, 0))
            {
                db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .Values(BuildRows(100))
                    .Execute();

                // BatchSize 默认 1000 > 100 行 ⇒ 一条语句。
                // xUnit2013：判「只发了一条」用 Assert.Single，别用 Assert.Equal(1, Count)。
                Assert.Single(connection.SqlLog);
            }
        }
    }
}
