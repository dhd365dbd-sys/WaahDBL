using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>UPSERT 分块的参数上限与 BatchSize 校验</b>（D252 / D253）。
    /// <para>
    /// <b>为什么必须单独测</b>：Insert 当年修参数上限时配了专门的用例
    ///（构造 500 行 × 5 列 = 2500 &gt; 2098），而 Upsert 的 <c>RowsPerBatch</c> 补上后
    /// <b>一条测试都没有</b> —— SQL Server 上从没人跑过一次 1000 行的 Upsert。
    /// 这正是最容易在后续改动里悄悄回归的地方：默认 <c>BatchSize = 1000</c> × 4 列 = 4000 参数，
    /// 一旦封顶被去掉，用户第一次大批量写入就炸在执行期。
    /// </para>
    /// </summary>
    public class UpsertBatchLimitTests
    {
        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        /// <summary>UpsertProbe 参与 Upsert 的列数（LotNo / Seq / Qty / Remark；无自增列）。</summary>
        private const int UpsertColumnCount = 4;

        /// <summary>
        /// <b>独立重算</b>「每批行数」（D254 的公式，照 61-InsertToRenderedChunkTests 的做法）。
        /// <para>
        /// 刻意<b>不调用被测代码</b>：如果两边共用同一个实现，用例只能证明"方法被调用了"，
        /// 证明不了"算得对"（把封顶写死成 100 行也照样通过）。
        /// </para>
        /// <code>
        /// reserved = 列数 × 2 + 1     ← SET 侧常量 + SkipUnchanged 的 WHERE 侧各一份
        /// rows     = min(BatchSize, (上限 − reserved) / 列数)
        /// </code>
        /// </summary>
        private static int ExpectedRowsPerBatch(string dialectName, int batchSize, int columnCount)
        {
            int limit;
            switch (dialectName)
            {
                case "SqlServer": limit = 2098; break;   // sp_executesql 自占 2
                case "Sqlite": limit = 32766; break;
                default: limit = 65535; break;
            }

            int reserved = columnCount * 2 + 1;
            int budget = limit > reserved ? limit - reserved : limit;

            int capped = budget / columnCount;
            if (capped < 1)
            {
                capped = 1;
            }

            return Math.Min(batchSize, capped);
        }

        private static List<UpsertProbe> Rows(int count)
        {
            List<UpsertProbe> rows = new List<UpsertProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new UpsertProbe { LotNo = "LOT-" + i, Seq = i, Qty = 1m, Remark = "r" });
            }

            return rows;
        }

        /// <summary>
        /// <b>SQL Server：1000 行 × 4 列 必须按参数上限封顶，且封到多少行是<b>算得出来</b>的。</b>
        /// <para>
        /// 按 D254 的公式：<c>reserved = 4×2+1 = 9</c>，<c>(2098−9)/4 = 522</c> 行/块
        /// ⇒ 首块参数 <c>522 × 4 = 2088</c>。
        /// </para>
        /// <para>
        /// ★ 原来只断言 <c>InRange(1, 2098)</c> 与 <c>参数数/4 &gt; 1</c>：
        /// 那两条连"封顶写成 100 行"都能通过，等于没锁公式。
        /// </para>
        /// </summary>
        [Fact]
        public void SqlServer_1000行4列_按参数上限封顶()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.Upsert<UpsertProbe>()
                    .Values(Rows(1000))
                    .On(x => new { x.LotNo, x.Seq })
                    .ToRendered();

                int expectedRows = ExpectedRowsPerBatch("SqlServer", 1000, UpsertColumnCount);

                // 公式锚点：522 行/块（改了余量或列数这里立刻红）。
                Assert.Equal(522, expectedRows);

                // 首块参数 = 行数 × 列数，且不越硬限。
                Assert.Equal(expectedRows * UpsertColumnCount, rendered.Parameters.Count);
                Assert.InRange(rendered.Parameters.Count, 1, 2098);
            }
        }

        /// <summary>
        /// <b><c>WhenMatched</c> 里的字面常量也吃参数预算。</b>
        /// <para>
        /// <c>RowsPerBatch</c> 早先只扣 1 个余量 —— 那是给 Insert 写的公式（Insert 的 SET 侧不产生参数）。
        /// 但 UPSERT 一条语句的参数 = 行数 × 列数 + SET 侧常量 + <c>SkipUnchanged</c> 时 WHERE 侧再渲一份。
        /// 4 列 × 524 行 = 2096，再加 3 列各带一个常量 × 2 份 = 2102 &gt; 2098，照样被守卫打回。
        /// </para>
        /// <para>
        /// 这条用例构造「每列都带常量」的最坏形态，断言参数总数仍在 2098 以内。
        /// </para>
        /// </summary>
        [Fact]
        public void SqlServer_WhenMatched带常量_参数不超限()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.Upsert<UpsertProbe>()
                    .Values(Rows(1000))
                    .On(x => new { x.LotNo, x.Seq })
                    .WhenMatched((existing, incoming) => new UpsertProbe
                    {
                        Qty = existing.Qty + incoming.Qty + 100m,
                        Remark = incoming.Remark + "suffix"
                    })
                    .OnlyUpdateWhenChanged()
                    .ToRendered();

                Assert.InRange(rendered.Parameters.Count, 1, 2098);
            }
        }

        /// <summary>
        /// <b>SQLite：上限 32766 时 1000 行 4 列不必封顶</b>（4000 参数远低于上限）。
        /// <para>
        /// 这条守的是「封顶逻辑只在真正越限时才收紧」—— 否则所有方言都会被无谓地切成小块。
        /// </para>
        /// </summary>
        [Fact]
        public void Sqlite_1000行4列_不无谓封顶()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                RenderedSql rendered = db.Upsert<UpsertProbe>()
                    .Values(Rows(1000))
                    .On(x => new { x.LotNo, x.Seq })
                    .ToRendered();

                // 1000 行 × 4 列 = 4000 参数，SQLite 上限 32766 ⇒ 不应被切开。
                // 用重算的期望值，不写 4000 这个魔数。
                int expectedRows = ExpectedRowsPerBatch("Sqlite", 1000, UpsertColumnCount);
                Assert.Equal(1000, expectedRows);
                Assert.Equal(expectedRows * UpsertColumnCount, rendered.Parameters.Count);
            }
        }

        /// <summary>
        /// <b>BatchSize ≤ 0 在构建期抛，且与 Insert / 批量更新同一类型同一文案。</b>
        /// <para>
        /// 0 会让分块循环一次都不进（静默不发 SQL）；负数会让 <c>new List(count)</c> 直接抛
        /// <c>ArgumentOutOfRangeException</c>。两种都离成因很远。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void BatchSize非正数_构建期抛(int batchSize)
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                ArgumentException error = Assert.Throws<ArgumentException>(
                    delegate
                    {
                        db.Upsert<UpsertProbe>()
                            .Values(Rows(2))
                            .On(x => new { x.LotNo, x.Seq })
                            .Config(c => c.BatchSize = batchSize)
                            .ToRendered();
                    });

                Assert.Contains("BatchSize", error.Message);
            }
        }

        /// <summary>
        /// <b><c>From</c> + 非默认 <c>DuplicateKeys</c> 构建期抛</b>（D253）。
        /// <para>
        /// From 路径不做批内去重（源是一整条查询），设 KeepFirst / KeepLast 也不会生效 ——
        /// 与 UseTempDB 同款理由：不拦就是静默吃掉配置。
        /// </para>
        /// </summary>
        [Fact]
        public void From_与DuplicateKeys互斥()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                IProjection<UpsertProbe> source = db.From<UpsertProbe>()
                    .Select(x => new UpsertProbe { LotNo = x.LotNo, Seq = x.Seq, Qty = x.Qty, Remark = x.Remark });

                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.Upsert<UpsertProbe>()
                            .From(source)
                            .On(x => new { x.LotNo, x.Seq })
                            .Config(c => c.DuplicateKeys = DuplicateKeyBehavior.KeepLast)
                            .ToRendered();
                    });

                Assert.Contains("DuplicateKeys", error.Message);
            }
        }
    }
}
