using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SyntaxMatrix
{
    /// <summary>
    /// <b>语法组合矩阵（多表 DML 侧）</b>：<c>db.From&lt;A,B&gt;(…).InnerJoin(…).Update/Delete&lt;Target&gt;()</c>
    /// —— 用连接条件定位目标行、SET 值可来自另一张表。
    /// <para>
    /// 这条链此前只在 <c>23-TempTable</c> 里用<b>临时表</b>验证过（写目标都是 <c>#hot</c>）。
    /// 真实业务表的形态（目标表 + 连接表、跨表 SET、能力位门禁）没有被矩阵覆盖：
    /// Oracle 不支持多表 UPDATE / DELETE，SQLite 支持多表 UPDATE 但不支持多表 DELETE ——
    /// 两组门禁方向相反，正好各钉一条。
    /// </para>
    /// <para>
    /// 种子（<see cref="RealDbJoinScratch"/>）：客户 1 Beijing / 2 Shanghai / 3 Guangzhou / 4 Dave(NULL)；
    /// 订单 1,2→客户1、3,4→客户2、5→客户3、6→客户 99（悬空）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class MultiTableDmlSyntaxMatrixTests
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

        /// <summary>按 id 顺序把「id:状态:金额」拍平。</summary>
        private static string Snapshot(WaahDBLContext db)
        {
            return string.Join(",", db.From<ShopOrder>()
                .Select(o => o)
                .OrderBy<ShopOrder>(o => new object[] { o.Id })
                .ToList()
                .Select(o => o.Id + ":" + o.Status + ":"
                    + o.Amount.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        /// <summary>
        /// <b>多表 UPDATE + 跨表 SET + IN 列表</b>：把客户城市写进订单状态、金额再加 10。
        /// <para>
        /// <c>UPDATE o SET status = c.city, amount = o.amount + 10 FROM smoke_order o
        /// JOIN smoke_customer c ON o.customerid = c.id WHERE c.city IN (北京, 上海)</c>。
        /// 影响 4 行（订单 1–4）；订单 5（广州）、6（无客户）不动。
        /// 断言同时核对<b>跨表写入的值</b>与<b>未命中行原样保留</b> —— 只看行数抓不到「SET 写错列」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多表更新_跨表Set_加In列表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                string[] cities = new string[] { "Beijing", "Shanghai" };

                if (!db.Dialect.Capabilities.SupportsMultiTableUpdate)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<ShopOrder, Customer>("o", "c")
                            .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                            .Update<ShopOrder>()
                            .Set<string, Customer>(o => o.Status, (o, c) => c.City)
                            .Where<ShopOrder, Customer>((o, c) => cities.Contains(c.City)));
                    return;
                }

                int affected = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Update<ShopOrder>()
                    .Set<string, Customer>(o => o.Status, (o, c) => c.City)
                    .Set<decimal, Customer>(o => o.Amount, (o, c) => o.Amount + 10m)
                    .Where<ShopOrder, Customer>((o, c) => cities.Contains(c.City))
                    .Execute();

                Assert.Equal(4, affected);
                Assert.Equal(
                    "1:Beijing:110,2:Beijing:210,3:Shanghai:310,4:Shanghai:410,5:NEW:50,6:NEW:25",
                    Snapshot(db));
            });
        }

        /// <summary>
        /// <b>多表 DELETE + IN 列表</b>：删掉「客户在广州」的订单。
        /// <para>
        /// 期望 1 行（订单 5）；剩余 id 必须恰为 1、2、3、4、6（悬空订单 6 不能因连接而丢）。
        /// </para>
        /// <para>
        /// <b>MySQL 前置</b>：多表 DELETE 按当前库解析目标别名，连接串未指定 Database 时
        /// 报 <c>No database selected</c>；执行前 <c>USE waahdbltest</c>（与 23-TempTable 用例同一约束）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多表删除_接Join与In列表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                string[] cities = new string[] { "Guangzhou" };

                if (!db.Dialect.Capabilities.SupportsMultiTableDelete)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<ShopOrder, Customer>("o", "c")
                            .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                            .Delete<ShopOrder>()
                            .Where<ShopOrder, Customer>((o, c) => cities.Contains(c.City)));
                    return;
                }

                if (engine == DbEngine.MySql)
                {
                    db.Ado.ExecuteSql("USE `waahdbltest`");
                }

                int deleted = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Delete<ShopOrder>()
                    .Where<ShopOrder, Customer>((o, c) => cities.Contains(c.City))
                    .Execute();

                Assert.Equal(1, deleted);

                List<int> remain = db.From<ShopOrder>()
                    .Select(o => o)
                    .OrderBy<ShopOrder>(o => new object[] { o.Id })
                    .ToList()
                    .Select(o => o.Id)
                    .ToList();

                Assert.Equal("1,2,3,4,6", string.Join(",", remain));
            });
        }

        /// <summary>
        /// <b>多表 UPDATE 的目标是 <c>From</c> 的第二张表</b>（<c>From&lt;Order,Customer&gt;.Update&lt;Customer&gt;</c>）。
        /// <para>
        /// 前两条用例的目标都是 <c>From</c> 首表；本条钉住「目标按类型解析、别名跟着换」：
        /// 渲染若仍把首表当目标，SQL Server / PG / MySQL 会把值写进订单表（或直接报表别名不存在）。
        /// 关联收窄到唯一源行（<c>o.Id == 3</c>）让结果确定；最后客户快照与订单快照都核对，防「写串表」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多表更新_目标是第二张表_非From首表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsMultiTableUpdate)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<ShopOrder, Customer>("o", "c")
                            .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                            .Update<Customer>()
                            .Set<string, ShopOrder>(c => c.City, (c, o) => o.OrderNo)
                            .Where<Customer>(c => c.Id == 2));
                    return;
                }

                int affected = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id && o.Id == 3)
                    .Update<Customer>()
                    .Set<string, ShopOrder>(c => c.City, (c, o) => o.OrderNo)
                    .Where<Customer>(c => c.Id == 2)
                    .Execute();

                Assert.Equal(1, affected);

                string customers = string.Join(",", db.From<Customer>()
                    .Select(c => c)
                    .OrderBy<Customer>(c => new object[] { c.Id })
                    .ToList()
                    .Select(c => c.Name + ":" + c.City));

                Assert.Equal("Alice:Beijing,Bob:ORD-003,Carol:Guangzhou,Dave:", customers);
                Assert.Equal(
                    "1:PAID:100,2:NEW:200,3:PAID:300,4:PAID:400,5:NEW:50,6:NEW:25",
                    Snapshot(db));
            });
        }
    }
}
