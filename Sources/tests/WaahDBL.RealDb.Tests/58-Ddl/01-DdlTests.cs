using System;
using System.Linq;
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
    /// <b>D364：五引擎 DDL 真库冒烟</b> —— 建表 / 删表 / 加列 / 删列 / 改列 / 索引 / 注释 /
    /// 事务门禁 / 同步异步对称。
    /// <para>
    /// 只碰 <c>waahdbltest.smoke_ddl</c>（Oracle / SQLite 折叠为 <c>waahdbltest_smoke_ddl</c>），
    /// 每条用例在 finally 里删表；入表前先做一次幂等清理，避免上次失败的残留。
    /// </para>
    /// <para>
    /// ★ 与 TRUNCATE 用例共用串行集合：它们都建/删自建表，并行会互相拆台。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DdlTests
    {
        private const string TableName = "smoke_ddl";

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 建表_插入_读回_删表(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<DdlScratch>();
                try
                {
                    db.InsertInto<DdlScratch>()
                        .Columns(x => new { x.Name, x.Qty })
                        .Values(new DdlScratch { Name = "a", Qty = 1.25m })
                        .Execute();

                    DdlScratch row = db.From<DdlScratch>()
                        .Where(x => x.Name == "a")
                        .Select(x => x)
                        .First();

                    Assert.True(row.Id > 0, RealDbTargets.Tag(engine) + " 的自增值未回填");
                    Assert.Equal(1.25m, row.Qty);
                }
                finally
                {
                    db.Ddl.DropTable<DdlScratch>();
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 加列_写入_读回_删列(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<DdlScratch>();
                try
                {
                    DdlColumn note = new DdlColumn();
                    note.Name = "note";
                    note.ClrType = typeof(string);
                    note.Length = 100;
                    note.IsNullable = true;
                    db.Ddl.AddColumn<DdlScratch>(note);

                    db.InsertInto<DdlScratch>()
                        .Columns(x => new { x.Name, x.Qty })
                        .Values(new DdlScratch { Name = "a", Qty = 1m })
                        .Execute();

                    string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
                    string noteRef = RealDbTargets.Quote(engine, "note");
                    db.Ado.ExecuteSql("UPDATE " + rel + " SET " + noteRef + " = 'hello'");

                    string value = db.Ado.ExecuteScalar<string>(
                        "SELECT " + noteRef + " FROM " + rel);
                    Assert.Equal("hello", value);

                    db.Ddl.DropColumn<DdlScratch>("note");

                    if (engine == DbEngine.Sqlite)
                    {
                        // ★ SQLite 会把「未知的双引号标识符」当字符串字面量（兼容旧习），
                        //   `SELECT "note"` 不会报错而是返回 'note' —— 必须查元数据才算证明。
                        long remaining = db.Ado.ExecuteScalar<long>(
                            "SELECT COUNT(*) FROM pragma_table_info('waahdbltest_smoke_ddl')"
                            + " WHERE name = 'note'");
                        Assert.Equal(0L, remaining);
                    }
                    else
                    {
                        // 列已删：再查它必须是数据库错误（不是静默返回空）。
                        Assert.ThrowsAny<Exception>(delegate
                        {
                            db.Ado.ExecuteScalar<string>("SELECT " + noteRef + " FROM " + rel);
                        });
                    }
                }
                finally
                {
                    db.Ddl.DropTable<DdlScratch>();
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 改列_把name改为可空_原先拒收NULL(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 没有 ALTER COLUMN：构建期抛，语句根本不发往库。
                using (WaahDBLContext sqlite = RealDbTargets.CreateContext(engine))
                {
                    DdlColumn column = AlterableNameColumn(true);
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { sqlite.Ddl.AlterColumn<DdlScratch>(column); });
                    Assert.Equal("DDL.ALTER COLUMN", ex.Feature);
                }

                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<DdlScratch>();
                try
                {
                    db.Ddl.AlterColumn<DdlScratch>(AlterableNameColumn(true));

                    string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
                    db.Ado.ExecuteSql(
                        "INSERT INTO " + rel
                        + " (" + RealDbTargets.Quote(engine, "name") + ", "
                        + RealDbTargets.Quote(engine, "qty") + ") VALUES (NULL, 1)");

                    Assert.Equal(1L, db.From<DdlScratch>().Count());
                }
                finally
                {
                    db.Ddl.DropTable<DdlScratch>();
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 唯一索引_重复值被库拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<DdlScratch>();
                try
                {
                    DdlIndex index = new DdlIndex();
                    index.Name = "ix_smoke_ddl_name";
                    index.IsUnique = true;
                    index.Columns = new System.Collections.Generic.List<WaahDBL.Ddl.DdlIndexColumn>
                    {
                        new WaahDBL.Ddl.DdlIndexColumn("name")
                    };
                    db.Ddl.CreateIndex<DdlScratch>(index);

                    db.InsertInto<DdlScratch>()
                        .Columns(x => new { x.Name, x.Qty })
                        .Values(new DdlScratch { Name = "dup", Qty = 1m })
                        .Execute();

                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.InsertInto<DdlScratch>()
                            .Columns(x => new { x.Name, x.Qty })
                            .Values(new DdlScratch { Name = "dup", Qty = 2m })
                            .Execute();
                    });

                    db.Ddl.DropIndex<DdlScratch>("ix_smoke_ddl_name");
                }
                finally
                {
                    db.Ddl.DropTable<DdlScratch>();
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 注释_四方言可执行_SQLite构建期否决(DbEngine engine)
        {
            DdlTable table = DdlTable.FromEntity<DdlScratch>();
            table.Comment = "ddl test table";
            table.Columns[1].Comment = "ddl test name";

            if (engine == DbEngine.Sqlite)
            {
                using (WaahDBLContext sqlite = RealDbTargets.CreateContext(engine))
                {
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { sqlite.Ddl.CreateTable(table); });
                    Assert.Equal("DDL.COMMENT", ex.Feature);
                }

                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable(table);
                try
                {
                    db.InsertInto<DdlScratch>()
                        .Columns(x => new { x.Name, x.Qty })
                        .Values(new DdlScratch { Name = "a", Qty = 1m })
                        .Execute();

                    Assert.Equal(1L, db.From<DdlScratch>().Count());
                }
                finally
                {
                    db.Ddl.DropTable<DdlScratch>();
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内DDL_MySQL与Oracle拒绝_其余可回滚(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);

                if (engine == DbEngine.MySql || engine == DbEngine.Oracle)
                {
                    using (WaahDBLTransaction transaction = db.BeginTransaction())
                    {
                        Assert.Throws<InvalidOperationException>(
                            delegate { db.Ddl.CreateTable<DdlScratch>(); });
                    }

                    return;
                }

                using (WaahDBLTransaction transaction = db.BeginTransaction())
                {
                    db.Ddl.CreateTable<DdlScratch>();
                    transaction.Rollback();
                }

                // DDL 随事务回滚：表应当不存在，查询必须是数据库错误。
                Assert.ThrowsAny<Exception>(delegate
                {
                    db.From<DdlScratch>().Count();
                });
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步建表_加列_删列_删表(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                await db.Ddl.CreateTableAsync<DdlScratch>();
                try
                {
                    db.InsertInto<DdlScratch>()
                        .Columns(x => new { x.Name, x.Qty })
                        .Values(new DdlScratch { Name = "a", Qty = 1m })
                        .Execute();

                    Assert.Equal(1L, await db.From<DdlScratch>().CountAsync());

                    DdlColumn note = new DdlColumn();
                    note.Name = "note";
                    note.ClrType = typeof(string);
                    note.Length = 100;
                    note.IsNullable = true;
                    await db.Ddl.AddColumnAsync<DdlScratch>(note);
                    await db.Ddl.DropColumnAsync<DdlScratch>("note");
                }
                finally
                {
                    await db.Ddl.DropTableAsync<DdlScratch>();
                }

                Assert.ThrowsAny<Exception>(delegate
                {
                    db.From<DdlScratch>().Count();
                });
            }
        }

        private static DdlColumn AlterableNameColumn(bool nullable)
        {
            DdlColumn column = new DdlColumn();
            column.Name = "name";
            column.ClrType = typeof(string);
            column.Length = 50;
            column.IsNullable = nullable;
            return column;
        }

        /// <summary>清理上次残留（删表不带 IF EXISTS：Oracle 21c 没有该写法）。</summary>
        private static void DropIfExists(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_ddl\"';"
                    + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
        }
    }

    /// <summary>DDL 冒烟专用实体（与 <see cref="RealDbTargets.TestSchema"/> 下的 smoke_ddl 对应）。</summary>
    [Table("smoke_ddl", Schema = RealDbTargets.TestSchema)]
    public class DdlScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 2)]
        public decimal Qty { get; set; }
    }
}
