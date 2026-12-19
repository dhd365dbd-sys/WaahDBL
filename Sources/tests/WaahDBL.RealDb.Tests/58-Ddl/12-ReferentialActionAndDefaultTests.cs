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
    /// <b>D377 / D378：外键 <c>ON UPDATE</c> 与命名默认值约束 —— 五引擎真库验证</b>。
    /// <para>
    /// 两项都是「渲染出一条合法 SQL 很容易，做对不容易」：
    /// </para>
    /// <list type="number">
    /// <item><c>ON UPDATE CASCADE</c>：语句里出现这四个字不代表级联更新真的生效 ——
    /// 要<b>改父键</b>再看子行的外键列跟不跟。而且 Oracle <b>根本没有这个子句</b>
    /// （不是「选项不支持」，是语法里没有），所以它在两个出口都必须构建期抛；</item>
    /// <item>命名默认值：<c>CONSTRAINT DF_x DEFAULT 0</c> <b>只有 SQL Server 兑现</b>。
    /// PostgreSQL 的语法接受前缀但<b>不保存名字</b>（默认值在 <c>pg_attrdef</c>，
    /// <c>DROP CONSTRAINT x</c> 会报不存在）—— 本文件用一条原句探测钉住这个事实，
    /// 免得以后有人「顺手」把 PG 也放行。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ReferentialActionAndDefaultTests
    {
        private const string ParentTable = "smoke_fkupd";
        private const string ChildTable = "smoke_fkupd_child";
        private const string DefaultTable = "smoke_dfname";
        private const string DefaultConstraint = "DF_SMOKE_QTY";

        // ───────────────────────── 外键 ON UPDATE ─────────────────────────

        /// <summary>
        /// <c>ON UPDATE CASCADE</c>：① 目录读回是 <c>Cascade</c>（同步 + 异步两条通道）；
        /// ② <b>改父键，子行的外键列跟着变</b>（这才是「兑现」的证据）。
        /// <para>
        /// Oracle：两个出口都断言 <c>DDL.FOREIGN KEY</c> 抛；SQLite：目录读回照测，
        /// 但<b>不做行为断言</b> —— 它的外键强制默认关闭（<c>PRAGMA foreign_keys</c> 是连接级开关，
        /// 本项目连接串没开），行不动不说明渲染错。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 外键ON_UPDATE_读回与级联(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildParentTable());

                    if (engine == DbEngine.Oracle)
                    {
                        WaahDBL.NotSupportedException exec = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateTable(BuildChildTable()); });
                        Assert.Equal("DDL.FOREIGN KEY", exec.Feature);

                        // 脚本出口不执行 SQL，最容易漏守卫（P-01）—— 单独断言。
                        WaahDBL.NotSupportedException script = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.Script.CreateTable(BuildChildTable()); });
                        Assert.Equal("DDL.FOREIGN KEY", script.Feature);
                        return;
                    }

                    db.Ddl.CreateTable(BuildChildTable());

                    TableDefinition sync = db.Ddl.GetTable(ChildTable, RealDbTargets.TestSchema);
                    Assert.Single(sync.ForeignKeys);
                    Assert.Equal(DdlReferentialAction.Cascade, sync.ForeignKeys[0].OnUpdate);
                    Assert.Equal(DdlReferentialAction.SetNull, sync.ForeignKeys[0].OnDelete);

                    // 异步读回走的是另一份读器代码：漏一列只有这里能发现。
                    TableDefinition async = await db.Ddl.GetTableAsync(ChildTable, RealDbTargets.TestSchema)
                        .ConfigureAwait(false);
                    Assert.Single(async.ForeignKeys);
                    Assert.Equal(DdlReferentialAction.Cascade, async.ForeignKeys[0].OnUpdate);

                    if (engine == DbEngine.Sqlite)
                    {
                        // 目录里的 on_update 已是 CASCADE（上面断言过）；行为不测，理由见方法注释。
                        return;
                    }

                    string parent = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ParentTable);
                    string child = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ChildTable);
                    string id = RealDbTargets.Quote(engine, "id");
                    string parentId = RealDbTargets.Quote(engine, "parent_id");

                    db.Ado.ExecuteSql("INSERT INTO " + parent + " (" + id + ") VALUES (1)");
                    db.Ado.ExecuteSql(
                        "INSERT INTO " + child + " (" + id + ", " + parentId + ") VALUES (10, 1)");

                    // 改父键：没有 ON UPDATE CASCADE 时这里会被外键挡下（或留下孤儿行）。
                    db.Ado.ExecuteSql("UPDATE " + parent + " SET " + id + " = 2 WHERE " + id + " = 1");

                    object followed = db.Ado.ExecuteScalar(
                        "SELECT " + parentId + " FROM " + child + " WHERE " + id + " = 10");
                    Assert.Equal(2, Convert.ToInt32(followed));
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        // ───────────────────────── 命名默认值 ─────────────────────────

        /// <summary>
        /// 命名默认值约束：<b>只有 SQL Server 兑现</b>。
        /// <para>
        /// 三层断言：① 目录里真有这个约束名；② 默认值真的生效（插一行不带该列，读回是默认值）；
        /// ③ <b>按名字删得掉</b> —— 这才是「命名」的用处，前两条只证明名字出现了。
        /// </para>
        /// <para>
        /// 其余四家两个出口都抛。PostgreSQL 多一条<b>事实探测</b>：原句建表时
        /// <c>CONSTRAINT x DEFAULT</c> 语法被接受，但 <c>pg_constraint</c> 里查不到这个名字 ——
        /// 这就是不能放行的证据（渲染出来的会是个查不到的假名字）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 命名默认值_只有SQLServer兑现其余四家拒(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropAll(engine, db);
                try
                {
                    if (engine != DbEngine.SqlServer)
                    {
                        WaahDBL.NotSupportedException exec = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateTable(BuildDefaultedTable()); });
                        Assert.Equal("DDL.DEFAULT", exec.Feature);

                        WaahDBL.NotSupportedException script = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.Script.CreateTable(BuildDefaultedTable()); });
                        Assert.Equal("DDL.DEFAULT", script.Feature);

                        if (engine == DbEngine.PostgreSql)
                        {
                            ProbePostgreSqlAcceptsButForgets(db);
                        }

                        return;
                    }

                    db.Ddl.CreateTable(BuildDefaultedTable());

                    string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, DefaultTable);
                    object found = db.Ado.ExecuteScalar(
                        "SELECT COUNT(*) FROM sys.default_constraints"
                        + " WHERE name = N'" + DefaultConstraint + "'"
                        + " AND parent_object_id = OBJECT_ID(N'" + rel + "')");
                    Assert.Equal(1, Convert.ToInt32(found));

                    // 默认值生效：只插 id，qty 读回来必须是 7。
                    db.Ado.ExecuteSql("INSERT INTO " + rel + " ([id]) VALUES (1)");
                    object qty = db.Ado.ExecuteScalar("SELECT [qty] FROM " + rel + " WHERE [id] = 1");
                    Assert.Equal(7, Convert.ToInt32(qty));

                    // 按名删掉 —— 不给名字的话这里只能跑去目录里查 DF__smoke_dfname__qty__哈希。
                    db.Ado.ExecuteSql(
                        "ALTER TABLE " + rel + " DROP CONSTRAINT [" + DefaultConstraint + "]");

                    object left = db.Ado.ExecuteScalar(
                        "SELECT COUNT(*) FROM sys.default_constraints"
                        + " WHERE name = N'" + DefaultConstraint + "'"
                        + " AND parent_object_id = OBJECT_ID(N'" + rel + "')");
                    Assert.Equal(0, Convert.ToInt32(left));
                }
                finally
                {
                    DropAll(engine, db);
                }
            }
        }

        /// <summary>
        /// PostgreSQL 的事实探测：<c>CONSTRAINT x DEFAULT 0</c> <b>语法接受、名字不保存</b>。
        /// <para>
        /// 用 <c>db.Ado</c> 发原句而不是走本库的渲染器 —— 这里故意绕过守卫，
        /// 目的就是拿到「数据库到底怎么处理这个名字」的答案。
        /// </para>
        /// </summary>
        private static void ProbePostgreSqlAcceptsButForgets(WaahDBLContext db)
        {
            string rel = RealDbTargets.Rel(DbEngine.PostgreSql, RealDbTargets.TestSchema, DefaultTable);
            db.Ado.ExecuteSql(
                "CREATE TABLE " + rel + " (id integer PRIMARY KEY,"
                + " qty integer CONSTRAINT DF_PG_PROBE DEFAULT 7)");

            object inConstraint = db.Ado.ExecuteScalar(
                "SELECT COUNT(*) FROM pg_constraint WHERE conname = 'df_pg_probe'");

            // 名字不在 pg_constraint 里（DEFAULT 存在 pg_attrdef，不是具名约束）。
            Assert.Equal(0, Convert.ToInt32(inConstraint));

            // 但默认值本身是生效的 —— 说明「接受」与「保存名字」是两件事。
            db.Ado.ExecuteSql("INSERT INTO " + rel + " (id) VALUES (1)");
            object qty = db.Ado.ExecuteScalar("SELECT qty FROM " + rel + " WHERE id = 1");
            Assert.Equal(7, Convert.ToInt32(qty));
        }

        // ───────────────────────── 定义 ─────────────────────────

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

        /// <summary>
        /// 子表：外键<b>写进建表定义</b>（不走 AddForeignKey）—— SQLite 只能这样加外键，
        /// 而且这一条同时覆盖「建表出口」这个独立的渲染位置（P-01）。
        /// </summary>
        private static DdlTable BuildChildTable()
        {
            DdlTable table = new DdlTable();
            table.Name = ChildTable;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = true;
            id.IsNullable = false;
            table.Columns.Add(id);

            DdlColumn parentId = new DdlColumn();
            parentId.Name = "parent_id";
            parentId.ClrType = typeof(int);

            // 可空：这样 <c>ON DELETE SET NULL</c> 才合法（非空列不能置空）。
            parentId.IsNullable = true;
            table.Columns.Add(parentId);

            DdlForeignKey foreignKey = new DdlForeignKey();
            foreignKey.Name = "FK_SMOKE_FKUPD";
            foreignKey.Columns = new string[] { "parent_id" };
            foreignKey.ReferencedSchema = RealDbTargets.TestSchema;
            foreignKey.ReferencedTable = ParentTable;
            foreignKey.ReferencedColumns = new string[] { "id" };

            // ★ 两个动作<b>故意取不同的值</b>：都写 CASCADE 的话，「读错列」
            //   （update_rule 读成 delete_rule）会照样通过 —— 那是 D377 变异要咬的点。
            foreignKey.OnDelete = DdlReferentialAction.SetNull;
            foreignKey.OnUpdate = DdlReferentialAction.Cascade;
            table.ForeignKeys.Add(foreignKey);

            return table;
        }

        private static DdlTable BuildDefaultedTable()
        {
            DdlTable table = new DdlTable();
            table.Name = DefaultTable;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = true;
            id.IsNullable = false;
            table.Columns.Add(id);

            DdlColumn qty = new DdlColumn();
            qty.Name = "qty";
            qty.ClrType = typeof(int);
            qty.IsNullable = true;
            qty.DefaultSql = "7";
            qty.DefaultConstraintName = DefaultConstraint;
            table.Columns.Add(qty);

            return table;
        }

        // ───────────────────────── 清理 ─────────────────────────

        /// <summary>先删子表再删父表：外键在，顺序反了会被挡住。</summary>
        private static void DropAll(DbEngine engine, WaahDBLContext db)
        {
            DropTable(engine, db, ChildTable);
            DropTable(engine, db, ParentTable);
            DropTable(engine, db, DefaultTable);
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
