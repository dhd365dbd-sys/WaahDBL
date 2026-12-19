using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.MultiTable
{
    /// <summary>
    /// 多表 <c>From&lt;T1,T2&gt;(…)</c> 的<b>形态判定</b>：
    /// <b>要么全 JOIN，要么全逗号，不混用</b>。
    /// <para>
    /// 形态判定在<b>渲染期</b>（各家 provider 渲染器的 SELECT 分支）完成：
    /// <list type="bullet">
    /// <item>表池 &gt; 1 张且<b>没调过 JOIN</b> → 逗号形态
    ///   （<c>FROM 表1 别名1, 表2 别名2</c>），但 WHERE 里<b>必须</b>有跨表关联条件，否则抛；</item>
    /// <item>表池 &gt; 1 张且调过 JOIN → JOIN 形态，且表池里的表<b>必须全部接入</b>，否则抛。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 本组测试锁定五条防线：① 逗号形态 + 跨表关联 → 放行并生成逗号 SQL；
    /// ② 逗号形态但无关联 → 抛（笛卡尔积）；③ JOIN 形态全接入 → 放行；
    /// ④ JOIN 形态有表未接入 → 抛（混用）；⑤ 别名压根没声明 → 抛（别名空间）。
    /// </para>
    /// </summary>
    public class FromMultiTableTests
    {
        private static WaahDBLContext CreateContext()
        { 
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            //options.Format = new SqlFormatOptions();
            //options.Format.Enabled = true;
            //options.Format.ReadableParentheses = true;

            return new WaahDBLContext(options);
        }

        // ─────────────────────── 逗号形态 ───────────────────────

        [Fact]
        public void 两表From不调Join_Where有跨表关联_生成逗号连接()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Where((DmlOrderProbe o, DmlDetailProbe d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\", \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void 两表From不调Join_不调Where_抛缺关联()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IFrom<DmlOrderProbe, DmlDetailProbe> query = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d");

                // 声明了 2 张表却没 JOIN、也没关联条件 → 是笛卡尔积，必须显式失败。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    query.ToRendered();
                });

                Assert.Equal("From 逗号连接缺关联", ex.Feature);
                Assert.Contains("笛卡尔积", ex.Message);
                Assert.Contains("CrossJoin", ex.Message);
            }
        }

        [Fact]
        public void 两表From不调Join_Where只引用主表_抛缺关联()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IFrom<DmlOrderProbe, DmlDetailProbe> query = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d");

                // WHERE 里只出现主表 → 不构成跨表关联。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    query.Where((DmlOrderProbe o, DmlDetailProbe d) => o.Id > 0).ToRendered();
                });

                Assert.Equal("From 逗号连接缺关联", ex.Feature);
            }
        }

        [Fact]
        public void 两表From不调Join_关联藏在And里_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 关联谓词与普通过滤条件用 && 组合 —— 校验必须能穿透 And 节点找到关联。
                var iSQL = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Where((DmlOrderProbe o, DmlDetailProbe d) => o.Id == d.OrderId && o.Status == "Paid");

                string sql = iSQL.ToRendered().Sql;
                string sql2 = iSQL.ToRenderedPretty().Sql;

                Assert.Contains("\"dbo\".\"t_order\" AS \"o\", \"dbo\".\"t_detail\" AS \"d\"", sql);
                Assert.Contains("WHERE \"o\".\"Id\" = \"d\".\"order_id\" AND \"o\".\"status\" = @p0", sql);
            }
        }

        [Fact]
        public void 两表From不调Join_关联一侧是复合表达式_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 关联的一侧是 o.Id + 1 这种复合表达式 —— 校验须折叠出唯一别名才算命中。
                // 注意字面量 1 走参数化（@p0），不是内联。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Where((DmlOrderProbe o, DmlDetailProbe d) => o.Id + 1 == d.OrderId)
                    .ToRendered().Sql;

                Assert.Contains(", \"dbo\".\"t_detail\" AS \"d\"", sql);
                Assert.Contains("WHERE \"o\".\"Id\" + @p0 = \"d\".\"order_id\"", sql);
            }
        }

        [Fact]
        public void 两表From不调Join_关联用Or组合_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Where((DmlOrderProbe o, DmlDetailProbe d) => o.Id == d.OrderId || o.Id == d.Id)
                    .ToRendered().Sql;

                Assert.Contains("\"dbo\".\"t_order\" AS \"o\", \"dbo\".\"t_detail\" AS \"d\"", sql);
            }
        }

        [Fact]
        public void 两表From不调Join_带投影_逗号形态正确()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Where((DmlOrderProbe o, DmlDetailProbe d) => o.Id == d.OrderId)
                    .Select((o, d) => new { o.Id, d.Qty })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\""
                    + " FROM \"dbo\".\"t_order\" AS \"o\", \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        // ─────────────────────── JOIN 形态 ───────────────────────

        [Fact]
        public void 两表From_InnerJoin后引用第二张表_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Where((DmlOrderProbe o, DmlDetailProbe d) => d.Qty > 0)
                    .ToRendered().Sql;

                Assert.Contains("INNER JOIN \"dbo\".\"t_detail\" AS \"d\"", sql);
                Assert.Contains("\"d\".\"qty\"", sql);
                // JOIN 形态下不得出现逗号连接。
                Assert.DoesNotContain("\", \"dbo\".\"t_detail\" AS \"d\" WHERE", sql);
            }
        }

        [Fact]
        public void 两表From_CrossJoin后引用第二张表_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .CrossJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Where((DmlOrderProbe o, DmlDetailProbe d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Contains("CROSS JOIN \"dbo\".\"t_detail\" AS \"d\"", sql);
                Assert.Contains("WHERE \"o\".\"Id\" = \"d\".\"order_id\"", sql);
            }
        }

        [Fact]
        public void 两表From_全接入_不触发混乱()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 表池两张、JOIN 一次全接入 → 合法 JOIN 形态。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_detail\" AS \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        // ─────────────────────── 混用（选项甲核心） ───────────────────────
        //
        // 注意：三表用例刻意用【不同类型】的三张表（DmlOrderProbe / DmlDetailProbe / TinyProbe）。
        // 因为 JOIN 的左右表是"按 CLR 类型反查别名"（MultiTableQueryBuilder.IndexOf），
        // 同一类型声明两次时反查只能命中第一个 —— 那是另一条既有限制，不在本轮范围内。

        [Fact]
        public void 三表From_只Join一张_抛形态混用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IFrom<DmlOrderProbe, DmlDetailProbe, TinyProbe> query =
                    db.From<DmlOrderProbe, DmlDetailProbe, TinyProbe>("o", "d", "t");

                // t 声明了却没接入，同时查询用了 JOIN → 混用，必须抛
                // （否则 t 会静默消失在生成的 SQL 里）。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    query.InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId).ToRendered();
                });

                Assert.Equal("From 多表形态混用", ex.Feature);
                Assert.Contains("静默丢弃", ex.Message);
                Assert.Contains("t", ex.Message);
            }
        }

        [Fact]
        public void 三表From_未接入表压根没被引用_仍抛形态混用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 关键：t 全程没在 lambda 里出现过，一样要抛 ——
                // "整个查询级否决"，判据是"声明了就必须接入"，不是"被引用了才管"。
                IFrom<DmlOrderProbe, DmlDetailProbe, TinyProbe> query =
                    db.From<DmlOrderProbe, DmlDetailProbe, TinyProbe>("o", "d", "t");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    query.InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Where((DmlOrderProbe o, DmlDetailProbe d, TinyProbe t) => o.Status == "Paid")
                        .ToRendered();
                });

                Assert.Equal("From 多表形态混用", ex.Feature);
                Assert.Contains("t", ex.Message);
            }
        }

        [Fact]
        public void 三表From_全部Join_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, TinyProbe>("o", "d", "t")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .InnerJoin<DmlOrderProbe, TinyProbe>((o, t) => o.Id == t.Id)
                    .ToRendered().Sql;

                Assert.Contains("INNER JOIN \"dbo\".\"t_detail\" AS \"d\"", sql);
                Assert.Contains("INNER JOIN \"dbo\".\"tiny\" AS \"t\"", sql);
                Assert.DoesNotContain(", \"dbo\"", sql);
            }
        }

        [Fact]
        public void 三表From不调Join_两处关联_生成逗号连接()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, TinyProbe>("o", "d", "t")
                    .Where((DmlOrderProbe o, DmlDetailProbe d, TinyProbe t) => o.Id == d.OrderId && o.Id == t.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT * FROM \"dbo\".\"t_order\" AS \"o\", \"dbo\".\"t_detail\" AS \"d\", \"dbo\".\"tiny\" AS \"t\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\" AND \"o\".\"Id\" = \"t\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 三表From_只Join一张_放行当被Join的是第三张表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 表池 3 张、JOIN 2 次（o-d、o-t）→ 全接入，合法。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, TinyProbe>("o", "d", "t")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .InnerJoin<DmlOrderProbe, TinyProbe>((o, t) => o.Id == t.Id)
                    .Where((DmlOrderProbe o, DmlDetailProbe d, TinyProbe t) => d.Qty > 0)
                    .ToRendered().Sql;

                Assert.Contains("INNER JOIN \"dbo\".\"t_detail\" AS \"d\"", sql);
                Assert.Contains("INNER JOIN \"dbo\".\"tiny\" AS \"t\"", sql);
            }
        }

        [Fact]
        public void 两表From_Join形态不出现逗号连接()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // JOIN 形态绝不允许混进逗号连接 —— 两种形态互斥。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.DoesNotContain("\"o\", \"dbo\".\"t_detail\"", sql);
                Assert.Contains(" INNER JOIN ", sql);
            }
        }

        // ─────────────────────── 形态判定与各终态的一致性 ───────────────────────

        [Fact]
        public void 两表From不调Join_Count_走同一形态判定()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // Count() 内部新建 SelectNode 但共享同一个 FromNode（DeclaredTables 随之带上），
                // 故形态判定必须一致 —— 不能出现 "ToRendered 是逗号、Count 是单表" 的分裂。
                IFrom<DmlOrderProbe, DmlDetailProbe> query = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d");

                // 无关联条件 → Count 也应抛，而不是悄悄只查主表。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    query.Count();
                });

                Assert.Equal("From 逗号连接缺关联", ex.Feature);
            }
        }

        [Fact]
        public void 两表From不调Join_关联谓词在OrderBy不算数_仍抛缺关联()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ORDER BY 里出现 d 的列不构成"关联"：ORDER BY 不是筛选条件。
                // ★ V46：排序在投影链上 ⇒ 这条链先 Select 再 OrderBy；投影只取 o 的列，
                //   于是 `d` 仅出现在 ORDER BY 里，「ORDER BY 不算关联」这个判据依然被钉住。
                IFrom<DmlOrderProbe, DmlDetailProbe> query = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    query.Select((o, d) => new { o.Id })
                        .OrderBy<DmlDetailProbe>(d => new object[] { d.Qty })
                        .ToRendered();
                });

                Assert.Equal("From 逗号连接缺关联", ex.Feature);
            }
        }

        // ─────────────────────── 四条链共用同一形态判定 ───────────────────────
        // 主计划 §4.2.1 承诺「ToRendered / ToRenderedPretty 与 Count / Any 共用同一判定」。
        // 上面已覆盖 ToRendered 与 Count，这里补齐余下两条 —— 缺一条就是文档与实现不符。

        [Fact]
        public void 两表From不调Join_ToRenderedPretty_走同一形态判定()
        {
            // 美化开关必须建 Context 前配在 Options 上（Context 上补会 NRE）。
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.Format = new SqlFormatOptions();
            options.Format.Enabled = true;
            options.Format.MaxLineWidth = 60;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // ① 有跨表关联 → 美化输出必须仍带逗号连接，且是"多行"的（证明没被另一条路径绕过）。
                string pretty = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Where((DmlOrderProbe o, DmlDetailProbe d) => o.Id == d.OrderId)
                    .Select((o, d) => new { o.Id, d.Qty })
                    .ToRenderedPretty().Sql;

                Assert.Contains("\", \"dbo\".\"t_detail\" AS \"d\"", pretty);
                Assert.Contains("\n", pretty);

                // ② 无跨表关联 → 美化路径同样要抛，不能因为"只是打印"就放行。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .Where((DmlOrderProbe o, DmlDetailProbe d) => o.Status == "PAID")
                        .ToRenderedPretty();
                });

                Assert.Equal("From 逗号连接缺关联", ex.Feature);
            }
        }

        [Fact]
        public void 两表From不调Join_Any_走同一形态判定()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // Any() 会渲染 SELECT ... FROM ... WHERE，同样经过 RenderSelect → 判定必须一致。
                IFrom<DmlOrderProbe, DmlDetailProbe> query = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    query.Any();
                });

                Assert.Equal("From 逗号连接缺关联", ex.Feature);
            }
        }

        // ─────────────────────── 别名空间（原有防线，不受影响） ───────────────────────

        [Fact]
        public void 别名压根没声明_仍走原有的别名空间否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IFrom<DmlOrderProbe, DmlDetailProbe> query = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    // "x" 不在 From(…) 声明的别名空间里 → 应是另一条消息。
                    query.Where((DmlOrderProbe x, DmlDetailProbe o) => x.Id == o.OrderId);
                });

                Assert.Equal("别名空间", ex.Feature);
            }
        }
    }
}
