using System;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D389：外键的 DEFERRABLE（延迟检查）——五引擎真库验证</b>。
    /// <para>
    /// <b>真库判据是行为，不是「语句没报错」</b>：
    /// </para>
    /// <list type="bullet">
    /// <item><b>PostgreSQL / Oracle / SQLite</b> 能建出延迟外键；在事务里<b>先插子行、后插父行</b>，
    /// 提交成功；<b>缺父行直接提交必须失败</b>；<c>INITIALLY IMMEDIATE</c> 则<b>插入时就拒</b>。</item>
    /// <item><b>SQL Server / MySQL</b> 没有 <c>DEFERRABLE</c> 语法（探针 2026-12-16：SS 102 / MySQL 1064）
    /// ⇒ 建表与加外键都在<b>构建期抛 <c>DDL.DEFERRABLE</c></b>，且不留下半张表。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ForeignKeyDeferralTests
    {
        private const string ParentName = "t_fkdef_p";
        private const string ChildName = "t_fkdef_c";

        /// <summary>
        /// 延迟外键 + 事务内先子后父 + 提交 ⇒ 成功；证明 <c>DEFERRABLE INITIALLY DEFERRED</c>
        /// 真被数据库接受并且真改变了检查时机。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 延迟外键_先子后父_提交时校验通过(DbEngine engine)
        {
            if (!SupportsDeferral(engine))
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(db, engine);
                try
                {
                    db.Ddl.CreateTable(ParentTable());
                    db.Ddl.CreateTable(ChildTable(DdlConstraintDeferral.Deferred, true));
                    EnableSqliteChecks(db, engine);

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        InsertChild(db, engine, 1, 42);
                        InsertParent(db, engine, 42);
                        tx.Commit();
                    }

                    Assert.Equal(1L, CountChildById(db, engine));
                }
                finally
                {
                    DropQuietly(db, engine);
                }
            }
        }

        /// <summary>
        /// 延迟只是「推迟到提交」，不是「不检查」：缺父行的子行在事务内插得进去，
        /// 但<b>提交必须失败</b>，且数据不落库（回滚后查不到）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 延迟外键_缺父行_提交时被拒且不留数据(DbEngine engine)
        {
            if (!SupportsDeferral(engine))
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(db, engine);
                try
                {
                    db.Ddl.CreateTable(ParentTable());
                    db.Ddl.CreateTable(ChildTable(DdlConstraintDeferral.Deferred, true));
                    EnableSqliteChecks(db, engine);

                    Exception commitError = null;
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        InsertChild(db, engine, 1, 42);
                        try
                        {
                            tx.Commit();
                        }
                        catch (Exception ex)
                        {
                            commitError = ex;
                            try { tx.Rollback(); } catch (Exception) { }
                        }
                    }

                    Assert.NotNull(commitError);
                    Assert.Equal(0L, CountChildById(db, engine));
                }
                finally
                {
                    DropQuietly(db, engine);
                }
            }
        }

        /// <summary>对照：<c>INITIALLY IMMEDIATE</c> 的子行缺父，在插入时就拒（不等提交）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 立即外键_子行缺父_插入时立刻被拒(DbEngine engine)
        {
            if (!SupportsDeferral(engine))
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(db, engine);
                try
                {
                    db.Ddl.CreateTable(ParentTable());
                    db.Ddl.CreateTable(ChildTable(DdlConstraintDeferral.Immediate, true));
                    EnableSqliteChecks(db, engine);

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        Assert.ThrowsAny<Exception>(delegate { InsertChild(db, engine, 1, 42); });
                        try { tx.Rollback(); } catch (Exception) { }
                    }
                }
                finally
                {
                    DropQuietly(db, engine);
                }
            }
        }

        /// <summary>
        /// 事后加外键（<c>ALTER TABLE … ADD CONSTRAINT</c>）也支持延迟属性：
        /// PostgreSQL / Oracle 行为与建表一致；SQLite 本来就不支持事后加约束。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 加外键_带延迟属性_行为与建表一致(DbEngine engine)
        {
            if (engine != DbEngine.PostgreSql && engine != DbEngine.Oracle)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(db, engine);
                try
                {
                    db.Ddl.CreateTable(ParentTable());
                    db.Ddl.CreateTable(ChildTable(DdlConstraintDeferral.Default, false));

                    DdlForeignKey foreignKey = BuildForeignKey(DdlConstraintDeferral.Deferred);
                    foreignKey.Name = "FK_t_fkdef_add";
                    db.Ddl.AddForeignKey(ChildName, foreignKey, RealDbTargets.TestSchema);

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        InsertChild(db, engine, 1, 42);
                        InsertParent(db, engine, 42);
                        tx.Commit();
                    }

                    Assert.Equal(1L, CountChildById(db, engine));
                }
                finally
                {
                    DropQuietly(db, engine);
                }
            }
        }

        /// <summary>
        /// SS / MySQL 建表与加外键都构建期抛 <c>DDL.DEFERRABLE</c>，且<b>不留半张表</b>；
        /// SQLite 的「事后加约束」是既有拒绝（D373），不是 D389 的新行为。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 不支持的两家_建表与加外键都构建期拒绝且不留表(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
                {
                    DdlForeignKey fk = BuildForeignKey(DdlConstraintDeferral.Deferred);
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.AddForeignKey(ChildName, fk, RealDbTargets.TestSchema); });
                }

                return;
            }

            if (engine != DbEngine.SqlServer && engine != DbEngine.MySql)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(db, engine);
                try
                {
                    WaahDBL.NotSupportedException create = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.CreateTable(ChildTable(DdlConstraintDeferral.Deferred, true)); });
                    Assert.Equal("DDL.DEFERRABLE", create.Feature);
                    Assert.False(db.Schema.TableExists(ChildName, RealDbTargets.TestSchema));

                    db.Ddl.CreateTable(ParentTable());
                    db.Ddl.CreateTable(ChildTable(DdlConstraintDeferral.Default, false));

                    WaahDBL.NotSupportedException add = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.AddForeignKey(ChildName, BuildForeignKey(DdlConstraintDeferral.Deferred), RealDbTargets.TestSchema); });
                    Assert.Equal("DDL.DEFERRABLE", add.Feature);
                }
                finally
                {
                    DropQuietly(db, engine);
                }
            }
        }

        // ───────────────────────── helpers ─────────────────────────

        private static bool SupportsDeferral(DbEngine engine)
        {
            return engine == DbEngine.PostgreSql || engine == DbEngine.Oracle || engine == DbEngine.Sqlite;
        }

        private static void EnableSqliteChecks(WaahDBLContext db, DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 的外键检查默认由连接 PRAGMA 控制；不打开的话「被拒」断言测不到东西。
                db.Ado.ExecuteSql("PRAGMA foreign_keys = ON");
            }
        }

        private static DdlTable ParentTable()
        {
            DdlTable table = new DdlTable();
            table.Name = ParentName;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = true;
            id.IsNullable = false;
            table.Columns.Add(id);

            return table;
        }

        private static DdlTable ChildTable(DdlConstraintDeferral deferral, bool withForeignKey)
        {
            DdlTable table = new DdlTable();
            table.Name = ChildName;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = true;
            id.IsNullable = false;
            table.Columns.Add(id);

            DdlColumn pid = new DdlColumn();
            pid.Name = "pid";
            pid.ClrType = typeof(int);
            pid.IsNullable = true;
            table.Columns.Add(pid);

            if (withForeignKey)
            {
                table.ForeignKeys.Add(BuildForeignKey(deferral));
            }

            return table;
        }

        private static DdlForeignKey BuildForeignKey(DdlConstraintDeferral deferral)
        {
            DdlForeignKey foreignKey = new DdlForeignKey();
            foreignKey.Columns = new string[] { "pid" };
            foreignKey.ReferencedSchema = RealDbTargets.TestSchema;
            foreignKey.ReferencedTable = ParentName;
            foreignKey.ReferencedColumns = new string[] { "id" };
            foreignKey.Deferral = deferral;
            return foreignKey;
        }

        private static string Col(DbEngine engine, string name)
        {
            // 只有 Oracle 需要显式引号：DDL 一律走 QuoteIdentifier，Oracle 因此保留小写列名；
            // 未引用的 id/pid 会被折成大写并在 INSERT/SELECT 里报 ORA-00904（D389 实测）。
            return engine == DbEngine.Oracle ? "\"" + name + "\"" : name;
        }

        private static void InsertParent(WaahDBLContext db, DbEngine engine, long id)
        {
            db.Ado.ExecuteSql("INSERT INTO " + ParentRel(engine) + " (" + Col(engine, "id") + ") VALUES (" + id + ")");
        }

        private static void InsertChild(WaahDBLContext db, DbEngine engine, long id, long pid)
        {
            db.Ado.ExecuteSql(
                "INSERT INTO " + ChildRel(engine) + " (" + Col(engine, "id") + ", " + Col(engine, "pid")
                + ") VALUES (" + id + ", " + pid + ")");
        }

        private static long CountChildById(WaahDBLContext db, DbEngine engine)
        {
            return db.Ado.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM " + ChildRel(engine) + " WHERE " + Col(engine, "id") + " = 1");
        }

        private static string ParentRel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ParentName);
        }

        private static string ChildRel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ChildName);
        }

        private static void DropQuietly(WaahDBLContext db, DbEngine engine)
        {
            try { db.Ado.ExecuteSql("DROP TABLE " + ChildRel(engine)); } catch (Exception) { }
            try { db.Ado.ExecuteSql("DROP TABLE " + ParentRel(engine)); } catch (Exception) { }
        }
    }
}
