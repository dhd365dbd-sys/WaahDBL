using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>IN 列表空串门禁：只在 Oracle 触发，其余四家行为不变</b>（B31 / D314）。
    /// <para>
    /// 断言都在<b>构建期</b>（<c>ToRendered</c>），不连库 —— 但它必须在<b>真实方言实例</b>上跑：
    /// 判据是能力位 <c>SupportsEmptyString</c>，只有真方言才能证明「这家确实是关的 / 那四家确实开着」。
    /// 用替身（TestDialect）验证只能证明逻辑，证明不了能力位没配反。
    /// </para>
    /// </summary>
    public class InListEmptyStringTests
    {
        private const string Feature = "IN 列表空串";

        /// <summary>
        /// <b>Oracle：否定形式 + 集合含空串 ⇒ 构建期拒绝</b>。
        /// <para>
        /// 修前：渲染成 <c>NOT ("c"."name" IN (:p0, :p1))</c>，<c>:p0</c> 是 <c>''</c> → Oracle 当 NULL，
        /// 于是对每一行都得 UNKNOWN ⇒ <b>整表 0 行，不报错</b>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_IN列表含空串_拒绝()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                string[] names = new[] { "", "Alice" };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<Customer>("c")
                        .Where(c => !names.Contains(c.Name))
                        .ToRendered();
                });

                Assert.Equal(Feature, ex.Feature);
                Assert.Contains("Oracle", ex.Message);
            }
        }

        /// <summary>
        /// <b>其余四家：同一个集合照常渲染</b> —— 这是「只在 Oracle 触发」的直接证据。
        /// <para>
        /// ★ 这类缺陷的形状是「四家回归全绿、Oracle 静默错」，所以修复必须**只动 Oracle 侧**；
        /// 这条用例就是那道护栏（谁把门禁写成「一律拦」，它立刻红）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四家_IN列表含空串_放行(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return;   // Oracle 由上面那条覆盖。
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string[] names = new[] { "", "Alice" };

                string sql = db.From<Customer>("c")
                    .Where(c => !names.Contains(c.Name))
                    .ToRendered().Sql;

                Assert.Contains("IN (", sql);
            }
        }
    }
}
