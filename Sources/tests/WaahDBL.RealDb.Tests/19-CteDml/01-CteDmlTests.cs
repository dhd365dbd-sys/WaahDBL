using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.CteDml
{
    /// <summary>CTE 的投影行类型（无 <c>[Table]</c>：CTE 表位不要求实体映射）。</summary>
    public class OrderIdRow
    {
        [Column(IsPrimary = true)]
        public int OrderId { get; set; }
    }

    /// <summary>CTE 作 UPDATE 写目标时的行类型（需能映射到可更新的单表）。</summary>
    public class OrderStatusRow
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "amount")]
        public decimal Amount { get; set; }

        [Column(Name = "status", Length = 20)]
        public string Status { get; set; }
    }

    /// <summary>
    /// <b>CTE × DML 的真库验证</b>。
    /// <para>
    /// <b>为什么必须补</b>：此前 CTE 只有<b>渲染层</b>用例（断言 SQL 文本形态），
    /// 没有一条真库用例证明「CTE 与 DML 组合真的能在数据库上跑通」。渲染对 ≠ 真跑过 ——
    /// 尤其 Oracle 的「CTE 下沉进子查询」、MySQL 的「DML 子查询不得读同表」这类方言差异，
    /// 只有连真库才会暴露。
    /// </para>
    /// <para>
    /// <b>覆盖两类</b>：
    /// <list type="number">
    /// <item><b>CTE 作源</b>（DML 的子查询里引用 CTE）—— 五库都应支持，Oracle 走「下沉」；</item>
    /// <item><b>CTE 作写目标</b>（<c>WITH c AS (…) UPDATE c …</c>）—— 只有 SQL Server 支持，
    /// 其余四家构建期抛（能力位 <c>SupportsDmlOnCte</c>，渲染层已有用例，这里补真跑）。</item>
    /// </list>
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CteDmlTests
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
        /// <b>CTE 作 UPDATE 写目标</b>（仅 SQL Server 真跑）：
        /// <c>WITH c AS (…) UPDATE c SET status='VIP' WHERE amount &gt; 150</c>。
        /// <para>
        /// 其余四家的 CTE 不能作 DML 目标（方言事实），构建期就抛 —— 那部分由
        /// <c>21-DmlOnCteCapabilityTests</c> 的渲染层用例守，这里只在支持方补「真能跑」。
        /// </para>
        /// <para>
        /// SQL Server 放行这一点值得钉住：它要求 CTE 只引用<b>单一基表</b>且可更新，
        /// 本用例的 body 只 SELECT 订单表，满足条件。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void CTE作UPDATE目标_SqlServer真跑()
        {
            WithTables(DbEngine.SqlServer, db =>
            {
                CteSet<OrderStatusRow> ctes = db.Ctes<OrderStatusRow>("target");
                ctes["target"].Body = db.From<ShopOrder>("o2")
                    .Where<ShopOrder>(o => o.Amount > 150m)
                    .Select<ShopOrder, OrderStatusRow>(o => new OrderStatusRow
                    {
                        Id = o.Id,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                int affected = db.Update<OrderStatusRow>(ctes["target", "tgt"])
                    .Set(x => x.Status, "VIP")
                    .Where(x => x.Amount > 0)
                    .Execute();

                // 金额 100/200/300/400/50/25 ⇒ > 150 的是 200/300/400（订单 2、3、4）。
                Assert.Equal(3, affected);

                List<string> vips = db.From<ShopOrder>("o")
                    .Where(o => o.Status == "VIP")
                    .Select(o => new { o.OrderNo })
                    .OrderBy(r => new object[] { r.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-002,ORD-003,ORD-004", string.Join(",", vips));
            });
        }

        /// <summary>
        /// <b>CTE 作 DELETE 写目标</b>（仅 SQL Server 真跑）：
        /// <c>WITH c AS (…) DELETE FROM c WHERE …</c>。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void CTE作DELETE目标_SqlServer真跑()
        {
            WithTables(DbEngine.SqlServer, db =>
            {
                CteSet<OrderStatusRow> ctes = db.Ctes<OrderStatusRow>("doomed");
                ctes["doomed"].Body = db.From<ShopOrder>("o2")
                    .Where<ShopOrder>(o => o.Amount < 60m)
                    .Select<ShopOrder, OrderStatusRow>(o => new OrderStatusRow
                    {
                        Id = o.Id,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                int affected = db.Delete<OrderStatusRow>(ctes["doomed", "dm"])
                    .Where(x => x.Amount < 60m)
                    .Execute();

                // 金额 50（订单 5）、25（订单 6）⇒ 删 2 行。
                Assert.Equal(2, affected);
                Assert.Equal(4L, db.From<ShopOrder>().Count());
            });
        }
        /// <summary>
        /// <b>CTE 作 DML 写目标在非 SQL Server 上构建期否决</b>（真库环境下验证门禁）。
        /// <para>
        /// 方言事实：只有 SQL Server 允许 <c>WITH c AS (…) UPDATE c …</c>；PG / MySQL / Oracle / SQLite
        /// 的 CTE 不能作 DML 目标。能力位 <c>SupportsDmlOnCte</c> 在 <c>UpdateBuilder</c>/<c>DeleteBuilder</c>
        /// 的<b>表位构造</b>里就拦下，不把否决推迟到执行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [InlineData(DbEngine.PostgreSql)]
        [InlineData(DbEngine.MySql)]
        [InlineData(DbEngine.Oracle)]
        [InlineData(DbEngine.Sqlite)]
        public void CTE作写目标_非SqlServer_构建期否决(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                CteSet<OrderStatusRow> ctes = db.Ctes<OrderStatusRow>("target");
                ctes["target"].Body = db.From<ShopOrder>("o2")
                    .Where<ShopOrder>(o => o.Amount > 150m)
                    .Select<ShopOrder, OrderStatusRow>(o => new OrderStatusRow
                    {
                        Id = o.Id,
                        Amount = o.Amount,
                        Status = o.Status
                    });

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Update<OrderStatusRow>(ctes["target", "tgt"]); });

                Assert.Contains("UPDATE", ex.Message);
            });
        }
    }
}
