using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// 列名是 SQL 保留字（<c>order</c> / <c>select</c> / <c>group</c>）的行类型。
    /// <para>
    /// 用来验「临时表的建表/查询是否真的把标识符用引用符包起来」。
    /// 漏包会直接语法错（<c>order</c> 是 ORDER BY 的关键字），而不是静默错 —— 所以这是条便宜又有效的反向用例。
    /// </para>
    /// </summary>
    [Table("tmp_reserved_row", Schema = RealDbTargets.TestSchema)]
    public class ReservedWordRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>列名 = <c>order</c>（保留字）。</summary>
        [Column(Name = "order", Length = 20)]
        public string OrderCol { get; set; }

        /// <summary>列名 = <c>select</c>（保留字）。</summary>
        [Column(Name = "select", Length = 20)]
        public string SelectCol { get; set; }

        /// <summary>列名 = <c>group</c>（保留字）。</summary>
        [Column(Name = "group", Length = 20)]
        public string GroupCol { get; set; }
    }

    /// <summary>
    /// <b>临时表的反向验证</b>：边界、误解、以及「最怕发生的事」。
    /// <para>
    /// <b>为什么需要这一组</b>：正向用例只能证明「按预期用法能跑」；
    /// 而临时表最危险的失败不是报错，是<b>静默改到别的表</b>。
    /// 这里专门构造「临时表与实体表同名」这种最容易出事的场景，钉住「只删自己」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableNegativeTests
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
        /// <b>临时表与实体表<b>同名</b>：释放时只能删临时表，实体表必须一根毛都不少。</b>
        /// <para>
        /// 这不是臆想的场景 —— 用户完全可能就用手边的表名命名临时表（<c>"smoke_order"</c>）。
        /// 而三种方言上「同名」意味着不同的东西：
        /// MySQL / PostgreSQL / SQLite 的临时表会<b>遮蔽</b>同名实体表（临时表优先级更高），
        /// SQL Server 的 <c>#name</c> 与 <c>name</c> 天然是两张表，Oracle 的 GTT 带 <c>TMP_</c> 前缀 + 随机后缀。
        /// </para>
        /// <para>
        /// <b>这里盯的是 DROP 语句</b>：MySQL 必须用 <c>DROP TEMPORARY TABLE</c>，
        /// 写成了 <c>DROP TABLE</c> 就会<b>把实体表删掉</b>（同名时解析到临时表以外的那张）。
        /// 一旦这条红了，说明方言实现把用户的业务表删了 —— 这是本项目最不能接受的失败。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 与实体表同名_释放只删临时表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                // 种子：smoke_order 有 6 行。
                Assert.Equal(6L, db.From<ShopOrder>().Count());

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("smoke_order").Create())
                {
                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "SAME-1", Amount = 1m, Status = "TMP" }
                    }).Execute();

                    // 走表位读临时表：只应有 1 行。
                    Assert.Equal(1L, db.From<ShopOrder>(hot).Count());
                    Assert.Equal("TMP", db.From<ShopOrder>(hot).Select(o => o.Status).First());
                }

                // ★ 释放之后，实体表必须完好：6 行、且没有那行 TMP 数据。
                Assert.Equal(6L, db.From<ShopOrder>().Count());
                Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.Status == "TMP").Count());

                // 再确认一次内容没被改：订单号仍是种子那 6 个。
                List<string> nos = db.From<ShopOrder>("o")
                    .Select(o => new { o.OrderNo })
                    .OrderBy(o => new object[] { o.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-001,ORD-002,ORD-003,ORD-004,ORD-005,ORD-006", string.Join(",", nos));
            });
        }

        /// <summary>
        /// <b>临时表已被外部删掉时，<c>Dispose</c> 绝不能顺着同名去删实体表。</b>
        /// <para>
        /// 这是「同名」场景里真正危险的那一半：临时表<b>还在</b>时，方言的 <c>DROP</c> 会优先命中临时表，
        /// 看起来一切正常；可一旦临时表先没了（用户手工 DROP、工具清理、上次异常残留被清掉），
        /// 一条不带 schema 限定的 <c>DROP TABLE IF EXISTS "smoke_order"</c> 就会<b>落到同名实体表上</b>。
        /// </para>
        /// <para>
        /// 所以「幂等删除」不能只是 <c>IF EXISTS</c>，还得把表名钉死在<b>临时表所在的命名空间</b>：
        /// PostgreSQL 是 <c>pg_temp</c>、SQLite 是 <c>temp</c>、MySQL 用 <c>DROP TEMPORARY TABLE</c>
        /// （它只会删临时表）、SQL Server 靠 <c>OBJECT_ID('tempdb..#t')</c> 先探。
        /// 这条用例就是把「钉子有没有钉牢」钉住。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表被外部删除后_释放不伤实体表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                Assert.Equal(6L, db.From<ShopOrder>().Count());

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("smoke_order").Create())
                {
                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "GONE-1", Amount = 1m, Status = "TMP" }
                    }).Execute();

                    // 模拟「临时表在外部被删掉」：绕过 TempTable 的 _dropped 标记，直接发方言的删表语句。
                    // Oracle 的 GTT 有数据时不能直接 DROP（ORA-14452），且 ODP.NET 不接受一次发两条语句，
                    // 所以这里拆成 TRUNCATE → DROP 两次。
                    if (engine == DbEngine.Oracle)
                    {
                        string tableRef = RealDbTargets.Quote(engine, hot.MappedName);
                        db.Ado.ExecuteSql("TRUNCATE TABLE " + tableRef);
                        db.Ado.ExecuteSql("DROP TABLE " + tableRef);
                    }
                    else
                    {
                        db.Ado.ExecuteSql(DropTempTableSql(engine, hot));
                    }

                    // 此时临时表已经不在，但 hot 并不知道 —— 退出 using 时它会照常发自己的 DROP。
                }

                // ★ 实体表必须完好。若方言的 DROP 没钉住临时表命名空间，这里就会变成 0 行。
                Assert.Equal(6L, db.From<ShopOrder>().Count());
                Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.Status == "TMP").Count());

                // 重建种子表，避免这条失败时把后续用例连带弄红（表被删的情况下这里会重建）。
                RealDbJoinScratch.Recreate(engine, db);
            });
        }

        /// <summary>
        /// <b>PG 专属：search_path 里含业务 schema 时，外部删除临时表后释放不能删到实体表。</b>
        /// <para>
        /// 上一条用例在 PG 上「碰巧」通过 —— 因为默认 <c>search_path</c> 不含 <c>waahdbltest</c>，
        /// 裸 <c>DROP TABLE IF EXISTS "smoke_order"</c> 根本找不到实体表。
        /// 但真实应用常把业务 schema 放进 search_path，那时风险就暴露了：
        /// 临时表已被删 → 裸名解析到 <c>waahdbltest.smoke_order</c> → <b>实体表被删</b>。
        /// </para>
        /// <para>
        /// 这条用例把 search_path 显式设成会命中的形态，从而让「DROP 是否带 pg_temp 限定」
        /// 变成可观测的差异（不带限定 ⇒ 实体表归零）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void PG_search_path含业务schema_外部删除后不伤实体表()
        {
            WithTables(DbEngine.PostgreSql, db =>
            {
                Assert.Equal(6L, db.From<ShopOrder>().Count());

                // 让裸表名 "smoke_order" 能解析到 waahdbltest.smoke_order（真实应用的常见配置）。
                db.Ado.ExecuteSql("SET search_path TO public, waahdbltest");

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("smoke_order").Create())
                {
                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "GONE-2", Amount = 1m, Status = "TMP" }
                    }).Execute();

                    // 外部把临时表删掉（临时表在 pg_temp）。
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS pg_temp." + RealDbTargets.Quote(DbEngine.PostgreSql, hot.MappedName));
                }

                // ★ 修复后：DROP 带 pg_temp 限定 ⇒ 找不到就跳过 ⇒ 实体表仍是 6 行。
                //   修复前：裸 DROP TABLE IF EXISTS "smoke_order" ⇒ 命中 waahdbltest.smoke_order ⇒ 这里会变成 0。
                Assert.Equal(6L, db.From<ShopOrder>().Count());
                Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.Status == "TMP").Count());

                RealDbJoinScratch.Recreate(DbEngine.PostgreSql, db);
            });
        }

        /// <summary>
        /// <b>释放后继续用表位 → 明确抛，而不是静默读到同名实体表。</b>
        /// <para>
        /// 这是「删除」这件事最坏的意外形态：临时表已释放，但表位里只有一个名字，
        /// 而 MySQL / PostgreSQL / SQLite 上临时表是<b>遮蔽</b>同名实体表的 ——
        /// 临时表一消失，同一个名字就落到业务表上，<b>查询不会报错</b>，只是数据悄悄换了一张表。
        /// </para>
        /// <para>
        /// 所以 <see cref="TempTable{T}.Slot"/> 在已释放时直接抛。用例故意用同名（<c>smoke_order</c>）
        /// 构造这个陷阱：若实现不拦，下面会「成功地」读到 6 行业务数据而不是报错。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 释放后继续用表位_明确抛而不是读到实体表(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                Assert.Equal(6L, db.From<ShopOrder>().Count());

                TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("smoke_order").Create();
                db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                {
                    new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "GONE-3", Amount = 1m, Status = "TMP" }
                }).Execute();
                hot.Drop();

                // ★ 必须抛（客户端拒绝），而不是「凑巧读到同名实体表的 6 行」。
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.From<ShopOrder>(hot).Count(); });

                Assert.Contains("已释放", ex.Message);

                // 显式用 hot.Slot 也一样拦（两条入口同一个守卫）。
                Assert.Throws<InvalidOperationException>(delegate { TableSlot ignored = hot.Slot; });

                // 实体表的数据完好（没被读到、更没被改）。
                Assert.Equal(6L, db.From<ShopOrder>().Count());
                Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.Status == "TMP").Count());
            });
        }

        /// <summary>
        /// <b>释放后，<b>提前捕获的</b>表位（含别名视图）在所有入口都必须被拒。</b>
        /// <para>
        /// 上一条只防住了「通过 <c>hot.Slot</c> / <c>hot</c> 现取表位」这一种写法。
        /// 但真实代码更常见的形态是<b>先把表位存进变量</b>：
        /// <c>var slot = hot.As("o");</c> —— 这之后 <c>using</c> 结束，变量还在，
        /// 继续拿它拼 SQL 就会静默命中同名实体表（MySQL / PG / SQLite 的遮蔽）。
        /// </para>
        /// <para>
        /// 所以表位自带「存活探针」：所有「表位 → 表元数据」的入口
        /// （<c>From</c> / <c>InsertInto</c> / <c>Update</c> / <c>Delete</c> / <c>Upsert</c> / <c>Truncate</c>）
        /// 都会先问一句「这张表还在吗」。六个入口逐个断言，少一个就是一个漂移缺口。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 释放后_捕获的表位在所有入口都被拒(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                TableSlot plain;
                TableSlot aliased;

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("smoke_order").Create())
                {
                    plain = hot.Slot;
                    aliased = hot.As("o");

                    db.InsertInto<ShopOrder>(hot).Values(new List<ShopOrder>
                    {
                        new ShopOrder { Id = 1, CustomerId = 1, OrderNo = "CAP-1", Amount = 1m, Status = "TMP" }
                    }).Execute();
                }

                // ① 查询（单表 / 别名视图 / 多表）
                Assert.Throws<InvalidOperationException>(delegate { db.From<ShopOrder>(plain).Count(); });
                Assert.Throws<InvalidOperationException>(delegate { db.From<ShopOrder>(aliased).Count(); });
                // 多表入口：带上真实关联条件，让它先过「笛卡尔积」形状检查，才能验到存活检查。
                Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.From<ShopOrder, Customer>(aliased, db["c"])
                            .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                            .Count();
                    });

                // ② 写入四件套
                Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.InsertInto<ShopOrder>(plain).Values(new List<ShopOrder>
                        {
                            new ShopOrder { Id = 2, CustomerId = 1, OrderNo = "CAP-2", Amount = 2m, Status = "NEW" }
                        }).Execute();
                    });

                Assert.Throws<InvalidOperationException>(
                    delegate { db.Update<ShopOrder>(plain).Set(o => o.Status, "X").Where(o => o.Id == 1).Execute(); });

                Assert.Throws<InvalidOperationException>(
                    delegate { db.Delete<ShopOrder>(plain).Where(o => o.Id == 1).Execute(); });

                Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.Upsert<ShopOrder>(plain).Values(new ShopOrder
                        {
                            Id = 1, CustomerId = 1, OrderNo = "CAP-U", Amount = 3m, Status = "NEW"
                        }).Execute();
                    });

                // ③ 清空（TRUNCATE 不走表位解析器，单独加的检查）
                Assert.Throws<InvalidOperationException>(delegate { db.Truncate<ShopOrder>(plain); });

                // ④ 实体表必须一次都没被碰过（六个入口但凡漏一个，这里就会变）。
                Assert.Equal(6L, db.From<ShopOrder>().Count());
                Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.Status == "TMP" || o.Status == "X").Count());
                Assert.Equal(0L, db.From<ShopOrder>().Where(o => o.OrderNo == "CAP-1" || o.OrderNo == "CAP-U").Count());
            });
        }

        /// <summary>按方言拼「删掉这张临时表」的 SQL（用于模拟外部删除）。</summary>
        private static string DropTempTableSql(DbEngine engine, TempTable<ShopOrder> hot)
        {
            switch (engine)
            {
                case DbEngine.MySql:
                    // MySQL 的临时表带库名（连接无默认库）。
                    return "DROP TEMPORARY TABLE IF EXISTS `waahdbltest`." + RealDbTargets.Quote(engine, hot.MappedName);

                case DbEngine.PostgreSql:
                    // PostgreSQL 的临时表在 pg_temp，必须显式指定，否则会落到同名实体表上。
                    return "DROP TABLE IF EXISTS pg_temp." + RealDbTargets.Quote(engine, hot.MappedName);

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS temp." + RealDbTargets.Quote(engine, hot.MappedName);

                default:
                    // SQL Server（#t）/ Oracle（TMP_xxx）：名字本身就是独立的
                    //（Oracle 的两步走在上面的调用处特判）。
                    return "DROP TABLE " + RealDbTargets.Quote(engine, hot.MappedName);
            }
        }

        /// <summary>
        /// <b>保留字列名</b>：<c>order</c> / <c>select</c> / <c>group</c> 三个 SQL 关键字的列，
        /// 建表、写入、按它们过滤与排序都要正常。
        /// <para>
        /// 验的是「标识符有没有被引用符包住」。漏一处就是语法错（不是静默错），
        /// 但会因为「只在特定列名上炸」而很难提前发现 —— 钉在用例里最省事。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 保留字列名_建写查都能用(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ReservedWordRow> hot = db.TempTable<ReservedWordRow>("neg_kw").Create())
            {
                db.InsertInto<ReservedWordRow>(hot).Values(new List<ReservedWordRow>
                {
                    new ReservedWordRow { Id = 1, OrderCol = "o1", SelectCol = "s1", GroupCol = "g1" },
                    new ReservedWordRow { Id = 2, OrderCol = "o2", SelectCol = "s2", GroupCol = "g2" }
                }).Execute();

                // 按保留字列过滤（WHERE "order" = …）。
                Assert.Equal(1L, db.From<ReservedWordRow>(hot).Where(x => x.OrderCol == "o1").Count());

                // 按保留字列排序 + 投影（SELECT "select" … ORDER BY "group" DESC）。
                List<string> projected = db.From<ReservedWordRow>(hot)
                    .Select(x => new { x.Id, x.SelectCol, x.GroupCol })
                    .OrderBy(x => new object[] { x.GroupCol.Desc() })
                    .ToList()
                    .Select(r => r.Id + ":" + r.SelectCol + ":" + r.GroupCol)
                    .ToList();

                Assert.Equal("2:s2:g2,1:s1:g1", string.Join(",", projected));

                // 按保留字列更新（UPDATE … SET "order" = …）。
                int updated = db.Update<ReservedWordRow>(hot)
                    .Set(x => x.OrderCol, "o1-new")
                    .Where(x => x.Id == 1)
                    .Execute();

                Assert.Equal(1, updated);
                Assert.Equal("o1-new", db.From<ReservedWordRow>(hot).Where(x => x.Id == 1).Select(x => x.OrderCol).First());
                Assert.Equal("o2", db.From<ReservedWordRow>(hot).Where(x => x.Id == 2).Select(x => x.OrderCol).First());
            }
        }
    }
}
