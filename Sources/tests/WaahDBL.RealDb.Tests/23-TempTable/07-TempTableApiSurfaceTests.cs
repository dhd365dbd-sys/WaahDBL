using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>带「非主键唯一列」的行类型：验临时表是否把 <c>IsUnique</c> 落成 UNIQUE 约束。</summary>
    [WaahDBL.Metadata.Table("tmp_uq_row", Schema = RealDbTargets.TestSchema)]
    public class UniqueCodeRow
    {
        /// <summary>主键。</summary>
        [WaahDBL.Metadata.Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>业务唯一键（UPSERT 的冲突键）。</summary>
        /// <remarks>
        /// 必须给 <c>Length</c>：不给会映射成 <c>nvarchar(max)</c>，而 SQL Server 不允许它做索引键
        /// （<c>Column 'code' … is of a type that is invalid for use as a key column in an index</c>）。
        /// </remarks>
        [WaahDBL.Metadata.Column(Name = "code", IsUnique = true, Length = 50)]
        public string Code { get; set; }

        /// <summary>值。</summary>
        [WaahDBL.Metadata.Column(Name = "qty")]
        public decimal Qty { get; set; }
    }

    /// <summary>
    /// <b>临时表当作「一张表」用</b>：把查询侧的所有能力都过一遍。
    /// <para>
    /// <b>为什么要有这一组</b>：临时表的自测很容易只覆盖 CRUD，得出「支持了」的结论；
    /// 但用户写 SQL 时用的是<b>整套</b>查询能力 —— 集合运算、分组、派生表、OUTPUT。
    /// 这些路径各有自己的渲染器入口，谁也不能替谁担保（前一轮就因此漏了 TRUNCATE / UPSERT 的 schema 解析）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableApiSurfaceTests
    {
        private static List<ShopOrder> Rows(params int[] ids)
        {
            List<ShopOrder> rows = new List<ShopOrder>();
            for (int i = 0; i < ids.Length; i++)
            {
                rows.Add(new ShopOrder
                {
                    Id = ids[i],
                    CustomerId = 1,
                    OrderNo = "API-" + ids[i],
                    Amount = ids[i] * 10m,
                    Status = (ids[i] % 2 == 0) ? "NEW" : "PAID"
                });
            }

            return rows;
        }

        /// <summary>
        /// <b>集合运算：两张临时表 UNION / EXCEPT</b>。
        /// <para>
        /// 集合运算走的是 <c>SetOperationBuilder</c> —— 它自己不拼 FROM，而是把两侧的 SELECT 节点包起来。
        /// 因此两侧表位的 schema 覆盖必须在<b>各自的节点</b>里生效；任何一侧回退到 <c>waahdbltest</c>，
        /// PG / Oracle 就会报对象不存在。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表_集合运算(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> left = db.TempTable<ShopOrder>("api_u1").Create())
            using (TempTable<ShopOrder> right = db.TempTable<ShopOrder>("api_u2").Create())
            {
                db.InsertInto<ShopOrder>(left).Values(Rows(1, 2)).Execute();
                db.InsertInto<ShopOrder>(right).Values(Rows(2, 3)).Execute();

                var union = db.From<ShopOrder>(left).Select(o => o)
                    .Union(db.From<ShopOrder>(right).Select(o => o))
                    .OrderBy(o => new object[] { o.Id });

                List<int> unionIds = union.ToList().Select(o => o.Id).ToList();
                Assert.Equal("1,2,3", string.Join(",", unionIds));

                var except = db.From<ShopOrder>(left).Select(o => o)
                    .Except(db.From<ShopOrder>(right).Select(o => o))
                    .OrderBy(o => new object[] { o.Id });

                List<int> exceptIds = except.ToList().Select(o => o.Id).ToList();
                Assert.Equal("1", string.Join(",", exceptIds));
            }
        }

        /// <summary>
        /// <b>分组 + HAVING + COUNT</b>：临时表上的聚合查询。
        /// <para>
        /// 分组链会重写 SELECT 列表（<c>GROUP BY</c> + 聚合函数），是最容易把表位信息丢掉的一条路径。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表_分组与HAVING(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("api_group").Create())
            {
                // 1/3/5 → PAID，2/4 → NEW：PAID 3 行、NEW 2 行。
                db.InsertInto<ShopOrder>(hot).Values(Rows(1, 2, 3, 4, 5)).Execute();

                var groups = db.From<ShopOrder>(hot)
                    .GroupBy(o => new object[] { o.Status })
                    .Having(o => Sql.Count() > 2)
                    .Select(o => new { o.Status, N = Sql.Count() })
                    .ToList();

                Assert.Single(groups);
                Assert.Equal("PAID", groups[0].Status);
                Assert.Equal(3, groups[0].N);
            }
        }

        /// <summary>
        /// <b>临时表作派生表的外层表位</b>（<c>FROM #hot o JOIN (子查询) t ON …</c>）。
        /// <para>
        /// 与「临时表 ⋈ 实体表」的区别：右侧是一段<b>子查询</b>而不是实体表，
        /// 表位与派生表的解析路径不同 —— 临时表的 schema 覆盖要在这条路上也生效。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表_与派生表联表(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // 派生表的源是 smoke_orderitem —— 要先把这三张联表种子建出来。
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("api_sub").Create())
                    {
                        db.InsertInto<ShopOrder>(hot).Values(Rows(1, 2, 3)).Execute();

                        var rows = db.From<ShopOrder, OrderLineTotal>(hot.As("o"), db["t"])
                            .WithSubQuery("t", () => db.From<OrderItem>("i")
                                .GroupBy(i => new object[] { i.OrderId })
                                .Select(i => new OrderLineTotal
                                {
                                    OrderId = i.OrderId,
                                    Total = Sql.Sum(i.Price)
                                }))
                            .InnerJoin<ShopOrder, OrderLineTotal>((o, t) => o.Id == t.OrderId)
                            .Select((o, t) => new { o.Id, t.Total })
                            .OrderBy(o => new object[] { o.Id })
                            .ToList();

                        // OrderItem 的种子：订单 1 两条（10 + 15）、订单 2 一条（10）、订单 3 一条（50）
                        // ⇒ 临时表里的 1/2/3 三条都能连上。
                        Assert.Equal(3, rows.Count);
                        Assert.Equal(1, rows[0].Id);
                        Assert.Equal(25m, rows[0].Total);
                        Assert.Equal(new[] { 25m, 10m, 50m }, rows.Select(r => r.Total).ToArray());
                    }
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>按「非主键唯一列」UPSERT 到临时表</b>。
        /// <para>
        /// 这条验的是临时表建表时是否把 <c>[Column(IsUnique = true)]</c> 落成 UNIQUE 约束：
        /// PG 的 <c>ON CONFLICT (col)</c> 与 SQLite 的同名语法<b>都要求存在唯一约束/唯一索引</b>，
        /// 否则分别报 <c>42P10</c> / <c>no unique or exclusion constraint matching</c>；
        /// MySQL 的 <c>ON DUPLICATE KEY UPDATE</c> 没有唯一键时不会触发 duplicate，直接插第二行（更隐蔽：不报错但数据错）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表_按唯一列Upsert(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<UniqueCodeRow> hot = db.TempTable<UniqueCodeRow>("api_uq").Create())
            {
                db.InsertInto<UniqueCodeRow>(hot).Values(new List<UniqueCodeRow>
                {
                    new UniqueCodeRow { Id = 1, Code = "C-1", Qty = 10m }
                }).Execute();

                db.Upsert<UniqueCodeRow>(hot)
                    .On(x => new { x.Code })
                    .Values(new UniqueCodeRow { Id = 99, Code = "C-1", Qty = 77m })
                    .Execute();

                Assert.Equal(1L, db.From<UniqueCodeRow>(hot).Count());
                Assert.Equal(77m, db.From<UniqueCodeRow>(hot).Select(x => x.Qty).First());

                // ★ Upsert 的「更新」是<b>覆盖所有非冲突键列</b> —— 这里连主键 Id 都被改成了 99。
                //   这是 INSERT … ON CONFLICT DO UPDATE / MERGE 的标准语义（不是缺陷）：
                //   不想让某列被覆盖，就得用 .WhenMatched(...) 显式声明要更新的列。
                //   把它钉在用例里，是为了让这个语义显式可见、不被误当成 bug。
                UniqueCodeRow row = db.From<UniqueCodeRow>(hot).Where(x => x.Code == "C-1").First();
                Assert.Equal(99, row.Id);
                Assert.Equal(77m, row.Qty);
            }
        }

        /// <summary>
        /// <b>INSERT … OUTPUT</b> 到临时表（仅 SQL Server 有 OUTPUT 语法）。
        /// <para>
        /// 用途：往临时表灌数时顺手取回数据库生成的值（如自增 Id）。
        /// 临时表在这条路上的关键点仍是 schema 不能带 <c>dbo</c>（否则 <c>[waahdbltest].[#t]</c> 无效）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 临时表_INSERT_OUTPUT()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("api_out").Create())
            {
                var inserted = db.InsertInto<ShopOrder>(hot)
                    .Columns(o => new { o.CustomerId, o.OrderNo, o.Amount, o.Status })
                    .Values(new List<ShopOrder>
                    {
                        new ShopOrder { CustomerId = 1, OrderNo = "OUT-1", Amount = 10m, Status = "NEW" },
                        new ShopOrder { CustomerId = 1, OrderNo = "OUT-2", Amount = 20m, Status = "NEW" }
                    })
                    .Output(o => new { o.Id, o.OrderNo })
                    .ToList();

                Assert.Equal(2, inserted.Count);
                Assert.All(inserted, o => Assert.True(o.Id > 0));

                // ★ OUTPUT 返回的行必须就是刚插进去那两行（按订单号对得上），不是"随便两行"。
                Assert.Equal("OUT-1,OUT-2",
                    string.Join(",", inserted.Select(o => o.OrderNo).OrderBy(x => x).ToList()));

                Assert.Equal(2L, db.From<ShopOrder>(hot).Count());

                // ★ 表里的数据也要逐行验：OUTPUT 的 Id 与表里的 Id 必须一致（同一次插入的产物）。
                List<int> tableIds = db.From<ShopOrder>(hot)
                    .Select(o => new { o.Id })
                    .ToList()
                    .Select(r => r.Id)
                    .OrderBy(x => x)
                    .ToList();

                Assert.Equal(string.Join(",", inserted.Select(o => o.Id).OrderBy(x => x).ToList()),
                    string.Join(",", tableIds));

                // 未显式给的列（CustomerId 给了，Amount/Status 也给了）逐行对得上。
                Assert.Equal(new[] { 10m, 20m },
                    db.From<ShopOrder>(hot).Select(o => new { o.Amount }).OrderBy(o => new object[] { o.Amount })
                        .ToList().Select(r => r.Amount).ToArray());
            }
        }
    }
}
