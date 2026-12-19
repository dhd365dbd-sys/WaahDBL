using System;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D379：事后改 / 删列默认值 —— 五引擎真库验证</b>。
    /// <para>
    /// 这一项的难点不在语法，在<b>「改了没有」和「删干净了没有」</b>：
    /// </para>
    /// <list type="number">
    /// <item>改了没有：<b>插一行不带该列，看读回来的是不是新默认值</b>。目录里查到
    /// <c>DATA_DEFAULT</c> / <c>COLUMN_DEFAULT</c> 只能证明字面写进去了，不证明它生效；</item>
    /// <item>删干净了没有：删完再插一行，读回来必须是 <c>NULL</c>。Oracle 用的是
    /// <c>MODIFY (列 DEFAULT NULL)</c>（它<b>没有 DROP DEFAULT</b>），这一条最容易「渲染对、语义没变」；</item>
    /// <item>SQL Server 的<b>一条列只能有一个默认约束</b>：第二次 <c>ADD CONSTRAINT</c> 会<b>报错</b>，
    /// 不是替换。本文件把这条不对称写成可执行断言 —— 免得有人以为它和 PostgreSQL 一样能覆盖。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ColumnDefaultTests
    {
        private const string Table = "smoke_coldef";

        /// <summary>
        /// 设 → 生效 → 删 → <b>不能再省略该列</b>。SQLite 两个出口都在构建期被拒
        /// （能力位 <c>SupportsAlterColumn = false</c>，它没有 ALTER COLUMN）。
        /// <para>
        /// <b>为什么 <c>qty</c> 是 NOT NULL</b>：这样「默认值没了」有一个四家一致的可判后果 ——
        /// 省略该列的 INSERT 必须失败（PG 23502 / MySQL 1364 / SS null-not-allowed / ORA-01400）。
        /// 若用可空列，各家「省略后是 NULL」的表现就不一致了（MySQL 见下一条用例）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 改默认值_生效_删掉后不能再省略(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropTable(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (engine == DbEngine.Sqlite)
                    {
                        // 两个出口都要拒，且必须是能力位那条门禁（报文里带位名）。
                        Assert.Contains("SupportsAlterColumn",
                            Assert.Throws<WaahDBL.NotSupportedException>(
                                delegate { db.Ddl.SetColumnDefault(Table, "qty", "9", null, RealDbTargets.TestSchema); })
                                .Message);
                        Assert.Contains("SupportsAlterColumn",
                            Assert.Throws<WaahDBL.NotSupportedException>(
                                delegate { db.Ddl.DropColumnDefault(Table, "qty", null, RealDbTargets.TestSchema); })
                                .Message);
                        return;
                    }

                    db.Ddl.SetColumnDefault(Table, "qty", "9", null, RealDbTargets.TestSchema);
                    Assert.Equal(9, QtyOf(db, engine, 1).Value);

                    db.Ddl.DropColumnDefault(Table, "qty", null, RealDbTargets.TestSchema);

                    // 默认值真的没了：省略该列的 INSERT 被数据库拒绝。
                    Assert.ThrowsAny<Exception>(delegate { QtyOf(db, engine, 2); });

                    // 删默认值不该动列本身：显式给值仍然写得进去。
                    db.Ado.ExecuteSql(
                        "INSERT INTO " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table)
                        + " (" + RealDbTargets.Quote(engine, "id") + ", " + RealDbTargets.Quote(engine, "qty")
                        + ") VALUES (3, 42)");
                    Assert.Equal(42, ReadQty(db, engine, 3).Value);
                }
                finally
                {
                    DropTable(engine, db);
                }
            }
        }

        /// <summary>
        /// 异步通道走的是另一份执行路径（<c>ExecuteDdlAsync</c>）：只测同步的话，
        /// 「异步那条根本没执行」会静默通过。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 改默认值_异步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropTable(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (engine == DbEngine.Sqlite)
                    {
                        await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                            delegate { return db.Ddl.SetColumnDefaultAsync(Table, "qty", "9", null, RealDbTargets.TestSchema); })
                            .ConfigureAwait(false);
                        return;
                    }

                    await db.Ddl.SetColumnDefaultAsync(Table, "qty", "9", null, RealDbTargets.TestSchema)
                        .ConfigureAwait(false);
                    Assert.Equal(9, QtyOf(db, engine, 1).Value);

                    await db.Ddl.DropColumnDefaultAsync(Table, "qty", null, RealDbTargets.TestSchema)
                        .ConfigureAwait(false);
                    Assert.ThrowsAny<Exception>(delegate { QtyOf(db, engine, 2); });
                }
                finally
                {
                    DropTable(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>MySQL 的「删默认值」与其余三家不同</b>（真库实测，本文件钉住这个事实）：
        /// 可空列在建表后可以省略（省略即 NULL），但 <c>ALTER COLUMN … DROP DEFAULT</c> 之后
        /// <b>未写值的 INSERT 会被 1364 拒绝</b> —— MySQL 把「没有默认值」实现成
        /// 「必须显式给值」，而不是「省略即 NULL」。
        /// <para>
        /// 想让可空列回到「省略即 NULL」，要的是 <c>SET DEFAULT NULL</c>（不是 DROP）——
        /// 本库不替调用方做这个替换：<b>「删掉默认值」和「把默认值设成 NULL」是两件事</b>，
        /// 后者在 NOT NULL 列上还是非法语句。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删默认值_MySQL上可空列不再可省略_要SET_DEFAULT_NULL才恢复(DbEngine engine)
        {
            if (engine != DbEngine.MySql)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropTable(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildNullableTable());

                    // 建表后：省略该列 = NULL。
                    Assert.Null(QtyOf(db, engine, 1));

                    db.Ddl.SetColumnDefault(Table, "qty", "9", null, RealDbTargets.TestSchema);
                    Assert.Equal(9, QtyOf(db, engine, 2).Value);

                    db.Ddl.DropColumnDefault(Table, "qty", null, RealDbTargets.TestSchema);
                    Assert.ThrowsAny<Exception>(delegate { QtyOf(db, engine, 3); });

                    // 恢复「省略即 NULL」：SET DEFAULT NULL，而不是 DROP。
                    db.Ddl.SetColumnDefault(Table, "qty", "NULL", null, RealDbTargets.TestSchema);
                    Assert.Null(QtyOf(db, engine, 4));
                }
                finally
                {
                    DropTable(engine, db);
                }
            }
        }

        /// <summary>
        /// 「改默认值」在两家上的语义<b>不一样</b>：
        /// <list type="bullet">
        /// <item>SQL Server：一列只能有一个默认约束，第二次 <c>ADD CONSTRAINT</c> <b>报错</b>
        /// （必须先删）——这里断言它<b>真的抛</b>，然后「先删再加」能成功；</item>
        /// <item>其余三家：<c>SET DEFAULT</c> 直接覆盖，一次调用就够。</item>
        /// </list>
        /// <para>
        /// 把这条差异写成用例而不是只写进文档：文档会被跳过，红的用例不会。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 改默认值_SS已有默认值时报错_其余覆盖(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropTable(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable());

                    if (engine == DbEngine.Sqlite)
                    {
                        return;
                    }

                    db.Ddl.SetColumnDefault(Table, "qty", "9", null, RealDbTargets.TestSchema);

                    if (engine == DbEngine.SqlServer)
                    {
                        // 数据库报「列已有一个 DEFAULT」—— 本库不替调用方「先查再删」。
                        Assert.ThrowsAny<Exception>(
                            delegate { db.Ddl.SetColumnDefault(Table, "qty", "11", null, RealDbTargets.TestSchema); });

                        db.Ddl.DropColumnDefault(Table, "qty", null, RealDbTargets.TestSchema);
                    }

                    db.Ddl.SetColumnDefault(Table, "qty", "11", null, RealDbTargets.TestSchema);
                    Assert.Equal(11, QtyOf(db, engine, 1).Value);
                }
                finally
                {
                    DropTable(engine, db);
                }
            }
        }

        // ───────────────────────── 定义 ─────────────────────────

        /// <summary>
        /// <c>qty</c> <b>NOT NULL 且不带</b>默认值：这样「设了才有、删了就不能省略」四家同判。
        /// </summary>
        private static DdlTable BuildTable()
        {
            return BuildTable(false);
        }

        /// <summary>可空版本：给「MySQL 删默认值后不能省略」这条用例用。</summary>
        private static DdlTable BuildNullableTable()
        {
            return BuildTable(true);
        }

        private static DdlTable BuildTable(bool nullable)
        {
            DdlTable table = new DdlTable();
            table.Name = Table;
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
            qty.IsNullable = nullable;
            table.Columns.Add(qty);

            return table;
        }

        /// <summary>
        /// 插一行只给 id，读回 <c>qty</c> —— 默认值是否生效只看这条路径。
        /// <para>
        /// 归一到 <c>int?</c>：五个 provider 对 <c>ExecuteScalar</c> 的返回类型不一致
        /// （Oracle 给 <c>decimal</c>，NULL 有的给 <c>null</c> 有的给 <c>DBNull</c>）——
        /// 直接拿 <c>object</c> 比会得到「Expected: 9 / Actual: 9」这种看不懂的红。
        /// </para>
        /// </summary>
        private static int? QtyOf(WaahDBLContext db, DbEngine engine, int id)
        {
            db.Ado.ExecuteSql(
                "INSERT INTO " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table)
                + " (" + RealDbTargets.Quote(engine, "id") + ") VALUES (" + id + ")");

            return ReadQty(db, engine, id);
        }

        private static int? ReadQty(WaahDBLContext db, DbEngine engine, int id)
        {
            object value = db.Ado.ExecuteScalar(
                "SELECT " + RealDbTargets.Quote(engine, "qty")
                + " FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table)
                + " WHERE " + RealDbTargets.Quote(engine, "id") + " = " + id);

            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            return Convert.ToInt32(value);
        }

        // ───────────────────────── 清理 ─────────────────────────

        private static void DropTable(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + RealDbTargets.TestSchema + "_" + Table
                    + "\" CASCADE CONSTRAINTS';"
                    + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                return;
            }

            if (engine == DbEngine.Sqlite)
            {
                db.Ado.ExecuteSql(
                    "DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_" + Table));
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table));
        }
    }
}
