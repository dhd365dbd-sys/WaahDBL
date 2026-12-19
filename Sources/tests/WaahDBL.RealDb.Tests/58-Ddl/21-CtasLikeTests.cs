using System;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D386：CTAS 与 CREATE TABLE … LIKE —— 五引擎真库验证</b>。
    /// <para>
    /// 这两项的价值全在「结构跟着过来多少」，而那件事<b>五家完全不一致</b>（真库实测）：
    /// PostgreSQL 的 CTAS 不复制 NOT NULL / 默认值，MySQL 两者都复制，
    /// Oracle / SQL Server 复制 NOT NULL 不复制默认值，SQLite 两者都不复制；<b>索引五家都不复制</b>。
    /// 所以本文件既锁「语句能跑」，也锁「文档写的差异是真的」——
    /// 后者才是防止有人把 CTAS 换成 LIKE（或反之）却不改文档的唯一办法。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CtasLikeTests
    {
        private const string Source = "smoke_b2_src";
        private const string Target = "smoke_b2_ctas";
        private const string IndexName = "ix_b2_src_v";

        /// <summary>
        /// CTAS 五家都能建出表并把数据带过来；<b>索引一律不复制</b>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CTAS_建出表且数据在_索引不复制(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Drop(engine, db, Target);
                Drop(engine, db, Source);
                try
                {
                    CreateSource(engine, db);

                    db.Ddl.CreateTableAs(Target, SelectAll(engine), RealDbTargets.TestSchema);

                    Assert.True(db.Schema.TableExists(Target, RealDbTargets.TestSchema));
                    Assert.Equal(2, Convert.ToInt32(db.Ado.ExecuteScalar(
                        "SELECT COUNT(*) FROM " + Rel(engine, Target))));
                    Assert.False(db.Schema.IndexExists(Target, IndexName, RealDbTargets.TestSchema));
                }
                finally
                {
                    Drop(engine, db, Target);
                    Drop(engine, db, Source);
                }
            }
        }

        /// <summary>
        /// 幂等：PG / MySQL / SQLite 原生支持 <c>IF NOT EXISTS</c>，重复调用不报错、不改数据；
        /// Oracle / SQL Server 没有该写法 → 构建期抛（真库 ORA-00922 / SELECT INTO 本身就要求表不存在）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CTAS_幂等三家支持两家拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Drop(engine, db, Target);
                Drop(engine, db, Source);
                try
                {
                    CreateSource(engine, db);

                    if (engine == DbEngine.Oracle || engine == DbEngine.SqlServer)
                    {
                        Assert.Equal("DDL.CREATE TABLE AS", Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate
                            {
                                db.Ddl.CreateTableAs(Target, SelectAll(engine), RealDbTargets.TestSchema, true);
                            }).Feature);
                        Assert.False(db.Schema.TableExists(Target, RealDbTargets.TestSchema));
                        return;
                    }

                    db.Ddl.CreateTableAs(Target, SelectAll(engine), RealDbTargets.TestSchema, true);
                    db.Ddl.CreateTableAs(Target, SelectAll(engine), RealDbTargets.TestSchema, true);

                    // 第二次是空操作：数据仍是 2 行（不是「先 DROP 再建」）。
                    Assert.Equal(2, Convert.ToInt32(db.Ado.ExecuteScalar(
                        "SELECT COUNT(*) FROM " + Rel(engine, Target))));
                }
                finally
                {
                    Drop(engine, db, Target);
                    Drop(engine, db, Source);
                }
            }
        }

        /// <summary>
        /// CTAS 的结构复制差异必须与 <c>IDdlDialect</c> 里写的一致：
        /// NOT NULL 只有 MySQL / Oracle / SQL Server 复制；默认值<b>只有 MySQL</b> 复制。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CTAS_结构复制差异与文档一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Drop(engine, db, Target);
                Drop(engine, db, Source);
                try
                {
                    CreateSource(engine, db);

                    // 只拿结构，不搬数据（源表里 t 是 NOT NULL，所以这里必须用 WHERE 1 = 0）。
                    db.Ddl.CreateTableAs(Target, SelectAll(engine) + " WHERE 1 = 0", RealDbTargets.TestSchema);

                    bool copiesNotNull = engine == DbEngine.MySql
                        || engine == DbEngine.Oracle
                        || engine == DbEngine.SqlServer;

                    if (copiesNotNull)
                    {
                        Assert.ThrowsAny<Exception>(delegate
                        {
                            db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, Target) + " ("
                                + Q(engine, "id") + ", " + Q(engine, "t") + ") VALUES (100, NULL)");
                        });
                    }
                    else
                    {
                        db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, Target) + " ("
                            + Q(engine, "id") + ", " + Q(engine, "t") + ") VALUES (100, NULL)");
                    }

                    // 默认值只有 MySQL 跟了过来（v 默认 7）。
                    db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, Target) + " ("
                        + Q(engine, "id") + ", " + Q(engine, "t") + ") VALUES (200, 'y')");
                    object v = db.Ado.ExecuteScalar("SELECT " + Q(engine, "v") + " FROM "
                        + Rel(engine, Target) + " WHERE " + Q(engine, "id") + " = 200");

                    if (engine == DbEngine.MySql)
                    {
                        Assert.Equal(7, Convert.ToInt32(v));
                    }
                    else
                    {
                        Assert.Null(v);
                    }
                }
                finally
                {
                    Drop(engine, db, Target);
                    Drop(engine, db, Source);
                }
            }
        }

        /// <summary>
        /// LIKE：<b>只有 PG 与 MySQL</b> 能连索引一起复制；其余三家构建期拒绝（只拿得到列，不算 LIKE）。
        /// <para>
        /// PG 的索引会改名（<c>ix_b2_src_v</c> → <c>t_v_idx</c>），所以按<b>索引个数</b>判；
        /// MySQL 保留原名，按名字判。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void LIKE_只有PG与MySQL_索引一起复制(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Drop(engine, db, Target);
                Drop(engine, db, Source);
                try
                {
                    CreateSource(engine, db);

                    if (engine != DbEngine.PostgreSql && engine != DbEngine.MySql)
                    {
                        Assert.Equal("DDL.LIKE", Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate
                            {
                                db.Ddl.CreateTableLike(Target, Source, RealDbTargets.TestSchema,
                                    RealDbTargets.TestSchema);
                            }).Feature);
                        Assert.False(db.Schema.TableExists(Target, RealDbTargets.TestSchema));
                        return;
                    }

                    db.Ddl.CreateTableLike(Target, Source, RealDbTargets.TestSchema,
                        RealDbTargets.TestSchema);

                    Assert.True(db.Schema.ColumnExists(Target, "t", RealDbTargets.TestSchema));
                    Assert.Equal(0, Convert.ToInt32(db.Ado.ExecuteScalar(
                        "SELECT COUNT(*) FROM " + Rel(engine, Target))));

                    if (engine == DbEngine.PostgreSql)
                    {
                        // 主键 + 普通索引，两个都跟过来了（名字被 PG 改掉）。
                        Assert.True(Convert.ToInt32(IndexCount(engine, db, Target)) >= 2);
                    }
                    else
                    {
                        Assert.True(db.Schema.IndexExists(Target, IndexName, RealDbTargets.TestSchema));
                    }
                }
                finally
                {
                    Drop(engine, db, Target);
                    Drop(engine, db, Source);
                }
            }
        }

        // ───────────────── 工具 ─────────────────

        /// <summary>源表：两个 NOT NULL 列 / 一个带默认值的可空列 / 一个索引 / 两行数据。</summary>
        private static void CreateSource(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql("CREATE TABLE " + Rel(engine, Source) + " ("
                + Q(engine, "id") + " " + Int(engine) + " NOT NULL, "
                + Q(engine, "v") + " " + Int(engine) + " DEFAULT 7, "
                + Q(engine, "t") + " " + Varchar(engine) + " DEFAULT 'x' NOT NULL, "
                + "PRIMARY KEY (" + Q(engine, "id") + "))");
            db.Ado.ExecuteSql("CREATE INDEX " + Q(engine, IndexName) + " ON " + Rel(engine, Source)
                + " (" + Q(engine, "v") + ")");
            db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, Source) + " ("
                + Q(engine, "id") + ", " + Q(engine, "v") + ", " + Q(engine, "t")
                + ") VALUES (1, 7, 'x')");
            db.Ado.ExecuteSql("INSERT INTO " + Rel(engine, Source) + " ("
                + Q(engine, "id") + ", " + Q(engine, "v") + ", " + Q(engine, "t")
                + ") VALUES (2, 8, 'y')");
        }

        private static string SelectAll(DbEngine engine)
        {
            return "SELECT " + Q(engine, "id") + ", " + Q(engine, "v") + ", " + Q(engine, "t")
                + " FROM " + Rel(engine, Source);
        }

        private static string IndexCount(DbEngine engine, WaahDBLContext db, string table)
        {
            string sql;
            switch (engine)
            {
                case DbEngine.PostgreSql:
                    sql = "SELECT COUNT(*) FROM pg_indexes WHERE tablename = '" + table + "'";
                    break;
                case DbEngine.MySql:
                    sql = "SELECT COUNT(DISTINCT index_name) FROM information_schema.statistics"
                        + " WHERE table_schema = '" + RealDbTargets.TestSchema
                        + "' AND table_name = '" + table + "'";
                    break;
                default:
                    sql = "SELECT 0";
                    break;
            }

            return Convert.ToString(db.Ado.ExecuteScalar(sql));
        }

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
