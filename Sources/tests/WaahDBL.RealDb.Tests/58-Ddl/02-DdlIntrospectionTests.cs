using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D365：五引擎表结构读取真库用例</b> —— 列 / 类型 / 长度 / 精度 / 默认值 / 可空 /
    /// 主键 / 单列唯一 / 组合唯一 / 注释 / 视图 / 实体快捷 / 同步异步一致。
    /// <para>
    /// 建表<b>显式给 <c>DbType</c></b>（<c>VARCHAR(50)</c> / <c>DECIMAL(18,2)</c>）：
    /// SQLite 会把 <c>string</c> / <c>decimal</c> 映射成 <c>TEXT</c> / <c>REAL</c>，
    /// 那样长度与精度根本不存在，就测不到解析链路。显式类型五库都合法，断言可以统一。
    /// </para>
    /// <para>
    /// ★ Oracle / SQLite 走折叠布局：物理名是 <c>waahdbltest_smoke_intro</c>，
    /// 按名读取要经过 <c>GetTable&lt;T&gt;()</c> / <c>GetTablesIn(schema, …)</c>。
    /// 『全部表按 schema』在折叠布局下构建期拒绝，这里单独断言。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DdlIntrospectionTests
    {
        private const string TableName = "smoke_intro";
        private const string ViewName = "smoke_intro_view";

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表结构_列_主键_唯一_默认值_注释(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable(BuildTable(engine));
                try
                {
                    TableDefinition def = db.Ddl.GetTable<DdlIntroScratch>();

                    Assert.Equal(PhysicalName(engine, TableName), def.Name);
                    Assert.Equal(ExpectedSchema(engine), def.Schema, true);
                    Assert.False(def.IsView);
                    Assert.Equal(5, def.Columns.Count);

                    TableColumnDefinition id = def.FindColumn("id");
                    Assert.NotNull(id);
                    Assert.Equal(1, id.Ordinal);
                    Assert.True(id.IsPrimary);
                    Assert.True(id.IsIdentity);
                    Assert.False(id.IsNullable);
                    Assert.False(string.IsNullOrEmpty(id.TypeName));
                    Assert.False(string.IsNullOrEmpty(id.DataType));

                    TableColumnDefinition name = def.FindColumn("name");
                    Assert.Equal(50, name.Length);
                    Assert.False(name.IsNullable);
                    Assert.Contains("50", name.DataType);
                    Assert.False(name.IsPrimary);

                    TableColumnDefinition amount = def.FindColumn("amount");
                    Assert.Equal(18, amount.Precision);
                    Assert.Equal(2, amount.Scale);
                    Assert.True(amount.IsNullable);
                    Assert.Contains("18", amount.DataType);
                    Assert.Contains("2", amount.DataType);

                    TableColumnDefinition note = def.FindColumn("note");
                    Assert.Equal(100, note.Length);
                    Assert.NotNull(note.DefaultValue);
                    Assert.Contains("n/a", note.DefaultValue);

                    TableColumnDefinition code = def.FindColumn("code");
                    Assert.True(code.IsUnique);
                    Assert.False(code.IsPrimary);

                    Assert.Single(def.PrimaryKey);
                    Assert.Equal("id", def.PrimaryKey[0]);

                    TableUniqueConstraint composite = FindComposite(def);
                    Assert.NotNull(composite);
                    Assert.Equal(2, composite.Columns.Count);
                    Assert.True(ContainsColumn(composite.Columns, "name"));
                    Assert.True(ContainsColumn(composite.Columns, "amount"));

                    if (engine != DbEngine.Sqlite)
                    {
                        Assert.Equal("intro table", def.Comment);
                        Assert.Equal("备注", note.Comment);
                    }
                    else
                    {
                        // SQLite 没有注释语法：建表时就不允许给，读回来必须是 null。
                        Assert.Null(def.Comment);
                        Assert.Null(note.Comment);
                    }
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 视图_按名读_与全部表视图的区分(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable(BuildTable(engine));
                try
                {
                    CreateView(engine, db);

                    TableDefinition view = db.Ddl.GetTable(ViewName, RealDbTargets.TestSchema);
                    Assert.True(view.IsView);
                    Assert.Equal(2, view.Columns.Count);
                    Assert.Empty(view.PrimaryKey);
                    Assert.Empty(view.UniqueConstraints);
                    Assert.NotNull(view.FindColumn("id"));
                    Assert.NotNull(view.FindColumn("name"));

                    if (IsFolded(engine))
                    {
                        // 折叠布局：schema 并进表名，「按 schema 取全部」构建期拒绝。
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.GetAllTables(RealDbTargets.TestSchema); });

                        ContainsByName(db.Ddl.GetAllViews(), PhysicalName(engine, ViewName));
                        DoesNotContainByName(db.Ddl.GetAllTables(), PhysicalName(engine, ViewName));
                    }
                    else
                    {
                        ContainsByName(
                            db.Ddl.GetAllViews(RealDbTargets.TestSchema),
                            PhysicalName(engine, ViewName));
                        DoesNotContainByName(
                            db.Ddl.GetAllTables(RealDbTargets.TestSchema),
                            PhysicalName(engine, ViewName));
                    }

                    ContainsByName(
                        db.Ddl.GetTablesIn(RealDbTargets.TestSchema, TableName),
                        PhysicalName(engine, TableName));
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 同步异步_读回一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                await db.Ddl.CreateTableAsync(BuildTable(engine));
                try
                {
                    TableDefinition sync = db.Ddl.GetTable<DdlIntroScratch>();
                    TableDefinition asyncDef = await db.Ddl.GetTableAsync<DdlIntroScratch>();
                    Assert.Equal(sync.Name, asyncDef.Name);
                    Assert.Equal(sync.Columns.Count, asyncDef.Columns.Count);
                    Assert.Equal(sync.PrimaryKey.Count, asyncDef.PrimaryKey.Count);
                    Assert.Equal(sync.UniqueConstraints.Count, asyncDef.UniqueConstraints.Count);

                    IList<TableDefinition> batch = await db.Ddl.GetTablesInAsync(
                        RealDbTargets.TestSchema, TableName);
                    Assert.Single(batch);
                    Assert.Equal(sync.Name, batch[0].Name);

                    IList<TableDefinition> byEntity = await db.Ddl.GetTablesForEntitiesAsync(
                        new List<Type> { typeof(DdlIntroScratch) });
                    Assert.Single(byEntity);
                    Assert.Equal(sync.Name, byEntity[0].Name);
                }
                finally
                {
                    await db.Ddl.DropTableAsync(
                        TableName, RealDbTargets.TestSchema);
                    DropViewIfExists(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 不存在的表_显式抛异常(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ddl.GetTable("no_such_intro_table", RealDbTargets.TestSchema); });
                Assert.Contains("no_such_intro_table", ex.Message);

                // 批量按名读取同样不许「少一个就少返回一个」。
                InvalidOperationException batch = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ddl.GetTables("no_such_intro_table"); });
                Assert.Contains("no_such_intro_table", batch.Message);

                InvalidOperationException asyncBatch = await Assert.ThrowsAsync<InvalidOperationException>(
                    delegate { return db.Ddl.GetTablesAsync("no_such_intro_table"); });
                Assert.Contains("no_such_intro_table", asyncBatch.Message);
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内读取结构_不受DDL事务守卫影响(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable(BuildTable(engine));
                try
                {
                    using (WaahDBLTransaction transaction = db.BeginTransaction())
                    {
                        TableDefinition def = db.Ddl.GetTable<DdlIntroScratch>();
                        Assert.Equal(5, def.Columns.Count);
                        transaction.Rollback();
                    }

                    // 回滚的是「当前事务」；读取结构本身没有写任何东西，表还在。
                    Assert.Equal(5, db.Ddl.GetTable<DdlIntroScratch>().Columns.Count);
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        // ───────────────────────── 建表定义 ─────────────────────────

        private static DdlTable BuildTable(DbEngine engine)
        {
            DdlTable table = new DdlTable();
            table.Name = TableName;
            table.Schema = RealDbTargets.TestSchema;
            if (engine != DbEngine.Sqlite)
            {
                table.Comment = "intro table";
            }

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = true;
            id.IsIdentity = true;
            id.IsNullable = false;
            table.Columns.Add(id);

            table.Columns.Add(TypedColumn("name", "VARCHAR(50)", false));
            table.Columns.Add(TypedColumn("amount", "DECIMAL(18,2)", true));

            DdlColumn note = TypedColumn("note", "VARCHAR(100)", true);
            note.DefaultSql = "'n/a'";
            if (engine != DbEngine.Sqlite)
            {
                note.Comment = "备注";
            }

            table.Columns.Add(note);

            DdlColumn code = TypedColumn("code", "VARCHAR(20)", false);
            code.IsUnique = true;
            table.Columns.Add(code);

            DdlUniqueConstraint unique = new DdlUniqueConstraint();
            unique.Name = "uq_smoke_intro_name_amount";
            unique.Columns = new List<string> { "name", "amount" };
            table.UniqueConstraints.Add(unique);

            return table;
        }

        private static DdlColumn TypedColumn(string name, string dbType, bool nullable)
        {
            DdlColumn column = new DdlColumn();
            column.Name = name;
            column.ClrType = typeof(string);
            column.DbType = dbType;
            column.IsNullable = nullable;
            return column;
        }

        private static void CreateView(DbEngine engine, WaahDBLContext db)
        {
            string source = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
            string view = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ViewName);
            db.Ado.ExecuteSql(
                "CREATE VIEW " + view + " AS SELECT "
                + RealDbTargets.Quote(engine, "id") + ", "
                + RealDbTargets.Quote(engine, "name")
                + " FROM " + source);
        }

        // ───────────────────────── 断言辅助 ─────────────────────────

        private static TableUniqueConstraint FindComposite(TableDefinition def)
        {
            for (int i = 0; i < def.UniqueConstraints.Count; i++)
            {
                if (def.UniqueConstraints[i].Columns.Count >= 2)
                {
                    return def.UniqueConstraints[i];
                }
            }

            return null;
        }

        private static bool ContainsColumn(IReadOnlyList<string> columns, string name)
        {
            for (int i = 0; i < columns.Count; i++)
            {
                if (string.Equals(columns[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static void ContainsByName(IList<TableDefinition> definitions, string name)
        {
            Assert.True(FindByName(definitions, name) != null, "结果里没有 " + name);
        }

        private static void DoesNotContainByName(IList<TableDefinition> definitions, string name)
        {
            Assert.True(FindByName(definitions, name) == null, "结果里不应出现 " + name);
        }

        private static TableDefinition FindByName(IList<TableDefinition> definitions, string name)
        {
            for (int i = 0; i < definitions.Count; i++)
            {
                if (string.Equals(definitions[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return definitions[i];
                }
            }

            return null;
        }

        private static bool IsFolded(DbEngine engine)
        {
            return engine == DbEngine.Oracle || engine == DbEngine.Sqlite;
        }

        private static string PhysicalName(DbEngine engine, string logicalName)
        {
            return IsFolded(engine) ? RealDbTargets.TestSchema + "_" + logicalName : logicalName;
        }

        private static string ExpectedSchema(DbEngine engine)
        {
            // Oracle 的 owner 是大写 SQLSHARPTEST；断言用忽略大小写。
            // Oracle 的当前用户 schema 名在数据字典里是大写 SQLSHARPTEST（见 RealDbTargets.OracleSchema）。
            if (engine == DbEngine.Oracle)
            {
                return RealDbTargets.OracleSchema;
            }

            return engine == DbEngine.Sqlite ? "main" : RealDbTargets.TestSchema;
        }

        // ───────────────────────── 清理 ─────────────────────────

        private static void DropAll(DbEngine engine, WaahDBLContext db)
        {
            DropViewIfExists(engine, db);
            DropTableIfExists(engine, db);
        }

        private static void DropViewIfExists(DbEngine engine, WaahDBLContext db)
        {
            string view = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ViewName);

            if (engine == DbEngine.Oracle)
            {
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'DROP VIEW \"waahdbltest_smoke_intro_view\"';"
                    + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                return;
            }

            db.Ado.ExecuteSql("DROP VIEW IF EXISTS " + view);
        }

        private static void DropTableIfExists(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_intro\"';"
                    + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                return;
            }

            db.Ado.ExecuteSql(
                "DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
        }
    }

    /// <summary>表结构读取专用实体（与 smoke_intro 对应）。</summary>
    [Table("smoke_intro", Schema = RealDbTargets.TestSchema)]
    public class DdlIntroScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 2)]
        public decimal Amount { get; set; }

        [Column(Name = "note", Length = 100)]
        public string Note { get; set; }

        [Column(Name = "code", Length = 20)]
        public string Code { get; set; }
    }
}
