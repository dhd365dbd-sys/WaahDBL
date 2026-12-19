using System;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// DdlApi 在<b>发 SQL 之前</b>对「静默忽略」的否决（D364）：
    /// 加列 / 改列只处理普通列属性，主键 / 唯一 / 自增必须显式拒绝，否则调用方会以为约束改了。
    /// <para>
    /// 上下文不连库：这些用例在 Build 阶段抛，ConnectionFactory 一旦被调用即说明守卫漏了。
    /// </para>
    /// </summary>
    public class DdlApiGuardTests
    {
        [Fact]
        public void 加列带约束标记_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                DdlColumn unique = new DdlColumn();
                unique.Name = "x";
                unique.ClrType = typeof(int);
                unique.IsUnique = true;

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.AddColumn<DdlRenderingTests.DdlEntity>(unique); });
                Assert.Equal("DDL.ADD COLUMN", ex.Feature);
            }
        }

        [Fact]
        public void 改列带主键标记_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                DdlColumn column = new DdlColumn();
                column.Name = "x";
                column.ClrType = typeof(int);
                column.IsPrimary = true;

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.AlterColumn<DdlRenderingTests.DdlEntity>(column); });
                Assert.Equal("DDL.ALTER COLUMN", ex.Feature);
            }
        }

        [Fact]
        public void 改列带注释_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                DdlColumn column = new DdlColumn();
                column.Name = "x";
                column.ClrType = typeof(int);
                column.Comment = "c";

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.AlterColumn<DdlRenderingTests.DdlEntity>(column); });
                Assert.Equal("DDL.ALTER COLUMN", ex.Feature);
            }
        }

        // ───────────────── 改名与改注释（D369） ─────────────────

        [Fact]
        public void 表改名_新名字带点_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                // @objname 是字符串字面量，"s.t2" 会被 sp_rename 当成带库的名字去解析，
                //   报的是「对象不存在」，用户看不出是自己写错了。
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.RenameTable("t", "s.t2", "dbo"); });
                Assert.Equal("newName", ex.ParamName);
            }
        }

        [Fact]
        public void 列改名_原列名为空_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.RenameColumn("t", "", "title", "dbo"); });
                Assert.Equal("column", ex.ParamName);
            }
        }

        [Fact]
        public void 列改名_新名字为空_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.RenameColumn("t", "name", null, "dbo"); });
                Assert.Equal("newName", ex.ParamName);
            }
        }

        // ───────────────── 表迁 schema（D391） ─────────────────

        [Fact]
        public void 表迁schema_目标为空或带点_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                ArgumentException dotted = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.SetTableSchema("t", "s.x", "dbo"); });
                Assert.Equal("newSchema", dotted.ParamName);

                ArgumentException empty = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.SetTableSchema("t", "", "dbo"); });
                Assert.Equal("newSchema", empty.ParamName);

                // 脚本门面共用同一份校验（P-01）。
                ArgumentException script = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.Script.SetTableSchema("t", "s.x", "dbo"); });
                Assert.Equal("newSchema", script.ParamName);

                ArgumentException table = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.SetTableSchema("", "dbo2", "dbo"); });
                Assert.Equal("table", table.ParamName);
            }
        }

        [Fact]
        public void 表迁schema_源与目标相同_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                // SS / PG 对「迁到自己」静默成功，MySQL 却报「表已存在」—— 统一在构建期拒绝。
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.SetTableSchema("t", "dbo", "dbo"); });
                Assert.Equal("newSchema", ex.ParamName);

                ArgumentException script = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.Script.SetTableSchema("t", "dbo", "dbo"); });
                Assert.Equal("newSchema", script.ParamName);
            }
        }

        [Fact]
        public void 表注释_没有schema_SQLServer构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                // 扩展属性必须知道 schema，本库不猜 dbo。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.SetTableComment("t", "订单"); });
                Assert.Equal("DDL.COMMENT", ex.Feature);
            }
        }

        [Fact]
        public void 列注释_MySQL上下文_构建期拒绝且提示不给完整定义会丢属性()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();
            options.ConnectionString = "Server=offline;Database=offline;Uid=u;Pwd=p;";
            options.ConnectionFactory = delegate(string cs)
            {
                throw new InvalidOperationException("DDL 构建期守卫失效：不应打开连接。");
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.SetColumnComment("t", "name", "注释", "dbo"); });
                Assert.Equal("DDL.COMMENT", ex.Feature);
                Assert.Contains("MODIFY COLUMN", ex.Message);
            }
        }

        [Fact]
        public void 表注释_MySQL上下文_可单独改()
        {
            // 表注释与列注释是两件事：MySQL 的表注释不碰任何列定义，必须放行到渲染阶段
            //   （离线上下文一碰连接就抛，说明守卫没误拦）。
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();
            options.ConnectionString = "Server=offline;Database=offline;Uid=u;Pwd=p;";
            options.ConnectionFactory = delegate(string cs)
            {
                throw new InvalidOperationException("到了执行阶段。");
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ddl.SetTableComment("t", "订单", "dbo"); });
                Assert.Equal("到了执行阶段。", ex.Message);
            }
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        [Fact]
        public void 加主键_SQLite上下文_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new WaahDBL.Providers.Sqlite.SqliteDialect(), "Data Source=:memory:"))
            {
                // 生成的 SQL 一条都不会发出：能力位在 Build 阶段就拦掉。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.AddPrimaryKey("t", new string[] { "id" }, null, "dbo"); });
                Assert.Equal("DDL.CONSTRAINT", ex.Feature);

                WaahDBL.NotSupportedException dropped = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.DropPrimaryKey("t", null, "dbo"); });
                Assert.Equal("DDL.CONSTRAINT", dropped.Feature);
            }
        }

        [Fact]
        public void 加主键_实体没有主键列_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                // 不能猜「用所有列」或「用 Id 那一列」：猜错会建出语义完全不同的主键，且是静默的。
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.AddPrimaryKey<NoPkEntity>(); });
                Assert.Contains("IsPrimary", ex.Message);
            }
        }

        [Fact]
        public void 加主键_列清单为空_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.AddPrimaryKey("t", new string[0], null, "dbo"); });
                Assert.Equal("columns", ex.ParamName);
            }
        }

        [Fact]
        public void 删主键_约束名带点_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.DropPrimaryKey("t", "dbo.PK_t", "dbo"); });
                Assert.Equal("constraintName", ex.ParamName);
            }
        }

        // ───────────────── 事后增删其他约束（D373） ─────────────────

        /// <summary>
        /// 六项在 SQLite 上全部<b>构建期</b>否决（能力位 <c>AltersConstraints = false</c>）——
        /// 一条 SQL 都不许发出。这是「做不到就别硬写一条 ALTER」的机械判据。
        /// </summary>
        [Fact]
        public void 增删唯一_外键_检查_SQLite上下文_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new WaahDBL.Providers.Sqlite.SqliteDialect(), "Data Source=:memory:"))
            {
                // 外键要给一份合法定义：能力位在<b>定义校验之后</b>才判，
                //   空定义会先撞上 ArgumentException，测不到「SQLite 拒绝」这一条。
                DdlForeignKey foreignKey = new DdlForeignKey();
                foreignKey.Columns = new string[] { "dept_id" };
                foreignKey.ReferencedTable = "dept";
                foreignKey.ReferencedColumns = new string[] { "id" };

                WaahDBL.NotSupportedException[] thrown =
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.AddUniqueConstraint("t", new string[] { "code" }, null, "dbo"); }),
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.DropUniqueConstraint("t", "UQ_t_code", "dbo"); }),
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.AddForeignKey("t", foreignKey, "dbo"); }),
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.DropForeignKey("t", "FK_t_dept_id", "dbo"); }),
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.AddCheckConstraint("t", "qty > 0", null, "dbo"); }),
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.DropCheckConstraint("t", "CK_t", "dbo"); })
                };

                for (int i = 0; i < thrown.Length; i++)
                {
                    Assert.Equal("DDL.CONSTRAINT", thrown[i].Feature);
                }
            }
        }

        /// <summary>
        /// 删约束不给名字必须在<b>能力门禁之前</b>拦下：SQLite 用户看到的也应是
        /// 「请给名字」（<see cref="ArgumentException"/>），而不是「SQLite 不支持」——
        /// 后者会让人以为换个库就好了。
        /// </summary>
        [Fact]
        public void 删约束_不给名字_先于能力位拦下()
        {
            using (WaahDBLContext db = CreateOffline(new WaahDBL.Providers.Sqlite.SqliteDialect(), "Data Source=:memory:"))
            {
                Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.DropUniqueConstraint("t", null, "dbo"); });

                Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.DropForeignKey("t", null, "dbo"); });

                Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.DropCheckConstraint("t", "", "dbo"); });
            }
        }

        [Fact]
        public void 加检查约束_表达式为空_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.AddCheckConstraint("t", string.Empty, "CK_t", "dbo"); });
                Assert.Equal("checkExpression", ex.ParamName);
            }
        }

        [Fact]
        public void 加唯一约束_列清单为空_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.AddUniqueConstraint("t", new string[0], null, "dbo"); });
                Assert.Equal("columns", ex.ParamName);
            }
        }

        /// <summary>
        /// 外键两端的列数不一致：构建期拦 —— 数据库报的是「列数不匹配」，
        /// 看不出是哪一端写错，也看不出本库本该拦住它。
        /// </summary>
        [Fact]
        public void 加外键_两端列数不一致_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                DdlForeignKey foreignKey = new DdlForeignKey();
                foreignKey.Columns = new string[] { "dept_id", "tenant_id" };
                foreignKey.ReferencedTable = "dept";
                foreignKey.ReferencedColumns = new string[] { "id" };

                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.AddForeignKey("t", foreignKey, "dbo"); });
                Assert.Contains("列数必须相同", ex.Message);
            }
        }

        [Fact]
        public void 加外键_被引用列重复_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline())
            {
                DdlForeignKey foreignKey = new DdlForeignKey();
                foreignKey.Columns = new string[] { "a", "b" };
                foreignKey.ReferencedTable = "dept";
                foreignKey.ReferencedColumns = new string[] { "id", "id" };

                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.AddForeignKey("t", foreignKey, "dbo"); });
                Assert.Contains("重复", ex.Message);
            }
        }

        /// <summary>没有标主键的实体：用来验证「不猜主键列」这条判据。</summary>
        [WaahDBL.Metadata.Table("no_pk")]
        public class NoPkEntity
        {
            [WaahDBL.Metadata.Column(Name = "x")]
            public int X { get; set; }
        }

        private static WaahDBLContext CreateOffline()
        {
            return CreateOffline(new SqlServerDialect(), "Server=offline;Database=offline;Trusted_Connection=True;");
        }

        private static WaahDBLContext CreateOffline(WaahDBL.Dialect.IDialect dialect, string connectionString)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionString = connectionString;
            options.ConnectionFactory = delegate(string cs)
            {
                throw new InvalidOperationException("DDL 构建期守卫失效：不应打开连接。");
            };
            return new WaahDBLContext(options);
        }
    }
}
