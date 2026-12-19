using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D374：表结构读取补外键与 CHECK —— 五引擎真库验证</b>。
    /// <para>
    /// 读侧的价值全在「<b>目录里到底有什么</b>」：五家的目录视图完全不同（<c>sys.foreign_keys</c> /
    /// <c>pg_constraint</c> / <c>KEY_COLUMN_USAGE</c> / <c>ALL_CONS_COLUMNS</c> / <c>PRAGMA</c>），
    /// 渲染层断言只能证明「SQL 里出现了某个名字」，证明不了取回的值对。
    /// </para>
    /// <para>
    /// ★ <b>本文件有两条「探测型」断言</b>，它们是专门用来暴露目录坑的：
    /// </para>
    /// <list type="number">
    /// <item>Oracle 的 <c>NOT NULL</c> 在 <c>ALL_CONSTRAINTS</c> 里是 type='C' 的影子约束 ——
    /// 若查询不过滤，读回来的 CHECK 列表会混进一堆 <c>"col" IS NOT NULL</c>。
    /// 这里建了两列 NOT NULL，断言 CHECK <b>只有一条</b>且不含 <c>IS NOT NULL</c>；</item>
    /// <item>SQLite 的匿名外键（<c>PRAGMA foreign_key_list</c> 不给名字）靠 ordinal 回退切分，
    /// 所以外键断言<b>不要求</b>名字，只要求列与方向对。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ForeignKeyCheckIntrospectionTests
    {
        private const string ChildTable = "smoke_fkread";
        private const string ParentTable = "smoke_fkread_parent";
        private const string ViewName = "smoke_fkread_view";

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 外键_读回列与方向与ONDELETE(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable(BuildParentTable());
                db.Ddl.CreateTable(BuildChildTable(engine));
                try
                {
                    TableDefinition def = db.Ddl.GetTable(ChildTable, RealDbTargets.TestSchema);

                    // ★ 两条外键，且都指向同一张父表：SQLite 不给外键名，核心层只能靠
                    //   「目录顺序 + ordinal 回退」切分；如果切错，两条会被并成一条 4 列的假外键。
                    Assert.Equal(2, def.ForeignKeys.Count);

                    TableForeignKey cascade = FindByColumn(def, "parent_id");
                    Assert.NotNull(cascade);
                    Assert.Single(cascade.Columns);
                    Assert.Equal("parent_id", cascade.Columns[0], true);
                    Assert.Equal(PhysicalName(engine, ParentTable), cascade.ReferencedTable, true);
                    Assert.Equal(ExpectedSchema(engine), cascade.ReferencedSchema, true);

                    Assert.Single(cascade.ReferencedColumns);
                    Assert.Equal("id", cascade.ReferencedColumns[0], true);

                    // ON DELETE CASCADE 是建表时写的，读回来必须还是它（不是 None）。
                    Assert.Equal(DdlReferentialAction.Cascade, cascade.OnDelete);

                    // 第二条没写 ON DELETE ⇒ None（目录里的 NO ACTION 也归 None）。
                    TableForeignKey plain = FindByColumn(def, "parent2_id");
                    Assert.NotNull(plain);
                    Assert.Equal(PhysicalName(engine, ParentTable), plain.ReferencedTable, true);
                    Assert.Equal(DdlReferentialAction.None, plain.OnDelete);

                    if (engine == DbEngine.Sqlite)
                    {
                        // SQLite 不保存外键名 ⇒ 不编假名（编了按名删就会失败）。
                        Assert.Null(cascade.Name);
                        Assert.Null(plain.Name);
                    }
                    else
                    {
                        Assert.Equal("FK_SMOKE_FKREAD", cascade.Name, true);
                        Assert.Equal("FK_SMOKE_FKREAD2", plain.Name, true);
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
        public void 检查约束_读回表达式_且NOT_NULL不混进来(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable(BuildParentTable());
                db.Ddl.CreateTable(BuildChildTable(engine));
                try
                {
                    TableDefinition def = db.Ddl.GetTable(ChildTable, RealDbTargets.TestSchema);

                    if (engine == DbEngine.Sqlite)
                    {
                        // SQLite 把 CHECK 只存在建表文本里：读不到就必须是「空 + 明说读不到」。
                        Assert.Empty(def.CheckConstraints);
                        return;
                    }

                    // parent_id 与 qty 都是 NOT NULL：Oracle 若把 NOT NULL 当成 CHECK 吐出来，
                    //   这里会变成 3 条而不是 1 条。
                    Assert.Single(def.CheckConstraints);
                    TableCheckConstraint check = def.CheckConstraints[0];

                    Assert.Contains("qty", check.Expression, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("IS NOT NULL", check.Expression, StringComparison.OrdinalIgnoreCase);
                    Assert.False(string.IsNullOrEmpty(check.Name));
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 外键与CHECK_同步异步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                await db.Ddl.CreateTableAsync(BuildParentTable()).ConfigureAwait(false);
                await db.Ddl.CreateTableAsync(BuildChildTable(engine)).ConfigureAwait(false);
                try
                {
                    TableDefinition sync = db.Ddl.GetTable(ChildTable, RealDbTargets.TestSchema);
                    TableDefinition asyncDef = await db.Ddl
                        .GetTableAsync(ChildTable, RealDbTargets.TestSchema).ConfigureAwait(false);

                    Assert.Equal(sync.ForeignKeys.Count, asyncDef.ForeignKeys.Count);
                    Assert.Equal(sync.CheckConstraints.Count, asyncDef.CheckConstraints.Count);

                    // 逐项比对值，不只比条数：异步读器是另一份代码（P-01 的高发区）。
                    for (int i = 0; i < sync.ForeignKeys.Count; i++)
                    {
                        Assert.Equal(sync.ForeignKeys[i].Name, asyncDef.ForeignKeys[i].Name);
                        Assert.Equal(sync.ForeignKeys[i].ReferencedTable, asyncDef.ForeignKeys[i].ReferencedTable);
                        Assert.Equal(sync.ForeignKeys[i].OnDelete, asyncDef.ForeignKeys[i].OnDelete);
                    }

                    for (int i = 0; i < sync.CheckConstraints.Count; i++)
                    {
                        Assert.Equal(sync.CheckConstraints[i].Expression, asyncDef.CheckConstraints[i].Expression);
                    }
                }
                finally
                {
                    await db.Ddl.DropTableAsync(ChildTable, RealDbTargets.TestSchema).ConfigureAwait(false);
                    await db.Ddl.DropTableAsync(ParentTable, RealDbTargets.TestSchema).ConfigureAwait(false);
                    DropViewIfExists(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 视图_没有外键也没有CHECK(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                db.Ddl.CreateTable(BuildParentTable());
                db.Ddl.CreateTable(BuildChildTable(engine));
                try
                {
                    db.Ado.ExecuteSql(
                        "CREATE VIEW " + ViewRel(engine) + " AS SELECT "
                        + RealDbTargets.Quote(engine, "id") + ", "
                        + RealDbTargets.Quote(engine, "qty")
                        + " FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ChildTable));

                    TableDefinition view = db.Ddl.GetTable(ViewName, RealDbTargets.TestSchema);
                    Assert.True(view.IsView);
                    Assert.Empty(view.ForeignKeys);
                    Assert.Empty(view.CheckConstraints);
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        // ───────────────────────── 建表定义 ─────────────────────────

        private static DdlTable BuildParentTable()
        {
            DdlTable table = new DdlTable();
            table.Name = ParentTable;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = true;
            id.IsNullable = false;
            table.Columns.Add(id);

            return table;
        }

        private static DdlTable BuildChildTable(DbEngine engine)
        {
            DdlTable table = new DdlTable();
            table.Name = ChildTable;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsNullable = false;
            table.Columns.Add(id);

            // NOT NULL 两列：Oracle 的 NOT NULL 是 type='C' 的影子约束，专门用它们探测。
            DdlColumn parentId = new DdlColumn();
            parentId.Name = "parent_id";
            parentId.ClrType = typeof(int);
            parentId.IsNullable = false;
            table.Columns.Add(parentId);

            DdlColumn parent2Id = new DdlColumn();
            parent2Id.Name = "parent2_id";
            parent2Id.ClrType = typeof(int);
            parent2Id.IsNullable = false;
            table.Columns.Add(parent2Id);

            DdlColumn qty = new DdlColumn();
            qty.Name = "qty";
            qty.ClrType = typeof(int);
            qty.IsNullable = false;
            qty.Check = CheckExpr(engine);
            table.Columns.Add(qty);

            DdlColumn note = new DdlColumn();
            note.Name = "note";
            note.ClrType = typeof(string);
            note.Length = 50;
            note.IsNullable = true;
            table.Columns.Add(note);

            DdlForeignKey foreignKey = new DdlForeignKey();
            foreignKey.Name = "FK_SMOKE_FKREAD";
            foreignKey.Columns = new string[] { "parent_id" };
            foreignKey.ReferencedSchema = RealDbTargets.TestSchema;
            foreignKey.ReferencedTable = ParentTable;
            foreignKey.ReferencedColumns = new string[] { "id" };
            foreignKey.OnDelete = DdlReferentialAction.Cascade;
            table.ForeignKeys.Add(foreignKey);

            // 第二条外键：指向同一张父表、不写 ON DELETE —— 既测多外键不合并，也测 None 的映射。
            DdlForeignKey second = new DdlForeignKey();
            second.Name = "FK_SMOKE_FKREAD2";
            second.Columns = new string[] { "parent2_id" };
            second.ReferencedSchema = RealDbTargets.TestSchema;
            second.ReferencedTable = ParentTable;
            second.ReferencedColumns = new string[] { "id" };
            table.ForeignKeys.Add(second);

            return table;
        }

        private static TableForeignKey FindByColumn(TableDefinition def, string column)
        {
            for (int i = 0; i < def.ForeignKeys.Count; i++)
            {
                for (int c = 0; c < def.ForeignKeys[i].Columns.Count; c++)
                {
                    if (string.Equals(def.ForeignKeys[i].Columns[c], column, StringComparison.OrdinalIgnoreCase))
                    {
                        return def.ForeignKeys[i];
                    }
                }
            }

            return null;
        }

        /// <summary>CHECK 表达式里的列名引用符按方言给（Oracle 会折成大写，见 D371）。</summary>
        private static string CheckExpr(DbEngine engine)
        {
            return engine == DbEngine.Oracle ? "\"qty\" > 0" : "qty > 0";
        }

        // ───────────────────────── 目录事实 ─────────────────────────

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
            // Oracle 的当前用户 schema 名在数据字典里是大写 SQLSHARPTEST（见 RealDbTargets.OracleSchema）。
            if (engine == DbEngine.Oracle)
            {
                return RealDbTargets.OracleSchema;
            }

            return engine == DbEngine.Sqlite ? "main" : RealDbTargets.TestSchema;
        }

        private static string ViewRel(DbEngine engine)
        {
            return IsFolded(engine)
                ? RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_" + ViewName)
                : RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ViewName);
        }

        // ───────────────────────── 清理 ─────────────────────────

        /// <summary>先删子表再删父表：外键在，顺序反了会被挡住；视图先删。</summary>
        private static void DropAll(DbEngine engine, WaahDBLContext db)
        {
            DropViewIfExists(engine, db);
            DropTable(engine, db, ChildTable);
            DropTable(engine, db, ParentTable);
        }

        private static void DropViewIfExists(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'DROP VIEW \""
                    + RealDbTargets.TestSchema + "_" + ViewName + "\"';"
                    + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                return;
            }

            db.Ado.ExecuteSql("DROP VIEW IF EXISTS " + ViewRel(engine));
        }

        private static void DropTable(DbEngine engine, WaahDBLContext db, string table)
        {
            if (engine == DbEngine.Oracle)
            {
                DropOracleTable(db, RealDbTargets.TestSchema + "_" + table);
                DropOracleTable(db, table);
                return;
            }

            if (engine == DbEngine.Sqlite)
            {
                db.Ado.ExecuteSql(
                    "DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_" + table));
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, table));
        }

        private static void DropOracleTable(WaahDBLContext db, string physicalName)
        {
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\" CASCADE CONSTRAINTS';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }
    }
}
