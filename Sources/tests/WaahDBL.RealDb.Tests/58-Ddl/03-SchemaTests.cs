using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using WaahDBL.Schema;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D366：五引擎 Schema 只读 / 比对真库用例</b> —— 表存在性、列读取、索引读取（含 DESC）、
    /// <c>CompareEntity</c> 的列 / 主键 / 索引差异。
    /// <para>
    /// 这里<b>只读不写</b>：建表与索引用既有 <c>db.Ddl</c>，<c>db.Schema</c> 只做检查与比对，
    /// 不执行任何 diff。视图明确不算普通表（<c>TableExists</c> 为 false、索引为空）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DdlSchemaTests
    {
        private const string TableName = "smoke_schema";
        private const string ViewName = "smoke_schema_view";

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表与列_存在性_主键_自增_注释(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable<DdlSchemaScratch>();
                try
                {
                    Assert.True(db.Schema.TableExists(TableName, RealDbTargets.TestSchema));
                    Assert.True(db.Schema.TableExists<DdlSchemaScratch>());
                    Assert.False(db.Schema.TableExists("no_such_schema_table", RealDbTargets.TestSchema));

                    Assert.True(db.Schema.ColumnExists(TableName, "id", RealDbTargets.TestSchema));
                    Assert.False(db.Schema.ColumnExists(TableName, "missing_col", RealDbTargets.TestSchema));
                    Assert.True(db.Schema.ColumnExists<DdlSchemaScratch>("name"));

                    IReadOnlyList<TableColumnDefinition> columns =
                        db.Schema.GetColumns(TableName, RealDbTargets.TestSchema);
                    Assert.Equal(3, columns.Count);
                    Assert.Equal("id", columns[0].Name);
                    Assert.True(columns[0].IsPrimary);
                    Assert.True(columns[0].IsIdentity);
                    Assert.Equal(1, columns[0].Ordinal);

                    TableColumnDefinition name =
                        db.Schema.GetColumn(TableName, "name", RealDbTargets.TestSchema);
                    Assert.True(name.IsNullable);
                    if (engine == DbEngine.Sqlite)
                    {
                        // SQLite 把 string 映射成 TEXT，不保留长度。
                        Assert.Null(name.Length);
                    }
                    else
                    {
                        Assert.Equal(50, name.Length);
                    }

                    TableColumnDefinition amount =
                        db.Schema.GetColumn(TableName, "amount", RealDbTargets.TestSchema);
                    Assert.True(amount.IsNullable);
                    if (engine != DbEngine.Sqlite)
                    {
                        // SQLite 把 decimal 映射成 REAL，目录里没有精度 / 小数位可读。
                        Assert.Equal(18, amount.Precision);
                        Assert.Equal(2, amount.Scale);
                    }

                    Assert.Equal(new[] { "id" }, db.Schema.GetPrimaryKeys(
                        TableName, RealDbTargets.TestSchema));
                    Assert.Equal(new[] { "id" }, db.Schema.GetIdentityColumns(
                        TableName, RealDbTargets.TestSchema));
                    Assert.Null(db.Schema.GetTableComment(TableName, RealDbTargets.TestSchema));

                    Assert.Equal(3, db.Schema.GetColumns<DdlSchemaScratch>().Count);
                    Assert.Equal(new[] { "id" }, db.Schema.GetPrimaryKeys<DdlSchemaScratch>());
                    Assert.Equal(new[] { "id" }, db.Schema.GetIdentityColumns<DdlSchemaScratch>());
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 索引_读取_唯一_列顺序_DESC_五家全读(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable<DdlSchemaScratch>();
                try
                {
                    CreateIndex(db, "ix_schema_pair", false, "name", "amount");
                    CreateIndex(db, "ux_schema_amount", true, "amount");
                    CreateDescendingIndex(engine, db, "ix_schema_desc", "name");

                    // D390 起 Oracle 的 DESC（FUNCTION-BASED NORMAL）也读得回来：五家都应有 3 条。
                    int expectedCount = 3;

                    IList<TableIndexDefinition> indexes =
                        db.Schema.GetIndexes(TableName, RealDbTargets.TestSchema);
                    Assert.Equal(expectedCount, indexes.Count);
                    Assert.True(db.Schema.IndexExists(
                        TableName, "ix_schema_pair", RealDbTargets.TestSchema));
                    Assert.False(db.Schema.IndexExists(
                        TableName, "ix_schema_missing", RealDbTargets.TestSchema));

                    TableIndexDefinition pair = db.Schema.GetIndex(
                        TableName, "ix_schema_pair", RealDbTargets.TestSchema);
                    Assert.False(pair.IsUnique);
                    Assert.Equal(2, pair.Columns.Count);
                    Assert.Equal("name", pair.Columns[0].Name);
                    Assert.Equal("amount", pair.Columns[1].Name);
                    Assert.False(pair.Columns[0].Descending);

                    IReadOnlyList<TableIndexColumnDefinition> pairColumns =
                        db.Schema.GetIndexColumns(
                            TableName, "ix_schema_pair", RealDbTargets.TestSchema);
                    Assert.Equal("name", pairColumns[0].Name);
                    Assert.Equal("amount", pairColumns[1].Name);

                    TableIndexDefinition unique = db.Schema.GetIndex(
                        TableName, "ux_schema_amount", RealDbTargets.TestSchema);
                    Assert.True(unique.IsUnique);
                    Assert.Single(unique.Columns);

                    TableIndexDefinition descending = db.Schema.GetIndex(
                        TableName, "ix_schema_desc", RealDbTargets.TestSchema);
                    Assert.Single(descending.Columns);
                    Assert.Equal("name", descending.Columns[0].Name);
                    Assert.Null(descending.Columns[0].Expression);
                    Assert.True(descending.Columns[0].Descending);

                    // 实体快捷与按名读取一致。
                    Assert.Equal(expectedCount, db.Schema.GetIndexes<DdlSchemaScratch>().Count);
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 比较_一致_多余列_缺列_类型差异_主键差异(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable<DdlSchemaScratch>();
                try
                {
                    SchemaComparison same = db.Schema.CompareEntity<DdlSchemaScratch>();
                    Assert.True(same.IsSame, same.ToString());
                    Assert.True(same.PrimaryKeyMatches);
                    Assert.False(same.IndexesCompared);
                    Assert.Empty(same.ActualIndexes);

                    DdlColumn extra = new DdlColumn();
                    extra.Name = "extra_col";
                    extra.ClrType = typeof(int);
                    extra.IsNullable = true;
                    db.Ddl.AddColumn(TableName, extra, RealDbTargets.TestSchema);

                    SchemaComparison withExtra = db.Schema.CompareEntity<DdlSchemaScratch>();
                    Assert.False(withExtra.IsSame);
                    AssertColumn(withExtra, "extra_col", SchemaDifferenceKind.Extra);

                    // 恢复成实体建表的结构，再验证「一致性」不是一次性的假象。
                    db.Ddl.DropTable(TableName, RealDbTargets.TestSchema);
                    db.Ddl.CreateTable<DdlSchemaScratch>();
                    Assert.True(db.Schema.CompareEntity<DdlSchemaScratch>().IsSame);

                    // 缺列 + 类型 / 可空性差异 + 主键一致。
                    db.Ddl.DropTable(TableName, RealDbTargets.TestSchema);
                    db.Ddl.CreateTable(BuildPartialTable(true));
                    SchemaComparison partial = db.Schema.CompareEntity<DdlSchemaScratch>();
                    Assert.False(partial.IsSame);
                    AssertColumn(partial, "amount", SchemaDifferenceKind.Missing);
                    SchemaColumnDifference name = AssertColumn(
                        partial, "name", SchemaDifferenceKind.Different);
                    Assert.Contains(name.Details, d => d.IndexOf("可空性", StringComparison.Ordinal) >= 0);
                    Assert.True(partial.PrimaryKeyMatches);

                    // 主键缺失：id 既不是主键也不是自增。
                    db.Ddl.DropTable(TableName, RealDbTargets.TestSchema);
                    db.Ddl.CreateTable(BuildPartialTable(false));
                    SchemaComparison noKey = db.Schema.CompareEntity<DdlSchemaScratch>();
                    Assert.False(noKey.PrimaryKeyMatches);
                    Assert.Equal(new[] { "id" }, noKey.ExpectedPrimaryKey);
                    Assert.Empty(noKey.ActualPrimaryKey);
                    AssertColumn(noKey, "id", SchemaDifferenceKind.Different);
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 比较_索引_缺索引_不一致_多余(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable<DdlSchemaScratch>();
                try
                {
                    CreateIndex(db, "ix_schema_pair", false, "name", "amount");

                    SchemaComparison notCompared = db.Schema.CompareEntity<DdlSchemaScratch>();
                    Assert.True(notCompared.IsSame);
                    Assert.False(notCompared.IndexesCompared);
                    Assert.Single(notCompared.ActualIndexes);

                    SchemaCompareOptions match = new SchemaCompareOptions();
                    match.Indexes = new List<DdlIndex> { DesiredIndex("ix_schema_pair", false, "name", "amount") };
                    SchemaComparison matched = db.Schema.CompareEntity<DdlSchemaScratch>(match);
                    Assert.True(matched.IsSame, matched.ToString());
                    Assert.True(matched.IndexesCompared);
                    Assert.Empty(matched.Indexes);

                    SchemaCompareOptions unique = new SchemaCompareOptions();
                    unique.Indexes = new List<DdlIndex> { DesiredIndex("ix_schema_pair", true, "name", "amount") };
                    SchemaComparison uniqueDiff = db.Schema.CompareEntity<DdlSchemaScratch>(unique);
                    Assert.False(uniqueDiff.IsSame);
                    SchemaIndexDifference changed = AssertIndex(
                        uniqueDiff, "ix_schema_pair", SchemaDifferenceKind.Different);
                    Assert.Contains(changed.Details, d => d.IndexOf("唯一", StringComparison.Ordinal) >= 0);

                    SchemaCompareOptions missing = new SchemaCompareOptions();
                    missing.Indexes = new List<DdlIndex> { DesiredIndex("ix_schema_missing", false, "name") };
                    SchemaComparison missingDiff = db.Schema.CompareEntity<DdlSchemaScratch>(missing);
                    AssertIndex(missingDiff, "ix_schema_missing", SchemaDifferenceKind.Missing);

                    SchemaCompareOptions extra = new SchemaCompareOptions();
                    extra.Indexes = new List<DdlIndex>();
                    SchemaComparison extraDiff = db.Schema.CompareEntity<DdlSchemaScratch>(extra);
                    Assert.False(extraDiff.IsSame);
                    AssertIndex(extraDiff, "ix_schema_pair", SchemaDifferenceKind.Extra);

                    extra.IgnoreExtraIndexes = true;
                    SchemaComparison ignored = db.Schema.CompareEntity<DdlSchemaScratch>(extra);
                    Assert.True(ignored.IsSame, ignored.ToString());
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>D368：索引比对必须比方向</b>。
        /// <para>
        /// 读侧 <c>Descending</c> 从 D366 起就读得到，但比对只比列名 —— 「期望 <c>name DESC</c>、
        /// 实际 <c>name ASC</c>」会判成 <c>IsSame == true</c>，用户以为索引对上了。方向错不影响
        /// 结果正确性，却决定 <c>ORDER BY name DESC</c> 能不能走进索引、<c>LIMIT n</c> 取到哪一头。
        /// </para>
        /// <para>
        /// <b>Oracle 跳过</b>：它把 DESC 索引登记为 FUNCTION-BASED，本库按边界排除，
        /// <see cref="WaahDBL.Schema.SchemaApi.GetIndexes"/> 读不到那条索引（<c>Missing</c> 而不是 <c>Different</c>），
        /// 用它会测到另一件事。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 比较_索引方向_升降不同算差异(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable<DdlSchemaScratch>();
                try
                {
                    // 实际建的是降序索引。
                    CreateDescendingIndex(engine, db, "ix_schema_dir", "name");

                    // ① 期望也降序 ⇒ 一致。
                    SchemaCompareOptions sameDir = new SchemaCompareOptions();
                    sameDir.Indexes = new List<DdlIndex>
                    {
                        DesiredIndex("ix_schema_dir", false, new DdlIndexColumn("name", true))
                    };
                    SchemaComparison matched = db.Schema.CompareEntity<DdlSchemaScratch>(sameDir);
                    Assert.True(matched.IsSame, matched.ToString());
                    Assert.Empty(matched.Indexes);

                    // ② 期望升序 ⇒ 必须算差异，且报文里带得出方向。
                    SchemaCompareOptions wrongDir = new SchemaCompareOptions();
                    wrongDir.Indexes = new List<DdlIndex>
                    {
                        DesiredIndex("ix_schema_dir", false, new DdlIndexColumn("name", false))
                    };
                    SchemaComparison diff = db.Schema.CompareEntity<DdlSchemaScratch>(wrongDir);
                    Assert.False(diff.IsSame);
                    SchemaIndexDifference changed = AssertIndex(
                        diff, "ix_schema_dir", SchemaDifferenceKind.Different);
                    // 两侧都必须写明方向 —— 只写名字的话用户看不出差在哪。
                    Assert.Contains(changed.Details, d => d.IndexOf("DESC", StringComparison.Ordinal) >= 0);
                    Assert.Contains(changed.Details, d => d.IndexOf("ASC", StringComparison.Ordinal) >= 0);
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 视图_不算普通表_列可读_索引为空(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable<DdlSchemaScratch>();
                try
                {
                    CreateView(engine, db);

                    Assert.False(db.Schema.TableExists(ViewName, RealDbTargets.TestSchema));
                    Assert.Equal(2, db.Schema.GetColumns(ViewName, RealDbTargets.TestSchema).Count);
                    Assert.Empty(db.Schema.GetIndexes(ViewName, RealDbTargets.TestSchema));
                    Assert.False(db.Schema.IndexExists(
                        ViewName, "ix_schema_any", RealDbTargets.TestSchema));

                    TableDefinition view = db.Ddl.GetTable(ViewName, RealDbTargets.TestSchema);
                    Assert.True(view.IsView);
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 同步异步_读取与比较一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                await db.Ddl.CreateTableAsync<DdlSchemaScratch>();
                try
                {
                    Assert.Equal(
                        db.Schema.TableExists(TableName, RealDbTargets.TestSchema),
                        await db.Schema.TableExistsAsync(TableName, RealDbTargets.TestSchema));

                    IReadOnlyList<TableColumnDefinition> syncColumns =
                        db.Schema.GetColumns(TableName, RealDbTargets.TestSchema);
                    IReadOnlyList<TableColumnDefinition> asyncColumns =
                        await db.Schema.GetColumnsAsync(TableName, RealDbTargets.TestSchema);
                    Assert.Equal(syncColumns.Count, asyncColumns.Count);
                    for (int i = 0; i < syncColumns.Count; i++)
                    {
                        Assert.Equal(syncColumns[i].Name, asyncColumns[i].Name);
                        Assert.Equal(syncColumns[i].IsNullable, asyncColumns[i].IsNullable);
                    }

                    Assert.Equal(
                        db.Schema.GetIndexes<DdlSchemaScratch>().Count,
                        (await db.Schema.GetIndexesAsync<DdlSchemaScratch>()).Count);

                    SchemaComparison sync = db.Schema.CompareEntity<DdlSchemaScratch>();
                    SchemaComparison asyncComparison =
                        await db.Schema.CompareEntityAsync<DdlSchemaScratch>();
                    Assert.Equal(sync.IsSame, asyncComparison.IsSame);
                    Assert.Equal(sync.Columns.Count, asyncComparison.Columns.Count);
                    Assert.Equal(sync.PrimaryKeyMatches, asyncComparison.PrimaryKeyMatches);
                    Assert.Equal(sync.ActualIndexes.Count, asyncComparison.ActualIndexes.Count);
                }
                finally
                {
                    await db.Ddl.DropTableAsync(TableName, RealDbTargets.TestSchema);
                    DropViewIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 建表 / 建索引 ─────────────────────────

        private static DdlTable BuildPartialTable(bool withPrimaryKey)
        {
            DdlTable table = new DdlTable();
            table.Name = TableName;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = withPrimaryKey;
            id.IsIdentity = withPrimaryKey;
            id.IsNullable = false;
            table.Columns.Add(id);

            DdlColumn name = new DdlColumn();
            name.Name = "name";
            name.DbType = "VARCHAR(100)";
            name.IsNullable = false;
            table.Columns.Add(name);

            return table;
        }

        private static void CreateIndex(WaahDBLContext db, string name, bool unique, params string[] columns)
        {
            DdlIndex index = new DdlIndex();
            index.Name = name;
            index.IsUnique = unique;
            index.Columns = ToIndexColumns(columns);
            db.Ddl.CreateIndex(TableName, index, RealDbTargets.TestSchema);
        }

        /// <summary>
        /// <c>params string[]</c> 到 <c>IList&lt;DdlIndexColumn&gt;</c> 的桥（D368 起列上带方向）。
        /// 一律升序 —— 降序索引由 <see cref="CreateDescendingIndex"/> 用裸 SQL 建，因为
        /// 「读侧读得出方向」与「写侧写得出方向」是两条独立链路，测试要分开钉。
        /// </summary>
        private static List<DdlIndexColumn> ToIndexColumns(params string[] columns)
        {
            List<DdlIndexColumn> result = new List<DdlIndexColumn>(columns.Length);
            for (int i = 0; i < columns.Length; i++)
            {
                result.Add(new DdlIndexColumn(columns[i]));
            }

            return result;
        }

        private static void CreateDescendingIndex(
            DbEngine engine, WaahDBLContext db, string name, string column)
        {
            db.Ado.ExecuteSql(
                "CREATE INDEX " + RealDbTargets.Quote(engine, name)
                + " ON " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName)
                + " (" + RealDbTargets.Quote(engine, column) + " DESC)");
        }

        private static DdlIndex DesiredIndex(string name, bool unique, params string[] columns)
        {
            DdlIndex index = new DdlIndex();
            index.Name = name;
            index.IsUnique = unique;
            index.Columns = ToIndexColumns(columns);
            return index;
        }

        /// <summary>期望索引，列上带方向（D368）—— 用来钉「比对必须比方向」。</summary>
        private static DdlIndex DesiredIndex(string name, bool unique, params DdlIndexColumn[] columns)
        {
            DdlIndex index = new DdlIndex();
            index.Name = name;
            index.IsUnique = unique;
            index.Columns = new List<DdlIndexColumn>(columns);
            return index;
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

        private static SchemaColumnDifference AssertColumn(
            SchemaComparison comparison, string name, SchemaDifferenceKind kind)
        {
            for (int i = 0; i < comparison.Columns.Count; i++)
            {
                if (string.Equals(comparison.Columns[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    Assert.Equal(kind, comparison.Columns[i].Kind);
                    return comparison.Columns[i];
                }
            }

            Assert.Fail("比对结果里没有列 " + name + "。\n" + comparison);
            return null;
        }

        private static SchemaIndexDifference AssertIndex(
            SchemaComparison comparison, string name, SchemaDifferenceKind kind)
        {
            for (int i = 0; i < comparison.Indexes.Count; i++)
            {
                if (string.Equals(comparison.Indexes[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    Assert.Equal(kind, comparison.Indexes[i].Kind);
                    return comparison.Indexes[i];
                }
            }

            Assert.Fail("比对结果里没有索引 " + name + "。\n" + comparison);
            return null;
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
                    "BEGIN EXECUTE IMMEDIATE 'DROP VIEW \"waahdbltest_smoke_schema_view\"';"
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
                    "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_schema\"';"
                    + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                return;
            }

            db.Ado.ExecuteSql(
                "DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
        }
    }

    /// <summary>Schema 只读 / 比对专用实体。</summary>
    [Table("smoke_schema", Schema = RealDbTargets.TestSchema)]
    public class DdlSchemaScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50, IsNullable = true)]
        public string Name { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 2, IsNullable = true)]
        public decimal? Amount { get; set; }
    }
}
