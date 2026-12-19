using System;
using System.Collections.Generic;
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
    /// <b>D389：外键的延迟检查属性（<see cref="DdlForeignKey.Deferral"/>）</b>。
    /// <para>
    /// 2026-12-16 真库探针（五引擎实跑）的事实落点：
    /// </para>
    /// <list type="bullet">
    /// <item><b>PostgreSQL / Oracle / SQLite</b> 支持 <c>DEFERRABLE INITIALLY DEFERRED</c> 与
    /// <c>DEFERRABLE INITIALLY IMMEDIATE</c>（建表与事后加外键都可）；SQLite <b>单写 <c>INITIALLY …</c> 是语法错</b>，
    /// 必须带 <c>DEFERRABLE</c> ⇒ 三家共用一份渲染文本；</item>
    /// <item><b>SQL Server / MySQL</b> 没有这个关键字（纯语法错：SS 102 / MySQL 1064）⇒
    /// 非 <see cref="DdlConstraintDeferral.Default"/> 构建期抛 <c>DDL.DEFERRABLE</c>，不静默丢掉子句；</item>
    /// <item>子句顺序固定 <c>ON DELETE</c> → <c>ON UPDATE</c> → <c>DEFERRABLE</c>（三家语法都接受）；</item>
    /// <item><c>DEFERRABLE</c> 是「检查时机推迟」，不是 D388 的「关闭检查」。</item>
    /// </list>
    /// </summary>
    public class DdlForeignKeyDeferralTests
    {
        /// <summary>
        /// 建表口：三家出现 <c>DEFERRABLE INITIALLY …</c>（且在引用动作之后），
        /// SS / MySQL 构建期拒绝 —— 拒绝是构建期，所以两条路径（建表、加外键）都要拦。
        /// </summary>
        [Fact]
        public void 建表_延迟属性_三家渲染_两家构建期拒绝()
        {
            IDdlDialect[] renderers = Renderers();

            WaahDBL.NotSupportedException ss = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { renderers[0].RenderCreateTable(TableWithForeignKey(DdlConstraintDeferral.Deferred, DdlReferentialAction.Cascade)); });
            Assert.Equal("DDL.DEFERRABLE", ss.Feature);
            Assert.Contains("DEFERRABLE", ss.Message);
            Assert.Contains("DisableTableForeignKeyChecks", ss.Message);

            IList<string> pg = renderers[1].RenderCreateTable(
                TableWithForeignKey(DdlConstraintDeferral.Deferred, DdlReferentialAction.Cascade));
            Assert.Contains("ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED", pg[0]);

            WaahDBL.NotSupportedException mysql = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { renderers[2].RenderCreateTable(TableWithForeignKey(DdlConstraintDeferral.Deferred, DdlReferentialAction.Cascade)); });
            Assert.Equal("DDL.DEFERRABLE", mysql.Feature);
            Assert.Contains("DEFERRABLE", mysql.Message);

            IList<string> oracle = renderers[3].RenderCreateTable(
                TableWithForeignKey(DdlConstraintDeferral.Deferred, DdlReferentialAction.Cascade));
            Assert.Contains("ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED", oracle[0]);

            IList<string> sqlite = renderers[4].RenderCreateTable(
                TableWithForeignKey(DdlConstraintDeferral.Deferred, DdlReferentialAction.Cascade));
            Assert.Contains("ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED", sqlite[0]);

            // 立即（但是可延迟）也要真的出现 INITIALLY IMMEDIATE，而不是跟 Deferred 混用一个词。
            Assert.Contains(
                "ON DELETE CASCADE DEFERRABLE INITIALLY IMMEDIATE",
                renderers[1].RenderCreateTable(TableWithForeignKey(DdlConstraintDeferral.Immediate, DdlReferentialAction.Cascade))[0]);
            Assert.Contains(
                "ON DELETE CASCADE DEFERRABLE INITIALLY IMMEDIATE",
                renderers[3].RenderCreateTable(TableWithForeignKey(DdlConstraintDeferral.Immediate, DdlReferentialAction.Cascade))[0]);
            Assert.Contains(
                "ON DELETE CASCADE DEFERRABLE INITIALLY IMMEDIATE",
                renderers[4].RenderCreateTable(TableWithForeignKey(DdlConstraintDeferral.Immediate, DdlReferentialAction.Cascade))[0]);
        }

        /// <summary>
        /// 加外键口（<c>ALTER TABLE … ADD CONSTRAINT</c>）：PG / Oracle 黄金文本逐字比
        /// （顺序：<c>ON DELETE</c> → <c>ON UPDATE</c> → <c>DEFERRABLE</c>）；
        /// SS / MySQL 抛 <c>DDL.DEFERRABLE</c>；SQLite 本来就不支持事后加约束（D373 既有行为）。
        /// </summary>
        [Fact]
        public void 加外键_延迟属性_黄金文本与构建期拒绝()
        {
            IDdlDialect[] renderers = Renderers();

            Assert.Equal(
                "ALTER TABLE \"dbo\".\"t\" ADD CONSTRAINT \"FK_t_dept_id\" FOREIGN KEY (\"dept_id\") "
                + "REFERENCES \"dbo\".\"dept\" (\"id\") ON DELETE CASCADE ON UPDATE SET NULL "
                + "DEFERRABLE INITIALLY DEFERRED",
                renderers[1].RenderAddForeignKey(
                    "dbo", "t", ForeignKey(DdlConstraintDeferral.Deferred, DdlReferentialAction.Cascade, DdlReferentialAction.SetNull)));

            Assert.Equal(
                "ALTER TABLE \"dbo\".\"t\" ADD CONSTRAINT \"FK_t_dept_id\" FOREIGN KEY (\"dept_id\") "
                + "REFERENCES \"dbo\".\"dept\" (\"id\") DEFERRABLE INITIALLY IMMEDIATE",
                renderers[3].RenderAddForeignKey(
                    "dbo", "t", ForeignKey(DdlConstraintDeferral.Immediate)));

            for (int i = 0; i < renderers.Length; i++)
            {
                if (i == 0 || i == 2)
                {
                    WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { renderers[i].RenderAddForeignKey("dbo", "t", ForeignKey(DdlConstraintDeferral.Deferred)); });
                    Assert.Equal("DDL.DEFERRABLE", error.Feature);
                    continue;
                }

                if (i == 4)
                {
                    // SQLite：没有 ALTER TABLE ADD CONSTRAINT（与 Deferral 无关，D373 已拒）。
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { renderers[i].RenderAddForeignKey("dbo", "t", ForeignKey(DdlConstraintDeferral.Deferred)); });
                }
            }
        }

        /// <summary>
        /// 默认值不写任何 <c>DEFERRABLE</c> 文本（五家）；D389 不能把默认渲染改了。
        /// </summary>
        [Fact]
        public void 默认延迟属性_五家都不出现DEFERRABLE()
        {
            IDdlDialect[] renderers = Renderers();
            for (int i = 0; i < renderers.Length; i++)
            {
                IList<string> create = renderers[i].RenderCreateTable(
                    TableWithForeignKey(DdlConstraintDeferral.Default, DdlReferentialAction.Cascade));
                Assert.DoesNotContain("DEFERRABLE", create[0]);

                if (i != 4)
                {
                    string add = renderers[i].RenderAddForeignKey(
                        "dbo", "t", ForeignKey(DdlConstraintDeferral.Default, DdlReferentialAction.Cascade));
                    Assert.DoesNotContain("DEFERRABLE", add);
                }
            }
        }

        /// <summary>
        /// 强转出来的非法枚举值必须构建期拒（<c>(DdlConstraintDeferral)9</c>）：
        /// 若落到渲染分支，非 Default 会被当成某个合法值 —— 语义变成另一个约束。
        /// </summary>
        [Fact]
        public void 非法枚举值_五家构建期拒绝()
        {
            IDdlDialect[] renderers = Renderers();
            for (int i = 0; i < renderers.Length; i++)
            {
                DdlForeignKey bad = ForeignKey((DdlConstraintDeferral)9);
                Assert.Equal("foreignKey", Assert.Throws<ArgumentException>(
                    delegate { renderers[i].RenderCreateTable(TableWithBadForeignKey(bad)); }).ParamName);
                Assert.Equal("foreignKey", Assert.Throws<ArgumentException>(
                    delegate { DdlDefinitionGuard.ValidateForeignKey(bad); }).ParamName);
            }
        }

        // ───────────────────────── helpers ─────────────────────────

        private static DdlTable TableWithForeignKey(
            DdlConstraintDeferral deferral, DdlReferentialAction onDelete)
        {
            DdlTable table = new DdlTable();
            table.Name = "t";
            table.Columns.Add(IntColumn("id", false));
            table.Columns.Add(IntColumn("dept_id", true));
            table.ForeignKeys.Add(ForeignKey(deferral, onDelete));
            return table;
        }

        private static DdlTable TableWithBadForeignKey(DdlForeignKey foreignKey)
        {
            DdlTable table = new DdlTable();
            table.Name = "t";
            table.Columns.Add(IntColumn("id", false));
            table.Columns.Add(IntColumn("dept_id", true));
            table.ForeignKeys.Add(foreignKey);
            return table;
        }

        private static DdlColumn IntColumn(string name, bool nullable)
        {
            DdlColumn column = new DdlColumn();
            column.Name = name;
            column.ClrType = typeof(int);
            column.IsNullable = nullable;
            return column;
        }

        private static DdlForeignKey ForeignKey(
            DdlConstraintDeferral deferral,
            DdlReferentialAction onDelete = DdlReferentialAction.None,
            DdlReferentialAction onUpdate = DdlReferentialAction.None)
        {
            DdlForeignKey foreignKey = new DdlForeignKey();
            foreignKey.Columns = new List<string> { "dept_id" };
            foreignKey.ReferencedSchema = "dbo";
            foreignKey.ReferencedTable = "dept";
            foreignKey.ReferencedColumns = new List<string> { "id" };
            foreignKey.OnDelete = onDelete;
            foreignKey.OnUpdate = onUpdate;
            foreignKey.Deferral = deferral;
            return foreignKey;
        }

        private static IDdlDialect[] Renderers()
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
