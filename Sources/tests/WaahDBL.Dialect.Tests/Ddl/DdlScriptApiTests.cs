using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// <c>db.Ddl.Script</c>（D370）：<b>只生成、不执行</b>。
    /// <para>
    /// 上下文不连库 —— 连接工厂一旦被调用就说明「只生成」被写成了「也执行」。
    /// </para>
    /// <para>
    /// 另一个重点是<b>校验共用</b>：脚本出口与执行出口走同一个 <c>DdlStatementBuilder</c>，
    /// 在 <c>db.Ddl</c> 上会抛的定义，在 <c>db.Ddl.Script</c> 上必须同样抛 ——
    /// 否则用户拿脚本就能绕过构建期否决（P-01 的典型形态）。
    /// </para>
    /// </summary>
    public class DdlScriptApiTests
    {
        [Fact]
        public void 脚本门面_只生成不执行_不打开连接()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                IList<string> statements = db.Ddl.Script.CreateTable<DdlRenderingTests.DdlEntity>();

                Assert.Single(statements);
                Assert.StartsWith("CREATE TABLE [dbo].[ddl_entity]", statements[0]);
            }
        }

        [Fact]
        public void 脚本门面_单条语句也返回列表()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                // 统一形态：调用方无需判断「这条操作是一条还是多条」。
                Assert.Single(db.Ddl.Script.DropTable("t", "dbo"));
                Assert.Single(db.Ddl.Script.DropTableIfExists("t", "dbo"));
                Assert.Single(db.Ddl.Script.RenameTable("t", "t2", "dbo"));
                Assert.Single(db.Ddl.Script.SetTableSchema("t", "dbo2", "dbo"));
            }
        }

        [Fact]
        public void 脚本门面_表迁schema_源schema可空且渲染裸表名()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                Assert.Equal(
                    "ALTER SCHEMA [dbo2] TRANSFER [dbo].[t]",
                    db.Ddl.Script.SetTableSchema("t", "dbo2", "dbo")[0]);
                Assert.Equal(
                    "ALTER SCHEMA [dbo2] TRANSFER [t]",
                    db.Ddl.Script.SetTableSchema("t", "dbo2")[0]);
            }
        }

        [Fact]
        public void 脚本门面_幂等删表_SQLServer走原生语法()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                Assert.Equal("DROP TABLE IF EXISTS [dbo].[t]",
                    db.Ddl.Script.DropTableIfExists("t", "dbo")[0]);
            }
        }

        [Fact]
        public void 脚本门面_加列带约束标记_与执行入口同样拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                DdlColumn unique = new DdlColumn();
                unique.Name = "x";
                unique.ClrType = typeof(int);
                unique.IsUnique = true;

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.Script.AddColumn("t", unique, "dbo"); });
                Assert.Equal("DDL.ADD COLUMN", ex.Feature);
            }
        }

        [Fact]
        public void 脚本门面_只读视图实体_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.Script.DropTable<DdlRenderingTests.DdlViewEntity>(); });
                Assert.Equal("DDL", ex.Feature);
                Assert.Contains("ReadOnly", ex.Message);
            }
        }

        [Fact]
        public void 脚本门面_MySQL幂等建索引_构建期拒绝()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();
            options.ConnectionString = "Server=offline;Database=offline;Uid=u;Pwd=p;";
            options.ConnectionFactory = delegate(string cs)
            {
                throw new InvalidOperationException("脚本门面不应打开连接。");
            };

            DdlIndex index = new DdlIndex();
            index.Name = "ix";
            index.Columns.Add(new DdlIndexColumn { Name = "name" });

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.Script.CreateIndexIfNotExists("t", index); });
                Assert.Equal("DDL.INDEX", ex.Feature);
            }
        }

        /// <summary>
        /// 六项约束变更在脚本出口上都能生成（且只生成）：默认名与建表口同一口径，
        /// 外键的 <c>ON DELETE</c> 也照常带出。
        /// </summary>
        [Fact]
        public void 脚本门面_增删唯一_外键_检查_都只生成()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                Assert.Equal(
                    "ALTER TABLE [dbo].[t] ADD CONSTRAINT [UQ_t_code] UNIQUE ([code])",
                    db.Ddl.Script.AddUniqueConstraint("t", new string[] { "code" }, null, "dbo")[0]);

                Assert.Equal(
                    "ALTER TABLE [dbo].[t] DROP CONSTRAINT [UQ_t_code]",
                    db.Ddl.Script.DropUniqueConstraint("t", "UQ_t_code", "dbo")[0]);

                DdlForeignKey foreignKey = new DdlForeignKey();
                foreignKey.Columns = new string[] { "dept_id" };
                foreignKey.ReferencedTable = "dept";
                foreignKey.ReferencedColumns = new string[] { "id" };
                foreignKey.OnDelete = DdlReferentialAction.Cascade;

                Assert.Equal(
                    "ALTER TABLE [dbo].[t] ADD CONSTRAINT [FK_t_dept_id] FOREIGN KEY ([dept_id]) "
                        + "REFERENCES [dept] ([id]) ON DELETE CASCADE",
                    db.Ddl.Script.AddForeignKey("t", foreignKey, "dbo")[0]);

                Assert.Equal(
                    "ALTER TABLE [dbo].[t] DROP CONSTRAINT [FK_t_dept_id]",
                    db.Ddl.Script.DropForeignKey("t", "FK_t_dept_id", "dbo")[0]);

                Assert.Equal(
                    "ALTER TABLE [dbo].[t] ADD CONSTRAINT [CK_t] CHECK (qty > 0)",
                    db.Ddl.Script.AddCheckConstraint("t", "qty > 0", null, "dbo")[0]);

                Assert.Equal(
                    "ALTER TABLE [dbo].[t] DROP CONSTRAINT [CK_t]",
                    db.Ddl.Script.DropCheckConstraint("t", "CK_t", "dbo")[0]);
            }
        }

        /// <summary>
        /// 删约束不给名字：脚本出口<b>与执行出口同样拒绝</b> —— 否则用户拿脚本就能绕过
        /// 构建期否决（P-01 的典型形态）。
        /// </summary>
        [Fact]
        public void 脚本门面_删约束不给名字_与执行入口同样拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.Script.DropUniqueConstraint("t", null, "dbo"); });

                Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.Script.DropForeignKey("t", null, "dbo"); });

                Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.Script.DropCheckConstraint("t", null, "dbo"); });
            }
        }

        private static WaahDBLContext CreateOffline()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();
            options.ConnectionString = "Server=offline;Database=offline;Trusted_Connection=True;";
            options.ConnectionFactory = delegate(string cs)
            {
                throw new InvalidOperationException("脚本门面不应打开连接。");
            };
            return new WaahDBLContext(options);
        }
    }
}
