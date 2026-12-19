using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SyntaxMatrix
{
    /// <summary>应用横向连接聚合后的一行（客户视角）。</summary>
    public sealed class MatrixCustAgg
    {
        public int CustomerId { get; set; }

        public long Cnt { get; set; }

        public decimal Total { get; set; }
    }

    /// <summary>应用横向连接聚合后的一行（客户视角，外连接侧可空）。</summary>
    public sealed class MatrixCustAggN
    {
        public int CustomerId { get; set; }

        public long? Cnt { get; set; }

        public decimal? Total { get; set; }
    }

    /// <summary>
    /// <b>语法组合矩阵（进阶形态）</b>：窗口建立在聚合之上、APPLY 内层是分组聚合、
    /// 去重与联表分页同句。这三类此前只有渲染用例或「取一行」的简单形态，没有真库验收。
    /// <para>
    /// 种子同前：客户 1 Alice(Beijing) / 2 Bob(Shanghai) / 3 Carol(Guangzhou) / 4 Dave(city NULL)；
    /// 订单 1(c1,100,PAID) 2(c1,200,NEW) 3(c2,300,PAID) 4(c2,400,PAID) 5(c3,50,NEW) 6(c99,25,NEW)。
    /// 各状态合计：NEW 275、PAID 800，总计 1075。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class AdvancedSyntaxMatrixTests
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
        /// <b>窗口建立在 GROUP BY 之上</b>：<c>ROW_NUMBER() OVER (ORDER BY SUM(amount))</c>
        /// 给分组排名，<c>SUM(SUM(amount)) OVER ()</c> 取总计，四则运算 + ROUND 算占比。
        /// <para>
        /// 期望：PAID 800 排第 1、占 74.4%；NEW 275 排第 2、占 25.6%；总计两行都是 1075。
        /// 若窗口被错误地按「行」而不是「分组」求值，排名会落到订单行上（6 序号），断言立刻红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组_窗口排名_总计与占比(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { o.Status })
                    .Select(o => new
                    {
                        o.Status,
                        Total = Sql.Sum(o.Amount),
                        Grand = Sql.Window.Sum(Sql.Sum(o.Amount)),
                        Rank = Sql.Window.RowNumber(null, Sql.Sum(o.Amount).Desc()),
                        Pct = Sql.Func.Round(100m * Sql.Sum(o.Amount) / Sql.Window.Sum(Sql.Sum(o.Amount)), 1)
                    })
                    .OrderBy(r => new object[] { r.Rank })
                    .ToList();

                Assert.Equal("PAID:800:1:1075:74.4,NEW:275:2:1075:25.6", string.Join(",",
                    rows.Select(r => r.Status + ":" + r.Total.ToString("0") + ":" + r.Rank + ":" +
                                     r.Grand.ToString("0") + ":" + r.Pct.ToString("0.0"))));
            });
        }

        /// <summary>
        /// <b>聚合之上的累计窗口 + 显式 ROWS 帧</b>：按状态排序对分组小计做累加。
        /// <para>
        /// 状态升序 NEW &lt; PAID ⇒ NEW 行累计 275、PAID 行累计 1075（= 总计）。
        /// 这里必须显式写 <c>ROWS UNBOUNDED PRECEDING…CURRENT ROW</c>：
        /// 不写帧时默认是 RANGE，语义在并列值上不同；两种写法在无并列时值相同，
        /// 但只有显式帧能证明「帧子句确实被渲染进 OVER」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分组_窗口累计_按聚合排序_显式帧(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<ShopOrder>("o")
                    .GroupBy(o => new object[] { o.Status })
                    .Select(o => new
                    {
                        o.Status,
                        Total = Sql.Sum(o.Amount),
                        Running = Sql.Window.Sum(
                            Sql.Sum(o.Amount),
                            null,
                            o.Status,
                            Sql.Frame.Rows.UnboundedPreceding.To(Sql.Frame.CurrentRow))
                    })
                    .OrderBy(r => new object[] { r.Status })
                    .ToList();

                Assert.Equal("NEW:275:275,PAID:800:1075", string.Join(",",
                    rows.Select(r => r.Status + ":" + r.Total.ToString("0") + ":" + r.Running.ToString("0"))));
            });
        }

        /// <summary>
        /// <b>APPLY 内层是分组聚合</b>：每位客户横向连接「自己的订单数与小计」，再按小计过滤排序。
        /// <para>
        /// 期望：Alice 2 单 300、Bob 2 单 700；Carol 小计 50 被 <c>&gt; 50</c> 滤掉；
        /// Dave 无订单，CROSS APPLY 整行丢弃。若内层聚合没按外层客户相关（WHERE 丢失），
        /// 每行都会是全局 6 单 1075，断言红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 横向连接_内层分组聚合_外层过滤排序(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsApply && !db.Dialect.Capabilities.SupportsLateral)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<Customer, MatrixCustAgg>("c", "a")
                            .WithApply<Customer, MatrixCustAgg>("a", ApplyKind.Cross,
                                c => db.From<ShopOrder>("o")
                                    .Where(o => o.CustomerId == c.Id)
                                    .GroupBy(o => new object[] { o.CustomerId })
                                    .Select(o => new MatrixCustAgg
                                    {
                                        CustomerId = o.CustomerId,
                                        Cnt = Sql.Count(),
                                        Total = Sql.Sum(o.Amount)
                                    }))
                            .Select((c, a) => new { c.Name, a.Cnt, a.Total })
                            .ToRendered());
                    return;
                }

                var rows = db.From<Customer, MatrixCustAgg>("c", "a")
                    .WithApply<Customer, MatrixCustAgg>("a", ApplyKind.Cross,
                        c => db.From<ShopOrder>("o")
                            .Where(o => o.CustomerId == c.Id)
                            .GroupBy(o => new object[] { o.CustomerId })
                            .Select(o => new MatrixCustAgg
                            {
                                CustomerId = o.CustomerId,
                                Cnt = Sql.Count(),
                                Total = Sql.Sum(o.Amount)
                            }))
                    .Where((c, a) => a.Total > 50m)
                    .Select((c, a) => new { c.Name, a.Cnt, a.Total })
                    .OrderBy(r => new object[] { r.Total.Desc() })
                    .ToList();

                Assert.Equal("Bob:2:700,Alice:2:300", string.Join(",",
                    rows.Select(r => r.Name + ":" + r.Cnt + ":" + r.Total.ToString("0"))));
            });
        }

        /// <summary>
        /// <b>DISTINCT + 联表 + 排序分页</b>：从订单反查「有订单的客户」并翻页。
        /// <para>
        /// 内连接后订单侧是 5 行（客户 99 悬空被丢），按客户投影去重后 3 行（1/2/3）；
        /// 按 id 升序跳过 1 行取 2 行 ⇒ Bob、Carol。若 DISTINCT 丢失，未去重序列是
        /// 1,1,2,2,3，同样的分页会落成 Alice、Bob —— 断言能区分。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 去重_联表投影_排序分页(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                var rows = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .Select((o, c) => new { c.Id, c.Name })
                    .Distinct()
                    .OrderBy(r => new object[] { r.Id })
                    .Skip(1)
                    .Take(2)
                    .ToList();

                Assert.Equal("2:Bob,3:Carol", string.Join(",",
                    rows.Select(r => r.Id + ":" + r.Name)));
            });
        }
        /// <summary>
        /// <b>OUTER APPLY 与 CROSS APPLY 的分界</b>：同为内层分组聚合，外连接保留无订单的 Dave。
        /// <para>
        /// 因为内层带 <c>GROUP BY</c>，空集（Dave）产出<b>零行</b>而不是「COUNT=0 的一行」——
        /// 这正是横向连接最容易误解的语义点。期望 Dave 的 Cnt / Total 都是 NULL；
        /// 若内层被错误地渲染成无 GROUP BY 的聚合（总是返回一行 0/NULL），
        /// Dave 会变成 <c>0:NULL</c>，断言能区分。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 横向连接_外连接_内层分组聚合_空侧为NULL(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                if (!db.Dialect.Capabilities.SupportsApply && !db.Dialect.Capabilities.SupportsLateral)
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.From<Customer, MatrixCustAggN>("c", "a")
                            .WithApply<Customer, MatrixCustAggN>("a", ApplyKind.Outer,
                                c => db.From<ShopOrder>("o")
                                    .Where(o => o.CustomerId == c.Id)
                                    .GroupBy(o => new object[] { o.CustomerId })
                                    .Select(o => new MatrixCustAggN
                                    {
                                        CustomerId = o.CustomerId,
                                        Cnt = Sql.Count(),
                                        Total = Sql.Sum(o.Amount)
                                    }))
                            .Select((c, a) => new { c.Name, a.Cnt, a.Total })
                            .ToRendered());
                    return;
                }

                var rows = db.From<Customer, MatrixCustAggN>("c", "a")
                    .WithApply<Customer, MatrixCustAggN>("a", ApplyKind.Outer,
                        c => db.From<ShopOrder>("o")
                            .Where(o => o.CustomerId == c.Id)
                            .GroupBy(o => new object[] { o.CustomerId })
                            .Select(o => new MatrixCustAggN
                            {
                                CustomerId = o.CustomerId,
                                Cnt = Sql.Count(),
                                Total = Sql.Sum(o.Amount)
                            }))
                    .Select((c, a) => new { c.Name, a.Cnt, a.Total })
                    .OrderBy(r => new object[] { r.Name })
                    .ToList();

                Assert.Equal("Alice:2:300,Bob:2:700,Carol:1:50,Dave:null:null", string.Join(",",
                    rows.Select(r => r.Name + ":" +
                                     (r.Cnt.HasValue ? r.Cnt.Value.ToString() : "null") + ":" +
                                     (r.Total.HasValue ? r.Total.Value.ToString("0") : "null"))));
            });
        }

        /// <summary>
        /// <b>INSERT INTO … SELECT 的源是分组查询</b>：把「各状态」作为客户名批量写入。
        /// <para>
        /// 源 <c>GROUP BY status</c> ⇒ NEW / PAID 两行；插入目标列（name, city）按位置对应
        /// 投影的（Name, City），自增 id 由数据库生成。若 GROUP BY 被丢在插入路径之外，
        /// 投影会退化成 6 行原始订单，插入行数与名称集合都会不符。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_查询来源_分组聚合(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                int inserted = db.InsertInto<Customer>()
                    .From(db.From<ShopOrder>("o")
                        .GroupBy(o => new object[] { o.Status })
                        .Select(o => new Customer { Name = o.Status, City = "agg" }))
                    .Execute();

                Assert.Equal(2, inserted);

                var rows = db.From<Customer>()
                    .Where(c => c.City == "agg")
                    .Select(c => new { c.Name })
                    .OrderBy(r => new object[] { r.Name })
                    .ToList();

                Assert.Equal("NEW,PAID", string.Join(",", rows.Select(r => r.Name)));
            });
        }
    }
}
