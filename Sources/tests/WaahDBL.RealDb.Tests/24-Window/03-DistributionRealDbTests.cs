using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Window
{
    /// <summary>
    /// <b>D231：分布类窗口函数 <c>PERCENT_RANK</c> / <c>CUME_DIST</c> 的五引擎值一致</b>。
    /// <para>
    /// 这两个函数此前<b>真库零覆盖</b>（Core 只断言了渲染文本，而且用的是测试替身方言）。
    /// 补上真库用例后暴露了 Oracle 上的一个硬故障：直接抛
    /// <c>OverflowException: Arithmetic operation resulted in an overflow</c>，
    /// 堆栈落在 <c>Oracle.ManagedDataAccess.Types.DecimalConv.GetDecimal</c>。
    /// </para>
    /// <para>
    /// <b>根因</b>：它们在 Oracle 里返回 <c>NUMBER</c>（38 位精度）的比率，而 ODP.NET 把 NUMBER
    /// 读成 .NET <c>decimal</c> 时<b>精度超过 28 位就抛</b>；且这是<b>读取阶段</b>的行为，
    /// 与目标 CLR 类型无关 —— 真库实测 <c>SELECT 1/7 FROM dual</c> 按 <c>decimal</c> 或
    /// <c>double</c> 读<b>都</b>溢出，而 <c>CAST(1/7 AS BINARY_DOUBLE)</c> 正常得 0.142857。
    /// </para>
    /// <para>
    /// <b>修法见</b> <c>OracleRenderer.RenderWindow</c>：只给这两个函数包
    /// <c>CAST(… AS BINARY_DOUBLE)</c>（整数型窗口函数返回整数、精度不超 28 位，不包）。
    /// </para>
    /// </summary>
    [Collection(WindowScratch.CollectionName)]
    public class DistributionRealDbTests
    {
        /// <summary>
        /// 按 <c>Id</c> 分区内排序（<b>不用 Amount</b>）：种子里 A 组有两个 20、B 组有三个 5，
        /// 并列会让 <c>PERCENT_RANK</c> / <c>CUME_DIST</c> 的值依赖驱动的并列处理 —— 那就不是
        /// 「验证跨引擎一致」而是「验证并列规则」了。<c>Id</c> 唯一，公式可手算。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分布类窗口函数_五引擎值一致(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                List<Row> rows = db.From<SmokeWinRow>("w")
                    .Select(w => new
                    {
                        w.Id,
                        w.Grp,
                        Pct = Sql.Window.PercentRank(w.Grp, w.Id),
                        Cd = Sql.Window.CumeDist(w.Grp, w.Id)
                    })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .Select(r => new Row { Id = r.Id, Grp = r.Grp, Pct = r.Pct, Cd = r.Cd })
                    .ToList();

                Assert.Equal(9, rows.Count);

                // A 组 4 行（id 1..4）：PERCENT_RANK = (rank-1)/(n-1) = 0, 1/3, 2/3, 1
                //                     CUME_DIST   = rank/n           = 0.25, 0.5, 0.75, 1
                List<Row> a = rows.Where(r => r.Grp == "A").ToList();
                Assert.Equal(4, a.Count);
                Assert.Equal(0.0, a[0].Pct, 4);
                Assert.Equal(1.0 / 3.0, a[1].Pct, 4);
                Assert.Equal(2.0 / 3.0, a[2].Pct, 4);
                Assert.Equal(1.0, a[3].Pct, 4);
                Assert.Equal(0.25, a[0].Cd, 4);
                Assert.Equal(0.50, a[1].Cd, 4);
                Assert.Equal(0.75, a[2].Cd, 4);
                Assert.Equal(1.00, a[3].Cd, 4);

                // C 组只有 1 行 —— 除零的边角：SQL 规定单行分区 PERCENT_RANK 返回 0（而非 NaN），
                // CUME_DIST 返回 1。这条在 Oracle 上尤其重要：它正是「高精度 NUMBER」最容易被写出来的形态。
                List<Row> c = rows.Where(r => r.Grp == "C").ToList();
                Assert.Single(c);
                Assert.Equal(0.0, c[0].Pct, 4);
                Assert.Equal(1.0, c[0].Cd, 4);
            });
        }

        /// <summary>
        /// 与 <c>ROW_NUMBER</c> 的对照：整数型窗口函数在 Oracle 上不该受同一问题影响
        /// （它们返回整数 NUMBER，精度不超 28 位）—— 也顺带证明「CAST 只加在该加的地方」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 整数型窗口函数_同查下正常(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                List<int> rowNumbers = db.From<SmokeWinRow>("w")
                    .Select(w => new
                    {
                        w.Id,
                        Rn = Sql.Window.RowNumber(w.Grp, w.Id)
                    })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .Select(r => (int)r.Rn)
                    .ToList();

                // A 组 4 行 ⇒ row_number 1..4；B 组 4 行 ⇒ 1..4；C 组 1 行 ⇒ 1
                Assert.Equal("1,2,3,4,1,2,3,4,1", string.Join(",", rowNumbers));
            });
        }

        private sealed class Row
        {
            public int Id { get; set; }

            public string Grp { get; set; }

            public double Pct { get; set; }

            public double Cd { get; set; }
        }
    }
}
