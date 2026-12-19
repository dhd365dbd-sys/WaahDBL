using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.AggregateSubquery
{
    /// <summary>
    /// <b>聚合标量子查询在 SELECT 侧的真库验证</b> —— 重点是 <c>Count(col)</c> /
    /// <c>CountDistinct(col)</c> 的语义（P84）。
    /// <para>
    /// <b>为什么这组必须存在</b>：此前子查询里的 <c>Count</c> 分支<b>恒发</b> <c>COUNT(*)</c>，
    /// 把列参数整个丢掉。于是 <c>Count(x =&gt; x.City)</c>（数非 NULL）与 <c>Count()</c>（数行）
    /// 渲染结果逐字相同 —— 构建期不报错、运行期结果错，属典型的静默语义丢失。
    /// 由于错误形态在文本层「看起来完全正常」，只有<b>拿有 NULL 的列</b>或<b>有重复值的列</b>
    /// 去跑真库才能暴露，故本组用例刻意选这两类列。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class AggregateSubqueryTests
    {
        private static void WithTables(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>Count(col)</c> 只数非 NULL</b>：<c>(SELECT COUNT(city) FROM smoke_customer) = 3</c>。
        /// <para>
        /// 种子 4 个客户，其中 <b>Dave 的 city 是 NULL</b> ⇒ <c>COUNT(city) = 3</c>，
        /// 而 <c>COUNT(*) = 4</c>。外层的「4 个客户全都满足该恒真条件」，故期望 <b>4 行</b>。
        /// </para>
        /// <para>
        /// <b>退化时会怎样</b>：若仍渲染 <c>COUNT(*)</c>，条件变成 <c>4 = 3</c> 恒假 ⇒ 返回 <b>0 行</b>。
        /// 这条用例能把这个静默退化直接判死。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询Count列_只数非空值(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                long customers = db.From<Customer>("c")
                    .Where(c => db.From<Customer>("c2").Count(x => x.City) == 3L)
                    .Count();

                Assert.Equal(4L, customers);
            });
        }

        /// <summary>
        /// <b><c>CountDistinct(col)</c> 真去重</b>：<c>(SELECT COUNT(DISTINCT price) FROM smoke_orderitem) = 4</c>。
        /// <para>
        /// 种子 6 条明细，单价 <c>10 / 15 / 10 / 50 / 50 / 80</c> ⇒ 去重后 <c>{10,15,50,80}</c> = <b>4</b>，
        /// 而 <c>COUNT(*) = 6</c>。外层 6 张订单全都满足该恒真条件，期望 <b>6 行</b>。
        /// </para>
        /// <para>
        /// <b>退化时会怎样</b>：若渲染成 <c>COUNT(*)</c>，条件变成 <c>6 = 4</c> 恒假 ⇒ 返回 <b>0 行</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询CountDistinct列_去重计数(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                long orders = db.From<ShopOrder>("o")
                    .Where(o => db.From<OrderItem>("qi").CountDistinct(i => i.Price) == 4L)
                    .Count();

                Assert.Equal(6L, orders);
            });
        }

        /// <summary>
        /// <b>相关子查询里的 <c>Count(col)</c></b>：挑出「明细条数 &gt; 1」的订单。
        /// <para>
        /// 种子：订单 1 有 2 条明细、订单 4 有 2 条，其余 1 条或 0 条 ⇒ 命中
        /// <c>ORD-001</c> 与 <c>ORD-004</c>。
        /// </para>
        /// <para>
        /// 与上一条的分工：上一条是<b>非相关</b>（子查询不引用外层），本条的 <c>Where(i =&gt; i.OrderId == o.Id)</c>
        /// 把外层列绑进子查询 —— 两条路径的差别正是 <see cref="RealDbJoinScratch"/> 种子刻意留洞的地方。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 相关子查询Count列_按明细条数过滤(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> orderNos = db.From<ShopOrder>("o")
                    .Where(o => db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Count(i => i.Price) > 1L)
                    .Select(o => new { o.OrderNo })
                    .OrderBy(o => new object[] { o.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-001,ORD-004", string.Join(",", orderNos));
            });
        }
    }
}
