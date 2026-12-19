using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D369：五引擎改名与改注释真库验证</b> —— 表改名 / 列改名 / 表注释 / 列注释。
    /// <para>
    /// <b>为什么必须跑真库</b>：这四组语句在五家上形态各异（<c>sp_rename</c> 的字符串参数、
    /// <c>RENAME TABLE</c>、<c>COMMENT ON</c>、扩展属性的 IF EXISTS 分支），渲染对不等于跑得通。
    /// 每条用例都<b>改完再读回</b>，读的是数据库自己的元数据，不是我们渲染出的文本。
    /// </para>
    /// <para>
    /// 只碰 <c>waahdbltest.smoke_rename</c>（Oracle / SQLite 折叠为 <c>waahdbltest_smoke_rename</c>）；
    /// 每条用例 finally 里把表删掉，入表前先幂等清理。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class RenameCommentTests
    {
        private const string TableName = "smoke_rename";

        /// <summary>
        /// 改名后的新表名。<b>刻意不带 schema 前缀</b>。
        /// <para>
        /// 这里踩过一次：折叠方言（Oracle / SQLite）下，<c>RenameTable("smoke_rename",
        /// "smoke_rename_2", "waahdbltest")</c> 会把 <c>"waahdbltest_smoke_rename"</c> 改名为
        /// <c>"smoke_rename_2"</c> —— 新名是<b>用户给什么就是什么</b>，不参与 schema 折叠。
        /// 若测试的清理逻辑按「折叠后的名字」去删（<c>SQLSHARPTEST_SMOKE_RENAME_2</c>），就删不到，
        /// 残留会让下一次 <c>CREATE TABLE</c> 报 ORA-00955。
        /// 所以清理一律按<b>裸名</b>删，与这里的调用形态对齐。
        /// </para>
        /// </summary>
        private const string RenamedTableName = "smoke_rename_new";

        // ───────────────────────── 表改名 ─────────────────────────

        /// <summary>
        /// 表改名后：新名查得到、旧名查不到、数据还在（改名不是重建）。
        /// <para>
        /// ★ <b>折叠方言（Oracle / SQLite）的改名会把表「脱出」schema 前缀</b>：
        /// <c>RenameTable("smoke_rename", "smoke_rename_new", "waahdbltest")</c> 在折叠方言下
        /// 是「<c>"waahdbltest_smoke_rename"</c> 改名为 <c>"smoke_rename_new"</c>」——
        /// 新名是用户给的原样裸名，<b>不会</b>再拼一次 schema。所以改完之后要用
        /// <c>schema = null</c> 去查，用 <c>"waahdbltest"</c> 反而查的是另一个（不存在的）对象。
        /// 这是改名语义的固有结果，不是缺陷：想让新名也带前缀，就把前缀写进 newName。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表改名_新名可查旧名消失_数据保留(DbEngine engine)
        {
            bool collapsed = engine == DbEngine.Oracle || engine == DbEngine.Sqlite;
            // 折叠方言：改成一个带前缀的新名，这样它仍在同一命名空间里，后续查/删都简单。
            string newName = collapsed ? RealDbTargets.TestSchema + "_" + RenamedTableName : RenamedTableName;
            string schemaForNew = collapsed ? null : RealDbTargets.TestSchema;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db, TableName);
                DropIfExists(engine, db, RenamedTableName);
                db.Ddl.CreateTable<RenameScratch>();

                try
                {
                    db.InsertInto<RenameScratch>()
                        .Columns(x => new { x.Name, x.Qty })
                        .Values(new RenameScratch { Name = "a", Qty = 1m })
                        .Execute();

                    db.Ddl.RenameTable(TableName, newName, RealDbTargets.TestSchema);

                    Assert.True(db.Schema.TableExists(newName, schemaForNew),
                        RealDbTargets.Tag(engine) + " 改名后的表应存在");
                    Assert.False(db.Schema.TableExists(TableName, RealDbTargets.TestSchema),
                        RealDbTargets.Tag(engine) + " 旧表名应消失");

                    // 数据保留是「改名而不是重建」的唯一证据。
                    //   非折叠方言：schema.table；折叠方言：单标识符就是 newName 本身。
                    string physicalRef = collapsed
                        ? RealDbTargets.Quote(engine, newName)
                        : RealDbTargets.Rel(engine, RealDbTargets.TestSchema, newName);
                    long count = db.Ado.ExecuteScalar<long>("SELECT COUNT(*) FROM " + physicalRef);
                    Assert.Equal(1L, count);
                }
                finally
                {
                    DropTableQuietly(engine, db, TableName);
                    DropTableQuietly(engine, db, RenamedTableName);
                }
            }
        }

        // ───────────────────────── 列改名 ─────────────────────────

        /// <summary>
        /// 列改名后：元数据里的列名变了、旧列名查不到、该列的值还在。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 列改名_元数据与数据同步迁移(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db, TableName);
                db.Ddl.CreateTable<RenameScratch>();

                try
                {
                    db.InsertInto<RenameScratch>()
                        .Columns(x => new { x.Name, x.Qty })
                        .Values(new RenameScratch { Name = "abc", Qty = 7m })
                        .Execute();

                    db.Ddl.RenameColumn(TableName, "name", "title", RealDbTargets.TestSchema);

                    IReadOnlyList<TableColumnDefinition> columns =
                        db.Schema.GetColumns(TableName, RealDbTargets.TestSchema);

                    Assert.Contains(columns, c => string.Equals(c.Name, "title", StringComparison.OrdinalIgnoreCase));
                    Assert.DoesNotContain(columns, c => string.Equals(c.Name, "name", StringComparison.OrdinalIgnoreCase));

                    // 值跟着列走：查新列名必须拿到原来写入的 'abc'。
                    string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
                    string value = db.Ado.ExecuteScalar<string>(
                        "SELECT " + RealDbTargets.Quote(engine, "title") + " FROM " + rel);
                    Assert.Equal("abc", value);
                }
                finally
                {
                    DropTableQuietly(engine, db, TableName);
                }
            }
        }

        // ───────────────────────── 表注释 ─────────────────────────

        /// <summary>
        /// 表注释：设置 → 读回 → 覆盖 → 读回 → 清除 → 读回为 null。
        /// <para>
        /// SQLite 没有注释语法，构建期就该拒绝 —— 用例走「拒绝」分支，不发任何 SQL。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表注释_设置_覆盖_清除(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db, TableName);

                if (engine == DbEngine.Sqlite)
                {
                    // 构建期拒绝，前提是表都不需要建 —— 守卫在发 SQL 之前抛。
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.SetTableComment(TableName, "订单", RealDbTargets.TestSchema); });
                    Assert.Equal("DDL.COMMENT", ex.Feature);
                    return;
                }

                db.Ddl.CreateTable<RenameScratch>();

                try
                {
                    db.Ddl.SetTableComment(TableName, "订单主表", RealDbTargets.TestSchema);
                    Assert.Equal("订单主表", db.Schema.GetTableComment(TableName, RealDbTargets.TestSchema));

                    // 覆盖：第二次写入必须替换而不是报「已存在」或追加。
                    db.Ddl.SetTableComment(TableName, "订单主表 v2", RealDbTargets.TestSchema);
                    Assert.Equal("订单主表 v2", db.Schema.GetTableComment(TableName, RealDbTargets.TestSchema));

                    db.Ddl.SetTableComment(TableName, null, RealDbTargets.TestSchema);
                    Assert.True(string.IsNullOrEmpty(
                        db.Schema.GetTableComment(TableName, RealDbTargets.TestSchema)),
                        RealDbTargets.Tag(engine) + " 清除注释后应读回空");
                }
                finally
                {
                    DropTableQuietly(engine, db, TableName);
                }
            }
        }

        /// <summary>
        /// 建表时已带注释 → 事后用 SetTableComment 覆盖。
        /// <para>
        /// 这条专打 SQL Server 的「add 在已存在时报错 / update 在不存在时报错」陷阱：
        /// 建表已经 add 过，这里必须走 update 分支。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表注释_建表已带注释_能被覆盖(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db, TableName);

                DdlTable table = new DdlTable();
                table.Name = TableName;
                table.Schema = RealDbTargets.TestSchema;
                table.Comment = "建表注释";

                DdlColumn id = new DdlColumn();
                id.Name = "id";
                id.ClrType = typeof(int);
                id.IsPrimary = true;
                id.IsIdentity = true;
                table.Columns.Add(id);

                DdlColumn name = new DdlColumn();
                name.Name = "name";
                name.ClrType = typeof(string);
                name.Length = 50;
                table.Columns.Add(name);

                db.Ddl.CreateTable(table);

                try
                {
                    Assert.Equal("建表注释", db.Schema.GetTableComment(TableName, RealDbTargets.TestSchema));

                    db.Ddl.SetTableComment(TableName, "改过的注释", RealDbTargets.TestSchema);
                    Assert.Equal("改过的注释", db.Schema.GetTableComment(TableName, RealDbTargets.TestSchema));
                }
                finally
                {
                    DropTableQuietly(engine, db, TableName);
                }
            }
        }

        // ───────────────────────── 列注释 ─────────────────────────

        /// <summary>
        /// 列注释：设置 → 读回 → 覆盖 → 读回 → 清除。
        /// <para>
        /// SQLite（没有语法）与 MySQL（MODIFY 会丢列定义）都在构建期拒绝，且<b>拒绝后列出的事实不变</b> ——
        /// 对 MySQL 这是最关键的一条：守卫必须真的没发 SQL，否则列定义可能已经被毁了。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 列注释_设置_覆盖_清除_或构建期拒绝且不改动列(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db, TableName);
                db.Ddl.CreateTable<RenameScratch>();

                try
                {
                    if (engine == DbEngine.Sqlite || engine == DbEngine.MySql)
                    {
                        // 拒绝前后整份列定义必须逐字段一致 —— 这是「守卫真的没发 SQL」的证据。
                        //   对 MySQL 尤其关键：若走了 MODIFY，类型 / 可空 / 长度会被清掉，
                        //   而数据库不会报错，事后没人能发现。
                        string before = DescribeColumns(db, TableName);

                        WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.SetColumnComment(TableName, "name", "姓名", RealDbTargets.TestSchema); });
                        Assert.Equal("DDL.COMMENT", ex.Feature);

                        Assert.Equal(before, DescribeColumns(db, TableName));
                        return;
                    }

                    db.Ddl.SetColumnComment(TableName, "name", "姓名", RealDbTargets.TestSchema);
                    Assert.Equal("姓名", db.Schema.GetColumn(TableName, "name", RealDbTargets.TestSchema).Comment);

                    db.Ddl.SetColumnComment(TableName, "name", "姓名 v2", RealDbTargets.TestSchema);
                    Assert.Equal("姓名 v2", db.Schema.GetColumn(TableName, "name", RealDbTargets.TestSchema).Comment);

                    db.Ddl.SetColumnComment(TableName, "name", null, RealDbTargets.TestSchema);
                    Assert.True(string.IsNullOrEmpty(
                        db.Schema.GetColumn(TableName, "name", RealDbTargets.TestSchema).Comment),
                        RealDbTargets.Tag(engine) + " 清除列注释后应读回空");
                }
                finally
                {
                    DropTableQuietly(engine, db, TableName);
                }
            }
        }

        // ───────────────────────── 异步对称 ─────────────────────────

        /// <summary>
        /// 异步入口与同步入口行为一致（P-01：多出口只修一处是高频缺陷）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步改名与注释_与同步一致(DbEngine engine)
        {
            bool collapsed = engine == DbEngine.Oracle || engine == DbEngine.Sqlite;
            string newName = collapsed ? RealDbTargets.TestSchema + "_" + RenamedTableName : RenamedTableName;
            string schemaForNew = collapsed ? null : RealDbTargets.TestSchema;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db, TableName);
                DropIfExists(engine, db, RenamedTableName);
                await db.Ddl.CreateTableAsync<RenameScratch>();

                try
                {
                    await db.Ddl.RenameColumnAsync(TableName, "name", "title", RealDbTargets.TestSchema);
                    Assert.True(db.Schema.ColumnExists(TableName, "title", RealDbTargets.TestSchema));

                    await db.Ddl.RenameTableAsync(TableName, newName, RealDbTargets.TestSchema);
                    Assert.True(db.Schema.TableExists(newName, schemaForNew));

                    if (engine != DbEngine.Sqlite)
                    {
                        await db.Ddl.SetTableCommentAsync(newName, "异步注释", schemaForNew);
                        Assert.Equal("异步注释", db.Schema.GetTableComment(newName, schemaForNew));
                    }

                    if (engine != DbEngine.Sqlite && engine != DbEngine.MySql)
                    {
                        await db.Ddl.SetColumnCommentAsync(newName, "title", "标题", schemaForNew);
                        Assert.Equal("标题", db.Schema.GetColumn(newName, "title", schemaForNew).Comment);
                    }
                }
                finally
                {
                    DropTableQuietly(engine, db, TableName);
                    DropTableQuietly(engine, db, RenamedTableName);
                }
            }
        }

        // ───────────────────────── 清理 ─────────────────────────

        /// <summary>把整份列定义拍平成一行文本，用于「拒绝前后完全没变」的比对。</summary>
        private static string DescribeColumns(WaahDBLContext db, string table)
        {
            IReadOnlyList<TableColumnDefinition> columns =
                db.Schema.GetColumns(table, RealDbTargets.TestSchema);

            return string.Join(" | ", columns.Select(delegate(TableColumnDefinition c)
            {
                return c.Name + ":" + c.DataType
                    + ":len=" + (c.Length == null ? "-" : c.Length.Value.ToString())
                    + ":prec=" + (c.Precision == null ? "-" : c.Precision.Value.ToString())
                    + ":scale=" + (c.Scale == null ? "-" : c.Scale.Value.ToString())
                    + ":null=" + (c.IsNullable ? "1" : "0")
                    + ":id=" + (c.IsIdentity ? "1" : "0")
                    + ":def=" + (c.DefaultValue ?? "-");
            }));
        }

        /// <summary>
        /// 清理上次残留：<b>裸名 + 折叠名各删一次</b>。
        /// <para>
        /// 为什么两种都要删：改名用例会让表的物理名从「折叠形态」变成「裸名形态」
        /// （折叠方言下 <c>"waahdbltest_smoke_rename"</c> → <c>"smoke_rename_new"</c>，
        /// 新名不参与折叠）；用例中途失败时，两种形态都可能留在库里。
        /// 只删一种就会残留，下一次 <c>CREATE TABLE</c> 撞上 ORA-00955 / SQLite "already exists"。
        /// </para>
        /// </summary>
        private static void DropIfExists(DbEngine engine, WaahDBLContext db, string table)
        {
            if (engine == DbEngine.Oracle)
            {
                // ★ 折叠形态在 Oracle 里是**加引号创建的小写**（渲染器一律 QuoteIdentifier，
                //   引号让 Oracle 保留大小写）—— 不是「未加引号 ⇒ 大写」。早先按大写去删，
                //   删的是不存在的对象（-942 被吞），于是一次失败就留下永久的残留。
                //   两种形态都按小写原样加引号删。
                DropOracleTable(db, RealDbTargets.TestSchema + "_" + table);
                DropOracleTable(db, table);
                return;
            }

            if (engine == DbEngine.Sqlite)
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"" + RealDbTargets.TestSchema + "_" + table + "\"");
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"" + table + "\"");
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS "
                + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, table));
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, table));
        }

        /// <summary>Oracle 删表（21c 无 DROP TABLE IF EXISTS）：表不存在时吞掉 ORA-00942。</summary>
        private static void DropOracleTable(WaahDBLContext db, string physicalName)
        {
            // 一律加引号 + 原样小写：本库所有 DDL 都是 QuoteIdentifier 出来的，Oracle 因此
            //   保留了小写对象名。不加引号会去找同名的大写对象 —— 那不是同一个东西。
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\"';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }

        /// <summary>
        /// finally 里的删表：<b>折叠名与裸名各试一次</b>，本身失败不抛。
        /// <para>
        /// 为什么两种都试：用例可能把表改名成带前缀的形态（折叠方言下为了让新名仍留在
        /// schema 命名空间里），也可能改名前就失败 —— 物理名落在哪一种不确定。
        /// 这里只负责尽力清理，任何异常都不能盖住断言失败的真实原因。
        /// </para>
        /// </summary>
        private static void DropTableQuietly(DbEngine engine, WaahDBLContext db, string table)
        {
            try
            {
                DropIfExists(engine, db, table);
            }
            catch (Exception)
            {
                // 表可能已被改名为别的名字 ⇒ 这里不报。
            }

            string prefixed = RealDbTargets.TestSchema + "_" + table;
            try
            {
                DropIfExists(engine, db, prefixed);
            }
            catch (Exception)
            {
                // 同上。
            }
        }
    }

    /// <summary>改名 / 注释冒烟专用实体（与 <c>smoke_rename</c> 对应）。</summary>
    [Table("smoke_rename", Schema = RealDbTargets.TestSchema)]
    public class RenameScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 2)]
        public decimal Qty { get; set; }
    }
}
