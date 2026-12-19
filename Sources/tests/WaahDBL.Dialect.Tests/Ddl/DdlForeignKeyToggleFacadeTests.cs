using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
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
    /// 外键检查开关的<b>门面层</b>判据（D388）：执行门面 / 脚本门面 / 同步 / 异步四个出口必须同形。
    /// <para>
    /// 拒绝都发生在渲染阶段、发语句之前 ⇒ 不连库也能断言。
    /// 「事务内 SQLite 被拦」「MySQL 事务内可用」两条需要活动事务，放在真库文件
    /// （<c>23-ForeignKeyToggleTests</c>）里；这里只直测非事务路径与守卫本身。
    /// </para>
    /// </summary>
    public class DdlForeignKeyToggleFacadeTests
    {
        /// <summary>
        /// 脚本门面与渲染器同形：表级（SS / Oracle）与会话级（PG / MySQL / SQLite）各自逐条比。
        /// 咬「脚本门面自己拼了一份」（P-01）。
        /// </summary>
        [Fact]
        public void 脚本门面_与渲染器同形()
        {
            SqlServerDialect ss = new SqlServerDialect();
            Assert.Equal(
                ss.RenderDisableTableForeignKeyChecks("dbo", "child"),
                Script(0).DisableTableForeignKeyChecks("child", "dbo")[0]);
            Assert.Equal(
                ss.RenderEnableTableForeignKeyChecks("dbo", "child", false),
                Script(0).EnableTableForeignKeyChecks("child", "dbo")[0]);
            Assert.Equal(
                ss.RenderEnableTableForeignKeyChecks("dbo", "child", true),
                Script(0).EnableTableForeignKeyChecks("child", "dbo", true)[0]);

            OracleDialect ora = new OracleDialect();
            Assert.Equal(
                ora.RenderDisableTableForeignKeyChecks("SQLSHARPTEST", "child"),
                Script(3).DisableTableForeignKeyChecks("child", "SQLSHARPTEST")[0]);
            Assert.Equal(
                ora.RenderEnableTableForeignKeyChecks("SQLSHARPTEST", "child", true),
                Script(3).EnableTableForeignKeyChecks("child", "SQLSHARPTEST", true)[0]);

            Assert.Equal("SET session_replication_role = replica", Script(1).DisableSessionForeignKeyChecks()[0]);
            Assert.Equal("SET session_replication_role = origin", Script(1).EnableSessionForeignKeyChecks()[0]);
            Assert.Equal("SET FOREIGN_KEY_CHECKS = 0", Script(2).DisableSessionForeignKeyChecks()[0]);
            Assert.Equal("SET FOREIGN_KEY_CHECKS = 1", Script(2).EnableSessionForeignKeyChecks()[0]);
            Assert.Equal("PRAGMA foreign_keys = OFF", Script(4).DisableSessionForeignKeyChecks()[0]);
            Assert.Equal("PRAGMA foreign_keys = ON", Script(4).EnableSessionForeignKeyChecks()[0]);
        }

        /// <summary>
        /// 八个出口（4 表级 + 4 会话级）的不支持组合在两个门面都抛 <c>DDL.FK_CHECK</c>。
        /// </summary>
        [Fact]
        public void 不支持的组合_两个门面同一批拒绝()
        {
            using (WaahDBLContext ss = CreateContext(0))
            {
                Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { ss.Ddl.DisableSessionForeignKeyChecks(); }).Feature);
                Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { ss.Ddl.EnableSessionForeignKeyChecks(); }).Feature);
                Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { ss.Ddl.Script.DisableSessionForeignKeyChecks(); }).Feature);
                Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { ss.Ddl.Script.EnableSessionForeignKeyChecks(); }).Feature);
            }

            using (WaahDBLContext oracle = CreateContext(3))
            {
                Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { oracle.Ddl.DisableSessionForeignKeyChecks(); }).Feature);
                Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { oracle.Ddl.Script.EnableSessionForeignKeyChecks(); }).Feature);
            }

            int[] noTableScope = new int[] { 1, 2, 4 };
            for (int i = 0; i < noTableScope.Length; i++)
            {
                using (WaahDBLContext db = CreateContext(noTableScope[i]))
                {
                    Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.DisableTableForeignKeyChecks("child"); }).Feature);
                    Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.EnableTableForeignKeyChecks("child"); }).Feature);
                    Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.Script.DisableTableForeignKeyChecks("child"); }).Feature);
                    Assert.Equal("DDL.FK_CHECK", Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.Script.EnableTableForeignKeyChecks("child", null, true); }).Feature);
                }
            }
        }

        /// <summary>
        /// 同步 / 异步对称（AGENTS §1.5）：异步四个出口与同步同一批 Feature，且不支持的方言不因异步而漏拦。
        /// </summary>
        [Fact]
        public async Task 异步出口_与同步同一批拒绝()
        {
            using (WaahDBLContext ss = CreateContext(0))
            {
                Assert.Equal("DDL.FK_CHECK", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return ss.Ddl.DisableSessionForeignKeyChecksAsync(); })).Feature);
                Assert.Equal("DDL.FK_CHECK", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return ss.Ddl.EnableSessionForeignKeyChecksAsync(); })).Feature);
            }

            using (WaahDBLContext mysql = CreateContext(2))
            {
                Assert.Equal("DDL.FK_CHECK", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return mysql.Ddl.DisableTableForeignKeyChecksAsync("child"); })).Feature);
                Assert.Equal("DDL.FK_CHECK", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return mysql.Ddl.EnableTableForeignKeyChecksAsync("child", null, true); })).Feature);
            }
        }

        /// <summary>
        /// 空表名：表级两个出口在两个门面都抛 <see cref="ArgumentException"/>（共用 builder 的 RequireTableName）。
        /// </summary>
        [Fact]
        public void 表级空表名_两个门面都拒()
        {
            using (WaahDBLContext ss = CreateContext(0))
            {
                Assert.Equal("table", Assert.Throws<ArgumentException>(
                    delegate { ss.Ddl.DisableTableForeignKeyChecks(null); }).ParamName);
                Assert.Equal("table", Assert.Throws<ArgumentException>(
                    delegate { ss.Ddl.EnableTableForeignKeyChecks(string.Empty, "dbo", true); }).ParamName);
                Assert.Equal("table", Assert.Throws<ArgumentException>(
                    delegate { ss.Ddl.Script.DisableTableForeignKeyChecks(null); }).ParamName);
                Assert.Equal("table", Assert.Throws<ArgumentException>(
                    delegate { ss.Ddl.Script.EnableTableForeignKeyChecks(null, "dbo", true); }).ParamName);
            }
        }

        private static DdlScriptApi Script(int dialectIndex)
        {
            return CreateContext(dialectIndex).Ddl.Script;
        }

        private static WaahDBLContext CreateContext(int dialectIndex)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            switch (dialectIndex)
            {
                case 0:
                    options.Dialect = new SqlServerDialect();
                    break;
                case 1:
                    options.Dialect = new PostgreSqlDialect();
                    break;
                case 2:
                    options.Dialect = new MySqlDialect();
                    break;
                case 3:
                    options.Dialect = new OracleDialect();
                    break;
                default:
                    options.Dialect = new SqliteDialect();
                    break;
            }

            return new WaahDBLContext(options);
        }
    }
}
