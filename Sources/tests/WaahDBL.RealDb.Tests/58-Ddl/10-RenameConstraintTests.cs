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
    /// <b>D375：约束改名 —— 五引擎真库验证</b>（SQL Server / PostgreSQL / Oracle 能做，
    /// MySQL / SQLite 没有语法，本文件把「构建期否决」也钉住）。
    /// <para>
    /// <b>为什么必须跑真库</b>：改名在渲染层只是一句 <c>RENAME CONSTRAINT</c>（SQL Server 是
    /// <c>sp_rename</c>），但它有三件只能实测的事：
    /// ① 旧名字真的没了；② <b>约束本身还在</b>（不是悄悄删了又建）；③ 新名字能被同一条 API 定位。
    /// 渲染对 ≠ 改对了。
    /// </para>
    /// <para>
    /// <b>「约束还在」怎么证明</b>：改名前后各插一条违规数据。改名后仍然插不进去 ⇒ 约束对象活着；
    /// 如果实现偷偷做成 DROP + ADD，中间失败一次就会留下「没有约束」的表，而这条断言会红。
    /// </para>
    /// <para>
    /// <b>SQL Server 的 <c>@objname</c> 是现场证据</b>：它只能两段（<c>schema.constraint</c>），
    /// 三段会被当成 <c>database.schema.object</c>；主键与 CHECK 两种约束都改得动，
    /// 才说明 <c>@objtype = 'OBJECT'</c> 用对了。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class RenameConstraintTests
    {
        private const string TableName = "smoke_rc";

        private const string CheckName = "CK_SMOKE_RC_QTY";
        private const string CheckName2 = "CK_SMOKE_RC_QTY_V2";

        // ───────────────────────── CHECK 改名 ─────────────────────────

        /// <summary>
        /// 改 CHECK 的名字：旧名不再认、约束仍然生效、新名能删掉。
        /// <para>
        /// 三步缺一不可 —— 只验「新名能删」的话，一个「先 DROP 再 ADD」的实现也能过；
        /// 中间那句「违规数据仍然插不进去」才是「对象被改名而不是被替换」的证据。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 检查约束改名_旧名失效_约束本身还在(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (RefusesRename(engine, db))
                    {
                        return;
                    }

                    db.Ddl.AddCheckConstraint(
                        TableName, CheckExpressionFor(engine), CheckName, RealDbTargets.TestSchema);

                    // 先证明约束真的生效：违规行插不进去。
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 1, "a", -1); });

                    db.Ddl.RenameConstraint(TableName, CheckName, CheckName2, RealDbTargets.TestSchema);

                    // ① 旧名字已经不存在 —— 按旧名删必须失败。否则说明改名压根没发生。
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.Ddl.DropCheckConstraint(TableName, CheckName, RealDbTargets.TestSchema);
                    });

                    // ② 约束本身还在（改名 ≠ 删了重建）：违规数据仍然插不进去。
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 2, "b", -2); });

                    // ③ 新名字能定位到它：删掉之后违规行就能写了。
                    db.Ddl.DropCheckConstraint(TableName, CheckName2, RealDbTargets.TestSchema);
                    Insert(db, 3, "c", -3);

                    Assert.Equal(1L, db.From<RcScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 目录读回的是新名字（D374 的读侧能力在这里当判据用）。
        /// <para>
        /// <b>为什么不只比条数</b>：改名失败但「又 ADD 了一个」的实现，条数同样是 1。
        /// 必须同时断言「有新名」且「没有旧名」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 检查约束改名_目录读回的是新名字(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (RefusesRename(engine, db))
                    {
                        return;
                    }

                    db.Ddl.AddCheckConstraint(
                        TableName, CheckExpressionFor(engine), CheckName, RealDbTargets.TestSchema);
                    db.Ddl.RenameConstraint(TableName, CheckName, CheckName2, RealDbTargets.TestSchema);

                    TableDefinition definition = db.Ddl.GetTable(TableName, RealDbTargets.TestSchema);

                    bool hasNew = false;
                    bool hasOld = false;
                    IReadOnlyList<TableCheckConstraint> checks = definition.CheckConstraints;
                    for (int i = 0; i < checks.Count; i++)
                    {
                        // 目录给的物理名大小写未必与传入一致（Oracle 存的是建表时的引用形态），只比内容。
                        if (string.Equals(checks[i].Name, CheckName2, StringComparison.OrdinalIgnoreCase))
                        {
                            hasNew = true;
                        }

                        if (string.Equals(checks[i].Name, CheckName, StringComparison.OrdinalIgnoreCase))
                        {
                            hasOld = true;
                        }
                    }

                    Assert.True(hasNew, "改完之后目录里读不到新名字 " + CheckName2 + "。");
                    Assert.False(hasOld, "改完之后目录里还留着旧名字 " + CheckName + "。");
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 主键改名 ─────────────────────────

        /// <summary>
        /// 主键改名：主键约束照样生效，删的时候要用新名字。
        /// <para>
        /// <b>为什么单独测主键</b>：SQL Server 的 <c>sp_rename</c> 对四种约束都收 <c>'OBJECT'</c>，
        /// 但主键在有的版本里被当成「索引 + 约束」双份对象；这条用例证明按约束走 <c>OBJECT</c>
        /// 确实改得动主键（写 <c>'INDEX'</c> 会报错）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 主键约束改名_主键仍然生效_新名能删(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (RefusesRename(engine, db))
                    {
                        return;
                    }

                    string defaultName = "PK_" + TableName;
                    string renamed = defaultName + "_V2";

                    Insert(db, 1, "a", 1);
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 1, "b", 2); });

                    db.Ddl.RenameConstraint(TableName, defaultName, renamed, RealDbTargets.TestSchema);

                    // 主键还活着：同一个 id 再插一次仍然被拒。
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 1, "c", 3); });

                    // 按新名字能删掉主键 —— 删掉之后重复 id 就能进。
                    db.Ddl.DropPrimaryKey(TableName, renamed, RealDbTargets.TestSchema);
                    Insert(db, 1, "d", 4);

                    Assert.Equal(2L, db.From<RcScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 同步 / 异步一致 ─────────────────────────

        /// <summary>
        /// 异步入口做同一件事：改完之后行为与同步版一模一样。
        /// <para>
        /// 两个门面（<c>db.Ddl</c> / <c>db.Ddl.Script</c>）共用一份渲染，但同步 / 异步是两条执行路径，
        /// 只测同步会漏掉异步那条。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 约束改名_异步与同步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (RefusesRename(engine, db))
                    {
                        return;
                    }

                    await db.Ddl.AddCheckConstraintAsync(
                        TableName, CheckExpressionFor(engine), CheckName, RealDbTargets.TestSchema).ConfigureAwait(false);

                    await db.Ddl.RenameConstraintAsync(
                        TableName, CheckName, CheckName2, RealDbTargets.TestSchema).ConfigureAwait(false);

                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 1, "a", -1); });

                    await db.Ddl.DropCheckConstraintAsync(
                        TableName, CheckName2, RealDbTargets.TestSchema).ConfigureAwait(false);

                    Insert(db, 2, "b", -2);
                    Assert.Equal(1L, db.From<RcScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 构建期否决 ─────────────────────────

        /// <summary>
        /// MySQL 与 SQLite 没有约束改名语法：<b>两个出口都要拒</b>（执行门面 + 脚本门面）。
        /// <para>
        /// 只测执行门面会漏掉脚本出口 —— 那条路径不执行 SQL，正是「守卫漏一个出口」最容易发生的地方
        /// （P-01）。这里两条都断言，报文里的 Feature 固定为 <c>DDL.CONSTRAINT</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 约束改名_MySQL与SQLite两个出口都构建期否决(DbEngine engine)
        {
            if (engine != DbEngine.MySql && engine != DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                WaahDBL.NotSupportedException exec = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ddl.RenameConstraint(TableName, CheckName, CheckName2, RealDbTargets.TestSchema);
                });
                Assert.Equal("DDL.CONSTRAINT", exec.Feature);

                WaahDBL.NotSupportedException script = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ddl.Script.RenameConstraint(TableName, CheckName, CheckName2, RealDbTargets.TestSchema);
                });
                Assert.Equal("DDL.CONSTRAINT", script.Feature);
            }
        }

        // ───────────────────────── 夹具 ─────────────────────────

        /// <summary>
        /// 「这家没有改名语法」时统一拒绝并让用例提前返回。
        /// <para>
        /// 断言放在这里而不是各用例里：两家方言的否决报文是同一条，重复写三遍必然有一处会漂。
        /// </para>
        /// </summary>
        private static bool RefusesRename(DbEngine engine, WaahDBLContext db)
        {
            if (engine != DbEngine.MySql && engine != DbEngine.Sqlite)
            {
                return false;
            }

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
            {
                db.Ddl.RenameConstraint(TableName, CheckName, CheckName2, RealDbTargets.TestSchema);
            });
            Assert.Equal("DDL.CONSTRAINT", ex.Feature);
            return true;
        }

        /// <summary>
        /// CHECK 表达式按引擎取：<b>Oracle 必须用建表时的引用形态</b>。
        /// <para>
        /// 本库建表一律 <c>QuoteIdentifier</c>，Oracle 于是把列名原样存成 <c>"qty"</c>；
        /// 表达式里写裸 <c>qty</c> 会 ORA-00904（D371 的坑，这里第二次现身）。
        /// 其余两家裸名不区分大小写，写 <c>qty</c> 即可 —— 用它们的引用形式反而是方言噪音。
        /// </para>
        /// </summary>
        private static string CheckExpressionFor(DbEngine engine)
        {
            return engine == DbEngine.Oracle ? "\"qty\" > 0" : "qty > 0";
        }

        private static void Insert(WaahDBLContext db, int id, string code, int qty)
        {
            db.InsertInto<RcScratch>()
                .Columns(x => new { x.Id, x.Code, x.Qty })
                .Values(new RcScratch { Id = id, Code = code, Qty = qty })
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
            id.IsPrimary = true;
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

        private static void DropIfExists(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                DropOracleTable(db, RealDbTargets.TestSchema + "_" + TableName);
                DropOracleTable(db, TableName);
                return;
            }

            if (engine == DbEngine.Sqlite)
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_" + TableName));
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, TableName));
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, TableName));
        }

        private static void DropOracleTable(WaahDBLContext db, string physicalName)
        {
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\"';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }
    }

    /// <summary>约束改名用例的实体（与 <c>smoke_rc</c> 对应）。</summary>
    [Table("smoke_rc", Schema = RealDbTargets.TestSchema)]
    public class RcScratch
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "code", Length = 20)]
        public string Code { get; set; }

        [Column(Name = "qty")]
        public int Qty { get; set; }
    }
}
