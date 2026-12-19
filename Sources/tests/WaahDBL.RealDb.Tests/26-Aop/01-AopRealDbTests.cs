using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Aop
{
    /// <summary>
    /// 执行期 AOP（<c>db.Aop.Executing</c> / <c>db.Aop.Executed</c>）—— <b>真库</b>验证。
    /// <para>
    /// Core 层用的是假连接，只能证明"事件按顺序响了"。这一层要证明三件真库才成立的事：
    /// <list type="number">
    /// <item><b>改写真的到了数据库</b>：附加的注释若没被驱动接受，SQL 会直接语法错；</item>
    /// <item><b>耗时/行数来自真实驱动</b>：不是替身写死的数字；</item>
    /// <item><b>包装没有破坏事务</b>：命令仍挂在同一个 <c>DbTransaction</c> 上，回滚必须真的生效。</item>
    /// </list>
    /// </para>
    /// <para>表名带 <c>smoke</c> 前缀是硬要求（库指纹用例靠它排除瞬态表）。</para>
    /// </summary>
    public class AopRealDbTests
    {
        private const string TableName = "smoke_aop";

        /// <summary>建表 + 两行种子 → 跑用例 → 删表（删表在 finally）。</summary>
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

        // ─────────────────────────── 查询 ───────────────────────────

        /// <summary>
        /// <b>查询：前后各触发一次，类别 / 参数 / 行数都对</b>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 查询_前后各一次_类别与读取行数正确(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                List<AopExecutingEventArgs> befores = new List<AopExecutingEventArgs>();
                List<AopExecutedEventArgs> afters = new List<AopExecutedEventArgs>();

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e) { befores.Add(e); };
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { afters.Add(e); };

                List<SmokeAopRow> rows = db.From<SmokeAopRow>("t")
                    .Where(r => r.Id > 0)
                    .Select(r => r)
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.Equal("1:one,2:two", string.Join(",", rows.ConvertAll(r => r.Id + ":" + r.Name).ToArray()));

                Assert.Single(befores);
                Assert.Single(afters);

                Assert.Equal(SqlStatementKind.Select, afters[0].Kind);
                Assert.Equal(2, afters[0].RowsRead);
                Assert.Null(afters[0].RowsAffected);
                Assert.True(afters[0].Succeeded);
                Assert.True(afters[0].Elapsed >= TimeSpan.Zero);
                Assert.Contains("SELECT", afters[0].Sql);

                // 参数快照必须带值（真驱动绑定后的样子），且渲染期占位符与参数个数一致
                Assert.Single(befores[0].Parameters);
                Assert.Equal(0, Convert.ToInt32(befores[0].Parameters[0].Value));

                // 起止时间：前后两条事件共用一个开始时刻（不是各取一次），且三者自洽。
                // 真库的驱动调用是毫秒级起步的，这里能顺便证明 StartTime 不是「后事件补取」的
                // —— 若补取，StartTime 会等于 EndTime 附近，而 Elapsed 仍是非零。
                Assert.Equal(befores[0].StartTime, afters[0].StartTime);
                Assert.Equal(afters[0].StartTime + afters[0].Elapsed, afters[0].EndTime);
                Assert.True(afters[0].StartTime < afters[0].EndTime,
                    "开始时间没有早于结束时间：Start=" + afters[0].StartTime.ToString("O")
                    + " End=" + afters[0].EndTime.ToString("O"));

                // 墙钟必须是「现在附近」（防 UTC / 本地时间混用、或误用别的时钟源）
                Assert.True(Math.Abs((DateTimeOffset.Now - afters[0].EndTime).TotalSeconds) < 60,
                    "结束时间偏离当前时间超过 1 分钟：" + afters[0].EndTime.ToString("O"));
            });
        }

        /// <summary>
        /// <b>改写 SQL 真的生效</b>：附加一段注释，五库都必须照收，且结果不变。
        /// <para>
        /// 为什么用注释而不是 <c>OPTION(...)</c> 之类的 hint：注释是唯一五库都合法的附加片段 ——
        /// 用它才能把"改写通道有效"与"方言语法差异"分开验。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 改写SQL_驱动收到附加片段且结果不变(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                List<string> executedSql = new List<string>();

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e)
                {
                    e.Sql = e.Sql + " /* aop-traced */";
                };

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executedSql.Add(e.Sql); };

                long count = db.From<SmokeAopRow>("t").Select(r => r).Count();

                Assert.Equal(2L, count);
                Assert.Single(executedSql);
                Assert.Contains("/* aop-traced */", executedSql[0]);
            });
        }

        /// <summary>
        /// <b>改写确实作用到了驱动</b>：把 SQL 改成语法错误，执行必须失败。
        /// <para>
        /// 为什么需要这条"反向"证明：上面那条正向用例只断言「事件里带着附加片段」——
        /// 而 <c>e.Sql</c> 是事件参数自己的字段，就算框架压根没把它交给驱动，那条用例也照样绿
        /// （实测：把"改写落地"那几行注释掉，正向用例全绿，只有 Core 的
        /// <c>connection.LastSql</c> 断言抓到了）。
        /// 这里故意改成非法 SQL：原文是合法的、能查出行；一旦执行失败，
        /// 就证明驱动收到的确实是改写后的文本。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 改写SQL_驱动确实用了改写后的文本(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                List<AopExecutedEventArgs> afters = new List<AopExecutedEventArgs>();

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e)
                {
                    if (e.Kind == SqlStatementKind.Select)
                    {
                        // 挂一个悬空的关键字：五库都会语法错
                        e.Sql = e.Sql + " FROM";
                    }
                };

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { afters.Add(e); };

                Assert.ThrowsAny<Exception>(delegate
                {
                    db.From<SmokeAopRow>("t").Select(r => r).ToList();
                });

                Assert.Single(afters);
                Assert.NotNull(afters[0].Exception);
                Assert.EndsWith("FROM", afters[0].Sql.Trim());
            });
        }

        // ─────────────────────────── 写入 ───────────────────────────

        /// <summary>
        /// <b>写入：类别与影响行数来自真实驱动</b>（不是替身写死的值）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 写入_影响行数与类别正确(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                List<AopExecutedEventArgs> afters = new List<AopExecutedEventArgs>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { afters.Add(e); };

                int affected = db.Update<SmokeAopRow>()
                    .Set(r => r.Name, "changed")
                    .Where(r => r.Id > 0)
                    .Execute();

                Assert.Equal(2, affected);
                Assert.Single(afters);
                Assert.Equal(SqlStatementKind.Update, afters[0].Kind);
                Assert.Equal(2, afters[0].RowsAffected);

                // 数据真的改了（值也要验，不能只看影响行数）
                Assert.Equal("changed,changed", string.Join(",", db.From<SmokeAopRow>("t")
                    .Select(r => new { r.Id, r.Name })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .ConvertAll(r => r.Name)
                    .ToArray()));
            });
        }

        /// <summary>
        /// <b>执行前处理器看到的是"还没改"的库</b>（前/后台的<b>时序</b>证明，不只信事件顺序）。
        /// <para>
        /// 手法：在处理器里另开一个 Context 读一次库。
        /// 若 AOP 其实是在执行<b>之后</b>才回调 Executing，这里读到的就是 "changed" —— 用例会红。
        /// 这是唯一能证明"执行前"的方式（事件名本身说明不了任何事）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 执行前回调时_库里还是旧值(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                string seenBeforeExecution = null;

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e)
                {
                    if (e.Kind != SqlStatementKind.Update)
                    {
                        return;
                    }

                    // 另开 Context：不能在同一个 Context 上重入执行（会把事件递归下去）
                    using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
                    {
                        seenBeforeExecution = probe.Ado.SqlScalar<string>(
                            "SELECT " + Col(engine, "name") + " FROM " + Ref(engine)
                            + " WHERE " + Col(engine, "id") + " = 1");
                    }
                };

                db.Update<SmokeAopRow>().Set(r => r.Name, "changed").Where(r => r.Id == 1).Execute();

                Assert.Equal("one", seenBeforeExecution);
            });
        }

        // ─────────────────────────── 失败 ───────────────────────────

        /// <summary>
        /// <b>失败：异常原样抛给调用方，同时执行后事件能看到它</b>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 失败_异常抛出且事件可见(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                List<AopExecutedEventArgs> afters = new List<AopExecutedEventArgs>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { afters.Add(e); };

                // 表不存在 ⇒ 驱动必然报错（方言错误码不同，所以不断言消息，只断言"抛了 + 事件看得到"）
                Assert.ThrowsAny<Exception>(delegate
                {
                    db.Ado.ExecuteSql("SELECT * FROM " + RefOf(engine, TableName + "_missing"));
                });

                Assert.Single(afters);
                Assert.NotNull(afters[0].Exception);
                Assert.False(afters[0].Succeeded);
                Assert.Equal(SqlStatementKind.Select, afters[0].Kind);
            });
        }

        // ─────────────────────────── 事务 ───────────────────────────

        /// <summary>
        /// <b>包装没有破坏事务参与</b>：事务内执行 → 回滚 → 库里的数据必须没变。
        /// <para>
        /// 这是装饰器最容易出错的地方：只要 <c>Transaction</c> 属性没转发好，
        /// 命令就会跑到事务外（<b>静默提交</b>），而调用方完全看不出来。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内执行_回滚真的生效(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                int executed = 0;
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e)
                {
                    if (e.Kind == SqlStatementKind.Update)
                    {
                        executed++;
                    }
                };

                using (WaahDBLTransaction transaction = db.BeginTransaction())
                {
                    db.Update<SmokeAopRow>().Set(r => r.Name, "rolled-back").Where(r => r.Id == 1).Execute();
                    transaction.Rollback();
                }

                Assert.Equal(1, executed);

                // 回滚必须生效：值仍是 one
                Assert.Equal("one", db.Ado.SqlScalar<string>(
                    "SELECT " + Col(engine, "name") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = 1"));
            });
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static string Ref(DbEngine engine)
        {
            return RefOf(engine, TableName);
        }

        /// <summary>
        /// 按表名拼引用。
        /// <para>
        /// 单独给个"按名拼"的入口，是因为「失败用例」要引用一张<b>不存在</b>的表。
        /// 早先在 <see cref="Ref(DbEngine)"/> 的结果后面直接拼 <c>_missing_table</c>，
        /// 得到的是 <c>[waahdbltest].[smoke_aop]_missing_table</c> —— 这其实是合法的「表 + 别名」，
        /// 于是查询成功、异常压根没发生（用例反而抓到了自己的 bug）。
        /// </para>
        /// </summary>
        private static string RefOf(DbEngine engine, string table)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[" + table + "]";

                case DbEngine.MySql:
                    return "`waahdbltest`.`" + table + "`";

                case DbEngine.Oracle:
                case DbEngine.Sqlite:
                    return "\"waahdbltest_" + table + "\"";

                default:
                    return "\"waahdbltest\".\"" + table + "\"";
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
                        + " [name] nvarchar(20) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `name` varchar(20) NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"name\" VARCHAR2(20) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"name\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"name\" varchar(20) NOT NULL)";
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
                    // ORA-00942 = 表不存在；其余错误照抛（不把「没权限」当「不存在」吞掉）。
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
                // 不存在 / 无权限：不影响后续 CREATE 的判定（真建不出来会在下一步报出来）。
            }
        }
    }

    /// <summary>AOP 真库用例的表（<c>waahdbltest.smoke_aop</c>；Oracle / SQLite 折叠成 <c>waahdbltest_smoke_aop</c>）。</summary>
    [Table("smoke_aop", Schema = RealDbTargets.TestSchema)]
    public class SmokeAopRow
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 20)]
        public string Name { get; set; }
    }
}
