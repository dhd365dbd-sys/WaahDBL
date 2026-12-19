using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkTimeTypes
{
    /// <summary>
    /// 批量时间类型载体：<c>waahdbltest.smoke_bulktime</c>。
    /// <para>
    /// 列类型按 D180 的载体约定：SS <c>bigint</c> + <c>datetimeoffset</c>、PG <c>interval</c> + <c>timestamptz</c>、
    /// MySQL <c>time(6)</c> + <c>datetime(6)</c>、Oracle <c>INTERVAL DAY TO SECOND</c> + <c>TIMESTAMP WITH TIME ZONE</c>、
    /// SQLite <c>INTEGER</c>（ticks）+ <c>TEXT</c>。
    /// </para>
    /// </summary>
    [Table("smoke_bulktime", Schema = RealDbTargets.TestSchema)]
    public class SmokeBulkTimeRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>时长列（可负、可跨天）。</summary>
        [Column(Name = "dur")]
        public TimeSpan Dur { get; set; }

        /// <summary>带偏移时间列。</summary>
        [Column(Name = "at")]
        public DateTimeOffset At { get; set; }
    }

    /// <summary>
    /// <b>原生批量通道的时间类型</b>（D187）。
    /// <para>
    /// 修复前真库实测（2026-11-09）：
    /// </para>
    /// <list type="bullet">
    /// <item>SQL Server：<c>SqlBulkCopy</c> 报「无法将类型为 TimeSpan 的给定值转换为类型 bigint」——
    /// DataTable 列类型取自属性类型（<c>TimeSpan</c>），而列的载体是 <c>bigint</c>；</item>
    /// <item>PostgreSQL：<c>COPY</c> 报「批量插入通道不支持的列类型 System.TimeSpan」—— 类型表缺 interval / timestamptz；</item>
    /// <item>Oracle：数组绑定报同一条「不支持的列类型」—— <c>ResolveOracleDbType</c> 缺 IntervalDS / TimeStampTZ；</item>
    /// <item>MySQL：<c>MySqlBulkCopy</c> 实测本来就支持（<c>time(6)</c> / <c>datetime(6)</c>），无需改动；</item>
    /// <item>SQLite：没有原生通道，<c>BulkStrategy.Auto</c> 降级为多行 VALUES —— 本来就对。</item>
    /// </list>
    /// <para>
    /// 本组用例因此同时锁两件事：<b>四条原生通道都能写进去</b>、<b>写进去的值与单行通道逐位一致</b>
    /// （含负时长、毫秒、非 UTC 偏移）。
    /// </para>
    /// </summary>
    public class BulkTemporalTests
    {
        private const string TableName = "smoke_bulktime";

        private static List<SmokeBulkTimeRow> Rows()
        {
            return new List<SmokeBulkTimeRow>
            {
                new SmokeBulkTimeRow
                {
                    Id = 1,
                    Dur = new TimeSpan(1, 2, 3, 4, 500),
                    At = new DateTimeOffset(2024, 3, 1, 10, 20, 30, 400, TimeSpan.FromHours(8))
                },
                new SmokeBulkTimeRow
                {
                    Id = 2,
                    Dur = TimeSpan.FromHours(-36),
                    At = new DateTimeOffset(2024, 3, 1, 2, 20, 30, 400, TimeSpan.Zero)
                }
            };
        }

        /// <summary>
        /// <b>原生批量通道能写时长与带偏移时间</b>（SQLite 走多行 VALUES 降级）。
        /// <para>
        /// 用 <c>Auto</c> 策略：四家走原生通道、SQLite 自动降级。若是「没有原生通道」而非
        /// 「通道写不进去」，Auto 不会把真实失败吞掉（零数据写入前的握手期失败才降级）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量通道_时长与带偏移时间_往返一致(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeBulkTimeRow> expected = Rows();

                BulkResult result = db.InsertInto<SmokeBulkTimeRow>()
                    .Values(expected)
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                BulkPath expectedPath = engine == DbEngine.Sqlite
                    ? BulkPath.MultiRowValues
                    : BulkPath.NativeBulk;

                Assert.True(result.PathUsed == expectedPath,
                    RealDbTargets.DisplayName(engine) + "：期望走 " + expectedPath + "，实际 " + result.PathUsed
                    + "（降级原因：" + (result.FallbackReason ?? "无") + "）。");
                Assert.Equal(expected.Count, result.AffectedRows);

                List<SmokeBulkTimeRow> actual = db.From<SmokeBulkTimeRow>()
                    .Select(x => x)
                    .OrderBy<SmokeBulkTimeRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(2, actual.Count);

                for (int i = 0; i < expected.Count; i++)
                {
                    Assert.True(expected[i].Dur == actual[i].Dur,
                        RealDbTargets.DisplayName(engine) + "：第 " + expected[i].Id + " 行的时长期望 "
                        + expected[i].Dur + "，实际 " + actual[i].Dur + "。");

                    // 带偏移时间按「瞬时」比：PG / MySQL 只存 UTC，SS / Oracle 保偏移。
                    Assert.True(expected[i].At.ToUniversalTime() == actual[i].At.ToUniversalTime(),
                        RealDbTargets.DisplayName(engine) + "：第 " + expected[i].Id + " 行的瞬时期望 "
                        + expected[i].At.ToUniversalTime().ToString("O") + "，实际 "
                        + actual[i].At.ToUniversalTime().ToString("O") + "。");

                    if (engine == DbEngine.SqlServer || engine == DbEngine.Oracle)
                    {
                        Assert.True(expected[i].At.Offset == actual[i].At.Offset,
                            RealDbTargets.DisplayName(engine) + "：第 " + expected[i].Id + " 行的偏移期望 "
                            + expected[i].At.Offset + "，实际 " + actual[i].At.Offset + "（该方言的载体应保留偏移）。");
                    }
                }
            });
        }

        /// <summary>
        /// <b>与单行通道逐值相同</b>：同一批数据先单行写、再清空、再批量写，两次读回必须一致。
        /// <para>
        /// 这条是 D178 的老教训：批量通道有自己的一套类型映射，与渲染层分叉时
        /// 「不报错、只是值不对」。只断言「能写进去」不够，必须逐值对拍。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量通道_与单行通道逐值相同(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeBulkTimeRow> rows = Rows();

                db.InsertInto<SmokeBulkTimeRow>().Values(rows).Execute();
                string bySingle = Fingerprint(Read(db));
                db.Ado.ExecuteSql("DELETE FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));

                db.InsertInto<SmokeBulkTimeRow>()
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });
                string byBulk = Fingerprint(Read(db));

                Assert.Equal(bySingle, byBulk);
            });
        }

        private static List<SmokeBulkTimeRow> Read(WaahDBLContext db)
        {
            return db.From<SmokeBulkTimeRow>()
                .Select(x => x)
                .OrderBy<SmokeBulkTimeRow>(x => new object[] { x.Id })
                .ToList();
        }

        private static string Fingerprint(List<SmokeBulkTimeRow> rows)
        {
            return string.Join(";", rows.Select(x =>
                x.Id + "|" + x.Dur.Ticks + "|" + x.At.ToUniversalTime().Ticks + "|" + x.At.Offset));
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

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            }
            catch
            {
                // 表本来就不存在 —— 清理阶段不关心原因。
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [dur] bigint NOT NULL, [at] datetimeoffset NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `dur` time(6) NOT NULL, `at` datetime(6) NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"dur\" INTERVAL DAY TO SECOND NOT NULL, \"at\" TIMESTAMP WITH TIME ZONE NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"dur\" INTEGER NOT NULL, \"at\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"dur\" interval NOT NULL, \"at\" timestamptz NOT NULL)";
            }
        }
    }
}
