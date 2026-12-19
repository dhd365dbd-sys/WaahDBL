using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Transaction
{
    /// <summary>
    /// <b>D228：提交期失败必须冒泡，不能静默当成成功</b> —— 真库验证。
    /// <para>
    /// <b>为什么要专门测「提交期」的失败</b>：绝大多数错误在语句执行时就会抛（那没问题），
    /// 但有一类只在 <c>COMMIT</c> 那一刻才检查 —— <b>延迟约束</b>（<c>DEFERRABLE INITIALLY DEFERRED</c>）、
    /// 串行化失败、死锁受害者。这些如果不冒泡，用户看到的是「事务跑完了、没报错」，
    /// 而实际上数据<b>一行都没落盘</b>。
    /// </para>
    /// <para>
    /// <b>修复前的实测（PostgreSQL，2026-11-10）</b>：两条 INSERT 成功、<c>COMMIT</c> 时
    /// 唯一约束冲突 —— 裸 ADO 抛 <c>23505</c>，本库的 <c>tx.Commit()</c> <b>不抛</b>，
    /// 表里 0 行。根因是 <c>OnTransactionEnded</c> 里一句
    /// <c>catch (DbException) { }</c>：它本是 P24 之前「本框架自己发裸 COMMIT ⇒ 驱动报
    /// no transaction is active」的兜底，但粒度是整个 <c>DbException</c>。
    /// </para>
    /// <para>
    /// <b>构造手法</b>：延迟唯一约束 —— 两条相同的 <c>code</c> 在事务内插入都不报错，
    /// 冲突留到 <c>COMMIT</c>。<c>INITIALLY DEFERRED</c> 只有 PostgreSQL / Oracle 支持；
    /// SQL Server 没有延迟约束、MySQL(InnoDB) 也没有、SQLite 的 <c>DEFERRABLE</c> 只对
    /// 外键有效 —— 所以本用例只在这两家展开，其余三家的「提交期失败」由 Core 的假事务覆盖。
    /// </para>
    /// </summary>
    public class CommitFailureTests
    {
        private const string Table = "probe_commit_failure";

        /// <summary>支持延迟约束的引擎。</summary>
        public static IEnumerable<object[]> DeferredEngines()
        {
            DbEngine[] engines = new DbEngine[] { DbEngine.PostgreSql, DbEngine.Oracle };
            for (int i = 0; i < engines.Length; i++)
            {
                if (RealDbEnvironment.IsConfigured(engines[i]))
                {
                    yield return new object[] { engines[i] };
                }
            }
        }

        /// <summary>
        /// <b>核心断言</b>：提交期的约束冲突必须冒泡给调用方。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(DeferredEngines))]
        public void 提交期约束冲突_必须抛而不是静默回滚(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                WaahDBL.Execution.WaahDBLTransaction tran = db.BeginTransaction();
                bool thrown = false;

                try
                {
                    db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (1, 'dup')");
                    db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (2, 'dup')");

                    // 到这里都「正常」—— 冲突被延迟到 COMMIT 才检查
                    tran.Commit();
                }
                catch (System.Data.Common.DbException)
                {
                    thrown = true;
                }
                finally
                {
                    tran.Dispose();
                }

                Assert.True(thrown, "提交期的唯一约束冲突被吞掉了 —— 调用方会以为事务成功，而数据其实全回滚");

                // 且数据必须确实没落盘
                long count = Convert.ToInt64(
                    db.Ado.ExecuteScalar("SELECT COUNT(*) FROM " + QualifiedName(engine)));
                Assert.Equal(0L, count);
            });
        }

        /// <summary>
        /// 对照组：同样的写入在<b>不冲突</b>时能正常提交并落盘 ——
        /// 证明上面那条红不是因为「事务这套根本没用」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(DeferredEngines))]
        public void 提交成功时_数据确实落盘(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                using (WaahDBL.Execution.WaahDBLTransaction tran = db.BeginTransaction())
                {
                    db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (1, 'a')");
                    db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (2, 'b')");
                    tran.Commit();
                }

                long count = Convert.ToInt64(
                    db.Ado.ExecuteScalar("SELECT COUNT(*) FROM " + QualifiedName(engine)));
                Assert.Equal(2L, count);
            });
        }

        // ───────────────────────────── 装置 ─────────────────────────────

        private static void WithTable(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static string QualifiedName(DbEngine engine)
        {
            return engine == DbEngine.Oracle
                ? "waahdbltest_" + Table
                : "\"waahdbltest\".\"" + Table + "\"";
        }

        private static string CreateDdl(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return "CREATE TABLE waahdbltest_" + Table + " (id NUMBER, code VARCHAR2(50),"
                    + " CONSTRAINT uq_probe_commit UNIQUE (code) DEFERRABLE INITIALLY DEFERRED)";
            }

            return "CREATE TABLE \"waahdbltest\".\"" + Table + "\" (id int, code text,"
                + " CONSTRAINT uq_probe_commit UNIQUE (code) DEFERRABLE INITIALLY DEFERRED)";
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql(engine == DbEngine.Oracle
                    ? "DROP TABLE waahdbltest_" + Table
                    : "DROP TABLE IF EXISTS \"waahdbltest\".\"" + Table + "\"");
            }
            catch (Exception)
            {
                // 首次运行没有该表 —— Oracle 的 DROP TABLE 没有 IF EXISTS。
            }
        }
    }
}
