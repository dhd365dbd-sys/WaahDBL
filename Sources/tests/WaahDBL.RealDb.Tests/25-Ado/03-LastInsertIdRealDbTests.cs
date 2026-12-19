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
    /// <b>自增回读</b>（<c>db.Ado.LastInsertId()</c>）—— 按方言真实支持情况验证。
    /// <para>
    /// 五家机制完全不同，**没有可移植写法**，所以这一套是"逐家钉死"而不是"统一断言"：
    /// <list type="table">
    /// <listheader><term>方言</term><description>机制 / 该断言什么</description></listheader>
    /// <item><term>SQL Server</term><description><c>SCOPE_IDENTITY()</c> ✅</description></item>
    /// <item><term>MySQL</term><description><c>LAST_INSERT_ID()</c> ✅</description></item>
    /// <item><term>PostgreSQL</term><description><c>lastval()</c> ✅（仅当插入用了序列）</description></item>
    /// <item><term>SQLite</term><description><c>last_insert_rowid()</c> ✅</description></item>
    /// <item><term>Oracle</term><description><b>没有这条路</b> ⇒ 断言抛 <see cref="NotSupportedException"/>，
    /// 并给出替代（<c>RETURNING INTO</c>）</description></item>
    /// </list>
    /// </para>
    /// </summary>
    public class LastInsertIdRealDbTests
    {
        private const string TableName = "smoke_identity";

        /// <summary>支持回读的引擎（Oracle 排除，理由见类注释）。</summary>
        public static IEnumerable<object[]> SupportedEngines()
        {
            for (int i = 0; i < RealDbEngines.All.Length; i++)
            {
                DbEngine engine = RealDbEngines.All[i];
                if (engine == DbEngine.Oracle)
                {
                    continue;
                }

                if (RealDbEnvironment.IsConfigured(engine))
                {
                    yield return new object[] { engine };
                }
            }
        }

        /// <summary>建表（自增列）+ 跑用例 + 删表。</summary>
        private static void WithIdentityTable(DbEngine engine, Action<WaahDBLContext> body)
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

        // ─────────────────────────── 支持的四家 ───────────────────────────

        /// <summary>
        /// <b>插入后回读自增值，且它确实等于库里那一行的 id</b>（回读校验，不看返回值自说自话）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(SupportedEngines))]
        public void 插入后回读自增主键(DbEngine engine)
        {
            WithIdentityTable(engine, delegate(WaahDBLContext db)
            {
                db.Ado.ExecuteSql("INSERT INTO " + Ref(engine) + " (" + Col(engine, "name") + ") VALUES ('first')");

                long first = db.Ado.LastInsertId();
                Assert.True(first > 0, "自增值应为正数，实际 " + first);

                // ★ 回读：这个 id 必须真能在库里找到那一行
                Assert.Equal("first", db.Ado.SqlScalar<string>(
                    "SELECT " + Col(engine, "name") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = @id", new { id = first }));

                // 再插一条：新值必须更大（证明它读的是"最近一次"，不是缓存）
                db.Ado.ExecuteSql("INSERT INTO " + Ref(engine) + " (" + Col(engine, "name") + ") VALUES ('second')");

                long second = db.Ado.LastInsertId();
                Assert.True(second > first, "第二次的自增值应更大：first=" + first + " second=" + second);

                Assert.Equal("second", db.Ado.SqlScalar<string>(
                    "SELECT " + Col(engine, "name") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = @id", new { id = second }));
            });
        }

        // ─────────────────────────── Oracle：明确不支持 ───────────────────────────

        /// <summary>
        /// <b>Oracle 没有「会话级最后自增值」</b>：<c>CURRVAL</c> 必须先知道序列名。
        /// <para>
        /// 这里的价值不是"Oracle 不能用"，而是<b>明确抛</b>并给出替代：
        /// 若悄悄返回 0 或抛个含糊的 SQL 错误，用户会以为是自己的 SQL 写错了。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_没有自增回读_明确抛并给替代()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(
                    delegate { db.Ado.LastInsertId(); });

                Assert.Equal("自增回读", error.Feature);
                Assert.Equal("Oracle", error.DialectName);
                Assert.Contains("RETURNING", error.Message);
            }
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static string Ref(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[" + TableName + "]";

                case DbEngine.MySql:
                    return "`waahdbltest`.`" + TableName + "`";

                case DbEngine.Sqlite:
                    return "\"waahdbltest_" + TableName + "\"";

                default:
                    return "\"waahdbltest\".\"" + TableName + "\"";
            }
        }

        private static string Col(DbEngine engine, string name)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[" + name + "]";

                case DbEngine.MySql:
                    return "`" + name + "`";

                default:
                    return "\"" + name + "\"";
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, [name] nvarchar(20) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, `name` varchar(20) NOT NULL)";

                case DbEngine.Sqlite:
                    // AUTOINCREMENT 才保证不复用被删的 rowid（普通 INTEGER PRIMARY KEY 会复用）
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"name\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" serial PRIMARY KEY, \"name\" varchar(20) NOT NULL)";
            }
        }

        private static string DropDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]";

                case DbEngine.MySql:
                    return "DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`";

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\"";

                default:
                    return "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql(DropDdl(engine));
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE。
            }
        }
    }
}
