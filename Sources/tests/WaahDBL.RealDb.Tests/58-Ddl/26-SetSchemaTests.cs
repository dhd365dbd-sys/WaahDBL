using System;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D391：表迁 schema（set-schema）—— 五引擎真库验证</b>。
    /// <list type="number">
    /// <item>SQL Server <c>ALTER SCHEMA … TRANSFER</c> / PostgreSQL <c>ALTER TABLE … SET SCHEMA</c> /
    /// MySQL <c>RENAME TABLE db1.t TO db2.t</c> 三条语法都能真的把表搬走，数据 / 索引 / 约束保留，
    /// 指向它的外键自动改指新 schema（探针实测）。</item>
    /// <item>Oracle（schema = 用户）与 SQLite（schema = 附件别名）构建期抛 <c>DDL.SCHEMA</c>。</item>
    /// <item>目标 schema / 目标表已存在 / 源表不存在都是数据库运行期报错，不静默跳过。</item>
    /// </list>
    /// <para>
    /// <b>判据取目录视图而不是「没抛异常」</b>：实现退化成空操作时，只有数源 / 目标 schema 里的表
    /// 与数据行才能咬住。★ 与其它 DDL 用例共用串行集合（它们建删同名对象，并行互相拆台）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SetSchemaTests
    {
        private const string SourceSchema = RealDbTargets.TestSchema;
        private const string TargetSchema = "waahdbl_move";
        private const string TableName = "smoke_mvtable";
        private const string ChildName = "smoke_mvchild";
        private const string EntityTableName = "smoke_mvent";
        private const string IndexName = "ix_smoke_mvtable_name";

        // ───────────────────── 基本迁移 + 依赖跟随 ─────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 迁移表_数据索引与引用外键都保留_同步异步对称(DbEngine engine)
        {
            if (engine == DbEngine.Oracle || engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(db, engine);
                try
                {
                    db.Ddl.CreateSchema(TargetSchema);

                    string source = RealDbTargets.Rel(engine, SourceSchema, TableName);
                    string target = RealDbTargets.Rel(engine, TargetSchema, TableName);
                    string child = RealDbTargets.Rel(engine, SourceSchema, ChildName);

                    db.Ado.ExecuteSql("CREATE TABLE " + source
                        + " (id INT NOT NULL PRIMARY KEY, name VARCHAR(50) NULL)");
                    db.Ado.ExecuteSql("INSERT INTO " + source + " (id, name) VALUES (1, 'a')");
                    db.Ado.ExecuteSql("CREATE INDEX " + IndexName + " ON " + source + " (name)");
                    db.Ado.ExecuteSql("CREATE TABLE " + child
                        + " (id INT NOT NULL PRIMARY KEY, pid INT NULL,"
                        + " CONSTRAINT fk_smoke_mvchild FOREIGN KEY (pid) REFERENCES " + source + " (id))");

                    db.Ddl.SetTableSchema(TableName, TargetSchema, SourceSchema);

                    Assert.Equal(0L, TableCount(db, engine, SourceSchema, TableName));
                    Assert.Equal(1L, TableCount(db, engine, TargetSchema, TableName));
                    Assert.Equal(1L, db.Ado.ExecuteScalar<long>("SELECT COUNT(*) FROM " + target));
                    Assert.Equal(2L, IndexCount(db, engine, TargetSchema, TableName));

                    // 指向它的外键仍有效，且引用已自动改指新 schema。
                    db.Ado.ExecuteSql("INSERT INTO " + child + " (id, pid) VALUES (10, 1)");
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("INSERT INTO " + child + " (id, pid) VALUES (11, 999)"); });

                    // 异步反向迁回：同一份实现、同一份校验。
                    await db.Ddl.SetTableSchemaAsync(TableName, SourceSchema, TargetSchema).ConfigureAwait(false);
                    Assert.Equal(1L, TableCount(db, engine, SourceSchema, TableName));
                    Assert.Equal(0L, TableCount(db, engine, TargetSchema, TableName));
                    Assert.Equal(2L, IndexCount(db, engine, SourceSchema, TableName));

                    // 运行期错误：目标 schema 不存在、目标表已存在、源表不存在 —— 都不得静默成功。
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ddl.SetTableSchema(TableName, "waahdbl_no_such_schema", SourceSchema); });

                    string duplicate = RealDbTargets.Rel(engine, TargetSchema, TableName);
                    db.Ado.ExecuteSql("CREATE TABLE " + duplicate + " (id INT NOT NULL PRIMARY KEY)");
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ddl.SetTableSchema(TableName, TargetSchema, SourceSchema); });
                    Assert.Equal(1L, TableCount(db, engine, SourceSchema, TableName));

                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ddl.SetTableSchema("smoke_mv_nosuch", TargetSchema, SourceSchema); });
                }
                finally
                {
                    Cleanup(db, engine);
                }
            }
        }

        // ───────────────────── 实体重载 ─────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 迁移表_实体重载_按实体schema迁移(DbEngine engine)
        {
            if (engine == DbEngine.Oracle || engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(db, engine);
                try
                {
                    db.Ddl.CreateSchema(TargetSchema);
                    db.Ddl.CreateTable<MovedTableEntity>();
                    Assert.Equal(1L, TableCount(db, engine, SourceSchema, EntityTableName));

                    db.Ddl.SetTableSchema<MovedTableEntity>(TargetSchema);
                    Assert.Equal(0L, TableCount(db, engine, SourceSchema, EntityTableName));
                    Assert.Equal(1L, TableCount(db, engine, TargetSchema, EntityTableName));

                    // 实体重载的源 schema 永远是实体声明里的 Schema（迁完不会自动改映射）——
                    // 所以迁回要用字符串重载指明当前所在的 schema。
                    Assert.Throws<ArgumentException>(
                        delegate { db.Ddl.SetTableSchema<MovedTableEntity>(SourceSchema); });
                    await db.Ddl.SetTableSchemaAsync(EntityTableName, SourceSchema, TargetSchema).ConfigureAwait(false);
                    Assert.Equal(1L, TableCount(db, engine, SourceSchema, EntityTableName));
                    Assert.Equal(0L, TableCount(db, engine, TargetSchema, EntityTableName));
                }
                finally
                {
                    Cleanup(db, engine);
                }
            }
        }

        // ───────────────────── 构建期否决 ─────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 迁移表_两家构建期抛_DDL_SCHEMA(DbEngine engine)
        {
            if (engine != DbEngine.Oracle && engine != DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                WaahDBL.NotSupportedException sync = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.SetTableSchema("t", "s2", "s"); });
                Assert.Equal("DDL.SCHEMA", sync.Feature);

                WaahDBL.NotSupportedException asyncEx = Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return db.Ddl.SetTableSchemaAsync("t", "s2", "s"); }).GetAwaiter().GetResult();
                Assert.Equal("DDL.SCHEMA", asyncEx.Feature);

                WaahDBL.NotSupportedException script = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.Script.SetTableSchema("t", "s2", "s"); });
                Assert.Equal("DDL.SCHEMA", script.Feature);
            }
        }

        // ───────────────────── 辅助 ─────────────────────

        private static long TableCount(WaahDBLContext db, DbEngine engine, string schema, string table)
        {
            if (engine == DbEngine.SqlServer)
            {
                return db.Ado.ExecuteScalar<long>(
                    "SELECT COUNT(*) FROM sys.tables t JOIN sys.schemas s ON t.schema_id = s.schema_id"
                    + " WHERE s.name = '" + schema + "' AND t.name = '" + table + "'");
            }

            return db.Ado.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '"
                + schema + "' AND table_name = '" + table + "'");
        }

        private static long IndexCount(WaahDBLContext db, DbEngine engine, string schema, string table)
        {
            if (engine == DbEngine.SqlServer)
            {
                return db.Ado.ExecuteScalar<long>(
                    "SELECT COUNT(*) FROM sys.indexes i JOIN sys.tables t ON i.object_id = t.object_id"
                    + " JOIN sys.schemas s ON t.schema_id = s.schema_id"
                    + " WHERE s.name = '" + schema + "' AND t.name = '" + table + "' AND i.name IS NOT NULL");
            }

            if (engine == DbEngine.MySql)
            {
                return db.Ado.ExecuteScalar<long>(
                    "SELECT COUNT(DISTINCT index_name) FROM information_schema.statistics"
                    + " WHERE table_schema = '" + schema + "' AND table_name = '" + table + "'");
            }

            return db.Ado.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM pg_indexes WHERE schemaname = '" + schema
                + "' AND tablename = '" + table + "'");
        }

        private static void Cleanup(WaahDBLContext db, DbEngine engine)
        {
            string[] names = new string[] { ChildName, TableName, EntityTableName };
            string[] schemas = new string[] { SourceSchema, TargetSchema };
            for (int i = 0; i < schemas.Length; i++)
            {
                for (int j = 0; j < names.Length; j++)
                {
                    try
                    {
                        db.Ado.ExecuteSql("DROP TABLE " + RealDbTargets.Rel(engine, schemas[i], names[j]));
                    }
                    catch (Exception)
                    {
                        // 表本来就不存在 —— 继续
                    }
                }
            }

            try
            {
                if (engine == DbEngine.MySql)
                {
                    db.Ddl.DropDatabase(TargetSchema);
                }
                else
                {
                    db.Ddl.DropSchema(TargetSchema);
                }
            }
            catch (Exception)
            {
                // 目标 schema / 库本来就不存在 —— 继续
            }
        }
    }

    /// <summary>表迁 schema 实体重载用例的实体（<c>smoke_mvent</c>）。</summary>
    [Table("smoke_mvent", Schema = RealDbTargets.TestSchema)]
    public class MovedTableEntity
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50, IsNullable = true)]
        public string Name { get; set; }
    }
}
