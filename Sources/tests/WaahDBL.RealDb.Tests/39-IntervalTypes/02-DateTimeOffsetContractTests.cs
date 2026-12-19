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
    /// <b>带时区时间戳</b>用例的载体表：<c>waahdbltest.smoke_dto</c>（Oracle / SQLite 折叠成
    /// <c>waahdbltest_smoke_dto</c>）。
    /// <para>
    /// 列类型按各家「最接近 DateTimeOffset 的类型」选：SQL Server <c>datetimeoffset(7)</c>、
    /// PG <c>timestamptz</c>、Oracle <c>TIMESTAMP(6) WITH TIME ZONE</c>、
    /// MySQL <c>datetime(6)</c>（<b>没有</b>带时区类型，只能存 UTC 墙上时间）、SQLite <c>TEXT</c>。
    /// </para>
    /// </summary>
    [Table("smoke_dto", Schema = RealDbTargets.TestSchema)]
    public class SmokeDtoRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测列。</summary>
        [Column(Name = "t")]
        public DateTimeOffset T { get; set; }
    }

    /// <summary>
    /// <b><c>DateTimeOffset</c> 的往返契约（D180 契约测试，先写用例）</b>。
    /// <para>
    /// 现在跑必然红：<c>EntityMapper</c> 会先抛「DateTimeOffset 不在类型白名单内」。
    /// 这一组定义的是「做到之后应当成立什么」，其中刻意区分了两件事：
    /// </para>
    /// <list type="bullet">
    /// <item><b>瞬时（instant）必须相等</b> —— <c>DateTimeOffset.Equals</c> 本来就是按 UTC 瞬时比的，
    /// 所以「同一时刻、不同偏移」应当判定相等；</item>
    /// <item><b>偏移（offset）能否保留是另一件事</b> —— 只有真带时区的类型（SQL Server / Oracle）
    /// 能保；PG 会归一成 UTC，MySQL 只能存 UTC 墙上时间，SQLite 的 TEXT 反而能带上偏移。
    /// 用例按方言能力断言，避免把「存储限制」当成「库的 bug」。</item>
    /// </list>
    /// </summary>
    public class DateTimeOffsetContractTests
    {
        private const string TableName = "smoke_dto";

        private static readonly DateTimeOffset Shanghai =
            new DateTimeOffset(2024, 1, 15, 14, 30, 15, 250, TimeSpan.FromHours(8));

        private static readonly DateTimeOffset NewYork =
            new DateTimeOffset(2024, 1, 15, 1, 30, 15, 250, TimeSpan.FromHours(-5));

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

        private static void RoundTripInstant(DbEngine engine, DateTimeOffset value)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeDtoRow>().Values(new List<SmokeDtoRow>
                {
                    new SmokeDtoRow { Id = 1, T = value }
                }).Execute();

                DateTimeOffset read = db.From<SmokeDtoRow>().Where(x => x.Id == 1).Select(x => x.T).Single();

                // 瞬时相等（DateTimeOffset.Equals 比的是 UtcDateTime）
                Assert.Equal(value, read);
                Assert.Equal(value.UtcDateTime, read.UtcDateTime);
            });
        }

        /// <summary><b>+08:00 往返</b>：瞬时不变（C# 的 <c>DateTimeOffset</c> 语义）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 带偏移时间_东八区往返(DbEngine engine)
        {
            RoundTripInstant(engine, Shanghai);
        }

        /// <summary><b>-05:00 往返</b>：负偏移同样按瞬时比较（不是按墙上时间）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 带偏移时间_西五区往返(DbEngine engine)
        {
            RoundTripInstant(engine, NewYork);
        }

        /// <summary>
        /// <b>偏移是否保留</b>：只有 SQL Server / Oracle 的原生带时区类型能保留；
        /// PG（timestamptz）、MySQL（datetime）、SQLite（UTC 文本）都归一成 0 ——
        /// 前两者是存储层没有位置放偏移，SQLite 是**刻意**归一（文本比较是字符串语义，
        /// 同一瞬时写成不同偏移就会查不到，见 `带偏移时间_跨偏移相等查询`）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 带偏移时间_偏移保留能力(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeDtoRow>().Values(new List<SmokeDtoRow>
                {
                    new SmokeDtoRow { Id = 1, T = Shanghai }
                }).Execute();

                DateTimeOffset read = db.From<SmokeDtoRow>().Where(x => x.Id == 1).Select(x => x.T).Single();

                bool keepsOffset = engine == DbEngine.SqlServer
                    || engine == DbEngine.Oracle;

                if (keepsOffset)
                {
                    Assert.Equal(TimeSpan.FromHours(8), read.Offset);
                }
                else
                {
                    Assert.Equal(TimeSpan.Zero, read.Offset);
                }
            });
        }

        /// <summary>
        /// <b>跨偏移的相等查询</b>：库里存的是 +08:00 的 14:30，用「同一瞬时的 -05:00 表示」去查必须命中。
        /// <para>
        /// 这条守的是「按瞬时比较」而不是「按墙上时间比较」—— 存储层归一成 UTC 的方言（PG / MySQL）
        /// 若参数不归一化，会静默查不到。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 带偏移时间_跨偏移相等查询(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeDtoRow>().Values(new List<SmokeDtoRow>
                {
                    new SmokeDtoRow { Id = 1, T = Shanghai }
                }).Execute();

                // 同一瞬时、不同偏移（+08 的 14:30 == -05 的 01:30）
                DateTimeOffset sameInstant = Shanghai.ToOffset(TimeSpan.FromHours(-5));

                Assert.Equal(1L, db.From<SmokeDtoRow>().Where(x => x.T == sameInstant).Count());
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [t] datetimeoffset(7) NOT NULL)";

                case DbEngine.MySql:
                    // MySQL 没有带时区的时间类型：约定存 UTC 墙上时间。
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `t` datetime(6) NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"t\" TIMESTAMP(6) WITH TIME ZONE NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"t\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"t\" timestamptz NOT NULL)";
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
            }
        }
    }
}
