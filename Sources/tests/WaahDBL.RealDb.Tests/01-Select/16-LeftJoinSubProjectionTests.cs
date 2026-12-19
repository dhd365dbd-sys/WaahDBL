using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>LeftJoinSub 链的具名 DTO 投影必须按名绑定</b>（B13 / D309）。
    /// <para>
    /// 修前这条链把投影绑定表丢了，物化按「第 i 列喂第 i 个属性」——
    /// 属性序与列序不一致时<b>值被互换且不报错</b>（两个同类型列时完全静默）。
    /// </para>
    /// <para>
    /// 真库上的判据：用两个**同类型 string** 列（客户名 / 订单号），
    /// 让属性序与投影列序相反 —— 互换后两个值都还合法，只有断言能发现。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class LeftJoinSubProjectionTests
    {
        /// <summary>属性序 <c>[First, Second]</c>；投影里故意写成 <c>{ Second = 名字, First = 订单号 }</c>。</summary>
        private sealed class PairDto
        {
            public string First { get; set; }

            public string Second { get; set; }
        }

        /// <summary>
        /// <b>真库：属性序与投影列序相反，按名绑定后值不互换</b>（五方言）。
        /// <para>
        /// 修前的表现：<c>First</c> 拿到客户名（"Alice"）、<c>Second</c> 拿到订单号（"ORD-…"）——
        /// 两个都是 <c>string</c>，驱动不会拒绝，<b>调用方也看不出异常</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 具名DTO_属性序与列序相反_按名绑定不错位(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);

                try
                {
                    // 子查询：订单的「客户 + 订单号」两列（string 列 OrderNo 是关键）。
                    var sub = db.From<ShopOrder>("o2")
                        .Select(o2 => new { o2.CustomerId, o2.OrderNo });

                    List<PairDto> rows = db.From<Customer>("c")
                        .LeftJoinSub(sub, "rt", (c, rt) => c.Id == rt.CustomerId)
                        // ★ 属性序 [First, Second] 与投影列序 [Name, OrderNo] 相反。
                        .Select((c, rt) => new PairDto { Second = c.Name, First = rt.OrderNo })
                        .ToList();

                    Assert.NotEmpty(rows);

                    // 按名绑定 ⇒ Alice 那行的 First 是订单号、Second 是名字。
                    PairDto alice = rows.FirstOrDefault(x => x.Second == "Alice");
                    Assert.NotNull(alice);
                    Assert.Equal("ORD-", alice.First.Substring(0, 4));

                    // ★ 反向证据：绝不能有一个属性拿到「另一个属性的值」。
                    //   修前这里会命中（First == "Alice"、Second == "ORD-…"）。
                    Assert.DoesNotContain(rows, delegate(PairDto x) { return x.First == "Alice"; });
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>对照：同样的写法在多表链上本来就正确</b>（五方言）。
        /// <para>
        /// 这条给出判据 —— 同一份 DTO 写法、同样的列序/属性序，两条链结果必须一致。
        /// 修前的差异正是「换条链就错」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 对照_同一写法在多表链上正确(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);

                try
                {
                    List<PairDto> rows = db.From<Customer, ShopOrder>("c", "o")
                        // ★ lambda 参数名必须是 From/Join 注册过的别名（"c" / "o"），
                        //   写成 c2/o2 会在构建期抛「不是已声明的别名」。
                        .InnerJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                        .Select((c, o) => new PairDto { Second = c.Name, First = o.OrderNo })
                        .ToList();

                    Assert.NotEmpty(rows);

                    PairDto alice = rows.FirstOrDefault(x => x.Second == "Alice");
                    Assert.NotNull(alice);
                    Assert.Equal("ORD-", alice.First.Substring(0, 4));
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }
    }
}
