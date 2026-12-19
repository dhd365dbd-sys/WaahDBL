using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BooleanPosition
{
    /// <summary>
    /// <b>谓词落进投影位被否决后，报文指路的 <c>CaseWhen</c> 写法必须在五家真库都能跑</b>（N2）。
    /// <para>
    /// 只做「否决」是不够的：如果给的替代品在 SQL Server / Oracle 上也跑不通，那等于把人从一个坑
    /// 指到另一个坑。这条用例就是验收「出路是真的」——重点在 SS / Oracle 这两家没有布尔值类型的库。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CaseFallbackTests
    {
        /// <summary>
        /// <c>Select(x =&gt; Sql.CaseWhen(x.Qty &gt; 3, 1).Else(0).End&lt;int&gt;())</c> 在五家都执行成功，
        /// 且 <c>qty &gt; 3</c> 的三行返回 1、其余三行返回 0。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CaseWhen替代写法_五家都执行成功(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                List<int> values = db.From<Scratch>()
                    .Select(x => Sql.CaseWhen(x.Qty > 3m, 1).Else(0).End())
                    .ToList();

                Assert.Equal(6, values.Count);

                int ones = 0;
                for (int i = 0; i < values.Count; i++)
                {
                    // 只允许 0 / 1：若某家把 CASE 的整数类型做成了 decimal/bool，物化会在这里崩或给出别的值。
                    Assert.True(values[i] == 0 || values[i] == 1,
                        RealDbTargets.DisplayName(engine) + "：第 " + (i + 1) + " 行得到 " + values[i]);

                    if (values[i] == 1)
                    {
                        ones++;
                    }
                }

                // qty = 4/5/6 三行满足 > 3。
                Assert.Equal(3, ones);
            }
        }

        /// <summary>
        /// 灌 6 行（<c>qty</c> = 1..6）。
        /// <para>
        /// 与 <c>31-SetOperation/01</c> 用同一张 <c>smoke_scratch</c>，但这里不依赖 id 的绝对值
        /// （<c>DELETE FROM</c> 不回退自增序列），只按 <c>qty</c> 判断。
        /// </para>
        /// </summary>
        private static void Seed(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
                for (int i = 1; i <= 6; i++)
                {
                    db.InsertInto<Scratch>()
                        .Values(new Scratch[]
                        {
                            new Scratch { Name = "n" + i, Qty = i, Flag = false, Created = now }
                        })
                        .Execute();
                }
            }
        }
    }
}
