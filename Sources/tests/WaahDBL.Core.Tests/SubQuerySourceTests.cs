using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 子查询数据源测试用投影类（<b>无 <c>[Table]</c></b> ⇒ 靠 <c>WithSubQuery</c> 填充成派生表）。
    /// <para>
    /// 属性名 = 派生表列名；<b>属性集合必须与内层 <c>Select</c> 产出的列逐个对齐</b>
    ///（外层默认投影按属性走，多一个属性就会引用到内层没有的列）。
    /// </para>
    /// </summary>
    public class SaleRankRn
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public decimal Amount { get; set; }
        public long Rn { get; set; }
    }

    /// <summary>同上，按 DENSE_RANK 过滤的投影类（内层只产出 Id + Dr）。</summary>
    public class SaleRankDr
    {
        public int Id { get; set; }
        public long Dr { get; set; }
    }

    /// <summary>与 <see cref="SaleRankRn"/> 形状不同的类，用于「结果类型不一致」负例。</summary>
    public class OtherShape
    {
        public int Id { get; set; }
        public long Rn { get; set; }
    }

    /// <summary>
    /// V49：<b>单表链的「子查询数据源」</b> ——
    /// <c>db.From&lt;占位类&gt;(别名).WithSubQuery(别名, () =&gt; 子查询)</c>。
    /// <para>
    /// <b>为什么需要它</b>：窗口函数在 <c>WHERE</c> 阶段尚不可见（SQL 逻辑执行顺序
    /// WHERE → GROUP BY → HAVING → <b>窗口</b> → SELECT → ORDER BY），
    /// 所以「按窗口函数值过滤（每组前 N 条）」的唯一合法形态是把内层 SELECT
    /// 包成派生表、外层对窗口列过滤：
    /// </para>
    /// <code>
    /// SELECT … FROM (SELECT …, ROW_NUMBER() OVER (PARTITION BY … ORDER BY …) AS "Rn"
    ///                  FROM "dbo"."t_sale" AS "s") AS "t"
    ///  WHERE "t"."Rn" &lt;= 3
    /// </code>
    /// <para>
    /// V49 之前该能力由专用 API <c>TopN()</c> 提供，现已<b>退役</b> ——
    /// 改用通用原语组合表达（与多表链 <c>WithSubQuery</c> 同族、与业界 ORM 同构：
    /// EF 的 <c>AsSubQuery</c> / SqlSugar 的 <c>MergeTable</c> 都是「通用原语 + 自行组合」）。
    /// </para>
    /// </summary>
    public class SubQuerySourceTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ════════════════ 正例：子查询作数据源 ════════════════

        /// <summary>每组前 3 条（ROW_NUMBER）—— 等价于退役前的 <c>.TopN(o =&gt; o.Rn, 3)</c>。</summary>
        [Fact]
        public void 每组前3条_RowNumber_子查询作数据源()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleRankRn>("t")
                    .WithSubQuery("t", () => db.From<SaleProbe>("s")
                        .Select(x => new SaleRankRn
                        {
                            Id = x.Id,
                            CustomerId = x.CustomerId,
                            Amount = x.Amount,
                            Rn = Sql.Window.RowNumber(x.CustomerId, x.CreatedAt.Desc())
                        }))
                    .Where(t => t.Rn <= 3)
                    .ToRendered().Sql;

                // 内层：投影里带窗口函数（源列 + 窗口列）。
                Assert.Contains(
                    "ROW_NUMBER() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"created_at\" DESC) AS \"Rn\"",
                    sql);
                // 外层：子查询作数据源（FROM (SELECT …) AS 别名）。
                Assert.Contains("FROM (SELECT ", sql);
                Assert.Contains(") AS \"t\"", sql);
                // 外层：按窗口列过滤（带派生表别名限定）。
                Assert.Contains("\"t\".\"Rn\" <= ", sql);
            }
        }

        /// <summary>每组前 5 条（DENSE_RANK）。</summary>
        [Fact]
        public void 每组前5条_DenseRank_子查询作数据源()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleRankDr>("t")
                    .WithSubQuery("t", () => db.From<SaleProbe>("s")
                        .Select(x => new SaleRankDr
                        {
                            Id = x.Id,
                            Dr = Sql.Window.DenseRank(x.CustomerId, x.Amount)
                        }))
                    .Where(t => t.Dr <= 5)
                    .ToRendered().Sql;

                Assert.Contains(
                    "DENSE_RANK() OVER (PARTITION BY \"s\".\"customer_id\" ORDER BY \"s\".\"amount\") AS \"Dr\"",
                    sql);
                Assert.Contains(") AS \"t\"", sql);
                Assert.Contains("\"t\".\"Dr\" <= ", sql);
            }
        }

        /// <summary>派生表上还能继续挂「结果集级操作」（V46：OrderBy / Take 在本链）。</summary>
        [Fact]
        public void 子查询数据源_外层还能挂排序与分页()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<SaleRankRn>("t")
                    .WithSubQuery("t", () => db.From<SaleProbe>("s")
                        .Select(x => new SaleRankRn
                        {
                            Id = x.Id,
                            CustomerId = x.CustomerId,
                            Amount = x.Amount,
                            Rn = Sql.Window.RowNumber(x.CustomerId, x.CreatedAt.Desc())
                        }))
                    .Where(t => t.Rn <= 3)
                    .Select(t => t)
                    .OrderBy(r => new object[] { r.CustomerId, r.Rn })
                    .Take(10)
                    .ToRendered().Sql;

                Assert.Contains(") AS \"t\"", sql);
                Assert.Contains("ORDER BY ", sql);
                Assert.Contains("LIMIT 10", sql);
            }
        }

        // ════════════════ 负例：构建期否决（不静默降级）════════════════

        /// <summary>
        /// ★ 投影类占位<b>声明了却没绑定子查询</b> ⇒ 构建期抛。
        /// <para>
        /// 这一条堵的是"静默降级"：投影类没有物理表名（TableName 只是类型名兜底），
        /// 放行会渲染出 <c>FROM "SaleRankRn"</c> 这种不存在的表，到数据库才失败。
        /// </para>
        /// </summary>
        [Fact]
        public void 投影类占位_没有绑定子查询_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SaleRankRn>("t").ToRendered();
                });

                Assert.Equal("子查询数据源", ex.Feature);
                Assert.Contains("WithSubQuery", ex.Message);
            }
        }

        /// <summary>物理表（有 <c>[Table]</c>）不能当子查询源 —— 它本来就有表名。</summary>
        [Fact]
        public void 物理表_不能当子查询源_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SaleProbe>("s")
                        .WithSubQuery("s", () => db.From<SaleProbe>("x")
                            .Select(x => new SaleProbe { Id = x.Id }))
                        .ToRendered();
                });

                Assert.Equal("WithSubQuery", ex.Feature);
                Assert.Contains("没有 [Table]", ex.Message);
            }
        }

        /// <summary>别名必须与 <c>From</c> 声明的一致（单表链只有一个表位）。</summary>
        [Fact]
        public void 别名与本链表位不一致_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SaleRankRn>("t")
                        .WithSubQuery("x", () => db.From<SaleProbe>("s")
                            .Select(x => new SaleRankRn
                            {
                                Id = x.Id,
                                CustomerId = x.CustomerId,
                                Amount = x.Amount,
                                Rn = Sql.Window.RowNumber(x.CustomerId, x.CreatedAt.Desc())
                            }))
                        .ToRendered();
                });

                Assert.Equal("WithSubQuery", ex.Feature);
                Assert.Contains("别名", ex.Message);
            }
        }

        /// <summary>外层内层类型必须一致（否则派生表列名与 CLR 属性对不上）。</summary>
        [Fact]
        public void 结果类型不一致_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SaleRankRn>("t")
                        .WithSubQuery<OtherShape>("t", () => db.From<SaleProbe>("s")
                            .Select(x => new OtherShape
                            {
                                Id = x.Id,
                                Rn = Sql.Window.RowNumber(x.CustomerId, x.CreatedAt.Desc())
                            }))
                        .ToRendered();
                });

                Assert.Equal("WithSubQuery", ex.Feature);
                Assert.Contains("不一致", ex.Message);
            }
        }

        /// <summary>子查询为 null ⇒ 立即抛（参数校验）。</summary>
        [Fact]
        public void 子查询为null_立即抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<ArgumentNullException>(delegate
                {
                    db.From<SaleRankRn>("t").WithSubQuery<SaleRankRn>("t", null);
                });
            }
        }
    }
}
