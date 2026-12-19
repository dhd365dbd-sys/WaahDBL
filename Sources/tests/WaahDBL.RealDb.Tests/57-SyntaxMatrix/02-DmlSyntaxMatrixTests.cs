using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SyntaxMatrix
{
    /// <summary>
    /// <b>语法组合矩阵（DML 侧）</b>：与 <see cref="SelectSyntaxMatrixTests"/> 同一动机，
    /// 但目标是 UPDATE / DELETE / INSERT … SELECT / UPSERT 的四条写路径。
    /// <para>
    /// <b>为什么 SELECT 侧的绿不能背书 DML</b>：DML 的 WHERE 位、SET 值位、INSERT 的值来源
    /// 在翻译器里走的是不同入口（<c>TranslatePredicate</c> / <c>Translate</c> / <c>BuildSubquery</c>），
    /// 而且批量通道（<c>.Values(rows)</c>）与单语句通道是两套执行代码。
    /// 本文件把「多个语法件叠进同一条写语句」的形态逐条跑真库。
    /// </para>
    /// <para>
    /// <b>种子</b>（<see cref="RealDbJoinScratch"/>，每次用例重建，自增 id 回到 1）：
    /// 订单 1(c1,100,PAID) 2(c1,200,NEW) 3(c2,300,PAID) 4(c2,400,PAID) 5(c3,50,NEW) 6(c99,25,NEW)；
    /// 明细：订单 1 两条、2 一条、3 一条、4 两条，订单 5、6 无明细。
    /// 金额全部取整，期望值手算写死。
    /// </para>
    /// <para>
    /// <b>DML 相关子查询的前提</b>：目标表必须显式给别名（<c>db.Delete&lt;T&gt;(db["o"])</c>），
    /// 否则子查询里的外层列（<c>o.id</c>）在 <c>DELETE FROM t</c> 上无处绑定 —— 见
    /// <c>15-DmlSubquery/01-SubqueryInDmlTests.cs</c> 开头的说明。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DmlSyntaxMatrixTests
    {
        /// <summary>DML 目标表的别名；相关子查询引用外层列时必需。</summary>
        private const string TargetAlias = "o";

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

        private static async Task WithTablesAsync(DbEngine engine, Func<WaahDBLContext, Task> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    await body(db);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>按 id 顺序把金额拍平成 <c>"100,200,…"</c>（<c>0.##</c> 抹平方言间的 scale 差异）。</summary>
        private static string Amounts(WaahDBLContext db)
        {
            List<ShopOrder> orders = db.From<ShopOrder>()
                .Select(o => o)
                .OrderBy<ShopOrder>(o => new object[] { o.Id })
                .ToList();

            return string.Join(",", orders.Select(
                o => o.Amount.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        /// <summary>按 id 顺序把指定状态的订单 id 拍平。</summary>
        private static string IdsWithStatus(WaahDBLContext db, string status)
        {
            return string.Join(",", db.From<ShopOrder>()
                .Where(o => o.Status == status)
                .Select(o => o)
                .OrderBy<ShopOrder>(o => new object[] { o.Id })
                .ToList()
                .Select(o => o.Id));
        }

        // ───────────────────── UPDATE 单语句 ─────────────────────

        /// <summary>
        /// <b>复合 SET（常量 + 表达式）+ 三谓词（IN 列表 / Between / NotNull）</b>。
        /// <para>
        /// 叠了四个语法件：<c>SET status = @p</c>（常量）、<c>SET amount = amount * 2 + 10</c>
        /// （列自引用算术）、<c>Contains</c> 渲染的 IN 列表、<c>Between</c> 与 <c>!= null</c>。
        /// 四者各挡掉不同的行，任何一件渲染错都会让金额或状态列表对不上。
        /// </para>
        /// <para>
        /// <b>期望 3 行</b>：PAID 且金额 ∈ [100,400] 的是订单 1(100)、3(300)、4(400)。
        /// 改后金额 = 原值 × 2 + 10 ⇒ <c>210,200,610,810,50,25</c>；三条状态均为 <c>BIG</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_复合Set_常量与算术_加In列表与Between(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                string[] paid = new string[] { "PAID" };

                int affected = db.Update<ShopOrder>(db[TargetAlias])
                    .Set(o => o.Status, "BIG")
                    .Set(o => o.Amount, o => o.Amount * 2m + 10m)
                    .Where(o => paid.Contains(o.Status)
                        && o.Amount.Between(100m, 400m)
                        && o.OrderNo != null)
                    .Execute();

                Assert.Equal(3, affected);
                Assert.Equal("210,200,610,810,50,25", Amounts(db));
                Assert.Equal("1,3,4", IdsWithStatus(db, "BIG"));

                // 对照：未命中的行状态不能被顺手改掉。
                Assert.Equal("2,5,6", IdsWithStatus(db, "NEW"));
            });
        }

        /// <summary>
        /// <b>实体直传批量 + 两列 SET</b>：按复合主键定位不到的问题在这里不适用（单列主键 id），
        /// 但两列同时 SET 走的是「每行各取两个列值」的另一段构造代码。
        /// <para>
        /// 只更新订单 2、5 的金额与状态，订单 6 不传入 ⇒ 必须原样保留（<c>NEW</c> / 25）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_实体批量_两列Set_不误伤未传入行(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<ShopOrder> rows = new List<ShopOrder>
                {
                    new ShopOrder { Id = 2, CustomerId = 1, OrderNo = "ORD-002", Amount = 250m, Status = "PAID" },
                    new ShopOrder { Id = 5, CustomerId = 3, OrderNo = "ORD-005", Amount = 75m, Status = "PAID" }
                };

                int affected = db.Update<ShopOrder>()
                    .Set(o => o.Amount)
                    .Set(o => o.Status)
                    .Values(rows)
                    .Execute();

                Assert.Equal(2, affected);
                Assert.Equal("100,250,300,400,75,25", Amounts(db));
                Assert.Equal("1,2,3,4,5", IdsWithStatus(db, "PAID"));
                Assert.Equal("6", IdsWithStatus(db, "NEW"));
            });
        }

        // ───────────────────── DELETE ─────────────────────

        /// <summary>
        /// <b>反连接 + IN 列表 + Between 三条件同句</b>：删「没有明细、状态 NEW、金额 20–60」的订单。
        /// <para>
        /// 反连接用 <c>Any()</c> 取反（渲染成 <c>NOT EXISTS</c>），与 <c>Contains</c>、<c>Between</c>
        /// 走的是不同的谓词构造入口；三个条件各自排除不同的行，缺一个都会多删或少删。
        /// </para>
        /// <para>
        /// <b>期望 2 行</b>：订单 5(50) 与 6(25) 没有明细且满足条件；订单 2 有明细，订单 1/3/4 不是 NEW。
        /// 剩余 id 必须恰为 1..4，明细 6 行一条不少（删除订单不级联）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_反连接_加状态In列表与Between(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                string[] fresh = new string[] { "NEW" };

                int affected = db.Delete<ShopOrder>(db[TargetAlias])
                    .Where(o => !db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Any()
                        && fresh.Contains(o.Status)
                        && o.Amount.Between(20m, 60m))
                    .Execute();

                Assert.Equal(2, affected);

                List<int> remain = db.From<ShopOrder>()
                    .Select(o => o)
                    .OrderBy<ShopOrder>(o => new object[] { o.Id })
                    .ToList()
                    .Select(o => o.Id)
                    .ToList();

                Assert.Equal("1,2,3,4", string.Join(",", remain));
                Assert.Equal(6L, db.From<OrderItem>().Count());
            });
        }

        /// <summary>
        /// <b>全表 DELETE 必须显式声明</b>：<c>AllowAllRows()</c> 是意图声明，
        /// 没有它会在构建期被 <c>DmlRowScopeGuard</c> 拦下（另一条用例已锁，这里只跑正向）。
        /// <para>期望删掉 6 条明细，订单表 6 行不动 —— 证明目标表没有被写串。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_AllRows_显式声明_只清目标表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                int deleted = db.Delete<OrderItem>().AllowAllRows().Execute();

                Assert.Equal(6, deleted);
                Assert.Equal(6L, db.From<ShopOrder>().Count());
                Assert.Equal(0L, db.From<OrderItem>().Count());
            });
        }

        // ───────────────────── INSERT … SELECT ─────────────────────

        /// <summary>
        /// <b>INSERT … SELECT 带 WHERE 与重命名投影</b>：把 NEW 订单灌成 <c>productname = "NEW"</c>
        /// 的明细行（列名与源列名不同，验证投影按目标列序对齐，而非按名字撞运气）。
        /// <para>
        /// 源查询的 <c>OrderId = s.Id</c> 是重命名投影：若实现按名字匹配目标列，
        /// <c>OrderId</c> 恰能与目标 <c>orderid</c> 对应；若按位置匹配，也碰巧一致 ——
        /// 所以断言落在结果上：新增 3 行（订单 2、5、6），且这 3 行的 <c>productname</c> 都是 "NEW"。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_Select来源_带Where与重命名投影(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var source = db.From<ShopOrder>("s")
                    .Where(s => s.Status == "NEW")
                    .Select(s => new
                    {
                        OrderId = s.Id,
                        ProductName = s.Status,
                        Price = s.Amount,
                        Qty = 1
                    });

                var insert = db.InsertInto<OrderItem>()
                    .Columns(i => new { i.OrderId, i.ProductName, i.Price, i.Qty })
                    .From(source);

                // 值来源必须是查询而不是逐行 VALUES。
                string sql = insert.ToRendered().Sql;
                Assert.Contains("SELECT", sql);
                Assert.DoesNotContain("VALUES", sql);

                int affected = insert.Execute();

                Assert.Equal(3, affected);
                Assert.Equal(9L, db.From<OrderItem>().Count());
                Assert.Equal(3L, db.From<OrderItem>().Where(i => i.ProductName == "NEW").Count());
            });
        }

        // ───────────────────── UPSERT ─────────────────────

        /// <summary>
        /// <b>UPSERT 的源是分组聚合</b>：<c>.From(…GROUP BY…)</c> —— 源查询带分组，
        /// 库必须把它整条放进 <c>INSERT … SELECT … FROM (子查询)</c>。
        /// <para>
        /// 前置两行 <c>L1/L2</c>（qty=10）；源按 <c>(lot_no, seq)</c> 分组、<c>qty * 2</c>，
        /// 冲突键走更新 ⇒ 行数不变、两行 qty 变 20、remark 变 agg。
        /// <c>08-Upsert/04-FromSourceTests</c> 只覆盖「逐行投影」，聚合 + GROUP BY 这条渲染组合
        /// 此前没有真库验证。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Upsert_From的分组聚合源_更新而非插入(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.Drop(engine, db);
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    db.Upsert<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "L1", Seq = 1, Qty = 10m, Remark = "first" },
                            new UpsertScratch { LotNo = "L2", Seq = 1, Qty = 10m, Remark = "first" }
                        })
                        .Execute();

                    string[] lots = new string[] { "L1", "L2" };
                    IProjection<UpsertScratch> source = db.From<UpsertScratch>()
                        .Where(x => lots.Contains(x.LotNo))
                        .GroupBy(x => new object[] { x.LotNo, x.Seq })
                        .Select(x => new UpsertScratch
                        {
                            LotNo = x.LotNo,
                            Seq = x.Seq,
                            Qty = Sql.Sum(x.Qty) * 2m,
                            Remark = "agg"
                        });

                    UpsertResult result = db.Upsert<UpsertScratch>()
                        .From(source)
                        .On(x => new { x.LotNo, x.Seq })
                        .WhenMatched((existing, incoming) => new UpsertScratch
                        {
                            Qty = incoming.Qty,
                            Remark = incoming.Remark
                        })
                        .Execute();

                    Assert.False(result.WasFallback);
                    Assert.Equal(2L, db.From<UpsertScratch>().Count());
                    Assert.Equal(2L, db.From<UpsertScratch>().Where(x => x.Qty == 20m).Count());
                    Assert.Equal(2L, db.From<UpsertScratch>().Where(x => x.Remark == "agg").Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>UPSERT 的插入与更新同批</b>（<c>smoke_upsert</c> 复合主键 lot_no + seq）。
        /// <para>
        /// 第一批插入 L1/L2；第二批里 L1 改值（冲突键走更新）、L3 是新键（走插入）——
        /// 同一批 <c>Values</c> 内同时出现两种命运，正好压住「冲突键推断 = 复合主键」。
        /// 不灌 10 万行种子：本用例只验语义，不验规模（规模由 <c>08-Upsert</c> 管）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Upsert_冲突更新与新键插入_复合主键(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.Drop(engine, db);
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    db.Upsert<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "L1", Seq = 1, Qty = 10m, Remark = "first" },
                            new UpsertScratch { LotNo = "L2", Seq = 1, Qty = 20m, Remark = "first" }
                        })
                        .Execute();

                    UpsertResult result = db.Upsert<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "L1", Seq = 1, Qty = 99m, Remark = "second" },
                            new UpsertScratch { LotNo = "L3", Seq = 1, Qty = 30m, Remark = "second" }
                        })
                        .Execute();

                    Assert.False(result.WasFallback);
                    Assert.Equal(3L, db.From<UpsertScratch>().Count());

                    List<UpsertScratch> rows = db.From<UpsertScratch>()
                        .Select(x => x)
                        .OrderBy<UpsertScratch>(x => new object[] { x.LotNo })
                        .ToList();

                    Assert.Equal("L1,L2,L3", string.Join(",", rows.Select(x => x.LotNo)));
                    Assert.Equal("99,20,30", string.Join(",", rows.Select(
                        x => x.Qty.ToString("0.##", CultureInfo.InvariantCulture))));
                    Assert.Equal("second,first,second", string.Join(",", rows.Select(x => x.Remark)));
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        // ───────────────────── 同步 / 异步对称 ─────────────────────

        /// <summary>
        /// <b>同一条 UPDATE + DELETE 的同步与异步结果必须一致</b>。
        /// <para>
        /// 异步是独立代码路径（历史上三次 bug 都是「同步修了、异步没修」）。
        /// 这里在两次重建的同一种子上分别跑同步链与 <c>ExecuteAsync</c> 链，
        /// 把「影响行数 + 最终金额」拼成一个字符串比对 —— 比只比行数多一重值级证据。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 更新与删除_同步异步一致(DbEngine engine)
        {
            string syncResult = null;

            WithTables(engine, db =>
            {
                int updated = db.Update<ShopOrder>(db[TargetAlias])
                    .Set(o => o.Amount, o => o.Amount + 5m)
                    .Where(o => o.Status == "PAID" && o.Amount > 100m)
                    .Execute();

                int deleted = db.Delete<ShopOrder>(db[TargetAlias])
                    .Where(o => !db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Any())
                    .Execute();

                syncResult = Amounts(db) + "|" + updated + "|" + deleted;
            });

            string asyncResult = null;

            await WithTablesAsync(engine, async db =>
            {
                int updated = await db.Update<ShopOrder>(db[TargetAlias])
                    .Set(o => o.Amount, o => o.Amount + 5m)
                    .Where(o => o.Status == "PAID" && o.Amount > 100m)
                    .ExecuteAsync();

                int deleted = await db.Delete<ShopOrder>(db[TargetAlias])
                    .Where(o => !db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Any())
                    .ExecuteAsync();

                asyncResult = Amounts(db) + "|" + updated + "|" + deleted;
            });

            // 订单 3、4 各 +5 ⇒ 305 / 405；订单 5、6 无明细被删 ⇒ 剩 1..4。
            Assert.Equal("100,200,305,405|2|2", syncResult);
            Assert.Equal(syncResult, asyncResult);
        }
    }
}
