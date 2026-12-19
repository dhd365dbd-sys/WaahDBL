using System;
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
    /// <b>D373：事后增删唯一 / 外键 / 检查约束 —— 五引擎真库验证</b>
    /// （SQLite 六项全部构建期否决，本文件用 <c>AssertSqliteRefuses</c> 逐项钉住）。
    /// <para>
    /// <b>为什么必须跑真库</b>：这三样在渲染层都只是一句 <c>ALTER TABLE … ADD CONSTRAINT</c>，
    /// 但「约束真的生效了」只有<b>违反一次被拒</b>才能证明；「真的删掉了」只有
    /// <b>同样的违规又能写进去</b>才能证明。渲染对 ≠ 生效。
    /// </para>
    /// <para>
    /// <b>反过来也要证明「加之前确实没有」</b>：每条用例先写一条<b>违规数据</b>并断言成功 ——
    /// 否则「加完插入失败」可能本来就是这个库的另一种限制，用例会假绿。
    /// </para>
    /// <para>
    /// <b>MySQL 的删法是方言差异的现场证据</b>：唯一约束走 <c>DROP INDEX</c>、外键走
    /// <c>DROP FOREIGN KEY</c>、CHECK 走 <c>DROP CHECK</c> —— 三条都不是 <c>DROP CONSTRAINT</c>。
    /// 用例按公共 API 调用，但默认命名与删除都能成功，才说明名字真的落库了。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ConstraintAlterTests
    {
        private const string TableName = "smoke_ca";
        private const string ParentTable = "smoke_ca_parent";
        private const string ChildTable = "smoke_ca_child";

        // ───────────────────────── 唯一约束 ─────────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事后加唯一约束_重复插入被拒绝_删除后又能插(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    // 先证明「加之前没有唯一约束」：同一 code 插两次都成功。
                    Insert(db, 1, "a", 5);
                    Insert(db, 2, "a", 6);

                    // 但这两行重复值会让 ADD UNIQUE 本身失败（数据库要建唯一索引）——
                    //   删掉一条，只留下「确实没有约束」这个结论。
                    db.Delete<AlterScratch>().Where(x => x.Id == 2).Execute();

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    db.Ddl.AddUniqueConstraint(
                        TableName, new string[] { "code" }, "UQ_SMOKE_CODE", RealDbTargets.TestSchema);

                    // 约束真的生效：重复 code 必须被拒绝。
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 3, "a", 7); });

                    // 按同一个名字删掉 —— MySQL 这里走的是 DROP INDEX，名字对不上就删不掉。
                    db.Ddl.DropUniqueConstraint(TableName, "UQ_SMOKE_CODE", RealDbTargets.TestSchema);

                    Insert(db, 3, "a", 7);
                    Assert.Equal(2L, db.From<AlterScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 默认名 <c>UQ_&lt;表&gt;_&lt;首列&gt;</c> 与建表口同一口径：加的时候不传名字，
        /// 删的时候按这个可预测的名字删 —— 能删掉就说明两边算的是同一个名字。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 唯一约束_默认名加删都能对上(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());
                    Insert(db, 1, "a", 5);

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    db.Ddl.AddUniqueConstraint(
                        TableName, new string[] { "code" }, null, RealDbTargets.TestSchema);
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 2, "a", 6); });

                    db.Ddl.DropUniqueConstraint(
                        TableName, "UQ_" + TableName + "_code", RealDbTargets.TestSchema);

                    Insert(db, 2, "a", 6);
                    Assert.Equal(2L, db.From<AlterScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 外键 ─────────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事后加外键_孤儿行被拒绝_删除后又能插(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildParentTable());
                    db.Ddl.CreateTable(BuildChildTable());

                    db.InsertInto<CaParent>().Columns(x => new { x.Id })
                        .Values(new CaParent { Id = 1 }).Execute();

                    // 先证明「加之前没有外键」：指向不存在的父行也能插。
                    db.InsertInto<CaChild>().Columns(x => new { x.Id, x.ParentId })
                        .Values(new CaChild { Id = 1, ParentId = 999 }).Execute();

                    // 加外键之前要把孤儿行清掉，否则 ADD FOREIGN KEY 自身会失败。
                    db.Delete<CaChild>().Where(x => x.Id == 1).Execute();

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    DdlForeignKey foreignKey = new DdlForeignKey();
                    foreignKey.Name = "FK_SMOKE_CHILD";
                    foreignKey.Columns = new string[] { "parent_id" };
                    foreignKey.ReferencedSchema = RealDbTargets.TestSchema;
                    foreignKey.ReferencedTable = ParentTable;
                    foreignKey.ReferencedColumns = new string[] { "id" };

                    db.Ddl.AddForeignKey(ChildTable, foreignKey, RealDbTargets.TestSchema);

                    // 外键真的生效：孤儿行必须被拒绝。
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.InsertInto<CaChild>().Columns(x => new { x.Id, x.ParentId })
                            .Values(new CaChild { Id = 2, ParentId = 999 }).Execute();
                    });

                    // 合法行照常可插（证明拒绝的是「孤儿」，不是「所有插入」）。
                    db.InsertInto<CaChild>().Columns(x => new { x.Id, x.ParentId })
                        .Values(new CaChild { Id = 3, ParentId = 1 }).Execute();

                    // MySQL 走 DROP FOREIGN KEY，其余三家走 DROP CONSTRAINT。
                    db.Ddl.DropForeignKey(ChildTable, "FK_SMOKE_CHILD", RealDbTargets.TestSchema);

                    db.InsertInto<CaChild>().Columns(x => new { x.Id, x.ParentId })
                        .Values(new CaChild { Id = 4, ParentId = 999 }).Execute();

                    Assert.Equal(2L, db.From<CaChild>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// <c>ON DELETE CASCADE</c> 真的随外键生效：删父行，子行跟着消失。
        /// <para>
        /// 这条比「插入被拒」更强 —— 它同时证明 <c>ON DELETE</c> 片段被数据库接受并<b>兑现</b>了。
        /// <c>SET NULL</c> 特意不用（要求列可空，会把这个用例变成两个变量的实验）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 外键_ON_DELETE_CASCADE_删父行子行跟着删(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildParentTable());
                    db.Ddl.CreateTable(BuildChildTable());

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    DdlForeignKey foreignKey = new DdlForeignKey();
                    foreignKey.Name = "FK_SMOKE_CASCADE";
                    foreignKey.Columns = new string[] { "parent_id" };
                    foreignKey.ReferencedSchema = RealDbTargets.TestSchema;
                    foreignKey.ReferencedTable = ParentTable;
                    foreignKey.ReferencedColumns = new string[] { "id" };
                    foreignKey.OnDelete = DdlReferentialAction.Cascade;

                    db.Ddl.AddForeignKey(ChildTable, foreignKey, RealDbTargets.TestSchema);

                    db.InsertInto<CaParent>().Columns(x => new { x.Id })
                        .Values(new CaParent { Id = 1 }).Execute();
                    db.InsertInto<CaChild>().Columns(x => new { x.Id, x.ParentId })
                        .Values(new CaChild { Id = 1, ParentId = 1 }).Execute();

                    Assert.Equal(1L, db.From<CaChild>().Count());

                    db.Delete<CaParent>().Where(x => x.Id == 1).Execute();

                    Assert.Equal(0L, db.From<CaChild>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 检查约束 ─────────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事后加检查约束_越界值被拒绝_删除后又能插(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    // 先证明「加之前没有 CHECK」：负数能进。
                    Insert(db, 1, "a", -1);

                    // 但这一行本身就违反待加的 CHECK —— 四家都会在 ADD CONSTRAINT 时
                    //   校验已有数据并拒绝（实测：MySQL "Check constraint is violated" /
                    //   SS "conflicted with the CHECK constraint" / PG 23514 / ORA-02293）。
                    //   删掉它，只留下「确实没有约束」这个结论。
                    db.Delete<AlterScratch>().Where(x => x.Id == 1).Execute();

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    db.Ddl.AddCheckConstraint(
                        TableName, CheckExpr(engine), "CK_SMOKE_QTY", RealDbTargets.TestSchema);

                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 2, "b", -5); });

                    // MySQL 走 DROP CHECK，其余三家走 DROP CONSTRAINT。
                    db.Ddl.DropCheckConstraint(TableName, "CK_SMOKE_QTY", RealDbTargets.TestSchema);

                    Insert(db, 2, "b", -5);
                    Assert.Equal(1L, db.From<AlterScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>默认名 <c>CK_&lt;表&gt;</c> 加得上、按它删得掉。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 检查约束_默认名加删都能对上(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());
                    Insert(db, 1, "a", 5);

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    db.Ddl.AddCheckConstraint(TableName, CheckExpr(engine), null, RealDbTargets.TestSchema);
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 2, "b", 0); });

                    db.Ddl.DropCheckConstraint(TableName, "CK_" + TableName, RealDbTargets.TestSchema);

                    Insert(db, 2, "b", 0);
                    Assert.Equal(2L, db.From<AlterScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 异步对称 ─────────────────────────

        /// <summary>异步与同步结果一致（D373 的六项各有 Async 版本，这里抽查唯一 + 检查两条链）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步增删约束_与同步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());
                    Insert(db, 1, "a", 5);

                    if (engine == DbEngine.Sqlite)
                    {
                        await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(delegate
                        {
                            return db.Ddl.AddUniqueConstraintAsync(
                                TableName, new string[] { "code" }, "UQ_SMOKE_ASYNC", RealDbTargets.TestSchema);
                        }).ConfigureAwait(false);
                        return;
                    }

                    await db.Ddl.AddUniqueConstraintAsync(
                        TableName, new string[] { "code" }, "UQ_SMOKE_ASYNC", RealDbTargets.TestSchema)
                        .ConfigureAwait(false);

                    await Assert.ThrowsAnyAsync<Exception>(delegate
                    {
                        return db.InsertInto<AlterScratch>()
                            .Columns(x => new { x.Id, x.Code, x.Qty })
                            .Values(new AlterScratch { Id = 2, Code = "a", Qty = 6 })
                            .ExecuteAsync();
                    }).ConfigureAwait(false);

                    await db.Ddl.AddCheckConstraintAsync(
                        TableName, CheckExpr(engine), "CK_SMOKE_ASYNC", RealDbTargets.TestSchema)
                        .ConfigureAwait(false);

                    await Assert.ThrowsAnyAsync<Exception>(delegate
                    {
                        return db.InsertInto<AlterScratch>()
                            .Columns(x => new { x.Id, x.Code, x.Qty })
                            .Values(new AlterScratch { Id = 3, Code = "c", Qty = 0 })
                            .ExecuteAsync();
                    }).ConfigureAwait(false);

                    await db.Ddl.DropCheckConstraintAsync(
                        TableName, "CK_SMOKE_ASYNC", RealDbTargets.TestSchema).ConfigureAwait(false);
                    await db.Ddl.DropUniqueConstraintAsync(
                        TableName, "UQ_SMOKE_ASYNC", RealDbTargets.TestSchema).ConfigureAwait(false);

                    await db.InsertInto<AlterScratch>()
                        .Columns(x => new { x.Id, x.Code, x.Qty })
                        .Values(new AlterScratch { Id = 2, Code = "a", Qty = 0 })
                        .ExecuteAsync()
                        .ConfigureAwait(false);

                    Assert.Equal(2L, await db.From<AlterScratch>().CountAsync().ConfigureAwait(false));
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 辅助 ─────────────────────────

        /// <summary>
        /// SQLite 六项全部构建期否决（能力位 <c>AltersConstraints = false</c>），
        /// 特征码 <c>DDL.CONSTRAINT</c>。
        /// </summary>
        private static void AssertSqliteRefuses(WaahDBLContext db)
        {
            DdlForeignKey foreignKey = new DdlForeignKey();
            foreignKey.Columns = new string[] { "parent_id" };
            foreignKey.ReferencedTable = ParentTable;
            foreignKey.ReferencedColumns = new string[] { "id" };

            string[] features =
            {
                Refuses(delegate { db.Ddl.AddUniqueConstraint(TableName, new string[] { "code" }, null, RealDbTargets.TestSchema); }),
                Refuses(delegate { db.Ddl.DropUniqueConstraint(TableName, "UQ_x", RealDbTargets.TestSchema); }),
                Refuses(delegate { db.Ddl.AddForeignKey(ChildTable, foreignKey, RealDbTargets.TestSchema); }),
                Refuses(delegate { db.Ddl.DropForeignKey(ChildTable, "FK_x", RealDbTargets.TestSchema); }),
                Refuses(delegate { db.Ddl.AddCheckConstraint(TableName, "qty > 0", null, RealDbTargets.TestSchema); }),
                Refuses(delegate { db.Ddl.DropCheckConstraint(TableName, "CK_x", RealDbTargets.TestSchema); })
            };

            for (int i = 0; i < features.Length; i++)
            {
                Assert.Equal("DDL.CONSTRAINT", features[i]);
            }
        }

        private static string Refuses(Action action)
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate { action(); });
            return ex.Feature;
        }

        /// <summary>CHECK 表达式里的列名引用符按方言给（Oracle 会把它折成大写，见 D371）。</summary>
        private static string CheckExpr(DbEngine engine)
        {
            return engine == DbEngine.Oracle ? "\"qty\" > 0" : "qty > 0";
        }

        private static void Insert(WaahDBLContext db, int id, string code, int qty)
        {
            db.InsertInto<AlterScratch>()
                .Columns(x => new { x.Id, x.Code, x.Qty })
                .Values(new AlterScratch { Id = id, Code = code, Qty = qty })
                .Execute();
        }

        private static DdlTable BuildTable()
        {
            DdlTable table = new DdlTable();
            table.Name = TableName;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsNullable = false;
            table.Columns.Add(id);

            DdlColumn code = new DdlColumn();
            code.Name = "code";
            code.ClrType = typeof(string);
            code.Length = 20;
            code.IsNullable = false;
            table.Columns.Add(code);

            DdlColumn qty = new DdlColumn();
            qty.Name = "qty";
            qty.ClrType = typeof(int);
            qty.IsNullable = false;
            table.Columns.Add(qty);

            return table;
        }

        /// <summary>父表：<c>id</c> 是主键 —— 外键的被引用列必须有唯一约束（MySQL 还要求有索引）。</summary>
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

        private static DdlTable BuildChildTable()
        {
            DdlTable table = new DdlTable();
            table.Name = ChildTable;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsNullable = false;
            table.Columns.Add(id);

            DdlColumn parentId = new DdlColumn();
            parentId.Name = "parent_id";
            parentId.ClrType = typeof(int);
            parentId.IsNullable = false;
            table.Columns.Add(parentId);

            return table;
        }

        /// <summary>
        /// 三张表都要清：外键用例涉及父/子两张，先删子表再删父表（否则外键会挡住 DROP）。
        /// </summary>
        private static void DropIfExists(DbEngine engine, WaahDBLContext db)
        {
            DropTable(engine, db, ChildTable);
            DropTable(engine, db, ParentTable);
            DropTable(engine, db, TableName);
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
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_" + table));
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, table));
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, table));
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, table));
        }

        private static void DropOracleTable(WaahDBLContext db, string physicalName)
        {
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\"';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }
    }

    /// <summary>唯一 / 检查约束真库用例的实体（与 <c>smoke_ca</c> 对应）。</summary>
    [Table("smoke_ca", Schema = RealDbTargets.TestSchema)]
    public class AlterScratch
    {
        [Column(Name = "id")]
        public int Id { get; set; }

        [Column(Name = "code", Length = 20)]
        public string Code { get; set; }

        [Column(Name = "qty")]
        public int Qty { get; set; }
    }

    /// <summary>外键父表实体（与 <c>smoke_ca_parent</c> 对应）。</summary>
    [Table("smoke_ca_parent", Schema = RealDbTargets.TestSchema)]
    public class CaParent
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }
    }

    /// <summary>外键子表实体（与 <c>smoke_ca_child</c> 对应）。</summary>
    [Table("smoke_ca_child", Schema = RealDbTargets.TestSchema)]
    public class CaChild
    {
        [Column(Name = "id")]
        public int Id { get; set; }

        [Column(Name = "parent_id")]
        public int ParentId { get; set; }
    }
}
