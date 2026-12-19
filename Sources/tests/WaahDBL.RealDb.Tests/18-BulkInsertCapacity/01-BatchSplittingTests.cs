using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkInsertCapacity
{
    /// <summary>
    /// <b>多行 INSERT 的「参数上限」分块</b>（G1）：单批参数数 ≈ 行数 × 列数，
    /// 必须受方言「单条语句绑定参数上限」约束，不能只看行数。
    /// <para>
    /// <b>缺陷形态</b>：此前 <c>Execute</c> / <c>ExecuteAsync</c> / <c>ExecuteBulkViaValuesCore</c>
    /// 三处都是 <c>start += _batchSize</c>（默认 1000），完全不算列数。于是
    /// <c>1000 行 × 4 列 = 4000 参数</c> 在 SQL Server 上直接抛
    /// <c>The incoming request has too many parameters … maximum of 2100</c> ——
    /// 而既有用例全是个位数行数，所以一直没暴露。
    /// </para>
    /// <para>
    /// <b>修复后的期望</b>：SQL Server 每批 <c>2100 / 列数</c> 行（3 列 ⇒ 700 行/批，
    /// 4 列 ⇒ 525 行/批），两批插完；其余方言上限 65535 / 32766，1000 行一批即可。
    /// 断言只看「不抛 + 行数正确」，不钉批次数 —— 批次数是性能细节，不是契约。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BatchSplittingTests
    {
        private const int RowCount = 1000;

        private static List<OrderItem> BuildRows(int count)
        {
            List<OrderItem> rows = new List<OrderItem>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderItem
                {
                    OrderId = 1,
                    ProductName = "p" + i,
                    Price = 1.00m,
                    Qty = 1
                });
            }
            return rows;
        }

        /// <summary>
        /// <b>千行全列插入</b>：4 个非自增列 × 1000 行 = 4000 参数。
        /// <para>
        /// 修复前 SQL Server 直接抛 <c>too many parameters … maximum of 2100</c>；
        /// 修复后按「(2100 - 1) / 4 = 524 行/批」分两批完成。
        /// </para>
        /// <para>
        /// <b>为什么只能用 4 列</b>：<c>smoke_orderitem</c> 的 4 个非自增列全部 <c>NOT NULL</c>
        /// 且无默认值，少插任何一列都会先撞 NOT NULL 约束 —— 那测的就不是参数上限了。
        /// 想验证「列数越少、临界行数越高」只需放大行数（见下一条 2000 行）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 千行全列插入_不超参数上限(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    int affected = db.InsertInto<OrderItem>()
                        .Values(BuildRows(RowCount))
                        .Execute();

                    Assert.Equal(RowCount, affected);

                    // 种子里 6 条 + 新插 1000 条。
                    Assert.Equal(6L + RowCount, db.From<OrderItem>().Count());
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>两千行全列</b>：4 × 2000 = 8000 参数。SQL Server 上需要 4 批（524 × 4），
        /// 进一步确认分块是「按参数预算循环」而不是「碰巧两批能过」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两千行全列插入_不超参数上限(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    int affected = db.InsertInto<OrderItem>()
                        .Values(BuildRows(2000))
                        .Execute();

                    Assert.Equal(2000, affected);
                    Assert.Equal(2006L, db.From<OrderItem>().Count());
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>异步路径同样分块</b>：<c>ExecuteAsync</c> 此前也是只看行数。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 千行全列插入_异步_不超参数上限(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    int affected = db.InsertInto<OrderItem>()
                        .Values(BuildRows(RowCount))
                        .ExecuteAsync()
                        .GetAwaiter()
                        .GetResult();

                    Assert.Equal(RowCount, affected);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }
    }
}
