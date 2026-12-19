using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 批量 Update/Delete 的 L3（临时表 + JOIN/MERGE）跨方言渲染（V75）。
    /// <para>
    /// 直接驱动各方言的 <see cref="IUpdateDeleteBulkDialect"/> 钩子，断言其「建表 / 落目标 SQL」的
    /// 方言形态 —— 核心层只做编排，SQL 形态归 provider，故这里的金样是「各方言各自最自然的写法」。
    /// </para>
    /// </summary>
    public class UpdateDeleteBulkRenderingTests
    {
        private static readonly ColumnInfo IdCol = Column("Id");
        private static readonly ColumnInfo LotNoCol = Column("LotNo");

        private static ColumnInfo Column(string propertyName)
        {
            return MetadataCache.Get(typeof(TinyProbe)).FindColumn(propertyName);
        }

        private static IList<ColumnInfo> Keys()
        {
            return new List<ColumnInfo> { IdCol };
        }

        private static IList<ColumnInfo> SetColumns()
        {
            return new List<ColumnInfo> { LotNoCol };
        }

        // ───────────────────────── 建临时表 DDL ─────────────────────────

        [Fact]
        public void SqlServer_建临时表_显式窄表()
        {
            IUpdateDeleteBulkDialect d = new SqlServerDialect();
            Assert.Equal(
                "CREATE TABLE [#t] ([Id] int, [lot_no] nvarchar(50))",
                d.RenderCreateStagingTable("#t", new List<ColumnInfo> { IdCol, LotNoCol }));
        }

        [Fact]
        public void PostgreSql_建临时表_显式窄表()
        {
            IUpdateDeleteBulkDialect d = new PostgreSqlDialect();
            Assert.Equal(
                "CREATE TEMP TABLE \"t\" (\"Id\" integer, \"lot_no\" varchar(50)) ON COMMIT DROP",
                d.RenderCreateStagingTable("t", new List<ColumnInfo> { IdCol, LotNoCol }));
        }

        [Fact]
        public void MySql_建临时表_显式窄表_限库()
        {
            IUpdateDeleteBulkDialect d = new MySqlDialect();
            Assert.Equal(
                "CREATE TEMPORARY TABLE `dbo`.`t` (`Id` int, `lot_no` varchar(50))",
                d.RenderCreateStagingTable("dbo.t", new List<ColumnInfo> { IdCol, LotNoCol }));
        }

        [Fact]
        public void Oracle_建临时表_显式窄表()
        {
            IUpdateDeleteBulkDialect d = new OracleDialect();
            Assert.Equal(
                "CREATE GLOBAL TEMPORARY TABLE \"t\" (\"Id\" NUMBER(10), \"lot_no\" VARCHAR2(50)) ON COMMIT PRESERVE ROWS",
                d.RenderCreateStagingTable("t", new List<ColumnInfo> { IdCol, LotNoCol }));
        }

        // ───────────────────────── UPDATE 落目标 SQL ─────────────────────────

        [Fact]
        public void SqlServer_Update_渲染UPDATE_FROM()
        {
            IUpdateDeleteBulkDialect d = new SqlServerDialect();
            RenderedSql r = d.RenderUpdateFromStaging("dbo", "tiny", "#t", Keys(), SetColumns());
            Assert.Equal(
                "UPDATE [dbo].[tiny] SET [lot_no] = [s].[lot_no]"
                + " FROM [#t] AS [s] WHERE [dbo].[tiny].[Id] = [s].[Id]",
                r.Sql);
            Assert.Empty(r.Parameters);
        }

        [Fact]
        public void PostgreSql_Update_渲染UPDATE_FROM()
        {
            IUpdateDeleteBulkDialect d = new PostgreSqlDialect();
            RenderedSql r = d.RenderUpdateFromStaging("dbo", "tiny", "t", Keys(), SetColumns());
            Assert.Equal(
                "UPDATE \"dbo\".\"tiny\" AS \"t\" SET \"lot_no\" = \"s\".\"lot_no\""
                + " FROM \"t\" AS \"s\" WHERE \"t\".\"Id\" = \"s\".\"Id\"",
                r.Sql);
            Assert.Empty(r.Parameters);
        }

        [Fact]
        public void MySql_Update_渲染UPDATE_JOIN()
        {
            IUpdateDeleteBulkDialect d = new MySqlDialect();
            RenderedSql r = d.RenderUpdateFromStaging("dbo", "tiny", "t", Keys(), SetColumns());
            Assert.Equal(
                "UPDATE `dbo`.`tiny` AS `t` INNER JOIN `t` AS `s` ON `t`.`Id` = `s`.`Id`"
                + " SET `t`.`lot_no` = `s`.`lot_no`",
                r.Sql);
            Assert.Empty(r.Parameters);
        }

        [Fact]
        public void Oracle_Update_渲染MERGE()
        {
            IUpdateDeleteBulkDialect d = new OracleDialect();
            RenderedSql r = d.RenderUpdateFromStaging("dbo", "tiny", "t", Keys(), SetColumns());
            Assert.Equal(
                "MERGE INTO \"dbo\".\"tiny\" \"t\" USING \"t\" \"s\" ON (\"t\".\"Id\" = \"s\".\"Id\")"
                + " WHEN MATCHED THEN UPDATE SET \"t\".\"lot_no\" = \"s\".\"lot_no\"",
                r.Sql);
            Assert.Empty(r.Parameters);
        }

        // ───────────────────────── DELETE 落目标 SQL ─────────────────────────

        [Fact]
        public void SqlServer_Delete_渲染DELETE_FROM_JOIN()
        {
            IUpdateDeleteBulkDialect d = new SqlServerDialect();
            RenderedSql r = d.RenderDeleteFromStaging("dbo", "tiny", "#t", Keys());
            Assert.Equal(
                "DELETE [t] FROM [dbo].[tiny] AS [t] INNER JOIN [#t] AS [s] ON [t].[Id] = [s].[Id]",
                r.Sql);
            Assert.Empty(r.Parameters);
        }

        [Fact]
        public void PostgreSql_Delete_渲染DELETE_USING()
        {
            IUpdateDeleteBulkDialect d = new PostgreSqlDialect();
            RenderedSql r = d.RenderDeleteFromStaging("dbo", "tiny", "t", Keys());
            Assert.Equal(
                "DELETE FROM \"dbo\".\"tiny\" AS \"t\" USING \"t\" AS \"s\" WHERE \"t\".\"Id\" = \"s\".\"Id\"",
                r.Sql);
            Assert.Empty(r.Parameters);
        }

        [Fact]
        public void MySql_Delete_渲染子查询IN()
        {
            IUpdateDeleteBulkDialect d = new MySqlDialect();
            RenderedSql r = d.RenderDeleteFromStaging("dbo", "tiny", "t", Keys());
            Assert.Equal(
                "DELETE FROM `dbo`.`tiny` WHERE `Id` IN (SELECT `Id` FROM `t`)",
                r.Sql);
            Assert.Empty(r.Parameters);
        }

        [Fact]
        public void Oracle_Delete_渲染子查询IN()
        {
            IUpdateDeleteBulkDialect d = new OracleDialect();
            RenderedSql r = d.RenderDeleteFromStaging("dbo", "tiny", "t", Keys());
            Assert.Equal(
                "DELETE FROM \"dbo\".\"tiny\" WHERE \"Id\" IN (SELECT \"Id\" FROM \"t\")",
                r.Sql);
            Assert.Empty(r.Parameters);
        }

        // ───────────────────────── 隐式提交标志 ─────────────────────────

        [Fact]
        public void 隐式提交标志_仅Oracle为true()
        {
            Assert.False(((IUpdateDeleteBulkDialect)new SqlServerDialect()).StagingDdlImplicitCommit);
            Assert.False(((IUpdateDeleteBulkDialect)new PostgreSqlDialect()).StagingDdlImplicitCommit);
            Assert.False(((IUpdateDeleteBulkDialect)new MySqlDialect()).StagingDdlImplicitCommit);
            Assert.True(((IUpdateDeleteBulkDialect)new OracleDialect()).StagingDdlImplicitCommit);
        }

        // ───────────────── 删 staging 表：必须幂等（#140） ─────────────────

        /// <summary>
        /// <b>四家删 staging 表的语句必须幂等</b>（#140）。
        /// <para>
        /// 删除在 <c>finally</c> 里执行；建表失败 / 事务回滚都会让表不存在。
        /// 此时若语句是裸 <c>DROP TABLE</c>，会抛「表不存在」，<b>盖住真正的失败原因</b> ——
        /// 用户看到「删临时表失败」，而错因（例如建表那步就挂了）完全丢失。
        /// </para>
        /// <para>
        /// ★ <b>SQL Server 曾经就是那个例外</b>：<c>IUpsertBulkDialect</c> 上的同名方法早已幂等，
        /// 但 <c>IUpdateDeleteBulkDialect</c> 上的还是裸 <c>DROP TABLE</c>；
        /// 另外三家（PG / MySQL 用 <c>IF EXISTS</c>、Oracle 先查 <c>user_tables</c>）一直是对的。
        /// 这条断言锁住「四家口径一致」，防止再有人漏一边。
        /// </para>
        /// </summary>
        [Fact]
        public void 删staging表_四家都幂等()
        {
            Assert.Contains("IF OBJECT_ID", ((IUpdateDeleteBulkDialect)new SqlServerDialect()).RenderDropStagingTable("#t"));
            Assert.Contains("IF EXISTS", ((IUpdateDeleteBulkDialect)new PostgreSqlDialect()).RenderDropStagingTable("t"));
            Assert.Contains("IF EXISTS", ((IUpdateDeleteBulkDialect)new MySqlDialect()).RenderDropStagingTable("t"));
            // Oracle 没有 DROP TABLE IF EXISTS，用「先查 user_tables 再删」达到同样的幂等。
            Assert.Contains("user_tables", ((IUpdateDeleteBulkDialect)new OracleDialect()).RenderDropStagingTable("t"));
        }

    }
}
