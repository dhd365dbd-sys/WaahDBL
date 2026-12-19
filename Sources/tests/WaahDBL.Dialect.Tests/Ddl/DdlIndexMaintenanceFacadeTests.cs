using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// 索引重建 / 索引注释的<b>门面层</b>判据（D383）。
    /// <para>
    /// <b>为什么另开一个文件</b>：<see cref="DdlIndexMaintenanceTests"/> 直连方言渲染器，
    /// 而「索引名不能为空」「表名不能为空」在 <c>DdlStatementBuilder</c> 里 ——
    /// 那是<b>执行门面与脚本门面、同步与异步共用</b>的一层，只测渲染器走不到。
    /// </para>
    /// <para>
    /// 这里一律走 <c>db.Ddl.Script</c>：只生成文本、不连库，校验与 <c>db.Ddl</c> 完全同一份。
    /// </para>
    /// </summary>
    public class DdlIndexMaintenanceFacadeTests
    {
        /// <summary>
        /// 脚本门面与渲染器<b>必须同形</b>：脚本出口只是「加一层校验再转调」。
        /// <para>
        /// 这条咬的是「脚本门面自己拼了一份」：那种分支不会跟着渲染器一起改，
        /// 于是 <c>db.Ddl.RebuildIndex</c> 与 <c>db.Ddl.Script.RebuildIndex</c>
        /// 对同一个索引给出不同 SQL（P-01 的典型形态）。
        /// </para>
        /// </summary>
        [Fact]
        public void 重建索引_脚本门面与渲染器同形()
        {
            Assert.Equal("ALTER INDEX [ix] ON [dbo].[t] REBUILD",
                Script(0).RebuildIndex("t", "ix", "dbo")[0]);
            Assert.Equal("REINDEX INDEX \"s\".\"ix\"",
                Script(1).RebuildIndex("t", "ix", "s")[0]);
            Assert.Equal("ALTER INDEX \"ix\" REBUILD",
                Script(3).RebuildIndex("t", "ix")[0]);
            Assert.Equal("REINDEX \"ix\"",
                Script(4).RebuildIndex("t", "ix")[0]);
        }

        /// <summary>索引注释：脚本门面同形，SQLite 走能力位（<c>DDL.COMMENT</c>）。</summary>
        [Fact]
        public void 索引注释_脚本门面同形()
        {
            Assert.Contains("@level2type=N'INDEX'", Script(0).SetIndexComment("t", "ix", "说明", "dbo")[0]);
            Assert.Equal("COMMENT ON INDEX \"s\".\"ix\" IS '说明'",
                Script(1).SetIndexComment("t", "ix", "说明", "s")[0]);
            Assert.Equal("DDL.COMMENT", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Script(4).SetIndexComment("t", "ix", "说明"); }).Feature);
        }

        /// <summary>
        /// <b>空索引名必须在构建期拒</b>，且<b>五个方言一致拒</b>。
        /// <para>
        /// 若只在渲染器里判，MySQL 的渲染器是「无条件抛」—— 空名字会拿到
        /// 「MySQL 不支持重建索引」这种<b>误导性</b>报文：调用方会以为换个库就行，
        /// 实际是他漏传了名字。<c>RequireIndexName</c> 排在方言分派<b>之前</b>才不会被掩盖。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void 空索引名_五家一致构建期拒绝(int dialectIndex)
        {
            Assert.Equal("indexName", Assert.Throws<ArgumentException>(
                delegate { Script(dialectIndex).RebuildIndex("t", null); }).ParamName);
            Assert.Equal("indexName", Assert.Throws<ArgumentException>(
                delegate { Script(dialectIndex).RebuildIndex("t", string.Empty); }).ParamName);
            Assert.Equal("indexName", Assert.Throws<ArgumentException>(
                delegate { Script(dialectIndex).SetIndexComment("t", null, "说明"); }).ParamName);
        }

        /// <summary>
        /// 空表名也必须拒 —— 即使方言忽略表名。
        /// <para>
        /// <b>为什么统一判</b>：SQL Server 的 <c>ON &lt;表&gt;</c> 是必填的，空表名渲染出
        /// <c>ON  REBUILD</c>（数据库报语法错误，报文指不出缺表名）。若只在 SQL Server 判，
        /// 「同一段代码换个方言就从能跑变构建期抛」—— 那种不一致比任何一边都难排查。
        /// </para>
        /// </summary>
        [Fact]
        public void 空表名_构建期拒绝()
        {
            Assert.Equal("table", Assert.Throws<ArgumentException>(
                delegate { Script(0).RebuildIndex(null, "ix"); }).ParamName);
            Assert.Equal("table", Assert.Throws<ArgumentException>(
                delegate { Script(1).SetIndexComment(string.Empty, "ix", "说明"); }).ParamName);
        }

        /// <summary>
        /// 实体重载与裸表名重载必须产出同一份文本 —— 两条入口只差「表名 / schema 从哪来」。
        /// </summary>
        [Fact]
        public void 重建索引_实体重载与裸表名重载同形()
        {
            using (WaahDBLContext db = CreateContext(1))
            {
                IList<string> byEntity = db.Ddl.Script.RebuildIndex<MaintenanceIndexEntity>("ix");
                string byName = db.Ddl.Script.RebuildIndex("maintenance_index_entity", "ix")[0];
                Assert.Equal(byName, byEntity[0]);
                Assert.Equal("REINDEX INDEX \"ix\"", byName);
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

        [Table("maintenance_index_entity")]
        private class MaintenanceIndexEntity
        {
            [Column(IsPrimary = true)]
            public int Id { get; set; }
        }
    }
}
