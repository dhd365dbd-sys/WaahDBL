using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b><c>Upsert.Columns(...)</c> 的构建期守卫</b>（D273）。
    /// </summary>
    public class UpsertColumnsGuardTests
    {
        private static WaahDBLContext Create()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>冲突键不在插入列清单里 ⇒ 构建期否决。</b>
        /// <para>
        /// 不拦的话：插入分支提供不了 <c>Seq</c> 的值，<c>ON CONFLICT (lot_no, seq)</c> 永远匹配不上，
        /// 整条语句退化成「只会插入」—— 而调用方以为自己写的是 upsert（<b>静默错语义</b>）。
        /// </para>
        /// </summary>
        [Fact]
        public void 冲突键不在插入列_构建期否决()
        {
            using (WaahDBLContext db = Create())
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<UpsertProbe>()
                        .Columns(x => new { x.LotNo, x.Qty })
                        .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 1m, Remark = "r" })
                        .On(x => new { x.LotNo, x.Seq })
                        .Execute();
                });

                Assert.Contains("Seq", error.Message);
                Assert.Contains("冲突键", error.Message);
            }
        }

        /// <summary><b>冲突键在插入列里 ⇒ 正常渲染（不误杀）。</b></summary>
        [Fact]
        public void 冲突键在插入列_正常()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.Upsert<UpsertProbe>()
                    .Columns(x => new { x.LotNo, x.Seq, x.Qty })
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 1m, Remark = "r" })
                    .On(x => new { x.LotNo, x.Seq })
                    .ToRendered();

                // 列清单里没有 remark ⇒ 不该出现在 INSERT 列表中。
                Assert.DoesNotContain("\"remark\"", rendered.Sql);
                Assert.Contains("\"lot_no\"", rendered.Sql);
            }
        }

        /// <summary>
        /// <b>列清单含自增列 ⇒ 构建期否决</b>（普通表）。临时表目标放行（另行覆盖）。
        /// </summary>
        [Fact]
        public void 列清单含自增列_构建期否决()
        {
            using (WaahDBLContext db = Create())
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    // PpLotDetail.Id 是 [Column(IsPrimary = true, IsIdentity = true)]。
                    db.Upsert<PpLotDetail>()
                        .Columns(x => new { x.Id, x.LotNo })
                        .Values(new PpLotDetail { Id = 1, LotNo = "L1" })
                        .On(x => x.LotNo)
                        .Execute();
                });
            }
        }
    }
}
