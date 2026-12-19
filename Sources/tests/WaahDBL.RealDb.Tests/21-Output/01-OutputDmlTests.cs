using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Output
{
    /// <summary>UPDATE 的新旧对照行（SQL Server 的 <c>inserted</c> / <c>deleted</c>）。</summary>
    public class StatusChange
    {
        public string New { get; set; }

        public string Old { get; set; }
    }

    /// <summary>
    /// <b>DML 返回行集子句（OUTPUT / RETURNING）的真库验证</b> —— UPDATE / DELETE 与<b>联表</b>。
    /// <para>
    /// <b>为什么必须补</b>：渲染层（<c>05-OutputRenderingTests</c>）已覆盖 INSERT/UPDATE/DELETE ×
    /// SS/PG/SQLite 的文本形态与门禁，但<b>真库只有 INSERT 一条</b>（<c>02-Insert/02-ReturningTests</c>）：
    /// UPDATE / DELETE 的 OUTPUT 从未真正执行过，<b>联表 DML 的 OUTPUT 更是一条都没有</b>。
    /// </para>
    /// <para>
    /// <b>为什么联表最值得测</b>：<c>OUTPUT</c> 子句在联表 UPDATE/DELETE 里的位置极讲究 ——
    /// SQL Server 的 <c>OUTPUT</c> 必须写在 <c>FROM</c> <b>之前</b>、<c>SET</c> <b>之后</b>
    ///（<c>UPDATE o SET … OUTPUT INSERTED.id FROM … WHERE …</c>），
    /// 位置错一位就是语法错。文本断言能过不代表真实语法对，只有连库才算数。
    /// </para>
    /// <para>
    /// <b>方言分工</b>（互斥的能力位，故用 <c>[RealDbFact]</c> 而不是 <c>Theory</c>）：
    /// SQL Server 只有 <c>OUTPUT</c>；PG / SQLite 只有 <c>RETURNING</c>；
    /// MySQL / Oracle 两者皆无（构建期否决，由渲染层用例守）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class OutputDmlTests
    {
        private static void WithOrders(DbEngine engine, Action<WaahDBLContext> body)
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
        /// <b>UPDATE 单表 OUTPUT</b>（SS / PG / SQLite）：把金额 &gt; 150 的订单标 VIP，返回被改行的 id。
        /// <para>种子金额 100/200/300/400/50/25 ⇒ 命中订单 2、3、4 三行。</para>
        /// </summary>
        [RealDbTheory]
        [InlineData(DbEngine.SqlServer)]
        [InlineData(DbEngine.PostgreSql)]
        [InlineData(DbEngine.Sqlite)]
        public void UPDATE_单表_OUTPUT_返回被改行(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                List<int> ids = db.Update<ShopOrder>(db["o"])
                    .Set(o => o.Status, "VIP")
                    .Where(o => o.Amount > 150m)
                    .Output<int>((i, d) => i.Id)   // UPDATE 的 Output 只有双参重载（inserted, deleted）
                    .ToList();

                Assert.Equal(3, ids.Count);
                Assert.Equal("2,3,4", string.Join(",", ids.OrderBy(x => x)));

                // 返回的必须真是「被改的那几行」，不是「改完再查」猜出来的。
                Assert.Equal(3L, db.From<ShopOrder>("o").Where(o => o.Status == "VIP").Count());
            });
        }

        /// <summary>
        /// <b>UPDATE 新旧对照</b>（<b>仅 SQL Server</b>）：<c>OUTPUT inserted.status AS New, deleted.status AS Old</c>。
        /// <para>
        /// 只有 SQL Server 有 <c>deleted</c> 伪表（PG/SQLite 的 RETURNING 只给新值），
        /// 所以这是它独有的能力。种子：订单 1、3、4 状态为 PAID。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void UPDATE_新旧对照_仅SqlServer()
        {
            WithOrders(DbEngine.SqlServer, db =>
            {
                List<StatusChange> changes = db.Update<ShopOrder>(db["o"])
                    .Set(o => o.Status, "VIP")
                    .Where(o => o.Status == "PAID")
                    .Output<StatusChange>((i, d) => new StatusChange { New = i.Status, Old = d.Status })
                    .ToList();

                Assert.Equal(3, changes.Count);
                Assert.All(changes, c =>
                {
                    Assert.Equal("VIP", c.New);
                    Assert.Equal("PAID", c.Old);
                });
            });
        }

        /// <summary>
        /// <b>联表 UPDATE 的 OUTPUT</b>（仅 SQL Server）：按客户城市筛订单再改。
        /// <para>
        /// <c>UPDATE o SET status='VIP' OUTPUT INSERTED.id FROM smoke_order o
        /// JOIN smoke_customer c ON c.id = o.customerid WHERE c.city='Beijing'</c>
        /// </para>
        /// <para>
        /// <b>这条是位置敏感点</b>：<c>OUTPUT</c> 必须夹在 <c>SET</c> 与 <c>FROM</c> 之间。
        /// 种子：Alice(1) 在 Beijing，其订单 1、2 ⇒ 改 2 行。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void UPDATE_联表_OUTPUT_按联表条件筛选()
        {
            WithOrders(DbEngine.SqlServer, db =>
            {
                List<int> ids = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Update<ShopOrder>()
                    .Set(o => o.Status, "VIP")
                    .Where<ShopOrder, Customer>((o, c) => c.City == "Beijing")
                    .Output<int>((i, d) => i.Id)
                    .ToList();

                Assert.Equal(2, ids.Count);
                Assert.Equal("1,2", string.Join(",", ids.OrderBy(x => x)));
            });
        }

        /// <summary>
        /// <b>DELETE 单表 OUTPUT</b>（SS / PG / SQLite）：删掉金额 &lt; 60 的订单，返回被删行的 id。
        /// <para>种子金额 100/200/300/400/50/25 ⇒ 删订单 5、6 两行。</para>
        /// </summary>
        [RealDbTheory]
        [InlineData(DbEngine.SqlServer)]
        [InlineData(DbEngine.PostgreSql)]
        [InlineData(DbEngine.Sqlite)]
        public void DELETE_单表_OUTPUT_返回被删行(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                List<int> ids = db.Delete<ShopOrder>(db["o"])
                    .Where(o => o.Amount < 60m)
                    .Output(x => x.Id)
                    .ToList();

                Assert.Equal(2, ids.Count);
                Assert.Equal("5,6", string.Join(",", ids.OrderBy(x => x)));

                // 确认真的删掉了（返回行集是真的删了，不是「先查后删」）。
                Assert.Equal(4L, db.From<ShopOrder>().Count());
            });
        }

        /// <summary>
        /// <b>联表 DELETE 的 OUTPUT</b>（仅 SQL Server）：按客户城市删订单。
        /// <para>
        /// <c>DELETE o OUTPUT DELETED.id FROM smoke_order o
        /// JOIN smoke_customer c ON c.id = o.customerid WHERE c.city='Shanghai'</c>
        /// </para>
        /// <para>种子：Bob(2) 在 Shanghai，其订单 3、4 ⇒ 删 2 行。</para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void DELETE_联表_OUTPUT_按联表条件筛选()
        {
            WithOrders(DbEngine.SqlServer, db =>
            {
                List<int> ids = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Delete<ShopOrder>()
                    .Where<ShopOrder, Customer>((o, c) => c.City == "Shanghai")
                    .Output(x => x.Id)
                    .ToList();

                Assert.Equal(2, ids.Count);
                Assert.Equal("3,4", string.Join(",", ids.OrderBy(x => x)));

                Assert.Equal(4L, db.From<ShopOrder>().Count());
            });
        }

        /// <summary>
        /// <b>INSERT 联表 SELECT 的 OUTPUT</b>（仅 SQL Server）：<c>INSERT INTO … SELECT … OUTPUT …</c>。
        /// <para>
        /// 与已有 <c>02-Insert/02-ReturningTests</c> 的 INSERT…VALUES 互补：
        /// 那条验「插 VALUES 返回自增 id」，这条验「从 SELECT 源插入时 OUTPUT 仍能返回新行」。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void INSERT_来自SELECT的OUTPUT_返回新行()
        {
            WithOrders(DbEngine.SqlServer, db =>
            {
                List<int> ids = db.InsertInto<Customer>()
                    .Columns(c => new { c.Name, c.City })
                    .From(db.From<Customer>("c2")
                        .Where<Customer>(c => c.City == "Beijing")
                        .Select<Customer, Customer>(c => new Customer { Name = "Copy", City = c.City }))
                    .Output(x => x.Id)
                    .ToList();

                Assert.Single(ids);
                Assert.NotEqual(0, ids[0]);

                Assert.Equal(5L, db.From<Customer>().Count());
            });
        }
    }
}
