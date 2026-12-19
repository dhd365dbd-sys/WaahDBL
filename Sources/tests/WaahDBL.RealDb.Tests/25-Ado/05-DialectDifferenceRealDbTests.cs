using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Xml;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ado
{
    /// <summary>
    /// <c>db.Ado</c> 的<b>方言差异</b>面 —— 只补 <c>26-Ado</c> 没覆盖的那几条。
    /// <para>
    /// <b>为什么单独一个文件</b>：<c>26-Ado</c> 验的是「同一件事在五家都能做」；
    /// 这里验的是「同一件事在五家<b>做得不一样</b>」—— 占位符翻译、返回的 CLR 类型、
    /// 多结果集、超时行为、列名大小写。两者混在一起会让「这条失败了到底谁的问题」变模糊。
    /// </para>
    /// <para>
    /// <b>口径</b>：某家做不到的事<b>不静默跳过</b>，而是显式断言它的行为（抛什么 / 返回几个结果集），
    /// 否则将来没人知道那是「限制」还是「没测」。
    /// </para>
    /// <para>
    /// <b>本文件钉住的方言事实（全部实测）：</b>
    /// <list type="table">
    /// <listheader><term>能力</term><description>差异</description></listheader>
    /// <item><term>命名占位符</term><description>写 <c>@p</c>；Oracle 上文本与<b>参数名一起</b>翻成 <c>:p</c>（只翻一半 ⇒ ODP.NET 报"参数未绑定"）</description></item>
    /// <item><term>返回的 CLR 类型</term><description>同一句 <c>SELECT @p</c>：SS/PG <c>int</c>、MySQL <c>long</c>、SQLite <c>long</c>、<b>Oracle <c>decimal</c></b></description></item>
    /// <item><term>多结果集</term><description>四家 ✅；<b>Oracle ❌</b>（一条命令只允许一条语句）</description></item>
    /// <item><term>CommandTimeout</term><description>SS/PG/Oracle 抛异常；<b>MySQL 中断执行但不抛异常</b>（只能靠耗时判断）</description></item>
    /// <item><term>列名大小写</term><description>Oracle 未加引号的别名折成大写（<c>ID</c>），映射必须忽略大小写</description></item>
    /// </list>
    /// </para>
    /// </summary>
    public class AdoDialectDifferenceRealDbTests
    {
        private const string TableName = "smoke_ado_dialect";

        /// <summary>除 SQLite 外的引擎（SQLite 没有 sleep 函数，无法构造慢语句）。</summary>
        public static IEnumerable<object[]> EnginesWithSleep()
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

        /// <summary>建表 + 两行种子 → 跑用例 → 删表（只有事务那条需要真表）。</summary>
        private static void WithTable(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.Ado.ExecuteSql("INSERT INTO " + Ref(engine) + " (" + Col(engine, "id") + ", "
                        + Col(engine, "name") + ") VALUES (1, 'one')");
                    db.Ado.ExecuteSql("INSERT INTO " + Ref(engine) + " (" + Col(engine, "id") + ", "
                        + Col(engine, "name") + ") VALUES (2, 'two')");

                    Assert.Equal(2L, db.Ado.SqlScalar<long>("SELECT COUNT(*) FROM " + Ref(engine)));

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        // ─────────────────────────── 参数 ───────────────────────────

        /// <summary>
        /// <b>命名占位符 + 参数名同步翻译</b>：写 <c>@p</c>，Oracle 上文本变 <c>:p</c>、
        /// <b>参数名也必须跟着变</b>。
        /// <para>
        /// 只翻文本不翻参数名 ⇒ ODP.NET 报「参数未绑定」，而 SQL Server 上一切正常 ——
        /// 这类坑只在 Oracle 上炸，排查成本极高。这条用例就是钉这件事。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 参数_命名占位符在Oracle上连参数名一起翻译(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // Oracle 的游离 SELECT 必须带 FROM dual（SQL 语法差异，不是框架的事）
                string sql = engine == DbEngine.Oracle
                    ? "SELECT @p FROM dual"
                    : "SELECT @p";

                // ① 匿名对象形态
                Assert.Equal(7, db.Ado.SqlScalar<int>(sql, new { p = 7 }));

                // ② Dictionary 形态（等价）
                Dictionary<string, object> bag = new Dictionary<string, object>();
                bag["p"] = 8;
                Assert.Equal(8, db.Ado.SqlScalar<int>(sql, bag));

                // ③ 显式 ParameterSpec 形态（走 SqlHelper 族，参数名同样要前缀正确）
                object raw = db.Ado.ExecuteScalar(sql, ParameterSpec.Input("@p", 9, DbType.Int32));
                Assert.Equal(9, Convert.ToInt32(raw));
            }
        }

        /// <summary>
        /// <b>声明 <c>DbType=Int32</c> 只决定「怎么绑下去」，不决定「怎么读回来」</b> ——
        /// 同一句 <c>SELECT @p</c> 在五家返回不同 CLR 类型。
        /// <para>
        /// 框架<b>刻意不做归一</b>：把 Oracle 的 NUMBER 强转成 int 会掩盖精度问题
        /// （NUMBER 可存 10^125，也可能带小数）。要确定类型用 <c>SqlScalar&lt;T&gt;</c> 自己转。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 参数_同一声明类型返回的CLR类型各家不同(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string sql = engine == DbEngine.Oracle ? "SELECT @p FROM dual" : "SELECT @p";

                object raw = db.Ado.ExecuteScalar(sql, ParameterSpec.Input("@p", 7, DbType.Int32));

                Assert.NotNull(raw);
                Assert.Equal(7, Convert.ToInt32(raw));

                switch (engine)
                {
                    case DbEngine.Oracle:
                        Assert.IsType<decimal>(raw);    // NUMBER → decimal
                        break;

                    case DbEngine.Sqlite:
                    case DbEngine.MySql:
                        // MySQL 的 `SELECT @p` 是「表达式」不是列，类型推成 BIGINT ⇒ long；
                        // SQLite 的 INTEGER 也一律 long。
                        Assert.IsType<long>(raw);
                        break;

                    default:
                        Assert.IsType<int>(raw);        // SQL Server / PostgreSQL
                        break;
                }
            }
        }

        // ─────────────────────────── 结果集 ───────────────────────────

        /// <summary>
        /// <b>多结果集：只有 Oracle 做不到</b>。
        /// <para>
        /// 四家 <c>ExecuteDataset</c> 能拿全 2 张表；Oracle 的 provider 一条命令只允许一条语句
        /// （多语句是 ORA-00911 / ORA-00933）。框架<b>不降级成「只跑第一条」</b>——
        /// 那会静默少一半数据；这里断言它<b>真的抛</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多结果集_除Oracle外都拿得全(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string sql = engine == DbEngine.Oracle
                    ? "SELECT 1 AS a FROM dual; SELECT 2 AS b FROM dual"
                    : "SELECT 1 AS a; SELECT 2 AS b";

                if (engine == DbEngine.Oracle)
                {
                    Assert.ThrowsAny<Exception>(delegate { db.Ado.ExecuteDataset(CommandType.Text, sql); });
                    return;
                }

                DataSet dataSet = db.Ado.ExecuteDataset(CommandType.Text, sql);

                Assert.Equal(2, dataSet.Tables.Count);
                Assert.Equal(1, Convert.ToInt32(dataSet.Tables[0].Rows[0][0]));
                Assert.Equal(2, Convert.ToInt32(dataSet.Tables[1].Rows[0][0]));
            }
        }

        /// <summary>
        /// <b><c>ExecuteDataTable</c> 只取第一个结果集</b>（与 Microsoft SqlHelper 一致）：
        /// 多语句时后面的不合并进来，也不报错。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void DataTable_多语句时只取第一个结果集(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return;     // 多语句本身不支持，见上一条
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DataTable table = db.Ado.ExecuteDataTable(CommandType.Text, "SELECT 1 AS a; SELECT 2 AS b");

                Assert.Single(table.Rows);
                Assert.Equal(1, Convert.ToInt32(table.Rows[0][0]));
            }
        }

        // ─────────────────────────── 事务 ───────────────────────────

        /// <summary>
        /// <b>Ado 的命令自动加入当前事务</b>：事务里插入 → 回滚 → 库里没有这行。
        /// <para>
        /// 这是「静态 helper 拿不到连接」那条设计的存在理由 —— 命令一旦跑到事务外，
        /// 回滚会<b>静默失效</b>（数据已提交，调用方以为回滚了）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内_Ado命令参与事务且回滚生效(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                using (WaahDBLTransaction transaction = db.BeginTransaction())
                {
                    db.Ado.ExecuteSql("INSERT INTO " + Ref(engine) + " (" + Col(engine, "id") + ", "
                        + Col(engine, "name") + ") VALUES (3, 'three')");

                    // 事务内自己能看到这一行
                    Assert.Equal(3L, db.Ado.SqlScalar<long>("SELECT COUNT(*) FROM " + Ref(engine)));

                    transaction.Rollback();
                }

                // ★ 回滚真的生效 ⇒ 证明命令确实在事务里（跑到外面就等于自动提交）
                Assert.Equal(2L, db.Ado.SqlScalar<long>("SELECT COUNT(*) FROM " + Ref(engine)));
            });
        }

        // ─────────────────────────── 超时 ───────────────────────────

        /// <summary>
        /// <b>CommandTimeout 真的生效</b>：1 秒超时 + 3 秒睡眠语句。
        /// <para>
        /// 只能靠真库（替身没有"慢"这回事）。SQLite 没有 sleep 函数 ⇒ 排除。
        /// </para>
        /// <para>
        /// ★ <b>MySQL 是例外</b>（实测 MySqlConnector 2.3.7）：超时会<b>中断执行</b>，
        /// 但 <c>ExecuteNonQuery</c> / <c>ExecuteScalar</c> / <c>ExecuteReader</c> <b>都不抛异常</b>，
        /// 约 1 秒后静默返回。所以 MySQL 上只能靠耗时判断超时（< 2.5 秒即证明确实被中断）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(EnginesWithSleep))]
        public void 命令超时_真生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(
                engine, delegate(WaahDBLOptions o) { o.CommandTimeout = 1; }))
            {
                if (engine == DbEngine.MySql)
                {
                    System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                    db.Ado.ExecuteSql(SleepStatement(engine));
                    watch.Stop();

                    Assert.True(watch.ElapsedMilliseconds < 2500,
                        "MySQL 的 CommandTimeout 没生效：SLEEP(3) 跑了 " + watch.ElapsedMilliseconds + "ms");
                    return;
                }

                // SQL Server / PostgreSQL / Oracle：驱动抛异常（都继承 DbException）
                Assert.ThrowsAny<DbException>(delegate
                {
                    db.Ado.ExecuteSql(SleepStatement(engine));
                });
            }
        }

        // ─────────────────────────── 映射 ───────────────────────────

        /// <summary>
        /// <b>反射映射忽略列名大小写</b>：Oracle 的未加引号别名会被折成大写（<c>ID</c>），
        /// 实体属性是 <c>Id</c> —— 大小写敏感就等于「Oracle 上一条都映射不上」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 映射_列名大小写不敏感(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string sql = engine == DbEngine.Oracle
                    ? "SELECT 1 AS id, 'x' AS name FROM dual"
                    : "SELECT 1 AS id, 'x' AS name";

                List<AdoDialectProbeRow> rows = db.Ado.SqlQuery<AdoDialectProbeRow>(sql);

                Assert.Single(rows);
                Assert.Equal(1, rows[0].Id);
                Assert.Equal("x", rows[0].Name);
            }
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static string SleepStatement(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "WAITFOR DELAY '00:00:03'";

                case DbEngine.MySql:
                    return "SELECT SLEEP(3)";

                case DbEngine.Oracle:
                    return "BEGIN dbms_lock.sleep(3); END;";

                default:
                    return "SELECT pg_sleep(3)";
            }
        }

        private static string Ref(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[" + TableName + "]";

                case DbEngine.MySql:
                    return "`waahdbltest`.`" + TableName + "`";

                case DbEngine.Oracle:
                case DbEngine.Sqlite:
                    return "\"waahdbltest_" + TableName + "\"";

                default:
                    return "\"waahdbltest\".\"" + TableName + "\"";
            }
        }

        /// <summary>列引用：Oracle 的列是带引号的小写建的，裸写会被折成大写（ORA-00904）。</summary>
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
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [name] nvarchar(20) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `name` varchar(20) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"name\" VARCHAR2(20))";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"name\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"name\" varchar(20) NULL)";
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

                case DbEngine.Oracle:
                    // ORA-00942 = 表不存在；其余错误照抛。
                    return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";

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
                // 不存在 / 无权限：不影响后续 CREATE 的判定。
            }
        }
    }

    /// <summary>映射用例的实体（列名大小写由方言决定，靠反射忽略大小写对上）。</summary>
    public class AdoDialectProbeRow
    {
        public int Id { get; set; }

        public string Name { get; set; }
    }
}
