using System;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ParameterBinding
{
    /// <summary>
    /// <b>时长列声明成 TEXT（SQLite）时仍然能读回</b>（P37）。
    /// <para>
    /// 本库把 <c>TimeSpan</c> 按 ticks 存（bigint / INTEGER / NUMBER）。SQLite 用户很容易把
    /// 列写成 <c>TEXT</c>（"存时间嘛"）—— 于是落库的是 <c>"54000000000"</c> 这样的十进制文本，
    /// 而读回时 <c>TimeSpan.Parse</c> 会因「分钟分量超出 24 小时」抛 <c>OverflowException</c>。
    /// </para>
    /// <para>
    /// 修法：<c>EntityReader</c> 的文本分支先按 ticks 试一次，再退回常规解析。
    /// 这条用例钉住的是**整条往返**（写入 → 读出），不是单个函数。
    /// </para>
    /// </summary>
    public class TimeSpanTextCarrierTests
    {
        private const string TableName = "smoke_span_text";

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class SpanTextRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            /// <summary>故意声明成 TEXT（SQLite 上的常见写法）。</summary>
            [Column(Name = "ts")]
            public TimeSpan Ts { get; set; }
        }

        private static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + Rel(engine));
            }
            catch
            {
                // 清理失败不顶原始异常。
            }
        }

        /// <summary>
        /// <b>SQLite：TEXT 列存 ticks 文本，往返要正确</b>（1.5 小时 / 负时长 / 跨天 30 天）。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 文本列存ticks_往返正确()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                DropQuietly(DbEngine.Sqlite, db);
                db.Ado.ExecuteSql("CREATE TABLE " + Rel(DbEngine.Sqlite)
                    + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"ts\" TEXT NOT NULL)");

                try
                {
                    TimeSpan crossDay = TimeSpan.FromDays(30) + TimeSpan.FromMilliseconds(123);

                    db.InsertInto<SpanTextRow>()
                        .Values(new SpanTextRow { Id = 1, Ts = TimeSpan.FromHours(1.5) })
                        .Execute();

                    db.InsertInto<SpanTextRow>()
                        .Values(new SpanTextRow { Id = 2, Ts = TimeSpan.FromMinutes(-90) })
                        .Execute();

                    db.InsertInto<SpanTextRow>()
                        .Values(new SpanTextRow { Id = 3, Ts = crossDay })
                        .Execute();

                    Assert.Equal(TimeSpan.FromHours(1.5), db.From<SpanTextRow>("s").Where(s => s.Id == 1).First().Ts);
                    Assert.Equal(TimeSpan.FromMinutes(-90), db.From<SpanTextRow>("s").Where(s => s.Id == 2).First().Ts);
                    Assert.Equal(crossDay, db.From<SpanTextRow>("s").Where(s => s.Id == 3).First().Ts);
                }
                finally
                {
                    DropQuietly(DbEngine.Sqlite, db);
                }
            }
        }
    }
}
