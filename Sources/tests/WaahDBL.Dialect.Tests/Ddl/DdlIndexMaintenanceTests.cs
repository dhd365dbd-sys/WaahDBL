using System;
using WaahDBL.Ddl;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// <b>D383：索引重建 / 索引注释 / 索引方法 / 聚簇控制</b>。
    /// <para>
    /// 四项能力的方言分布极不均匀（方法只有 PostgreSQL、聚簇只有 SQL Server、
    /// 注释只有 PostgreSQL + SQL Server、重建四家），所以每条用例都写成
    /// 「支持的给黄金文本 + 不支持的必须抛」两半 —— 只测支持侧会让「静默忽略」
    /// 永远绿（渲染器把属性吃掉，语句照样合法）。
    /// </para>
    /// <para>
    /// 列序与能力矩阵一致：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite。
    /// </para>
    /// </summary>
    public class DdlIndexMaintenanceTests
    {
        // ───────────────────── 重建索引 ─────────────────────

        /// <summary>
        /// 重建索引：四家四种定位方式，MySQL 构建期拒绝。
        /// <para>
        /// <b>每一家的差异都在「怎么定位索引」上</b>，不在关键字上：
        /// SQL Server 要 <c>ON &lt;表&gt;</c>、PostgreSQL 要 schema 全限定、
        /// Oracle <b>不能</b>带 <c>ON</c>、SQLite <b>不能</b>带 <c>INDEX</c>。
        /// 这些位置错了全是语法错误，真库报文指不出缺了什么 —— 只能靠文本断言。
        /// </para>
        /// </summary>
        [Fact]
        public void 重建索引_四家黄金文本_MySQL构建期拒绝()
        {
            Assert.Equal("ALTER INDEX [ix] ON [dbo].[t] REBUILD",
                new SqlServerDialect().RenderRebuildIndex("dbo", "t", "ix"));
            Assert.Equal("REINDEX INDEX \"s\".\"ix\"",
                new PostgreSqlDialect().RenderRebuildIndex("s", "t", "ix"));

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderRebuildIndex(null, "t", "ix"); });
            Assert.Equal("DDL.INDEX", ex.Feature);

            Assert.Equal("ALTER INDEX \"ix\" REBUILD",
                new OracleDialect().RenderRebuildIndex(null, "t", "ix"));
            Assert.Equal("REINDEX \"ix\"",
                new SqliteDialect().RenderRebuildIndex(null, "t", "ix"));
        }

        /// <summary>
        /// PostgreSQL 与 Oracle 在「没给 schema」时退回裸名；SQL Server 仍然带 <c>ON &lt;表&gt;</c>。
        /// <para>
        /// 这条咬的是「全限定三元判断写反」：把 <c>IsNullOrEmpty</c> 写成
        /// <c>!IsNullOrEmpty</c> 时，给了 schema 反而丢、没给反而拼出 <c>".":"ix"</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 重建索引_无schema时的裸名形态()
        {
            Assert.Equal("REINDEX INDEX \"ix\"",
                new PostgreSqlDialect().RenderRebuildIndex(null, "t", "ix"));
            Assert.Equal("ALTER INDEX \"ix\" REBUILD",
                new OracleDialect().RenderRebuildIndex(string.Empty, "t", "ix"));
            Assert.Equal("ALTER INDEX [ix] ON [t] REBUILD",
                new SqlServerDialect().RenderRebuildIndex(null, "t", "ix"));
        }

        // ───────────────────── 索引注释 ─────────────────────

        /// <summary>
        /// 索引注释：只有 PostgreSQL 与 SQL Server 兑现，其余三家构建期拒绝。
        /// <para>
        /// <b>Oracle 的那一格是清单的事实错误</b>（原标支持）：<c>COMMENT ON INDEX</c>
        /// 不是合法语句，真库报 <c>ORA-32594</c>。所以这里断言它抛，而不是渲染文本。
        /// </para>
        /// </summary>
        [Fact]
        public void 索引注释_两家黄金文本_其余三家构建期拒绝()
        {
            DdlIndex unused = null;
            Assert.Null(unused);

            // SQL Server：扩展属性，class = 7、minor_id 取该索引的 index_id。
            string ss = new SqlServerDialect().RenderSetIndexComment("dbo", "t", "ix", "说明");
            Assert.Contains("class = 7", ss);
            Assert.Contains("minor_id = (SELECT index_id FROM sys.indexes", ss);
            Assert.Contains("@level2type=N'INDEX', @level2name=N'ix'", ss);
            Assert.Contains("sp_updateextendedproperty", ss);
            Assert.Contains("ELSE EXEC sys.sp_addextendedproperty", ss);

            Assert.Equal("COMMENT ON INDEX \"s\".\"ix\" IS '说明'",
                new PostgreSqlDialect().RenderSetIndexComment("s", "t", "ix", "说明"));

            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderSetIndexComment(null, "t", "ix", "说明"); }).Feature);
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderSetIndexComment(null, "t", "ix", "说明"); }).Feature);
            Assert.Equal("DDL.COMMENT", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderSetIndexComment(null, "t", "ix", "说明"); }).Feature);
        }

        /// <summary>
        /// 清空注释：<c>null</c> 与空串走同一条「清除」路径。
        /// <para>
        /// PostgreSQL 写 <c>IS NULL</c>（不是 <c>IS ''</c>）—— 后者是「注释是空字符串」，
        /// 读回来仍有对象，与「没有注释」在 <c>obj_description</c> 里都返回 null，
        /// 但目录里会留一行，语义不同。
        /// </para>
        /// </summary>
        [Fact]
        public void 清空索引注释_PostgreSQL写IS_NULL_SQLServer设空串()
        {
            Assert.Equal("COMMENT ON INDEX \"s\".\"ix\" IS NULL",
                new PostgreSqlDialect().RenderSetIndexComment("s", "t", "ix", null));
            Assert.Equal("COMMENT ON INDEX \"s\".\"ix\" IS NULL",
                new PostgreSqlDialect().RenderSetIndexComment("s", "t", "ix", string.Empty));

            string ss = new SqlServerDialect().RenderSetIndexComment("dbo", "t", "ix", null);
            // 清除时不发 add（那会在不存在时报错），只保留 update 分支 + ELSE SELECT 1。
            Assert.DoesNotContain("sp_addextendedproperty", ss);
            Assert.Contains("ELSE SELECT 1", ss);
        }

        /// <summary>
        /// SQL Server 的索引注释<b>必须给 schema</b>：扩展属性靠 <c>schema.table</c> 定位。
        /// <para>
        /// 与表 / 列注释同一判据（本库不猜 <c>dbo</c>）：猜错 schema 会把注释挂到另一张表上，
        /// 而且不会报错 —— 那是静默挂错对象。
        /// </para>
        /// </summary>
        [Fact]
        public void 索引注释_SQLServer缺schema构建期拒绝()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqlServerDialect().RenderSetIndexComment(null, "t", "ix", "说明"); });
            Assert.Equal("DDL.COMMENT", ex.Feature);
            Assert.Contains("schema", ex.Message);
        }

        // ───────────────────── 索引方法 ─────────────────────

        /// <summary>
        /// 索引方法：只有 PostgreSQL 渲染 <c>USING</c>，其余四家构建期拒绝。
        /// <para>
        /// <b>MySQL 是最危险的那一格</b>：它的 <c>CREATE INDEX … USING HASH</c> 语法会被接受，
        /// 但 InnoDB 静默忽略（只支持 BTREE）—— 真库实测语句成功、索引建成、方法不是 HASH。
        /// 所以这里必须断言抛，若哪天有人「顺手支持一下」会在真库上骗过所有人。
        /// </para>
        /// </summary>
        [Fact]
        public void 索引方法_只有PostgreSQL兑现_其余四家构建期拒绝()
        {
            Assert.Equal("CREATE INDEX \"ix\" ON \"t\" USING gin (\"a\")",
                new PostgreSqlDialect().RenderCreateIndex(null, "t", MethodIndex()));

            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqlServerDialect().RenderCreateIndex(null, "t", MethodIndex()); }).Feature);
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderCreateIndex(null, "t", MethodIndex()); }).Feature);
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderCreateIndex(null, "t", MethodIndex()); }).Feature);
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderCreateIndex(null, "t", MethodIndex()); }).Feature);
        }

        /// <summary>
        /// <c>USING</c> 的位置在<b>表名之后、列清单之前</b>。
        /// <para>
        /// 放到列清单之后（<c>(a) USING gin</c>）是语法错误，而 <c>Assert.Contains("USING gin")</c>
        /// 照样通过 —— 所以这里断言完整文本。
        /// </para>
        /// </summary>
        [Fact]
        public void 索引方法_位置在表名之后列清单之前()
        {
            string sql = new PostgreSqlDialect().RenderCreateIndex("s", "t", MethodIndex());
            Assert.Equal("CREATE INDEX \"ix\" ON \"s\".\"t\" USING gin (\"a\")", sql);
            Assert.True(sql.IndexOf("USING gin", StringComparison.Ordinal)
                < sql.IndexOf("(\"a\")", StringComparison.Ordinal));
        }

        /// <summary>
        /// 方法名为空 / 空白 / 非法标识符时构建期拒绝。
        /// <para>
        /// <b>不做白名单</b>（扩展能注册 <c>hnsw</c> 之类），但必须保证它拼得进
        /// <c>USING &lt;方法&gt;</c> —— 否则得到的是数据库的语法错误，报文指不出是哪个索引。
        /// </para>
        /// </summary>
        [Fact]
        public void 索引方法_空白与非法标识符构建期拒绝()
        {
            DdlIndex blank = new DdlIndex { Name = "ix", Method = "   " };
            blank.Columns.Add(new DdlIndexColumn("a"));
            Assert.Throws<ArgumentException>(
                delegate { new PostgreSqlDialect().RenderCreateIndex(null, "t", blank); });

            DdlIndex injected = new DdlIndex { Name = "ix", Method = "gin) ; DROP TABLE t; --" };
            injected.Columns.Add(new DdlIndexColumn("a"));
            Assert.Throws<ArgumentException>(
                delegate { new PostgreSqlDialect().RenderCreateIndex(null, "t", injected); });

            // 扩展方法名（含下划线 / $ 前缀）是合法的，不能被形态校验误杀。
            DdlIndex extended = new DdlIndex { Name = "ix", Method = "pg_trgm_gin" };
            extended.Columns.Add(new DdlIndexColumn("a"));
            Assert.Contains("USING pg_trgm_gin",
                new PostgreSqlDialect().RenderCreateIndex(null, "t", extended));
        }

        // ───────────────────── 聚簇控制 ─────────────────────

        /// <summary>
        /// 聚簇控制：只有 SQL Server 渲染，其余四家构建期拒绝。
        /// <para>
        /// <c>Clustered</c> 是三态：<c>null</c> 不写（SS 默认非聚簇）、<c>true</c> 写
        /// <c>CLUSTERED</c>、<c>false</c> 显式写 <c>NONCLUSTERED</c>。
        /// 三者必须都能区分出来 —— 把 <c>bool?</c> 当 <c>bool</c> 用会让 <c>null</c> 变成
        /// <c>NONCLUSTERED</c>，语义没错但文本多了个字，且丢失了「我没指定」这个信息。
        /// </para>
        /// </summary>
        [Fact]
        public void 聚簇控制_只有SQLServer兑现_三态可区分()
        {
            Assert.Equal("CREATE CLUSTERED INDEX [ix] ON [t] ([a])",
                new SqlServerDialect().RenderCreateIndex(null, "t", ClusteredIndex(true)));
            Assert.Equal("CREATE NONCLUSTERED INDEX [ix] ON [t] ([a])",
                new SqlServerDialect().RenderCreateIndex(null, "t", ClusteredIndex(false)));
            Assert.Equal("CREATE INDEX [ix] ON [t] ([a])",
                new SqlServerDialect().RenderCreateIndex(null, "t", ClusteredIndex(null)));

            // 唯一 + 聚簇的位置：CREATE UNIQUE CLUSTERED INDEX —— UNIQUE 在前。
            DdlIndex unique = ClusteredIndex(true);
            unique.IsUnique = true;
            Assert.Equal("CREATE UNIQUE CLUSTERED INDEX [ix] ON [t] ([a])",
                new SqlServerDialect().RenderCreateIndex(null, "t", unique));

            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new PostgreSqlDialect().RenderCreateIndex(null, "t", ClusteredIndex(true)); }).Feature);
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderCreateIndex(null, "t", ClusteredIndex(true)); }).Feature);
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderCreateIndex(null, "t", ClusteredIndex(true)); }).Feature);
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderCreateIndex(null, "t", ClusteredIndex(true)); }).Feature);
        }

        /// <summary>
        /// MySQL 的<b>内联出口</b>（幂等建表里的 <c>KEY</c> 子句）也要拒绝聚簇 / 方法。
        /// <para>
        /// 这是 P-01 的那条线：独立 <c>CREATE INDEX</c> 拦住了、内联 <c>KEY</c> 没拦，
        /// 同一个 <see cref="DdlIndex"/> 走两个出口就一个抛一个静默丢。
        /// </para>
        /// </summary>
        [Fact]
        public void 聚簇与方法_MySQL内联建表出口同样拒绝()
        {
            DdlTable table = new DdlTable { Name = "t" };
            table.Columns.Add(new DdlColumn { Name = "a", DbType = "int" });
            table.Indexes.Add(ClusteredIndex(true));

            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderCreateTableIfNotExists(table); }).Feature);

            DdlTable withMethod = new DdlTable { Name = "t" };
            withMethod.Columns.Add(new DdlColumn { Name = "a", DbType = "int" });
            withMethod.Indexes.Add(MethodIndex());
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderCreateTableIfNotExists(withMethod); }).Feature);
        }

        // ───────────────────────── 夹具 ─────────────────────────

        private static DdlIndex MethodIndex()
        {
            DdlIndex index = new DdlIndex { Name = "ix", Method = "gin" };
            index.Columns.Add(new DdlIndexColumn("a"));
            return index;
        }

        private static DdlIndex ClusteredIndex(bool? clustered)
        {
            DdlIndex index = new DdlIndex { Name = "ix", Clustered = clustered };
            index.Columns.Add(new DdlIndexColumn("a"));
            return index;
        }
    }
}
