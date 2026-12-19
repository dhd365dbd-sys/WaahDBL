using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>临时表的「周边能力」</b>：事务、TRUNCATE、UPSERT、双临时表联表、分页、长名。
    /// <para>
    /// <b>为什么单独一组</b>：这些能力都不是临时表<b>自己</b>的 API，而是既有 API 作用在临时表上的结果。
    /// 它们的共同风险是「拿实体元数据代替表位解析」——
    /// 实体有 <c>[Table(Schema="waahdbltest")]</c>，临时表却<b>不该</b>带这个 schema
    /// （SQL Server 的 <c>#t</c> 不能带、MySQL 必须带库名）。
    /// 单表增删改查已经覆盖了 <c>From/Insert/Update/Delete</c> 四条路径，
    /// 但 <c>TRUNCATE</c> / <c>UPSERT</c> 走的是另外的渲染入口，谁也不能替谁担保。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableCoverageTests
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
                    OrderNo = "COV-" + ids[i],
                    Amount = ids[i] * 10m,
                    Status = "NEW"
                });
            }

            return rows;
        }

        /// <summary>
        /// <b>事务内对已存在的临时表做 DML，回滚必须生效</b>。
        /// <para>
        /// 这是最容易被忽略的一条：建表被强制要求在事务外（Oracle 的 DDL 会隐式提交），
        /// 但「建完之后进事务里写」是完全合法且常见的用法 —— 若临时表的 DML 不走事务，
        /// 用户会看到「回滚了但临时表里的数据还在」。
        /// 对 Oracle 的 GTT（ON COMMIT PRESERVE ROWS）尤其要验：它保数据跨提交，但不免疫回滚。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内DML_回滚生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("cov_tx").Create())
            {
                db.InsertInto<ShopOrder>(hot).Values(Rows(1)).Execute();
                Assert.Equal(1L, db.From<ShopOrder>(hot).Count());

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.InsertInto<ShopOrder>(hot).Values(Rows(2)).Execute();
                    Assert.Equal(2L, db.From<ShopOrder>(hot).Count());
                    tx.Rollback();
                }

                // 回滚后只剩事务外写的那一行。
                Assert.Equal(1L, db.From<ShopOrder>(hot).Count());
                Assert.Equal(0L, db.From<ShopOrder>(hot).Where(o => o.Id == 2).Count());
            }
        }

        /// <summary>
        /// <b>TRUNCATE 复用同一张临时表</b>（清空但不重建）。
        /// <para>
        /// 验的是 <c>Truncate&lt;T&gt;(slot)</c> 有没有走<b>表位</b>的 schema 解析 ——
        /// 漏了就会把临时表渲染成 <c>"waahdbltest"."hot"</c>，PG / Oracle 直接报对象不存在。
        /// SQLite 不支持 TRUNCATE（能力位 false），按构建期门禁分流验证。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Truncate_清空后可复用(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("cov_trunc").Create())
            {
                db.InsertInto<ShopOrder>(hot).Values(Rows(1, 2, 3)).Execute();
                Assert.Equal(3L, db.From<ShopOrder>(hot).Count());

                if (!db.Dialect.Capabilities.SupportsTruncate)
                {
                    // SQLite：TRUNCATE 不支持 ⇒ 构建期抛（而不是运行期报语法错）。
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate { db.Truncate<ShopOrder>(hot); });

                    // 用 DELETE 清空后照样能复用（临时表就是普通表）。
                    db.Delete<ShopOrder>(hot).Where(o => o.Id > 0).Execute();
                    Assert.Equal(0L, db.From<ShopOrder>(hot).Count());
                }
                else
                {
                    db.Truncate<ShopOrder>(hot);
                    Assert.Equal(0L, db.From<ShopOrder>(hot).Count());
                }

                // 清空后还能继续写（表还在，不是被删了）。
                db.InsertInto<ShopOrder>(hot).Values(Rows(9)).Execute();
                Assert.Equal(1L, db.From<ShopOrder>(hot).Count());
                Assert.Equal("COV-9", db.From<ShopOrder>(hot).Select(o => o.OrderNo).First());
            }
        }

        /// <summary>
        /// <b>UPSERT 到临时表</b>：按主键去重合并（同一 Id 第二次是更新而不是插入）。
        /// <para>
        /// 两个容易踩的点，都必须真跑：
        /// ① <b>冲突键可以是自增列</b> —— 实体表的 Upsert 禁止拿自增列当冲突键（它不参与插入、
        /// source 里没有这一列），但临时表的自增列是可以显式写值的普通列；
        /// ② <b>SQL Server 要 <c>SET IDENTITY_INSERT</c> 包裹</b>，否则 MERGE 的 INSERT 部分会抛
        /// "Cannot insert explicit value for identity column"。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Upsert_按主键去重合并(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("cov_upsert").Create())
            {
                UpsertResult first = db.Upsert<ShopOrder>(hot).Values(Rows(1, 2)).Execute();
                Assert.True(first.AffectedRows > 0);

                Assert.Equal(2L, db.From<ShopOrder>(hot).Count());

                // 同一个 Id 再 upsert 一次：应更新而不是插第三行。
                db.Upsert<ShopOrder>(hot).Values(new List<ShopOrder>
                {
                    new ShopOrder { Id = 1, CustomerId = 2, OrderNo = "COV-1B", Amount = 999m, Status = "UP" }
                }).Execute();

                Assert.Equal(2L, db.From<ShopOrder>(hot).Count());

                List<string> nos = db.From<ShopOrder>(hot)
                    .Where(o => o.Id == 1)
                    .Select(o => new { o.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("COV-1B", string.Join(",", nos));
                Assert.Equal(999m, db.From<ShopOrder>(hot).Where(o => o.Id == 1).Select(o => o.Amount).First());

                // ★ 另一行必须原封不动 —— 只验被更新那行，抓不到「upsert 把整表覆盖了」这类错。
                ShopOrder untouched = db.From<ShopOrder>(hot).Where(o => o.Id == 2).First();
                Assert.Equal("COV-2", untouched.OrderNo);
                Assert.Equal(20m, untouched.Amount);
                Assert.Equal("NEW", untouched.Status);
            }
        }

        /// <summary>
        /// <b>两张临时表互相 JOIN</b>。
        /// <para>
        /// 已测过「临时表 ⋈ 实体表」，但两<b>张</b>临时表同框是另一码事：
        /// 两个表位的 schema 覆盖要各自生效（SQL Server 的两张 <c>#t</c>、MySQL 的两个库名限定），
        /// 任何一侧回退到 <c>waahdbltest</c> 都会让整条 SQL 报对象不存在。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两张临时表_互相JOIN(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> left = db.TempTable<ShopOrder>("cov_j1").Create())
            using (TempTable<ShopOrder> right = db.TempTable<ShopOrder>("cov_j2").Create())
            {
                db.InsertInto<ShopOrder>(left).Values(Rows(1, 2)).Execute();
                db.InsertInto<ShopOrder>(right).Values(Rows(2, 3)).Execute();

                var rows = db.From<ShopOrder, ShopOrder>(left.As("a"), right.As("b"))
                    .InnerJoin<ShopOrder, ShopOrder>((a, b) => a.Id == b.Id)
                    .Select((a, b) => new { a.Id, LeftNo = a.OrderNo, RightNo = b.OrderNo })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(2, rows[0].Id);
                Assert.Equal("COV-2", rows[0].LeftNo);
                Assert.Equal("COV-2", rows[0].RightNo);
            }
        }

        /// <summary>
        /// <b>分页 / 排序 / 聚合作用在临时表上</b>。
        /// <para>
        /// 临时表的列名/别名走的是同一条渲染路径，理论上无需特判；
        /// 但 SQL Server 的分页要求 <c>ORDER BY</c>、MySQL 的 <c>LIMIT</c> 位置不同 ——
        /// 用真表验证过的规则在临时表上是否同样成立，只有跑一次才算数。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表_分页与聚合(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("cov_page").Create())
            {
                db.InsertInto<ShopOrder>(hot).Values(Rows(1, 2, 3, 4, 5)).Execute();

                List<string> page2 = db.From<ShopOrder>(hot)
                    .Select(o => new { o.Id, o.OrderNo })
                    .OrderBy(o => new object[] { o.Id })
                    .Skip(2).Take(2)
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("COV-3,COV-4", string.Join(",", page2));

                Assert.Equal(5L, db.From<ShopOrder>(hot).Count());
                Assert.Equal(150m, db.From<ShopOrder>(hot).Sum(o => o.Amount));
                Assert.Equal(50m, db.From<ShopOrder>(hot).Max(o => o.Amount));
                Assert.Equal(10m, db.From<ShopOrder>(hot).Min(o => o.Amount));
            }
        }

        /// <summary>
        /// <b>长逻辑名</b>：映射后仍能建、能查、能删。
        /// <para>
        /// Oracle 的表名上限随版本变化（11g / 12.1 是 30，12.2+ 是 128），
        /// 而临时表名 = <c>TMP_</c> + 逻辑名 + 随机后缀，比逻辑名更长。
        /// 这条用例钉住「长名不会在运行期炸」这个契约（真库是 19c，若将来要兼容 11g 需在映射处截断）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 长逻辑名_可用(DbEngine engine)
        {
            const string longName = "cov_long_temp_table_name_for_overflow_check_0123456789";

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>(longName).Create())
            {
                Assert.Equal(longName, hot.LogicalName);

                db.InsertInto<ShopOrder>(hot).Values(Rows(1)).Execute();

                // ★ 长名不影响数据：写入后验值（表名超长若被截断/改写，Id 与订单号会先露馅）。
                Assert.Equal(1L, db.From<ShopOrder>(hot).Count());
                ShopOrder row = db.From<ShopOrder>(hot).First();
                Assert.Equal(1, row.Id);
                Assert.Equal("COV-1", row.OrderNo);
                Assert.Equal(10m, row.Amount);
            }
        }
    }
}
