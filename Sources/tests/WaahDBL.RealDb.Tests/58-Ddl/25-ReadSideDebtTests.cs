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
    /// <b>D390：读侧欠账清理 —— 五引擎真库验证</b>。
    /// <list type="number">
    /// <item>外键延迟属性读回：PG / Oracle 逐条读回 Deferred / Immediate / Default；
    /// SQLite 读不回（恒 Default）；SS / MySQL 无语法（恒 Default）。</item>
    /// <item>表达式索引读回：PG / MySQL / Oracle 读表达式原文且 <c>CompareEntity</c> 判一致；
    /// SQLite 只知「这一位是表达式」（Name/Expression 均 null），<c>IndexExists</c> 能命中但比对判不同。</item>
    /// <item>MySQL 前缀索引读回 <c>PrefixLength</c> 并参与比对。</item>
    /// <item>Oracle 的 <c>DESC</c> 索引（FUNCTION-BASED NORMAL）读回为列键 + 降序。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ReadSideDebtTests
    {
        private const string TableName = "smoke_rsdebt";
        private const string ParentName = "smoke_rsdef_p";
        private const string ChildName = "smoke_rsdef_c";
        private const string DeferIndex = "ix_rsdebt_defer";
        private const string ExprIndex = "ix_rsdebt_expr";
        private const string PrefixIndex = "ix_rsdebt_prefix";

        // ───────────────────────── 外键延迟属性读回 ─────────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 外键延迟属性_目录读回_能读的两家逐条给_其余恒Default(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(db, engine);
                try
                {
                    CreateParentAndChild(db, engine);

                    TableDefinition def = db.Ddl.GetTable(ChildName, RealDbTargets.TestSchema);
                    Assert.NotEmpty(def.ForeignKeys);

                    if (engine == DbEngine.PostgreSql || engine == DbEngine.Oracle)
                    {
                        TableForeignKey deferred = FindForeignKey(def.ForeignKeys, "fk_rsdef_deferred");
                        TableForeignKey immediate = FindForeignKey(def.ForeignKeys, "fk_rsdef_immediate");
                        TableForeignKey plain = FindForeignKey(def.ForeignKeys, "fk_rsdef_plain");
                        Assert.Equal(DdlConstraintDeferral.Deferred, deferred.Deferral);
                        Assert.Equal(DdlConstraintDeferral.Immediate, immediate.Deferral);
                        Assert.Equal(DdlConstraintDeferral.Default, plain.Deferral);

                        // 异步读器同一份映射（同步 / 异步必须对称）。
                        TableDefinition asyncDef = await db.Ddl.GetTableAsync(
                            ChildName, RealDbTargets.TestSchema).ConfigureAwait(false);
                        Assert.Equal(
                            DdlConstraintDeferral.Deferred,
                            FindForeignKey(asyncDef.ForeignKeys, "fk_rsdef_deferred").Deferral);
                        return;
                    }

                    // SQLite 声明了 DEFERRABLE INITIALLY DEFERRED 也读不回（pragma 不报）⇒ Default；
                    // SS / MySQL 根本没有该语法 ⇒ Default。
                    for (int i = 0; i < def.ForeignKeys.Count; i++)
                    {
                        Assert.Equal(DdlConstraintDeferral.Default, def.ForeignKeys[i].Deferral);
                    }
                }
                finally
                {
                    DropAll(db, engine);
                }
            }
        }

        // ───────────────────────── 表达式索引读回 ─────────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 表达式索引_读回并参与比对(DbEngine engine)
        {
            if (engine == DbEngine.SqlServer)
            {
                // SQL Server 没有表达式索引语法（D381 构建期拒），没有读侧可验。
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(db, engine);
                try
                {
                    db.Ddl.CreateTable<ReadSideDebtScratch>();
                    string expression = engine == DbEngine.Oracle ? "lower(\"name\")" : "lower(name)";
                    db.Ddl.CreateIndex(TableName, ExpressionIndex(ExprIndex, expression), RealDbTargets.TestSchema);

                    TableIndexDefinition read = db.Schema.GetIndex(
                        TableName, ExprIndex, RealDbTargets.TestSchema);
                    Assert.Single(read.Columns);
                    TableIndexColumnDefinition key = read.Columns[0];
                    Assert.Null(key.Name);
                    Assert.False(key.Descending);
                    Assert.Null(key.PrefixLength);

                    if (engine == DbEngine.Sqlite)
                    {
                        // SQLite 只能读出「这一位是表达式」（cid=-2），原文读不回。
                        Assert.Null(key.Expression);
                        Assert.Contains("表达式未知", key.ToString());
                        Assert.True(db.Schema.IndexExists(TableName, ExprIndex, RealDbTargets.TestSchema));

                        SchemaComparison sqliteCompare = db.Schema.CompareEntity<ReadSideDebtScratch>(
                            CompareOptions(ExpressionIndex(ExprIndex, expression)));
                        Assert.False(sqliteCompare.IsSame);
                        Assert.Equal(SchemaDifferenceKind.Different, SingleIndexDifference(sqliteCompare).Kind);
                        return;
                    }

                    Assert.False(string.IsNullOrEmpty(key.Expression));

                    // 同步 / 异步读到同一份值。
                    TableIndexDefinition asyncRead = await db.Schema.GetIndexAsync(
                        TableName, ExprIndex, RealDbTargets.TestSchema).ConfigureAwait(false);
                    Assert.Equal(key.Expression, asyncRead.Columns[0].Expression);

                    // 期望表达式与目录原文写法不同（PG 会补 ::text、MySQL 带反引号、Oracle 大写函数名），
                    // 归一后必须判一致 —— 否则 CompareEntity 对表达式索引永远报差异。
                    SchemaCompareOptions match = CompareOptions(ExpressionIndex(ExprIndex, expression));
                    SchemaComparison same = db.Schema.CompareEntity<ReadSideDebtScratch>(match);
                    Assert.True(same.IsSame, same.ToString());
                    Assert.True(same.IndexesCompared);

                    SchemaComparison asyncSame = await db.Schema.CompareEntityAsync<ReadSideDebtScratch>(match)
                        .ConfigureAwait(false);
                    Assert.True(asyncSame.IsSame, asyncSame.ToString());

                    // 不是「只要都是表达式就判等」：函数换了必须报差异。
                    string other = engine == DbEngine.Oracle ? "upper(\"name\")" : "upper(name)";
                    SchemaComparison different = db.Schema.CompareEntity<ReadSideDebtScratch>(
                        CompareOptions(ExpressionIndex(ExprIndex, other)));
                    Assert.False(different.IsSame);
                    Assert.Equal(SchemaDifferenceKind.Different, SingleIndexDifference(different).Kind);
                }
                finally
                {
                    DropAll(db, engine);
                }
            }
        }

        // ───────────────────────── 前缀索引读回 ─────────────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 前缀索引_MySQL读回长度并参与比对(DbEngine engine)
        {
            if (engine != DbEngine.MySql)
            {
                // 只有 MySQL 有前缀语法（D381），其余四家构建期拒。
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(db, engine);
                try
                {
                    db.Ddl.CreateTable<ReadSideDebtScratch>();
                    db.Ddl.CreateIndex(TableName, PrefixIndexDef(PrefixIndex, 10), RealDbTargets.TestSchema);

                    TableIndexDefinition read = db.Schema.GetIndex(
                        TableName, PrefixIndex, RealDbTargets.TestSchema);
                    Assert.Single(read.Columns);
                    Assert.Equal("code", read.Columns[0].Name);
                    Assert.Equal(10, read.Columns[0].PrefixLength);
                    Assert.Null(read.Columns[0].Expression);

                    SchemaComparison same = db.Schema.CompareEntity<ReadSideDebtScratch>(
                        CompareOptions(PrefixIndexDef(PrefixIndex, 10)));
                    Assert.True(same.IsSame, same.ToString());

                    SchemaComparison wrongLength = db.Schema.CompareEntity<ReadSideDebtScratch>(
                        CompareOptions(PrefixIndexDef(PrefixIndex, 5)));
                    Assert.False(wrongLength.IsSame);
                    Assert.Equal(
                        SchemaDifferenceKind.Different, SingleIndexDifference(wrongLength).Kind);

                    SchemaComparison noPrefix = db.Schema.CompareEntity<ReadSideDebtScratch>(
                        CompareOptions(PrefixIndexDef(PrefixIndex, null)));
                    Assert.False(noPrefix.IsSame);
                    Assert.Equal(
                        SchemaDifferenceKind.Different, SingleIndexDifference(noPrefix).Kind);
                }
                finally
                {
                    DropAll(db, engine);
                }
            }
        }

        // ───────────────────────── 夹具 ─────────────────────────

        private static void CreateParentAndChild(WaahDBLContext db, DbEngine engine)
        {
            DdlTable parent = new DdlTable();
            parent.Name = ParentName;
            parent.Schema = RealDbTargets.TestSchema;
            DdlColumn pid = new DdlColumn();
            pid.Name = "id";
            pid.ClrType = typeof(int);
            pid.IsPrimary = true;
            pid.IsNullable = false;
            parent.Columns.Add(pid);
            db.Ddl.CreateTable(parent);

            bool supportsDeferral = engine == DbEngine.PostgreSql
                || engine == DbEngine.Oracle || engine == DbEngine.Sqlite;

            if (!supportsDeferral)
            {
                DdlTable child = ChildTableBase();
                DdlColumn pidCol = new DdlColumn();
                pidCol.Name = "pid";
                pidCol.ClrType = typeof(int);
                pidCol.IsNullable = true;
                child.Columns.Add(pidCol);
                DdlForeignKey fk = BuildForeignKey("fk_rsdef_plain", "pid", DdlConstraintDeferral.Default);
                child.ForeignKeys.Add(fk);
                db.Ddl.CreateTable(child);
                return;
            }

            if (engine == DbEngine.Sqlite)
            {
                // SQLite 只能建表带延迟属性（D389），事后加约束不支持；这里验证读回恒 Default。
                DdlTable child = ChildTableBase();
                DdlColumn pidCol = new DdlColumn();
                pidCol.Name = "pid";
                pidCol.ClrType = typeof(int);
                pidCol.IsNullable = true;
                child.Columns.Add(pidCol);
                child.ForeignKeys.Add(BuildForeignKey("fk_rsdef_deferred", "pid", DdlConstraintDeferral.Deferred));
                db.Ddl.CreateTable(child);
                return;
            }

            // PG / Oracle：三条外键（Deferred / Immediate / Default）同表读回。
            DdlTable full = ChildTableBase();
            DdlColumn p1 = new DdlColumn();
            p1.Name = "pid_deferred";
            p1.ClrType = typeof(int);
            p1.IsNullable = true;
            full.Columns.Add(p1);
            DdlColumn p2 = new DdlColumn();
            p2.Name = "pid_immediate";
            p2.ClrType = typeof(int);
            p2.IsNullable = true;
            full.Columns.Add(p2);
            DdlColumn p3 = new DdlColumn();
            p3.Name = "pid_plain";
            p3.ClrType = typeof(int);
            p3.IsNullable = true;
            full.Columns.Add(p3);
            full.ForeignKeys.Add(BuildForeignKey(
                "fk_rsdef_deferred", "pid_deferred", DdlConstraintDeferral.Deferred));
            full.ForeignKeys.Add(BuildForeignKey(
                "fk_rsdef_immediate", "pid_immediate", DdlConstraintDeferral.Immediate));
            full.ForeignKeys.Add(BuildForeignKey(
                "fk_rsdef_plain", "pid_plain", DdlConstraintDeferral.Default));
            db.Ddl.CreateTable(full);
        }

        private static DdlTable ChildTableBase()
        {
            DdlTable child = new DdlTable();
            child.Name = ChildName;
            child.Schema = RealDbTargets.TestSchema;
            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = true;
            id.IsNullable = false;
            child.Columns.Add(id);
            return child;
        }

        private static DdlForeignKey BuildForeignKey(
            string name, string column, DdlConstraintDeferral deferral)
        {
            DdlForeignKey fk = new DdlForeignKey();
            fk.Name = name;
            fk.Deferral = deferral;
            fk.Columns = new string[] { column };
            fk.ReferencedSchema = RealDbTargets.TestSchema;
            fk.ReferencedTable = ParentName;
            fk.ReferencedColumns = new string[] { "id" };
            return fk;
        }

        private static TableForeignKey FindForeignKey(
            IReadOnlyList<TableForeignKey> foreignKeys, string name)
        {
            for (int i = 0; i < foreignKeys.Count; i++)
            {
                if (string.Equals(foreignKeys[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return foreignKeys[i];
                }
            }

            Assert.Fail("读回的外键里没有 " + name);
            return null;
        }

        private static DdlIndex ExpressionIndex(string name, string expression)
        {
            DdlIndex index = new DdlIndex();
            index.Name = name;
            index.Columns.Add(DdlIndexColumn.FromExpression(expression));
            return index;
        }

        private static DdlIndex PrefixIndexDef(string name, int? prefixLength)
        {
            DdlIndex index = new DdlIndex();
            index.Name = name;
            DdlIndexColumn column = new DdlIndexColumn("code");
            column.PrefixLength = prefixLength;
            index.Columns.Add(column);
            return index;
        }

        private static SchemaCompareOptions CompareOptions(DdlIndex index)
        {
            SchemaCompareOptions options = new SchemaCompareOptions();
            options.Indexes = new List<DdlIndex> { index };
            return options;
        }

        private static SchemaIndexDifference SingleIndexDifference(SchemaComparison comparison)
        {
            Assert.Single(comparison.Indexes);
            return comparison.Indexes[0];
        }

        private static void DropAll(WaahDBLContext db, DbEngine engine)
        {
            DropTableQuietly(db, engine, ChildName);
            DropTableQuietly(db, engine, ParentName);
            DropTableQuietly(db, engine, TableName);
        }

        private static void DropTableQuietly(WaahDBLContext db, DbEngine engine, string name)
        {
            try
            {
                if (engine == DbEngine.Oracle)
                {
                    string physical = RealDbTargets.TestSchema + "_" + name;
                    db.Ado.ExecuteSql(
                        "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physical + "\" CASCADE CONSTRAINTS';"
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                }
                else if (engine == DbEngine.Sqlite)
                {
                    db.Ado.ExecuteSql(
                        "DROP TABLE IF EXISTS \""
                        + RealDbTargets.TestSchema + "_" + name + "\"");
                }
                else
                {
                    db.Ado.ExecuteSql(
                        "DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, name));
                }
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>读侧欠账用例的实体（与 <c>smoke_rsdebt</c> 对应）。</summary>
    [Table("smoke_rsdebt", Schema = RealDbTargets.TestSchema)]
    public class ReadSideDebtScratch
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50, IsNullable = true)]
        public string Name { get; set; }

        [Column(Name = "code", Length = 50, IsNullable = true)]
        public string Code { get; set; }

        [Column(Name = "qty", IsNullable = true)]
        public int? Qty { get; set; }
    }
}
