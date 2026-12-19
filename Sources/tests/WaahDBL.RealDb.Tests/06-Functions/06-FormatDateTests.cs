using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b><c>Sql.Func.FormatDate</c> 的任意格式串在五家必须给出同一份字符串</b>（P37）。
    /// <para>
    /// <b>为什么必须上真库</b>：token 映射表写错一个字母，SQL 文本照样"看着对"——
    /// TO_CHAR 的分钟是 <c>MI</c>（写成 <c>MM</c> 会输出月份）、小时要 <c>HH24</c>（<c>HH</c> 是 12 小时制）；
    /// MySQL 的分钟是 <c>%i</c>（<c>%m</c> 是月份）；SQLite 反过来（分钟 <c>%M</c>、月份 <c>%m</c>）。
    /// 金样（文本）抓不住这些，只有真库跑出来的字符串能。
    /// </para>
    /// <para>
    /// ★ 自带表 <c>smoke_fmt_date</c>：不借共享 scratch（借了会与别的用例并行互相踩）。
    /// </para>
    /// </summary>
    public class FormatDateTests
    {
        private const string TableName = "smoke_fmt_date";

        /// <summary>固定时刻：月/日/时/分都取"有意义"的值，能一眼看出映射错位。</summary>
        private static readonly DateTime Sample = new DateTime(2026, 3, 4, 5, 6, 7);

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class FmtProbeRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "dt")]
            public DateTime Dt { get; set; }
        }

        private static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE " + Rel(engine) + " ([id] int NOT NULL PRIMARY KEY, [dt] datetime2 NOT NULL)";
                case DbEngine.PostgreSql:
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" int NOT NULL PRIMARY KEY, \"dt\" timestamp NOT NULL)";
                case DbEngine.MySql:
                    return "CREATE TABLE " + Rel(engine) + " (`id` int NOT NULL PRIMARY KEY, `dt` datetime(6) NOT NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"dt\" TIMESTAMP NOT NULL)";
                default:
                    // SQLite 没有日期类型：按 TEXT 存（本库的写路径会把 DateTime 写成文本）。
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"dt\" TEXT NOT NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                if (engine == DbEngine.Oracle)
                {
                    db.Ado.ExecuteSql(
                        "BEGIN EXECUTE IMMEDIATE 'DROP TABLE " + Rel(engine) + "'; "
                        + "EXCEPTION WHEN OTHERS THEN NULL; END;");
                }
                else
                {
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + Rel(engine));
                }
            }
            catch
            {
                // 清理失败不顶原始异常。
            }
        }

        private static void Prepare(DbEngine engine, WaahDBLContext db)
        {
            DropQuietly(engine, db);
            db.Ado.ExecuteSql(CreateDdl(engine));

            db.InsertInto<FmtProbeRow>()
                .Values(new FmtProbeRow { Id = 1, Dt = Sample })
                .Execute();
        }

        /// <summary>
        /// <b>斜杠 + 分钟</b>：<c>"yyyy/MM/dd HH:mm"</c> ⇒ <c>"2026/03/04 05:06"</c>（五家逐字相同）。
        /// <para>
        /// 这一条同时抓三处：<c>HH</c> 若映射成 12 小时制会得到 <c>05</c>（恰好也是 5，用 15 点更稳，
        /// 故另有一条用 15:06）；<c>mm</c> 若映射成月份会得到 <c>03</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 斜杠格式_五家同一份字符串(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Prepare(engine, db);

                try
                {
                    string text = db.From<FmtProbeRow>("f")
                        .Where(f => f.Id == 1)
                        .Select(f => new { S = Sql.Func.FormatDate(f.Dt, "yyyy/MM/dd HH:mm") })
                        .First()
                        .S;

                    Assert.Equal("2026/03/04 05:06", text);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>下午的时间点</b>（15:06）：<c>HH</c> 若被译成 12 小时制会得到 <c>03</c> —— 这条专门抓它。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 二十四小时制_下午不会变成12小时制(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Prepare(engine, db);

                try
                {
                    db.Ado.ExecuteSql("UPDATE " + Rel(engine) + " SET " + ColumnName(engine, "dt")
                        + " = " + DateTimeSql(engine, new DateTime(2026, 3, 4, 15, 6, 7)));

                    string text = db.From<FmtProbeRow>("f")
                        .Where(f => f.Id == 1)
                        .Select(f => new { S = Sql.Func.FormatDate(f.Dt, "HH:mm") })
                        .First()
                        .S;

                    Assert.Equal("15:06", text);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>中文字面量</b>：<c>"yyyy年MM月dd日"</c> ⇒ <c>"2026年03月04日"</c>。
        /// <para>TO_CHAR 系要把"年/月/日"加双引号，MySQL/SQLite 直接原样输出 —— 都能出同一份字符串。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 中文字面量分隔符(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Prepare(engine, db);

                try
                {
                    string text = db.From<FmtProbeRow>("f")
                        .Where(f => f.Id == 1)
                        .Select(f => new { S = Sql.Func.FormatDate(f.Dt, "yyyy年MM月dd日") })
                        .First()
                        .S;

                    Assert.Equal("2026年03月04日", text);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>毫秒 <c>fff</c> 也必须五家同一份字符串</b>（P37）。
        /// <para>
        /// 这是最容易"看着对、跑起来不一样"的一格：MySQL 的 <c>%f</c> 是 6 位微秒、
        /// SQLite 的 <c>%f</c> 带秒，两家都得截取；SS / PG / Oracle 则是内联的
        /// <c>.fff</c> / <c>MS</c> / <c>FF3</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 毫秒fff_五家同一份字符串(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Prepare(engine, db);

                try
                {
                    // 样本本身没有毫秒（05:06:07），先把这一行改成 .123。
                    db.Ado.ExecuteSql("UPDATE " + Rel(engine) + " SET " + ColumnName(engine, "dt")
                        + " = " + DateTimeSql(engine, Sample.AddMilliseconds(123)));

                    string text = db.From<FmtProbeRow>("f")
                        .Where(f => f.Id == 1)
                        .Select(f => new { S = Sql.Func.FormatDate(f.Dt, "yyyy/MM/dd HH:mm:ss.fff") })
                        .First()
                        .S;

                    // 样本是 2026-03-04 05:06:07.123
                    Assert.Equal("2026/03/04 05:06:07.123", text);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static string ColumnName(DbEngine engine, string name)
        {
            return engine == DbEngine.MySql ? "`" + name + "`" : "\"" + name + "\"";
        }

        /// <summary>把固定时刻写成各家都能接受的日期字面量（裸 SQL 里避免依赖驱动的参数绑定）。</summary>
        private static string DateTimeSql(DbEngine engine, DateTime value)
        {
            // 带毫秒的文本字面量：五家都能解析（Oracle 的 TO_TIMESTAMP 格式里也必须写 FF3，
            // 否则它按秒精度解析，毫秒被静默丢成 .000 —— 那会让毫秒用例"看起来通过不了"）。
            string text = "'" + value.ToString("yyyy-MM-dd HH:mm:ss.fff") + "'";

            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CAST(" + text + " AS datetime2)";
                case DbEngine.PostgreSql:
                    return "CAST(" + text + " AS timestamp)";
                case DbEngine.MySql:
                    // ★ datetime(6)：不带 fsp 的 datetime 是**秒**精度，毫秒会被静默截掉。
                    return "CAST(" + text + " AS datetime(6))";
                case DbEngine.Oracle:
                    return "TO_TIMESTAMP(" + text + ", 'YYYY-MM-DD HH24:MI:SS.FF3')";
                default:
                    return text;
            }
        }
    }
}
