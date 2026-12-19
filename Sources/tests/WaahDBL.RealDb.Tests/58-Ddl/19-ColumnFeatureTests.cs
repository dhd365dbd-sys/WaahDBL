using System;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D385：生成列 / 列级 COLLATE / 行版本列 —— 五引擎真库验证</b>。
    /// <para>
    /// <b>本文件能证明什么</b>：这几种列定义被引擎接受，并且<b>语义真的生效</b> ——
    /// 生成列算出了正确的值且拒绝显式写入、COLLATE 改变了大小写比较、
    /// 行版本列随 UPDATE 变化。语法错、子句位置错、关键字被静默丢弃，都会在这里红。
    /// </para>
    /// <para>
    /// <b>不能证明</b>：「STORED 与 VIRTUAL 的物理差异」需要看存储占用或执行计划，
    /// 本文件不做，也不冒充。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ColumnFeatureTests
    {
        private const string Table = "smoke_colfeature";

        /// <summary>
        /// 生成列：五家都要建得出，插入后<b>算出的值</b>必须是 6。
        /// <para>
        /// <c>Stored</c> 按方言选：PostgreSQL 只有 STORED、Oracle 只有 VIRTUAL、
        /// 其余三家两种都支持（<c>ColumnFeatureGuard</c> 保证不支持的组合构建期就抛）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 生成列_引擎算出值且拒绝显式写入(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Cleanup(engine, db);
                try
                {
                    DdlTable table = new DdlTable { Schema = RealDbTargets.TestSchema, Name = Table };
                    table.Columns.Add(new DdlColumn
                    {
                        Name = "a",
                        ClrType = typeof(int),
                        IsNullable = false,
                    });
                    table.Columns.Add(new DdlColumn
                    {
                        Name = "b",
                        ClrType = typeof(int),
                        GeneratedSql = Expr(engine),
                        Stored = engine != DbEngine.Oracle,
                    });

                    db.Ddl.CreateTable(table);

                    string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table);
                    string colA = RealDbTargets.Quote(engine, "a");
                    string colB = RealDbTargets.Quote(engine, "b");

                    db.Ado.ExecuteSql("INSERT INTO " + rel + " (" + colA + ") VALUES (3)");
                    object value = db.Ado.ExecuteScalar("SELECT " + colB + " FROM " + rel);
                    Assert.Equal(6, Convert.ToInt32(value));

                    // 生成列不能被显式赋值 —— 五家都拒（引擎原话见 DdlColumn.GeneratedSql 注释）。
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.Ado.ExecuteSql(
                            "INSERT INTO " + rel + " (" + colA + "," + colB + ") VALUES (4, 99)");
                    });

                    // 拒绝之后那一行必须没进去：3 与 4 都失败才说明是"插入被拒"而不是"值被改写"。
                    object count = db.Ado.ExecuteScalar("SELECT COUNT(*) FROM " + rel);
                    Assert.Equal(1, Convert.ToInt32(count));
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        /// <summary>
        /// 列级 COLLATE：每家断言<b>自己那套排序规则的语义</b>，而不是同一个数字。
        /// <para>
        /// 判据是「大小写是否敏感」：<c>WHERE c = 'A'</c> 在 <c>…_BIN</c> / <c>"C"</c> 下匹配不到
        /// 存进去的 <c>'a'</c>（期望 0），在 <c>NOCASE</c> 下能匹配到（期望 1）。
        /// 这样「COLLATE 被静默忽略、退回库默认」会在这里红 —— 尤其 MySQL 的默认是
        /// <c>utf8mb4_0900_ai_ci</c>（不敏感），丢掉 COLLATE 就会从 0 变成 1。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 列级排序规则_按各家语义生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                if (engine == DbEngine.Oracle)
                {
                    // Oracle：列级 COLLATE 依赖 MAX_STRING_SIZE=EXTENDED（真库 ORA-43929），构建期否决。
                    DdlTable oracle = CollateTable(engine, "BINARY_CI");
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.CreateTable(oracle); });
                    Assert.Equal("DDL.COLLATE", ex.Feature);
                    return;
                }

                Cleanup(engine, db);
                try
                {
                    db.Ddl.CreateTable(CollateTable(engine, Collation(engine)));

                    string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table);
                    string colA = RealDbTargets.Quote(engine, "a");
                    string colC = RealDbTargets.Quote(engine, "c");

                    db.Ado.ExecuteSql(
                        "INSERT INTO " + rel + " (" + colA + "," + colC + ") VALUES (1,'a')");

                    object matched = db.Ado.ExecuteScalar(
                        "SELECT COUNT(*) FROM " + rel + " WHERE " + colC + " = 'A'");

                    int expected = engine == DbEngine.Sqlite ? 1 : 0;
                    Assert.Equal(expected, Convert.ToInt32(matched));
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        /// <summary>
        /// 行版本列：只有 SQL Server 能建，且值必须随 UPDATE 变化。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 行版本列_只有SQLServer兑现(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DdlTable table = new DdlTable { Schema = RealDbTargets.TestSchema, Name = Table };
                table.Columns.Add(new DdlColumn { Name = "a", ClrType = typeof(int), IsNullable = false });
                table.Columns.Add(new DdlColumn { Name = "rv", IsRowVersion = true });

                if (engine != DbEngine.SqlServer)
                {
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { db.Ddl.CreateTable(table); });
                    Assert.Equal("DDL.ROWVERSION", ex.Feature);
                    return;
                }

                Cleanup(engine, db);
                try
                {
                    db.Ddl.CreateTable(table);

                    string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table);
                    string colA = RealDbTargets.Quote(engine, "a");
                    string colRv = RealDbTargets.Quote(engine, "rv");

                    db.Ado.ExecuteSql("INSERT INTO " + rel + " (" + colA + ") VALUES (1)");
                    object before = db.Ado.ExecuteScalar("SELECT " + colRv + " FROM " + rel);

                    db.Ado.ExecuteSql("UPDATE " + rel + " SET " + colA + " = 2");
                    object after = db.Ado.ExecuteScalar("SELECT " + colRv + " FROM " + rel);

                    Assert.NotNull(before);
                    Assert.NotNull(after);
                    Assert.NotEqual(before, after);
                }
                finally
                {
                    Cleanup(engine, db);
                }
            }
        }

        // ───────────────────────── 辅助 ─────────────────────────

        /// <summary>Oracle 的列名按引用符建，表达式里也必须引用，否则被折叠成大写对不上。</summary>
        private static string Expr(DbEngine engine)
        {
            return engine == DbEngine.Oracle ? "\"a\" * 2" : "a * 2";
        }

        private static string Collation(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer: return "Latin1_General_BIN";
                case DbEngine.PostgreSql: return "C";
                case DbEngine.MySql: return "utf8mb4_bin";
                default: return "NOCASE";
            }
        }

        private static DdlTable CollateTable(DbEngine engine, string collate)
        {
            DdlTable table = new DdlTable { Schema = RealDbTargets.TestSchema, Name = Table };
            table.Columns.Add(new DdlColumn { Name = "a", ClrType = typeof(int), IsNullable = false });

            DdlColumn c = new DdlColumn { Name = "c", DbType = TextType(engine) };
            c.Collate = collate;
            table.Columns.Add(c);
            return table;
        }

        private static string TextType(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer: return "NVARCHAR(50)";
                case DbEngine.PostgreSql: return "varchar(50)";
                case DbEngine.MySql: return "VARCHAR(50)";
                case DbEngine.Oracle: return "VARCHAR2(50)";
                default: return "TEXT";
            }
        }

        private static void Cleanup(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ddl.DropTableIfExists(Table, RealDbTargets.TestSchema);
            }
            catch (Exception)
            {
                // 清理失败不该掩盖真实断言结果。
            }
        }
    }
}
