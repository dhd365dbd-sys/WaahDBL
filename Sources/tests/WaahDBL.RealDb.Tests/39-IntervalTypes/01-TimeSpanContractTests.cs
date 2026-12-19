using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.IntervalTypes
{
    /// <summary>
    /// <b>时长（duration）</b>用例的载体表：<c>waahdbltest.smoke_span</c>。
    /// <para>
    /// 列按「C# <c>TimeSpan</c> 的理念」选型 —— <b>它是一段时长，不是一天之内的时刻</b>：
    /// 必须能表达「36 小时」「-1 小时 30 分」。因此：
    /// SQL Server 用 <c>bigint</c>（ticks）而不是 <c>time</c>（后者只能是 00:00–23:59），
    /// Oracle 用 <c>INTERVAL DAY TO SECOND</c>，PG 用 <c>interval</c>，
    /// MySQL 用 <c>time(6)</c>（它的 time 支持 ±838 小时），SQLite 用 <c>INTEGER</c>（ticks）。
    /// </para>
    /// </summary>
    [Table("smoke_span", Schema = RealDbTargets.TestSchema)]
    public class SmokeSpanRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测时长列。</summary>
        [Column(Name = "dur")]
        public TimeSpan Dur { get; set; }
    }

    /// <summary>
    /// <b>可空版本</b>（同一张 <c>smoke_span</c>）：<c>NULL</c> 必须原样往返，
    /// 且不能把「第一行全 NULL」的多行插入搞坏（Oracle 的多行插入是两条 <c>SELECT … FROM dual</c>
    /// 的 <c>UNION ALL</c>，NULL 那一行若无类型就会 <c>ORA-01790</c>）。
    /// </summary>
    [Table("smoke_span", Schema = RealDbTargets.TestSchema)]
    public class SmokeSpanNullRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>可空时长列。</summary>
        [Column(Name = "dur")]
        public TimeSpan? Dur { get; set; }
    }

    /// <summary>
    /// <b><c>TimeSpan</c> 必须以「时长」语义往返（D180 契约测试，先写用例）</b>。
    /// <para>
    /// 这一组是<b>目标契约</b>，不是现状：现在跑必然红 —— 第一个拦路虎就是类型白名单，
    /// <c>EntityMapper</c> 会直接抛「TimeSpan 不在类型白名单内」。
    /// 用例刻意覆盖四种「时刻实现会错、时长实现才对」的形态：
    /// </para>
    /// <list type="number">
    /// <item>1 小时级（普通值）；</item>
    /// <item><b>36 小时</b>：SQL Server 的 <c>time</c> 只能 00:00–23:59，用它会直接失败 ——
    /// 这条就是用来把「时长 / 时刻」的选型钉死的；</item>
    /// <item><b>负时长</b>（-1h30m）：<c>time</c> 表达不了负数，MySQL / PG 的时长类型可以；</item>
    /// <item><b>零值</b>：最容易被「空值 / 默认值」逻辑吃掉的一格。</item>
    /// </list>
    /// </summary>
    public class TimeSpanContractTests
    {
        private const string TableName = "smoke_span";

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

        private static void RoundTrip(DbEngine engine, TimeSpan value, string label)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeSpanRow>().Values(new List<SmokeSpanRow>
                {
                    new SmokeSpanRow { Id = 1, Dur = value }
                }).Execute();

                // 读回必须是 DateTime 以外的**真正的 TimeSpan**（不是 string / 不是秒数）。
                TimeSpan read = db.From<SmokeSpanRow>().Where(x => x.Id == 1).Select(x => x.Dur).Single();

                Assert.Equal(value, read);
                Assert.Equal(value.Ticks, read.Ticks);
            });
        }

        /// <summary>1 小时级时长（1:02:03.456）往返。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时长_小时级往返(DbEngine engine)
        {
            RoundTrip(engine, new TimeSpan(1, 2, 3, 456), "1:02:03.456");
        }

        /// <summary>
        /// <b>跨天时长（36 小时）往返</b> —— 时刻语义在这里必然失败（SQL Server 的 time 上限 23:59:59）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时长_跨天36小时往返(DbEngine engine)
        {
            RoundTrip(engine, TimeSpan.FromHours(36) + TimeSpan.FromMinutes(15), "36:15:00");
        }

        /// <summary><b>负时长（-1:30:00）往返</b> —— 时刻语义同样表达不了。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时长_负值往返(DbEngine engine)
        {
            RoundTrip(engine, TimeSpan.FromMinutes(-90), "-1:30:00");
        }

        /// <summary><b>零时长</b>往返（别被默认值 / NULL 逻辑吃掉）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时长_零值往返(DbEngine engine)
        {
            RoundTrip(engine, TimeSpan.Zero, "0");
        }

        /// <summary>
        /// <b>空值往返</b>：先插一条全 NULL 的行、再插一条有值的行 —— 这个顺序是刻意的，
        /// 它正是 Oracle <c>UNION ALL</c> 多行插入里「无类型 NULL 与强类型参数凑不成同一列」的触发条件。
        /// <para>
        /// 这条守的是「<c>TimeSpan</c> 的 NULL 必须按方言载体声明类型」：在非 ticks 载体的方言上，
        /// 它此前会带着 <c>DbType.Int64</c> 出去（那是 ticks 形态的中立声明），
        /// 对 <c>INTERVAL</c>/<c>interval</c>/<c>time</c> 列都是错类型。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时长_空值往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeSpanNullRow>().Values(new List<SmokeSpanNullRow>
                {
                    new SmokeSpanNullRow { Id = 1, Dur = null },
                    new SmokeSpanNullRow { Id = 2, Dur = TimeSpan.FromHours(36) + TimeSpan.FromMinutes(15) }
                }).Execute();

                List<SmokeSpanNullRow> rows = db.From<SmokeSpanNullRow>()
                    .Select(x => x)
                    .OrderBy<SmokeSpanNullRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Null(rows[0].Dur);
                Assert.Equal(TimeSpan.FromHours(36) + TimeSpan.FromMinutes(15), rows[1].Dur);

                // 谓词侧的 NULL 判定同样要能跑（类型对不上时这里也会炸）。
                Assert.Equal(1L, db.From<SmokeSpanNullRow>().Where(x => x.Dur == null).Count());
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                // ★ 时长列一律**可空**：空值往返（null 的声明类型必须按方言载体给）也是契约的一部分，
                //   列建成 NOT NULL 就测不到那一半（真库会先在插入阶段拦下来）。
                case DbEngine.SqlServer:
                    // ★ 不用 time：它只能是 00:00–23:59，装不下「时长」。
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [dur] bigint NULL)";

                case DbEngine.MySql:
                    // MySQL 的 time 支持 ±838 小时 ⇒ 能表达跨天时长（但表达不了「月」）。
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `dur` time(6) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"dur\" INTERVAL DAY(4) TO SECOND(6) NULL)";

                case DbEngine.Sqlite:
                    // SQLite 无时长类型：按 ticks 存 INTEGER（精确且可排序）。
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"dur\" INTEGER NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"dur\" interval NULL)";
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
