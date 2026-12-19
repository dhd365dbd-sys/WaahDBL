using System;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D388：外键检查开关 —— 五引擎真库验证</b>。
    /// <para>
    /// 五引擎分成两组，作用域不同、不共用一个入口：
    /// </para>
    /// <list type="bullet">
    /// <item><b>表级</b>（SQL Server / Oracle）：<c>DisableTableForeignKeyChecks</c> /
    /// <c>EnableTableForeignKeyChecks</c>，只关该表上的外键约束；</item>
    /// <item><b>会话级</b>（PostgreSQL / MySQL / SQLite）：<c>DisableSessionForeignKeyChecks</c> /
    /// <c>EnableSessionForeignKeyChecks</c>。</item>
    /// </list>
    /// <para>
    /// <b>判据不是「没抛异常」</b>：关掉后孤儿行<i>真的插得进去</i>、恢复后新孤儿行<i>真的被拒</i>、
    /// 已有孤儿行<i>保留</i>（三家会话级都不追溯校验）；表级「开校验」恢复遇孤儿行<i>必须报错</i>
    /// （SS 外键冲突 / Oracle <c>ORA-02298</c>），清干净后才能校验通过。
    /// </para>
    /// <para>
    /// <b>退化成空操作会被抓住</b>：若某家渲染器变成什么都不发，第二条「孤儿行必须插不进去」立刻红；
    /// 若变成「永远报错」，第一条「插得进去」红。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ForeignKeyToggleTests
    {
        private const string ParentName = "t_fktoggle_p";
        private const string ChildName = "t_fktoggle_c";

        // ───────────────────── 表级（SS / Oracle） ─────────────────────

        /// <summary>
        /// 表级开关的完整闭环：基线（插不进）→ 关（插得进）→ 不开校验恢复（新孤儿被拒、旧孤儿保留）
        /// → 开校验恢复（有孤儿必须报错）→ 清孤儿 → 开校验恢复（通过）→ 新孤儿被拒。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表级开关_关后孤儿可写_恢复不追溯_开校验遇孤儿必报错(DbEngine engine)
        {
            if (engine != DbEngine.SqlServer && engine != DbEngine.Oracle)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string p = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ParentName);
                string c = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ChildName);
                DropQuietly(db, c, p);

                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + p + " (id INT PRIMARY KEY)");
                    db.Ado.ExecuteSql("CREATE TABLE " + c + " (id INT PRIMARY KEY, pid INT REFERENCES " + p + " (id))");

                    // 基线：检查开着时孤儿行插不进
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (1, 999)"); });

                    db.Ddl.DisableTableForeignKeyChecks(ChildName, RealDbTargets.TestSchema);
                    db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (1, 999)");

                    // 默认恢复（不复验已有行）：新孤儿被拒，已有孤儿保留
                    db.Ddl.EnableTableForeignKeyChecks(ChildName, RealDbTargets.TestSchema);
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (2, 998)"); });
                    Assert.Equal(1L, db.Ado.ExecuteScalar<long>("SELECT COUNT(*) FROM " + c + " WHERE id = 1"));

                    // 带校验恢复：已有孤儿行 ⇒ 数据库必须拒绝（SS 外键冲突 / Oracle ORA-02298）
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ddl.EnableTableForeignKeyChecks(ChildName, RealDbTargets.TestSchema, true); });

                    // 清掉孤儿行 → 校验恢复通过 → 新孤儿仍被拒
                    db.Ado.ExecuteSql("DELETE FROM " + c + " WHERE id = 1");
                    db.Ddl.EnableTableForeignKeyChecks(ChildName, RealDbTargets.TestSchema, true);
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (3, 997)"); });
                }
                finally
                {
                    // 确保约束回到启用状态（Oracle 的测试表由新建覆盖，但约束状态要干净）
                    try
                    {
                        db.Ddl.EnableTableForeignKeyChecks(ChildName, RealDbTargets.TestSchema, false);
                    }
                    catch (Exception)
                    {
                    }

                    DropQuietly(db, c, p);
                }
            }
        }

        /// <summary>
        /// <b>表不存在必须报错</b>，不能因为「目录里查不到外键」就静默关成功 ——
        /// 那样拼错表名的人会以为关掉了，结果新写入仍然被拒（或相反）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表级开关_表不存在必须报错(DbEngine engine)
        {
            if (engine != DbEngine.SqlServer && engine != DbEngine.Oracle)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Exception disable = Assert.ThrowsAny<Exception>(
                    delegate { db.Ddl.DisableTableForeignKeyChecks("t_fktoggle_missing", RealDbTargets.TestSchema); });
                Assert.Contains("不存在", disable.Message);

                Exception enable = Assert.ThrowsAny<Exception>(
                    delegate { db.Ddl.EnableTableForeignKeyChecks("t_fktoggle_missing", RealDbTargets.TestSchema); });
                Assert.Contains("不存在", enable.Message);
            }
        }

        /// <summary>
        /// Oracle <b>非折叠</b>路径（P49）：<c>owner = 'SQLSHARPTEST'</c> + <c>table_name = 't_…'</c>
        /// 两段拼法。折叠那条走的是「owner = USER + 折叠名」，两条路都要真库验证 ——
        /// 只测折叠会让非折叠分支零覆盖。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Oracle非折叠_表级开关可用(DbEngine engine)
        {
            if (engine != DbEngine.Oracle)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateOracleContext())
            {
                string schema = RealDbTargets.OracleSchema;
                string q = RealDbTargets.Quote(DbEngine.Oracle, schema) + ".";
                string p = q + RealDbTargets.Quote(DbEngine.Oracle, "t_fktoggle_nf_p");
                string c = q + RealDbTargets.Quote(DbEngine.Oracle, "t_fktoggle_nf_c");

                DropQuietly(db, c, p);

                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + p + " (id INT PRIMARY KEY)");
                    db.Ado.ExecuteSql("CREATE TABLE " + c + " (id INT PRIMARY KEY, pid INT REFERENCES " + p + " (id))");

                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (1, 999)"); });

                    db.Ddl.DisableTableForeignKeyChecks("t_fktoggle_nf_c", schema);
                    db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (1, 999)");

                    db.Ddl.EnableTableForeignKeyChecks("t_fktoggle_nf_c", schema);
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (2, 998)"); });
                }
                finally
                {
                    try
                    {
                        db.Ddl.EnableTableForeignKeyChecks("t_fktoggle_nf_c", schema, false);
                    }
                    catch (Exception)
                    {
                    }

                    DropQuietly(db, c, p);
                }
            }
        }

        // ───────────────────── 会话级（PG / MySQL / SQLite） ─────────────────────

        /// <summary>
        /// 会话级开关的完整闭环：基线（插不进）→ 关（插得进）→ 开（新孤儿被拒、旧孤儿保留）。
        /// 恢复放在 <c>finally</c> 里（连接池会复用会话，泄漏会毒到别的用例）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 会话级开关_关后孤儿可写_恢复后新孤儿被拒_旧孤儿保留(DbEngine engine)
        {
            if (engine != DbEngine.PostgreSql && engine != DbEngine.MySql && engine != DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string p = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ParentName);
                string c = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ChildName);
                DropQuietly(db, c, p);

                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + p + " (id INT PRIMARY KEY)");
                    db.Ado.ExecuteSql("CREATE TABLE " + c + " (id INT PRIMARY KEY, pid INT REFERENCES " + p + " (id))");

                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (1, 999)"); });

                    db.Ddl.DisableSessionForeignKeyChecks();
                    try
                    {
                        db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (1, 999)");
                    }
                    finally
                    {
                        db.Ddl.EnableSessionForeignKeyChecks();
                    }

                    // 恢复后：新孤儿被拒；关着时写入的孤儿行保留（三家都不追溯校验）
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (2, 998)"); });
                    Assert.Equal(1L, db.Ado.ExecuteScalar<long>("SELECT COUNT(*) FROM " + c + " WHERE id = 1"));
                }
                finally
                {
                    try
                    {
                        db.Ddl.EnableSessionForeignKeyChecks();
                    }
                    catch (Exception)
                    {
                    }

                    DropQuietly(db, c, p);
                }
            }
        }

        /// <summary>
        /// <b>事务内会话开关三家的语义不同</b>（真库实测）：
        /// PostgreSQL 的设置<b>随回滚撤销</b>（回滚后回到 origin，新孤儿被拒）；
        /// MySQL 的 <c>SET FOREIGN_KEY_CHECKS</c> <b>不随回滚撤销</b>（回滚后仍可写孤儿行 —— 所以必须配对恢复）；
        /// SQLite 的 <c>PRAGMA foreign_keys</c> 在事务内是静默空操作 ⇒ 被构建期拦（下一条用例）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内会话开关_PG随回滚撤销_MySQL不撤销(DbEngine engine)
        {
            if (engine != DbEngine.PostgreSql && engine != DbEngine.MySql)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string p = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ParentName);
                string c = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ChildName);
                DropQuietly(db, c, p);

                try
                {
                    db.Ado.ExecuteSql("CREATE TABLE " + p + " (id INT PRIMARY KEY)");
                    db.Ado.ExecuteSql("CREATE TABLE " + c + " (id INT PRIMARY KEY, pid INT REFERENCES " + p + " (id))");

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.Ddl.DisableSessionForeignKeyChecks();
                        db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (1, 999)");
                        tx.Rollback();
                    }

                    if (engine == DbEngine.PostgreSql)
                    {
                        // 回滚把设置也撤了：新孤儿必须被拒
                        Assert.ThrowsAny<Exception>(
                            delegate { db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (2, 998)"); });
                    }
                    else
                    {
                        // MySQL：开关仍关着（不随回滚撤销）⇒ 孤儿行仍写得进去
                        db.Ado.ExecuteSql("INSERT INTO " + c + " (id, pid) VALUES (2, 998)");
                    }
                }
                finally
                {
                    try
                    {
                        db.Ddl.EnableSessionForeignKeyChecks();
                    }
                    catch (Exception)
                    {
                    }

                    DropQuietly(db, c, p);
                }
            }
        }

        /// <summary>
        /// <b>SQLite 事务内会话开关被构建期拦</b>（<see cref="InvalidOperationException"/>，不是数据库异常）：
        /// 真库实测事务内写 <c>PRAGMA foreign_keys = OFF</c> 是静默空操作（值仍为 1、孤儿行照样被拒）——
        /// 若守卫被删，的这条会红；若变成「永远拒」，事务外那两条会红。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void SQLite_事务内会话开关_构建期拦_事务外放行(DbEngine engine)
        {
            if (engine != DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    Assert.Throws<InvalidOperationException>(
                        delegate { db.Ddl.DisableSessionForeignKeyChecks(); });
                    Assert.Throws<InvalidOperationException>(
                        delegate { db.Ddl.EnableSessionForeignKeyChecks(); });
                    tx.Rollback();
                }

                // 事务外可以正常开关（否则守卫会变成一律拒）
                db.Ddl.DisableSessionForeignKeyChecks();
                db.Ddl.EnableSessionForeignKeyChecks();
            }
        }

        // ───────────────────── 不支持的方向（五引擎都跑一遍） ─────────────────────

        /// <summary>
        /// 两家没有会话级、三家没有表级：都在构建期抛 <c>DDL.FK_CHECK</c>，不发出任何语句。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 不支持的方向_两家会话级拒_三家表级拒(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                if (engine == DbEngine.SqlServer || engine == DbEngine.Oracle)
                {
                    Assert.Equal("DDL.FK_CHECK",
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.DisableSessionForeignKeyChecks(); }).Feature);
                }
                else
                {
                    Assert.Equal("DDL.FK_CHECK",
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.DisableTableForeignKeyChecks(ChildName, RealDbTargets.TestSchema); }).Feature);
                }
            }
        }

        // ───────────────────── 辅助 ─────────────────────

        /// <summary>按顺序尽量删表（先子后父）；上一轮残留 / 本来不存在都不影响本轮。</summary>
        private static void DropQuietly(WaahDBLContext db, params string[] tables)
        {
            for (int i = 0; i < tables.Length; i++)
            {
                try
                {
                    db.Ado.ExecuteSql("DROP TABLE " + tables[i]);
                }
                catch (Exception)
                {
                }
            }
        }
    }
}
