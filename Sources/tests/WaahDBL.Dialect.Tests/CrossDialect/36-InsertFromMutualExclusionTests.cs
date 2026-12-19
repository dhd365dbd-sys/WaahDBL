using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>Insert 的 <c>From</c> × <c>Values</c> 互斥</b>（D256）。
    /// <para>
    /// 与 Upsert 的 D250 缺陷 A 完全同形：<c>.From(q).Values(row)</c> 不报错，而执行时按
    /// <c>_selectSource != null</c> 优先走 <c>INSERT…SELECT</c>，<c>row</c> 一行也不插。
    /// 更糟的是 <c>ValuesRaw</c> 早就拦了这条路 —— 用户从那条分支收到过明确报错，
    /// 会以为 <c>Values</c> 也安全。
    /// </para>
    /// </summary>
    public class InsertFromMutualExclusionTests
    {
        private static WaahDBLContext Create()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            return new WaahDBLContext(options);
        }

        private static IProjection<UpsertProbe> Source(WaahDBLContext db)
        {
            return db.From<UpsertProbe>()
                .Select(x => new UpsertProbe { LotNo = x.LotNo, Seq = x.Seq, Qty = x.Qty, Remark = x.Remark });
        }

        /// <summary><b>单条 <c>Values</c> 与 <c>From</c> 互斥。</b></summary>
        [Fact]
        public void Insert_先From后Values单条_抛()
        {
            using (WaahDBLContext db = Create())
            {
                InsertBuilder<UpsertProbe> builder = db.InsertInto<UpsertProbe>().From(Source(db));

                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate { builder.Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 1m, Remark = "r" }); });

                Assert.Contains("From", error.Message);
            }
        }

        /// <summary><b>批量 <c>Values</c> 与 <c>From</c> 互斥。</b></summary>
        [Fact]
        public void Insert_先From后Values批量_抛()
        {
            using (WaahDBLContext db = Create())
            {
                InsertBuilder<UpsertProbe> builder = db.InsertInto<UpsertProbe>().From(Source(db));

                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        builder.Values(new List<UpsertProbe>
                        {
                            new UpsertProbe { LotNo = "B", Seq = 1, Qty = 1m, Remark = "r" }
                        });
                    });

                Assert.Contains("From", error.Message);
            }
        }
    }
}
