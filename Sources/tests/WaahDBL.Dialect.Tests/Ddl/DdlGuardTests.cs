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
    /// DDL 的构建期门禁（D364）：事务内隐式提交、SQLite 改列 / 注释、非法列定义。
    /// <para>
    /// 这些守卫必须在<b>发 SQL 之前</b>抛：MySQL / Oracle 的 DDL 会把事务静默提交，
    /// 事后无法区分「用户以为回滚了」和「真回滚了」。
    /// </para>
    /// </summary>
    public class DdlGuardTests
    {
        [Fact]
        public void 事务内DDL_MySQL与Oracle拒绝_其余放行()
        {
            Assert.Throws<InvalidOperationException>(
                delegate { DdlCapabilityGuard.EnsureUsable(new MySqlDialect(), true, "建表"); });
            Assert.Throws<InvalidOperationException>(
                delegate { DdlCapabilityGuard.EnsureUsable(new OracleDialect(), true, "建表"); });

            DdlCapabilityGuard.EnsureUsable(new SqlServerDialect(), true, "建表");
            DdlCapabilityGuard.EnsureUsable(new PostgreSqlDialect(), true, "建表");
            DdlCapabilityGuard.EnsureUsable(new SqliteDialect(), true, "建表");
        }

        [Fact]
        public void 事务内DDL_MySQL的异常说明提到回滚无效()
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                delegate { DdlCapabilityGuard.EnsureUsable(new MySqlDialect(), true, "加列"); });

            Assert.Contains("回滚", ex.Message);
        }

        [Fact]
        public void SQLite改列_构建期拒绝()
        {
            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlCapabilityGuard.EnsureAlterColumnSupported(new SqliteDialect()); });

            DdlCapabilityGuard.EnsureAlterColumnSupported(new SqlServerDialect());
            DdlCapabilityGuard.EnsureAlterColumnSupported(new PostgreSqlDialect());
            DdlCapabilityGuard.EnsureAlterColumnSupported(new MySqlDialect());
            DdlCapabilityGuard.EnsureAlterColumnSupported(new OracleDialect());
        }

        [Fact]
        public void SQLite注释_构建期拒绝()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlCapabilityGuard.EnsureCommentsSupported(new SqliteDialect(), "列"); });
            Assert.Equal("DDL.COMMENT", ex.Feature);

            DdlCapabilityGuard.EnsureCommentsSupported(new SqlServerDialect(), "列");
            DdlCapabilityGuard.EnsureCommentsSupported(new PostgreSqlDialect(), "列");
            DdlCapabilityGuard.EnsureCommentsSupported(new MySqlDialect(), "列");
            DdlCapabilityGuard.EnsureCommentsSupported(new OracleDialect(), "列");
        }

        [Fact]
        public void 自增与默认值同列_构建期拒绝()
        {
            DdlColumn column = new DdlColumn();
            column.Name = "id";
            column.ClrType = typeof(int);
            column.IsIdentity = true;
            column.DefaultSql = "0";

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlDefinitionGuard.ValidateColumn(column, "SqlServer"); });
            Assert.Equal("DDL.IDENTITY", ex.Feature);
        }

        [Fact]
        public void 自增列必须是整数类型_构建期拒绝()
        {
            DdlColumn column = new DdlColumn();
            column.Name = "id";
            column.ClrType = typeof(string);
            column.IsIdentity = true;

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlDefinitionGuard.ValidateColumn(column, "PostgreSQL"); });
            Assert.Equal("DDL.IDENTITY", ex.Feature);
        }

        [Fact]
        public void 列类型二选一_都不给构建期拒绝()
        {
            DdlColumn column = new DdlColumn();
            column.Name = "x";

            Assert.Throws<ArgumentException>(
                delegate { DdlDefinitionGuard.ValidateColumn(column, "SqlServer"); });
        }

        [Fact]
        public void 重复列名_构建期拒绝()
        {
            DdlTable table = new DdlTable();
            table.Name = "t";
            table.Columns.Add(Column("id"));
            table.Columns.Add(Column("ID"));

            Assert.Throws<ArgumentException>(
                delegate { DdlDefinitionGuard.ValidateTable(table, "SqlServer"); });
        }

        [Fact]
        public void 未映射的CLR类型_方言构建期拒绝()
        {
            DdlTable table = new DdlTable();
            table.Name = "t";
            DdlColumn column = new DdlColumn();
            column.Name = "x";
            column.ClrType = typeof(object);
            table.Columns.Add(column);

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqlServerDialect().RenderCreateTable(table); });
            Assert.Equal("DDL.TYPE", ex.Feature);
        }

        // ───────────────── 改名与改注释的门禁（D369） ─────────────────

        [Fact]
        public void 改名_五方言放行_未声明能力位时拒绝()
        {
            DdlCapabilityGuard.EnsureRenameSupported(new SqlServerDialect(), "表改名");
            DdlCapabilityGuard.EnsureRenameSupported(new PostgreSqlDialect(), "表改名");
            DdlCapabilityGuard.EnsureRenameSupported(new MySqlDialect(), "表改名");
            DdlCapabilityGuard.EnsureRenameSupported(new OracleDialect(), "表改名");
            DdlCapabilityGuard.EnsureRenameSupported(new SqliteDialect(), "表改名");

            // fail-closed：第三方 provider 不写 SupportsRename 时默认 false ⇒ 构建期拒绝。
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlCapabilityGuard.EnsureRenameSupported(new BareDialect(), "表改名"); });
            Assert.Equal("DDL.RENAME", ex.Feature);
            Assert.Contains("SupportsRename", ex.Message);
        }

        [Fact]
        public void 改列注释_三家放行_MySQL与SQLite拒绝且文案不同()
        {
            DdlCapabilityGuard.EnsureAlterColumnCommentSupported(new SqlServerDialect());
            DdlCapabilityGuard.EnsureAlterColumnCommentSupported(new PostgreSqlDialect());
            DdlCapabilityGuard.EnsureAlterColumnCommentSupported(new OracleDialect());

            WaahDBL.NotSupportedException mySql = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlCapabilityGuard.EnsureAlterColumnCommentSupported(new MySqlDialect()); });
            Assert.Equal("DDL.COMMENT", mySql.Feature);
            Assert.Contains("MODIFY COLUMN", mySql.Message);

            // 顺序保证：SQLite 先被 SupportsDdlComments 拦住，报文不能提 MODIFY（它没有那语法）。
            WaahDBL.NotSupportedException sqlite = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlCapabilityGuard.EnsureAlterColumnCommentSupported(new SqliteDialect()); });
            Assert.Equal("DDL.COMMENT", sqlite.Feature);
            Assert.Contains("SupportsDdlComments", sqlite.Message);
            Assert.DoesNotContain("MODIFY COLUMN", sqlite.Message);
        }

        // ───────────────── 事后增删约束的门禁（D372） ─────────────────

        [Fact]
        public void 事后增删约束_四家放行_SQLite拒绝_未声明能力位时拒绝()
        {
            DdlCapabilityGuard.EnsureConstraintsAlterable(new SqlServerDialect(), "加主键");
            DdlCapabilityGuard.EnsureConstraintsAlterable(new PostgreSqlDialect(), "加主键");
            DdlCapabilityGuard.EnsureConstraintsAlterable(new MySqlDialect(), "加主键");
            DdlCapabilityGuard.EnsureConstraintsAlterable(new OracleDialect(), "加主键");

            WaahDBL.NotSupportedException sqlite = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlCapabilityGuard.EnsureConstraintsAlterable(new SqliteDialect(), "加主键"); });
            Assert.Equal("DDL.CONSTRAINT", sqlite.Feature);
            Assert.Contains("增删表级约束", sqlite.Message);

            // fail-closed：第三方 provider 不写 AltersConstraints 时默认 false ⇒ 构建期拒绝。
            WaahDBL.NotSupportedException bare = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlCapabilityGuard.EnsureConstraintsAlterable(new BareDialect(), "删主键"); });
            Assert.Equal("DDL.CONSTRAINT", bare.Feature);
            Assert.Contains("AltersConstraints", bare.Message);
        }

        /// <summary>
        /// 只满足 <see cref="IDialect"/> 的最小方言：能力位保持默认（全 false），
        /// 用来验证门禁是 fail-closed 而不是「没写就当真」。
        /// </summary>
        private sealed class BareDialect : IDialect
        {
            private readonly DialectCapabilities _capabilities = new DialectCapabilities();

            public string Name { get { return "Bare"; } }

            public DialectCapabilities Capabilities { get { return _capabilities; } }

            public string ParameterPrefix { get { return "@"; } }

            public int MaxInParameterCount { get { return 0; } }

            public string QuoteIdentifier(string name) { return "\"" + name + "\""; }

            public string SelectPagination(int take) { return " LIMIT " + take; }

            public string SelectPagination(int skip, int take) { return " LIMIT " + take + " OFFSET " + skip; }

            public string LikeEscapeClause(char escapeChar) { return " ESCAPE '" + escapeChar + "'"; }
        }

        private static DdlColumn Column(string name)
        {
            DdlColumn column = new DdlColumn();
            column.Name = name;
            column.ClrType = typeof(int);
            return column;
        }
    }
}
