using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.CalendarTypes
{
    /// <summary>
    /// <b>日期 / 时刻</b>用例载体：<c>waahdbltest.smoke_cal</c>。
    /// <para>
    /// 列语义按 .NET 6 的 <see cref="DateOnly"/> / <see cref="TimeOnly"/>：
    /// <b>只有年月日</b>（没有时间部分）与<b>只有时分秒</b>（没有日期、没有跨天）。
    /// 这两者与 <see cref="DateTime"/> 的区别不是"精度"而是<b>表达面</b>——
    /// 用 <c>DateTime</c> 存"生日"会凭空多出一个 00:00:00 的时间部分，比较时容易踩坑。
    /// </para>
    /// </summary>
    [Table("smoke_cal", Schema = RealDbTargets.TestSchema)]
    public class SmokeCalRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>日期列（Oracle 用 <c>DATE</c>，其余用各自的 <c>date</c>）。</summary>
        [Column(Name = "d")]
        public DateOnly D { get; set; }

        /// <summary>时刻列（Oracle 无 TIME 类型，用 <c>INTERVAL DAY TO SECOND</c>）。</summary>
        [Column(Name = "t")]
        public TimeOnly T { get; set; }
    }

    /// <summary>可空版本（同一张表）：<c>NULL</c> 必须原样往返，不能被默认值吃掉。</summary>
    [Table("smoke_cal", Schema = RealDbTargets.TestSchema)]
    public class SmokeCalNullRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>可空日期列。</summary>
        [Column(Name = "d")]
        public DateOnly? D { get; set; }

        /// <summary>可空时刻列。</summary>
        [Column(Name = "t")]
        public TimeOnly? T { get; set; }
    }

    /// <summary>
    /// <b><see cref="DateOnly"/> / <see cref="TimeOnly"/> 的跨五方言契约</b>（先写用例，再决定改法）。
    /// <para>
    /// 契约只有一条：<b>写进去什么，读回来就是什么</b>，且五种方言一致。
    /// 真库是唯一能证明这件事的地方 —— <c>DateOnly</c> 在 Oracle 驱动上直接
    /// <c>ArgumentException</c>（值不在期望范围内），文本断言完全看不见。
    /// </para>
    /// </summary>
    public class DateOnlyTimeOnlyTests
    {
        private const string TableName = "smoke_cal";

        // ─────────────────────────── DateOnly ───────────────────────────

        /// <summary><b>日期往返</b>：闰日 2024-02-29（最容易被 2 月天数逻辑写错的一天）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期_闰日往返(DbEngine engine)
        {
            RoundTripDate(engine, new DateOnly(2024, 2, 29));
        }

        /// <summary>
        /// <b>日期边界</b>：<c>1000-01-01</c> 与 <c>9999-12-31</c>。
        /// <para>
        /// 下界取 1000 而不是 <see cref="DateOnly.MinValue"/>：<b>MySQL 的 DATE 下界就是 1000-01-01</b>
        /// （更早的值会被拒绝或截成零值），这是库的事实，不是本库的取舍 —— 用例把它钉在案上，
        /// 免得日后有人用 <c>MinValue</c> 撞上去再怀疑框架。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期_边界值往返(DbEngine engine)
        {
            RoundTripDate(engine, new DateOnly(1000, 1, 1));
            RoundTripDate(engine, new DateOnly(9999, 12, 31));
        }

        /// <summary><b>日期谓词与排序</b>：范围比较 + 升/降序都由数据库完成（不是内存过滤）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期_范围谓词与排序(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                SeedDates(db);

                // V46：排序在投影链上（Select 之后）—— 这里取整实体，再在内存里取 Id。
                List<int> ids = db.From<SmokeCalRow>()
                    .Where(x => x.D >= new DateOnly(2024, 6, 1))
                    .Select(x => x)
                    .OrderBy<SmokeCalRow>(x => new object[] { x.D.Desc() })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal("3,2", string.Join(",", ids));

                // 相等比较（DateOnly 的天然主用法：按某一天过滤）
                Assert.Equal(1L, db.From<SmokeCalRow>()
                    .Where(x => x.D == new DateOnly(2024, 1, 1)).Count());
            });
        }

        /// <summary><b>可空日期</b>：<c>NULL</c> 往返，且 <c>IS NULL</c> 查询可用。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期_可空往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeCalNullRow>().Values(new List<SmokeCalNullRow>
                {
                    new SmokeCalNullRow { Id = 1, D = null, T = null },
                    new SmokeCalNullRow { Id = 2, D = new DateOnly(2024, 3, 1), T = new TimeOnly(9, 0) }
                }).Execute();

                List<SmokeCalNullRow> rows = db.From<SmokeCalNullRow>()
                    .Select(x => x)
                    .OrderBy<SmokeCalNullRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Null(rows[0].D);
                Assert.Null(rows[0].T);
                Assert.Equal(new DateOnly(2024, 3, 1), rows[1].D);
                Assert.Equal(new TimeOnly(9, 0), rows[1].T);

                Assert.Equal(1L, db.From<SmokeCalNullRow>().Where(x => x.D == null).Count());
            });
        }

        // ─────────────────────────── TimeOnly ───────────────────────────

        /// <summary><b>时刻往返</b>：13:45:30.250（带毫秒，五家都该精确）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时刻_带毫秒往返(DbEngine engine)
        {
            RoundTripTime(engine, new TimeOnly(13, 45, 30, 250));
        }

        /// <summary><b>时刻边界</b>：<c>00:00:00</c> 与 <c>23:59:59.999</c>。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时刻_边界值往返(DbEngine engine)
        {
            RoundTripTime(engine, new TimeOnly(0, 0, 0));
            RoundTripTime(engine, new TimeOnly(23, 59, 59, 999));
        }

        /// <summary><b>时刻谓词</b>：按时间点过滤（"上午的单子"这类查询）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时刻_谓词(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeCalRow>().Values(new List<SmokeCalRow>
                {
                    new SmokeCalRow { Id = 1, D = new DateOnly(2024, 5, 1), T = new TimeOnly(8, 30) },
                    new SmokeCalRow { Id = 2, D = new DateOnly(2024, 5, 1), T = new TimeOnly(12, 0) },
                    new SmokeCalRow { Id = 3, D = new DateOnly(2024, 5, 1), T = new TimeOnly(18, 45) }
                }).Execute();

                List<int> ids = db.From<SmokeCalRow>()
                    .Where(x => x.T >= new TimeOnly(12, 0))
                    .Select(x => x)
                    .OrderBy<SmokeCalRow>(x => new object[] { x.T })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                Assert.Equal("2,3", string.Join(",", ids));
            });
        }

        // ─────────────────────────── 批量通道 ───────────────────────────

        /// <summary>
        /// <b>原生批量通道保真</b>：10 行日期/时刻经 <c>ExecuteBulk</c> 写入，逐值等于单行通道。
        /// <para>
        /// 这条是类型映射的固定检查项 —— D178 就在这条通道上抓到过「Guid 写坏、毫秒丢失」：
        /// 批量通道的数组绑定走的是另一套类型映射（<c>OracleDialect.ResolveOracleDbType</c>），
        /// 与渲染层分叉时**不报错、只是值不对**。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量通道_日期与时刻保真(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeCalRow> rows = new List<SmokeCalRow>();
                for (int i = 0; i < 10; i++)
                {
                    rows.Add(new SmokeCalRow
                    {
                        Id = i + 1,
                        D = new DateOnly(2024, 1, 1).AddDays(i * 37),
                        T = new TimeOnly(6 + i, 15 + i, 30, 250)
                    });
                }

                if (db.Dialect is IBulkInsertDialect)
                {
                    db.InsertInto<SmokeCalRow>().Values(rows).ExecuteBulk(new BulkConfig());
                }
                else
                {
                    db.InsertInto<SmokeCalRow>().Values(rows).Execute();
                }

                List<SmokeCalRow> read = db.From<SmokeCalRow>()
                    .Select(x => x)
                    .OrderBy<SmokeCalRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(rows.Count, read.Count);
                for (int i = 0; i < rows.Count; i++)
                {
                    Assert.Equal(rows[i].D, read[i].D);
                    Assert.Equal(rows[i].T, read[i].T);
                }
            });
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static void RoundTripDate(DbEngine engine, DateOnly value)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeCalRow>().Values(new List<SmokeCalRow>
                {
                    new SmokeCalRow { Id = 1, D = value, T = new TimeOnly(1, 2, 3) }
                }).Execute();

                DateOnly read = db.From<SmokeCalRow>().Where(x => x.Id == 1).Select(x => x.D).Single();

                Assert.Equal(value, read);
            });
        }

        private static void RoundTripTime(DbEngine engine, TimeOnly value)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeCalRow>().Values(new List<SmokeCalRow>
                {
                    new SmokeCalRow { Id = 1, D = new DateOnly(2024, 5, 1), T = value }
                }).Execute();

                TimeOnly read = db.From<SmokeCalRow>().Where(x => x.Id == 1).Select(x => x.T).Single();

                Assert.Equal(value, read);
            });
        }

        private static void SeedDates(WaahDBLContext db)
        {
            db.InsertInto<SmokeCalRow>().Values(new List<SmokeCalRow>
            {
                new SmokeCalRow { Id = 1, D = new DateOnly(2024, 1, 1), T = new TimeOnly(8, 0) },
                new SmokeCalRow { Id = 2, D = new DateOnly(2024, 6, 15), T = new TimeOnly(9, 0) },
                new SmokeCalRow { Id = 3, D = new DateOnly(2024, 12, 31), T = new TimeOnly(10, 0) }
            }).Execute();
        }

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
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

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [d] date NULL, [t] time(7) NULL)";

                case DbEngine.MySql:
                    // MySQL 的 DATE 下界是 1000-01-01，TIME 支持 ±838 小时（时刻只用到 00:00–23:59）。
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `d` date NULL, `t` time(6) NULL)";

                case DbEngine.Oracle:
                    // Oracle 没有 TIME 类型：时刻落 INTERVAL DAY TO SECOND（与 TimeSpan 的载体一致）。
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"d\" DATE NULL,"
                        + " \"t\" INTERVAL DAY(2) TO SECOND(6) NULL)";

                case DbEngine.Sqlite:
                    // SQLite 无日期类型：按 TEXT 存 ISO 文本（与 DateTime 的既有存法一致）。
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"d\" TEXT NULL, \"t\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"d\" date NULL, \"t\" time NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("IF OBJECT_ID('waahdbltest." + TableName + "') IS NOT NULL"
                            + " DROP TABLE [waahdbltest].[" + TableName + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`");
                        break;

                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName
                            + "\"'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.Sqlite:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\"");
                        break;

                    default:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                        break;
                }
            }
            catch
            {
                // 尽力清理；失败由用例本体报出。
            }
        }
    }
}
