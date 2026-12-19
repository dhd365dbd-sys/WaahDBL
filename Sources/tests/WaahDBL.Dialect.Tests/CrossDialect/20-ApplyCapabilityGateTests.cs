using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>P6 闸门</b>：横向连接（APPLY / LATERAL）的能力位门禁。
    /// <para>
    /// 本批修的是一条<b>既有缺陷</b>（不是某次改动引入的）：<c>SupportsLateral</c> /
    /// <c>SupportsApply</c> 两个能力位在生产代码里<b>零消费</b> ——
    /// SQLite 的否决被硬编码在 <c>SqliteRenderer.RenderApply</c> 里、抛点在<b>渲染期</b>
    /// （<c>ToRendered()</c>），而 <c>MySqlRenderer</c> 的注释却写着「SQLite → 构建期就抛」，
    /// 注释与事实不符。现在判定统一由 <c>JoinCapabilityGuard.EnsureApplySupported</c> 负责，
    /// 并在 <c>MultiTableQueryBuilder.WithApplyCore</c> 的入口<b>构建期</b>调用。
    /// </para>
    /// <para>
    /// <b>判定规则</b>：<c>SupportsApply || SupportsLateral</c> —— 两位刻画的是同一件事的
    /// 两种写法（SQL Server 写 <c>CROSS / OUTER APPLY</c>，PG / MySQL / Oracle 写
    /// <c>INNER / LEFT JOIN LATERAL</c>），只要其中一种能写就放行；SQLite 两位皆 false。
    /// </para>
    /// <para>
    /// ⚠️ 本文件<b>不得</b>原地修改方言能力位来构造"反例"：五家 <c>XxxDialect.Capabilities</c>
    /// 都直接返回静态单例 <c>XxxCapabilities.Instance</c>，改了会跨测试泄漏
    /// （xUnit 默认并行跑测试类）。要构造反例只能另造 <c>IDialect</c> 替身。
    /// </para>
    /// </summary>
    public class ApplyCapabilityGateTests
    {
        /// <summary>两类横向连接 —— 门禁对它们的判定必须一致（都与 kind 无关，只与能力位有关）。</summary>
        private static readonly JoinType[] ApplyJoinTypes =
        {
            JoinType.CrossApply,
            JoinType.OuterApply,
        };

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

        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        /// <summary>跑一次门禁，报告是否抛（只认 NotSupportedException）。</summary>
        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (System.NotSupportedException)
            {
                return true;
            }
        }

        // ─────────────────────────── 一、门禁本体：金样放行/否决 ───────────────────────────

        /// <summary>
        /// 逐家金样：SQL Server 靠 APPLY 放行，PG / MySQL / Oracle 靠 LATERAL 放行，
        /// SQLite 两位皆 false ⇒ 否决。两类横向连接都要判，且结论相同。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", true)]
        [InlineData("PostgreSql", true)]
        [InlineData("MySql", true)]
        [InlineData("Oracle", true)]
        [InlineData("Sqlite", false)]
        public void 门禁_按能力位放行或否决(string dialectName, bool allowed)
        {
            IDialect dialect = CreateDialect(dialectName);

            for (int i = 0; i < ApplyJoinTypes.Length; i++)
            {
                JoinType joinType = ApplyJoinTypes[i];

                if (allowed)
                {
                    // 放行路径必须无副作用：不抛即通过。
                    JoinCapabilityGuard.EnsureApplySupported(dialect, joinType);
                }
                else
                {
                    NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                    {
                        JoinCapabilityGuard.EnsureApplySupported(dialect, joinType);
                    });

                    // SQLite 的替代出路里点名了 LATERAL，提示用户「为什么不行」。
                    Assert.Contains("LATERAL", ex.Message);
                }
            }
        }

        /// <summary>
        /// <b>防漂移</b>：门禁判定必须逐字等于 <c>SupportsApply || SupportsLateral</c>。
        /// 能力表改了而门禁没跟上（或门禁擅自偏离能力表），本用例立刻红 ——
        /// 这是「能力位是唯一依据」的可执行表达。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 防漂移_门禁判定等于两个能力位的或(string dialectName)
        {
            IDialect dialect = CreateDialect(dialectName);
            bool expected = dialect.Capabilities.SupportsApply || dialect.Capabilities.SupportsLateral;

            for (int i = 0; i < ApplyJoinTypes.Length; i++)
            {
                bool thrown = Throws(delegate
                {
                    JoinCapabilityGuard.EnsureApplySupported(dialect, ApplyJoinTypes[i]);
                });

                Assert.Equal(expected, !thrown);
            }
        }

        /// <summary>
        /// 否决文案必须<b>点名两个能力位</b> —— 证明判定来自能力表，
        /// 而不是硬编码一句「SQLite 不行」。
        /// </summary>
        [Fact]
        public void 否决文案_点名两个能力位()
        {
            IDialect sqlite = new SqliteDialect();

            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                JoinCapabilityGuard.EnsureApplySupported(sqlite, JoinType.CrossApply);
            });

            Assert.Contains("SupportsApply", ex.Message);
            Assert.Contains("SupportsLateral", ex.Message);
            Assert.Contains("构建期", ex.Message);
            Assert.Contains("CROSS", ex.Message);
        }

        /// <summary>OUTER 语义的文案要能区分开（避免两类混成一句看不懂的话）。</summary>
        [Fact]
        public void 否决文案_Outer语义区分开()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                JoinCapabilityGuard.EnsureApplySupported(new SqliteDialect(), JoinType.OuterApply);
            });

            Assert.Contains("OUTER", ex.Message);
            Assert.Contains("LEFT JOIN LATERAL", ex.Message);
        }

        /// <summary>
        /// 两条入口同一份判定：<c>EnsureSupported</c>（JOIN 门禁的公共入口，五家渲染器的
        /// <c>GetJoinKeyword</c> 也走它）把 APPLY 类型转交给 APPLY 门禁，
        /// 不允许出现「两个门禁各判一次、结论还可能不一致」。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", false)]
        [InlineData("Sqlite", true)]
        public void EnsureSupported_对APPLY类型与EnsureApplySupported同判(string dialectName, bool shouldThrow)
        {
            IDialect dialect = CreateDialect(dialectName);

            for (int i = 0; i < ApplyJoinTypes.Length; i++)
            {
                JoinType joinType = ApplyJoinTypes[i];

                Assert.Equal(shouldThrow, Throws(delegate
                {
                    JoinCapabilityGuard.EnsureSupported(dialect, joinType);
                }));

                Assert.Equal(shouldThrow, Throws(delegate
                {
                    JoinCapabilityGuard.EnsureApplySupported(dialect, joinType);
                }));
            }
        }

        // ─────────────────────────── 二、抛点前移的实证（构建期，无 ToRendered） ───────────────────────────

        /// <summary>
        /// <b>本批的核心断言</b>：SQLite 上三个入口都<b>只构建、不渲染</b>就抛。
        /// <para>
        /// 用例里没有一次 <c>ToRendered()</c> —— 若门禁仍停在渲染期，这里会「不抛」而失败。
        /// 三个入口分别是：<c>WithApply(Cross)</c>、<c>WithApply(Outer)</c>、
        /// <c>WithSubQuery</c>（相关形态，内部转调 WithApplyCore）。
        /// </para>
        /// </summary>
        [Fact]
        public void 构建期否决_不渲染也抛_三个入口()
        {
            using (WaahDBLContext db = CreateContext("Sqlite"))
            {
                // ① WithApply —— CROSS 语义（目标位是物理表，WithApply 允许替换物理表位）
                NotSupportedException cross = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                        .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Cross,
                            o => db.From<ApplyOrderDetail>("d0")
                                .Where(x => x.OrderId == o.Id)
                                .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                                .Take(1));
                });
                Assert.Contains("CROSS", cross.Message);

                // ② WithApply —— OUTER 语义
                NotSupportedException outer = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                        .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Outer,
                            o => db.From<ApplyOrderDetail>("d0")
                                .Where(x => x.OrderId == o.Id)
                                .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                                .Take(1));
                });
                Assert.Contains("OUTER", outer.Message);

                // ③ WithSubQuery 相关形态（目标位必须是投影类占位）
                NotSupportedException sub = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<TinyProbe, SubQueryTotal>("t", "lt")
                        .WithSubQuery<TinyProbe, SubQueryTotal>("lt", t => db.From<PpLotDetail>("p")
                            .Where(p => p.LotNo == t.LotNo)
                            .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = p.Qty }));
                });
                Assert.Contains("LATERAL", sub.Message);
            }
        }

        /// <summary>
        /// <b>反例（防过度门禁）</b>：0 元 <c>WithSubQuery</c> 是不相关派生表，
        /// <b>不产生横向连接</b>，故 SQLite 上必须照常放行 —— 门禁只拦相关形态。
        /// </summary>
        [Fact]
        public void 不相关派生表_在SQLite上不被门禁误伤()
        {
            using (WaahDBLContext db = CreateContext("Sqlite"))
            {
                string sql = db.From<TinyProbe, SubQueryTotal>("t", "lt")
                    .WithSubQuery<SubQueryTotal>("lt", () => db.From<PpLotDetail>("p")
                        .GroupBy(p => new object[] { p.LotNo })
                        .Select(p => new SubQueryTotal { LotNo = p.LotNo, Total = Sql.Sum(p.Qty) }))
                    .Where<TinyProbe, SubQueryTotal>((t, lt) => t.LotNo == lt.LotNo)
                    .Select<TinyProbe, SubQueryTotal, SubQueryTotal>((t, lt) =>
                        new SubQueryTotal { LotNo = t.LotNo, Total = lt.Total })
                    .ToRendered().Sql;

                Assert.False(string.IsNullOrEmpty(sql));
                Assert.DoesNotContain("APPLY", sql);
                Assert.DoesNotContain("LATERAL", sql);
            }
        }
    }
}
