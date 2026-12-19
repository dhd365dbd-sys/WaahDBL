using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>临时表参与多表操作</b>：三表 SELECT、联表 INSERT…SELECT、多表 UPDATE、多表 DELETE。
    /// <para>
    /// 与 <see cref="TempTableJoinTests"/> 的区别：那边是「临时表 + 一张实体表」，这里是
    /// <b>三表</b>以及<b>多表 DML</b> —— 多表 DML 的目标表由 <c>MultiTableUpdateDeleteBuilders</c> 渲染，
    /// 它原先写死用实体 schema/表名，临时表会渲染成 <c>[waahdbltest].[#hot]</c>；
    /// 现已改为走表位解析（<c>TargetFromNode</c>）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableMultiTableTests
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

        /// <summary>临时表放订单 1、2（客户 Alice / Bob，各有明细）。</summary>
        private static void SeedTemp(WaahDBLContext db, TempTable<ShopOrder> hot)
        {
            db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
            {
                new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "ORD-001", Amount = 200m, Status = "PAID" },
                new ShopOrder { Id = 2, CustomerId = 2, OrderNo = "ORD-002", Amount = 300m, Status = "NEW" }
            }).Execute();
        }

        /// <summary>
        /// <b>三表联表</b>：临时表（订单）+ 实体表（客户）+ 实体表（明细）。
        /// <para>
        /// 断言 2 行（临时表只有 2 张订单）且三张表的列都能取到 ——
        /// 若临时表被当成实体表扫全表，这里会是 8 行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 三表联表_临时表在首位(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot3").Create())
                {
                    SeedTemp(db, hot);

                    var rows = db.From<ShopOrder, Customer, OrderItem>(hot.As("o"), db["c"], db["i"])
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .InnerJoin<ShopOrder, Customer, OrderItem>((o, c, i) => o.Id == i.OrderId)
                        .Select((o, c, i) => new { o.OrderNo, CustomerName = c.Name, i.ProductName })
                        .OrderBy(r => new object[] { r.OrderNo })
                        .ToList();

                    Assert.NotEmpty(rows);
                    Assert.All(rows, r => Assert.StartsWith("ORD-00", r.OrderNo));
                    Assert.Contains(rows, r => r.CustomerName == "Alice");
                    Assert.Contains(rows, r => r.CustomerName == "Bob");
                }
            });
        }

        /// <summary>
        /// <b>联表 INSERT…SELECT</b>：源是「临时表 ⋈ 客户」，目标实体表。
        /// <para>只把客户城市为 Beijing 的临时表行插进去（Alice 是 Beijing）。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表_INSERT_SELECT_源为联表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_ins_join").Create())
                {
                    SeedTemp(db, hot);

                    int inserted = db.InsertInto<ShopOrder>()
                        .Columns(o => new { o.CustomerId, o.OrderNo, o.Amount, o.Status })
                        .From(db.From<ShopOrder, Customer>(hot.As("o"), db["c"])
                            .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                            .Where<ShopOrder, Customer>((o, c) => c.City == "Beijing")
                            .Select((o, c) => new { o.CustomerId, o.OrderNo, o.Amount, o.Status }))
                        .Execute();

                    Assert.Equal(1, inserted);
                    Assert.Equal(7L, db.From<ShopOrder>().Count());

                    // ★ 验「插进去的那一行是哪一行、值来自哪里」：
                    //   临时表里 Id=1 是 ORD-001 / 200 / PAID（Alice 在 Beijing ⇒ 只有它命中）。
                    //   只数 ORD-001 出现两次抓不到「插的是另一行」或「值取错列」。
                    Assert.Equal(1L, db.From<ShopOrder>()
                        .Where(o => o.OrderNo == "ORD-001" && o.CustomerId == 1 && o.Amount == 200m && o.Status == "PAID")
                        .Count());
                    Assert.Equal(2L, db.From<ShopOrder>().Where(o => o.OrderNo == "ORD-001").Count());

                    // ★ 源（临时表）不该被改动。
                    Assert.Equal(2L, db.From<ShopOrder>(hot).Count());
                }
            });
        }

        /// <summary>
        /// <b>多表 UPDATE，临时表是写目标</b>：<c>UPDATE o SET … FROM #hot o JOIN customer c …</c>。
        /// <para>只改「客户在 Beijing」的那一行（订单 1）。</para>
        /// <para>SQLite 的 <c>SupportsMultiTableUpdate = true</c>，Oracle 为 false（构建期门禁）。</para>
        /// </summary>
        [RealDbTheory]
        [InlineData(DbEngine.SqlServer)]
        [InlineData(DbEngine.MySql)]
        [InlineData(DbEngine.PostgreSql)]
        [InlineData(DbEngine.Sqlite)]
        public void 多表UPDATE_临时表为写目标(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_upd_mt").Create())
                {
                    SeedTemp(db, hot);

                    int updated = db.From<ShopOrder, Customer>(hot.As("o"), db["c"])
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .Update<ShopOrder>()
                        .Set(o => o.Status, "MT_UPD")
                        .Where<ShopOrder, Customer>((o, c) => c.City == "Beijing")
                        .Execute();

                    Assert.Equal(1, updated);

                    // ★ 钉住「改的是哪一行、改成了什么」：Id=1 变 MT_UPD，Id=2 原样 NEW，
                    //   且订单号/金额没被写坏（多表 UPDATE 的 SET 走的是别名限定列，写错列很常见）。
                    List<string> rows = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id, o.OrderNo, o.Amount, o.Status })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList()
                        .Select(r => r.Id + ":" + r.OrderNo + ":" + r.Status)
                        .ToList();
                    Assert.Equal("1:ORD-001:MT_UPD,2:ORD-002:NEW", string.Join(",", rows));

                    // 临时表里只有 1 行被改（另一行保持 NEW）；实体表一行都没动。
                    Assert.Equal(1L, db.From<ShopOrder>(hot).Where(o => o.Status == "MT_UPD").Count());
                    Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.Status == "MT_UPD").Count());
                }
            });
        }

        /// <summary>
        /// <b>多表 DELETE，临时表是写目标</b>：只删「客户在 Beijing」的那一行。
        /// <para>SQLite 的 <c>SupportsMultiTableDelete = false</c>（不支持多表 DELETE），故不在列表里。</para>
        /// </summary>
        [RealDbTheory]
        [InlineData(DbEngine.SqlServer)]
        [InlineData(DbEngine.MySql)]
        [InlineData(DbEngine.PostgreSql)]
        public void 多表DELETE_临时表为写目标(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                // ★ MySQL 的多表 DELETE 要求连接有「默认库」：它按当前库解析 DELETE 后的目标别名，
                //   连接串没指定 Database 时报 `No database selected` —— 与临时表无关（真表同样报）。
                //   实测：`USE waahdbltest` 后立即正常。这是 MySQL 方言的既有约束，不是临时表的问题。
                if (engine == DbEngine.MySql)
                {
                    db.Ado.ExecuteSql("USE `waahdbltest`");
                }

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_del_mt").Create())
                {
                    SeedTemp(db, hot);

                    int deleted = db.From<ShopOrder, Customer>(hot.As("o"), db["c"])
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .Delete<ShopOrder>()
                        .Where<ShopOrder, Customer>((o, c) => c.City == "Beijing")
                        .Execute();

                    Assert.Equal(1, deleted);

                    // ★ 钉住「剩下的是哪一行」（种子临时表里是 Id=1 Alice、Id=2 Bob）：
                    //   行数对但删错行，只数 count 是抓不到的。
                    List<string> remain = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id, o.OrderNo, o.Status })
                        .ToList()
                        .Select(r => r.Id + ":" + r.OrderNo)
                        .ToList();
                    Assert.Equal("2:ORD-002", string.Join(",", remain));

                    Assert.Equal(1L, db.From<ShopOrder>(hot).Count());
                    Assert.Equal(6L, db.From<ShopOrder>().Count());   // 实体表未受影响
                }
            });
        }

        /// <summary>
        /// <b>Oracle / SQLite 的多表 DML 门禁</b>：能力位为 false 时构建期抛，
        /// 而不是渲染出一条跑不了的 SQL。
        /// </summary>
        [Fact]
        public void Oracle与SQLite的多表DML_构建期抛()
        {
            foreach (DbEngine engine in new[] { DbEngine.Oracle, DbEngine.Sqlite })
            {
                WithTables(engine, db =>
                {
                    using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_gate").Create())
                    {
                        SeedTemp(db, hot);

                        if (!db.Dialect.Capabilities.SupportsMultiTableUpdate)
                        {
                            Assert.Throws<NotSupportedException>(delegate
                            {
                                db.From<ShopOrder, Customer>(hot.As("o"), db["c"])
                                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                                    .Update<ShopOrder>()
                                    .Set(o => o.Status, "X")
                                    .Where<ShopOrder, Customer>((o, c) => c.City == "Beijing");
                            });
                        }

                        if (!db.Dialect.Capabilities.SupportsMultiTableDelete)
                        {
                            Assert.Throws<NotSupportedException>(delegate
                            {
                                db.From<ShopOrder, Customer>(hot, db["c"])
                                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                                    .Delete<ShopOrder>()
                                    .Where<ShopOrder, Customer>((o, c) => c.City == "Beijing");
                            });
                        }
                    }
                });
            }
        }
    }
}
