using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>递归 CTE 的行类型（CTE 行类型不带 <c>[Table]</c> —— 它压根不是表，列名 = 属性名）。</summary>
    public class CteTreeRow
    {
        public long Id { get; set; }
        public string LotNo { get; set; }
    }

    /// <summary>
    /// <b>V41 跨方言对照：递归 CTE 形状守卫</b>（R1 / R2 / R3）。
    /// <para>
    /// 本文件只钉一件事 —— <b>同一种写法在不同方言上是「构建期抛」还是「渲染出来」</b>，
    /// 因为那正是守卫里读能力位（<c>RecursiveUnionDistinct</c>）的那一处方言差异。
    /// 逐条规则的五家原文引用见 <c>CteBody.RequireRecursiveShape</c>；
    /// 渲染串的逐字比对由 Core 层承担（同一守卫、同一渲染路径，差异只在标识符引号）。
    /// </para>
    /// <para>
    /// ⚠️ 断言一律同时钉 <c>ex.Feature</c>：只断异常类型会被翻译器兜底异常顶包（V39 教训）。
    /// </para>
    /// </summary>
    public class RecursiveCteShapeTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer":
                    return new SqlServerDialect();
                case "PostgreSql":
                    return new PostgreSqlDialect();
                case "MySql":
                    return new MySqlDialect();
                case "Oracle":
                    return new OracleDialect();
                case "Sqlite":
                    return new SqliteDialect();
                default:
                    throw new System.ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        /// <summary>普通锚点（不引用 CTE 名）。</summary>
        private static IProjection<CteTreeRow> Anchor(WaahDBLContext db, string alias)
        {
            return db.From<PpLotDetail>(alias)
                .Select<PpLotDetail, CteTreeRow>(m => new CteTreeRow
                {
                    Id = m.Id,
                    LotNo = m.LotNo
                });
        }

        /// <summary>递归体：自引用恰好一次（合法形态）。</summary>
        private static IProjection<CteTreeRow> RecursiveOnce(
            WaahDBLContext db, CteSet<CteTreeRow> ctes)
        {
            return db.From<PpLotDetail, CteTreeRow>(db["c"], ctes["tree", "t"])
                .InnerJoin<PpLotDetail, CteTreeRow>((c, t) => c.Id == t.Id)
                .Select<PpLotDetail, CteTreeRow, CteTreeRow>((c, t) => new CteTreeRow
                {
                    Id = c.Id,
                    LotNo = t.LotNo
                });
        }

        /// <summary>递归体：CTE 自连接 ⇒ FROM 里自引用 2 次（五家全非法）。</summary>
        private static IProjection<CteTreeRow> RecursiveTwice(
            WaahDBLContext db, CteSet<CteTreeRow> ctes)
        {
            return db.From<PpLotDetail, CteTreeRow, CteTreeRow>(
                    db["c"], ctes["tree", "t1"], ctes["tree", "t2"])
                .InnerJoin<PpLotDetail, CteTreeRow, CteTreeRow>(
                    (c, t1, t2) => c.Id == t1.Id && t2.Id == t1.Id)
                .Select<PpLotDetail, CteTreeRow, CteTreeRow, CteTreeRow>((c, t1, t2) => new CteTreeRow
                {
                    Id = c.Id,
                    LotNo = t1.LotNo
                });
        }

        // ══════════ R2 · 递归边界算子：UNION 的逐家差异（本族的核心） ══════════

        /// <summary>
        /// ★ <b>边界用去重 <c>UNION</c>：SS / Oracle 非法</b>（两家原文都写明必须是 <c>UNION ALL</c>）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("Oracle")]
        public void 边界用Union_SS与Oracle_构建期抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].Union(RecursiveOnce(db, ctes));
                });

                Assert.Equal("CTE 递归边界算子", ex.Feature);

                // 抛在入链之前 ⇒ 链没被改动。
                Assert.Single(ctes["tree"].Parts);
            }
        }

        /// <summary>
        /// ★ <b>边界用去重 <c>UNION</c>：PG / MySQL / SQLite 合法</b>
        /// （PG「<c>UNION</c> (or <c>UNION ALL</c>)」、MySQL「<c>UNION ALL</c> or <c>UNION [DISTINCT]</c>」、
        /// SQLite「the UNION or UNION ALL operators」）。
        /// </summary>
        [Theory]
        [InlineData("PostgreSql",
            "WITH RECURSIVE \"tree\" AS (SELECT \"m\".\"Id\", \"m\".\"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"m\" UNION SELECT \"c\".\"Id\", \"t\".\"LotNo\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"c\" INNER JOIN \"tree\" AS \"t\" ON \"c\".\"Id\" = \"t\".\"Id\") SELECT \"x\".\"Id\", \"x\".\"LotNo\" FROM \"tree\" AS \"x\"")]
        [InlineData("MySql",
            "WITH RECURSIVE `tree` AS (SELECT `m`.`Id`, `m`.`lot_no` AS `LotNo` FROM `dbo`.`tb_PP_Lotdetail` AS `m` UNION SELECT `c`.`Id`, `t`.`LotNo` FROM `dbo`.`tb_PP_Lotdetail` AS `c` INNER JOIN `tree` AS `t` ON `c`.`Id` = `t`.`Id`) SELECT `x`.`Id`, `x`.`LotNo` FROM `tree` AS `x`")]
        [InlineData("Sqlite",
            "WITH RECURSIVE \"tree\" AS (SELECT \"m\".\"Id\", \"m\".\"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"m\" UNION SELECT \"c\".\"Id\", \"t\".\"LotNo\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"c\" INNER JOIN \"tree\" AS \"t\" ON \"c\".\"Id\" = \"t\".\"Id\") SELECT \"x\".\"Id\", \"x\".\"LotNo\" FROM \"tree\" AS \"x\"")]
        public void 边界用Union_其余三家_渲染UNION(string dialectName, string expected)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].Union(RecursiveOnce(db, ctes));

                string sql = db.From<CteTreeRow>(ctes["tree", "x"]).ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// ★ <b>边界用 <c>INTERSECT</c> / <c>EXCEPT</c>：五家全非法</b>
        /// （与能力位无关 —— 白名单外一律抛）。SQLite 一侧已由真库否证。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 边界用Intersect_五方言一致抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].Intersect(RecursiveOnce(db, ctes));
                });

                Assert.Equal("CTE 递归边界算子", ex.Feature);
            }
        }

        /// <summary>
        /// ★★ <b>锚点之间</b>用 <c>UNION</c>：<b>五方言一致放行</b>
        /// （SS 原文：<i>Anchor members must be combined by … UNION ALL, UNION, INTERSECT, or EXCEPT</i>）。
        /// 判据若挂成「链上出现过非 UnionAll 的算子」，本用例五家全红 —— 那会把合法 SQL 误杀。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 锚点之间用Union_五方言一致放行(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].Union(Anchor(db, "c1"));       // 锚点之间 —— 合法

                Assert.Equal(2, ctes["tree"].Parts.Count);
                Assert.False(ctes["tree"].IsRecursive);

                string sql = db.From<CteTreeRow>(ctes["tree", "x"]).ToRendered().Sql;
                Assert.Contains(" UNION ", sql);
            }
        }

        // ══════════ R1 / R3 · 五家一致非法的两条 ══════════

        /// <summary>R1 · 非递归体排在递归体之后 ⇒ 五方言一致抛。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void R1_递归体之后追加非递归体_五方言一致抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(Anchor(db, "c9"));
                });

                Assert.Equal("CTE 递归锚点", ex.Feature);
            }
        }

        /// <summary>R3 · 递归体 FROM 里自引用 2 次（自连接）⇒ 五方言一致抛。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void R3_递归体自引用两次_五方言一致抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(RecursiveTwice(db, ctes));
                });

                Assert.Equal("CTE 递归自引用次数", ex.Feature);
            }
        }

        // ══════════ R0 / R4 · V43 追加的两条 ══════════

        /// <summary>
        /// R0 · 第一个体就引用自己的名字（等于<b>没有锚点</b>）⇒ 五方言一致抛。
        /// 五家原文：SS「must contain at least two CTE query definitions, an anchor member and a
        /// recursive member」· Oracle「The anchor member must appear before the recursive member,
        /// and it cannot reference query_name」· PG「non_recursive_term UNION … recursive_term」·
        /// MySQL「The first SELECT … does not refer to the CTE name」·
        /// SQLite「One or more … must be non-recursive」。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void R0_首体即自引用_五方言一致抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].Body = RecursiveOnce(db, ctes);
                });

                Assert.Equal("CTE 递归锚点", ex.Feature);
                Assert.Contains("第一个体", ex.Message);
                Assert.Empty(ctes["tree"].Parts);
            }
        }

        /// <summary>
        /// ★ R4 · <b>多个递归成员：SS / MySQL / SQLite 合法</b>
        /// （SS「Multiple anchor members <b>and recursive members</b> can be defined」、
        /// MySQL「Each SELECT part can itself be a union of multiple SELECT statements」、
        /// SQLite「more than one of each is allowed」）。
        /// <para>
        /// 这三家的能力位 <c>SupportsMultipleRecursiveMembers</c> = <c>true</c>
        /// （V42 订正了 MySQL / SQLite 的错值）。SQLite 一侧另有真库实证。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void R4_多递归成员_三家放行(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));      // 第 1 个递归成员
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));      // 第 2 个递归成员 —— 合法

                Assert.Equal(3, ctes["tree"].Parts.Count);

                string sql = db.From<CteTreeRow>(ctes["tree", "x"]).ToRendered().Sql;

                // 两个递归成员 ⇒ 恰好两处 UNION ALL（锚点与第 1 个成员之间、两个成员之间）。
                Assert.Equal(
                    2,
                    sql.Split(new[] { "UNION ALL" }, System.StringSplitOptions.None).Length - 1);
            }
        }

        /// <summary>
        /// ★ R4 · <b>多个递归成员：PG / Oracle 非法</b>
        /// （PG「Only one recursive self-reference is permitted per query」、
        /// Oracle「must contain two query blocks」）⇒ 构建期抛。
        /// <para>
        /// ⚠️ 与 R3 的分界：R3 管<b>块内</b>（同一个 SELECT 引用几次），R4 管<b>跨块</b>
        /// （几个递归成员）。PG 那句原文是两条规则的共同依据 —— 这里每个递归体各自
        /// 只引用一次（R3 不触发），违规的是「成员个数」（R4）。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        public void R4_多递归成员_两家构建期抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");
                ctes["tree"].Body = Anchor(db, "m");
                ctes["tree"].UnionAll(RecursiveOnce(db, ctes));      // 第 1 个递归成员 —— 合法

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["tree"].UnionAll(RecursiveOnce(db, ctes));  // 第 2 个递归成员
                });

                Assert.Equal("CTE 递归成员个数", ex.Feature);
                Assert.Contains("\"tree\"", ex.Message);

                // 抛在入链之前 ⇒ 链停在 2 个体。
                Assert.Equal(2, ctes["tree"].Parts.Count);
            }
        }
    }
}
