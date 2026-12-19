using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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
    /// INSERT 侧「冲突即跳过」<c>InsertBuilder.IgnoreConflicts()</c>（D392）的跨方言渲染与守卫。
    /// <para>
    /// 五方言三种形态（能力位 <c>SupportsKeylessConflictSkip</c>）：
    /// <list type="bullet">
    /// <item>PostgreSQL / SQLite：<c>… ON CONFLICT DO NOTHING</c>（无冲突目标 = 任意唯一约束冲突都跳过）；</item>
    /// <item>MySQL：<c>… ON DUPLICATE KEY UPDATE 首列 = 表.首列</c>（同值空操作，不用 INSERT IGNORE）；</item>
    /// <item>SQL Server / Oracle：无键表达不了 ⇒ 构建期由 <c>InsertConflictGuard</c> 抛
    /// <see cref="WaahDBL.NotSupportedException"/>（Feature = <c>INSERT.IgnoreConflicts</c>）。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 位置断言与 <c>05-OutputRenderingTests</c> 同口径：冲突跳过必须排在 SELECT / VALUES 之后、
    /// <c>RETURNING</c> 之前（PG/SQLite synopsis 里它在 RETURNING 之前）。只断言"包含关键字"
    /// 抓不到顺序错 —— 顺序错要到真库才报语法错。
    /// </para>
    /// </summary>
    public class InsertIgnoreConflictsTests
    {
        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        private static void AssertAfter(string sql, string earlier, string later)
        {
            int i = sql.IndexOf(earlier, StringComparison.Ordinal);
            int j = sql.IndexOf(later, StringComparison.Ordinal);
            Assert.True(i >= 0, "SQL 里找不到 " + earlier + "：" + sql);
            Assert.True(j >= 0, "SQL 里找不到 " + later + "：" + sql);
            Assert.True(j > i, later + " 必须排在 " + earlier + " 之后，实际：" + sql);
        }

        private static IEnumerable<UpsertProbe> OneRow()
        {
            return new UpsertProbe[]
            {
                new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" }
            };
        }

        // ─────────────── PostgreSQL：ON CONFLICT DO NOTHING ───────────────

        [Fact]
        public void PostgreSql_IgnoreConflicts_VALUES金样()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.InsertInto<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1 })
                    .IgnoreConflicts()
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\")"
                    + " VALUES (@p0, @p1) ON CONFLICT DO NOTHING",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_IgnoreConflicts_InsertSelect_冲突子句在SELECT之后()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                IProjection<UpsertProbe> source = db.From<UpsertProbe>()
                    .Where(x => x.Seq == 1)
                    .Select(x => new UpsertProbe { LotNo = x.LotNo, Seq = x.Seq });

                string sql = db.InsertInto<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .From(source)
                    .IgnoreConflicts()
                    .ToRendered().Sql;

                Assert.StartsWith("INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\") SELECT ", sql);
                Assert.EndsWith(" ON CONFLICT DO NOTHING", sql);
            }
        }

        [Fact]
        public void PostgreSql_IgnoreConflicts_RETURNING在冲突子句之后()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.InsertInto<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1 })
                    .IgnoreConflicts()
                    .Output<int>(x => x.Seq)
                    .ToRendered().Sql;

                AssertAfter(sql, " ON CONFLICT DO NOTHING ", " RETURNING ");
            }
        }

        // ─────────────── SQLite：ON CONFLICT DO NOTHING ───────────────

        [Fact]
        public void Sqlite_IgnoreConflicts_VALUES金样()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.InsertInto<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1 })
                    .IgnoreConflicts()
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\")"
                    + " VALUES (@p0, @p1) ON CONFLICT DO NOTHING",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_IgnoreConflicts_InsertSelect_冲突子句在SELECT之后()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                IProjection<UpsertProbe> source = db.From<UpsertProbe>()
                    .Where(x => x.Seq == 1)
                    .Select(x => new UpsertProbe { LotNo = x.LotNo, Seq = x.Seq });

                string sql = db.InsertInto<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .From(source)
                    .IgnoreConflicts()
                    .ToRendered().Sql;

                Assert.StartsWith("INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\") SELECT ", sql);
                Assert.EndsWith(" ON CONFLICT DO NOTHING", sql);
            }
        }

        [Fact]
        public void Sqlite_IgnoreConflicts_RETURNING在冲突子句之后()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.InsertInto<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1 })
                    .IgnoreConflicts()
                    .Output<int>(x => x.Seq)
                    .ToRendered().Sql;

                AssertAfter(sql, " ON CONFLICT DO NOTHING ", " RETURNING ");
            }
        }

        // ─────────────── MySQL：ON DUPLICATE KEY UPDATE 同值空操作 ───────────────

        [Fact]
        public void MySql_IgnoreConflicts_VALUES金样_同值ODKU()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                string sql = db.InsertInto<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1 })
                    .IgnoreConflicts()
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO `dbo`.`tb_UpsertProbe` (`lot_no`, `Seq`)"
                    + " VALUES (@p0, @p1)"
                    + " ON DUPLICATE KEY UPDATE `lot_no` = `dbo`.`tb_UpsertProbe`.`lot_no`",
                    sql);
                Assert.DoesNotContain("INSERT IGNORE", sql);
            }
        }

        [Fact]
        public void MySql_IgnoreConflicts_InsertSelect_冲突子句在SELECT之后()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                IProjection<UpsertProbe> source = db.From<UpsertProbe>()
                    .Where(x => x.Seq == 1)
                    .Select(x => new UpsertProbe { LotNo = x.LotNo, Seq = x.Seq });

                string sql = db.InsertInto<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .From(source)
                    .IgnoreConflicts()
                    .ToRendered().Sql;

                Assert.StartsWith("INSERT INTO `dbo`.`tb_UpsertProbe` (`lot_no`, `Seq`) SELECT ", sql);
                Assert.EndsWith(
                    " ON DUPLICATE KEY UPDATE `lot_no` = `dbo`.`tb_UpsertProbe`.`lot_no`",
                    sql);
            }
        }

        // ─────────────── SQL Server / Oracle：能力位 false ⇒ 构建期否决 ───────────────

        [Fact]
        public void SqlServer_IgnoreConflicts_构建期否决_并引导到Upsert()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.InsertInto<UpsertProbe>().IgnoreConflicts(); });

                Assert.Equal(InsertConflictGuard.Feature, error.Feature);
                Assert.Equal("SqlServer", error.DialectName);
                Assert.Contains("SupportsKeylessConflictSkip", error.Message);
                Assert.Contains("Upsert", error.Message);
                Assert.Contains("DoNothing", error.Message);
            }
        }

        [Fact]
        public void Oracle_IgnoreConflicts_构建期否决_并引导到Upsert()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.InsertInto<UpsertProbe>().IgnoreConflicts(); });

                Assert.Equal(InsertConflictGuard.Feature, error.Feature);
                Assert.Equal("Oracle", error.DialectName);
                Assert.Contains("SupportsKeylessConflictSkip", error.Message);
                Assert.Contains("Upsert", error.Message);
                Assert.Contains("DoNothing", error.Message);
            }
        }

        // ─────────────── 构建期组合守卫 ───────────────

        [Fact]
        public void IgnoreConflicts_与DefaultValues互斥_两个顺序都抛()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                InsertBuilder<UpsertProbe> first = db.InsertInto<UpsertProbe>()
                    .IgnoreConflicts();

                InvalidOperationException e1 = Assert.Throws<InvalidOperationException>(
                    delegate { first.DefaultValues(); });
                Assert.Contains("DefaultValues", e1.Message);
                Assert.Contains("IgnoreConflicts", e1.Message);

                InsertBuilder<UpsertProbe> second = db.InsertInto<UpsertProbe>()
                    .DefaultValues();

                InvalidOperationException e2 = Assert.Throws<InvalidOperationException>(
                    delegate { second.IgnoreConflicts(); });
                Assert.Contains("DefaultValues", e2.Message);
                Assert.Contains("IgnoreConflicts", e2.Message);
            }
        }

        [Fact]
        public void IgnoreConflicts_重复调用_抛()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                InsertBuilder<UpsertProbe> builder = db.InsertInto<UpsertProbe>()
                    .IgnoreConflicts();

                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate { builder.IgnoreConflicts(); });

                Assert.Contains("不能重复调用", error.Message);
            }
        }

        [Fact]
        public void IgnoreConflicts_同步批量通道_抛并指向Execute()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.InsertInto<UpsertProbe>()
                            .Values(OneRow())
                            .IgnoreConflicts()
                            .ExecuteBulk(new BulkConfig());
                    });

                Assert.Contains("IgnoreConflicts", error.Message);
                Assert.Contains("Execute()", error.Message);
            }
        }

        [Fact]
        public void IgnoreConflicts_异步批量通道_抛并指向ExecuteAsync()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                Task<BulkResult> task = db.InsertInto<UpsertProbe>()
                    .Values(OneRow())
                    .IgnoreConflicts()
                    .ExecuteBulkAsync(new BulkConfig());

                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate { task.GetAwaiter().GetResult(); });

                Assert.Contains("IgnoreConflicts", error.Message);
                Assert.Contains("Execute()", error.Message);
            }
        }

        [Fact]
        public void IgnoreConflicts_事务内批量通道_抛并指向Execute()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.InsertInto<UpsertProbe>()
                            .Values(OneRow())
                            .IgnoreConflicts()
                            .ExecuteBulkInTransaction(new BulkConfig());
                    });

                Assert.Contains("IgnoreConflicts", error.Message);
                Assert.Contains("Execute()", error.Message);
            }
        }
    }
}
