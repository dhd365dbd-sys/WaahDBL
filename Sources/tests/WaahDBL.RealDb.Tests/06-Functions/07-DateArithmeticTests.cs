using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// 日期算术真库用例用的表：<c>waahdbltest.smoke_dt_arith</c>
    /// （Oracle / SQLite 折叠成 <c>waahdbltest_smoke_dt_arith</c>）。
    /// <para>
    /// 列类型<b>刻意按方言分</b>：SQL Server <c>datetime2(3)</c>、PG <c>timestamp(3)</c>、
    /// MySQL <c>datetime(3)</c>、Oracle <c>TIMESTAMP(3)</c>、SQLite TEXT。
    /// 日期算术的坑几乎都藏在列类型里（Oracle 的 TIMESTAMP 相减是 INTERVAL、
    /// Oracle 的 DATE 只有秒精度），换成「统一 varchar」就测不出来了。
    /// </para>
    /// </summary>
    [Table("smoke_dt_arith", Schema = RealDbTargets.TestSchema)]
    public class SmokeDateArithRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>起点时间。</summary>
        [Column(Name = "dt")]
        public DateTime Dt { get; set; }

        /// <summary>终点时间。</summary>
        [Column(Name = "dt2")]
        public DateTime Dt2 { get; set; }
    }

    /// <summary>
    /// <b><c>Sql.Func.DateDiff / DateAdd / DateTrunc / EoMonth / Now</c> 的真库语义</b>（D176）。
    /// <para>
    /// <b>为什么必须真库跑</b>：这一族此前<b>只有渲染断言、一条真库用例都没有</b> ——
    /// 于是四个「渲染对、真库错」的缺陷一直活着（2026-11-08 实测）：
    /// <list type="number">
    /// <item><b>Oracle 的 <c>DateDiff</c> 一调就报错</b>：TIMESTAMP 相减是 INTERVAL，
    /// <c>(b - a) * 86400</c> 直接 <c>ORA-00932</c>（应为 NUMBER，却获得 INTERVAL DAY TO SECOND）；</item>
    /// <item><b>Oracle 的 <c>DateTrunc(Day)</c> 早了 3 天</b>：<c>'DAY'</c> 是「本周第一天（周日）」不是「一天」，
    /// <c>TRUNC(2024-01-31,'DAY')</c> = 2024-01-28，不报错；</item>
    /// <item><b>PostgreSQL 的 <c>DateDiff</c> 四舍五入</b>：numeric 除法不截断，1.5 天 → <b>2</b>（另四家 1）；</item>
    /// <item><b>SQLite 的 <c>DateAdd(Month)</c> 溢出到 3 月</b>：2024-01-31 加一个月 → <b>2024-03-02</b>（另四家 2024-02-29）。</item>
    /// </list>
    /// 另外两条也会在这里被守住：SQL Server 的 <c>DATEDIFF(second)</c> 超过 68 年就溢出
    /// （<c>DateDiff(Day, 1900 年, 今天)</c> 都会炸）、Oracle 的 <c>LAST_DAY</c> 会保留时分秒
    /// （另四家是零点）。
    /// </para>
    /// </summary>
    public class DateArithmeticRealDbTests
    {
        private const string TableName = "smoke_dt_arith";

        /// <summary>1.5 天：用来验「完整间隔」截断（不是四舍五入、也不是边界计数）。</summary>
        private static readonly DateTime SpanA = new DateTime(2024, 1, 15, 0, 0, 0, DateTimeKind.Unspecified);

        /// <summary>1.5 天的终点。</summary>
        private static readonly DateTime SpanB = new DateTime(2024, 1, 16, 12, 0, 0, DateTimeKind.Unspecified);

        /// <summary>跨 124 年（SQL Server 的 int 秒会溢出）。</summary>
        private static readonly DateTime Old = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

        /// <summary>跨 124 年的终点。</summary>
        private static readonly DateTime New = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

        /// <summary>月末 13:45：用来验「加月夹到月末」与「EOMONTH 抹时间」。</summary>
        private static readonly DateTime MonthEnd = new DateTime(2024, 1, 31, 13, 45, 0, DateTimeKind.Unspecified);

        /// <summary>2 月 29 日：用来验「闰日加一年」。终点故意带秒。</summary>
        private static readonly DateTime Leap = new DateTime(2024, 2, 29, 8, 0, 0, DateTimeKind.Unspecified);

        /// <summary>闰日的终点（差 1 小时 30 分 15 秒）。</summary>
        private static readonly DateTime LeapEnd = new DateTime(2024, 2, 29, 9, 30, 15, DateTimeKind.Unspecified);

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeDateArithRow>().Values(new List<SmokeDateArithRow>
                    {
                        new SmokeDateArithRow { Id = 1, Dt = SpanA, Dt2 = SpanB },
                        new SmokeDateArithRow { Id = 2, Dt = Old, Dt2 = New },
                        new SmokeDateArithRow { Id = 3, Dt = MonthEnd, Dt2 = new DateTime(2024, 2, 29, 10, 20, 30, DateTimeKind.Unspecified) },
                        new SmokeDateArithRow { Id = 4, Dt = Leap, Dt2 = LeapEnd }
                    }).Execute();

                    Assert.Equal(4L, db.From<SmokeDateArithRow>("a").Count());

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>1.5 天 = 1 天 36 小时 2160 分 129600 秒</b> —— 四个单位一起钉住「截断」。
        /// <para>
        /// 这条能同时抓住三种错法：四舍五入（PG 旧实现给 2 天）、边界计数（SQL Server 原生的
        /// <c>DATEDIFF(day)</c> 会给 2 天）、向上取整。四家给 1 家给 2 的差异在文本层是看不见的。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时间差_小数天按完整间隔截断(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(1, Diff(db, ElapsedUnit.Day, 1));
                Assert.Equal(36, Diff(db, ElapsedUnit.Hour, 1));
                Assert.Equal(2160, Diff(db, ElapsedUnit.Minute, 1));
                Assert.Equal(129600, Diff(db, ElapsedUnit.Second, 1));
            });
        }

        /// <summary>
        /// <b>反向 -1.5 天 = -1</b>：四家都<b>朝零</b>截断（C# 的 <c>(int)TotalDays</c> 也是）。
        /// <para>
        /// 这条防的是「用 FLOOR 实现」——FLOOR(-1.5) = -2，与另外四家差一整天。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时间差_反向朝零截断(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(-1, Diff(db, ElapsedUnit.Day, 1, reverse: true));
                Assert.Equal(-36, Diff(db, ElapsedUnit.Hour, 1, reverse: true));
            });
        }

        /// <summary>
        /// <b>1900 → 2024（124 年）不溢出</b>：SQL Server 的 <c>DATEDIFF(second)</c> 返回 int，
        /// 68 年就到顶，旧实现连 <c>DateDiff(Day, …)</c> 都抛
        /// <c>「The datediff function resulted in an overflow」</c>。
        /// <para>
        /// 45290 天 = 1086960 小时 = 3913056000 秒 —— 秒数本身已经超出 int（21 亿），
        /// 正好是旧写法必炸的那一格。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时间差_跨124年不溢出(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(45290, Diff(db, ElapsedUnit.Day, 2));
                Assert.Equal(1086960, Diff(db, ElapsedUnit.Hour, 2));
            });
        }

        /// <summary>
        /// <b>1/31 → 2/29 是 28 天</b>（不是 29）：差 28 天 20 小时 35 分 30 秒，截断后 28。
        /// <para>
        /// PG 旧实现会给 29（numeric 除法 + 四舍五入），这条正好卡在 0.86 天上。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时间差_月末到月末是28天(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(28, Diff(db, ElapsedUnit.Day, 3));
                Assert.Equal(692, Diff(db, ElapsedUnit.Hour, 3));
            });
        }

        /// <summary>
        /// <b>加月要夹到目标月最后一天</b>：2024-01-31 + 1 月 = 2024-02-29（不是 3 月 2 日），
        /// 保留时分秒；反方向 -1 月 = 2023-12-31。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 加月_月末夹到目标月末(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(
                    new DateTime(2024, 2, 29, 13, 45, 0, DateTimeKind.Unspecified),
                    Add(db, 1, DateUnit.Month, 3));

                Assert.Equal(
                    new DateTime(2023, 12, 31, 13, 45, 0, DateTimeKind.Unspecified),
                    Add(db, -1, DateUnit.Month, 3));
            });
        }

        /// <summary><b>闰日加一年 = 2 月 28 日</b>（2024-02-29 + 1 年，四家都夹到 2025-02-28）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 加年_闰日夹到2月28(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(
                    new DateTime(2025, 2, 28, 8, 0, 0, DateTimeKind.Unspecified),
                    Add(db, 1, DateUnit.Year, 4));
            });
        }

        /// <summary>
        /// <b>加两周 = 加 14 天</b>：SQLite 没有 <c>week</c> modifier，旧实现退化成「加 2 天」——
        /// 静默少 5 倍，而且数字看起来完全正常。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 加周_等于七天(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(
                    new DateTime(2024, 3, 14, 8, 0, 0, DateTimeKind.Unspecified),
                    Add(db, 2, DateUnit.Week, 4));
            });
        }

        /// <summary><b>负增量</b>：08:00:00 减 30 秒 = 07:59:30（跨分钟边界）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 加秒_负增量跨分钟(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(
                    new DateTime(2024, 2, 29, 7, 59, 30, DateTimeKind.Unspecified),
                    Add(db, -30, DateUnit.Second, 4));
            });
        }

        /// <summary>
        /// <b>当月最后一天是「当天零点」</b>：Oracle 的 <c>LAST_DAY</c> 会保留输入的时分秒
        /// （13:45），另四家都是 00:00:00 —— 不抹掉的话跨方言比较会静默错。
        /// <para>
        /// 输入取 2024-01-31 <b>13:45</b>：1 月的最后一天正是 31 日，所以结果必须是
        /// <b>2024-01-31 00:00:00</b> —— 时间部分被抹掉这一点，只有「输入带时分秒」才测得出来。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 当月最后一天_是零点(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                DateTime value = db.From<SmokeDateArithRow>("a").Where(x => x.Id == 3)
                    .Select(x => Sql.Func.EoMonth(x.Dt)).Single();

                Assert.Equal(new DateTime(2024, 1, 31, 0, 0, 0, DateTimeKind.Unspecified), value);
            });
        }

        /// <summary>
        /// <b>截断到日 = 抹掉时间</b>：2024-01-31 13:45 → 2024-01-31 00:00。
        /// <para>
        /// Oracle 的旧实现渲染 <c>TRUNC(x, 'DAY')</c>，而 <c>'DAY'</c> 是「本周第一天（周日）」——
        /// 2024-01-31 是周三，结果是 <b>2024-01-28</b>，早 3 天且不报错。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 截断到日_抹掉时间(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                DateTime value = db.From<SmokeDateArithRow>("a").Where(x => x.Id == 3)
                    .Select(x => Sql.Func.DateTrunc(DateUnit.Day, x.Dt)).Single();

                Assert.Equal(new DateTime(2024, 1, 31, 0, 0, 0, DateTimeKind.Unspecified), value);
            });
        }

        /// <summary>
        /// <b><c>Now()</c> 是「服务器本地墙钟」且 Kind 为 Unspecified</b>。
        /// <para>
        /// PG 旧实现用 <c>NOW()</c>（timestamptz），读回被 Npgsql 换成 <b>UTC 墙上时间</b>
        /// 且 <c>Kind=Utc</c> —— 服务器时区一旦不是 UTC，它就和另外四家整体偏移。
        /// <c>LOCALTIMESTAMP</c> 才是无时区的会话本地时间。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 当前时间_是本地墙钟且Kind为Unspecified(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                DateTime now = db.From<SmokeDateArithRow>("a").Where(x => x.Id == 1)
                    .Select(x => Sql.Func.Now()).Single();

                Assert.Equal(DateTimeKind.Unspecified, now.Kind);
                Assert.True(Math.Abs((now - DateTime.Now).TotalMinutes) < 10,
                    engine + " 的 Now() 与本地时间相差过大：" + now.ToString("O"));
            });
        }

        /// <summary>
        /// <b><c>Now()</c> 带亚秒精度</b>（不是「秒级时间戳」）。
        /// <para>
        /// <b>为什么要用「多取几次、至少一次毫秒非零」这种写法</b>：单次取到的毫秒本来就可能正好是 0，
        /// 断言「毫秒 ≠ 0」会偶发假红。取 10 次全为 0 的概率是 (1/1000)^10 ≈ 0，因此这条既稳定、
        /// 又能真正钉住精度。
        /// </para>
        /// <para>
        /// <b>它守的是什么</b>：Oracle 的 <c>SYSDATE</c> 是 <c>DATE</c>（只有秒），
        /// 旧实现用它 ⇒ 五家里唯一一个「Now() 永远 .000」的方言；现在改用 <c>LOCALTIMESTAMP</c>。
        /// 若有人把实现退回 <c>SYSDATE</c>（或某家换成秒级函数），这条会立刻红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 当前时间_带亚秒精度(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                bool sawSubSecond = false;

                for (int i = 0; i < 10 && !sawSubSecond; i++)
                {
                    DateTime now = db.From<SmokeDateArithRow>("a").Where(x => x.Id == 1)
                        .Select(x => Sql.Func.Now()).Single();

                    sawSubSecond = now.Millisecond != 0;
                }

                Assert.True(sawSubSecond, engine + " 的 Now() 连取 10 次毫秒都是 0 —— 说明只到秒。");
            });
        }

        /// <summary>
        /// <b><c>UtcNow()</c> 是 UTC 墙钟</b>（与 <c>DateTime.UtcNow</c> 相差在 10 分钟内）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 当前UTC时间_是UTC墙钟(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                DateTime utc = db.From<SmokeDateArithRow>("a").Where(x => x.Id == 1)
                    .Select(x => Sql.Func.UtcNow()).Single();

                Assert.Equal(DateTimeKind.Unspecified, utc.Kind);
                Assert.True(Math.Abs((utc - DateTime.UtcNow).TotalMinutes) < 10,
                    engine + " 的 UtcNow() 与 UTC 相差过大：" + utc.ToString("O"));
            });
        }

        /// <summary>
        /// <b><c>Kind=Utc</c> 的 <c>DateTime</c> 参数不再炸，且按「墙上时间」比较</b>。
        /// <para>
        /// 这是最常见的写法：<c>Where(x =&gt; x.CreatedAt &gt;= DateTime.UtcNow.AddDays(-7))</c>。
        /// Npgsql 会拒收 Kind=Utc 写 <c>timestamp without time zone</c>
        /// （<c>ArgumentException: Cannot write DateTime with Kind=UTC …</c>），另外四家却正常 ——
        /// 修法是在参数绑定前把 Kind 抹成 Unspecified（只换标记、不动刻度）。
        /// 这条用「相等」直接证明刻度没被动过：库里存的是 2024-01-15 00:00:00，
        /// 参数也用 2024-01-15 00:00:00，只是标成 Utc。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Utc标记的时间参数_按墙上时间比较(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                DateTime probe = DateTime.SpecifyKind(SpanA, DateTimeKind.Utc);

                Assert.Equal(1L, db.From<SmokeDateArithRow>("a").Where(x => x.Dt == probe).Count());
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static int Diff(WaahDBLContext db, ElapsedUnit unit, int id, bool reverse = false)
        {
            if (reverse)
            {
                return db.From<SmokeDateArithRow>("a").Where(x => x.Id == id)
                    .Select(x => Sql.Func.DateDiff(unit, x.Dt2, x.Dt)).Single();
            }

            return db.From<SmokeDateArithRow>("a").Where(x => x.Id == id)
                .Select(x => Sql.Func.DateDiff(unit, x.Dt, x.Dt2)).Single();
        }

        private static DateTime Add(WaahDBLContext db, int amount, DateUnit unit, int id)
        {
            return db.From<SmokeDateArithRow>("a").Where(x => x.Id == id)
                .Select(x => Sql.Func.DateAdd(x.Dt, amount, unit)).Single();
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [dt] datetime2(3) NOT NULL, [dt2] datetime2(3) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `dt` datetime(3) NOT NULL, `dt2` datetime(3) NOT NULL)";

                case DbEngine.Oracle:
                    // 刻意用 TIMESTAMP(3) 而不是 DATE：DATE 相减是 NUMBER（旧实现恰好能跑），
                    // 只有 TIMESTAMP 才会暴露「INTERVAL 不能乘数字」。
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"dt\" TIMESTAMP(3) NOT NULL, \"dt2\" TIMESTAMP(3) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"dt\" TEXT NOT NULL, \"dt2\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"dt\" timestamp(3) NOT NULL, \"dt2\" timestamp(3) NOT NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; "
                            + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`");
                        break;

                    default:
                        db.Ado.ExecuteSql(engine == DbEngine.Sqlite
                            ? "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\""
                            : "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                        break;
                }
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定。
            }
        }
    }
}
