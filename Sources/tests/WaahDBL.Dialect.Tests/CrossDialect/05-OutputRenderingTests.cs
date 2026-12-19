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
    /// OUTPUT / RETURNING 的跨方言渲染对照（主计划 §5.4）。
    /// <para>
    /// 三种形态：SQL Server 走 <c>OUTPUT inserted.x / deleted.y</c>；PG / SQLite 走 <c>RETURNING</c>；
    /// MySQL / Oracle 不实现 <see cref="IOutputDialect"/> → 构建期抛 NotSupportedException。
    /// </para>
    /// <para>
    /// ⭐ <b>本文件断言的是"位置"而不是"有没有"</b>。
    /// 两族语法的差异<b>不在关键字本身，而在它排在语句的哪一段</b>：
    /// <list type="bullet">
    /// <item>SQL Server 的 <c>OUTPUT</c> 排在目标 / 赋值段之后、<c>VALUES</c> 或 <c>WHERE</c> <b>之前</b></item>
    /// <item>PG 的 <c>RETURNING</c> 排在整条语句的<b>最后</b>（PG synopsis 的最后一项）</item>
    /// <item>SQLite 的 <c>RETURNING</c> 同样在最后，且必须排在 <c>ORDER BY / LIMIT</c> 之前
    /// （本项目不给 DML 生成这两段，故"最后"即正确位置）</item>
    /// </list>
    /// 早先这里只断言 <c>Assert.Contains("RETURNING", sql)</c> ——
    /// 对位置完全不敏感，正是 P0 缺陷（PG / SQLite 把 RETURNING 生成在 VALUES 之前、
    /// 真库执行直接报错）没被拦住的原因。现在一律断言<b>两个关键字的先后次序</b>。
    /// </para>
    /// </summary>
    public class OutputRenderingTests
    {
        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        private static int IndexOf(string sql, string token)
        {
            return sql.IndexOf(token, StringComparison.Ordinal);
        }

        /// <summary>断言 <paramref name="later"/> 出现在 <paramref name="earlier"/> 之后。</summary>
        private static void AssertAfter(string sql, string earlier, string later)
        {
            int i = IndexOf(sql, earlier);
            int j = IndexOf(sql, later);

            Assert.True(i >= 0, "SQL 里找不到 " + earlier + "：" + sql);
            Assert.True(j >= 0, "SQL 里找不到 " + later + "：" + sql);
            Assert.True(
                j > i,
                later + " 必须排在 " + earlier + " 之后，实际：" + sql);
        }

        // ───────────────── SQL Server：OUTPUT 在 VALUES / WHERE 之前 ─────────────────

        [Fact]
        public void SqlServer_Insert_OUTPUT在VALUES之前()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new TinyProbe { LotNo = "L001" })
                    .Output<int>(i => i.Id)
                    .ToRendered().Sql;

                Assert.Contains("OUTPUT inserted.[Id]", sql);
                AssertAfter(sql, " OUTPUT ", " VALUES ");
            }
        }

        [Fact]
        public void SqlServer_Update_OUTPUT在WHERE之前()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.Update<TinyProbe>()
                    .Set(t => t.LotNo, "L001")
                    .Where(t => t.Id == 1)
                    .Output<int>((i, d) => i.Id)
                    .ToRendered().Sql;

                AssertAfter(sql, " OUTPUT ", " WHERE ");
            }
        }

        [Fact]
        public void SqlServer_Delete_OUTPUT在WHERE之前()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.Delete<TinyProbe>()
                    .Where(t => t.Id == 1)
                    .Output<int>(d => d.Id)
                    .ToRendered().Sql;

                Assert.Contains("OUTPUT deleted.[Id]", sql);
                AssertAfter(sql, " OUTPUT ", " WHERE ");
            }
        }

        // ───────────────── PostgreSQL：RETURNING 在整条语句最后 ─────────────────

        [Fact]
        public void PostgreSql_Insert_RETURNING在VALUES之后()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new TinyProbe { LotNo = "L001" })
                    .Output<int>(i => i.Id)
                    .ToRendered().Sql;

                AssertAfter(sql, " VALUES ", " RETURNING ");
                Assert.EndsWith(" RETURNING \"Id\"", sql);
                Assert.DoesNotContain("inserted", sql);
            }
        }

        [Fact]
        public void PostgreSql_Update_RETURNING在WHERE之后()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.Update<TinyProbe>()
                    .Set(t => t.LotNo, "L001")
                    .Where(t => t.Id == 1)
                    .Output<int>((i, d) => i.Id)
                    .ToRendered().Sql;

                AssertAfter(sql, " WHERE ", " RETURNING ");
                Assert.EndsWith(" RETURNING \"Id\"", sql);
            }
        }

        [Fact]
        public void PostgreSql_Delete_RETURNING在WHERE之后()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.Delete<TinyProbe>()
                    .Where(t => t.Id == 1)
                    .Output<int>(d => d.Id)
                    .ToRendered().Sql;

                AssertAfter(sql, " WHERE ", " RETURNING ");
                Assert.EndsWith(" RETURNING \"Id\"", sql);
            }
        }

        // ───────────────── SQLite：RETURNING 在整条语句最后（且在 ORDER BY 之前）─────────────────

        [Fact]
        public void Sqlite_Insert_RETURNING在VALUES之后()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new TinyProbe { LotNo = "L001" })
                    .Output<int>(i => i.Id)
                    .ToRendered().Sql;

                AssertAfter(sql, " VALUES ", " RETURNING ");
            }
        }

        [Fact]
        public void Sqlite_Update_RETURNING在WHERE之后()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.Update<TinyProbe>()
                    .Set(t => t.LotNo, "L001")
                    .Where(t => t.Id == 1)
                    .Output<int>((i, d) => i.Id)
                    .ToRendered().Sql;

                AssertAfter(sql, " WHERE ", " RETURNING ");
            }
        }

        [Fact]
        public void Sqlite_Delete_RETURNING在WHERE之后()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.Delete<TinyProbe>()
                    .Where(t => t.Id == 1)
                    .Output<int>(d => d.Id)
                    .ToRendered().Sql;

                AssertAfter(sql, " WHERE ", " RETURNING ");
            }
        }

        // ───────────────── MySQL / Oracle：不支持，按契约抛 ─────────────────

        [Fact]
        public void MySql_Insert_Output_抛NotSupported()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<TinyProbe>()
                        .Columns(t => new { t.LotNo })
                        .Values(new TinyProbe { LotNo = "L001" })
                        .Output<int>(i => i.Id)
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void Oracle_Insert_Output_抛NotSupported()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<TinyProbe>()
                        .Columns(t => new { t.LotNo })
                        .Values(new TinyProbe { LotNo = "L001" })
                        .Output<int>(i => i.Id)
                        .ToRendered();
                });
            }
        }

        // ═══════════════════════════════════════════════════════════════════
        // V32 新增：**抛点阶段**必须是构建期（`OutputCapabilityGuard` 落位后）。
        //
        // ⚠️ 上面那两条用例对「抛点阶段」是**盲的** —— 它们把 `ToRendered()` 也包进了
        //    lambda，于是「构建期抛」与「渲染期抛」都能通过。这正是 P6 APPLY 门禁
        //    踩过的同一个盲区（`08-*` 那个把 ToRendered 包进去的用例照样通过）。
        //    下面这几条**只构建、不渲染**，才真正钉住「构建期否决」。
        // ═══════════════════════════════════════════════════════════════════

        [Theory]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        public void MySQL_Oracle_Insert_Output_只构建就抛(string dialectName)
        {
            using (WaahDBLContext db = Create(dialectName == "MySql" ? (IDialect)new MySqlDialect() : new OracleDialect()))
            {
                // 拿到 lambda 的那一刻就该否决 —— 这里**不调用 ToRendered()**。
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<TinyProbe>()
                        .Columns(t => new { t.LotNo })
                        .Values(new TinyProbe { LotNo = "L001" })
                        .Output<int>(i => i.Id);
                });
            }
        }

        [Theory]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        public void MySQL_Oracle_Update_Output_只构建就抛(string dialectName)
        {
            using (WaahDBLContext db = Create(dialectName == "MySql" ? (IDialect)new MySqlDialect() : new OracleDialect()))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Update<TinyProbe>()
                        .Set(t => t.LotNo, "X")
                        .Where(t => t.Id == 1)
                        .Output<int>((i, d) => i.Id);
                });
            }
        }

        [Theory]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        public void MySQL_Oracle_Delete_Output_只构建就抛(string dialectName)
        {
            using (WaahDBLContext db = Create(dialectName == "MySql" ? (IDialect)new MySqlDialect() : new OracleDialect()))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Delete<TinyProbe>()
                        .Where(t => t.Id == 1)
                        .Output<int>(d => d.Id);
                });
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Sqlite")]
        public void 三支持方言_Output_只构建不抛_正对照(string dialectName)
        {
            using (WaahDBLContext db = Create(Resolve(dialectName)))
            {
                // 正对照：守卫不能把支持的三家误伤。这里不渲染，只确认构造成功。
                OutputQuery<int> query = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new TinyProbe { LotNo = "L001" })
                    .Output<int>(i => i.Id);

                Assert.NotNull(query);
            }
        }

        [Fact]
        public void 门禁消息_点名方言与出路()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<TinyProbe>()
                        .Columns(t => new { t.LotNo })
                        .Values(new TinyProbe { LotNo = "L001" })
                        .Output<int>(i => i.Id);
                });

                // 消息要能直接告诉用户「哪家、为什么、怎么办」。
                Assert.Contains("MySql", ex.Message);
                Assert.Contains("PostgreSQL", ex.Message);
                Assert.Contains("SQLite", ex.Message);
                Assert.Equal("OUTPUT", ex.Feature);
                Assert.Equal("MySql", ex.DialectName);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 能力位_与接口实现自洽(string dialectName)
        {
            // V32：OutputCapabilityGuard 会在两者不一致时抛 InvalidOperationException。
            // 这里逐家触发一次 —— provider 改了渲染实现却忘改能力位（或反之）会当场显形。
            IDialect dialect = Resolve(dialectName);
            bool implements = dialect is IOutputDialect;
            bool bits = dialect.Capabilities.SupportsOutput || dialect.Capabilities.SupportsReturning;

            Assert.True(
                implements == bits,
                dialectName + " 的 IOutputDialect 实现（" + implements
                + "）与能力位（SupportsOutput=" + dialect.Capabilities.SupportsOutput
                + "、SupportsReturning=" + dialect.Capabilities.SupportsReturning
                + "）不自洽。");
        }

        private static IDialect Resolve(string name)
        {
            switch (name)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                default: return new SqliteDialect();
            }
        }
    }
}
