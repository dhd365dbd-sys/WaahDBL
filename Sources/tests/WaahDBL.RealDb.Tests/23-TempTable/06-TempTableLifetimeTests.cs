using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>「建了一定删得掉」的四个角落</b>：异常退出、事务未结束、忘写 using、两者叠加。
    /// <para>
    /// <b>为什么要单独钉住</b>：<c>using</c> 只在「正常路径」和「体内抛异常」时有效；
    /// 一旦用户忘了写、或者在事务里调 <c>Drop()</c>，靠的就是另外两层保险
    /// （<see cref="TempTable{T}"/> 的推迟标记 + <see cref="WaahDBLContext"/> 的兜底登记表）。
    /// 这些保险如果坏了，用户完全感知不到 —— 表静静地留在库里，
    /// 直到某天 <c>CREATE TABLE</c> 报「已存在」，或者 Oracle 的 <c>user_tables</c> 里堆满 <c>TMP_</c>。
    /// </para>
    /// <para>
    /// <b>验证方式说明</b>：<b>Oracle 是唯一能跨连接观察的方言</b>（GTT 是 schema 里的持久对象），
    /// 所以「新上下文查不到」在它身上是<b>真验证</b>；
    /// 其余四家的临时表是会话级的，连接一断库自己就清了，同一个断言在那里只能证明「没有残留」，
    /// 无法区分「我们删的」和「库删的」—— 两条保险都必须有，缺一条在 Oracle 上就会露馅。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableLifetimeTests
    {
        private static bool Alive(WaahDBLContext db, TableSlot slot)
        {
            try
            {
                db.From<ShopOrder>(slot).Count();
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// <b>using 体内抛异常 → 表照样删掉</b>。
        /// <para>
        /// 这是 <c>using</c> 天然保证的路径，但值得钉住：它验证的是 <c>Dispose</c> 里没有
        /// 「先判断成功标志再删」这类埋伏 —— 一次重构就可能把 <c>Dispose</c> 改成只在正常路径跑。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 异常退出_表仍被删除(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                TableSlot slot = null;

                try
                {
                    using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("life_ex").Create())
                    {
                        slot = hot.Slot;
                        throw new InvalidOperationException("业务异常");
                    }
                }
                catch (InvalidOperationException ex)
                {
                    // 原始异常必须原样冒出来 —— 清理不能把它换成一个"DROp 失败"。
                    Assert.Equal("业务异常", ex.Message);
                }

                Assert.False(Alive(db, slot));
            }
        }

        /// <summary>
        /// <b>事务没结束就退出 using → Drop 被推迟，事务一结束就真删</b>。
        /// <para>
        /// 为什么不能当场删：Oracle 的 DROP 是 DDL，会<b>隐式提交</b>用户事务（未提交业务数据静默落库）；
        /// 其余方言的 DROP 会被事务回滚，表反而留下。所以只能推迟。
        /// </para>
        /// <para>
        /// 为什么不抛：<c>using</c> 退出时抛一条与业务无关的错，表却照样留着 —— 既没解决又盖住原始异常。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务未结束时Drop_推迟到事务结束(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("life_tx").Create())
                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    // 捕获表位本身：表被删之后 hot.Slot 会拒绝访问（防「静默读到同名实体表」），
                    // 而这里恰恰要在「表已不存在」之后确认它还查不到 —— 只能用删之前拿到的表位。
                    TableSlot slot = hot.Slot;

                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "L-1", Amount = 1m, Status = "NEW" }
                    }).Execute();

                    // 写入生效（验值，不只验行数）—— 后面靠这个确认「推迟删除」没有顺手把数据也弄丢。
                    Assert.Equal(1L, db.From<ShopOrder>(hot).Count());
                    Assert.Equal("L-1", db.From<ShopOrder>(hot).First().OrderNo);

                    hot.Drop();

                    // 推迟态：没删、也没抛。
                    Assert.False(hot.IsDropped);
                    Assert.True(hot.IsDropDeferred);
                    Assert.True(Alive(db, slot));

                    tx.Rollback();

                    // 事务结束后清理立即发生 —— 不需要等 Context 释放。
                    Assert.True(hot.IsDropped);
                    Assert.False(Alive(db, slot));

                    // 表没了之后，通过 hot 取表位必须被拒（否则会静默落到同名实体表上）。
                    Assert.Throws<InvalidOperationException>(delegate { TableSlot ignored = hot.Slot; });
                }
            }
        }

        /// <summary>
        /// <b>忘了写 using</b>（临时表对象从未 Dispose）→ Context 释放时兜底清掉。
        /// <para>
        /// 这是最现实的失误：写完 <c>Create()</c> 直接开始用，忘了外面那层 <c>using</c>。
        /// 兜底登记表就是为了这种情形存在的。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 忘写using_Context释放时兜底(DbEngine engine)
        {
            TableSlot slot;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("life_forgot").Create();
                slot = hot.Slot;

                db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                {
                    new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "L-2", Amount = 1m, Status = "NEW" }
                }).Execute();

                // 故意不 Dispose。
            }

            using (WaahDBLContext verify = RealDbTargets.CreateContext(engine))
            {
                Assert.False(Alive(verify, slot));
            }
        }

        /// <summary>
        /// <b>事务未结束 + 忘写 using</b>（两个失误叠加）→ Context 释放时先回滚事务、再删表。
        /// <para>
        /// 顺序不能反：若先删表，Oracle 的 DDL 会把用户未提交的 DML 隐式提交掉 ——
        /// 明明是「异常退出」却把半截数据落了库。所以 Context.Dispose 里先 <c>Rollback</c> 再清理。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务未结束且忘写using_Context释放时兜底(DbEngine engine)
        {
            TableSlot slot;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("life_both").Create();
                slot = hot.Slot;

                // 建事务并往**临时表**写一行，故意不结束（Context 释放时应回滚 + 清理）。
                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "L-3", Amount = 1m, Status = "NEW" }
                    }).Execute();

                    // 不 Commit 也不 Rollback，直接把 tx 逃出去（using 会 Dispose 但它已随 Context 收尾）。
                }
            }

            using (WaahDBLContext verify = RealDbTargets.CreateContext(engine))
            {
                Assert.False(Alive(verify, slot));
            }
        }
    }
}
