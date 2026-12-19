using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Transaction
{
    /// <summary>
    /// <b>D230：事务的异步出口在真驱动上真的能提交/回滚</b>。
    /// <para>
    /// 这条通道此前<b>真库零覆盖</b>（`CommitAsync` / `RollbackAsync` 从没被真库跑过），
    /// 而且实现里还藏着一个「假异步」：最外层分支调的是同步的 <c>Close()</c>，
    /// 只有内层保存点那条才是 <c>await</c>。功能上不报错，所以靠「跑通」永远发现不了 ——
    /// 本文件用「提交后数据在、回滚后数据不在」来钉住<b>行为</b>，
    /// 「走的是不是异步路径」由 Core 的假事务标志位钉住。
    /// </para>
    /// </summary>
    public class AsyncTransactionTests
    {
        private const string Table = "probe_async_tx";

        public static IEnumerable<object[]> Engines()
        {
            for (int i = 0; i < RealDbEngines.All.Length; i++)
            {
                DbEngine engine = RealDbEngines.All[i];
                if (RealDbEnvironment.IsConfigured(engine))
                {
                    yield return new object[] { engine };
                }
            }
        }

        /// <summary><c>CommitAsync</c> 提交成功 ⇒ 数据必须真的落盘（而不是「没报错但没提交」）。</summary>
        [RealDbTheory]
        [MemberData(nameof(Engines))]
        public async Task CommitAsync_提交后数据落盘(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                WithTable(engine, db);

                try
                {
                    using (WaahDBL.Execution.WaahDBLTransaction tran = db.BeginTransaction())
                    {
                        db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (1, 'a')");
                        db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (2, 'b')");

                        await tran.CommitAsync();
                    }

                    long count = Convert.ToInt64(
                        db.Ado.ExecuteScalar("SELECT COUNT(*) FROM " + QualifiedName(engine)));

                    Assert.Equal(2L, count);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary><c>RollbackAsync</c> 回滚 ⇒ 数据必须真的不在了。</summary>
        [RealDbTheory]
        [MemberData(nameof(Engines))]
        public async Task RollbackAsync_回滚后数据不在(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                WithTable(engine, db);

                try
                {
                    using (WaahDBL.Execution.WaahDBLTransaction tran = db.BeginTransaction())
                    {
                        db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (1, 'a')");
                        db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (2, 'b')");

                        await tran.RollbackAsync();
                    }

                    long count = Convert.ToInt64(
                        db.Ado.ExecuteScalar("SELECT COUNT(*) FROM " + QualifiedName(engine)));

                    Assert.Equal(0L, count);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>对照组：同步 <c>Commit</c> 也要落盘 —— 证明上面两条红不是因为表或连接有问题。</summary>
        [RealDbTheory]
        [MemberData(nameof(Engines))]
        public void Commit_同步对照也落盘(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                WithTable(engine, db);

                try
                {
                    using (WaahDBL.Execution.WaahDBLTransaction tran = db.BeginTransaction())
                    {
                        db.Ado.ExecuteSql("INSERT INTO " + QualifiedName(engine) + " VALUES (1, 'a')");
                        tran.Commit();
                    }

                    long count = Convert.ToInt64(
                        db.Ado.ExecuteScalar("SELECT COUNT(*) FROM " + QualifiedName(engine)));

                    Assert.Equal(1L, count);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        // ───────────────────────────── 装置 ─────────────────────────────

        private static string QualifiedName(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[" + Table + "]";

                case DbEngine.MySql:
                    return "`waahdbltest`.`" + Table + "`";

                case DbEngine.Oracle:
                    return "waahdbltest_" + Table;

                case DbEngine.Sqlite:
                    // SQLite 没有 schema 层，方言把 schema 折叠进表名（CollapseSchemaIntoTablename）。
                    return "waahdbltest_" + Table;

                default:
                    return "\"waahdbltest\".\"" + Table + "\"";
            }
        }

        private static void WithTable(DbEngine engine, WaahDBLContext db)
        {
            DropQuietly(engine, db);

            string ddl;
            switch (engine)
            {
                case DbEngine.SqlServer:
                    ddl = "CREATE TABLE [waahdbltest].[" + Table + "] (id int, code nvarchar(20))";
                    break;

                case DbEngine.MySql:
                    ddl = "CREATE TABLE `waahdbltest`.`" + Table + "` (id INT, code VARCHAR(20))";
                    break;

                case DbEngine.Oracle:
                    ddl = "CREATE TABLE waahdbltest_" + Table + " (id NUMBER, code VARCHAR2(20))";
                    break;

                case DbEngine.Sqlite:
                    ddl = "CREATE TABLE waahdbltest_" + Table + " (id INTEGER, code TEXT)";
                    break;

                default:
                    ddl = "CREATE TABLE \"waahdbltest\".\"" + Table + "\" (id int, code text)";
                    break;
            }

            db.Ado.ExecuteSql(ddl);
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("IF OBJECT_ID('[waahdbltest].[" + Table + "]') IS NOT NULL"
                            + " DROP TABLE [waahdbltest].[" + Table + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + Table + "`");
                        break;

                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("DROP TABLE waahdbltest_" + Table);
                        break;

                    case DbEngine.Sqlite:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS waahdbltest_" + Table);
                        break;

                    default:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest\".\"" + Table + "\"");
                        break;
                }
            }
            catch (Exception)
            {
                // 首次运行没有该表 —— Oracle 的 DROP TABLE 没有 IF EXISTS。
            }
        }
    }
}
