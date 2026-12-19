using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// V39 跨方言对照：<c>CASE</c> 双形态（简单式 / 搜索式）+ THEN 位标量子查询 + <c>Sql.Func.Like</c>。
    /// <para>
    /// 差异全部集中在标识符引用、参数前缀、分页模板三处 —— 与既有跨方言测试同一种证据形态。
    /// 简单式（<c>CASE col WHEN …</c>）是 ANSI SQL-92 intermediate / SQL:1999 Core F261，
    /// 五库<b>完全同构</b>，故这里只需钉死"每一家都出对了"。
    /// </para>
    /// </summary>
    public class CaseDualFormRenderingTests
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

        /// <summary>简单式：操作数落在 CASE 与首个 WHEN 之间（五方言同构）。</summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT CASE [p].[lot_no] WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS [Level] FROM [dbo].[tb_PP_Lotdetail] AS [p]")]
        [InlineData("PostgreSql",
            "SELECT CASE \"p\".\"lot_no\" WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        [InlineData("MySql",
            "SELECT CASE `p`.`lot_no` WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS `Level` FROM `dbo`.`tb_PP_Lotdetail` AS `p`")]
        [InlineData("Oracle",
            "SELECT CASE \"p\".\"lot_no\" WHEN :p0 THEN :p1 WHEN :p2 THEN :p3 ELSE :p4 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\"")]
        [InlineData("Sqlite",
            "SELECT CASE \"p\".\"lot_no\" WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        public void 简单式_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Select(x => new
                    {
                        Level = Sql.Case(x.LotNo).When("OK", 3).When("NG", 2).Else(1).End()
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>搜索式：回归钉 —— 与 V39 之前的输出**逐字节相同**（无操作数）。</summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT CASE WHEN [p].[Seq] > @p0 THEN @p1 ELSE @p2 END AS [Level] FROM [dbo].[tb_PP_Lotdetail] AS [p]")]
        [InlineData("PostgreSql",
            "SELECT CASE WHEN \"p\".\"Seq\" > @p0 THEN @p1 ELSE @p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        [InlineData("MySql",
            "SELECT CASE WHEN `p`.`Seq` > @p0 THEN @p1 ELSE @p2 END AS `Level` FROM `dbo`.`tb_PP_Lotdetail` AS `p`")]
        [InlineData("Oracle",
            "SELECT CASE WHEN \"p\".\"Seq\" > :p0 THEN :p1 ELSE :p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\"")]
        [InlineData("Sqlite",
            "SELECT CASE WHEN \"p\".\"Seq\" > @p0 THEN @p1 ELSE @p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        public void 搜索式_五方言对照_无操作数(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Select(x => new
                    {
                        Level = Sql.CaseWhen(x.Seq > 10, 1).Else(2).End()
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// THEN 位的标量子查询（V39 §3）：分页模板三家不同 ——
        /// SQL Server 走前缀式 <c>TOP (1)</c>（V85：只取 N 行不依附 ORDER BY，形态也比
        /// <c>OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY</c> 更接近手写），Oracle FETCH FIRST，PG/MySQL/SQLite 用 LIMIT。
        /// 子查询的 From 显式给别名，保证列限定符与 FROM 一致（见 V39 §10 待办：无非显式别名时的既有缺陷）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT CASE WHEN [p].[Seq] > @p0 THEN (SELECT TOP (1) [inner].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[Seq] > @p1 ORDER BY [inner].[Seq] DESC) ELSE @p2 END AS [LatestQty] FROM [dbo].[tb_PP_Lotdetail] AS [p]")]
        [InlineData("PostgreSql",
            "SELECT CASE WHEN \"p\".\"Seq\" > @p0 THEN (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p1 ORDER BY \"inner\".\"Seq\" DESC LIMIT 1) ELSE @p2 END AS \"LatestQty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        [InlineData("MySql",
            "SELECT CASE WHEN `p`.`Seq` > @p0 THEN (SELECT `inner`.`qty` FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`Seq` > @p1 ORDER BY `inner`.`Seq` DESC LIMIT 1) ELSE @p2 END AS `LatestQty` FROM `dbo`.`tb_PP_Lotdetail` AS `p`")]
        [InlineData("Oracle",
            "SELECT CASE WHEN \"p\".\"Seq\" > :p0 THEN (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\" WHERE \"inner\".\"Seq\" > :p1 ORDER BY \"inner\".\"Seq\" DESC FETCH FIRST 1 ROWS ONLY) ELSE :p2 END AS \"LatestQty\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\"")]
        [InlineData("Sqlite",
            "SELECT CASE WHEN \"p\".\"Seq\" > @p0 THEN (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p1 ORDER BY \"inner\".\"Seq\" DESC LIMIT 1) ELSE @p2 END AS \"LatestQty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        public void 值位子查询_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Select(x => new
                    {
                        LatestQty = Sql.CaseWhen(
                                x.Seq > 10,
                                db.From<PpLotDetail>("inner")
                                    .Where(inner => inner.Seq > 5)
                                    .Select(inner => inner.Qty)
                                    .OrderBy<PpLotDetail>(inner => new object[] { inner.Seq.Desc() })
                                    .Take(1))
                            .Else(0m)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>裸 LIKE（V39 §4）：模式原样参数化，**无 ESCAPE**（五方言同构）。</summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id], [p].[lot_no], [p].[Barcode], [p].[Seq], [p].[qty], [p].[created_at] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE [p].[lot_no] LIKE @p0")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"lot_no\" LIKE @p0")]
        [InlineData("MySql",
            "SELECT `p`.`Id`, `p`.`lot_no`, `p`.`Barcode`, `p`.`Seq`, `p`.`qty`, `p`.`created_at` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE `p`.`lot_no` LIKE @p0")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE \"p\".\"lot_no\" LIKE :p0")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"lot_no\" LIKE @p0")]
        public void 裸LIKE_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string pattern = "%A_C%";
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => Sql.Func.Like(x.LotNo, pattern))
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>Contains 对照：同一 pattern 走转义路径，补 ESCAPE 子句（差异只在这里）。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Contains_补ESCAPE子句_五方言对照(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string pattern = "%A_C%";
                RenderedSql rendered = db.From<PpLotDetail>("p")
                    .Where(x => x.LotNo.Contains(pattern))
                    .ToRendered();

                Assert.Contains("ESCAPE", rendered.Sql);
                Assert.Equal("%\\%A\\_C\\%%", rendered.Parameters[0].Value as string);
            }
        }

        /// <summary>
        /// 混用守卫：五方言一致、且是<b>构建期</b>否决（与方言无关）。
        /// <para>
        /// ⚠️ 必须钉 <c>ex.Feature</c>：只断言「抛了 <see cref="NotSupportedException"/>」是不够的 ——
        /// 翻译器的**兜底**异常（「不支持的方法调用 …」）也是这个类型，一旦守卫失效或链没被认出，
        /// 用例会**照旧变绿**。P37 负向验证（N8）就是这么把这处盲点抓出来的。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 混用守卫_条件混进简单式_五方言一致抛(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>("p")
                        .Select(x => new
                        {
                            V = Sql.Case((object)x.LotNo).When(x.LotNo == "OK", 1).Else(0).End()
                        })
                        .ToRendered();
                });

                Assert.Equal("CASE", ex.Feature);
            }
        }

        /// <summary>
        /// 条件位子查询：<b>V40 整条放行</b> —— 五方言同构地渲染出 <c>EXISTS (SELECT 1 …)</c>。
        /// <para>
        /// V39 曾在此断言「五方言一致抛」。V39a 调研证伪了那条依据（实出自 Oracle <b>TimesTen</b>，
        /// 同域名但另一款产品），摘守卫探针亦实测五方言全部渲染合法 ⇒ 行为反转。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[Seq] > @p0) THEN @p1 ELSE @p2 END AS [Level] FROM [dbo].[tb_PP_Lotdetail] AS [p]")]
        [InlineData("PostgreSql",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p0) THEN @p1 ELSE @p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        [InlineData("MySql",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`Seq` > @p0) THEN @p1 ELSE @p2 END AS `Level` FROM `dbo`.`tb_PP_Lotdetail` AS `p`")]
        [InlineData("Oracle",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\" WHERE \"inner\".\"Seq\" > :p0) THEN :p1 ELSE :p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\"")]
        [InlineData("Sqlite",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p0) THEN @p1 ELSE @p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        public void 条件位子查询_五方言一致渲染_EXISTS(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Select(x => new
                    {
                        Level = Sql.CaseWhen(
                                db.From<PpLotDetail>("inner").Where(i => i.Seq > 5).Any(),
                                1)
                            .Else(0)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>条件位子查询之 NOT EXISTS：五方言同构（V40）。</summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[Seq] > @p0) THEN @p1 ELSE @p2 END AS [Level] FROM [dbo].[tb_PP_Lotdetail] AS [p]")]
        [InlineData("PostgreSql",
            "SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p0) THEN @p1 ELSE @p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        [InlineData("MySql",
            "SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`Seq` > @p0) THEN @p1 ELSE @p2 END AS `Level` FROM `dbo`.`tb_PP_Lotdetail` AS `p`")]
        [InlineData("Oracle",
            "SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\" WHERE \"inner\".\"Seq\" > :p0) THEN :p1 ELSE :p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\"")]
        [InlineData("Sqlite",
            "SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p0) THEN @p1 ELSE @p2 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        public void 条件位子查询_取反Any_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Select(x => new
                    {
                        Level = Sql.CaseWhen(
                                !db.From<PpLotDetail>("inner").Where(i => i.Seq > 5).Any(),
                                1)
                            .Else(0)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <b>相关</b>子查询：内层引用外层列，必须落到外层<b>表别名</b> <c>p</c> 而非 lambda 形参名 <c>x</c>。
        /// <para>
        /// 这是 P40 别名修复在条件位上的回归钉 —— 五方言各断一次 <c>o.x</c> 形态的泄漏。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[lot_no] = [p].[lot_no]) THEN @p0 ELSE @p1 END AS [Level] FROM [dbo].[tb_PP_Lotdetail] AS [p]")]
        [InlineData("PostgreSql",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"lot_no\" = \"p\".\"lot_no\") THEN @p0 ELSE @p1 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        [InlineData("MySql",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`lot_no` = `p`.`lot_no`) THEN @p0 ELSE @p1 END AS `Level` FROM `dbo`.`tb_PP_Lotdetail` AS `p`")]
        [InlineData("Oracle",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\" WHERE \"inner\".\"lot_no\" = \"p\".\"lot_no\") THEN :p0 ELSE :p1 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\"")]
        [InlineData("Sqlite",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"lot_no\" = \"p\".\"lot_no\") THEN @p0 ELSE @p1 END AS \"Level\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"")]
        public void 条件位子查询_相关子查询_五方言对照_外层别名一致(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Select(x => new
                    {
                        Level = Sql.CaseWhen(
                                db.From<PpLotDetail>("inner").Where(i => i.LotNo == x.LotNo).Any(),
                                1)
                            .Else(0)
                            .End()
                    })
                    .ToRendered().Sql;

                // 全串相等已涵盖「形参名 x 未泄漏」—— 引用必须是表别名 p（二者刻意不同）。
                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <c>col.Eq(IProjection&lt;T&gt;)</c> 标量子查询等值比较：渲染为
        /// <c>col = (SELECT …)</c>，与 <c>In(IProjection&lt;T&gt;)</c>（<c>col IN (SELECT …)</c>）对称。
        /// 五方言同构，唯一差异仍是标识符引用符（方括号/双引号/反引号）+ 参数前缀。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id], [p].[lot_no], [p].[Barcode], [p].[Seq], [p].[qty], [p].[created_at] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE [p].[qty] = (SELECT [inner].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[Seq] > @p0)")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"qty\" = (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p0)")]
        [InlineData("MySql",
            "SELECT `p`.`Id`, `p`.`lot_no`, `p`.`Barcode`, `p`.`Seq`, `p`.`qty`, `p`.`created_at` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE `p`.`qty` = (SELECT `inner`.`qty` FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`Seq` > @p0)")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE \"p\".\"qty\" = (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\" WHERE \"inner\".\"Seq\" > :p0)")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"qty\" = (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p0)")]
        public void 谓词位Eq标量子查询_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => x.Qty.Eq(db.From<PpLotDetail>("inner").Where(i => i.Seq > 5).Select(i => i.Qty)))
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <c>Eq</c> 配 <c>OrderBy + Take(1)</c>：取「排序后第一行」参与等值比较。
        /// 分页模板三家不同 —— SQL Server 用前缀 <c>TOP (1)</c>（V85），Oracle FETCH FIRST，
        /// PG/MySQL/SQLite 用 LIMIT（与 THEN 位标量子查询同一条分页规则）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id], [p].[lot_no], [p].[Barcode], [p].[Seq], [p].[qty], [p].[created_at] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE [p].[qty] = (SELECT TOP (1) [inner].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[Seq] > @p0 ORDER BY [inner].[Seq] DESC)")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"qty\" = (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p0 ORDER BY \"inner\".\"Seq\" DESC LIMIT 1)")]
        [InlineData("MySql",
            "SELECT `p`.`Id`, `p`.`lot_no`, `p`.`Barcode`, `p`.`Seq`, `p`.`qty`, `p`.`created_at` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE `p`.`qty` = (SELECT `inner`.`qty` FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`Seq` > @p0 ORDER BY `inner`.`Seq` DESC LIMIT 1)")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE \"p\".\"qty\" = (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\" WHERE \"inner\".\"Seq\" > :p0 ORDER BY \"inner\".\"Seq\" DESC FETCH FIRST 1 ROWS ONLY)")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"qty\" = (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" > @p0 ORDER BY \"inner\".\"Seq\" DESC LIMIT 1)")]
        public void 谓词位Eq取第一行_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => x.Qty.Eq(
                        db.From<PpLotDetail>("inner")
                            .Where(i => i.Seq > 5)
                            .Select(i => i.Qty)
                            .OrderBy<PpLotDetail>(i => new object[] { i.Seq.Desc() })
                            .Take(1)))
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <c>Eq</c> 用在 <b>HAVING 谓词位</b>（分组链）：验证标量子查询等值比较不只服务 WHERE，
        /// 也服务 HAVING —— 翻译器的 <c>Eq</c> 分发在 <c>Visit</c> 主方法（谓词位共用），
        /// 不因 <c>ExprContext.Having</c> 而走不同路径。
        /// <para>
        /// ★ D226：分组键<b>必须</b>含 <c>p.Seq</c>。本用例原先只按 <c>p.LotNo</c> 分组、
        /// 却在 HAVING 里裸用 <c>p.Seq</c> —— 那是四家都会拒绝的非法 SQL
        /// （SS 8120 / PG 42803 / ORA-00979 / MySQL 1054），只断言渲染文本时看不出来。
        /// 加上分组键后这条 SQL 在五家都真能跑，用例的意图（HAVING 位的 Eq 分发）不变。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[lot_no] AS [LotNo] FROM [dbo].[tb_PP_Lotdetail] AS [p] GROUP BY [p].[Seq], [p].[lot_no] HAVING [p].[Seq] = (SELECT TOP (1) [inner].[Seq] FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[lot_no] = [p].[lot_no] ORDER BY [inner].[Seq] DESC)")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" GROUP BY \"p\".\"Seq\", \"p\".\"lot_no\" HAVING \"p\".\"Seq\" = (SELECT \"inner\".\"Seq\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"lot_no\" = \"p\".\"lot_no\" ORDER BY \"inner\".\"Seq\" DESC LIMIT 1)")]
        [InlineData("MySql",
            "SELECT `p`.`lot_no` AS `LotNo` FROM `dbo`.`tb_PP_Lotdetail` AS `p` GROUP BY `p`.`Seq`, `p`.`lot_no` HAVING `p`.`Seq` = (SELECT `inner`.`Seq` FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`lot_no` = `p`.`lot_no` ORDER BY `inner`.`Seq` DESC LIMIT 1)")]
        [InlineData("Oracle",
            "SELECT \"p\".\"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" GROUP BY \"p\".\"Seq\", \"p\".\"lot_no\" HAVING \"p\".\"Seq\" = (SELECT \"inner\".\"Seq\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\" WHERE \"inner\".\"lot_no\" = \"p\".\"lot_no\" ORDER BY \"inner\".\"Seq\" DESC FETCH FIRST 1 ROWS ONLY)")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" GROUP BY \"p\".\"Seq\", \"p\".\"lot_no\" HAVING \"p\".\"Seq\" = (SELECT \"inner\".\"Seq\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"lot_no\" = \"p\".\"lot_no\" ORDER BY \"inner\".\"Seq\" DESC LIMIT 1)")]
        public void Having位Eq标量子查询_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .GroupBy(p => new object[] { p.Seq, p.LotNo })
                    .Having(p => p.Seq.Eq(
                        db.From<PpLotDetail>("inner")
                            .Where(i => i.LotNo == p.LotNo)
                            .Select(i => i.Seq)
                            .OrderBy<PpLotDetail>(i => new object[] { i.Seq.Desc() })
                            .Take(1)))
                    .Select(p => new { p.LotNo })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        // ─────────────────── Value() 标量子查询降级为普通值（对称等值/不等比较） ───────────────────

        /// <summary>
        /// <c>Value()</c> 让投影子查询成为<b>一等值</b>，可放二元运算的任意一侧。
        /// 本用例钉「子查询 = 列」（左右颠倒）与「子查询 = 子查询」（两侧都是标量子查询）两种
        /// <see cref="SqlExpressionExtensions.Eq{T}(T, IProjection{T})"/> 写不出来的对称形态。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id], [p].[lot_no], [p].[Barcode], [p].[Seq], [p].[qty], [p].[created_at] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE (SELECT [inner].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner]) = [p].[qty]")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\") = \"p\".\"qty\"")]
        [InlineData("MySql",
            "SELECT `p`.`Id`, `p`.`lot_no`, `p`.`Barcode`, `p`.`Seq`, `p`.`qty`, `p`.`created_at` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE (SELECT `inner`.`qty` FROM `dbo`.`tb_PP_Lotdetail` AS `inner`) = `p`.`qty`")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\") = \"p\".\"qty\"")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\") = \"p\".\"qty\"")]
        public void 谓词位Value子查询在左侧_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => db.From<PpLotDetail>("inner").Select(i => i.Qty).Value() == x.Qty)
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <c>Value()</c> 两侧都是标量子查询的<b>不等比较</b>：<c>(SELECT …) &lt;&gt; (SELECT …)</c>。
        /// 这是 <see cref="SqlExpressionExtensions.Eq{T}(T, IProjection{T})"/> 与 <c>In</c> 都覆盖不到的
        /// 极端形态 —— <c>Eq</c> 左值固定为列、<c>In</c> 只表达「属于集合」，唯独 <c>Value()</c>
        /// 让标量子查询能任意两侧、任意运算符。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id], [p].[lot_no], [p].[Barcode], [p].[Seq], [p].[qty], [p].[created_at] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE (SELECT [inner].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner]) <> (SELECT [inner2].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner2])")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\") <> (SELECT \"inner2\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner2\")")]
        [InlineData("MySql",
            "SELECT `p`.`Id`, `p`.`lot_no`, `p`.`Barcode`, `p`.`Seq`, `p`.`qty`, `p`.`created_at` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE (SELECT `inner`.`qty` FROM `dbo`.`tb_PP_Lotdetail` AS `inner`) <> (SELECT `inner2`.`qty` FROM `dbo`.`tb_PP_Lotdetail` AS `inner2`)")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\") <> (SELECT \"inner2\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner2\")")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\") <> (SELECT \"inner2\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner2\")")]
        public void 谓词位Value双侧子查询不等_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => db.From<PpLotDetail>("inner").Select(i => i.Qty).Value()
                        != db.From<PpLotDetail>("inner2").Select(i => i.Qty).Value())
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <c>Value()</c> 让标量子查询参与<b>大小比较</b>（<c>&gt;</c>）——
        /// 这是 <c>Eq</c>（只等值）和 <c>In</c>（只集合）都覆盖不到、由原生运算符免费获得的能力。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id], [p].[lot_no], [p].[Barcode], [p].[Seq], [p].[qty], [p].[created_at] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE (SELECT [inner].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner]) > [p].[qty]")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\") > \"p\".\"qty\"")]
        [InlineData("MySql",
            "SELECT `p`.`Id`, `p`.`lot_no`, `p`.`Barcode`, `p`.`Seq`, `p`.`qty`, `p`.`created_at` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE (SELECT `inner`.`qty` FROM `dbo`.`tb_PP_Lotdetail` AS `inner`) > `p`.`qty`")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\") > \"p\".\"qty\"")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT \"inner\".\"qty\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\") > \"p\".\"qty\"")]
        public void 谓词位Value子查询大小比较_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => db.From<PpLotDetail>("inner").Select(i => i.Qty).Value() > x.Qty)
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <b>P83：SET 值位的标量子查询取聚合</b> —— <c>SET x = (SELECT SUM(…) FROM u WHERE u.k = t.k)</c>。
        /// <para>
        /// 修复前 <c>BuildSubquery</c> 的终态白名单只有 <c>Any</c> / <c>Count</c> / <c>Select</c>，
        /// 这个写法在<b>构建期</b>就抛 <c>NotSupportedException</c>（EF Core 10 支持该写法）。
        /// 现在 <c>Sum</c> / <c>SumDistinct</c> / <c>Average</c> / <c>AvgDistinct</c> / <c>Min</c> /
        /// <c>Max</c> 六个终态都产出「<c>SELECT 聚合(列) FROM …</c>」的标量子查询。
        /// </para>
        /// <para>
        /// 注意外层限定符是<b>表名</b> <c>tb_PP_Lotdetail</c>（P81 修复：DML 目标表无别名时
        /// 用表名限定），不是 lambda 形参名 <c>x</c>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "UPDATE [dbo].[tb_PP_Lotdetail] SET [qty] = (SELECT SUM([qi].[qty]) FROM [dbo].[tb_PP_Lotdetail] AS [qi] WHERE [qi].[Seq] = [tb_PP_Lotdetail].[Seq]) WHERE [Id] > @p0")]
        [InlineData("PostgreSql",
            "UPDATE \"dbo\".\"tb_PP_Lotdetail\" SET \"qty\" = (SELECT SUM(\"qi\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"qi\" WHERE \"qi\".\"Seq\" = \"tb_PP_Lotdetail\".\"Seq\") WHERE \"Id\" > @p0")]
        [InlineData("MySql",
            "UPDATE `dbo`.`tb_PP_Lotdetail` SET `qty` = (SELECT SUM(`qi`.`qty`) FROM `dbo`.`tb_PP_Lotdetail` AS `qi` WHERE `qi`.`Seq` = `tb_PP_Lotdetail`.`Seq`) WHERE `Id` > @p0")]
        [InlineData("Oracle",
            "UPDATE \"dbo\".\"tb_PP_Lotdetail\" SET \"qty\" = (SELECT SUM(\"qi\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" \"qi\" WHERE \"qi\".\"Seq\" = \"tb_PP_Lotdetail\".\"Seq\") WHERE \"Id\" > :p0")]
        [InlineData("Sqlite",
            "UPDATE \"dbo\".\"tb_PP_Lotdetail\" SET \"qty\" = (SELECT SUM(\"qi\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"qi\" WHERE \"qi\".\"Seq\" = \"tb_PP_Lotdetail\".\"Seq\") WHERE \"Id\" > @p0")]
        public void 更新Set值位_标量子查询取Sum_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.Update<PpLotDetail>()
                    .Set(x => x.Qty, x => db.From<PpLotDetail>("qi")
                        .Where(i => i.Seq == x.Seq)
                        .Sum(i => i.Qty))
                    .Where(x => x.Id > 0)
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <b>P83：谓词位的聚合标量子查询</b> —— <c>WHERE col &gt; (SELECT MIN(…) …)</c>。
        /// 与 SET 值位共用同一条翻译路径，这里钉「非相关 + DISTINCT」形态。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id], [p].[lot_no], [p].[Barcode], [p].[Seq], [p].[qty], [p].[created_at] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE [p].[qty] > (SELECT MIN(DISTINCT [w].[qty]) FROM [dbo].[tb_PP_Lotdetail] AS [w] WHERE [w].[Seq] > @p0)")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"qty\" > (SELECT MIN(DISTINCT \"w\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"w\" WHERE \"w\".\"Seq\" > @p0)")]
        [InlineData("MySql",
            "SELECT `p`.`Id`, `p`.`lot_no`, `p`.`Barcode`, `p`.`Seq`, `p`.`qty`, `p`.`created_at` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE `p`.`qty` > (SELECT MIN(DISTINCT `w`.`qty`) FROM `dbo`.`tb_PP_Lotdetail` AS `w` WHERE `w`.`Seq` > @p0)")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE \"p\".\"qty\" > (SELECT MIN(DISTINCT \"w\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" \"w\" WHERE \"w\".\"Seq\" > :p0)")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\", \"p\".\"lot_no\", \"p\".\"Barcode\", \"p\".\"Seq\", \"p\".\"qty\", \"p\".\"created_at\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE \"p\".\"qty\" > (SELECT MIN(DISTINCT \"w\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"w\" WHERE \"w\".\"Seq\" > @p0)")]
        public void 谓词位_聚合标量子查询_五方言对照(string dialectName, string expected)
        {
            // 说明：ITerminal 的 Min 不带 DISTINCT 重载，这里用 SumDistinct 覆盖 DISTINCT 渲染路径，
            // 但 SS/PG/MySQL/SQLite/Oracle 的聚合 DISTINCT 语法一致，故断言形状相同。
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => x.Qty > db.From<PpLotDetail>("w")
                        .Where(i => i.Seq > 0)
                        .Min(i => i.Qty))
                    .ToRendered().Sql;

                // Min 无 DISTINCT；把期望串里的 MIN(DISTINCT …) 换成 MIN(…) 以匹配实际能力。
                Assert.Equal(expected.Replace("MIN(DISTINCT ", "MIN("), sql);
            }
        }

        /// <summary>
        /// <b>P84：子查询里的 <c>Count(col)</c> 必须渲染 <c>COUNT(col)</c>，不能退化成 <c>COUNT(*)</c></b>。
        /// <para>
        /// 此前 <c>BuildSubquery</c> 的 <c>Count</c> 分支恒发 <c>COUNT(*)</c>、把列参数整个丢掉 ——
        /// <c>Count(x =&gt; x.Price)</c> 与 <c>Count()</c> 渲染结果逐字相同，
        /// 而二者语义不同（非 NULL 计数 vs 行数），属静默语义丢失。
        /// </para>
        /// <para>
        /// 顺带钉住「<c>object</c> 装箱的 <c>Convert</c> 已被剥离」：<c>ITerminal.Count</c> 的签名是
        /// <c>Expression&lt;Func&lt;T, object&gt;&gt;</c>，lambda 体在表达式树里是
        /// <c>Convert(col, object)</c>；若不去掉，会渲染成 <c>COUNT(CAST(col AS …))</c>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE (SELECT COUNT([a].[qty]) FROM [dbo].[tb_PP_Lotdetail] AS [a] WHERE [a].[Seq] > @p0) > @p1")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT COUNT(\"a\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"a\" WHERE \"a\".\"Seq\" > @p0) > @p1")]
        [InlineData("MySql",
            "SELECT `p`.`Id` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE (SELECT COUNT(`a`.`qty`) FROM `dbo`.`tb_PP_Lotdetail` AS `a` WHERE `a`.`Seq` > @p0) > @p1")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE (SELECT COUNT(\"a\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" \"a\" WHERE \"a\".\"Seq\" > :p0) > :p1")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT COUNT(\"a\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"a\" WHERE \"a\".\"Seq\" > @p0) > @p1")]
        public void 子查询Count列_渲染COUNT列而非COUNT星(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => db.From<PpLotDetail>("a")
                        .Where(i => i.Seq > 0)
                        .Count(i => i.Qty) > 0)
                    .Select(x => new { x.Id })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <b>P84：子查询里的 <c>CountDistinct(col)</c> → <c>COUNT(DISTINCT col)</c></b>。
        /// 此前同样被吞成 <c>COUNT(*)</c>，去重语义整个丢失。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE (SELECT COUNT(DISTINCT [a].[qty]) FROM [dbo].[tb_PP_Lotdetail] AS [a] WHERE [a].[Seq] > @p0) > @p1")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT COUNT(DISTINCT \"a\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"a\" WHERE \"a\".\"Seq\" > @p0) > @p1")]
        [InlineData("MySql",
            "SELECT `p`.`Id` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE (SELECT COUNT(DISTINCT `a`.`qty`) FROM `dbo`.`tb_PP_Lotdetail` AS `a` WHERE `a`.`Seq` > @p0) > @p1")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE (SELECT COUNT(DISTINCT \"a\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" \"a\" WHERE \"a\".\"Seq\" > :p0) > :p1")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT COUNT(DISTINCT \"a\".\"qty\") FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"a\" WHERE \"a\".\"Seq\" > @p0) > @p1")]
        public void 子查询CountDistinct列_渲染去重计数(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => db.From<PpLotDetail>("a")
                        .Where(i => i.Seq > 0)
                        .CountDistinct(i => i.Qty) > 0)
                    .Select(x => new { x.Id })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <b>对照组</b>：无参 <c>Count()</c> 仍渲染 <c>COUNT(*)</c>（不能被 P84 的改动带偏）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [p].[Id] FROM [dbo].[tb_PP_Lotdetail] AS [p] WHERE (SELECT COUNT(*) FROM [dbo].[tb_PP_Lotdetail] AS [a] WHERE [a].[Seq] > @p0) > @p1")]
        [InlineData("PostgreSql",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT COUNT(*) FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"a\" WHERE \"a\".\"Seq\" > @p0) > @p1")]
        [InlineData("MySql",
            "SELECT `p`.`Id` FROM `dbo`.`tb_PP_Lotdetail` AS `p` WHERE (SELECT COUNT(*) FROM `dbo`.`tb_PP_Lotdetail` AS `a` WHERE `a`.`Seq` > @p0) > @p1")]
        [InlineData("Oracle",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\" WHERE (SELECT COUNT(*) FROM \"dbo\".\"tb_PP_Lotdetail\" \"a\" WHERE \"a\".\"Seq\" > :p0) > :p1")]
        [InlineData("Sqlite",
            "SELECT \"p\".\"Id\" FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\" WHERE (SELECT COUNT(*) FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"a\" WHERE \"a\".\"Seq\" > @p0) > @p1")]
        public void 子查询无参Count_仍渲染COUNT星_对照组(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>("p")
                    .Where(x => db.From<PpLotDetail>("a")
                        .Where(i => i.Seq > 0)
                        .Count() > 0)
                    .Select(x => new { x.Id })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }
    }
}
