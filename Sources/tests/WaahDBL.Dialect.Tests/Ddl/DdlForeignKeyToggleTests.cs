using System;
using WaahDBL.Ddl;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// <b>D388：外键检查开关（表级 / 会话级）</b>。
    /// <para>
    /// 五引擎的开关方式不是同一件事，<b>作用域</b>分成两组，不能共用一个入口：
    /// </para>
    /// <list type="bullet">
    /// <item><b>表级</b>（SQL Server / Oracle）：只关「定义在该表上的外键约束」。两家都没有「只关外键」的静态
    /// ALL 写法（SS 的 <c>NOCHECK CONSTRAINT ALL</c> 会连带关 CHECK、Oracle 只能逐条按名写），
    /// 所以渲染器各自动态拼（SS：<c>sys.foreign_keys</c> + <c>sp_executesql</c>；Oracle：<c>all_constraints</c> 匿名块）；</item>
    /// <item><b>会话级</b>（PostgreSQL / MySQL / SQLite）：<c>session_replication_role</c> /
    /// <c>FOREIGN_KEY_CHECKS</c> / <c>PRAGMA foreign_keys</c>。</item>
    /// </list>
    /// <para>
    /// <b>本文件的判据来自 2026-12-15 的真库探针</b>（五引擎实跑）：
    /// 关掉后孤儿行可写、恢复后新孤儿行被拒、<b>已有孤儿行不追溯校验</b>；
    /// 表级「开校验」恢复遇已有孤儿行会报错（SS 外键冲突 / Oracle <c>ORA-02298</c>）；
    /// SQLite 的 PRAGMA 在事务内是<b>静默空操作</b>（值保持 1、孤儿行照样被拒）⇒ 执行路径构建期拦；
    /// MySQL 的 SET <b>不随事务回滚撤销</b>；PG 的 SET 随回滚撤销。
    /// </para>
    /// </summary>
    public class DdlForeignKeyToggleTests
    {
        // ───────────────────── 表级：SQL Server ─────────────────────

        /// <summary>
        /// SS 按 <c>sys.foreign_keys</c> 逐条发，<b>不能降级成 <c>NOCHECK CONSTRAINT ALL</c></b> ——
        /// 后者会把该表上的 CHECK 约束一起关掉（不是「只关外键检查」）。
        /// <para>
        /// 恢复默认 <c>WITH NOCHECK CHECK</c>（不复验已有行，真库实测新孤儿仍被拒）；
        /// <c>validateExisting = true</c> 才用 <c>WITH CHECK CHECK</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 表级_SS_按sys外键逐条_不降级成ALL()
        {
            SqlServerDialect dialect = new SqlServerDialect();
            string disable = dialect.RenderDisableTableForeignKeyChecks("dbo", "child");

            Assert.Contains("IF OBJECT_ID(N'[dbo].[child]', N'U') IS NULL", disable);
            Assert.Contains("RAISERROR", disable);
            Assert.Contains("不存在", disable);
            Assert.Contains("sys.foreign_keys", disable);
            Assert.Contains("fk.parent_object_id = OBJECT_ID(N'[dbo].[child]')", disable);
            Assert.Contains("NOCHECK CONSTRAINT '", disable);
            Assert.Contains("sp_executesql", disable);
            Assert.DoesNotContain("CONSTRAINT ALL", disable);

            string enableDefault = dialect.RenderEnableTableForeignKeyChecks("dbo", "child", false);
            Assert.Contains("WITH NOCHECK CHECK CONSTRAINT '", enableDefault);
            Assert.DoesNotContain("WITH CHECK CHECK", enableDefault);

            string enableValidate = dialect.RenderEnableTableForeignKeyChecks("dbo", "child", true);
            Assert.Contains("WITH CHECK CHECK CONSTRAINT '", enableValidate);
            Assert.Equal(
                enableDefault.Replace("WITH NOCHECK CHECK", "WITH CHECK CHECK"),
                enableValidate);
        }

        /// <summary>无 schema 时限定名只有表名；名字里的单引号进字符串字面量必须翻倍。</summary>
        [Fact]
        public void 表级_SS_无schema与单引号转义()
        {
            SqlServerDialect dialect = new SqlServerDialect();

            Assert.Contains("OBJECT_ID(N'[child]'", dialect.RenderDisableTableForeignKeyChecks(null, "child"));
            Assert.Contains(
                "OBJECT_ID(N'[dbo].[o''brien]'",
                dialect.RenderDisableTableForeignKeyChecks("dbo", "o'brien"));
        }

        // ───────────────────── 表级：Oracle ─────────────────────

        /// <summary>
        /// Oracle 的匿名块按 <c>all_constraints</c> 的 <c>constraint_type = 'R'</c> 逐条动，
        /// 表名 / owner 的取法必须与 <see cref="QualifiedTableName"/> 的折叠规则同源：
        /// 折叠时表在当前用户下、名字是 <c>"schema_table"</c>；非折叠时分 owner 与 table 两段。
        /// </summary>
        [Fact]
        public void 表级_Oracle_折叠与非折叠_owner与表名各按实态拼()
        {
            OracleDialect folded = new OracleDialect { CollapseSchemaIntoTablename = true };
            string f = folded.RenderDisableTableForeignKeyChecks("waahdbltest", "child");

            Assert.Contains("owner = USER", f);
            Assert.Contains("table_name = 'waahdbltest_child'", f);
            Assert.Contains("constraint_type = 'R'", f);
            Assert.Contains("RAISE_APPLICATION_ERROR(-20000", f);
            Assert.Contains("ALTER TABLE \"waahdbltest_child\" DISABLE CONSTRAINT \"", f);

            OracleDialect plain = new OracleDialect();
            string p = plain.RenderDisableTableForeignKeyChecks("SQLSHARPTEST", "child");

            Assert.Contains("owner = 'SQLSHARPTEST'", p);
            Assert.Contains("table_name = 'child'", p);
            Assert.Contains("ALTER TABLE \"SQLSHARPTEST\".\"child\" DISABLE CONSTRAINT \"", p);

            string noSchema = plain.RenderDisableTableForeignKeyChecks(null, "child");
            Assert.Contains("owner = USER", noSchema);
            Assert.Contains("table_name = 'child'", noSchema);

            string enableDefault = plain.RenderEnableTableForeignKeyChecks("SQLSHARPTEST", "child", false);
            Assert.Contains("ENABLE NOVALIDATE CONSTRAINT", enableDefault);
            Assert.DoesNotContain("ENABLE VALIDATE", enableDefault);

            string enableValidate = plain.RenderEnableTableForeignKeyChecks("SQLSHARPTEST", "child", true);
            Assert.Contains("ENABLE VALIDATE CONSTRAINT", enableValidate);
            Assert.DoesNotContain("NOVALIDATE", enableValidate);

            // 单引号进 PL/SQL 字符串字面量必须翻倍（表名：折叠名 s_o'brien）
            Assert.Contains(
                "table_name = 's_o''brien'",
                folded.RenderDisableTableForeignKeyChecks("s", "o'brien"));
        }

        // ───────────────────── 会话级：三家 ─────────────────────

        /// <summary>会话级三家的黄金文本（仅引号 / 关键字风格不同）。</summary>
        [Fact]
        public void 会话级_三家黄金文本()
        {
            Assert.Equal("SET session_replication_role = replica", new PostgreSqlDialect().RenderSessionForeignKeyChecks(false));
            Assert.Equal("SET session_replication_role = origin", new PostgreSqlDialect().RenderSessionForeignKeyChecks(true));

            Assert.Equal("SET FOREIGN_KEY_CHECKS = 0", new MySqlDialect().RenderSessionForeignKeyChecks(false));
            Assert.Equal("SET FOREIGN_KEY_CHECKS = 1", new MySqlDialect().RenderSessionForeignKeyChecks(true));

            Assert.Equal("PRAGMA foreign_keys = OFF", new SqliteDialect().RenderSessionForeignKeyChecks(false));
            Assert.Equal("PRAGMA foreign_keys = ON", new SqliteDialect().RenderSessionForeignKeyChecks(true));
        }

        // ───────────────────── 不支持的方向 ─────────────────────

        /// <summary>
        /// 两家没有会话级开关、三家没有表级开关 —— 六个出口（含表级开 / 关 × validate 两种）
        /// 一律构建期抛 <c>DDL.FK_CHECK</c>，且报文必须指出替代出口。
        /// </summary>
        [Fact]
        public void 不支持的方向_构建期抛DDL_FK_CHECK且给出替代出口()
        {
            WaahDBL.NotSupportedException ssSession = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqlServerDialect().RenderSessionForeignKeyChecks(false); });
            Assert.Equal("DDL.FK_CHECK", ssSession.Feature);
            Assert.Contains("DisableTableForeignKeyChecks", ssSession.Message);

            WaahDBL.NotSupportedException oraSession = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderSessionForeignKeyChecks(true); });
            Assert.Equal("DDL.FK_CHECK", oraSession.Feature);
            Assert.Contains("DEFERRABLE", oraSession.Message);
            Assert.Contains("DisableTableForeignKeyChecks", oraSession.Message);

            IDialect[] noTableScope = new IDialect[]
            {
                new PostgreSqlDialect(), new MySqlDialect(), new SqliteDialect()
            };

            for (int i = 0; i < noTableScope.Length; i++)
            {
                IDdlDialect dialect = (IDdlDialect)noTableScope[i];

                WaahDBL.NotSupportedException disable = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderDisableTableForeignKeyChecks("s", "t"); });
                Assert.Equal("DDL.FK_CHECK", disable.Feature);
                Assert.Contains("SessionForeignKeyChecks", disable.Message);

                WaahDBL.NotSupportedException enableFalse = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderEnableTableForeignKeyChecks("s", "t", false); });
                Assert.Equal("DDL.FK_CHECK", enableFalse.Feature);

                WaahDBL.NotSupportedException enableTrue = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderEnableTableForeignKeyChecks("s", "t", true); });
                Assert.Equal("DDL.FK_CHECK", enableTrue.Feature);
            }
        }

        // ───────────────────── 校验与事务外判据 ─────────────────────

        /// <summary>
        /// 会话级开关「必须事务外」的方言标志只有 SQLite 为 true（真库实测事务内 PRAGMA 是静默空操作）；
        /// 守卫按这个标志拦，且不在事务内时放行（否则会变成「一律拒」）。
        /// </summary>
        [Fact]
        public void 会话事务外标志_只有SQLite为true_守卫按标志拦()
        {
            Assert.False(new SqlServerDialect().SessionForeignKeyChecksRequireOutsideTransaction);
            Assert.False(new PostgreSqlDialect().SessionForeignKeyChecksRequireOutsideTransaction);
            Assert.False(new MySqlDialect().SessionForeignKeyChecksRequireOutsideTransaction);
            Assert.False(new OracleDialect().SessionForeignKeyChecksRequireOutsideTransaction);
            Assert.True(new SqliteDialect().SessionForeignKeyChecksRequireOutsideTransaction);

            DdlCapabilityGuard.EnsureSessionForeignKeyToggleUsable(new SqliteDialect(), false, "关闭会话外键检查");
            DdlCapabilityGuard.EnsureSessionForeignKeyToggleUsable(new PostgreSqlDialect(), true, "关闭会话外键检查");
            DdlCapabilityGuard.EnsureSessionForeignKeyToggleUsable(new MySqlDialect(), true, "关闭会话外键检查");

            InvalidOperationException sqliteInTx = Assert.Throws<InvalidOperationException>(
                delegate { DdlCapabilityGuard.EnsureSessionForeignKeyToggleUsable(new SqliteDialect(), true, "关闭会话外键检查"); });
            Assert.Contains("SQLite", sqliteInTx.Message);
            Assert.Contains("PRAGMA", sqliteInTx.Message);
        }

        /// <summary>表级两个出口共用 <c>RequireTableName</c>：空名构建期拒（对两个门面各走一次）。</summary>
        [Fact]
        public void 表级空表名_构建期拒绝()
        {
            Assert.Equal("table", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.DisableTableForeignKeyChecks(new SqlServerDialect(), null, null); }).ParamName);
            Assert.Equal("table", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.DisableTableForeignKeyChecks(new SqlServerDialect(), null, string.Empty); }).ParamName);
            Assert.Equal("table", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.EnableTableForeignKeyChecks(new OracleDialect(), null, null, false); }).ParamName);
        }
    }
}
