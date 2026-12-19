using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SyntaxMatrix
{
    /// <summary>派生表里的订单行（含每组排名）。</summary>
    public sealed class MatrixOrderRank
    {
        public int Id { get; set; }

        public int CustomerId { get; set; }

        public decimal Amount { get; set; }

        public string Status { get; set; }

        public long Rn { get; set; }
    }

    /// <summary>CTE 体的一行（只有状态列）。</summary>
    public sealed class MatrixStatusRow
    {
        public string Status { get; set; }
    }

    /// <summary>
    /// <b>语法组合矩阵（表源与窗口的进阶形态）</b>：同类型自连接、窗口放进派生表再由外层过滤、
    /// 以及带并列值的编号族。
    /// <para>
    /// 这三类此前<b>在整个真库套件里都没有用例</b>：自连接只被注释声称「按别名支持」，
    /// 窗口只出现在顶层投影且排序键全是唯一值，RANK / DENSE_RANK / NTILE 的并列语义从未被执行验证。
    /// </para>
    /// <para>
    /// 种子同前：客户 1 Alice / 2 Bob / 3 Carol / 4 Dave；
    /// 订单 1(c1,100,PAID) 2(c1,200,NEW) 3(c2,300,PAID) 4(c2,400,PAID) 5(c3,50,NEW) 6(c99,25,NEW)。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class AdvancedSourceSyntaxMatrixTests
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
        /// <b>同类型自连接</b>：同一客户的两张订单两两配对，只能靠别名区分左右表。
        /// <para>
        /// 先取 <c>a.Id &lt; b.Id</c> 且两边都是 PAID 的配对 ⇒ 只有 Bob 的 (3,4)；
        /// 再把不等号反向（<c>a.Id &gt; b.Id</c>）⇒ 同一对但左右互换，得到 (4,3)。
        /// 两个方向都断言，是为了证明形参名 <c>a</c>/<c>b</c> 真的绑到了对应别名 ——
        /// 若实现按位置取表（而不是按别名），反向查询会得到和正向相同的 3:4，文案立刻分叉。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 自连接_同客户订单配对_别名区分左右(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var forward = db.From<ShopOrder, ShopOrder>("a", "b")
                    .InnerJoin<ShopOrder, ShopOrder>((a, b) => a.CustomerId == b.CustomerId && a.Id < b.Id)
                    .Where((a, b) => a.Status == "PAID" && b.Status == "PAID")
                    .Select((a, b) => new { Low = a.Id, High = b.Id, Total = a.Amount + b.Amount })
                    .OrderBy(r => new object[] { r.Low })
                    .ToList();

                Assert.Equal("3:4:700", string.Join(",",
                    forward.Select(r => r.Low + ":" + r.High + ":" + r.Total.ToString("0"))));

                var backward = db.From<ShopOrder, ShopOrder>("a", "b")
                    .InnerJoin<ShopOrder, ShopOrder>((a, b) => a.CustomerId == b.CustomerId && a.Id > b.Id)
                    .Where((a, b) => a.Status == "PAID" && b.Status == "PAID")
                    .Select((a, b) => new { Low = a.Id, High = b.Id, Total = a.Amount + b.Amount })
                    .OrderBy(r => new object[] { r.Low })
                    .ToList();

                Assert.Equal("4:3:700", string.Join(",",
                    backward.Select(r => r.Low + ":" + r.High + ":" + r.Total.ToString("0"))));
            });
        }

        /// <summary>
        /// <b>窗口放进派生表、外层再按排名过滤</b>：每个客户只取金额最大的那一单。
        /// <para>
        /// 内层 <c>ROW_NUMBER() OVER (PARTITION BY customerid ORDER BY amount DESC)</c>；
        /// 外层 <c>WHERE Rn &lt;= 1</c>。期望：客户 1→订单 2(200)、2→订单 4(400)、
        /// 3→订单 5(50)、99→订单 6(25)，共 4 行。
        /// </para>
        /// <para>
        /// <b>为什么这条必须存在</b>：若外层过滤被错误地下推到窗口之前，
        /// <c>Rn</c> 会在过滤后的 6 行上重新编号（每行都是 1），结果变成 6 行 —— 这是
        /// 「窗口在派生表里求值」与「窗口被内联」两种实现唯一能拉开差距的地方。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窗口_派生表_每组Top1(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                Expression<Func<IProjection<MatrixOrderRank>>> source = () => db.From<ShopOrder>("o")
                    .Select(o => new MatrixOrderRank
                    {
                        Id = o.Id,
                        CustomerId = o.CustomerId,
                        Amount = o.Amount,
                        Status = o.Status,
                        Rn = Sql.Window.RowNumber(o.CustomerId, o.Amount.Desc())
                    });

                var rows = db.From<MatrixOrderRank>("r")
                    .WithSubQuery("r", source)
                    .Where(r => r.Rn <= 1)
                    .Select(r => new { r.CustomerId, r.Id, r.Amount })
                    .OrderBy(r => new object[] { r.CustomerId })
                    .ToList();

                Assert.Equal("1:2:200,2:4:400,3:5:50,99:6:25", string.Join(",",
                    rows.Select(r => r.CustomerId + ":" + r.Id + ":" + r.Amount.ToString("0"))));
            });
        }

        /// <summary>
        /// <b>并列值上的编号族</b>：RANK / DENSE_RANK 遇并列时行为不同，NTILE 按行均分。
        /// <para>
        /// 排序键是 <c>status</c>（NEW 3 行、PAID 3 行，NEW &lt; PAID）：
        /// RANK 并列后跳号 ⇒ NEW=1、PAID=4；DENSE_RANK 不跳号 ⇒ NEW=1、PAID=2；
        /// NTILE(2) 按 id 顺序 6 行均分 ⇒ 前 3 行 1、后 3 行 2。
        /// 三条写进同一查询，任何一条语义被写成别的（例如把 RANK 当 DENSE_RANK）都会在值上分叉。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窗口_并列值_Rank与DenseRank与Ntile(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<ShopOrder>("o")
                    .Select(o => new
                    {
                        o.Id,
                        Rnk = Sql.Window.Rank(null, o.Status),
                        Dn = Sql.Window.DenseRank(null, o.Status),
                        Tile = Sql.Window.Ntile(2, null, o.Id)
                    })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList();

                Assert.Equal(
                    "1:4:2:1,2:1:1:1,3:4:2:1,4:4:2:2,5:1:1:2,6:1:1:2",
                    string.Join(",", rows.Select(r => r.Id + ":" + r.Rnk + ":" + r.Dn + ":" + r.Tile)));
            });
        }

        /// <summary>
        /// <b>INSERT INTO … SELECT 的源是 CTE</b>：把「各状态」经 CTE 过滤后写入客户表。
        /// <para>
        /// 这条走的是 <c>HoistSourceWith</c>：CTE 定义原本挂在源查询的 From 上，
        /// 由构建层提升到 <c>InsertNode.With</c>，再按方言放到合法位置 ——
        /// SQL Server / PostgreSQL 在语句首，MySQL / Oracle 在列清单之后
        /// （Oracle 的 <c>WITH … INSERT</c> 非法，必须下沉；这是五家唯一不能共用一个位置的地方）。
        /// </para>
        /// <para>
        /// 期望：CTE 分组得 NEW / PAID 两行，写入 2 行；若 hoisting 丢失，
        /// 执行期会报「对象 agg 不存在」或语法错，而不是静默写错数据。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_查询来源_CTE(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                CteSet<MatrixStatusRow> ctes = db.Ctes<MatrixStatusRow>("agg");
                ctes["agg"].Body = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { o.Status })
                    .Select(o => new MatrixStatusRow { Status = o.Status });

                int inserted = db.InsertInto<Customer>()
                    .From(db.From<MatrixStatusRow>(ctes["agg", "a"])
                        .Select(a => new Customer { Name = a.Status, City = "cte" }))
                    .Execute();

                Assert.Equal(2, inserted);

                var rows = db.From<Customer>()
                    .Where(c => c.City == "cte")
                    .Select(c => new { c.Name })
                    .OrderBy(r => new object[] { r.Name })
                    .ToList();

                Assert.Equal("NEW,PAID", string.Join(",", rows.Select(r => r.Name)));
            });
        }
    }
}
