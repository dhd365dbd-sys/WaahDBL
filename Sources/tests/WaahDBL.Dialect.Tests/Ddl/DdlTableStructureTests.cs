using System;
using System.Collections.Generic;
using System.Linq;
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
    /// 表结构变更族（D386）的方言黄金文本：加列位置 / 级联删列 / USING 改类型 /
    /// 事后增删自增 / CTAS / CREATE TABLE … LIKE / SET UNUSED。
    /// <para>
    /// <b>每条断言背后都有一条真库事实</b>（2026-12-12 五引擎探针），最容易写错的几条：
    /// </para>
    /// <list type="bullet">
    /// <item>加列位置<b>只有 MySQL</b>；<b>SQLite 会静默忽略 AFTER/FIRST</b>（语句成功、列排在末尾）。</item>
    /// <item>普通 <c>DROP COLUMN</c> 在 PG / MySQL / Oracle <b>已经连带删索引</b>，
    /// 在 SS / SQLite <b>直接报错</b> —— "不级联"不是同一个意思。</item>
    /// <item>PG 的 <c>USING</c> <b>不是可选装饰</b>：<c>varchar → int</c> 不带它报 42804。</item>
    /// <item>Oracle <b>不能</b>给已有列加标识列（ORA-30673），但<b>能</b> DROP IDENTITY。</item>
    /// <item>CTAS 在 SQL Server 只能 <c>SELECT … INTO</c>，所以这里包了派生表。</item>
    /// <item>LIKE 只有 PG / MySQL 能拿到"完整结构"（含索引），其余三家只拿得到列。</item>
    /// </list>
    /// </summary>
    public class DdlTableStructureTests
    {
        // ───────────────── 加列位置 ─────────────────

        /// <summary>
        /// 加列位置只有 MySQL 兑现；其余四家一律构建期抛（SQLite 尤其重要：它会静默忽略）。
        /// </summary>
        [Fact]
        public void 加列位置_只有MySQL兑现_其余四家构建期拒绝()
        {
            DdlColumn after = new DdlColumn { Name = "c", DbType = "INT", AfterColumn = "a" };
            Assert.Equal(
                "ALTER TABLE `s`.`t` ADD COLUMN `c` INT NULL AFTER `a`",
                new MySqlDialect().RenderAddColumn("s", "t", after)[0]);

            DdlColumn first = new DdlColumn { Name = "c", DbType = "INT", First = true };
            Assert.Equal(
                "ALTER TABLE `s`.`t` ADD COLUMN `c` INT NULL FIRST",
                new MySqlDialect().RenderAddColumn("s", "t", first)[0]);

            foreach (IDdlDialect dialect in Others().Where(d => ((IDialect)d).Name != "MySql"))
            {
                DdlColumn copy = new DdlColumn { Name = "c", DbType = "INT", AfterColumn = "a" };
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderAddColumn("s", "t", copy); });
                Assert.Equal("DDL.COLUMN POSITION", ex.Feature);
            }

            // SQLite 的理由必须写明「它会接受但丢弃」—— 这是它与其他三家语法错的本质区别。
            WaahDBL.NotSupportedException sqlite = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    new SqliteDialect().RenderAddColumn("s", "t",
                        new DdlColumn { Name = "c", DbType = "INT", First = true });
                });
            Assert.Contains("不报错", sqlite.Message);
        }

        /// <summary>First 与 AfterColumn 互斥；AfterColumn 不能是自己、不能带引用符。</summary>
        [Fact]
        public void 加列位置_互斥与自引用_构建期拒绝()
        {
            DdlColumn both = new DdlColumn { Name = "c", DbType = "INT", First = true, AfterColumn = "a" };
            Assert.Contains("互斥", Assert.Throws<ArgumentException>(
                delegate { DdlDefinitionGuard.ValidateColumnPosition(both); }).Message);

            DdlColumn self = new DdlColumn { Name = "c", DbType = "INT", AfterColumn = "c" };
            Assert.Contains("指向它自己", Assert.Throws<ArgumentException>(
                delegate { DdlDefinitionGuard.ValidateColumnPosition(self); }).Message);

            DdlColumn quoted = new DdlColumn { Name = "c", DbType = "INT", AfterColumn = "[a]" };
            Assert.Contains("不是合法标识符", Assert.Throws<ArgumentException>(
                delegate { DdlDefinitionGuard.ValidateColumnPosition(quoted); }).Message);
        }

        /// <summary>建表（顺序即声明顺序）与改列（没有位置）都不接受位置。</summary>
        [Fact]
        public void 加列位置_建表与改列不接受()
        {
            DdlColumn column = new DdlColumn { Name = "c", DbType = "INT", AfterColumn = "a" };

            Assert.Equal("DDL.COLUMN POSITION", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlDefinitionGuard.RejectColumnPosition(column, "建表"); }).Feature);
            Assert.Equal("DDL.COLUMN POSITION", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlDefinitionGuard.RejectColumnPosition(column, "改列"); }).Feature);
        }

        // ───────────────── 级联删列 ─────────────────

        /// <summary>
        /// cascade = false 五家都是普通 <c>DROP COLUMN</c>；true 只有 PG（CASCADE）与
        /// Oracle（CASCADE CONSTRAINTS）兑现，其余三家抛。
        /// </summary>
        [Fact]
        public void 删列级联_两家兑现三家拒绝()
        {
            Assert.Equal("ALTER TABLE \"s\".\"t\" DROP COLUMN \"x\"",
                new PostgreSqlDialect().RenderDropColumn("s", "t", "x", false));
            Assert.Equal("ALTER TABLE \"s\".\"t\" DROP COLUMN \"x\" CASCADE",
                new PostgreSqlDialect().RenderDropColumn("s", "t", "x", true));

            Assert.Equal("ALTER TABLE \"s\".\"t\" DROP COLUMN \"x\"",
                new OracleDialect().RenderDropColumn("s", "t", "x", false));
            Assert.Equal("ALTER TABLE \"s\".\"t\" DROP COLUMN \"x\" CASCADE CONSTRAINTS",
                new OracleDialect().RenderDropColumn("s", "t", "x", true));

            Assert.Equal("ALTER TABLE [s].[t] DROP COLUMN [x]",
                new SqlServerDialect().RenderDropColumn("s", "t", "x", false));
            Assert.Equal("ALTER TABLE `s`.`t` DROP COLUMN `x`",
                new MySqlDialect().RenderDropColumn("s", "t", "x", false));
            Assert.Equal("ALTER TABLE \"s\".\"t\" DROP COLUMN \"x\"",
                new SqliteDialect().RenderDropColumn("s", "t", "x", false));

            foreach (IDdlDialect dialect in Others().Where(d => ((IDialect)d).Name != "PostgreSql" && ((IDialect)d).Name != "Oracle"))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderDropColumn("s", "t", "x", true); });
                Assert.Equal("DDL.DROP COLUMN", ex.Feature);
            }
        }

        // ───────────────── USING 改类型 ─────────────────

        /// <summary>
        /// PG 的 <c>USING</c>：给了才写，不给就不写；其余四家给了就抛（静默丢掉等于换一种语义改数据）。
        /// </summary>
        [Fact]
        public void 改类型转换表达式_只有PG兑现()
        {
            DdlColumn withUsing = Narrow("c", "int");
            withUsing.ConvertUsing = "c::int";

            IList<string> statements = new PostgreSqlDialect().RenderAlterColumn("s", "t", withUsing);
            Assert.Equal("ALTER TABLE \"s\".\"t\" ALTER COLUMN \"c\" TYPE int USING c::int", statements[0]);
            Assert.Equal("ALTER TABLE \"s\".\"t\" ALTER COLUMN \"c\" SET NOT NULL", statements[1]);

            DdlColumn without = Narrow("c", "int");
            Assert.Equal("ALTER TABLE \"s\".\"t\" ALTER COLUMN \"c\" TYPE int",
                new PostgreSqlDialect().RenderAlterColumn("s", "t", without)[0]);

            // MySQL / SS / Oracle：有 ALTER COLUMN，但没有写转换表达式的位置。
            foreach (IDdlDialect dialect in new IDdlDialect[]
            {
                new SqlServerDialect(), new MySqlDialect(), new OracleDialect()
            })
            {
                DdlColumn copy = Narrow("c", "int");
                copy.ConvertUsing = "c::int";
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderAlterColumn("s", "t", copy); });
                Assert.Equal("DDL.COLUMN USING", ex.Feature);
            }

            // SQLite 连 ALTER COLUMN 都没有：拦住它的是更早的能力位，不是 USING 这一格。
            DdlColumn sqliteColumn = Narrow("c", "int");
            sqliteColumn.ConvertUsing = "c::int";
            Assert.Equal("DDL.ALTER COLUMN", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderAlterColumn("s", "t", sqliteColumn); }).Feature);

            // 建表 / 加列上没有「从旧类型转过来」这回事。
            DdlColumn forCreate = new DdlColumn { Name = "c", DbType = "int", ConvertUsing = "c::int" };
            Assert.Equal("DDL.UNSUPPORTED", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlDefinitionGuard.RejectConvertUsing(forCreate, "建表"); }).Feature);

            DdlColumn blank = Narrow("c", "int");
            blank.ConvertUsing = "   ";
            Assert.Contains("空白", Assert.Throws<ArgumentException>(
                delegate { DdlDefinitionGuard.ValidateConvertUsing(blank); }).Message);
        }

        // ───────────────── 事后增删自增 ─────────────────

        /// <summary>
        /// PG 能加能删；Oracle 只能删（加报 ORA-30673）；MySQL / SS / SQLite 两个方向都抛。
        /// </summary>
        [Fact]
        public void 事后自增_PG加_Oracle只删_其余拒绝()
        {
            PostgreSqlDialect postgre = new PostgreSqlDialect();
            Assert.Equal(
                "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"id\" ADD GENERATED BY DEFAULT AS IDENTITY"
                + " (START WITH 5 INCREMENT BY 2)",
                postgre.RenderAddIdentity("s", "t", "id", 5, 2));
            Assert.Equal(
                "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"id\" ADD GENERATED BY DEFAULT AS IDENTITY",
                postgre.RenderAddIdentity("s", "t", "id", null, null));
            Assert.Equal(
                "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"id\" ADD GENERATED BY DEFAULT AS IDENTITY"
                + " (START WITH 7)",
                postgre.RenderAddIdentity("s", "t", "id", 7, null));
            Assert.Equal(
                "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"id\" DROP IDENTITY",
                postgre.RenderDropIdentity("s", "t", "id"));

            OracleDialect oracle = new OracleDialect();
            Assert.Equal("ALTER TABLE \"s\".\"t\" MODIFY (\"id\" DROP IDENTITY)",
                oracle.RenderDropIdentity("s", "t", "id"));
            WaahDBL.NotSupportedException add = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { oracle.RenderAddIdentity("s", "t", "id", null, null); });
            Assert.Equal("DDL.IDENTITY", add.Feature);
            Assert.Contains("ORA-30673", add.Message);

            // MySQL（要重述完整列定义）/ SS（无语法）/ SQLite（无 ALTER COLUMN）两个方向都抛。
            foreach (IDdlDialect dialect in new IDdlDialect[]
            {
                new SqlServerDialect(), new MySqlDialect(), new SqliteDialect()
            })
            {
                Assert.Equal("DDL.IDENTITY", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderAddIdentity("s", "t", "id", null, null); }).Feature);
                Assert.Equal("DDL.IDENTITY", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderDropIdentity("s", "t", "id"); }).Feature);
            }
        }

        // ───────────────── CTAS ─────────────────

        /// <summary>四家 <c>CREATE TABLE … AS SELECT</c>，SQL Server 是派生表包裹的 <c>SELECT … INTO</c>。</summary>
        [Fact]
        public void CTAS_五家黄金文本()
        {
            const string select = "SELECT 1 AS n";

            Assert.Equal(
                "SELECT * INTO [s].[t] FROM (" + select + ") AS [__waahdbl_ctas]",
                new SqlServerDialect().RenderCreateTableAs("s", "t", select, false));
            Assert.Equal(
                "CREATE TABLE \"s\".\"t\" AS " + select,
                new PostgreSqlDialect().RenderCreateTableAs("s", "t", select, false));
            Assert.Equal(
                "CREATE TABLE `s`.`t` AS " + select,
                new MySqlDialect().RenderCreateTableAs("s", "t", select, false));
            Assert.Equal(
                "CREATE TABLE \"s\".\"t\" AS " + select,
                new OracleDialect().RenderCreateTableAs("s", "t", select, false));
            Assert.Equal(
                "CREATE TABLE \"s\".\"t\" AS " + select,
                new SqliteDialect().RenderCreateTableAs("s", "t", select, false));

            // 幂等：PG / MySQL / SQLite 原生支持。
            Assert.Equal("CREATE TABLE IF NOT EXISTS \"s\".\"t\" AS " + select,
                new PostgreSqlDialect().RenderCreateTableAs("s", "t", select, true));
            Assert.Equal("CREATE TABLE IF NOT EXISTS `s`.`t` AS " + select,
                new MySqlDialect().RenderCreateTableAs("s", "t", select, true));
            Assert.Equal("CREATE TABLE IF NOT EXISTS \"s\".\"t\" AS " + select,
                new SqliteDialect().RenderCreateTableAs("s", "t", select, true));

            // Oracle / SQL Server 没有该写法（真库 ORA-00922 / SELECT INTO 本身要求表不存在）。
            Assert.Equal("DDL.CREATE TABLE AS", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderCreateTableAs("s", "t", select, true); }).Feature);
            Assert.Equal("DDL.CREATE TABLE AS", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqlServerDialect().RenderCreateTableAs("s", "t", select, true); }).Feature);
        }

        /// <summary>
        /// SQL Server 的派生表包裹有自己的限制：SELECT <b>不能以 WITH 开头</b>
        /// （CTE 必须在整条语句最前，派生表里放不下）。
        /// </summary>
        [Fact]
        public void CTAS_SQLServer拒绝WITH开头()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    new SqlServerDialect().RenderCreateTableAs(
                        "s", "t", "WITH x AS (SELECT 1 AS n) SELECT n FROM x", false);
                });
            Assert.Equal("DDL.CREATE TABLE AS", ex.Feature);
            Assert.Contains("派生表", ex.Message);

            // 不以 WITH 开头的普通 SELECT 照常。
            Assert.Contains("SELECT * INTO [s].[t]",
                new SqlServerDialect().RenderCreateTableAs("s", "t", "SELECT 1 AS n", false));
        }

        /// <summary>
        /// SELECT 文本只接受单条：去掉结尾分号（Oracle 不接受）、拒绝空、拒绝文本里还有分号。
        /// </summary>
        [Fact]
        public void CTAS_SELECT文本校验()
        {
            Assert.Equal("SELECT 1", DdlDefinitionGuard.ValidateSelectSql("  SELECT 1 ;  "));
            Assert.Equal("SELECT 1", DdlDefinitionGuard.ValidateSelectSql("SELECT 1;;"));

            Assert.Contains("不能为空", Assert.Throws<ArgumentException>(
                delegate { DdlDefinitionGuard.ValidateSelectSql(" ; "); }).Message);

            Assert.Contains("单条语句", Assert.Throws<ArgumentException>(
                delegate { DdlDefinitionGuard.ValidateSelectSql("SELECT 1; DROP TABLE t"); }).Message);
        }

        // ───────────────── CREATE TABLE … LIKE ─────────────────

        /// <summary>完整结构复制只有 PG（INCLUDING ALL）与 MySQL 兑现；其余三家抛并指明替代。</summary>
        [Fact]
        public void LIKE_只有PG与MySQL()
        {
            Assert.Equal(
                "CREATE TABLE \"s\".\"t\" (LIKE \"s\".\"src\" INCLUDING ALL)",
                new PostgreSqlDialect().RenderCreateTableLike("s", "t", "s", "src"));
            Assert.Equal(
                "CREATE TABLE `s`.`t` LIKE `s`.`src`",
                new MySqlDialect().RenderCreateTableLike("s", "t", "s", "src"));

            // SS / Oracle / SQLite 只能拿到列，拿不到索引与默认值 ⇒ 一律抛（不降级）。
            foreach (IDdlDialect dialect in new IDdlDialect[]
            {
                new SqlServerDialect(), new OracleDialect(), new SqliteDialect()
            })
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderCreateTableLike("s", "t", "s", "src"); });
                Assert.Equal("DDL.LIKE", ex.Feature);
            }
        }

        // ───────────────── SET UNUSED ─────────────────

        /// <summary>SET UNUSED 是 Oracle 专用（其余四家只有 DROP COLUMN，没有中间态）。</summary>
        [Fact]
        public void SET_UNUSED_只有Oracle()
        {
            Assert.Equal("ALTER TABLE \"s\".\"t\" SET UNUSED (\"x\")",
                new OracleDialect().RenderSetColumnUnused("s", "t", "x"));

            foreach (IDdlDialect dialect in Others().Where(d => ((IDialect)d).Name != "Oracle"))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { dialect.RenderSetColumnUnused("s", "t", "x"); });
                Assert.Equal("DDL.UNUSED", ex.Feature);
            }
        }

        // ───────────────── 工具 ─────────────────

        private static DdlColumn Narrow(string name, string dbType)
        {
            DdlColumn column = new DdlColumn();
            column.Name = name;
            column.DbType = dbType;
            column.IsNullable = false;
            return column;
        }

        private static IEnumerable<IDdlDialect> Others()
        {
            return new IDdlDialect[]
            {
                new SqlServerDialect(),
                new PostgreSqlDialect(),
                new MySqlDialect(),
                new OracleDialect(),
                new SqliteDialect()
            };
        }
    }
}
