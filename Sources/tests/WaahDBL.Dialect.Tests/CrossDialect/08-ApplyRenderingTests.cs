using System;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>APPLY 跨方言测试用的订单实体。</summary>
    [Table("orders", Schema = "dbo")]
    public class ApplyOrder
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }
    }

    /// <summary>APPLY 跨方言测试用的订单明细实体（关联订单）。</summary>
    [Table("order_detail", Schema = "dbo")]
    public class ApplyOrderDetail
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 6)]
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// WithApply 的跨方言翻译对照（主计划 §4.11）：SQL Server 走 CROSS/OUTER APPLY；
    /// PG/MySQL 走 INNER/LEFT JOIN LATERAL，SQL Server / Oracle 走 CROSS/OUTER APPLY；SQLite 抛 NotSupportedException
    /// —— <b>抛点在构建期</b>（P6 起由 <c>JoinCapabilityGuard.EnsureApplySupported</c> 读
    /// 能力位 SupportsApply / SupportsLateral 否决；此前是渲染期硬编码在 SqliteRenderer 里）。
    /// </summary>
    public class ApplyRenderingTests
    {
        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        [Fact]
        public void SqlServer_CrossApply_原样输出()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Cross,
                        o => db.From<ApplyOrderDetail>("d0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                            .OrderBy<ApplyOrderDetail>(x => new object[] { x.Amount.Desc() })
                            .Take(1))
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("CROSS APPLY (SELECT", sql);
            }
        }

        [Fact]
        public void SqlServer_OuterApply_原样输出()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Outer,
                        o => db.From<ApplyOrderDetail>("d0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                            .Take(1))
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("OUTER APPLY (SELECT", sql);
            }
        }

        [Fact]
        public void PostgreSql_CrossApply_转InnerJoinLateral()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Cross,
                        o => db.From<ApplyOrderDetail>("d0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                            .Take(1))
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("CROSS JOIN LATERAL (SELECT", sql);
            }
        }

        [Fact]
        public void PostgreSql_OuterApply_转LeftJoinLateral_补OnTrue()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Outer,
                        o => db.From<ApplyOrderDetail>("d0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                            .Take(1))
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("LEFT JOIN LATERAL (SELECT", sql);
                Assert.Contains(" ON TRUE", sql);
            }
        }

        [Fact]
        public void MySql_CrossApply_转InnerJoinLateral()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Cross,
                        o => db.From<ApplyOrderDetail>("d0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                            .Take(1))
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("INNER JOIN LATERAL (SELECT", sql);
            }
        }

        /// <summary>
        /// <b>Oracle 的横向连接是 <c>OUTER APPLY</c>，不是 <c>LEFT JOIN LATERAL</c></b>（V89 B0 订正）。
        /// <para>
        /// Oracle 12c+ 只认 <c>CROSS APPLY</c> / <c>OUTER APPLY</c>，没有 <c>LATERAL</c> 关键字。
        /// 此前这条断言写的是 <c>LEFT JOIN LATERAL</c> —— 金样把错误语法锁死了，
        /// 而 <c>OracleRenderer.RenderApply</c> 正是从 PG 渲染器逐字复制来的。
        /// </para>
        /// <para>
        /// 反向断言 <c>DoesNotContain("LATERAL")</c> 同样重要：只断言 APPLY 存在时，
        /// 若有人同时拼出两种写法（例如保留旧的 ON TRUE 分支），测试仍会通过。
        /// </para>
        /// </summary>
        [Fact]
        public void Oracle_OuterApply_转OuterApply()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Outer,
                        o => db.From<ApplyOrderDetail>("d0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                            .Take(1))
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("OUTER APPLY (SELECT", sql);
                Assert.DoesNotContain("LATERAL", sql);
                // APPLY 的右操作数天然相关，不该再补 ON 子句。
                Assert.DoesNotContain("ON TRUE", sql);
            }
        }

        /// <summary>Oracle 的 <c>CROSS APPLY</c> 形态（同族另一支）。</summary>
        [Fact]
        public void Oracle_CrossApply_转CrossApply()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Cross,
                        o => db.From<ApplyOrderDetail>("d0")
                            .Where(x => x.OrderId == o.Id)
                            .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                            .Take(1))
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("CROSS APPLY (SELECT", sql);
                Assert.DoesNotContain("LATERAL", sql);
            }
        }

        /// <summary>
        /// SQLite 两位能力位皆 false（无 APPLY、无 LATERAL）⇒ 显式抛。
        /// 整条链（含 <c>ToRendered</c>）都包在断言里 —— 抛点在构建期还是渲染期都能通过，
        /// 「抛点已前移到构建期」的专项断言见 <c>20-ApplyCapabilityGateTests</c>。
        /// </summary>
        [Fact]
        public void Sqlite_Apply_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                        .WithApply<ApplyOrder, ApplyOrderDetail>("d", ApplyKind.Cross,
                            o => db.From<ApplyOrderDetail>("d0")
                                .Where(x => x.OrderId == o.Id)
                                .Select(x => new ApplyOrderDetail { OrderId = x.OrderId, Amount = x.Amount })
                                .Take(1))
                        .Select((o, d) => new { o.Id, d.Amount })
                        .ToRendered().Sql);
            }
        }
    }
}
