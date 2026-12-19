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
    /// <b>D376：部分索引 / <c>INCLUDE</c> 覆盖列 / 表级 CHECK / 索引改名 —— 五引擎真库验证</b>。
    /// <para>
    /// 这四项共同的特点是「<b>渲染出一条合法 SQL 很容易，做对不容易</b>」：
    /// </para>
    /// <list type="number">
    /// <item>部分索引：谓词写进 SQL 不代表索引真的只收符合条件的行 —— 要读<b>目录</b>证明
    /// （SQL Server 是 <c>sys.indexes.filter_definition</c>，PostgreSQL 是 <c>pg_get_indexdef</c>，
    /// SQLite 是 <c>sqlite_master.sql</c>）；</item>
    /// <item><c>INCLUDE</c>：覆盖列<b>不能变成键列</b> —— 键列数变了，索引的语义就变了。
    /// PostgreSQL 用 <c>indnkeyatts / indnatts</c> 比出来，SQL Server 看 <c>is_included_column</c>；</item>
    /// <item>表级 CHECK：建表成功不代表约束生效 —— 要插一条违规行看它被拒否；</item>
    /// <item>索引改名：★ <b>SQL Server 的 <c>@objname</c> 是三段</b>（<c>schema.table.index</c>），
    /// 与约束的两段不同（D375 的坑）。写错在真库报「找不到对象」，渲染层看不出来。</item>
    /// </list>
    /// <para>
    /// MySQL 与 Oracle 对前三项里的部分索引 / <c>INCLUDE</c> 是<b>构建期否决</b>，
    /// 本文件把两个出口（执行门面 + 脚本门面）都断言到。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class IndexFeaturesTests
    {
        private const string TableName = "smoke_idxf";
        private const string IndexName = "ix_smoke_idxf_qty";
        private const string IndexName2 = "ix_smoke_idxf_qty_v2";
        private const string IncludeIndex = "ix_smoke_idxf_inc";

        // ───────────────────────── 部分索引 ─────────────────────────

        /// <summary>
        /// 部分索引：三家建得出来，且<b>目录里真的带谓词</b>；MySQL / Oracle 两个出口都拒。
        /// <para>
        /// 断言分两层：① <c>db.Schema.IndexExists</c> 说索引在（排除「静默没建」）；
        /// ② 目录里的定义文本含 <c>WHERE</c>（排除「建成了覆盖全表的索引」）。
        /// 只断①会在丢谓词时照样绿 —— 那正是「渲染对 ≠ 做对」最典型的形态。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 部分索引_目录里真的带谓词(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (engine == DbEngine.MySql || engine == DbEngine.Oracle)
                    {
                        WaahDBL.NotSupportedException exec = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateIndex(TableName, FilteredIndex(), RealDbTargets.TestSchema); });
                        Assert.Equal("DDL.INDEX", exec.Feature);

                        // 脚本出口不执行 SQL，最容易漏守卫（P-01）—— 必须单独断言。
                        WaahDBL.NotSupportedException script = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate
                            {
                                db.Ddl.Script.CreateIndex(
                                    TableName, FilteredIndex(), RealDbTargets.TestSchema);
                            });
                        Assert.Equal("DDL.INDEX", script.Feature);
                        return;
                    }

                    db.Ddl.CreateIndex(TableName, FilteredIndex(), RealDbTargets.TestSchema);

                    Assert.True(db.Schema.IndexExists(TableName, IndexName, RealDbTargets.TestSchema));

                    // ② 目录里真的带谓词。<b>三家的原文形态不同</b>：SQL Server 的
                    //   filter_definition 只有谓词本身（`([QTY]>(0))`，不带 WHERE 关键字），
                    //   PostgreSQL 的 pg_get_indexdef / SQLite 的 sqlite_master.sql 是完整定义
                    //   （含 WHERE）。所以「非空」是共同判据，WHERE 只能对后两家断言。
                    string definition = IndexDefinition(engine, db);
                    Assert.False(string.IsNullOrWhiteSpace(definition));
                    if (engine != DbEngine.SqlServer)
                    {
                        Assert.Contains("WHERE", definition.ToUpperInvariant());
                    }

                    // ③ 读回侧：部分索引必须出现在 Indexes 里（D376 之前它被过滤掉，
                    //   导致 IndexExists 对已存在的索引返回 false）。
                    TableIndexDefinition readBack = FindIndex(
                        db.Schema.GetIndexes(TableName, RealDbTargets.TestSchema), IndexName);
                    Assert.NotNull(readBack);

                    if (engine == DbEngine.Sqlite)
                    {
                        // SQLite 的谓词只在 sqlite_master.sql 文本里，读不到 ⇒ 恒 null。
                        // 断言 null 是为了钉住「别把 null 当成没有谓词」这条契约。
                        Assert.Null(readBack.Filter);
                    }
                    else
                    {
                        Assert.Contains("qty", readBack.Filter, StringComparison.OrdinalIgnoreCase);
                    }
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── INCLUDE ─────────────────────────

        /// <summary>
        /// <c>INCLUDE</c> 覆盖列：SQL Server / PostgreSQL 建得出来，且<b>覆盖列不进键</b>。
        /// <para>
        /// 「不进键」怎么证明：PostgreSQL 比 <c>indnkeyatts</c>（键列数）与 <c>indnatts</c>（总列数）——
        /// 覆盖列只加后者；SQL Server 数 <c>is_included_column = 1</c> 的列。
        /// 若实现把覆盖列并进键，两个断言都会红 —— 而查询 <c>IndexExists</c> 那种弱断言不会。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void INCLUDE覆盖列_进索引但不作键列(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    DdlIndex index = new DdlIndex();
                    index.Name = IncludeIndex;
                    index.Columns.Add(new DdlIndexColumn("code"));
                    index.IncludeColumns.Add("qty");

                    if (engine != DbEngine.SqlServer && engine != DbEngine.PostgreSql)
                    {
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateIndex(TableName, index, RealDbTargets.TestSchema); });
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate
                            {
                                db.Ddl.Script.CreateIndex(TableName, index, RealDbTargets.TestSchema);
                            });
                        return;
                    }

                    db.Ddl.CreateIndex(TableName, index, RealDbTargets.TestSchema);
                    Assert.True(db.Schema.IndexExists(TableName, IncludeIndex, RealDbTargets.TestSchema));

                    if (engine == DbEngine.PostgreSql)
                    {
                        // indnkeyatts = 键列数（1），indnatts = 键 + 覆盖（2）。
                        object shape = db.Ado.ExecuteScalar(
                            "SELECT i.indnkeyatts || '/' || i.indnatts FROM pg_index i"
                            + " JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = '"
                            + IncludeIndex + "'");
                        Assert.Equal("1/2", Convert.ToString(shape));
                    }
                    else
                    {
                        object included = db.Ado.ExecuteScalar(
                            "SELECT COUNT(*) FROM sys.index_columns ic"
                            + " JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id"
                            + " WHERE i.name = '" + IncludeIndex + "' AND ic.is_included_column = 1");
                        Assert.Equal(1, Convert.ToInt32(included));
                    }
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 表级 CHECK ─────────────────────────

        /// <summary>
        /// 表级可命名 CHECK：建表时内联，<b>违规行插不进去</b>，且四家能按名删掉。
        /// <para>
        /// 与 D374（读）合起来是闭环：建表写进去 → 目录读得回 → 按名字删得掉。
        /// SQLite 只能到「插不进去」为止 —— 它没有 <c>ALTER TABLE DROP CONSTRAINT</c>，
        /// 这里顺带断言脚本出口也拒。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表级CHECK_建表自带且能按名删(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTableWithCheck(engine));

                    // ① 约束真的生效：违规行被拒。
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 1, "a", -1); });

                    if (engine == DbEngine.Sqlite)
                    {
                        // ② SQLite 没有 DROP CONSTRAINT：两个出口都构建期拒。
                        Assert.Throws<WaahDBL.NotSupportedException>(delegate
                        {
                            db.Ddl.DropCheckConstraint(TableName, CheckName(), RealDbTargets.TestSchema);
                        });
                        Assert.Throws<WaahDBL.NotSupportedException>(delegate
                        {
                            db.Ddl.Script.DropCheckConstraint(
                                TableName, CheckName(), RealDbTargets.TestSchema);
                        });
                        return;
                    }

                    // ② 约束名可用（默认名 CK_<表名> 与建表口同一口径）：按名删得掉。
                    db.Ddl.DropCheckConstraint(TableName, CheckName(), RealDbTargets.TestSchema);

                    // ③ 删掉后违规行能写了 —— 证明删的是那条约束本身。
                    Insert(db, 2, "b", -2);
                    Assert.Equal(1L, db.From<IxfScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 读回闭环：建表时写的表级 CHECK，<c>db.Ddl.GetTable</c> 能读到（D374 的读侧）。
        /// <para>
        /// SQLite 读不到 CHECK（<c>ReadsCheckConstraints = false</c>）—— 这里断言它返回空，
        /// 而<b>不是</b>断言「表上没有约束」。这两件事在 SQLite 上无法区分，属性文档已写明。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表级CHECK_读回能看见(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTableWithCheck(engine));

                    TableDefinition def = db.Ddl.GetTable(TableName, RealDbTargets.TestSchema);

                    if (engine == DbEngine.Sqlite)
                    {
                        Assert.Empty(def.CheckConstraints);
                        return;
                    }

                    Assert.NotEmpty(def.CheckConstraints);
                    bool found = false;
                    for (int i = 0; i < def.CheckConstraints.Count; i++)
                    {
                        TableCheckConstraint check = def.CheckConstraints[i];
                        if (string.Equals(check.Name, CheckName(), StringComparison.OrdinalIgnoreCase))
                        {
                            found = true;
                            Assert.Contains("qty", check.Expression, StringComparison.OrdinalIgnoreCase);
                        }
                    }

                    Assert.True(found, "读回的 CHECK 里没有 " + CheckName());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 索引改名 ─────────────────────────

        /// <summary>
        /// 索引改名：四家能做，SQLite 两个出口都拒。
        /// <para>
        /// ★ <b>SQL Server 的 <c>@objname</c> 是三段 <c>schema.table.index</c></b> ——
        /// 与约束改名（两段）不同，因为索引挂在<b>表</b>上、约束是 <b>schema 级</b>对象。
        /// 拼错成两段时 <c>sp_rename</c> 报「找不到对象」或改错东西，渲染层完全看不出来。
        /// </para>
        /// <para>
        /// 断言用「旧名没了 + 新名在」两条：只断新名在的话，一个「建了新索引但没删旧的」
        /// 实现也能过（虽然这里没有这种可能，但判据要写全）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 索引改名_旧名没了新名可用(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (engine == DbEngine.Sqlite)
                    {
                        WaahDBL.NotSupportedException exec = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate
                            {
                                db.Ddl.RenameIndex(
                                    TableName, IndexName, IndexName2, RealDbTargets.TestSchema);
                            });
                        Assert.Equal("DDL.INDEX", exec.Feature);

                        WaahDBL.NotSupportedException script = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate
                            {
                                db.Ddl.Script.RenameIndex(
                                    TableName, IndexName, IndexName2, RealDbTargets.TestSchema);
                            });
                        Assert.Equal("DDL.INDEX", script.Feature);
                        return;
                    }

                    DdlIndex index = new DdlIndex();
                    index.Name = IndexName;
                    index.Columns.Add(new DdlIndexColumn("qty"));
                    db.Ddl.CreateIndex(TableName, index, RealDbTargets.TestSchema);
                    Assert.True(db.Schema.IndexExists(TableName, IndexName, RealDbTargets.TestSchema));

                    db.Ddl.RenameIndex(TableName, IndexName, IndexName2, RealDbTargets.TestSchema);

                    Assert.False(db.Schema.IndexExists(TableName, IndexName, RealDbTargets.TestSchema));
                    Assert.True(db.Schema.IndexExists(TableName, IndexName2, RealDbTargets.TestSchema));

                    // 新名字能被同一条 API 定位并删掉 —— 这才是「改名成功」的完整定义。
                    db.Ddl.DropIndex(TableName, IndexName2, RealDbTargets.TestSchema);
                    Assert.False(db.Schema.IndexExists(TableName, IndexName2, RealDbTargets.TestSchema));
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 索引改名的异步入口做同一件事（同步 / 异步是两条执行路径，只测同步会漏）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 索引改名_异步一致(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // 同步出口的否决已在上面那条用例钉过；异步只是同一渲染的另一条执行路径。
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    await db.Ddl.CreateTableAsync(BuildTable()).ConfigureAwait(false);

                    DdlIndex index = new DdlIndex();
                    index.Name = IndexName;
                    index.Columns.Add(new DdlIndexColumn("qty"));
                    await db.Ddl.CreateIndexAsync(TableName, index, RealDbTargets.TestSchema).ConfigureAwait(false);

                    await db.Ddl.RenameIndexAsync(
                        TableName, IndexName, IndexName2, RealDbTargets.TestSchema).ConfigureAwait(false);

                    Assert.True(db.Schema.IndexExists(TableName, IndexName2, RealDbTargets.TestSchema));
                    Assert.False(db.Schema.IndexExists(TableName, IndexName, RealDbTargets.TestSchema));
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 夹具 ─────────────────────────

        private static string CheckName()
        {
            return "CK_" + TableName;
        }

        private static TableIndexDefinition FindIndex(IList<TableIndexDefinition> indexes, string name)
        {
            for (int i = 0; i < indexes.Count; i++)
            {
                if (string.Equals(indexes[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return indexes[i];
                }
            }

            return null;
        }

        /// <summary>
        /// 部分索引的谓词统一写裸列名 <c>qty</c>：三家（SS / PG / SQLite）都不区分大小写地解析
        /// 未加引号的标识符，本库建表用引用符包的是同一批小写名字，所以裸名能找到列。
        /// </summary>
        private static DdlIndex FilteredIndex()
        {
            DdlIndex index = new DdlIndex();
            index.Name = IndexName;
            index.Columns.Add(new DdlIndexColumn("qty"));
            index.Filter = "qty > 0";
            return index;
        }

        /// <summary>
        /// 目录里的索引定义文本：SQL Server 取 <c>filter_definition</c>，PostgreSQL 取
        /// <c>pg_get_indexdef</c>，SQLite 取 <c>sqlite_master.sql</c>。
        /// <para>
        /// 三家形态不同，但共同点是「都只在目录里，读不回来就是没写进去」。
        /// </para>
        /// </summary>
        private static string IndexDefinition(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.SqlServer)
            {
                object text = db.Ado.ExecuteScalar(
                    "SELECT ISNULL(filter_definition, N'') FROM sys.indexes"
                    + " WHERE name = N'" + IndexName + "'"
                    + " AND object_id = OBJECT_ID(N'" + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName) + "')");
                return Convert.ToString(text);
            }

            if (engine == DbEngine.PostgreSql)
            {
                object text = db.Ado.ExecuteScalar(
                    "SELECT pg_get_indexdef(i.indexrelid) FROM pg_index i"
                    + " JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = '" + IndexName + "'");
                return Convert.ToString(text);
            }

            object sql = db.Ado.ExecuteScalar(
                "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = '"
                + RealDbTargets.TestSchema + "_" + IndexName + "'");
            if (sql == null)
            {
                sql = db.Ado.ExecuteScalar(
                    "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = '" + IndexName + "'");
            }

            return Convert.ToString(sql);
        }

        private static void Insert(WaahDBLContext db, int id, string code, int qty)
        {
            db.InsertInto<IxfScratch>()
                .Columns(x => new { x.Id, x.Code, x.Qty })
                .Values(new IxfScratch { Id = id, Code = code, Qty = qty })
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

        /// <summary>
        /// 带表级 CHECK 的建表定义。<b>表达式按引擎取引用形态</b> —— Oracle 的列实际叫
        /// <c>"qty"</c>，写裸 <c>qty</c> 会 ORA-00904（D371 / D375 的坑，这里第三次）。
        /// </summary>
        private static DdlTable BuildTableWithCheck(DbEngine engine)
        {
            DdlTable table = BuildTable();

            DdlTableCheckConstraint check = new DdlTableCheckConstraint();
            check.Expression = engine == DbEngine.Oracle ? "\"qty\" > 0" : "qty > 0";
            table.CheckConstraints.Add(check);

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
                db.Ado.ExecuteSql(
                    "DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_" + TableName));
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, TableName));
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, TableName));
        }

        private static void DropOracleTable(WaahDBLContext db, string physicalName)
        {
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\" CASCADE CONSTRAINTS';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }
    }

    /// <summary>索引 / 表级 CHECK 用例的实体（与 <c>smoke_idxf</c> 对应）。</summary>
    [Table("smoke_idxf", Schema = RealDbTargets.TestSchema)]
    public class IxfScratch
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "code", Length = 20)]
        public string Code { get; set; }

        [Column(Name = "qty")]
        public int Qty { get; set; }
    }
}
