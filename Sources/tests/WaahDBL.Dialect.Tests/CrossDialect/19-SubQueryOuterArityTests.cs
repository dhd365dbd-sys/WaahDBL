using System;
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
    /// <b>U4 扩载闸门</b>：<c>WithSubQuery</c> / <c>WithApply</c> 从「最多 1 个外层表」
    /// 扩到 1..8 个（G7 缺口的补齐）。
    /// <para>
    /// <b>A 方案</b>（用户拍板）：<c>WithSubQuery</c> 相关形态不写 <c>ApplyKind</c> ⇒
    /// 按 <b>CROSS 语义</c>渲染 —— SS 写 <c>CROSS APPLY</c>，PG / MySQL / Oracle 写
    /// <c>INNER JOIN LATERAL</c>（PG/MySQL）或 <c>CROSS APPLY</c>（SS/Oracle）；
    /// SQLite 无横向连接 ⇒ <b>构建期</b>抛（不静默降级）。

    /// 要 OUTER 语义请用 <c>WithApply(..., ApplyKind.Outer, ...)</c>。
    /// </para>
    /// <para>
    /// 0 元形态（不相关派生表）走的是「占位位替换」老路 —— 只声明结果集、不决定连接，
    /// 因此**不得**出现 APPLY / LATERAL（回归点，见最后一个用例）。
    /// </para>
    /// <para>
    /// ⚠️ 外层其它表必须用 <c>InnerJoin</c> 接入：APPLY 自身就是一个 <c>JoinNode</c>，
    /// 而本库铁律是「JOIN 形态下所有表池成员必须接入，不得与逗号形态混用」
    /// （<c>MultiTableShapeClassifier</c> 会当场抛）。
    /// </para>
    /// </summary>
    public class SubQueryOuterArityTests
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

        private static WaahDBLContext Create(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 一元 <c>WithSubQuery</c>（相关）：内层引用外层表 <c>t</c> ⇒ 自身即横向连接、
        /// 默认 CROSS 语义。五方言金样，逐字符对照。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [t].[lot_no] AS [LotNo], [lt].[Total] FROM [dbo].[tiny] AS [t] CROSS APPLY (SELECT [p].[lot_no] AS [LotNo], [p].[qty] AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE [p].[lot_no] = [t].[lot_no]) AS [lt]")]
        [InlineData("PostgreSql",
            "SELECT \"t\".\"lot_no\" AS \"LotNo\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" AS \"t\" CROSS JOIN LATERAL (SELECT \"p\".\"lot_no\" AS \"LotNo\", \"p\".\"qty\" AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"lot_no\" = \"t\".\"lot_no\") AS \"lt\"")]
        [InlineData("MySql",
            "SELECT `t`.`lot_no` AS `LotNo`, `lt`.`Total` FROM `dbo`.`tiny` AS `t` INNER JOIN LATERAL (SELECT `p`.`lot_no` AS `LotNo`, `p`.`qty` AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE `p`.`lot_no` = `t`.`lot_no`) AS `lt`")]
        [InlineData("Oracle",
            "SELECT \"t\".\"lot_no\" AS \"LotNo\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" \"t\" CROSS APPLY (SELECT \"p\".\"lot_no\" AS \"LotNo\", \"p\".\"qty\" AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE \"p\".\"lot_no\" = \"t\".\"lot_no\") \"lt\"")]
        public void 一元WithSubQuery_相关派生表_默认CROSS语义(string dialectName, string expected)
        {
            using (WaahDBLContext db = Create(dialectName))
            {
                string sql = db.From<TinyProbe, SubQueryTotal>("t", "lt")
                    .WithSubQuery<TinyProbe, SubQueryTotal>("lt", t => db.From<PpLotDetail>("p")
                        .Where(p => p.LotNo == t.LotNo)
                        .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = p.Qty }))
                    .Select<TinyProbe, SubQueryTotal, SubQueryTotal>((t, lt) =>
                        new SubQueryTotal { LotNo = t.LotNo, Total = lt.Total })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>OUTER 语义仍由 <c>ApplyKind</c> 显式给（A 方案下 WithApply 保留它）。</summary>
        [Theory]
        [InlineData("SqlServer", "OUTER APPLY")]
        [InlineData("PostgreSql", "LEFT JOIN LATERAL")]
        [InlineData("MySql", "LEFT JOIN LATERAL")]
        // Oracle 12c+ 用 OUTER APPLY（无 LATERAL 关键字）。
        [InlineData("Oracle", "OUTER APPLY")]
        public void 一元WithApply_Outer_语义与WithSubQuery区分开(string dialectName, string keyword)
        {
            using (WaahDBLContext db = Create(dialectName))
            {
                string sql = db.From<TinyProbe, SubQueryTotal>("t", "lt")
                    .WithApply<TinyProbe, SubQueryTotal>("lt", ApplyKind.Outer, t => db.From<PpLotDetail>("p")
                        .Where(p => p.LotNo == t.LotNo)
                        .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = p.Qty }))
                    .Select<TinyProbe, SubQueryTotal, SubQueryTotal>((t, lt) =>
                        new SubQueryTotal { LotNo = t.LotNo, Total = lt.Total })
                    .ToRendered().Sql;

                Assert.Contains(keyword, sql);
            }
        }

        /// <summary>
        /// SQLite 既无 APPLY 也无 LATERAL ⇒ <b>构建期显式抛</b>（silent fallback 禁令）。
        /// <para>
        /// P6 之前抛点在渲染期（<c>ToRendered</c>），硬编码在 <c>SqliteRenderer.RenderApply</c> 里；
        /// 现在由 <c>JoinCapabilityGuard.EnsureApplySupported</c> 在调用 <c>WithSubQuery</c> 的
        /// 当下否决 —— 判定读能力位 <c>SupportsApply</c> / <c>SupportsLateral</c>。
        /// </para>
        /// <para>
        /// 本用例刻意<b>只构建、不调用 ToRendered</b>：能在没有渲染的情况下抛，
        /// 即证明否决确实发生在构建期而非渲染期。
        /// </para>
        /// </summary>
        [Fact]
        public void Sqlite_相关形态_构建期显式抛而不是静默降级()
        {
            using (WaahDBLContext db = Create("Sqlite"))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<TinyProbe, SubQueryTotal>("t", "lt")
                        .WithSubQuery<TinyProbe, SubQueryTotal>("lt", t => db.From<PpLotDetail>("p")
                            .Where(p => p.LotNo == t.LotNo)
                            .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = p.Qty }));
                });

                Assert.Contains("LATERAL", ex.Message);

                // 消息必须点名两个能力位：证明判定来自能力表，
                // 而不是硬编码一句「SQLite 不行」。
                Assert.Contains("SupportsApply", ex.Message);
                Assert.Contains("SupportsLateral", ex.Message);
            }
        }

        /// <summary>
        /// <b>G7 缺口</b>：2 个外层表。修复前内层想同时引用 <c>t</c> 与 <c>p</c> 没有入口。
        /// 外层其它表用 <c>InnerJoin</c> 接入（APPLY 与逗号形态不得混用）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [t].[lot_no] AS [LotNo], [lt].[Total] FROM [dbo].[tiny] AS [t] INNER JOIN [dbo].[tb_PP_Lotdetail] AS [p] ON [t].[Id] = [p].[Id] CROSS APPLY (SELECT [t].[lot_no] AS [LotNo], [x].[qty] AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [x] WHERE [x].[lot_no] = [t].[lot_no] AND [x].[Id] = [p].[Id]) AS [lt]")]
        [InlineData("PostgreSql",
            "SELECT \"t\".\"lot_no\" AS \"LotNo\", \"lt\".\"Total\" FROM \"dbo\".\"tiny\" AS \"t\" INNER JOIN \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" ON \"t\".\"Id\" = \"p\".\"Id\" CROSS JOIN LATERAL (SELECT \"t\".\"lot_no\" AS \"LotNo\", \"x\".\"qty\" AS \"Total\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"x\" WHERE \"x\".\"lot_no\" = \"t\".\"lot_no\" AND \"x\".\"Id\" = \"p\".\"Id\") AS \"lt\"")]
        [InlineData("MySql",
            "SELECT `t`.`lot_no` AS `LotNo`, `lt`.`Total` FROM `dbo`.`tiny` AS `t` INNER JOIN `dbo`.`tb_PP_Lotdetail` AS `p` ON `t`.`Id` = `p`.`Id` INNER JOIN LATERAL (SELECT `t`.`lot_no` AS `LotNo`, `x`.`qty` AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `x` WHERE `x`.`lot_no` = `t`.`lot_no` AND `x`.`Id` = `p`.`Id`) AS `lt`")]
        public void 二元WithApply_内层同时引用两张外层表(string dialectName, string expected)
        {
            using (WaahDBLContext db = Create(dialectName))
            {
                string sql = db.From<TinyProbe, PpLotDetail, SubQueryTotal>("t", "p", "lt")
                    .InnerJoin<TinyProbe, PpLotDetail>((t, p) => t.Id == p.Id)
                    .WithApply<TinyProbe, PpLotDetail, SubQueryTotal>("lt", ApplyKind.Cross,
                        (t, p) => db.From<PpLotDetail>("x")
                            .Where(x => x.LotNo == t.LotNo && x.Id == p.Id)
                            .Select(x => new SubQueryTotal { LotNo = t.LotNo, Total = x.Qty }))
                    .Select<TinyProbe, PpLotDetail, SubQueryTotal, SubQueryTotal>((t, p, lt) =>
                        new SubQueryTotal { LotNo = t.LotNo, Total = lt.Total })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>同上的 <c>WithSubQuery</c> 版本：不写 ApplyKind ⇒ 默认 CROSS。</summary>
        [Fact]
        public void 二元WithSubQuery_默认CROSS_与WithApply_Cross逐字等价()
        {
            using (WaahDBLContext db = Create("SqlServer"))
            {
                string bySubQuery = db.From<TinyProbe, PpLotDetail, SubQueryTotal>("t", "p", "lt")
                    .InnerJoin<TinyProbe, PpLotDetail>((t, p) => t.Id == p.Id)
                    .WithSubQuery<TinyProbe, PpLotDetail, SubQueryTotal>("lt",
                        (t, p) => db.From<PpLotDetail>("x")
                            .Where(x => x.LotNo == t.LotNo && x.Id == p.Id)
                            .Select(x => new SubQueryTotal { LotNo = t.LotNo, Total = x.Qty }))
                    .Select<TinyProbe, PpLotDetail, SubQueryTotal, SubQueryTotal>((t, p, lt) =>
                        new SubQueryTotal { LotNo = t.LotNo, Total = lt.Total })
                    .ToRendered().Sql;

                string byApply = db.From<TinyProbe, PpLotDetail, SubQueryTotal>("t", "p", "lt")
                    .InnerJoin<TinyProbe, PpLotDetail>((t, p) => t.Id == p.Id)
                    .WithApply<TinyProbe, PpLotDetail, SubQueryTotal>("lt", ApplyKind.Cross,
                        (t, p) => db.From<PpLotDetail>("x")
                            .Where(x => x.LotNo == t.LotNo && x.Id == p.Id)
                            .Select(x => new SubQueryTotal { LotNo = t.LotNo, Total = x.Qty }))
                    .Select<TinyProbe, PpLotDetail, SubQueryTotal, SubQueryTotal>((t, p, lt) =>
                        new SubQueryTotal { LotNo = t.LotNo, Total = lt.Total })
                    .ToRendered().Sql;

                // A 方案的核心不变式：WithSubQuery 的相关形态 == WithApply(Cross)。
                Assert.Equal(byApply, bySubQuery);
                Assert.Contains("CROSS APPLY", bySubQuery);
            }
        }

        /// <summary>
        /// 误用必须<b>显式失败</b>：形参名不是别名空间里的名字 ⇒ 构建期抛（V-A）。
        /// 且异常消息里的算子名必须是 <c>WithSubQuery</c>（不能报成 WithApply）。
        /// </summary>
        [Fact]
        public void 误用_形参名不是别名_抛且消息报WithSubQuery()
        {
            using (WaahDBLContext db = Create("SqlServer"))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<TinyProbe, SubQueryTotal>("t", "lt")
                        .WithSubQuery<TinyProbe, SubQueryTotal>("lt", m => db.From<PpLotDetail>("p")
                            .Where(p => p.LotNo == m.LotNo)
                            .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = p.Qty }));
                });

                Assert.Contains("WithSubQuery", ex.Message);
                Assert.DoesNotContain("WithApply", ex.Message);
            }
        }

        /// <summary>误用：泛型实参给错表 ⇒ V-A 构建期抛。</summary>
        [Fact]
        public void 误用_泛型实参给错表_构建期抛()
        {
            using (WaahDBLContext db = Create("SqlServer"))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<TinyProbe, SubQueryTotal>("t", "lt")
                        .WithSubQuery<PpLotDetail, SubQueryTotal>("lt", t => db.From<PpLotDetail>("p")
                            .Where(p => p.LotNo == t.LotNo)
                            .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = p.Qty }));
                });

                Assert.Contains("泛型实参按位置给类型", ex.Message);
            }
        }

        /// <summary>
        /// <b>回归</b>：0 元形态（不相关派生表）不决定连接 ⇒ 不得出现 APPLY / LATERAL。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 回归_零元WithSubQuery_不出现横向连接关键字(string dialectName)
        {
            using (WaahDBLContext db = Create(dialectName))
            {
                string sql = db.From<TinyProbe, SubQueryTotal>("t", "lt")
                    .WithSubQuery<SubQueryTotal>("lt", () => db.From<PpLotDetail>("p")
                        .GroupBy(p => new object[] { p.LotNo })
                        .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = Sql.Sum(p.Qty) }))
                    .Where<TinyProbe, SubQueryTotal>((t, lt) => t.LotNo == lt.LotNo)
                    .Select<TinyProbe, SubQueryTotal, SubQueryTotal>((t, lt) =>
                        new SubQueryTotal { LotNo = t.LotNo, Total = lt.Total })
                    .ToRendered().Sql;

                Assert.DoesNotContain("APPLY", sql);
                Assert.DoesNotContain("LATERAL", sql);
            }
        }
    }
}
