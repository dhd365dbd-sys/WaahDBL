using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ado
{
    /// <summary>
    /// <b>存储过程返回结果集</b>（游标参数）—— 按方言真实支持情况验证。
    /// <para>
    /// 这是 <c>ParameterSpec.ProviderType</c>（方言专有类型逃生舱）存在的<b>唯一理由</b>：
    /// <list type="table">
    /// <listheader><term>方言</term><description>存储过程怎么返回结果集</description></listheader>
    /// <item><term>SQL Server / MySQL</term><description>过程里直接 <c>SELECT</c>；调用方 <c>ExecuteReader</c> 就能读 —— <b>不需要游标</b></description></item>
    /// <item><term>Oracle</term><description><b>只能</b> <c>OUT SYS_REFCURSOR</c>（<c>OracleDbType.RefCursor</c>，<c>System.Data.DbType</c> 里没有对应值）</description></item>
    /// <item><term>PostgreSQL</term><description><c>INOUT refcursor</c>（<c>NpgsqlDbType.Refcursor</c>）+ 同一事务里 <c>FETCH ALL FROM</c>；<b>或者用函数</b> <c>SELECT * FROM fn()</c>（那是另一条路，本来就能跑）</description></item>
    /// <item><term>SQLite</term><description>没有存储过程 ⇒ 不支持</description></item>
    /// </list>
    /// </para>
    /// </summary>
    public class RefCursorRealDbTests
    {
        private const string ProcName = "smoke_sp_cur";

        // ─────────────────────────── Oracle ───────────────────────────

        /// <summary>
        /// <b>Oracle：<c>OUT SYS_REFCURSOR</c> + <c>ExecuteReader</c></b>。
        /// <para>
        /// ODP.NET 的约定：命令带一个 RefCursor 输出参数时，<c>ExecuteReader()</c> 返回的就是
        /// 那个游标的结果集。这条用例证明「本库能把这个游标参数声明出来」——
        /// 在 <c>ProviderType</c> 之前，这条路<b>根本无法表达</b>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_输出游标_ExecuteReader直接读结果集()
        {
            const string callName = "waahdbltest_" + ProcName;

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                DropQuietly(db, callName);

                // 游标里的查询不依赖任何业务表（避免与其他用例的表生命周期耦合）
                db.Ado.ExecuteSql(
                    "CREATE OR REPLACE PROCEDURE " + callName + " (a IN NUMBER, cur OUT SYS_REFCURSOR) AS"
                    + " BEGIN OPEN cur FOR"
                    + " SELECT 1 AS id, 'one' AS name FROM dual UNION ALL"
                    + " SELECT 2 AS id, 'two' AS name FROM dual"
                    + " ORDER BY id; END;");

                try
                {
                    ParameterSpec cursor = ParameterSpec.Cursor("@cur");
                    Assert.Equal(ParameterDirection.Output, cursor.Direction);
                    Assert.Equal("RefCursor", cursor.ProviderType);

                    using (DbDataReader reader = db.Ado.ExecuteReader(
                        CommandType.StoredProcedure, callName,
                        ParameterSpec.Input("@a", 1, DbType.Int32), cursor))
                    {
                        List<string> rows = new List<string>();
                        while (reader.Read())
                        {
                            rows.Add(Convert.ToInt32(reader.GetValue(0)) + ":" + Convert.ToString(reader.GetValue(1)));
                        }

                        Assert.Equal("1:one,2:two", string.Join(",", rows.ToArray()));
                    }
                }
                finally
                {
                    DropQuietly(db, callName);
                }
            }
        }

        // ─────────────────────────── PostgreSQL ───────────────────────────

        /// <summary>
        /// <b>PG：<c>INOUT refcursor</c> + 同一事务内 <c>FETCH ALL FROM</c></b>。
        /// <para>
        /// PG 与 Oracle 的语义不同，必须分两步，而且<b>必须在同一个事务里</b> ——
        /// 游标随事务结束失效。这条用例把「调用 → FETCH」整条路走通。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void PostgreSql_输入输出游标_事务内FETCH读到结果集()
        {
            const string callName = "\"waahdbltest\".\"" + ProcName + "\"";

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                DropQuietly(db, callName);

                db.Ado.ExecuteSql(
                    "CREATE OR REPLACE PROCEDURE " + callName + "(IN a int, INOUT cur refcursor)"
                    + " LANGUAGE plpgsql AS $$ BEGIN OPEN cur FOR"
                    + " SELECT g AS id FROM generate_series(1, a) g ORDER BY g; END $$");

                try
                {
                    using (WaahDBLTransaction transaction = db.BeginTransaction())
                    {
                        db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, callName,
                            ParameterSpec.Input("@a", 3, DbType.Int32),
                            ParameterSpec.Cursor("@cur", "cur"));

                        using (DbDataReader reader = db.Ado.ExecuteReader("FETCH ALL FROM \"cur\""))
                        {
                            List<int> ids = new List<int>();
                            while (reader.Read())
                            {
                                ids.Add(Convert.ToInt32(reader.GetValue(0)));
                            }

                            Assert.Equal("1,2,3", string.Join(",", ids.ConvertAll(i => i.ToString()).ToArray()));
                        }

                        transaction.Rollback();   // 只读验证，回滚即可
                    }
                }
                finally
                {
                    DropQuietly(db, callName);
                }
            }
        }

        // ─────────────────────────── 其余三家：明确不支持 ───────────────────────────

        /// <summary>
        /// <b>SQL Server / MySQL / SQLite：传 <c>Cursor()</c> 必须当场抛</b>。
        /// <para>
        /// 这是「构建期否决、绝不静默降级」的直接体现：把游标参数当普通输出参数绑下去，
        /// 调用方会拿到<b>空结果集而不是错误</b> —— 那是最难查的一类问题。
        /// 这三家的过程本来就靠"过程里直接 SELECT"返回结果集，不需要游标。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 不支持游标的方言_绑参时当场抛(DbEngine engine)
        {
            if (engine == DbEngine.Oracle || engine == DbEngine.PostgreSql)
            {
                return;     // 这两家支持，另有专门用例
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // ★ 用 Text 而不是 StoredProcedure：SQLite 的 SqliteCommand 在**设 CommandType 时**
                //   就先抛「不支持 StoredProcedure」，那样测到的是 provider 的守卫、不是我们的。
                if (engine == DbEngine.Sqlite)
                {
                    // SQLite 比「不支持游标类型」更根本：它**连输出参数都不支持**，
                    // provider 在设 Direction 时就拒绝（"The ParameterDirection 'Output' is not supported"）。
                    // 所以先撞上的是它 —— 这不是我们的守卫漏了，而是这条能力在 SQLite 上根本不存在。
                    Exception sqliteError = Assert.ThrowsAny<Exception>(delegate
                    {
                        db.Ado.ExecuteNonQuery("SELECT 1", ParameterSpec.Cursor("@cur"));
                    });

                    Assert.Contains("Output", sqliteError.Message);
                    return;
                }

                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.ExecuteNonQuery("SELECT 1", ParameterSpec.Cursor("@cur"));
                });

                Assert.Equal("参数类型", error.Feature);
                Assert.Contains("RefCursor", error.Message);
            }
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static void DropQuietly(WaahDBLContext db, string callName)
        {
            try
            {
                if (db.Dialect.Name == "Oracle")
                {
                    // ORA-04043 = 对象不存在；其余错误照抛
                    db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP PROCEDURE " + callName + "'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -4043 THEN RAISE; END IF; END;");
                }
                else
                {
                    db.Ado.ExecuteSql("DROP PROCEDURE IF EXISTS " + callName);
                }
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE。
            }
        }
    }
}
