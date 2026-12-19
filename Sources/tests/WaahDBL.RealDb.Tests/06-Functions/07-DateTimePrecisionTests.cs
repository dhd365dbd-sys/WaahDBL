using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>读回 <c>DateTime</c> 时毫秒不能丢</b>（P37）。
    /// <para>
    /// 这条与 <see cref="FormatDateTests"/> 是两件事，别混：
    /// <c>Sql.Func.FormatDate</c> 是<b>SQL 函数</b>（把时间格式化成字符串），
    /// 而这里测的是<b>取数</b>——实体属性 <c>DateTime</c> 往返之后毫秒还在不在。
    /// </para>
    /// <para>
    /// <b>为什么它必须独立存在</b>：五家的时间精度本来就不一样
    /// （SQL Server <c>datetime2</c> 100ns、MySQL <c>datetime(6)</c> 微秒、PG <c>timestamp</c> 微秒、
    /// Oracle <c>TIMESTAMP</c> 纳秒、SQLite 存文本）。"统一到某个毫秒位数"做不到也不该做，
    /// 但「取出来的 <see cref="DateTime"/> 至少保住毫秒」是必须成立的 —— 否则排序、去重、审计全错。
    /// </para>
    /// </summary>
    public class DateTimePrecisionTests
    {
        private const string TableName = "smoke_dt_prec";

        /// <summary>带毫秒的样本（.123）。</summary>
        private static readonly DateTime Sample = new DateTime(2026, 3, 4, 5, 6, 7, 123);

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class PrecProbeRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "dt")]
            public DateTime Dt { get; set; }

            [Column(Name = "opt_dt")]
            public DateTime? OptDt { get; set; }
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
                    return "CREATE TABLE " + Rel(engine)
                        + " ([id] int NOT NULL PRIMARY KEY, [dt] datetime2 NOT NULL, [opt_dt] datetime2 NULL)";
                case DbEngine.PostgreSql:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"dt\" timestamp NOT NULL, \"opt_dt\" timestamp NULL)";
                case DbEngine.MySql:
                    // ★ datetime(6)：不带 fsp 的 datetime 是**秒**精度，毫秒直接被截掉。
                    return "CREATE TABLE " + Rel(engine)
                        + " (`id` int NOT NULL PRIMARY KEY, `dt` datetime(6) NOT NULL, `opt_dt` datetime(6) NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"dt\" TIMESTAMP NOT NULL, \"opt_dt\" TIMESTAMP NULL)";
                default:
                    // SQLite 没有日期类型：按 TEXT 存（本库写路径会把 DateTime 写成文本）。
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"dt\" TEXT NOT NULL, \"opt_dt\" TEXT NULL)";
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

        /// <summary>
        /// <b>写进去 .123，读回来必须还是 .123</b>（五家真跑）。
        /// <para>
        /// MySQL 的列必须是 <c>datetime(6)</c>：<c>datetime</c> 只有秒精度，
        /// 那属于"建表时选错类型"，不是本库的锅 —— 这里用 (6) 就是为了测本库的绑定/读回。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 毫秒往返_不丢精度(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<PrecProbeRow>()
                        .Values(new PrecProbeRow { Id = 1, Dt = Sample, OptDt = Sample })
                        .Execute();

                    PrecProbeRow row = db.From<PrecProbeRow>("p").Where(p => p.Id == 1).First();

                    Assert.Equal(Sample, row.Dt);
                    Assert.Equal(123, row.Dt.Millisecond);
                    Assert.Equal(Sample, row.OptDt.Value);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>当条件用也要精确到毫秒</b>：<c>Where(x =&gt; x.Dt == 参数)</c> 必须命中。
        /// <para>
        /// 这条能抓「写进去截断了、比较时按完整值比」的错配（秒精度的 MySQL 列就会在这里红）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 毫秒等值查询_能命中(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<PrecProbeRow>()
                        .Values(new List<PrecProbeRow>
                        {
                            new PrecProbeRow { Id = 1, Dt = Sample },
                            new PrecProbeRow { Id = 2, Dt = Sample.AddMilliseconds(1) },
                        })
                        .Execute();

                    long hit = db.From<PrecProbeRow>("p").Where(p => p.Dt == Sample).Count();

                    Assert.Equal(1L, hit);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }
    }
}
