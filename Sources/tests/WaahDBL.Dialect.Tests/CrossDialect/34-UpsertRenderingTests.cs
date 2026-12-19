using System;
using System.Collections.Generic;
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
    /// UPSERT 跨方言渲染（V70，主计划 §5.8）。
    /// <para>
    /// 三种 SQL 形态：SS/Oracle 走 MERGE、PG/SQLite 走 ON CONFLICT DO UPDATE、MySQL 走 ON DUPLICATE KEY UPDATE。
    /// 逐条断言各方言的精确输出，金样即「能力矩阵 + 渲染分支」的落地证据。
    /// </para>
    /// </summary>
    public class UpsertRenderingTests
    {
        // ─────────────── SQL Server：MERGE WITH HOLDLOCK ───────────────

        [Fact]
        public void SqlServer_Upsert_渲染MERGE_HOLDLOCK_复合主键推断()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .ToRendered().Sql;

                Assert.Equal(
                    "MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target]"
                    + " USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark])"
                    + " ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq]"
                    + " WHEN MATCHED THEN UPDATE SET [qty] = [source].[qty], [remark] = [source].[remark]"
                    + " WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);",
                    sql);
            }
        }

        [Fact]
        public void SqlServer_Upsert_WhenMatched_双参数翻译()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .WhenMatched((existing, incoming) => new UpsertProbe
                    {
                        Qty = existing.Qty + incoming.Qty,
                        Remark = incoming.Remark
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target]"
                    + " USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark])"
                    + " ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq]"
                    + " WHEN MATCHED THEN UPDATE SET [qty] = [target].[qty] + [source].[qty], [remark] = [source].[remark]"
                    + " WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);",
                    sql);
            }
        }

        [Fact]
        public void SqlServer_Upsert_OnlyUpdateWhenChanged_渲染跳过条件()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .OnlyUpdateWhenChanged()
                    .ToRendered().Sql;

                Assert.Equal(
                    "MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target]"
                    + " USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark])"
                    + " ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq]"
                    + " WHEN MATCHED AND (([source].[qty] <> [target].[qty] OR ([source].[qty] IS NULL AND [target].[qty] IS NOT NULL) OR ([source].[qty] IS NOT NULL AND [target].[qty] IS NULL)) OR ([source].[remark] <> [target].[remark] OR ([source].[remark] IS NULL AND [target].[remark] IS NOT NULL) OR ([source].[remark] IS NOT NULL AND [target].[remark] IS NULL)))"
                    + " THEN UPDATE SET [qty] = [source].[qty], [remark] = [source].[remark]"
                    + " WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);",
                    sql);
            }
        }

        /// <summary>
        /// <b>D252 的关键形态：<c>WhenMatched</c> 带算式 + <c>OnlyUpdateWhenChanged</c>。</b>
        /// <para>
        /// 上面那条用的是<b>默认</b> WhenMatched（直接拷列 <c>[source].[qty]</c>），
        /// 跳过条件自然就是「源列 vs 目标列」。但一旦赋值是<b>表达式</b>
        /// （<c>existing.Qty + incoming.Qty</c>），要比较的就不是源列，而是<b>表达式的值</b> ——
        /// 这正是 D252 说的「哨兵上下文」：渲染赋值表达式时 <c>existing</c>/<c>incoming</c>
        /// 必须临时绑定成 <c>[target]</c>/<c>[source]</c>，否则算出来的比较式会指向错的别名。
        /// </para>
        /// <para>
        /// 金样（不需要数据库）：整条 SQL 逐字比对 —— 断言"含 WHEN MATCHED AND"证明不了别名对，
        /// 而这种错在真库上只会表现为「多更新了几行」，不会报错。
        /// </para>
        /// </summary>
        [Fact]
        public void SqlServer_Upsert_赋值带算式_跳过条件比较表达式的值()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .WhenMatched((existing, incoming) => new UpsertProbe
                    {
                        Qty = existing.Qty + incoming.Qty
                    })
                    .OnlyUpdateWhenChanged()
                    .ToRendered().Sql;

                // 关键在 `WHEN MATCHED AND (…)` 里的比较式：左边是 **赋值表达式的值**
                // （[target].[qty] + [source].[qty]），不是 [source].[qty] —— 这就是 D252 的落点。
                Assert.Equal(
                    "MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target]"
                    + " USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark])"
                    + " ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq]"
                    + " WHEN MATCHED AND (([target].[qty] + [source].[qty] <> [target].[qty]"
                    + " OR ([target].[qty] + [source].[qty] IS NULL AND [target].[qty] IS NOT NULL)"
                    + " OR ([target].[qty] + [source].[qty] IS NOT NULL AND [target].[qty] IS NULL)))"
                    + " THEN UPDATE SET [qty] = [target].[qty] + [source].[qty]"
                    + " WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark])"
                    + " VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);",
                    sql);
            }
        }

        // ─────────────── Oracle：MERGE + SELECT FROM dual ───────────────

        [Fact]
        public void Oracle_Upsert_渲染MERGE_多行UNION_ALL()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new[] {
                        new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r1" },
                        new UpsertProbe { LotNo = "B", Seq = 2, Qty = 6m, Remark = "r2" }
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "MERGE INTO \"dbo\".\"tb_UpsertProbe\" \"target\""
                    + " USING (SELECT :p0 AS \"lot_no\", :p1 AS \"Seq\", :p2 AS \"qty\", :p3 AS \"remark\" FROM dual"
                    + " UNION ALL SELECT :p4, :p5, :p6, :p7 FROM dual) \"source\""
                    + " ON (\"target\".\"lot_no\" = \"source\".\"lot_no\" AND \"target\".\"Seq\" = \"source\".\"Seq\")"
                    + " WHEN MATCHED THEN UPDATE SET \"qty\" = \"source\".\"qty\", \"remark\" = \"source\".\"remark\""
                    + " WHEN NOT MATCHED THEN INSERT (\"lot_no\", \"Seq\", \"qty\", \"remark\") VALUES (\"source\".\"lot_no\", \"source\".\"Seq\", \"source\".\"qty\", \"source\".\"remark\")",
                    sql);
            }
        }

        [Fact]
        public void Oracle_Upsert_OnlyUpdateWhenChanged_渲染UPDATE后WHERE()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .OnlyUpdateWhenChanged()
                    .ToRendered().Sql;

                Assert.Equal(
                    "MERGE INTO \"dbo\".\"tb_UpsertProbe\" \"target\""
                    + " USING (SELECT :p0 AS \"lot_no\", :p1 AS \"Seq\", :p2 AS \"qty\", :p3 AS \"remark\" FROM dual) \"source\""
                    + " ON (\"target\".\"lot_no\" = \"source\".\"lot_no\" AND \"target\".\"Seq\" = \"source\".\"Seq\")"
                    + " WHEN MATCHED THEN UPDATE SET \"qty\" = \"source\".\"qty\", \"remark\" = \"source\".\"remark\""
                    + " WHERE (\"source\".\"qty\" <> \"target\".\"qty\" OR (\"source\".\"qty\" IS NULL AND \"target\".\"qty\" IS NOT NULL) OR (\"source\".\"qty\" IS NOT NULL AND \"target\".\"qty\" IS NULL)) OR (\"source\".\"remark\" <> \"target\".\"remark\" OR (\"source\".\"remark\" IS NULL AND \"target\".\"remark\" IS NOT NULL) OR (\"source\".\"remark\" IS NOT NULL AND \"target\".\"remark\" IS NULL))"
                    + " WHEN NOT MATCHED THEN INSERT (\"lot_no\", \"Seq\", \"qty\", \"remark\") VALUES (\"source\".\"lot_no\", \"source\".\"Seq\", \"source\".\"qty\", \"source\".\"remark\")",
                    sql);
            }
        }

        // ─────────────── PostgreSQL：ON CONFLICT DO UPDATE ───────────────

        [Fact]
        public void PostgreSql_Upsert_渲染ON_CONFLICT()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\", \"qty\", \"remark\") VALUES (@p0, @p1, @p2, @p3)"
                    + " ON CONFLICT (\"lot_no\", \"Seq\") DO UPDATE SET \"qty\" = EXCLUDED.\"qty\", \"remark\" = EXCLUDED.\"remark\"",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_Upsert_OnlyUpdateWhenChanged_渲染IS_DISTINCT_FROM()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .OnlyUpdateWhenChanged()
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\", \"qty\", \"remark\") VALUES (@p0, @p1, @p2, @p3)"
                    + " ON CONFLICT (\"lot_no\", \"Seq\") DO UPDATE SET \"qty\" = EXCLUDED.\"qty\", \"remark\" = EXCLUDED.\"remark\""
                    + " WHERE ((EXCLUDED.\"qty\") IS DISTINCT FROM \"dbo\".\"tb_UpsertProbe\".\"qty\" OR (EXCLUDED.\"remark\") IS DISTINCT FROM \"dbo\".\"tb_UpsertProbe\".\"remark\")",
                    sql);
            }
        }

        // ─────────────── MySQL：ON DUPLICATE KEY UPDATE AS new ───────────────

        [Fact]
        public void MySql_Upsert_渲染ODKU_AS_new()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO `dbo`.`tb_UpsertProbe` (`lot_no`, `Seq`, `qty`, `remark`) VALUES (@p0, @p1, @p2, @p3)"
                    + " AS `new` ON DUPLICATE KEY UPDATE `qty` = `new`.`qty`, `remark` = `new`.`remark`",
                    sql);
            }
        }

        [Fact]
        public void MySql_Upsert_WhenMatched_双参数翻译()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .WhenMatched((existing, incoming) => new UpsertProbe
                    {
                        Qty = existing.Qty + incoming.Qty,
                        Remark = incoming.Remark
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO `dbo`.`tb_UpsertProbe` (`lot_no`, `Seq`, `qty`, `remark`) VALUES (@p0, @p1, @p2, @p3)"
                    + " AS `new` ON DUPLICATE KEY UPDATE `qty` = `dbo`.`tb_UpsertProbe`.`qty` + `new`.`qty`, `remark` = `new`.`remark`",
                    sql);
            }
        }

        // ─────────────── SQLite：ON CONFLICT DO UPDATE ───────────────

        [Fact]
        public void Sqlite_Upsert_渲染ON_CONFLICT()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\", \"qty\", \"remark\") VALUES (@p0, @p1, @p2, @p3)"
                    + " ON CONFLICT (\"lot_no\", \"Seq\") DO UPDATE SET \"qty\" = EXCLUDED.\"qty\", \"remark\" = EXCLUDED.\"remark\"",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_Upsert_OnlyUpdateWhenChanged_渲染IS_NOT()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .OnlyUpdateWhenChanged()
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\", \"qty\", \"remark\") VALUES (@p0, @p1, @p2, @p3)"
                    + " ON CONFLICT (\"lot_no\", \"Seq\") DO UPDATE SET \"qty\" = EXCLUDED.\"qty\", \"remark\" = EXCLUDED.\"remark\""
                    + " WHERE ((EXCLUDED.\"qty\") IS NOT \"qty\" OR (EXCLUDED.\"remark\") IS NOT \"remark\")",
                    sql);
            }
        }

        // ─────────────── 守卫：On 缺失 / 无主键 / 降级 ───────────────

        [Fact]
        public void Upsert_无主键且未显式On_抛InvalidOperationException()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<InvalidOperationException>(() =>
                    db.Upsert<NoKeyProbe>()
                        .Values(new NoKeyProbe { LotNo = "A", Qty = 5m })
                        .ToRendered());
            }
        }

        [Fact]
        public void Upsert_显式On_覆盖主键推断()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 显式 On 单列（仅 lot_no，忽略复合主键的 Seq），冲突键只取显式项。
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .On(p => p.LotNo)
                    .ToRendered().Sql;

                Assert.Contains("ON [target].[lot_no] = [source].[lot_no]", sql);
                Assert.DoesNotContain("[target].[Seq]", sql);
            }
        }

        [Fact]
        public void Upsert_自增主键_未显式On_抛清晰错误()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // PpLotDetail 主键是自增 Id：自增列不参与插入，不能当冲突键。
                // 未显式 .On() 时不能从「全自增主键」推断冲突键，应抛清晰错误而非渲染坏 SQL。
                var ex = Assert.Throws<InvalidOperationException>(() =>
                    db.Upsert<PpLotDetail>()
                        .Values(new PpLotDetail { LotNo = "A", Seq = 1, Qty = 5m })
                        .ToRendered());

                Assert.Contains("自增", ex.Message);
            }
        }

        [Fact]
        public void Upsert_自增主键_显式On唯一键_正常渲染()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 自增主键被正确绕过：显式用唯一键 Barcode 作冲突键，正常渲染、且不引用自增列 id。
                string sql = db.Upsert<PpLotDetail>()
                    .Values(new PpLotDetail { LotNo = "A", Seq = 1, Qty = 5m, Barcode = "B1" })
                    .On(p => p.Barcode)
                    .ToRendered().Sql;

                Assert.Contains("ON [target].[Barcode] = [source].[Barcode]", sql);
                Assert.DoesNotContain("[Id]", sql);
            }
        }

        [Fact]
        public void Upsert_显式On自增列_抛清晰错误()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 显式 .On(p => p.Id) 指向自增主键：即使显式也不允许，抛清晰错误。
                var ex = Assert.Throws<InvalidOperationException>(() =>
                    db.Upsert<PpLotDetail>()
                        .Values(new PpLotDetail { LotNo = "A", Seq = 1, Qty = 5m })
                        .On(p => p.Id)
                        .ToRendered());

                Assert.Contains("自增", ex.Message);
            }
        }

        [Fact]
        public void MySql_OnlyUpdateWhenChanged_默认抛NotSupportedException()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<NotSupportedException>(() =>
                    db.Upsert<UpsertProbe>()
                        .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                        .OnlyUpdateWhenChanged()
                        .ToRendered());
            }
        }

        [Fact]
        public void MySql_OnlyUpdateWhenChanged_Fallback策略_降级且标记WasFallback()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .OnlyUpdateWhenChanged()
                    .Config(c => c.Behavior = UnsupportedUpsertBehavior.Fallback)
                    .ToRendered();

                // 降级后：skipUnchanged 被丢弃，SQL 里不出现跳过条件，且 WasFallback 回执为 true。
                Assert.True(rendered.FallbackOccurred);
                Assert.DoesNotContain("IS NOT", rendered.Sql);
                Assert.DoesNotContain("WHEN MATCHED AND", rendered.Sql);
            }
        }

        // ─────────────── 分批：BatchSize 只渲染第一块 ───────────────

        [Fact]
        public void Upsert_BatchSize_只渲染第一块()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.Upsert<UpsertProbe>()
                    .Values(new[] {
                        new UpsertProbe { LotNo = "A", Seq = 1, Qty = 1m, Remark = "r1" },
                        new UpsertProbe { LotNo = "B", Seq = 2, Qty = 2m, Remark = "r2" },
                        new UpsertProbe { LotNo = "C", Seq = 3, Qty = 3m, Remark = "r3" },
                        new UpsertProbe { LotNo = "D", Seq = 4, Qty = 4m, Remark = "r4" }
                    })
                    .Config(c => c.BatchSize = 2)
                    .ToRendered();

                // 只渲染前 2 行（两个 VALUES 元组），参数只有 8 个（2 行 × 4 列），
                // 后 2 行（@p8..@p15）不出现。
                Assert.Equal(8, rendered.Parameters.Count);
                Assert.Contains("(@p0, @p1, @p2, @p3), (@p4, @p5, @p6, @p7)", rendered.Sql);
                Assert.DoesNotContain("@p8", rendered.Sql);
            }
        }

        // ─────────────── 临时表批量路径：SourceTable 变体渲染 ───────────────

        [Fact]
        public void SqlServer_Upsert_临时表源_渲染USING表而非VALUES()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 直接构造带 SourceTable 的 UpsertNode，验证 USING 引用表而非 VALUES。
                var columns = new List<ColumnNode>
                {
                    new ColumnNode(null, "lot_no"),
                    new ColumnNode(null, "Seq"),
                    new ColumnNode(null, "qty"),
                    new ColumnNode(null, "remark")
                };
                var conflictKeys = new List<ColumnNode>
                {
                    new ColumnNode(null, "lot_no"),
                    new ColumnNode(null, "Seq")
                };
                var assignments = new List<SetAssignment>
                {
                    new SetAssignment(new ColumnNode(null, "qty"), new ColumnNode(UpsertNode.SourceColumnAlias, "qty")),
                    new SetAssignment(new ColumnNode(null, "remark"), new ColumnNode(UpsertNode.SourceColumnAlias, "remark"))
                };

                var node = new UpsertNode(
                    new FromNode("dbo", "tb_UpsertProbe", null),
                    columns,
                    new List<IList<SqlNodeBase>>(),
                    conflictKeys,
                    assignments,
                    false,
                    new FromNode(null, "#upsert_staging_abc12345", null));

                string sql = db.Renderer.Render(node, null).Sql;

                Assert.Equal(
                    "MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target]"
                    + " USING [#upsert_staging_abc12345] AS [source]"
                    + " ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq]"
                    + " WHEN MATCHED THEN UPDATE SET [qty] = [source].[qty], [remark] = [source].[remark]"
                    + " WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);",
                    sql);
            }
        }

        // ─────────────── 分表目标：db.Table(物理表名) 覆盖表名（V78） ───────────────

        [Fact]
        public void SqlServer_Upsert_分表目标_表名覆盖()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>(db.Table("tb_UpsertProbe_202601"))
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .ToRendered().Sql;

                Assert.Contains("MERGE INTO [dbo].[tb_UpsertProbe_202601]", sql);
                Assert.DoesNotContain("MERGE INTO [dbo].[tb_UpsertProbe] WITH", sql);
            }
        }

        // ═══════════════ 冲突即跳过（DoNothing，D136）═══════════════

        /// <summary>
        /// <b>SQL Server：DO NOTHING 的形态是「不写 WHEN MATCHED」</b> —— MERGE 里没有对应子句，
        /// 只留 <c>WHEN NOT MATCHED THEN INSERT</c>（真库实测：匹配行原样保留）。
        /// </summary>
        [Fact]
        public void SqlServer_Upsert_DoNothing_省略WHEN_MATCHED()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .DoNothing()
                    .ToRendered().Sql;

                Assert.Equal(
                    "MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target]"
                    + " USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark])"
                    + " ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq]"
                    + " WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark])"
                    + " VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);",
                    sql);
            }
        }

        /// <summary>PostgreSQL：原生 <c>ON CONFLICT (…) DO NOTHING</c>，后面不跟 SET。</summary>
        [Fact]
        public void PostgreSql_Upsert_DoNothing_原生DO_NOTHING()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .DoNothing()
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_UpsertProbe\" (\"lot_no\", \"Seq\", \"qty\", \"remark\")"
                    + " VALUES (@p0, @p1, @p2, @p3)"
                    + " ON CONFLICT (\"lot_no\", \"Seq\") DO NOTHING",
                    sql);
            }
        }

        /// <summary>SQLite：与 PG 同形，原生 <c>DO NOTHING</c>。</summary>
        [Fact]
        public void Sqlite_Upsert_DoNothing_原生DO_NOTHING()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .DoNothing()
                    .ToRendered().Sql;

                Assert.Contains("ON CONFLICT (\"lot_no\", \"Seq\") DO NOTHING", sql);
                Assert.DoesNotContain("DO UPDATE", sql);
            }
        }

        /// <summary>
        /// <b>Oracle：与 SQL Server 同形</b>，MERGE 省略 <c>WHEN MATCHED</c>。
        /// </summary>
        [Fact]
        public void Oracle_Upsert_DoNothing_省略WHEN_MATCHED()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .DoNothing()
                    .ToRendered().Sql;

                Assert.Equal(
                    "MERGE INTO \"dbo\".\"tb_UpsertProbe\" \"target\""
                    + " USING (SELECT :p0 AS \"lot_no\", :p1 AS \"Seq\", :p2 AS \"qty\", :p3 AS \"remark\" FROM dual) \"source\""
                    + " ON (\"target\".\"lot_no\" = \"source\".\"lot_no\" AND \"target\".\"Seq\" = \"source\".\"Seq\")"
                    + " WHEN NOT MATCHED THEN INSERT (\"lot_no\", \"Seq\", \"qty\", \"remark\")"
                    + " VALUES (\"source\".\"lot_no\", \"source\".\"Seq\", \"source\".\"qty\", \"source\".\"remark\")",
                    sql);
            }
        }

        /// <summary>
        /// <b>MySQL：没有 DO NOTHING，退化为 <c>ON DUPLICATE KEY UPDATE 冲突键 = 自己</c></b>。
        /// <para>
        /// 为什么不是 <c>INSERT IGNORE</c>：真库实测它会把「数据过长」这类错误降级成 warning
        /// 并<b>真的写入被截断的行</b>（主键都被改写）。同值 UPDATE 的代价（触发器/自增）是可见的，
        /// 静默坏数据是不可见的 —— 取前者。
        /// </para>
        /// <para>
        /// 断言要点：① 语句头是普通 <c>INSERT INTO</c>（不是 IGNORE）；
        /// ② 空操作列用<b>第一个冲突键</b>（对任何唯一索引都成立）；③ 右侧是列名本身而非参数。
        /// </para>
        /// </summary>
        [Fact]
        public void MySql_Upsert_DoNothing_退化为同值UPDATE()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .DoNothing()
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO `dbo`.`tb_UpsertProbe` (`lot_no`, `Seq`, `qty`, `remark`)"
                    + " VALUES (@p0, @p1, @p2, @p3) AS `new`"
                    + " ON DUPLICATE KEY UPDATE `lot_no` = `dbo`.`tb_UpsertProbe`.`lot_no`",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_Upsert_分表目标_表名覆盖()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Upsert<UpsertProbe>(db.Table("tb_UpsertProbe_202601"))
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .ToRendered().Sql;

                Assert.Contains("INSERT INTO \"dbo\".\"tb_UpsertProbe_202601\"", sql);
            }
        }
    }
}
