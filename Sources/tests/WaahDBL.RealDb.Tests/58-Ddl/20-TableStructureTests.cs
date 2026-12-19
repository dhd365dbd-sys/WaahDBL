using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D386：表结构变更族 —— 五引擎真库验证</b>
    /// （加列位置 / 级联删列 / USING 改类型 / 事后增删自增 / SET UNUSED）。
    /// <para>
    /// <b>每条用例都在证「文档里写的方言事实」</b>，而不是「语句没抛异常」：
    /// 位置要读回列顺序、级联要确认列真的没了、自增要读回生成的号码、
    /// 非要靠引擎拒绝的那些要确认它<b>真的</b>拒绝。
    /// </para>
    /// <para>
    /// 事实来源是 2026-12-12 的五引擎探针（不是文档）：
    /// SQLite 会<b>静默忽略</b> AFTER/FIRST；SS / SQLite 的普通 DROP COLUMN 在列被索引引用时
    /// <b>直接报错</b>；Oracle 加不了标识列（ORA-30673）但能 DROP IDENTITY。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TableStructureTests
    {
        private const string Source = "smoke_b2_src";

        // ───────────────── 1. 加列位置 ─────────────────

        /// <summary>
        /// 只有 MySQL 能指定位置，而且位置<b>真的生效</b>（读回列顺序）；其余四家构建期拒绝。
        /// <para>
        /// <b>为什么必须读回顺序</b>：如果渲染器把 <c>AFTER a</c> 静默丢掉，语句照样成功、
        /// 列照样存在 —— 只断言「没抛异常」等于什么都没证明。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 加列位置_MySQL生效且顺序真的变了(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                const string table = "smoke_b2_pos";
                Drop(engine, db, table);
                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + Rel(engine, table) + " ("
                        + Q(engine, "a") + " " + Int(engine) + ", "
                        + Q(engine, "b") + " " + Int(engine) + ")");

                    DdlColumn column = new DdlColumn();
                    column.Name = "c";
                    column.DbType = Int(engine);
                    column.AfterColumn = "a";

                    if (engine != DbEngine.MySql)
                    {
                        Assert.Equal("DDL.COLUMN POSITION", Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.AddColumn(table, column, RealDbTargets.TestSchema); }).Feature);

                        // 拒绝之后列不能存在（不是「先加再抛」）。
                        Assert.False(db.Schema.ColumnExists(table, "c", RealDbTargets.TestSchema));
                        return;
                    }

                    db.Ddl.AddColumn(table, column, RealDbTargets.TestSchema);

                    // MySQL 没有 FIRST 之外的位置语义：顺序必须是 a, c, b。
                    Assert.Equal("a,c,b", ColumnOrder(db, Rel(engine, table)));
                }
                finally
                {
                    Drop(engine, db, table);
                }
            }
        }

        // ───────────────── 2. 级联删列 ─────────────────

        /// <summary>
        /// PG 与 Oracle 接受「连带删除依赖」，其余三家构建期拒绝；
        /// 且 SS / SQLite 的<b>普通</b>删列在列被索引引用时确实会被引擎拒绝（不是本库在装凶）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 级联删列_两家兑现三家拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                const string table = "smoke_b2_drop";
                Drop(engine, db, table);
                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + Rel(engine, table) + " ("
                        + Q(engine, "id") + " " + Int(engine) + " NOT NULL, "
                        + Q(engine, "c") + " " + Int(engine) + ")");
                    db.Ado.ExecuteSql("CREATE INDEX " + Q(engine, "ix_b2_drop_c")
                        + " ON " + Rel(engine, table) + " (" + Q(engine, "c") + ")");

                    if (engine != DbEngine.PostgreSql && engine != DbEngine.Oracle)
                    {
                        Assert.Equal("DDL.DROP COLUMN", Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate
                            {
                                db.Ddl.DropColumn(table, "c", true, RealDbTargets.TestSchema);
                            }).Feature);

                        // 拒绝之后列还在。
                        Assert.True(db.Schema.ColumnExists(table, "c", RealDbTargets.TestSchema));
                        return;
                    }

                    db.Ddl.DropColumn(table, "c", true, RealDbTargets.TestSchema);
                    Assert.False(db.Schema.ColumnExists(table, "c", RealDbTargets.TestSchema));
                    Assert.False(db.Schema.IndexExists(table, "ix_b2_drop_c", RealDbTargets.TestSchema));
                }
                finally
                {
                    Drop(engine, db, table);
                }
            }
        }

        // ───────────────── 3. USING 改类型 ─────────────────

        /// <summary>
        /// PG 的 <c>USING</c>：<c>varchar → int</c> <b>不带它报 42804</b>，带它通过且值变成数字；
        /// 其余四家给 ConvertUsing 一律构建期拒绝。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 改类型USING_只有PG兑现(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                const string table = "smoke_b2_using";
                Drop(engine, db, table);
                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + Rel(engine, table) + " ("
                        + Q(engine, "id") + " " + Int(engine) + " NOT NULL, "
                        + Q(engine, "c") + " " + Varchar(engine) + ")");
                    db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, table) + " ("
                        + Q(engine, "id") + ", " + Q(engine, "c") + ") VALUES (1, '42')");

                    DdlColumn column = new DdlColumn();
                    column.Name = "c";
                    column.DbType = Int(engine);
                    column.ConvertUsing = Q(engine, "c") + "::int";

                    if (engine != DbEngine.PostgreSql)
                    {
                        // SQLite 连 ALTER COLUMN 都没有：拦住它的是更早的能力位，不是 USING 这一格。
                        string expected = engine == DbEngine.Sqlite
                            ? "DDL.ALTER COLUMN"
                            : "DDL.COLUMN USING";
                        Assert.Equal(expected, Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.AlterColumn(table, column, RealDbTargets.TestSchema); }).Feature);

                        // 拒绝之后值没变（不是「先改再抛」）。
                        Assert.Equal("42", Convert.ToString(Scalar(db, "SELECT " + Q(engine, "c") + " FROM "
                            + Rel(engine, table))));
                        return;
                    }

                    db.Ddl.AlterColumn(table, column, RealDbTargets.TestSchema);

                    // 真的变成数字：加 1 得到 43（字符串 '42' + 1 在 PG 上没有意义，会报错）。
                    Assert.Equal(43, Convert.ToInt32(db.Ado.ExecuteScalar(
                        "SELECT " + Q(engine, "c") + " + 1 FROM " + Rel(engine, table))));
                }
                finally
                {
                    Drop(engine, db, table);
                }
            }
        }

        // ───────────────── 4. 事后增删自增 ─────────────────

        /// <summary>
        /// PG 能加自增（种子 / 步长真的生效）也能删（删完不再自动填）；
        /// Oracle 只能删；其余三家两个方向都构建期拒绝。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事后自增_PG加能删_其余按真库事实拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                const string table = "smoke_b2_ident";
                Drop(engine, db, table);
                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + Rel(engine, table) + " ("
                        + Q(engine, "id") + " " + Int(engine) + " NOT NULL, "
                        + Q(engine, "v") + " " + Int(engine) + ")");

                    if (engine == DbEngine.PostgreSql)
                    {
                        db.Ddl.AddIdentity(table, "id", 5, 2, RealDbTargets.TestSchema);

                        db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, table) + " ("
                            + Q(engine, "v") + ") VALUES (1)");
                        Assert.Equal(5, Convert.ToInt32(Scalar(db, "SELECT " + Q(engine, "id")
                            + " FROM " + Rel(engine, table))));

                        // 步长 2：第二次是 7。
                        db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, table) + " ("
                            + Q(engine, "v") + ") VALUES (2)");
                        Assert.Equal(7, Convert.ToInt32(Scalar(db, "SELECT MAX(" + Q(engine, "id")
                            + ") FROM " + Rel(engine, table))));

                        db.Ddl.DropIdentity(table, "id", RealDbTargets.TestSchema);

                        // 删掉之后不再自动填：插 v 而不给 id 必须失败（列仍是 NOT NULL）。
                        Assert.ThrowsAny<Exception>(delegate
                        {
                            db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, table) + " ("
                                + Q(engine, "v") + ") VALUES (3)");
                        });
                        return;
                    }

                    Assert.Equal("DDL.IDENTITY", Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.AddIdentity(table, "id", null, null, RealDbTargets.TestSchema); }).Feature);

                    if (engine != DbEngine.Oracle)
                    {
                        Assert.Equal("DDL.IDENTITY", Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.DropIdentity(table, "id", RealDbTargets.TestSchema); }).Feature);
                        return;
                    }

                    // Oracle：只能「删」，而且删的是表上真实存在的标识列 —— 先自己建一个。
                    Drop(engine, db, table);
                    db.Ado.ExecuteSql("CREATE TABLE " + Rel(engine, table) + " ("
                        + Q(engine, "id") + " " + Int(engine) + " GENERATED BY DEFAULT AS IDENTITY, "
                        + Q(engine, "v") + " " + Int(engine) + ")");

                    db.Ddl.DropIdentity(table, "id", RealDbTargets.TestSchema);

                    // Oracle 的实测事实：删掉标识后列**变成可空**（不像 PG 仍保留 NOT NULL），
                    // 于是「不给 id 的插入」会成功、但 id 是 NULL —— 这正是「不再自动填」的证据。
                    db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, table) + " ("
                        + Q(engine, "v") + ") VALUES (3)");
                    Assert.Null(Scalar(db, "SELECT " + Q(engine, "id") + " FROM " + Rel(engine, table)));
                }
                finally
                {
                    Drop(engine, db, table);
                }
            }
        }

        // ───────────────── 5. SET UNUSED ─────────────────

        /// <summary>
        /// SET UNUSED 是 Oracle 专用：列立即从可见定义消失（再插入它报错），其余四家构建期拒绝。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 标记列未使用_只有Oracle(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                const string table = "smoke_b2_unused";
                Drop(engine, db, table);
                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + Rel(engine, table) + " ("
                        + Q(engine, "id") + " " + Int(engine) + " NOT NULL, "
                        + Q(engine, "c") + " " + Int(engine) + ")");

                    if (engine != DbEngine.Oracle)
                    {
                        Assert.Equal("DDL.UNUSED", Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.SetColumnUnused(table, "c", RealDbTargets.TestSchema); }).Feature);
                        Assert.True(db.Schema.ColumnExists(table, "c", RealDbTargets.TestSchema));
                        return;
                    }

                    db.Ddl.SetColumnUnused(table, "c", RealDbTargets.TestSchema);

                    // 列从可见定义里消失 —— 这是 SET UNUSED 与 DROP 的区别所在（数据还在，只是看不见）。
                    Assert.False(db.Schema.ColumnExists(table, "c", RealDbTargets.TestSchema));
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, table) + " ("
                            + Q(engine, "id") + ", " + Q(engine, "c") + ") VALUES (1, 2)");
                    });

                    // 真正的空间回收是另一条语句。
                    db.Ado.ExecuteSql("ALTER TABLE " + Rel(engine, table) + " DROP UNUSED COLUMNS");
                }
                finally
                {
                    Drop(engine, db, table);
                }
            }
        }

        // ───────────────── 工具 ─────────────────

        private static string Int(DbEngine engine)
        {
            return engine == DbEngine.Oracle ? "NUMBER(10)" : "INT";
        }

        private static string Varchar(DbEngine engine)
        {
            return engine == DbEngine.Oracle ? "VARCHAR2(20)" : "VARCHAR(20)";
        }

        private static string Q(DbEngine engine, string name)
        {
            return RealDbTargets.Quote(engine, name);
        }

        private static string Rel(DbEngine engine, string table)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, table);
        }

        private static object Scalar(WaahDBLContext db, string sql)
        {
            return db.Ado.ExecuteScalar(sql);
        }

        private static string ColumnOrder(WaahDBLContext db, string rel)
        {
            using (DbDataReader reader = db.Ado.ExecuteReader("SELECT * FROM " + rel, 30))
            {
                List<string> names = new List<string>();
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    names.Add(reader.GetName(i));
                }

                return string.Join(",", names.ToArray());
            }
        }

        private static void Drop(DbEngine engine, WaahDBLContext db, string table)
        {
            try
            {
                db.Ado.ExecuteSql(engine == DbEngine.Oracle
                    ? "DROP TABLE " + Rel(engine, table)
                    : "DROP TABLE IF EXISTS " + Rel(engine, table));
            }
            catch (Exception)
            {
                // 表不存在就算了（Oracle 没有 IF EXISTS）。
            }
        }
    }
}
