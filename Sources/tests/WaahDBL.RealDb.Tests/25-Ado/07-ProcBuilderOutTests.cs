using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ado
{
    /// <summary>
    /// <b>D227：<c>ProcBuilder</c> 的 OUT 参数在真驱动上能不能拿到值</b> ——
    /// 这条通道在本次修复之前<b>从未被真库覆盖过</b>（Core 用假命令，假命令不校验
    /// <c>DbType</c> / <c>Size</c>，于是「参数声明缺字段」在替身上完全看不出来）。
    /// </summary>
    /// <para>
    /// <b>修复前的实测现状（五引擎，2026-11-10）</b>：
    /// </para>
    /// <list type="bullet">
    /// <item>SQL Server：<c>Out&lt;int&gt;</c> 在执行前就抛
    /// <c>InvalidOperationException: String[1]: Size 属性具有无效大小值 0</c> ——
    /// 因为参数既没 <c>DbType</c> 也没 <c>Size</c>，SqlClient 把它当 <c>nvarchar</c>。</item>
    /// <item>Oracle：执行<b>成功</b>但输出值是空串，上层 <c>CoerceScalar</c> 再抛
    /// <c>FormatException: The input string '' was not in a correct format</c> ——
    /// 「静默拿不到值」比直接抛更难查。</item>
    /// <item>PostgreSQL：恰好能从过程定义推断，一直可用 —— 这也是缺陷长期没被发现的原因。</item>
    /// <item>MySQL：<c>SupportsProcOutParameter = false</c>，构建期就否决（D212），不参与本类。</item>
    /// <item>SQLite：没有存储过程，不参与。</item>
    /// </list>
    /// <para>
    /// 本类<b>不</b>断言「重复参数名」：实测四家的反应都是<b>数据库自己明确报错</b>
    /// （SS <c>has too many arguments specified</c>、PG <c>42601 参数名称被使用多次</c>、
    /// Oracle <c>PLS-00306 参数个数或类型错误</c>）—— 与「表别名重复」同一口径：
    /// 数据库会明确报错的不加守卫，避免误伤。
    /// </para>
    public class ProcBuilderOutTests
    {
        private const string IntProc = "smoke_pb_int";

        private const string StrProc = "smoke_pb_str";

        /// <summary>支持 OUT 参数的引擎（MySQL 的能力位为 false，SQLite 无存储过程）。</summary>
        public static IEnumerable<object[]> OutEngines()
        {
            for (int i = 0; i < RealDbEngines.All.Length; i++)
            {
                DbEngine engine = RealDbEngines.All[i];
                if (engine == DbEngine.Sqlite || engine == DbEngine.MySql)
                {
                    continue;
                }

                if (RealDbEnvironment.IsConfigured(engine))
                {
                    yield return new object[] { engine };
                }
            }
        }

        /// <summary>建过程 → 跑用例 → 删过程（删过程在 finally）。</summary>
        private static void WithProcedure(DbEngine engine, string name, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db, name);
                db.Ado.ExecuteSql(CreateDdl(engine, name));

                try
                {
                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db, name);
                }
            }
        }

        /// <summary>
        /// <c>Out&lt;int&gt;</c>：修复前 SQL Server 直接抛、Oracle 拿回空串；
        /// 现在必须<b>两家都读回 42</b>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(OutEngines))]
        public void ProcBuilder_整数OUT_读回值(DbEngine engine)
        {
            WithProcedure(engine, IntProc, delegate(WaahDBLContext db)
            {
                int total = db.Ado.Proc(CallName(engine, IntProc))
                    .In("a", 21)
                    .Out<int>("total")
                    .ExecuteWithOutput<int>();

                Assert.Equal(42, total);
            });
        }

        /// <summary>
        /// <c>Out&lt;string&gt;(名字, size)</c>：变长类型的输出参数必须给 <c>Size</c>，
        /// 否则 SQL Server 抛「Size 0」、Oracle 在过程体写值时抛 <c>ORA-06502</c>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(OutEngines))]
        public void ProcBuilder_字符串OUT_必须给size且能读回(DbEngine engine)
        {
            WithProcedure(engine, StrProc, delegate(WaahDBLContext db)
            {
                string text = db.Ado.Proc(CallName(engine, StrProc))
                    .Out<string>("s", 50)
                    .ExecuteWithOutput<string>();

                Assert.Equal("hello-proc", text);
            });
        }

        // ───────────────────────────── DDL ─────────────────────────────

        private static string CallName(DbEngine engine, string name)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[" + name + "]";

                case DbEngine.Oracle:
                    return "waahdbltest_" + name;

                default:
                    return "\"waahdbltest\".\"" + name + "\"";
            }
        }

        private static string CreateDdl(DbEngine engine, string name)
        {
            if (name == StrProc)
            {
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        return "CREATE PROCEDURE [waahdbltest].[" + StrProc + "] (@s nvarchar(50) OUTPUT) AS"
                            + " BEGIN SET @s = N'hello-proc'; END";

                    case DbEngine.Oracle:
                        return "CREATE OR REPLACE PROCEDURE waahdbltest_" + StrProc + " (s OUT VARCHAR2) AS"
                            + " BEGIN s := 'hello-proc'; END;";

                    default:
                        return "CREATE OR REPLACE PROCEDURE \"waahdbltest\".\"" + StrProc + "\"(INOUT s varchar)"
                            + " LANGUAGE plpgsql AS $$ BEGIN s := 'hello-proc'; END $$";
                }
            }

            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE PROCEDURE [waahdbltest].[" + IntProc + "] (@a int, @total int OUTPUT) AS"
                        + " BEGIN SET @total = @a * 2; END";

                case DbEngine.Oracle:
                    return "CREATE OR REPLACE PROCEDURE waahdbltest_" + IntProc
                        + " (a IN NUMBER, total OUT NUMBER) AS BEGIN total := a * 2; END;";

                default:
                    return "CREATE OR REPLACE PROCEDURE \"waahdbltest\".\"" + IntProc + "\"(IN a int, INOUT total int)"
                        + " LANGUAGE plpgsql AS $$ BEGIN total := a * 2; END $$";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db, string name)
        {
            string ddl;
            switch (engine)
            {
                case DbEngine.SqlServer:
                    ddl = "IF OBJECT_ID('[waahdbltest].[" + name + "]') IS NOT NULL"
                        + " DROP PROCEDURE [waahdbltest].[" + name + "]";
                    break;

                case DbEngine.Oracle:
                    ddl = "DROP PROCEDURE waahdbltest_" + name;
                    break;

                default:
                    ddl = "DROP PROCEDURE IF EXISTS \"waahdbltest\".\"" + name + "\"";
                    break;
            }

            try
            {
                db.Ado.ExecuteSql(ddl);
            }
            catch (Exception)
            {
                // 首次运行没有该过程 —— Oracle 的 DROP 没有 IF EXISTS。
            }
        }
    }
}
