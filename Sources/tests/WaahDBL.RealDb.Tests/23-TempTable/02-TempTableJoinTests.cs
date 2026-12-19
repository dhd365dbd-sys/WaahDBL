using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>临时表与实体表联表</b>：SELECT / INSERT…SELECT / UPDATE / DELETE 四条路径。
    /// <para>
    /// <b>为什么必须单独测</b>：临时表的 schema 是「覆盖过的」（SQL Server 是 null、MySQL 是库名），
    /// 而联表与子查询的渲染走的是另一条代码路径（<c>MultiTableQueryBuilder</c> / <c>BuildSubquery</c>）——
    /// 那里若直接用实体 schema，会把临时表渲染成 <c>"waahdbltest"."#hot"</c> 或 <c>"waahdbltest"."hot"</c>，运行期报表不存在。
    /// 单表 CRUD 覆盖不到这条路径。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableJoinTests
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

        /// <summary>把实体表里 Id = 1,2 的两行搬进临时表（客户分别是 Alice / Bob）。</summary>
        private static void SeedTemp(WaahDBLContext db, TempTable<ShopOrder> hot)
        {
            List<ShopOrder> rows = new List<ShopOrder>
            {
                new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "ORD-001", Amount = 200m, Status = "PAID" },
                new ShopOrder { Id = 2, CustomerId = 2, OrderNo = "ORD-002", Amount = 300m, Status = "NEW" }
            };

            db.InsertInto<ShopOrder>(hot).Values(rows).Execute();
        }

        /// <summary>
        /// <b>SELECT 联表</b>：临时表（左）JOIN 实体表（右）。
        /// <para>
        /// 断言两点：① 只返回临时表里的 2 行（说明左表确实是临时表、没被当成实体表扫全表）；
        /// ② 客户名来自右表（说明 ON 谓词两侧都正确带上了表名）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表_SELECT_临时表JOIN实体表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_join").Create())
                {
                    SeedTemp(db, hot);

                    var rows = db.From<ShopOrder, Customer>(hot.As("o"), db["c"])
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .Select((o, c) => new { o.Id, o.OrderNo, CustomerName = c.Name })
                        .OrderBy(r => new object[] { r.Id })
                        .ToList();

                    Assert.Equal(2, rows.Count);
                    Assert.Equal("ORD-001,ORD-002", string.Join(",", rows.Select(r => r.OrderNo)));
                    Assert.Equal("Alice,Bob", string.Join(",", rows.Select(r => r.CustomerName)));
                }
            });
        }

        /// <summary>
        /// <b>INSERT … SELECT</b>：把临时表里的行插回实体表（列对齐模式）。
        /// <para>
        /// 断言：实体表从 6 行变 8 行，且临时表里那两个订单号在实体表里出现了两次
        /// （原来各一行 + 新插各一行）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表_INSERT_SELECT_从临时表写入实体表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_ins").Create())
                {
                    SeedTemp(db, hot);

                    int inserted = db.InsertInto<ShopOrder>()
                        .Columns(o => new { o.CustomerId, o.OrderNo, o.Amount, o.Status })
                        .From(db.From<ShopOrder>(hot)
                            .Where(o => o.Amount >= 200m)
                            .Select(o => new { o.CustomerId, o.OrderNo, o.Amount, o.Status }))
                        .Execute();

                    Assert.Equal(2, inserted);
                    Assert.Equal(8L, db.From<ShopOrder>().Count());

                    // ★ 验「插进去的是哪两行、值对不对」——而且必须是**临时表里的值**，不是种子的值：
                    //   种子是 ORD-001/100、ORD-002/200；临时表是 ORD-001/200、ORD-002/300。
                    //   只数行数或只数 ORD-001 的出现次数，抓不到「插错了源」。
                    Assert.Equal(1L, db.From<ShopOrder>()
                        .Where(o => o.OrderNo == "ORD-001" && o.CustomerId == 1 && o.Amount == 200m && o.Status == "PAID")
                        .Count());
                    Assert.Equal(1L, db.From<ShopOrder>()
                        .Where(o => o.OrderNo == "ORD-002" && o.CustomerId == 2 && o.Amount == 300m && o.Status == "NEW")
                        .Count());
                    Assert.Equal(2L, db.From<ShopOrder>().Where(o => o.OrderNo == "ORD-001").Count());

                    // ★ 源（临时表）不该被这次 INSERT…SELECT 改动。
                    Assert.Equal(2L, db.From<ShopOrder>(hot).Count());

                    var srcRows = db.From<ShopOrder>(hot)
                        .Select(o => new { o.OrderNo, o.Amount, o.Status })
                        .OrderBy(o => new object[] { o.OrderNo })
                        .ToList();

                    Assert.Equal("ORD-001:PAID,ORD-002:NEW",
                        string.Join(",", srcRows.Select(r => r.OrderNo + ":" + r.Status)));
                    Assert.Equal(new[] { 200m, 300m }, srcRows.Select(r => r.Amount).ToArray());
                }
            });
        }

        /// <summary>
        /// <b>UPDATE（子查询引用临时表）</b>：只改临时表里出现过的行。
        /// <para>
        /// 这条走的是 <c>BuildSubquery</c> —— 临时表作为子查询的 FROM 源，
        /// schema 覆盖必须在那里也生效（否则 SQL Server 上会生成 <c>[waahdbltest].[#hot]</c>）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表_UPDATE_子查询引用临时表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_upd").Create())
                {
                    SeedTemp(db, hot);

                    int updated = db.Update<ShopOrder>()
                        .Set(o => o.Status, "FROM_TEMP")
                        .Where(o => db.From<ShopOrder>(hot).Where(h => h.Id == o.Id).Any())
                        .Execute();

                    // 临时表里只有 Id=1,2，故只应改 2 行；其余 4 行保持原状。
                    Assert.Equal(2, updated);

                    // ★ 钉住「改的是哪两行」：行数对但改错行，只数 count 是抓不到的。
                    List<string> changed = db.From<ShopOrder>("o")
                        .Where(o => o.Status == "FROM_TEMP")
                        .Select(o => new { o.Id })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList()
                        .Select(r => r.Id.ToString())
                        .ToList();
                    Assert.Equal("1,2", string.Join(",", changed));

                    Assert.Equal(4L, db.From<ShopOrder>().Where(o => o.Status != "FROM_TEMP").Count());

                    // ★ 临时表本身不该被这次 UPDATE 碰过（它是条件源，不是写目标）。
                    List<string> tempStatus = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Status })
                        .OrderBy(o => new object[] { o.Status })
                        .ToList()
                        .Select(r => r.Status)
                        .ToList();
                    Assert.Equal("NEW,PAID", string.Join(",", tempStatus));
                }
            });
        }

        /// <summary>
        /// <b>DELETE（子查询引用临时表）</b>：只删临时表里出现过的行。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表_DELETE_子查询引用临时表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_del").Create())
                {
                    SeedTemp(db, hot);

                    int deleted = db.Delete<ShopOrder>()
                        .Where(o => db.From<ShopOrder>(hot).Where(h => h.Id == o.Id).Any())
                        .Execute();

                    Assert.Equal(2, deleted);

                    // ★ 钉住「剩下的是哪四行」：种子是 Id 1..6，删掉 1、2 后必须剩 3,4,5,6。
                    List<int> remain = db.From<ShopOrder>("o")
                        .Select(o => new { o.Id })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList()
                        .Select(r => r.Id)
                        .ToList();
                    Assert.Equal("3,4,5,6", string.Join(",", remain));
                    Assert.Equal(4L, db.From<ShopOrder>().Count());

                    // ★ 临时表不该被这次 DELETE 碰过。
                    Assert.Equal(2L, db.From<ShopOrder>(hot).Count());
                }
            });
        }

        /// <summary>
        /// <b>对称场景：临时表作 JOIN 右表</b>。
        /// <para>
        /// 走的代码路径不同（右表走 <c>FromTableRef</c> 的表池，左表走 <c>_node.From</c>），
        /// schema 覆盖两边都要生效，否则只有一侧会报表不存在。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 联表_SELECT_实体表JOIN临时表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_right").Create())
                {
                    SeedTemp(db, hot);

                    var rows = db.From<Customer, ShopOrder>(db["c"], hot.As("o"))
                        .InnerJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                        .Select((c, o) => new { CustomerName = c.Name, o.OrderNo })
                        .OrderBy(r => new object[] { r.OrderNo })
                        .ToList();

                    Assert.Equal(2, rows.Count);
                    Assert.Equal("ORD-001,ORD-002", string.Join(",", rows.Select(r => r.OrderNo)));
                    Assert.Equal("Alice,Bob", string.Join(",", rows.Select(r => r.CustomerName)));
                }
            });
        }
        /// <summary>
        /// <b>同一张临时表可以分别用不同别名</b>：<c>hot.As("o")</c> 返回的是<b>别名视图</b>，不改自己。
        /// <para>
        /// 这条用例挡两类回归：
        /// ① <see cref="TempTable{T}.As"/> 若改回「改自身」，第二次 <c>As("x")</c> 会污染第一次用过的东西，
        /// 且单表查询会莫名其妙带上别名；
        /// ② <see cref="TableSlot.As"/> 若忘记带走 schema 覆盖与临时表标记，
        /// SQL Server 会把 <c>#hot</c> 渲染成 <c>[waahdbltest].[#hot]</c>（对象名无效）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 同一临时表_可用不同别名(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_alias").Create())
                {
                    SeedTemp(db, hot);

                    var byO = db.From<ShopOrder, Customer>(hot.As("o"), db["c"])
                        .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                        .Select((o, c) => new { o.OrderNo, CustomerName = c.Name })
                        .OrderBy(r => new object[] { r.OrderNo })
                        .ToList();

                    var byX = db.From<ShopOrder, Customer>(hot.As("x"), db["c"])
                        .InnerJoin<ShopOrder, Customer>((x, c) => x.CustomerId == c.Id)
                        .Select((x, c) => new { x.OrderNo, CustomerName = c.Name })
                        .OrderBy(r => new object[] { r.OrderNo })
                        .ToList();

                    Assert.Equal("ORD-001,ORD-002", string.Join(",", byO.Select(r => r.OrderNo)));
                    Assert.Equal("ORD-001,ORD-002", string.Join(",", byX.Select(r => r.OrderNo)));
                    Assert.Equal("Alice,Bob", string.Join(",", byX.Select(r => r.CustomerName)));

                    // 别名视图不能丢临时表标记（丢了 SQL Server 会加上 [waahdbltest] 前缀）。
                    TableSlot alias = hot.As("o");
                    Assert.True(alias.IsTemp);
                    Assert.Equal("o", alias.Alias);

                    // hot 本身仍是「无别名」的表位：单表查询照常，且不受上面两次 As 影响。
                    Assert.Null(hot.Slot.Alias);
                    Assert.Equal(2L, db.From<ShopOrder>(hot).Count());
                }
            });
        }
    }
}
