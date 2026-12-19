using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.5 GROUP BY / HAVING</b> —— 先把行折成组，再筛组。
    /// <para>
    /// <c>HAVING</c> 和 <c>WHERE</c> 最容易被混起来：前者筛<b>组</b>、后者筛<b>行</b>。
    /// 所以断言里同时出现「分组结果」和「组数」，行级筛错和组级筛错会给出不同的失败形态。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class GroupByHavingTests
    {
        /// <summary>
        /// §1.5 单键分组 + <c>HAVING count &gt; 5</c>：只有 <c>EM</c> 类型（8 行）过线，<c>IN</c>（4 行）被滤掉。
        /// <para>
        /// 断言的是「<c>组名=计数</c>」的完整序列，不是「有几组」——
        /// <c>HAVING</c> 若被译成 <c>WHERE</c>（语义上完全不同），这里会空结果。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组_HAVING_组内计数(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var query = db.From<Person>()
                    .GroupBy(p => new object[] { p.PersonType })
                    .Having(p => Sql.Count() > 5)
                    .Select(p => new { p.PersonType, N = Sql.Count() })
                    .OrderBy(r => new object[] { r.PersonType });

                List<string> groups = new List<string>();
                foreach (var row in query.ToList())
                {
                    groups.Add(row.PersonType + "=" + row.N);
                }

                Assert.Equal("EM=8", string.Join(",", groups));
            }
        }

        /// <summary>
        /// §1.5 <c>HAVING</c> 里<b>同时</b>用分组键列与聚合（D226）：<c>EM</c> 组 8 行且类型为 EM ⇒ 保留。
        /// <para>
        /// <b>这条为什么值得单列</b>：D226 的守门禁规定「HAVING 只允许分组键的列与聚合值」，
        /// 而最容易误伤的就是这种<b>混合</b>谓词 —— 一半在分组键里、一半是聚合。
        /// 只有真库实跑能证明「合法形态没被拦、且结果正确」；纯文本断言证明不了后者。
        /// </para>
        /// <para>
        /// 另一侧（HAVING 引用非分组列）由 <c>HavingGroupKeyGuardTests</c> 在构建期钉住 ——
        /// 那是本库要拦的形态，不该在真库上「跑一遍看谁报错」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组_HAVING_分组键列与聚合混合(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                List<string> groups = new List<string>();
                foreach (var row in db.From<Person>()
                    .GroupBy(p => new object[] { p.PersonType })
                    .Having(p => p.PersonType == "EM" && Sql.Count() > 5)
                    .Select(p => new { p.PersonType, N = Sql.Count() })
                    .ToList())
                {
                    groups.Add(row.PersonType + "=" + row.N);
                }

                Assert.Equal("EM=8", string.Join(",", groups));
            }
        }
    }
}
