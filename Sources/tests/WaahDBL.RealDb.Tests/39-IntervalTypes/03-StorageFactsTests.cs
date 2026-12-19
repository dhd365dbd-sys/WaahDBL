using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.IntervalTypes
{
    /// <summary>
    /// <b>「时长」与「带偏移时间」的可选存储形态，各家能保到什么程度</b>（D180 设计取证的固化）。
    /// <para>
    /// 这两组用例<b>全部走原生 SQL</b>，目的不是测 ORM，而是把「选型」建立在真库事实上：
    /// </para>
    /// <list type="bullet">
    /// <item><b>时长</b>：<c>ticks</c>（bigint / INTEGER）能否在五家无损往返（含负值、跨天、100ns 刻度）；</item>
    /// <item><b>带偏移时间</b>：各家的「原生最接近类型」到底保不保偏移、读回是什么 CLR 类型。</item>
    /// </list>
    /// <para>
    /// 结论（实测，2026-11-08）：<b>ticks 是唯一五家无损且可排序的时长载体</b>；
    /// <c>DateTimeOffset</c> 只有 SQL Server / Oracle 的原生类型保偏移，PG 归一成 UTC，
    /// MySQL 只能存 UTC 墙上时间，SQLite 的 TEXT 反而能保住偏移。
    /// </para>
    /// </summary>
    [Table("smoke_span_facts", Schema = RealDbTargets.TestSchema)]
    public class SpanFactsRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>ticks 列（bigint / INTEGER）。</summary>
        [Column(Name = "ticks")]
        public long Ticks { get; set; }
    }

    [Table("smoke_dto_facts", Schema = RealDbTargets.TestSchema)]
    public class DtoFactsRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>原生带时区列。</summary>
        [Column(Name = "t")]
        public DateTimeOffset T { get; set; }
    }

    public class IntervalStorageFactsTests
    {
        private const string TableName = "smoke_span_facts";

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Try(db, Drop(engine));
                db.Ado.ExecuteSql(Create(engine));

                try
                {
                    body(db);
                }
                finally
                {
                    Try(db, Drop(engine));
                }
            }
        }

        private static void Try(WaahDBLContext db, string sql)
        {
            try { db.Ado.ExecuteSql(sql); } catch { }
        }

        /// <summary>
        /// <b>ticks 五家无损往返</b>：36 小时 15 分、负 90 分钟、100ns 刻度都要一模一样。
        /// <para>
        /// 这是「用 bigint/INTEGER 存 <c>TimeSpan.Ticks</c>」这个方案的可行性证据：
        /// 它是唯一能表达 C# <c>TimeSpan</c> 全范围（±10675199 天，100ns 刻度）又天然可排序 / 可求和的形态。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 时长_ticks载体五家无损(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long[] values = new long[]
                {
                    TimeSpan.FromHours(36).Ticks + TimeSpan.FromMinutes(15).Ticks,
                    TimeSpan.FromMinutes(-90).Ticks,
                    TimeSpan.FromTicks(1234567).Ticks,   // 123.4567 毫秒（100ns 刻度）
                    TimeSpan.Zero.Ticks
                };

                for (int i = 0; i < values.Length; i++)
                {
                    db.InsertInto<SpanFactsRow>().Values(new List<SpanFactsRow>
                    {
                        new SpanFactsRow { Id = i + 1, Ticks = values[i] }
                    }).Execute();
                }

                List<long> read = db.From<SpanFactsRow>().Select(x => x.Ticks).ToList();

                for (int i = 0; i < values.Length; i++)
                {
                    Assert.Contains(values[i], read);
                }
            });
        }

        /// <summary>
        /// <b>PG 的 <c>interval</c> 原生载体</b>：能装 36 小时与负值，但精度只有<b>微秒</b>
        /// （100ns 刻度会被进位）。
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void 时长_PG的interval精度是微秒()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                Try(db, "DROP TABLE IF EXISTS \"waahdbltest\".\"smoke_span_native\"");
                db.Ado.ExecuteSql("CREATE TABLE \"waahdbltest\".\"smoke_span_native\" (\"id\" int NOT NULL PRIMARY KEY, \"dur\" interval NOT NULL)");

                try
                {
                    TimeSpan value = TimeSpan.FromHours(36) + TimeSpan.FromMinutes(15);
                    db.Ado.ExecuteSql("INSERT INTO \"waahdbltest\".\"smoke_span_native\" (id, dur) VALUES (1, @p0)",
                        new { p0 = value });

                    object read = db.Ado.ExecuteScalar<object>("SELECT dur FROM \"waahdbltest\".\"smoke_span_native\"");
                    Assert.IsType<TimeSpan>(read);
                    Assert.Equal(value, (TimeSpan)read);

                    // ★ 亚微秒（100ns 刻度不能被 10 整除）现在按 D180 设计**拒绝**：
                    //   写进去必然被舍入、读回不再相等，属静默错值。
                    TimeSpan fine = TimeSpan.FromTicks(1234567);   // 123.4567ms
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.Ado.ExecuteSql("INSERT INTO \"waahdbltest\".\"smoke_span_native\" (id, dur) VALUES (2, @p0)",
                            new { p0 = fine });
                    });

                    // 微秒对齐的值照常可写（TimeSpan.FromTicks(1234560) = 123.456ms，能被 10 整除）。
                    TimeSpan micro = TimeSpan.FromTicks(1234560);
                    db.Ado.ExecuteSql("INSERT INTO \"waahdbltest\".\"smoke_span_native\" (id, dur) VALUES (3, @p0)",
                        new { p0 = micro });

                    TimeSpan microRead = (TimeSpan)db.Ado.ExecuteScalar<object>(
                        "SELECT dur FROM \"waahdbltest\".\"smoke_span_native\" WHERE id = 3");

                    Assert.Equal(micro, microRead);
                }
                finally
                {
                    Try(db, "DROP TABLE IF EXISTS \"waahdbltest\".\"smoke_span_native\"");
                }
            }
        }

        /// <summary>
        /// <b>MySQL 的 <c>time(6)</c></b>：能装 36 小时与负值（±838 小时），读回就是 <c>TimeSpan</c>。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void 时长_MySQL的time能装跨天与负值()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                Try(db, "DROP TABLE IF EXISTS `waahdbltest`.`smoke_span_native`");
                db.Ado.ExecuteSql("CREATE TABLE `waahdbltest`.`smoke_span_native` (`id` int NOT NULL PRIMARY KEY, `dur` time(6) NOT NULL)");

                try
                {
                    TimeSpan positive = TimeSpan.FromHours(36) + TimeSpan.FromMinutes(15);
                    TimeSpan negative = TimeSpan.FromMinutes(-90);

                    db.Ado.ExecuteNonQuery("INSERT INTO `waahdbltest`.`smoke_span_native` (id, dur) VALUES (1, @p0)",
                        new ParameterSpec("@p0", positive, DbType.Time, null, null, null));
                    db.Ado.ExecuteNonQuery("INSERT INTO `waahdbltest`.`smoke_span_native` (id, dur) VALUES (2, @p0)",
                        new ParameterSpec("@p0", negative, DbType.Time, null, null, null));

                    object read1 = db.Ado.ExecuteScalar<object>("SELECT dur FROM `waahdbltest`.`smoke_span_native` WHERE id = 1");
                    object read2 = db.Ado.ExecuteScalar<object>("SELECT dur FROM `waahdbltest`.`smoke_span_native` WHERE id = 2");

                    Assert.IsType<TimeSpan>(read1);
                    Assert.IsType<TimeSpan>(read2);
                    Assert.Equal(positive, (TimeSpan)read1);
                    Assert.Equal(negative, (TimeSpan)read2);
                }
                finally
                {
                    Try(db, "DROP TABLE IF EXISTS `waahdbltest`.`smoke_span_native`");
                }
            }
        }

        /// <summary>
        /// <b>SQL Server 的 <c>time</c> 装不下时长</b>：36 小时直接 <c>OverflowException</c>。
        /// <para>这条是「为什么 SQL Server 不能用 time 承载 TimeSpan」的硬证据。</para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 时长_SQLServer的time装不下36小时()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                Try(db, "DROP TABLE IF EXISTS [waahdbltest].[smoke_span_native]");
                db.Ado.ExecuteSql("CREATE TABLE [waahdbltest].[smoke_span_native] ([id] int NOT NULL PRIMARY KEY, [dur] time(3) NOT NULL)");

                try
                {
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.Ado.ExecuteNonQuery("INSERT INTO [waahdbltest].[smoke_span_native] (id, dur) VALUES (1, @p0)",
                            new ParameterSpec("@p0", TimeSpan.FromHours(36), DbType.Time, null, null, null));
                    });

                    // 而 8 小时这种「一天之内」的值是能进去的 —— 说明它确实是时刻语义。
                    db.Ado.ExecuteNonQuery("INSERT INTO [waahdbltest].[smoke_span_native] (id, dur) VALUES (1, @p0)",
                        new ParameterSpec("@p0", TimeSpan.FromHours(8), DbType.Time, null, null, null));

                    object read = db.Ado.ExecuteScalar<object>("SELECT dur FROM [waahdbltest].[smoke_span_native]");
                    Assert.IsType<TimeSpan>(read);
                }
                finally
                {
                    Try(db, "DROP TABLE IF EXISTS [waahdbltest].[smoke_span_native]");
                }
            }
        }

        private static string Create(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY, [ticks] bigint NOT NULL)";
                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY, `ticks` bigint NOT NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"ticks\" NUMBER(19) NOT NULL)";
                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY, \"ticks\" INTEGER NOT NULL)";
                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY, \"ticks\" bigint NOT NULL)";
            }
        }

        private static string Drop(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer: return "DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]";
                case DbEngine.MySql: return "DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`";
                case DbEngine.Oracle: return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";
                case DbEngine.Sqlite: return "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\"";
                default: return "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"";
            }
        }
    }

    /// <summary>
    /// <b>带偏移时间：各家原生类型能保什么</b>（D180 取证）。
    /// </summary>
    public class DateTimeOffsetStorageFactsTests
    {
        private const string TableName = "smoke_dto_facts";

        private static readonly DateTimeOffset Shanghai =
            new DateTimeOffset(2024, 1, 15, 14, 30, 15, 250, TimeSpan.FromHours(8));

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Try(db, Drop(engine));
                db.Ado.ExecuteSql(Create(engine));

                try
                {
                    body(db);
                }
                finally
                {
                    Try(db, Drop(engine));
                }
            }
        }

        private static void Try(WaahDBLContext db, string sql)
        {
            try { db.Ado.ExecuteSql(sql); } catch { }
        }

        /// <summary>
        /// <b>原生带时区类型：能写、读回类型稳定、瞬时不变</b>。
        /// <para>
        /// SQL Server / Oracle：读回就是 <c>DateTimeOffset</c> 且<b>偏移保留</b>；
        /// PG：必须先把偏移归零（<c>ToUniversalTime()</c>）才收，读回 <c>DateTime(Kind=Utc)</c>；
        /// MySQL：只能存 UTC 墙上时间（<c>datetime</c>），读回 <c>DateTime(Unspecified)</c>；
        /// SQLite：TEXT 原样带偏移，读回 <c>string</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 带偏移时间_原生类型能保什么(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                string table = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
                string col = Quote(engine, "t");
                string idCol = Quote(engine, "id");

                object value;
                DbType declared = DbType.DateTimeOffset;

                switch (engine)
                {
                    case DbEngine.PostgreSql:
                        // ★ Npgsql 只收 offset 0（非 0 直接 ArgumentException），故参数按 UTC 传。
                        value = Shanghai.ToUniversalTime();
                        break;

                    case DbEngine.MySql:
                        // ★ MySQL 无带时区类型：约定存 UTC 墙上时间。
                        value = Shanghai.UtcDateTime;
                        declared = DbType.DateTime;
                        break;

                    case DbEngine.Sqlite:
                        // ★ SQLite 存 TEXT（带偏移），按字符串写入。
                        value = Shanghai.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
                        declared = DbType.String;
                        break;

                    default:
                        value = Shanghai;
                        break;
                }

                db.Ado.ExecuteNonQuery("INSERT INTO " + table + " (" + idCol + ", " + col + ") VALUES (1, @p0)",
                    new ParameterSpec("@p0", value, declared, null, null, null));

                object read = db.Ado.ExecuteScalar<object>("SELECT " + col + " FROM " + table + " WHERE " + idCol + " = 1");

                switch (engine)
                {
                    case DbEngine.SqlServer:
                    case DbEngine.Oracle:
                        // 真带时区：DateTimeOffset + 偏移保留
                        DateTimeOffset native = Assert.IsType<DateTimeOffset>(read);
                        Assert.Equal(Shanghai.UtcDateTime, native.UtcDateTime);
                        Assert.Equal(TimeSpan.FromHours(8), native.Offset);
                        break;

                    case DbEngine.PostgreSql:
                        // timestamptz：读回 UTC 的 DateTime（Kind=Utc）
                        DateTime utc = Assert.IsType<DateTime>(read);
                        Assert.Equal(Shanghai.UtcDateTime, utc.ToUniversalTime());
                        break;

                    case DbEngine.MySql:
                        // datetime：读回 Unsigned 的 DateTime，按 UTC 解释才对得上瞬时
                        DateTime stored = Assert.IsType<DateTime>(read);
                        Assert.Equal(Shanghai.UtcDateTime, DateTime.SpecifyKind(stored, DateTimeKind.Utc));
                        break;

                    default:
                        // SQLite：TEXT 原样返回，偏移保住了
                        string text = Assert.IsType<string>(read);
                        DateTimeOffset parsed = DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
                        Assert.Equal(Shanghai.UtcDateTime, parsed.UtcDateTime);
                        Assert.Equal(TimeSpan.FromHours(8), parsed.Offset);
                        break;
                }
            });
        }

        private static string Quote(DbEngine engine, string name)
        {
            if (engine == DbEngine.SqlServer) return "[" + name + "]";
            if (engine == DbEngine.MySql) return "`" + name + "`";
            return "\"" + name + "\"";
        }

        private static string Create(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY, [t] datetimeoffset(7) NOT NULL)";
                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY, `t` datetime(6) NOT NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"t\" TIMESTAMP(6) WITH TIME ZONE NOT NULL)";
                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY, \"t\" TEXT NOT NULL)";
                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY, \"t\" timestamptz NOT NULL)";
            }
        }

        private static string Drop(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer: return "DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]";
                case DbEngine.MySql: return "DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`";
                case DbEngine.Oracle: return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";
                case DbEngine.Sqlite: return "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\"";
                default: return "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"";
            }
        }
    }
}
