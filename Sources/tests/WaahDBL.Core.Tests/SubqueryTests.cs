using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>子查询测试用的退款实体（关联订单）。</summary>
    [Table("t_refund", Schema = "dbo")]
    public class RefundProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 6)]
        public decimal Amount { get; set; }
    }

    /// <summary>子查询测试用的订单明细实体（关联客户，有金额）。</summary>
    [Table("t_order_line", Schema = "dbo")]
    public class OrderLineProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "customer_id")]
        public int CustomerId { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 6)]
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// 子查询渲染测试（主计划 §4.3）：EXISTS / IN / scalar 三形态 + 相关子查询。
    /// </summary>
    public class SubqueryTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void Exists_相关子查询()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => db.From<RefundProbe>((string)null)
                        .Where(r => r.OrderId == o.Id)
                        .Any())
                    .ToRendered().Sql;

                Assert.Contains("EXISTS (SELECT 1", sql);
                Assert.Contains("\"r\".\"order_id\" = \"o\".\"Id\"", sql);
            }
        }

        [Fact]
        public void In_子查询()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<CustomerProbe>()
                    .Where(c => c.Id.In(db.From<OrderLineProbe>((string)null)
                        .Where(o => o.Amount > 1000m)
                        .Select(o => o.CustomerId)))
                    .ToRendered().Sql;

                Assert.Contains(" IN (SELECT", sql);
                Assert.Contains("\"o\".\"customer_id\"", sql);
                Assert.Contains("\"o\".\"amount\" > @p0", sql);
            }
        }

        [Fact]
        public void Scalar_子查询在投影列表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new
                    {
                        o.Id,
                        RefundCount = db.From<RefundProbe>((string)null)
                            .Where(r => r.OrderId == o.Id)
                            .Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("(SELECT COUNT(*)", sql);
                Assert.Contains("\"r\".\"order_id\" = \"o\".\"Id\"", sql);
            }
        }

        [Fact]
        public void Exists_非相关子查询()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => db.From<RefundProbe>((string)null)
                        .Where(r => r.Amount > 100m)
                        .Any())
                    .ToRendered().Sql;

                Assert.Contains("EXISTS (SELECT 1", sql);
                Assert.Contains("\"r\".\"amount\" > @p0", sql);
            }
        }

        [Fact]
        public void LeftJoinSub_子查询作JOIN右侧_渲染派生表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 每个订单的退款总额子查询，作为 LEFT JOIN 右侧派生表。
                var refundTotals = db.From<RefundProbe>()
                    .Select(r => new { r.OrderId, Total = r.Amount });

                string sql = db.From<OrderProbe>()
                    .LeftJoinSub(refundTotals, "rt", (o, rt) => o.Id == rt.OrderId)
                    .Select((o, rt) => new { o.Id, rt.Total })
                    .ToRendered().Sql;

                // LEFT JOIN (SELECT ...) AS rt ON o.Id = rt.OrderId
                Assert.Contains("LEFT JOIN (SELECT", sql);
                Assert.Contains(") AS \"rt\" ON", sql);
                Assert.Contains("\"o\".\"Id\" = \"rt\".\"OrderId\"", sql);
                Assert.Contains("\"rt\".\"Total\"", sql);
            }
        }

        [Fact]
        public void LeftJoinSub_单表无别名_左表别名回填为参数名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var sub = db.From<RefundProbe>()
                    .Select(r => new { r.OrderId, r.Amount });

                string sql = db.From<OrderProbe>()
                    .LeftJoinSub(sub, "sub", (o, sub2) => o.Id == sub2.OrderId)
                    .Select((o, sub2) => new { o.Id, sub2.Amount })
                    .ToRendered().Sql;

                // 左表 From 无别名，回填为 lambda 参数名 "o"，列引用带 "o" 前缀。
                Assert.Contains("FROM \"dbo\".\"t_order\" AS \"o\"", sql);
                Assert.Contains("\"o\".\"Id\" = \"sub\".\"OrderId\"", sql);
            }
        }

        [Fact]
        public void LeftJoinSub_子查询带Where条件()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var sub = db.From<RefundProbe>()
                    .Where(r => r.Amount > 100m)
                    .Select(r => new { r.OrderId, r.Amount });

                string sql = db.From<OrderProbe>()
                    .LeftJoinSub(sub, "sub", (o, s) => o.Id == s.OrderId)
                    .Select((o, s) => new { o.Id, s.Amount })
                    .ToRendered().Sql;

                // 子查询内部带 WHERE 条件（子查询单表无别名，列引用不带前缀）。
                Assert.Contains("LEFT JOIN (SELECT", sql);
                Assert.Contains("WHERE \"amount\" > @p0", sql);
                Assert.Contains(") AS \"sub\" ON", sql);
            }
        }

        [Fact]
        public void LeftJoinSub_缺少别名_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var sub = db.From<RefundProbe>()
                    .Select(r => new { r.OrderId, r.Amount });

                Assert.Throws<ArgumentNullException>(() =>
                    db.From<OrderProbe>()
                        .LeftJoinSub(sub, null, (o, s) => o.Id == s.OrderId));
            }
        }

        // ── 前置算子守卫（P4+）────────────────────────────────────────────────
        // 起因（已实测）：SubQueryJoinBuilder 的构造是 _node = new SelectNode()——全新节点，
        // 不收左链 _node ⇒ `From<T>().Where(…).LeftJoinSub(…)` 里的 Where **会被静默丢弃**，
        // 产出 SQL 里根本没有 WHERE。这与 P3 删掉的那个「CTE JOIN 构建器」属同一类缺陷：
        // 接入第二张表时另起一个节点，把左链上已经落地的算子忘了。
        // 铁律「构建期否决、不静默降级」→ 现在改抛。

        [Fact]
        public void LeftJoinSub_左链带Where_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var sub = db.From<RefundProbe>()
                    .Select(r => new { r.OrderId, r.Amount });

                var ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<OrderProbe>()
                        .Where(o => o.Id > 5)
                        .LeftJoinSub(sub, "rt", (o, rt) => o.Id == rt.OrderId));

                // 消息要点名是哪个算子被拦的 —— 否则用户不知道删哪一行。
                Assert.Contains("Where", ex.Message);
                Assert.Contains("db.From<T1, T2>", ex.Message);
            }
        }

        // ★ V46：`LeftJoinSub_左链带OrderBy_构建期抛` 与 `LeftJoinSub_左链带Distinct_构建期抛`
        //   已删除 —— 表链（Select 之前）上不再有 OrderBy / Distinct / Skip / Take / Page
        //   （「没有 Select，哪来的 ORDER BY」），这两个场景不复存在。
        //   顺带：`DescribeAppliedOperators` 的穷举清单里仍保留这四条判据（恒假），
        //   以及 `Where` 那条真判据的用例（下一条）。

        [Fact]
        public void LeftJoinSub_接在From之后_不受守卫影响()
        {
            // 正对照：守卫不能误伤正常写法（From 之后立刻 LeftJoinSub）。
            using (WaahDBLContext db = CreateContext())
            {
                var sub = db.From<RefundProbe>()
                    .Select(r => new { r.OrderId, r.Amount });

                string sql = db.From<OrderProbe>()
                    .LeftJoinSub(sub, "rt", (o, rt) => o.Id == rt.OrderId)
                    .Select((o, rt) => new { o.Id, rt.Amount })
                    .ToRendered().Sql;

                Assert.Contains("LEFT JOIN (SELECT", sql);
            }
        }

        // ── P40：相关子查询的外层别名一致性 ──────────────────────────────────
        // 起因（已实测）：兜底解析把外层表的渲染限定词硬写成 lambda 形参名，
        // 而外层 FROM 用的是表自己的显式别名 —— 于是引用了一个从没声明过的别名，是非法 SQL。
        // 历史用例普遍把形参名写成与别名同字（o / r / sub），所以一直没暴露；
        // 下面三条刻意让「形参名 ≠ 表别名」，是这个缺陷唯一的抓手。

        [Fact]
        public void 相关子查询_形参名与表别名不同_外层引用用表别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 表别名是 "o"，lambda 形参名却写 z。
                string sql = db.From<OrderProbe>("o")
                    .Where(z => db.From<RefundProbe>("r")
                        .Where(r => r.OrderId == z.Id)
                        .Any())
                    .ToRendered().Sql;

                Assert.Contains("FROM \"dbo\".\"t_order\" AS \"o\"", sql);
                Assert.Contains("\"r\".\"order_id\" = \"o\".\"Id\"", sql);

                // 形参名不得泄漏进 SQL —— 泄漏即「引用未声明的别名」。
                Assert.DoesNotContain("\"z\".", sql);
            }
        }

        [Fact]
        public void 投影相关子查询_形参名与表别名不同_外层引用用表别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        x.Id,
                        Cnt = db.From<RefundProbe>("r").Where(r => r.OrderId == x.Id).Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("(SELECT COUNT(*)", sql);
                Assert.Contains("\"r\".\"order_id\" = \"o\".\"Id\"", sql);
                Assert.DoesNotContain("\"x\".", sql);
            }
        }

        [Fact]
        public void 投影相关子查询_外层无别名_FROM回填形参名做别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 外层 From 无显式别名 ⇒ 限定词只能取投影 lambda 的形参名，
                // 而且必须把它回填到外层 FROM 上（否则列引用 [z] 无对应声明）。
                string sql = db.From<OrderProbe>()
                    .Select(z => new
                    {
                        z.Id,
                        Cnt = db.From<RefundProbe>("r").Where(r => r.OrderId == z.Id).Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("FROM \"dbo\".\"t_order\" AS \"z\"", sql);
                Assert.Contains("\"r\".\"order_id\" = \"z\".\"Id\"", sql);
            }
        }
    }
}
