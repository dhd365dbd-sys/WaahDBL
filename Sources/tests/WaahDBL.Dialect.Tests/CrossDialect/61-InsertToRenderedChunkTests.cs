using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <c>InsertBuilder.ToRendered()</c> 与 <c>Execute()</c> 的<b>首块边界必须一致</b>（D201）。
    /// <para>
    /// <c>ToRendered()</c> 的契约是「对齐批量分块语义：只交付首块 SQL 与参数」。
    /// 但「首块」有多大不是由 <c>BatchSize</c> 一个人决定的 —— <c>Execute()</c> 走
    /// <c>ResolveRowsPerBatch</c>，还会按「方言单语句参数上限 ÷ 列数」再封顶。
    /// 两者若各算各的，预览出来的 SQL 就不是真正要发的那条：
    /// 行数更多、参数更多，实际执行却永远达不到那个规模（甚至直接越过硬限）。
    /// </para>
    /// <para>
    /// 这条用例的形状刻意选在「宽表 × 大行数」：列数太少时两种算法会算出同一个数，
    /// 缺陷就藏起来了（SQL Server 上 5 列 × 500 行 = 2500 参数 &gt; 2098）。
    /// </para>
    /// </summary>
    public class InsertToRenderedChunkTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                case "Sqlite": return new SqliteDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static WaahDBLContext Ctx(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 每批可容纳的行数 = 「方言上限 - 1」÷ 列数（下限 1）；方言不声明上限时为 <c>BatchSize</c>。
        /// <para>
        /// 这里刻意<b>重算一遍</b>而不是调用被测代码：如果两边共用同一个私有方法，
        /// 用例只能证明「方法被调用了」，证明不了「算得对」。
        /// </para>
        /// </summary>
        private static int ExpectedRowsPerBatch(string dialectName, int configuredBatchSize, int columnCount)
        {
            int limit;
            switch (dialectName)
            {
                case "SqlServer": limit = 2098; break;
                case "PostgreSql": limit = 65535; break;
                case "MySql": limit = 65535; break;
                case "Oracle": limit = 65535; break;
                case "Sqlite": limit = 32766; break;
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }

            int budget = limit > 1 ? limit - 1 : limit;
            int capped = budget / columnCount;
            if (capped < 1)
            {
                capped = 1;
            }

            return Math.Min(configuredBatchSize, capped);
        }

        private static List<PpLotDetail> BuildRows(int count)
        {
            List<PpLotDetail> rows = new List<PpLotDetail>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new PpLotDetail
                {
                    LotNo = "L" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Barcode = "B" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Seq = i,
                    Qty = i,
                    CreatedAt = new DateTime(2026, 1, 1),
                });
            }

            return rows;
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void ToRendered只交付首块_且首块与Execute的分块容量一致(string dialectName)
        {
            // PpLotDetail 的非自增列 = 5（lot_no / barcode / seq / qty / created_at）。
            // 行数选 500：SQL Server 上 500 × 5 = 2500 参数，稳稳越过 2098。
            const int columnCount = 5;
            const int rowCount = 500;

            using (WaahDBLContext db = Ctx(dialectName))
            {
                RenderedSql rendered = db.InsertInto<PpLotDetail>()
                    .Values(BuildRows(rowCount))
                    .ToRendered();

                // 行数不足容量时自然是「全部行」；超过容量才切首块。
                int expectedRows = Math.Min(rowCount, ExpectedRowsPerBatch(dialectName, 1000, columnCount));

                Assert.False(string.IsNullOrEmpty(rendered.Sql));

                // 参数数 = 首块行数 × 列数 —— 这是「预览 == 真实首条」的唯一硬证据。
                // （不断言 VALUES 的个数：Oracle 的多行 INSERT 是 INSERT ALL 形态，没有 VALUES。）
                Assert.Equal(expectedRows * columnCount, rendered.Parameters.Count);

                // 且首块的行数必须真的被切成 capacity，而不是把全部行都塞进来。
                Assert.True(
                    rendered.Parameters.Count <= (rowCount * columnCount),
                    "首块参数数不应超过全部行的参数数。");
            }
        }
    }
}
