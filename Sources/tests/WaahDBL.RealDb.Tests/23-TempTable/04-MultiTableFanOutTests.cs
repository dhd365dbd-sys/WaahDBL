using System;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>多表 UPDATE 的「源行倍增」（fan-out）在真库上的实际行为</b>（D18 的实证补丁）。
    /// <para>
    /// <b>为什么单独一组</b>：此前多表 UPDATE/DELETE 的真库用例（<c>03-TempTableMultiTableTests</c>）
    /// 形状都是「<b>临时表</b>作写目标 + 关联键唯一 + 单源行命中」——
    /// 既没覆盖「普通实体表作写目标」，也没覆盖「一个目标行匹配多个源行」。
    /// </para>
    /// <para>
    /// <b>D18（确定性校验）仍是 ⏳ 未落地</b>：`JoinUnique` 在 src 里 0 处引用。
    /// 所以本组<b>不假装库能保证确定性</b>，而是把「当前行为」钉住 ——
    /// 一旦哪天有人实现了守卫、或方言改了取值规则，这里会先红。
    /// </para>
    /// <para>
    /// <b>断言的写法很关键</b>：只断言「结果 ∈ 匹配源行的集合」，<b>不</b>断言具体是哪一个。
    /// 断言具体值会 flaky（SQL Server / PG / MySQL 都不承诺取哪一行），
    /// 而 flaky 用例比没有用例更糟 —— 它教会人「红了就重跑」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class MultiTableFanOutTests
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
        /// <b>普通实体表作写目标 + 源行倍增 + 跨表赋值</b>：<c>SET c.City = o.OrderNo</c>，
        /// Alice 有两张订单（ORD-001 / ORD-002）。
        /// <para>
        /// <b>这个场景本身是「用户 SQL 写错了」</b>（源行必须唯一），
        /// 但库当前<b>不会</b>拦 —— 这正是 D18 未落地的实际后果。
        /// 本用例的价值是把「不拦」这件事变成可执行的证据，而不是口头风险。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多表UPDATE_普通表目标_源行倍增_值取自某个匹配源行(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                // Oracle 不支持多表 UPDATE（构建期就拒绝），不存在 fan-out 场景。
                if (!probe.Dialect.Capabilities.SupportsMultiTableUpdate)
                {
                    return;
                }
            }

            WithTables(engine, delegate(WaahDBLContext db)
            {
                db.From<Customer, ShopOrder>("c", "o")
                    .InnerJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Update<Customer>()
                    .Set<string, ShopOrder>(c => c.City, (c, o) => o.OrderNo)
                    .Where<Customer>(c => c.Id == 1)
                    .Execute();

                string city = db.From<Customer>("c")
                    .Where(c => c.Id == 1)
                    .Select(c => c.City)
                    .Single();

                // Alice 的两张订单号。取哪个由引擎决定 —— 只断言「来自这两者之一」。
                Assert.Contains(city, new string[] { "ORD-001", "ORD-002" });
            });
        }

        /// <summary>
        /// <b>对照：关联键唯一时结果是确定的</b>（这是「可信」的那一档）。
        /// <para>
        /// <c>ON o.Id = c.Id</c> —— <c>o.Id</c> 是主键 ⇒ 每个目标行至多匹配一个源行。
        /// 这条用例证明「问题只在源行倍增时出现」，不是「多表 UPDATE 整体不可信」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多表UPDATE_关联键唯一_结果是确定的(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                if (!probe.Dialect.Capabilities.SupportsMultiTableUpdate)
                {
                    return;
                }
            }

            WithTables(engine, delegate(WaahDBLContext db)
            {
                // 订单 3 属 Bob（ORD-003）——按 Id 关联，一对一。
                db.From<Customer, ShopOrder>("c", "o")
                    .InnerJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId && o.Id == 3)
                    .Update<Customer>()
                    .Set<string, ShopOrder>(c => c.City, (c, o) => o.OrderNo)
                    .Where<Customer>(c => c.Id == 2)
                    .Execute();

                string city = db.From<Customer>("c")
                    .Where(c => c.Id == 2)
                    .Select(c => c.City)
                    .Single();

                Assert.Equal("ORD-003", city);
            });
        }
    }
}
