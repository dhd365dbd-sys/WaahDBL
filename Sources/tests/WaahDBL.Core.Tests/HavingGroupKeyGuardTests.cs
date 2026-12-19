using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// D226：<b><c>GROUP BY</c> 之后 <c>HAVING</c> 只允许「分组键的列」与「聚合值」</b>。
    /// <para>
    /// 这条规则与投影列表受约束的是<b>同一条</b> SQL 规则，所以门禁也必须只有一份判据
    /// （<c>GroupKeyProjectionGuard</c>）。缺它时的实测后果（五引擎真库，见 D226 账本）：
    /// SQL Server 8120 / PostgreSQL 42803 / Oracle ORA-00979 / MySQL
    /// <c>1054 Unknown column 'firstname' in 'having clause'</c>；而 <b>SQLite 不检查</b>，
    /// 会静默返回组内任意一行的值 —— 同一条链在四家跑不起来、在 SQLite 上「跑得通但答案是错的」。
    /// </para>
    /// <para>
    /// 本类同时负责<b>不误伤</b>：合法形态（分组键列、聚合包住、两者混合、<c>Sql.Raw</c> 片段、
    /// 闭包变量、以及「同名但不同表」的列）必须全部放行。
    /// </para>
    /// </summary>
    public class HavingGroupKeyGuardTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ─────────────────────────── 拦：裸非分组列 ───────────────────────────

        [Fact]
        public void Having_裸用非分组列_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { x.LotNo })
                        .Having(x => x.Status == "A")
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("HAVING 里只能出现分组键的列或聚合值", ex.Message);
                Assert.Contains("OrderProbe.Status", ex.Message);
                Assert.Equal("分组键与 HAVING", ex.Feature);
            }
        }

        [Fact]
        public void Having_报错给出四家错误码与SQLite静默事实()
        {
            // 报错的价值在于「两条出路 + 为什么」：只写「不允许」的话，
            // 用户会以为是本库的限制，而去别的库上试 —— 四家会告诉他同样的事，
            // SQLite 则会给他一个看起来正常的错误答案。
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { x.LotNo })
                        .Having(x => x.Qty > 0m)
                        .Select(x => new { x.LotNo })
                        .ToRendered();
                });

                Assert.Contains("8120", ex.Message);
                Assert.Contains("42803", ex.Message);
                Assert.Contains("ORA-00979", ex.Message);
                Assert.Contains("1054", ex.Message);
                Assert.Contains("SQLite", ex.Message);

                // 三条出路：加进分组键 / 包进聚合 / 挪到 Where
                Assert.Contains("GroupBy", ex.Message);
                Assert.Contains("Sql.Sum", ex.Message);
                Assert.Contains("Where", ex.Message);
            }
        }

        [Fact]
        public void Having_多表链_裸用非分组列_构建期否决()
        {
            // 两条链（单表 QueryBuilder / 多表 MultiTableQueryBuilder）必须各接一次 ——
            // 漏一条的症状是「多表链静默放行、单表链报错」，同一语义两套口径。
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .GroupBy((o, c) => new object[] { c.Name })
                        .Having((o, c) => o.LotNo == "L1")
                        .Select((o, c) => new { c.Name, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("HAVING 里只能出现分组键的列或聚合值", ex.Message);
                Assert.Contains("OrderProbe.LotNo", ex.Message);
            }
        }

        [Fact]
        public void Having_分组键是子表列_引用主表同名列仍否决()
        {
            // ★ 判据是「表实体类型 + 成员名」，不是「成员名」。
            //   两张表都有 Id：分组键是 c.Id 时，Having 里的 o.Id 必须被拦 ——
            //   若按名字比，这里会静默放行一条四家都拒绝的 SQL。
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .GroupBy((o, c) => new object[] { c.Id })
                        .Having((o, c) => o.Id == 1)
                        .Select((o, c) => new { c.Id, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("HAVING 里只能出现分组键的列或聚合值", ex.Message);
                Assert.Contains("OrderProbe.Id", ex.Message);
            }
        }

        [Fact]
        public void Having_叠加多条时第二条越界_构建期否决()
        {
            // Having 可连调（AND 叠加）。守卫在每次调用时各自校验，不能只查第一条。
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { x.LotNo })
                        .Having(x => Sql.Count() > 1)
                        .Having(x => x.Status == "A")
                        .Select(x => new { x.LotNo })
                        .ToRendered();
                });

                Assert.Contains("HAVING 里只能出现分组键的列或聚合值", ex.Message);
            }
        }

        // ─────────────────────────── 放行：合法形态 ───────────────────────────

        [Fact]
        public void Having_分组键内的列_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => x.LotNo == "L1")
                    .Select(x => new { x.LotNo })
                    .ToRendered().Sql;

                Assert.Contains("HAVING \"o\".\"lot_no\" = ", sql);
            }
        }

        [Fact]
        public void Having_聚合包住非分组列_放行()
        {
            // 与投影位一致：聚合容器内部的列不必出现在 GROUP BY 里。
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => Sql.Max(x.Status) != null)
                    .Select(x => new { x.LotNo })
                    .ToRendered().Sql;

                Assert.Contains("HAVING MAX(\"o\".\"status\") IS NOT NULL", sql);
            }
        }

        [Fact]
        public void Having_分组键与聚合混合_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => x.LotNo == "L1" && Sql.Count() > 1)
                    .Select(x => new { x.LotNo })
                    .ToRendered().Sql;

                Assert.Contains("HAVING \"o\".\"lot_no\" = ", sql);
                Assert.Contains("COUNT(*) > ", sql);
            }
        }

        [Fact]
        public void Having_多表链_分组键内的列_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .GroupBy((o, c) => new object[] { c.Name })
                    .Having((o, c) => c.Name != null)
                    .Select((o, c) => new { c.Name })
                    .ToRendered().Sql;

                Assert.Contains("HAVING \"c\".\"name\" IS NOT NULL", sql);
            }
        }

        [Fact]
        public void Having_Raw片段_放行()
        {
            // Sql.Raw 是不透明片段（D224 已否决它在「值位」，谓词位不受影响）——
            // 采集器看不到里面的列，保守放行。用户自己为这段 SQL 负责。
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => Sql.Raw<bool>("1 = 1"))
                    .Select(x => new { x.LotNo })
                    .ToRendered().Sql;

                Assert.Contains("HAVING", sql);
            }
        }

        [Fact]
        public void Having_闭包变量_放行()
        {
            // 闭包走参数，不是「表实体的列引用」，不应参与判据。
            string value = "L1";
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Having(x => x.LotNo == value && Sql.Count() > 1)
                    .Select(x => new { x.LotNo })
                    .ToRendered().Sql;

                Assert.Contains("HAVING", sql);
            }
        }

        [Fact]
        public void HavingIf_false_不校验也不追加()
        {
            // HavingIf(false, …) 整条不追加 —— 既然不生成 SQL，就不该因它抛。
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .HavingIf(false, x => x.Status == "A")
                    .Select(x => new { x.LotNo })
                    .ToRendered().Sql;
                Assert.DoesNotContain("HAVING", sql);
            }
        }
    }
}
