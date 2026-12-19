using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.3 FROM 与连接</b> —— 行怎么被乘出来。
    /// <para>
    /// 连接写错有两种典型后果：<b>行翻倍</b>（ON 条件漏了某一维）和<b>行丢失</b>
    /// （INNER 用在了该用 LEFT 的地方）。所以断言的重点是<b>行数 + 每行的值</b>，
    /// 而不是「有没有返回数据」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class FromJoinTests
    {
        /// <summary>
        /// §1.3 <c>INNER JOIN</c>：订单 1–3 的 6 条明细。
        /// <para>
        /// 断的是「明细号 : 行金额」的完整序列 —— 6 行不算长，整串比才看得出
        /// 「金额算错」而不只是「行数对」。期望值可由种子推导：
        /// <c>linetotal = orderqty × unitprice × (1 − discount)</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 内连接_INNER_JOIN(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var query = db.From<SalesOrderHeader, SalesOrderDetail>("h", "d")
                    .InnerJoin<SalesOrderHeader, SalesOrderDetail>((h, d) => h.SalesOrderId == d.SalesOrderId)
                    .Where((h, d) => h.SalesOrderId <= 3)
                    .Select((h, d) => new { h.SalesOrderId, d.SalesOrderDetailId, d.LineTotal })
                    .OrderBy(r => new object[] { r.SalesOrderId, r.SalesOrderDetailId });

                Assert.Equal(
                    "1:8.0000,2:19.0000,1:36.0000,2:12.6000,1:32.0000,2:54.0000",
                    ResultWriter.Cells(
                        query.ToList(),
                        row => row.SalesOrderDetailId.ToString(CultureInfo.InvariantCulture)
                            + ":" + ResultWriter.Money(row.LineTotal)));
            }
        }

        /// <summary>
        /// §1.3 <c>LEFT JOIN</c> + 右表 <c>IS NULL</c>：4 个产品没有任何销售明细。
        /// <para>
        /// 种子明细只用到 productid 316–323，所以 1/2/3/4 <b>四个产品</b>在左连接后
        /// 右表全为 NULL —— 期望值可推导，不依赖外部库的数据分布。
        /// </para>
        /// <para>
        /// 仍然沿用「行数 + 首尾 + 去重」三件事一起断：行数对但行错（JOIN 条件写错、行翻倍）
        /// 在这三条下很难蒙混过去。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 左连接_LEFT_JOIN_右表为空(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                // CS0472 在这里是<b>预期</b>的：模型里 salesorderdetailid 是非空主键，
                // 但左连接之后它是「可能为 NULL 的右表列」—— 这个警告恰好说明
                // 「用 IS NULL 判右表没匹配上」是左连接的正常用法，不是笔误。
                // 写成 (int?) 可以消警告，但那会多一层 Cast，改变渲染出的 SQL；
                // 这里要验的是「裸 == null 能否译成 IS NULL」，所以保留原形。
#pragma warning disable 0472
                var filtered = db.From<Product, SalesOrderDetail>("p", "d")
                    .LeftJoin<Product, SalesOrderDetail>((p, d) => p.ProductId == d.ProductId)
                    .Where((p, d) => d.SalesOrderDetailId == null);

                var sample = db.From<Product, SalesOrderDetail>("p", "d")
                    .LeftJoin<Product, SalesOrderDetail>((p, d) => p.ProductId == d.ProductId)
                    .Where((p, d) => d.SalesOrderDetailId == null)
                    .Select((p, d) => new { p.ProductId })
                    .OrderBy(r => new object[] { r.ProductId });
#pragma warning restore 0472

                List<int> ids = sample.ToList().Select(x => x.ProductId).ToList();

                Assert.Equal(4L, filtered.Count());
                Assert.Equal(4, ids.Count);
                Assert.Equal(1, ids[0]);
                Assert.Equal(4, ids[ids.Count - 1]);
                Assert.Equal(ids.Count, ids.Distinct().Count());
            }
        }
    }
}
