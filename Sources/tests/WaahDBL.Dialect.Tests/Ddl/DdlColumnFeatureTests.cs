using System;
using System.Collections.Generic;
using WaahDBL;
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
    /// D385：生成列 / 列级 COLLATE / 行版本列 —— 五方言黄金文本 + 构建期否决。
    /// <para>
    /// <b>这些断言的事实来源</b>：2026-12-12 的真库探针（`58-Ddl/99-ZzColProbe*`），
    /// 不是文档。探针确认了三件靠读文档判不出来的事：
    /// SQL Server 的计算列<b>不能带类型</b>、PostgreSQL 只有 <c>STORED</c>、
    /// Oracle 只有 <c>VIRTUAL</c>。
    /// </para>
    /// <para>
    /// 断言用 <c>Assert.Contains</c> 针对列片段而不是整条建表文本：
    /// 整条语句的排版由既有建表用例钉住，这里要钉的是「哪个关键字出现了、哪个<b>不该</b>出现」。
    /// </para>
    /// </summary>
    public class DdlColumnFeatureTests
    {
        // ───────────────────────── 生成列 ─────────────────────────

        [Fact]
        public void 生成列_五家写法()
        {
            string ss = First(new SqlServerDialect().RenderCreateTable(GeneratedTable(true)));
            Assert.Contains("[b] AS (a * 2) PERSISTED", ss);
            // SQL Server 的计算列<b>不能带类型</b>：真库 `[b] INT AS (…)` 报语法错。
            Assert.DoesNotContain("[b] INT", ss);

            string pg = First(new PostgreSqlDialect().RenderCreateTable(GeneratedTable(true)));
            Assert.Contains("GENERATED ALWAYS AS (a * 2) STORED", pg);
            Assert.DoesNotContain("PERSISTED", pg);

            string my = First(new MySqlDialect().RenderCreateTable(GeneratedTable(true)));
            Assert.Contains("GENERATED ALWAYS AS (a * 2) STORED", my);

            string ora = First(new OracleDialect().RenderCreateTable(GeneratedTable(false)));
            Assert.Contains("GENERATED ALWAYS AS (a * 2) VIRTUAL", ora);

            string lite = First(new SqliteDialect().RenderCreateTable(GeneratedTable(false)));
            Assert.Contains("GENERATED ALWAYS AS (a * 2) VIRTUAL", lite);
        }

        [Fact]
        public void 生成列_虚拟形态_四家写法()
        {
            // Stored = false：SS 不写 PERSISTED、Oracle / MySQL / SQLite 写 VIRTUAL。
            string ss = First(new SqlServerDialect().RenderCreateTable(GeneratedTable(false)));
            Assert.Contains("[b] AS (a * 2)", ss);
            Assert.DoesNotContain("PERSISTED", ss);

            string my = First(new MySqlDialect().RenderCreateTable(GeneratedTable(false)));
            Assert.Contains("GENERATED ALWAYS AS (a * 2) VIRTUAL", my);

            string lite = First(new SqliteDialect().RenderCreateTable(GeneratedTable(false)));
            Assert.Contains("GENERATED ALWAYS AS (a * 2) VIRTUAL", lite);
        }

        [Fact]
        public void 生成列_PG与Oracle的形态不支持()
        {
            // PostgreSQL 只有 STORED：Stored = false 无法兑现。
            WaahDBL.NotSupportedException pg = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new PostgreSqlDialect().RenderCreateTable(GeneratedTable(false)); });
            Assert.Equal("DDL.GENERATED", pg.Feature);
            Assert.Contains("只有 STORED", pg.Message);

            // Oracle 只有 VIRTUAL：Stored = true 无法兑现。
            WaahDBL.NotSupportedException ora = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderCreateTable(GeneratedTable(true)); });
            Assert.Equal("DDL.GENERATED", ora.Feature);
            Assert.Contains("只有 VIRTUAL", ora.Message);
        }

        [Fact]
        public void 生成列_与自增默认值主键互斥()
        {
            DdlColumn identity = new DdlColumn { Name = "b", DbType = "INT", GeneratedSql = "a * 2" };
            identity.IsIdentity = true;
            Assert.Equal("DDL.GENERATED", Throws(identity).Feature);

            DdlColumn withDefault = new DdlColumn { Name = "b", DbType = "INT", GeneratedSql = "a * 2" };
            withDefault.DefaultSql = "0";
            Assert.Equal("DDL.GENERATED", Throws(withDefault).Feature);

            DdlColumn primary = new DdlColumn
            {
                Name = "b",
                DbType = "INT",
                GeneratedSql = "a * 2",
                IsPrimary = true,
                IsNullable = false,
            };
            Assert.Equal("DDL.GENERATED", Throws(primary).Feature);

            // 生成列 + COLLATE：SS 的计算列没有类型，COLLATE 无处安放。
            DdlColumn withCollate = new DdlColumn { Name = "b", DbType = "INT", GeneratedSql = "a * 2" };
            withCollate.Collate = "NOCASE";
            Assert.Equal("DDL.GENERATED", Throws(withCollate).Feature);

            // 空白表达式：要么给完整表达式，要么别用生成列。
            DdlColumn blank = new DdlColumn { Name = "b", DbType = "INT", GeneratedSql = "   " };
            Assert.Throws<ArgumentException>(
                delegate { new SqlServerDialect().RenderCreateTable(TableOf(blank)); });
        }

        // ───────────────────────── 列级 COLLATE ─────────────────────────

        [Fact]
        public void 列级排序规则_四家写法_Oracle构建期抛()
        {
            string ss = First(new SqlServerDialect().RenderCreateTable(CollateTable("Chinese_PRC_CI_AS")));
            Assert.Contains("[c] NVARCHAR(50) COLLATE Chinese_PRC_CI_AS", ss);

            // PostgreSQL 的 collation 是标识符且常带点，必须引号。
            string pg = First(new PostgreSqlDialect().RenderCreateTable(CollateTable("en_US.utf8")));
            Assert.Contains("\"c\" NVARCHAR(50) COLLATE \"en_US.utf8\"", pg);

            // MySQL 的排序规则名不能加反引号。
            string my = First(new MySqlDialect().RenderCreateTable(CollateTable("utf8mb4_bin")));
            Assert.Contains("COLLATE utf8mb4_bin", my);
            Assert.DoesNotContain("COLLATE `utf8mb4_bin`", my);

            string lite = First(new SqliteDialect().RenderCreateTable(CollateTable("NOCASE")));
            Assert.Contains("COLLATE NOCASE", lite);

            // Oracle：列级 COLLATE 依赖 MAX_STRING_SIZE=EXTENDED（真库 ORA-43929）。
            WaahDBL.NotSupportedException ora = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderCreateTable(CollateTable("BINARY_CI")); });
            Assert.Equal("DDL.COLLATE", ora.Feature);
            Assert.Contains("ORA-43929", ora.Message);
        }

        // ───────────────────────── 行版本列 ─────────────────────────

        [Fact]
        public void 行版本列_只有SQLServer兑现()
        {
            DdlTable table = new DdlTable { Schema = "s", Name = "t" };
            table.Columns.Add(new DdlColumn { Name = "a", DbType = "INT", IsNullable = false });
            table.Columns.Add(new DdlColumn { Name = "rv", IsRowVersion = true });

            string ss = First(new SqlServerDialect().RenderCreateTable(table));
            Assert.Contains("[rv] ROWVERSION", ss);
            // 行版本列不能再写 NULL / NOT NULL。
            Assert.DoesNotContain("ROWVERSION NOT NULL", ss);

            Assert.Equal("DDL.ROWVERSION", RowVersionThrows(new PostgreSqlDialect()).Feature);
            Assert.Equal("DDL.ROWVERSION", RowVersionThrows(new MySqlDialect()).Feature);
            Assert.Equal("DDL.ROWVERSION", RowVersionThrows(new OracleDialect()).Feature);
            Assert.Equal("DDL.ROWVERSION", RowVersionThrows(new SqliteDialect()).Feature);
        }

        [Fact]
        public void 行版本列_报文指出该家真正的等价物()
        {
            // 这四条的报文是构建期否决唯一能给的线索，必须说清「那用什么」。
            Assert.Contains("xmin", RowVersionThrows(new PostgreSqlDialect()).Message);
            Assert.Contains("秒级时间戳", RowVersionThrows(new MySqlDialect()).Message);
            Assert.Contains("ORA_ROWSCN", RowVersionThrows(new OracleDialect()).Message);
            Assert.Contains("rowid", RowVersionThrows(new SqliteDialect()).Message);
        }

        [Fact]
        public void 行版本列_与类型和其它子句互斥()
        {
            DdlColumn withType = new DdlColumn { Name = "rv", DbType = "INT", IsRowVersion = true };
            Assert.Throws<ArgumentException>(
                delegate { new SqlServerDialect().RenderCreateTable(TableOf(withType)); });

            DdlColumn withDefault = new DdlColumn { Name = "rv", IsRowVersion = true };
            withDefault.DefaultSql = "0";
            Assert.Equal("DDL.ROWVERSION", Throws(withDefault).Feature);

            DdlColumn withIdentity = new DdlColumn { Name = "rv", IsRowVersion = true };
            withIdentity.IsIdentity = true;
            Assert.Equal("DDL.ROWVERSION", Throws(withIdentity).Feature);
        }

        // ───────────────────────── 辅助 ─────────────────────────

        private static DdlTable GeneratedTable(bool stored)
        {
            return TableOf(new DdlColumn { Name = "b", DbType = "INT", GeneratedSql = "a * 2", Stored = stored });
        }

        private static DdlTable CollateTable(string collate)
        {
            DdlTable table = new DdlTable { Schema = "s", Name = "t" };
            table.Columns.Add(new DdlColumn { Name = "a", ClrType = typeof(int), IsNullable = false });
            DdlColumn c = new DdlColumn { Name = "c", DbType = "NVARCHAR(50)" };
            c.Collate = collate;
            table.Columns.Add(c);
            return table;
        }

        private static DdlTable TableOf(DdlColumn target)
        {
            DdlTable table = new DdlTable { Schema = "s", Name = "t" };
            table.Columns.Add(new DdlColumn { Name = "a", DbType = "INT", IsNullable = false });
            table.Columns.Add(target);
            return table;
        }

        private static string First(IList<string> statements)
        {
            return statements[0];
        }

        private static WaahDBL.NotSupportedException Throws(DdlColumn column)
        {
            return Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqlServerDialect().RenderCreateTable(TableOf(column)); });
        }

        private static WaahDBL.NotSupportedException RowVersionThrows(WaahDBL.Dialect.IDdlDialect dialect)
        {
            DdlTable table = new DdlTable { Schema = "s", Name = "t" };
            table.Columns.Add(new DdlColumn { Name = "a", DbType = "INT", IsNullable = false });
            table.Columns.Add(new DdlColumn { Name = "rv", IsRowVersion = true });
            return Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { dialect.RenderCreateTable(table); });
        }
    }
}
