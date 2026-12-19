using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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
    /// D389 门面层：执行门面 / 脚本门面 / 同步 / 异步四个出口对 <see cref="DdlForeignKey.Deferral"/>
    /// 必须同形 —— 不支持的两家在任何出口都是构建期 <c>DDL.DEFERRABLE</c>，
    /// 不能出现「脚本门面放行、执行门面拒绝」或「同步拒绝、异步漏拦」。
    /// </summary>
    public class DdlForeignKeyDeferralFacadeTests
    {
        [Fact]
        public void 脚本门面_建表与加外键_三家出现两家拒绝()
        {
            DdlConstraintDeferral deferred = DdlConstraintDeferral.Deferred;

            IList<string> pgCreate = CreateContext(1).Ddl.Script.CreateTable(Table(deferred));
            Assert.Contains("DEFERRABLE INITIALLY DEFERRED", pgCreate[0]);
            IList<string> pgAdd = CreateContext(1).Ddl.Script.AddForeignKey("t", ForeignKey(deferred));
            Assert.Contains("DEFERRABLE INITIALLY DEFERRED", pgAdd[0]);

            IList<string> oracleCreate = CreateContext(3).Ddl.Script.CreateTable(Table(deferred));
            Assert.Contains("DEFERRABLE INITIALLY DEFERRED", oracleCreate[0]);
            IList<string> oracleAdd = CreateContext(3).Ddl.Script.AddForeignKey("t", ForeignKey(deferred));
            Assert.Contains("DEFERRABLE INITIALLY DEFERRED", oracleAdd[0]);

            IList<string> sqliteCreate = CreateContext(4).Ddl.Script.CreateTable(Table(deferred));
            Assert.Contains("DEFERRABLE INITIALLY DEFERRED", sqliteCreate[0]);
            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { CreateContext(4).Ddl.Script.AddForeignKey("t", ForeignKey(deferred)); });

            int[] unsupported = new int[] { 0, 2 };
            for (int i = 0; i < unsupported.Length; i++)
            {
                WaahDBLContext db = CreateContext(unsupported[i]);
                Assert.Equal("DDL.DEFERRABLE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.Script.CreateTable(Table(deferred)); }).Feature);
                Assert.Equal("DDL.DEFERRABLE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.Script.AddForeignKey("t", ForeignKey(deferred)); }).Feature);
            }
        }

        /// <summary>
        /// 同步 / 异步对称（AGENTS §1.5）：不支持的方言在 CreateTable 与 AddForeignKey
        /// 的同步、异步出口都抛同一个 Feature。
        /// </summary>
        [Fact]
        public async Task 不支持的方言_同步与异步同一批拒绝()
        {
            int[] unsupported = new int[] { 0, 2 };
            for (int i = 0; i < unsupported.Length; i++)
            {
                using (WaahDBLContext db = CreateContext(unsupported[i]))
                {
                    Assert.Equal("DDL.DEFERRABLE", Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.CreateTable(Table(DdlConstraintDeferral.Deferred)); }).Feature);
                    Assert.Equal("DDL.DEFERRABLE", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                        delegate { return db.Ddl.CreateTableAsync(Table(DdlConstraintDeferral.Deferred)); })).Feature);
                    Assert.Equal("DDL.DEFERRABLE", Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.AddForeignKey("t", ForeignKey(DdlConstraintDeferral.Deferred)); }).Feature);
                    Assert.Equal("DDL.DEFERRABLE", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                        delegate { return db.Ddl.AddForeignKeyAsync("t", ForeignKey(DdlConstraintDeferral.Deferred)); })).Feature);
                }
            }
        }

        [Fact]
        public void 默认值_不改变五家脚本文本()
        {
            for (int i = 0; i < 5; i++)
            {
                WaahDBLContext db = CreateContext(i);
                Assert.DoesNotContain("DEFERRABLE", db.Ddl.Script.CreateTable(Table(DdlConstraintDeferral.Default))[0]);
            }
        }

        private static DdlTable Table(DdlConstraintDeferral deferral)
        {
            DdlTable table = new DdlTable();
            table.Name = "t";
            table.Columns.Add(IntColumn("id", false));
            table.Columns.Add(IntColumn("dept_id", true));
            table.ForeignKeys.Add(ForeignKey(deferral));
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

        private static DdlForeignKey ForeignKey(DdlConstraintDeferral deferral)
        {
            DdlForeignKey foreignKey = new DdlForeignKey();
            foreignKey.Columns = new List<string> { "dept_id" };
            foreignKey.ReferencedSchema = "dbo";
            foreignKey.ReferencedTable = "dept";
            foreignKey.ReferencedColumns = new List<string> { "id" };
            foreignKey.Deferral = deferral;
            return foreignKey;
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
