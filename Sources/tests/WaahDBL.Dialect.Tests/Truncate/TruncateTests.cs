using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Truncate
{
    /// <summary>
    /// TRUNCATE（V69）的方言渲染 + 运行期守卫测试。
    /// <para>
    /// 分两层：<b>方言渲染</b>（<see cref="ITruncateDialect.RenderTruncate"/> 拼出的 SQL 文本）与
    /// <b>守卫裁决</b>（<see cref="TruncateCapabilityGuard"/> 的能力位 / 自增意图 / 事务陷阱）。
    /// 真库上的「表真的被清空、自增真的重置」属 RealDb 冒烟测试的职责，这里只锁文本与否决分支。
    /// </para>
    /// </summary>
    public class TruncateTests
    {
        // ───────────────────────── 方言渲染 ─────────────────────────

        [Fact]
        public void 渲染_SqlServer_带schema()
        {
            ITruncateDialect d = new SqlServerDialect();
            Assert.Equal("TRUNCATE TABLE [dbo].[tiny]", d.RenderTruncate("dbo", "tiny", false));
        }

        [Fact]
        public void 渲染_SqlServer_无schema()
        {
            ITruncateDialect d = new SqlServerDialect();
            Assert.Equal("TRUNCATE TABLE [tiny]", d.RenderTruncate(null, "tiny", false));
        }

        [Fact]
        public void 渲染_MySql_反引号两点式()
        {
            ITruncateDialect d = new MySqlDialect();
            Assert.Equal("TRUNCATE TABLE `dbo`.`tiny`", d.RenderTruncate("dbo", "tiny", false));
        }

        [Fact]
        public void 渲染_MySql_折叠schema进表名()
        {
            MySqlDialect d = new MySqlDialect { CollapseSchemaIntoTablename = true };
            Assert.Equal("TRUNCATE TABLE `dbo_tiny`", d.RenderTruncate("dbo", "tiny", false));
        }

        [Fact]
        public void 渲染_Pg_默认不追加Restart()
        {
            ITruncateDialect d = new PostgreSqlDialect();
            Assert.Equal("TRUNCATE TABLE \"dbo\".\"tiny\"", d.RenderTruncate("dbo", "tiny", false));
        }

        [Fact]
        public void 渲染_Pg_重置自增追加RestartIdentity()
        {
            ITruncateDialect d = new PostgreSqlDialect();
            Assert.Equal("TRUNCATE TABLE \"dbo\".\"tiny\" RESTART IDENTITY", d.RenderTruncate("dbo", "tiny", true));
        }

        [Fact]
        public void 渲染_Oracle_折叠schema进表名()
        {
            OracleDialect d = new OracleDialect { CollapseSchemaIntoTablename = true };
            Assert.Equal("TRUNCATE TABLE \"dbo_tiny\"", d.RenderTruncate("dbo", "tiny", false));
        }

        [Fact]
        public void 渲染_Oracle_不折叠两点式()
        {
            OracleDialect d = new OracleDialect();
            Assert.Equal("TRUNCATE TABLE \"dbo\".\"tiny\"", d.RenderTruncate("dbo", "tiny", false));
        }

        // ───────────────────────── 守卫：能力位 ─────────────────────────

        [Fact]
        public void 守卫_Sqlite_能力位false_抛NotSupported()
        {
            IDialect d = new SqliteDialect();

            var ex = Assert.Throws<NotSupportedException>(() =>
                TruncateCapabilityGuard.Resolve(d, IdentityReset.DialectDefault, inTransaction: false));

            Assert.Equal("TRUNCATE", ex.Feature);
            Assert.Contains("Delete", ex.Message);
        }

        // ───────────────────────── 守卫：自增意图裁决 ─────────────────────────

        [Fact]
        public void 守卫_Oracle_Restart_抛NotSupported()
        {
            IDialect d = new OracleDialect();

            Assert.Throws<NotSupportedException>(() =>
                TruncateCapabilityGuard.Resolve(d, IdentityReset.Restart, inTransaction: false));
        }

        [Fact]
        public void 守卫_SqlServer_Preserve_抛NotSupported()
        {
            IDialect d = new SqlServerDialect();

            Assert.Throws<NotSupportedException>(() =>
                TruncateCapabilityGuard.Resolve(d, IdentityReset.Preserve, inTransaction: false));
        }

        [Fact]
        public void 守卫_MySql_Preserve_抛NotSupported()
        {
            IDialect d = new MySqlDialect();

            Assert.Throws<NotSupportedException>(() =>
                TruncateCapabilityGuard.Resolve(d, IdentityReset.Preserve, inTransaction: false));
        }

        [Fact]
        public void 守卫_Pg_Restart_返回true()
        {
            IDialect d = new PostgreSqlDialect();
            Assert.True(TruncateCapabilityGuard.Resolve(d, IdentityReset.Restart, inTransaction: false));
        }

        [Fact]
        public void 守卫_Pg_Preserve_返回false()
        {
            IDialect d = new PostgreSqlDialect();
            Assert.False(TruncateCapabilityGuard.Resolve(d, IdentityReset.Preserve, inTransaction: false));
        }

        [Fact]
        public void 守卫_SqlServer_DialectDefault_返回false且放行()
        {
            IDialect d = new SqlServerDialect();
            Assert.False(TruncateCapabilityGuard.Resolve(d, IdentityReset.DialectDefault, inTransaction: false));
        }

        // ───────────────────────── 守卫：事务隐式提交陷阱 ─────────────────────────

        [Fact]
        public void 守卫_MySql_事务内_抛InvalidOperation()
        {
            IDialect d = new MySqlDialect();

            Assert.Throws<InvalidOperationException>(() =>
                TruncateCapabilityGuard.Resolve(d, IdentityReset.DialectDefault, inTransaction: true));
        }

        [Fact]
        public void 守卫_Oracle_事务内_抛InvalidOperation()
        {
            IDialect d = new OracleDialect();

            Assert.Throws<InvalidOperationException>(() =>
                TruncateCapabilityGuard.Resolve(d, IdentityReset.DialectDefault, inTransaction: true));
        }

        [Fact]
        public void 守卫_SqlServer_事务内_放行()
        {
            IDialect d = new SqlServerDialect();
            // SQL Server 的 TRUNCATE 可回滚（非 DDL 隐式提交），事务内应放行。
            Assert.False(TruncateCapabilityGuard.Resolve(d, IdentityReset.DialectDefault, inTransaction: true));
        }

        [Fact]
        public void 守卫_Pg_事务内_放行()
        {
            IDialect d = new PostgreSqlDialect();
            Assert.False(TruncateCapabilityGuard.Resolve(d, IdentityReset.DialectDefault, inTransaction: true));
        }

        // ───────────────────────── 端到端：db.Truncate 的否决分支 ─────────────────────────

        [Fact]
        public void 端到端_Sqlite_Truncate_抛NotSupported_无需连接()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 守卫在连库之前抛，故不需要 ConnectionFactory。
                var ex = Assert.Throws<NotSupportedException>(() => db.Truncate<TinyProbe>());
                Assert.Equal("TRUNCATE", ex.Feature);
            }
        }

        [Fact]
        public void 端到端_Oracle_Restart_抛NotSupported_无需连接()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<NotSupportedException>(() => db.Truncate<TinyProbe>(IdentityReset.Restart));
            }
        }
    }
}
