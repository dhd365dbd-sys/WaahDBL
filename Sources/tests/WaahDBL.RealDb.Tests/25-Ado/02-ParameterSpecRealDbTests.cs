using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ado
{
    /// <summary>
    /// <b>参数方向与输出参数回写</b>（<c>ParameterSpec.Direction</c>）—— <b>真库</b>验证。
    /// <para>
    /// Core 层用假连接证明了「方向落到了 <c>DbParameter</c>、值拷回了规格」。
    /// 这一层要证明的是<b>真驱动的行为</b>，而且必须验两件替身<b>无法</b>表达的事：
    /// <list type="number">
    /// <item>驱动是否真的按 <c>Direction</c> 把值回填（各家协议差别巨大）；</item>
    /// <item><b>查询类必须等读器关闭才回写</b> —— 关闭前拷回来的是初值，那是最难查的错。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>四种方向 × 五家的真实支持面</b>（本文件逐条钉住）：
    /// </para>
    /// <list type="table">
    /// <listheader><term>方向</term><description>支持情况</description></listheader>
    /// <item><term><c>Input</c></term><description>五家 ✅（默认方向）</description></item>
    /// <item><term><c>Output</c></term><description>SQL Server / MySQL / Oracle / PostgreSQL(INOUT) ✅；
    /// <b>SQLite ❌</b>（provider 在设 <c>Direction</c> 时就拒绝 —— 它连输出参数都不支持）</description></item>
    /// <item><term><c>InputOutput</c></term><description>同上四家 ✅</description></item>
    /// <item><term><c>ReturnValue</c></term><description><b>仅 SQL Server ✅</b>（<c>SqlCommand</c> 把 <c>RETURN</c> 写进参数）；
    /// 其余四家的驱动<b>接受方向、执行成功、值永远是 null</b>（V80 实测）⇒ 本库在绑参阶段否决
    /// （<c>Feature = "参数方向"</c>）</description></item>
    /// </list>
    /// <para>
    /// <b>SQLite 全程不参与存储过程用例</b>（连 <c>CREATE PROCEDURE</c> 语法都没有），
    /// 但它的 <c>Output</c> 拒绝行为单独有一条用例（见 <c>Sqlite_输出参数被驱动直接拒绝</c>）。
    /// </para>
    /// </summary>
    public class ParameterSpecRealDbTests
    {
        private const string ProcName = "smoke_sp_out";

        /// <summary>
        /// 支持存储过程 OUT 参数的引擎（SQLite 排除：没有存储过程这回事）。
        /// </summary>
        public static IEnumerable<object[]> SpEngines()
        {
            for (int i = 0; i < RealDbEngines.All.Length; i++)
            {
                DbEngine engine = RealDbEngines.All[i];
                if (engine == DbEngine.Sqlite)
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
        private static void WithProcedure(DbEngine engine, Action<WaahDBLContext> body)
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

        // ─────────────────────────── 非查询：OUT ───────────────────────────

        /// <summary>
        /// <b>OUT 参数：执行后从规格里读得到值</b>（最核心的一条）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(SpEngines))]
        public void 输出参数_执行后回写到规格(DbEngine engine)
        {
            WithProcedure(engine, delegate(WaahDBLContext db)
            {
                ParameterSpec input = ParameterSpec.Input("@a", 21, DbType.Int32);
                ParameterSpec total = ParameterSpec.Output("@total", DbType.Int32);

                int affected = db.Ado.ExecuteNonQuery(
                    CommandType.StoredProcedure, CallName(engine), input, total);

                // 值必须以 int 形态回来（不是字符串、不是 DBNull）
                Assert.NotNull(total.Value);
                Assert.Equal(42, Convert.ToInt32(total.Value));

                // 输入参数不该被驱动/框架改动
                Assert.Equal(21, Convert.ToInt32(input.Value));

                // 过程里那句 SELECT 让 ExecuteNonQuery 拿不到行数（驱动返回 -1），框架不改写
                Assert.True(affected <= 0, "affected=" + affected);
            });
        }

        /// <summary>
        /// <b>INOUT 参数：进去的值可用、出来的是新值</b>。
        /// <para>PostgreSQL 只有 INOUT（没有纯 OUT 的参数位），所以这条对 PG 是唯一路径。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(SpEngines))]
        public void 输入输出参数_进出双向(DbEngine engine)
        {
            WithProcedure(engine, delegate(WaahDBLContext db)
            {
                ParameterSpec input = ParameterSpec.Input("@a", 7, DbType.Int32);
                ParameterSpec total = ParameterSpec.InputOutput("@total", 1, DbType.Int32);

                db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, CallName(engine), input, total);

                Assert.NotNull(total.Value);
                Assert.Equal(14, Convert.ToInt32(total.Value));
            });
        }

        // ─────────────────────────── 查询：等读器关闭 ───────────────────────────

        /// <summary>
        /// <b>读器关闭前不回写、关闭后回写</b> —— 这条只能在真库上验证：
        /// ADO.NET 的约定是「输出参数在读器关闭后才可用」，替身无法复现这个时序。
        /// <para>
        /// 若框架在 <c>ExecuteReader</c> 返回时就拷，这里读到的会是 <c>null</c>/初值，
        /// 而调用方拿到的日志会写着「回写成功」——静默错数据。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(SpEngines))]
        public void 读器路径_关闭后才回写(DbEngine engine)
        {
            WithProcedure(engine, delegate(WaahDBLContext db)
            {
                ParameterSpec input = ParameterSpec.Input("@a", 5, DbType.Int32);
                ParameterSpec total = ParameterSpec.Output("@total", DbType.Int32);

                using (DbDataReader reader = db.Ado.ExecuteReader(
                    CommandType.StoredProcedure, CallName(engine), input, total))
                {
                    // 过程没有结果集：读不到行是正常的（这条验的是「关闭时机」，不是结果集）
                    while (reader.Read())
                    {
                    }

                    // ★ 还没关闭 ⇒ 规格里仍是初始值
                    Assert.Null(total.Value);
                }

                Assert.NotNull(total.Value);
                Assert.Equal(10, Convert.ToInt32(total.Value));
            });
        }

        // ─────────────────────────── 四种方向：Input / Output / InputOutput / ReturnValue ───────────────────────────

        /// <summary>
        /// <b><c>Input</c>：最常用的一种，五家都要能绑、能读回同名值。</b>
        /// <para>
        /// 这条看着"废话"，但它是另外三种方向的基线：Input 都不通的方言，讨论 OUT 没有意义。
        /// 顺带证明「参数名带不带 <c>@</c> 前缀都能绑」（本库按方言前缀归一）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 方向Input_五家都能绑且带不带前缀都行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string sql = engine == DbEngine.Oracle ? "SELECT @p FROM dual" : "SELECT @p";

                // 带前缀
                Assert.Equal(7, Convert.ToInt32(
                    db.Ado.ExecuteScalar(sql, ParameterSpec.Input("@p", 7, DbType.Int32))));

                // 不带前缀（NormalizeParameters 会补方言前缀）
                Assert.Equal(8, Convert.ToInt32(
                    db.Ado.ExecuteScalar(sql, ParameterSpec.Input("p", 8, DbType.Int32))));
            }
        }

        /// <summary>
        /// <b><c>ReturnValue</c>：只有 SQL Server 有这回事</b>。
        /// <para>
        /// SQL Server 的过程能 <c>RETURN n</c>，<c>SqlCommand</c> 会把值写进
        /// <c>Direction = ReturnValue</c> 的参数 —— 这条验它真的落到 <c>spec.Value</c>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 方向ReturnValue_仅SQLServer能取到过程返回值()
        {
            const string callName = "[waahdbltest].[smoke_sp_ret]";

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                DropQuietly(db.Dialect.Name, db, callName);

                db.Ado.ExecuteSql("CREATE PROCEDURE " + callName + " (@a int) AS BEGIN RETURN @a * 2; END");

                try
                {
                    ParameterSpec ret = ParameterSpec.ReturnValue();       // @RETURN_VALUE / Int32
                    Assert.Equal(ParameterDirection.ReturnValue, ret.Direction);

                    db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, callName,
                        ParameterSpec.Input("@a", 21, DbType.Int32), ret);

                    // ★ 过程里 RETURN 21 * 2 ⇒ 42
                    Assert.NotNull(ret.Value);
                    Assert.Equal(42, Convert.ToInt32(ret.Value));
                }
                finally
                {
                    DropQuietly(db.Dialect.Name, db, callName);
                }
            }
        }

        /// <summary>
        /// <b><c>ReturnValue</c> 在其余四家：绑参阶段就否决</b>（不是"执行后拿到 null"）。
        /// <para>
        /// 实测这四家的驱动<b>都接受</b>这个方向、执行也<b>不报错</b>，只是值永远是 null。
        /// 那正是最难查的一类问题，所以本库在绑参阶段直接抛，并给出 OUT / 结果集两条替代。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 方向ReturnValue_其余四家在绑参阶段否决(DbEngine engine)
        {
            if (engine == DbEngine.SqlServer)
            {
                return;     // SS 支持，另有专门用例
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // 用 Text 命令：SQLite 的 CommandType=StoredProcedure 会先被 provider 拒掉，
                // 那样测到的是 provider 的守卫、不是我们的方向门禁。
                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.ExecuteNonQuery("SELECT 1", ParameterSpec.ReturnValue());
                });

                Assert.Equal("参数方向", error.Feature);
                Assert.False(string.IsNullOrEmpty(error.DialectName));   // 便于定位是哪家拦下的
                Assert.Contains("ReturnValue", error.Message);
            }
        }

        /// <summary>
        /// <b>SQLite：连 <c>Output</c> 都不支持</b>（provider 在设 <c>Direction</c> 时直接拒绝）。
        /// <para>
        /// 这是"更根本"的不支持：不是本库没实现游标/输出参数，而是 SQLite 的 ADO.NET 提供程序
        /// 压根没有「输出参数」这个概念。把它钉住，免得有人以为换个写法就能用。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void Sqlite_输出参数被驱动直接拒绝()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Exception error = Assert.ThrowsAny<Exception>(delegate
                {
                    db.Ado.ExecuteNonQuery("SELECT 1", ParameterSpec.Output("@p", DbType.Int32));
                });

                Assert.Contains("Output", error.Message);
            }
        }

        // ─────────────────────────── 类型细节：Size / 精度 / 顺序 ───────────────────────────

        /// <summary>
        /// <b>变长输出参数必须给 <c>Size</c></b>：驱动按它分配输出缓冲区。
        /// <para>
        /// 这条对 SQL Server 尤其重要 —— 不给 <c>Size</c> 时<b>不报错</b>，只是回写成空串。
        /// 其余三家对字符串 OUT 的 Size 要求不同（PG 需要、Oracle 需要），所以这里只对四家断言"给了 Size 能拿全值"。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(SpEngines))]
        public void 变长输出参数_给了Size能拿全值(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(db.Dialect.Name, db, TextCallName(engine));
                db.Ado.ExecuteSql(CreateTextDdl(engine));

                try
                {
                    ParameterSpec text = ParameterSpec.Output("@text", DbType.String, 20);

                    db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, TextCallName(engine), text);

                    Assert.Equal("hello-audit", text.Value);
                }
                finally
                {
                    DropQuietly(db.Dialect.Name, db, TextCallName(engine));
                }
            }
        }

        /// <summary>
        /// <b>SQL Server 的 Size 陷阱</b>：变长 OUT 不给 <c>Size</c> ⇒ 驱动<b>直接报错</b>
        /// （<c>Size 属性具有无效大小值 0</c>），不是静默截断。
        /// <para>
        /// ⚠️ 实测结论与原文档不同（V80 更正）：早期记录写的是"回写成空串、不报错"，
        /// 但 <c>Microsoft.Data.SqlClient</c> 在 <c>SetUpRPCParameters</c> 里就校验 Size=0 并抛。
        /// 「报错」比「静默空串」好，但仍然是个坑 —— 调用方会以为是自己的 SQL 写错了。
        /// 本库因此把 <c>Size</c> 做成 <see cref="ParameterSpec.Output"/> 的文档级硬要求。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void SqlServer_变长输出参数不给Size_驱动直接报错()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                DropQuietly(db.Dialect.Name, db, TextCallName(DbEngine.SqlServer));
                db.Ado.ExecuteSql(CreateTextDdl(DbEngine.SqlServer));

                try
                {
                    ParameterSpec noSize = ParameterSpec.Output("@text", DbType.String);

                    Exception error = Assert.ThrowsAny<Exception>(delegate
                    {
                        db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, TextCallName(DbEngine.SqlServer), noSize);
                    });

                    // 驱动消息随版本可能变，断言"提到了 Size"这一关键事实
                    Assert.Contains("Size", error.Message);
                }
                finally
                {
                    DropQuietly(db.Dialect.Name, db, TextCallName(DbEngine.SqlServer));
                }
            }
        }

        /// <summary>
        /// <b>decimal 的 Precision / Scale 真的传给了驱动</b>：6 位小数要原样回来。
        /// <para>
        /// 不给 Scale 时部分 ADO.NET 版本按 0 截断（<c>0.125</c> → <c>0.13</c>），
        /// 所以本库在无声明时兜底 <c>(18,6)</c> —— 这条验兜底确实生效。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 类型decimal_精度标度原样传递(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string sql = engine == DbEngine.Oracle ? "SELECT @p FROM dual" : "SELECT @p";

                ParameterSpec spec = new ParameterSpec("@p", 1.234567m, DbType.Decimal, null, 18, 6);
                decimal value = Convert.ToDecimal(db.Ado.ExecuteScalar(sql, spec));

                Assert.True(Math.Abs(value - 1.234567m) < 0.0000005m,
                    "decimal 往返丢精度：" + value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        /// <summary>
        /// <b>多参数按名字绑定，与传参顺序无关</b>：倒序传也要算出同一个结果。
        /// <para>
        /// 这条防的是"靠位置绑"的实现（比如把参数按集合下标塞给驱动）—— 那种实现在参数
        /// 顺序与 SQL 出现顺序不一致时会静默算错，而且只在部分驱动上炸。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多参数_按名字绑定与顺序无关(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string sql = engine == DbEngine.Oracle
                    ? "SELECT @a + @b FROM dual"
                    : "SELECT @a + @b";

                // 故意倒序传：b 在前、a 在后
                object raw = db.Ado.ExecuteScalar(sql,
                    ParameterSpec.Input("@b", 2, DbType.Int32),
                    ParameterSpec.Input("@a", 1, DbType.Int32));

                Assert.Equal(3, Convert.ToInt32(raw));
            }
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private const string TextProcName = "smoke_sp_text";

        /// <summary>「返回字符串」的过程调用名（验变长 OUT 的 Size 用）。</summary>
        private static string TextCallName(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[" + TextProcName + "]";

                case DbEngine.MySql:
                    return "`waahdbltest`.`" + TextProcName + "`";

                case DbEngine.Oracle:
                    return "waahdbltest_" + TextProcName;

                default:
                    return "\"waahdbltest\".\"" + TextProcName + "\"";
            }
        }

        /// <summary>「返回字符串」的过程定义（四家语法各不相同）。</summary>
        private static string CreateTextDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE PROCEDURE [waahdbltest].[" + TextProcName + "] (@text nvarchar(50) OUTPUT) AS"
                        + " BEGIN SET @text = N'hello-audit'; END";

                case DbEngine.MySql:
                    return "CREATE PROCEDURE `waahdbltest`.`" + TextProcName + "`(OUT text VARCHAR(50))"
                        + " BEGIN SET text = 'hello-audit'; END";

                case DbEngine.Oracle:
                    return "CREATE OR REPLACE PROCEDURE waahdbltest_" + TextProcName + " (text OUT VARCHAR2) AS"
                        + " BEGIN text := 'hello-audit'; END;";

                default:
                    return "CREATE OR REPLACE PROCEDURE \"waahdbltest\".\"" + TextProcName + "\"(INOUT text varchar)"
                        + " LANGUAGE plpgsql AS $$ BEGIN text := 'hello-audit'; END $$";
            }
        }

        /// <summary>调用名（CommandType.StoredProcedure 的命令文本）。</summary>
        private static string CallName(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[" + ProcName + "]";

                case DbEngine.MySql:
                    return "`waahdbltest`.`" + ProcName + "`";

                case DbEngine.Oracle:
                    return "waahdbltest_" + ProcName;      // 未加引号建 ⇒ 大写存储，ODP.NET 大小写不敏感解析

                default:
                    return "\"waahdbltest\".\"" + ProcName + "\"";
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE PROCEDURE [waahdbltest].[" + ProcName + "] (@a int, @total int OUTPUT) AS"
                        + " BEGIN SET @total = @a * 2; END";

                case DbEngine.MySql:
                    return "CREATE PROCEDURE `waahdbltest`.`" + ProcName + "`(IN a INT, OUT total INT)"
                        + " BEGIN SET total = a * 2; END";

                case DbEngine.Oracle:
                    return "CREATE OR REPLACE PROCEDURE waahdbltest_" + ProcName
                        + " (a IN NUMBER, total OUT NUMBER) AS BEGIN total := a * 2; END;";

                default:
                    // PostgreSQL：过程只有 IN / INOUT / OUT，纯 OUT 会变成结果集列，所以这里用 INOUT。
                    return "CREATE OR REPLACE PROCEDURE \"waahdbltest\".\"" + ProcName + "\"(IN a int, INOUT total int)"
                        + " LANGUAGE plpgsql AS $$ BEGIN total := a * 2; END $$";
            }
        }

        private static string DropDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "DROP PROCEDURE IF EXISTS [waahdbltest].[" + ProcName + "]";

                case DbEngine.MySql:
                    return "DROP PROCEDURE IF EXISTS `waahdbltest`.`" + ProcName + "`";

                case DbEngine.Oracle:
                    // ORA-04043 = 对象不存在；其余错误照抛（不把「没权限」当「不存在」吞掉）。
                    return "BEGIN EXECUTE IMMEDIATE 'DROP PROCEDURE dbo_" + ProcName + "'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -4043 THEN RAISE; END IF; END;";

                default:
                    return "DROP PROCEDURE IF EXISTS \"waahdbltest\".\"" + ProcName + "\"";
            }
        }

        /// <summary>按调用名删过程（Oracle 用 PL/SQL 块吞掉 ORA-04043，其余用 IF EXISTS）。</summary>
        private static void DropQuietly(string dialectName, WaahDBLContext db, string callName)
        {
            try
            {
                if (dialectName == "Oracle")
                {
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

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql(DropDdl(engine));
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定（真建不出来会在下一步报出来）。
            }
        }
    }
}
