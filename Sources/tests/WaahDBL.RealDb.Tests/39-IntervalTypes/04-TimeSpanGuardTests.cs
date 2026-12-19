using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.IntervalTypes
{
    /// <summary>
    /// 「时刻语义」开关的载体表：列型是生态惯用的 <c>time(3)</c>（SQL Server 上的默认选择）。
    /// <para>
    /// 这一位只在 SQL Server 上有意义 —— 其它方言设了会在<b>绑定期</b>抛，
    /// 而不是被静默忽略（D180）。
    /// </para>
    /// </summary>
    [Table("smoke_span_time", Schema = RealDbTargets.TestSchema)]
    public class SmokeSpanTimeRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测列：按「时刻」绑定（仅 SQL Server）。</summary>
        [Column(Name = "dur", StoreTimeSpanAsTime = true)]
        public TimeSpan Dur { get; set; }
    }

    /// <summary>
    /// <b>TimeSpan 的守卫</b>（D180）：时刻开关的作用域、<c>time</c> 的范围、微秒精度、MySQL 的 ±838 小时。
    /// <para>
    /// 这些都不是「数据库会报错所以不用管」——数据库的报错（<c>OverflowException</c> /
    /// <c>ORA-50028</c>）既不说原因也不给出路，而本库的口径是<b>绑定前显式否决 + 说清怎么改</b>。
    /// </para>
    /// </summary>
    public class TimeSpanGuardTests
    {
        private const string TableTime = "smoke_span_time";
        private const string TableTicks = "smoke_span_guard";

        [Table("smoke_span_guard", Schema = RealDbTargets.TestSchema)]
        public class TicksRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "dur")]
            public TimeSpan Dur { get; set; }
        }

        private static void Run(DbEngine engine, string ddl, string table, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db, table);
                db.Ado.ExecuteSql(ddl);

                try
                {
                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db, table);
                }
            }
        }

        /// <summary>
        /// <b>SQL Server：时刻开关 + <c>time</c> 列</b> —— 8 小时能往返（真的是 time 语义）。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 时刻开关_八小时往返()
        {
            Run(DbEngine.SqlServer,
                "CREATE TABLE [waahdbltest].[" + TableTime + "] ([id] int NOT NULL PRIMARY KEY, [dur] time(3) NOT NULL)",
                TableTime,
                delegate(WaahDBLContext db)
                {
                    TimeSpan value = TimeSpan.FromHours(8) + TimeSpan.FromMinutes(30);

                    db.InsertInto<SmokeSpanTimeRow>().Values(new List<SmokeSpanTimeRow>
                    {
                        new SmokeSpanTimeRow { Id = 1, Dur = value }
                    }).Execute();

                    TimeSpan read = db.From<SmokeSpanTimeRow>().Where(x => x.Id == 1).Select(x => x.Dur).Single();

                    Assert.Equal(value, read);
                });
        }

        /// <summary>
        /// <b>SQL Server：时刻开关 + 36 小时 ⇒ 绑定期否决</b>（报文点明 <c>time</c> 的范围与改法）。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 时刻开关_跨天值被否决()
        {
            Run(DbEngine.SqlServer,
                "CREATE TABLE [waahdbltest].[" + TableTime + "] ([id] int NOT NULL PRIMARY KEY, [dur] time(3) NOT NULL)",
                TableTime,
                delegate(WaahDBLContext db)
                {
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.InsertInto<SmokeSpanTimeRow>().Values(new List<SmokeSpanTimeRow>
                        {
                            new SmokeSpanTimeRow { Id = 1, Dur = TimeSpan.FromHours(36) }
                        }).Execute();
                    });

                    Assert.Contains("23:59:59", ex.Message);
                });
        }

        /// <summary>
        /// <b>SQL Server：时刻开关 + 原生批量通道（SqlBulkCopy）—— 落库形态必须与单行通道一致</b>（M11 / P43）。
        /// <para>
        /// <b>缺陷形态</b>：<c>BuildDataTable</c> 原先对 <c>TimeSpan</c> <b>一律</b>换成 <c>Ticks</c>，
        /// 不看 <c>[Column(StoreTimeSpanAsTime = true)]</c>。于是同一列：
        /// <c>Execute()</c> 存进 <c>08:30:00</c>，<c>ExecuteBulk()</c> 存进一串几百亿的整数 ——
        /// 两个通道写同一列、形态不同，而且都不报错（读回来才发现）。
        /// </para>
        /// <para>
        /// 这条用例必须走<b>真</b> SqlBulkCopy：<c>DataTable</c> 的列类型只有在那里才生效，
        /// 而它没有公开入口可观测（所以只能真跑，靠读回的 <c>TimeSpan</c> 反证）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 时刻开关_批量插入往返()
        {
            Run(DbEngine.SqlServer,
                "CREATE TABLE [waahdbltest].[" + TableTime + "] ([id] int NOT NULL PRIMARY KEY, [dur] time(3) NOT NULL)",
                TableTime,
                delegate(WaahDBLContext db)
                {
                    TimeSpan first = TimeSpan.FromHours(8) + TimeSpan.FromMinutes(30);
                    TimeSpan second = first + TimeSpan.FromMinutes(15);

                    db.InsertInto<SmokeSpanTimeRow>()
                        .Values(new List<SmokeSpanTimeRow>
                        {
                            new SmokeSpanTimeRow { Id = 1, Dur = first },
                            new SmokeSpanTimeRow { Id = 2, Dur = second }
                        })
                        .ExecuteBulk(new WaahDBL.Dialect.BulkConfig { Strategy = WaahDBL.Dialect.BulkStrategy.ForceBulkCopy });

                    // 逐行读回：批量通道写进去的必须是**时刻**（08:30），不是 ticks 数值。
                    TimeSpan readFirst = db.From<SmokeSpanTimeRow>()
                        .Where(x => x.Id == 1).Select(x => x.Dur).Single();
                    TimeSpan readSecond = db.From<SmokeSpanTimeRow>()
                        .Where(x => x.Id == 2).Select(x => x.Dur).Single();

                    Assert.Equal(first, readFirst);
                    Assert.Equal(second, readSecond);
                });
        }

        /// <summary>
        /// <b>非 SQL Server 方言设「时刻开关」⇒ 绑定期否决</b>（不静默忽略）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 非SQLServer的时刻开关被否决(DbEngine engine)
        {
            if (engine == DbEngine.SqlServer)
            {
                return;   // 本方言支持该开关（上面两条已覆盖）。
            }

            if (engine == DbEngine.MySql)
            {
                // MySQL 的 time 本身就是「时刻 + 时长」载体，该开关在这里是**无操作**
                // （绑定时长用的也是 DbType.Time），故不参与这条门禁。
                return;
            }

            Run(engine, CreateTicksDdl(engine).Replace(TableTicks, TableTime), TableTime, delegate(WaahDBLContext db)
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<SmokeSpanTimeRow>().Values(new List<SmokeSpanTimeRow>
                    {
                        new SmokeSpanTimeRow { Id = 1, Dur = TimeSpan.FromHours(1) }
                    }).Execute();
                });

                Assert.Contains("只在 SQL Server 上有意义", ex.Message);
            });
        }

        /// <summary>
        /// <b>MySQL 的 ±838 小时上限</b>：900 小时在绑定期被否决（而不是让数据库截断）。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySQL超八百三十八小时被否决()
        {
            Run(DbEngine.MySql, CreateTicksDdl(DbEngine.MySql), TableTicks, delegate(WaahDBLContext db)
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<TicksRow>().Values(new List<TicksRow>
                    {
                        new TicksRow { Id = 1, Dur = TimeSpan.FromHours(900) }
                    }).Execute();
                });

                Assert.Contains("838", ex.Message);
            });
        }

        /// <summary>
        /// <b>微秒载体的精度守卫</b>：100ns 刻度不能被 10 整除时拒绝（PG / Oracle）。
        /// <para>SQL Server / SQLite / MySQL 不受影响：前两者存 ticks，MySQL 是微秒但走同一判定。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 微秒载体的亚微秒值被否决(DbEngine engine)
        {
            bool microsecondCarrier = engine == DbEngine.PostgreSql
                || engine == DbEngine.Oracle
                || engine == DbEngine.MySql;

            if (!microsecondCarrier)
            {
                return;   // ticks 载体没有这个限制。
            }

            Run(engine, CreateNativeDdl(engine), TableTicks, delegate(WaahDBLContext db)
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<TicksRow>().Values(new List<TicksRow>
                    {
                        new TicksRow { Id = 1, Dur = TimeSpan.FromTicks(1234567) }
                    }).Execute();
                });

                Assert.Contains("微秒", ex.Message);
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateTicksDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableTicks + "] ([id] int NOT NULL PRIMARY KEY, [dur] bigint NOT NULL)";
                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableTicks + "` (`id` int NOT NULL PRIMARY KEY, `dur` time(6) NOT NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableTicks + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"dur\" INTERVAL DAY(4) TO SECOND(6) NOT NULL)";
                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableTicks + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY, \"dur\" INTEGER NOT NULL)";
                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableTicks + "\" (\"id\" int NOT NULL PRIMARY KEY, \"dur\" interval NOT NULL)";
            }
        }

        private static string CreateNativeDdl(DbEngine engine)
        {
            return CreateTicksDdl(engine);
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db, string table)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + table + "\"'; "
                            + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS [waahdbltest].[" + table + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + table + "`");
                        break;

                    default:
                        db.Ado.ExecuteSql(engine == DbEngine.Sqlite
                            ? "DROP TABLE IF EXISTS \"waahdbltest_" + table + "\""
                            : "DROP TABLE IF EXISTS \"waahdbltest\".\"" + table + "\"");
                        break;
                }
            }
            catch
            {
            }
        }
    }
}
