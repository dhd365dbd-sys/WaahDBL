using System;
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
    /// V63：<c>Sql.StringAgg</c>（字符串聚合）跨方言验收。
    /// <para>
    /// <b>五家库的形态差到「函数名都不一样」</b>，是本库迄今差异最大的一条能力：
    /// <list type="bullet">
    /// <item><b>函数名三派</b>：SQL Server / PostgreSQL <c>STRING_AGG</c>、
    /// MySQL / SQLite <c>GROUP_CONCAT</c>、Oracle <c>LISTAGG</c>。</item>
    /// <item><b>排序段位置三派</b>：SQL Server / Oracle 的 <c>WITHIN GROUP (ORDER BY k)</c>（在参数表<b>之外</b>）、
    /// PostgreSQL 的「参数列表内、所有参数之后」（<c>STRING_AGG(x, s ORDER BY k)</c>）、
    /// MySQL 的「<c>SEPARATOR</c> 之前」（<c>GROUP_CONCAT(x ORDER BY k SEPARATOR s)</c>）。</item>
    /// <item><b>SQLite 不支持函数内 ORDER BY</b>（要 3.44.0+，本项目基线 3.39）⇒ 默认构建期抛，
    /// 详见 <see cref="Sqlite_带排序_构建期否决"/>。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ★ <b>分隔符必须显式给、且必须是编译期常量</b>：两条都不是洁癖 ——
    /// Oracle 的 <c>LISTAGG</c> 省略分隔符时默认 <c>NULL</c>（不是逗号），
    /// 而 MySQL 的 <c>SEPARATOR</c> 语法只吃字符串字面量。两个约束各自把一条「静默不同」
    /// 或「没法和运行期值共存」的路堵死，见 <see cref="分隔符守卫_运行期变量_构建期否决"/> 与
    /// <see cref="分隔符守卫_Null_构建期否决"/>。
    /// </para>
    /// <para>
    /// <b>金样来源</b>：全部由真渲染器探针 <c>.probe/probe_stringagg/</c> 产出后逐字抄录
    /// （含 E 组的反斜杠与 D 组的单引号，这两格手写必错）。
    /// </para>
    /// <para>
    /// ★ <b>本文件另有两格是「V63 落地时被真渲染器逮到的洞」的回归</b>：
    /// ① <see cref="分组投影_StringAgg 的值不是裸列_不再被误拦"/> ——
    /// <c>GroupKeyProjectionGuard</c> 原先不认识 <c>StringAggNode</c> 是聚合容器，
    /// 会把 <c>StringAgg(x.Barcode, ",")</c> 里的 <c>Barcode</c> 当成裸列而误拦；
    /// ② <see cref="跨表_参数位放Concat_双表链"/> —— <c>StringAgg</c> 的参数位可跨表。
    /// </para>
    /// </summary>
    public class StringAggRenderingTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                case "Sqlite": return new SqliteDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static string Render(string dialectName, bool allowDowngrade, Func<WaahDBLContext, string> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            options.AllowStringAggOrderByDowngrade = allowDowngrade;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db);
            }
        }

        // ═══════════ A 无排序：五家函数名三派 ═══════════

        /// <summary>
        /// 不带排序位时，差异<b>只剩函数名</b>（分隔符参数位置四家一致，MySQL 用 <c>SEPARATOR</c> 关键字）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], ',') AS [Names]"
            + " FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", STRING_AGG(\"o\".\"Barcode\", ',') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT `o`.`lot_no` AS `LotNo`, GROUP_CONCAT(`o`.`Barcode` SEPARATOR ',') AS `Names`"
            + " FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", LISTAGG(\"o\".\"Barcode\", ',') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", GROUP_CONCAT(\"o\".\"Barcode\", ',') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        public void 无排序_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, false, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, ",") })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ B 带排序：排序段位置三派 ═══════════

        /// <summary>
        /// 带排序位时，差异<b>集中在排序段的位置</b>：SQL Server / Oracle 把 <c>ORDER BY</c> 抬到
        /// <c>WITHIN GROUP (…)</c> 里（参数表<b>之外</b>）；PostgreSQL 把它塞进参数列表<b>内</b>、
        /// 所有参数<b>之后</b>；MySQL 把它放在 <c>SEPARATOR</c> <b>之前</b>。
        /// <para>
        /// 三家位置各不相同，谁也没法靠「照抄另一家」蒙对 —— 这是本组用例存在的唯一理由。
        /// SQLite 在此格被构建期否决，见下一格。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], '|')"
            + " WITHIN GROUP (ORDER BY [o].[Seq]) AS [Names]"
            + " FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", STRING_AGG(\"o\".\"Barcode\", '|' ORDER BY \"o\".\"Seq\") AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT `o`.`lot_no` AS `LotNo`, GROUP_CONCAT(`o`.`Barcode` ORDER BY `o`.`Seq` SEPARATOR '|') AS `Names`"
            + " FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", LISTAGG(\"o\".\"Barcode\", '|')"
            + " WITHIN GROUP (ORDER BY \"o\".\"Seq\") AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\"")]
        public void 带排序_排序段位置三派_四方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, false, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "|", new object[] { x.Seq }) })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// <b>SQLite 带排序 = 构建期否决</b>（铁律：不静默降级）。
        /// <para>
        /// 根因是<b>版本闸门</b>：SQLite 的 <c>group_concat</c> 要 <b>3.44.0+</b> 才接受函数内
        /// <c>ORDER BY</c>，本项目基线取 3.39（本机 Microsoft.Data.Sqlite 3.41.2 真库实测报
        /// <c>near "ORDER": syntax error</c>）⇒ 渲染出来就是一条目标库<b>解析不了</b>的 SQL。
        /// </para>
        /// <para>
        /// ★ <b>为什么不用「子查询先 ORDER BY 再聚合」兜底</b>：SQLite 官方<b>不作顺序保证</b>，
        /// 那种写法是「假装等价」—— 它只是让 SQL 能跑，结果对不对全看运气。宁可否决。
        /// </para>
        /// <para>
        /// ★ 否决文案必须带<b>两条出路</b>（去掉排序位 / 打开降级选项），
        /// 且第二条必须点名选项名，否则用户无从下手。
        /// </para>
        /// </summary>
        [Fact]
        public void Sqlite_带排序_构建期否决()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render("Sqlite", false, db => db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "|", new object[] { x.Seq }) })
                    .ToRendered().Sql);
            });

            Assert.Contains("3.44.0", ex.Message);
            Assert.Contains("不静默降级", ex.Message);
            Assert.Contains("AllowStringAggOrderByDowngrade", ex.Message);
            Assert.Contains("GROUP_CONCAT", ex.Message);
        }

        // ═══════════ B2 / B3 降级选项：只影响 SQLite，且是「非等价替换」 ═══════════

        /// <summary>
        /// 选项打开后，SQLite 渲染成<b>不带排序段</b>的 <c>GROUP_CONCAT(值, 分隔符)</c>
        /// —— 排序段被<b>整个丢弃</b>。这是明说的「非等价替换」：拼接顺序由库自定。
        /// </summary>
        [Fact]
        public void Sqlite_带排序_选项打开后降级为无排序()
        {
            string sql = Render("Sqlite", true, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "|", new object[] { x.Seq }) })
                .ToRendered().Sql);

            Assert.Equal(
                "SELECT \"o\".\"lot_no\" AS \"LotNo\", GROUP_CONCAT(\"o\".\"Barcode\", '|') AS \"Names\""
                + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"",
                sql);
        }

        /// <summary>
        /// <b>选项必须只对能力位为假的那一家生效</b>：其余四家打开了也照样带排序段
        /// —— 否则这个「降级开关」就成了「能力开关」，与「能力位是唯一依据」的铁律相悖。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], '|')"
            + " WITHIN GROUP (ORDER BY [o].[Seq]) AS [Names]"
            + " FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", STRING_AGG(\"o\".\"Barcode\", '|' ORDER BY \"o\".\"Seq\") AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT `o`.`lot_no` AS `LotNo`, GROUP_CONCAT(`o`.`Barcode` ORDER BY `o`.`Seq` SEPARATOR '|') AS `Names`"
            + " FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", LISTAGG(\"o\".\"Barcode\", '|')"
            + " WITHIN GROUP (ORDER BY \"o\".\"Seq\") AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\"")]
        public void 选项打开_对支持排序的四家零影响(string dialectName, string expected)
        {
            string sql = Render(dialectName, true, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "|", new object[] { x.Seq }) })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// <b>防漂移</b>：门禁判定必须逐字等于 <c>!SupportsStringAggOrderBy</c>。
        /// 能力表改了而渲染器的门禁没跟上（或门禁擅自偏离能力表），本用例立刻红 ——
        /// 与 <c>20-ApplyCapabilityGateTests</c> 的同类用例同一目的：让「能力位是唯一依据」可执行。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 防漂移_门禁判定等于能力位取反(string dialectName)
        {
            IDialect dialect = CreateDialect(dialectName);
            bool shouldThrow = !dialect.Capabilities.SupportsStringAggOrderBy;

            bool threw = false;
            try
            {
                Render(dialectName, false, db => db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "|", new object[] { x.Seq }) })
                    .ToRendered().Sql);
            }
            catch (NotSupportedException)
            {
                threw = true;
            }

            Assert.Equal(shouldThrow, threw);
        }

        // ═══════════ C 多排序键 + Desc + NULL 排位 ═══════════

        /// <summary>
        /// 排序位复用<b>既有</b>的 <c>OrderByItem</c> 与 <c>OrderByNullsWriter</c> ⇒
        /// 排位规则与查询级 <c>OrderBy</c> 逐字一致：PG / Oracle 走原生 <c>NULLS LAST</c>，
        /// SQL Server / MySQL 用 <c>CASE WHEN 列 IS NULL THEN 1 ELSE 0 END</c> 前置改写。
        /// <para>
        /// ★ 这一格是「排序位形态复用」这条设计决策的<b>唯一证据</b>：如果排序位另起一套实现，
        /// 排位段极可能只支持原生而忘了 SQL Server / MySQL 的改写。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], ',')"
            + " WITHIN GROUP (ORDER BY CASE WHEN [o].[Seq] IS NULL THEN 1 ELSE 0 END, [o].[Seq] DESC, [o].[Barcode]) AS [Names]"
            + " FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\","
            + " STRING_AGG(\"o\".\"Barcode\", ',' ORDER BY \"o\".\"Seq\" DESC NULLS LAST, \"o\".\"Barcode\" NULLS FIRST) AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT `o`.`lot_no` AS `LotNo`,"
            + " GROUP_CONCAT(`o`.`Barcode` ORDER BY CASE WHEN `o`.`Seq` IS NULL THEN 1 ELSE 0 END, `o`.`Seq` DESC, `o`.`Barcode` SEPARATOR ',') AS `Names`"
            + " FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\","
            + " LISTAGG(\"o\".\"Barcode\", ',') WITHIN GROUP (ORDER BY \"o\".\"Seq\" DESC NULLS LAST, \"o\".\"Barcode\" NULLS FIRST) AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\"")]
        public void 多排序键加Desc加空值排位_四方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, false, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new
                {
                    x.LotNo,
                    Names = Sql.StringAgg(x.Barcode, ",", new object[]
                    {
                        x.Seq.Desc(NullPosition.Last),
                        x.Barcode
                    })
                })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ D 分隔符转义：单引号五家必转 ═══════════

        /// <summary>
        /// 分隔符是<b>走字面量内联</b>的（不是参数），所以转义责任在渲染器身上：
        /// 五家都把 <c>'</c> 双写成 <c>''</c>。共用实现是 <c>src/Shared/SqlStringLiteral.cs</c>。
        /// <para>
        /// ★ 内联而非参数化，是<b>MySQL 逼的</b>：<c>SEPARATOR</c> 的语法位置只接受字符串字面量，
        /// 参数占位符在那里是语法错误 ⇒ 五家统一内联，免得「同一 API 在 MySQL 上要另走一条路」。
        /// 代价是必须自己保证转义正确 —— 这一格就是那个保证的回归。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], 'a''b') AS [Names]"
            + " FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", STRING_AGG(\"o\".\"Barcode\", 'a''b') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT `o`.`lot_no` AS `LotNo`, GROUP_CONCAT(`o`.`Barcode` SEPARATOR 'a''b') AS `Names`"
            + " FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", LISTAGG(\"o\".\"Barcode\", 'a''b') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", GROUP_CONCAT(\"o\".\"Barcode\", 'a''b') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        public void 分隔符含单引号_五方言都双写(string dialectName, string expected)
        {
            string sql = Render(dialectName, false, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "a'b") })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ E 分隔符转义：反斜杠只有 MySQL 要双写 ═══════════

        /// <summary>
        /// ★ <b>反斜杠是五家里唯一「转义规则不一致」的字符</b>：
        /// MySQL 默认把 <c>\</c> 当字符串转义引导符（<c>NO_BACKSLASH_ESCAPES</c> 未开时），
        /// 所以字面量里的 <c>\</c> 必须写成 <c>\\</c>；其余四家不转义。
        /// <para>
        /// <b>为什么这一格不能省</b>：分隔符写 <c>"\\"</c>（一个反斜杠）在工厂场景里并不罕见
        /// （路径式分隔、转义过的标签）。若漏了 MySQL 的双写，生成的 SQL <b>照样能跑</b>，
        /// 只是拼出来的分隔符<b>静默少了一半</b> —— 属于最难发现的一类错。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], '\\') AS [Names]"
            + " FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", STRING_AGG(\"o\".\"Barcode\", '\\') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT `o`.`lot_no` AS `LotNo`, GROUP_CONCAT(`o`.`Barcode` SEPARATOR '\\\\') AS `Names`"
            + " FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", LISTAGG(\"o\".\"Barcode\", '\\') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" \"o\" GROUP BY \"o\".\"lot_no\"")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"lot_no\" AS \"LotNo\", GROUP_CONCAT(\"o\".\"Barcode\", '\\') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"")]
        public void 分隔符含反斜杠_只有MySQL双写(string dialectName, string expected)
        {
            string sql = Render(dialectName, false, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "\\") })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ F 参数位可跨表（多表链） ═══════════

        /// <summary>
        /// <c>StringAgg</c> 的<b>参数位与普通聚合参数位完全等价</b>：可以放标量函数、可以跨表取列。
        /// <para>
        /// ★ 跨表拼接必须写 <c>Sql.Func.Concat</c>，<b>不能写 <c>a.Barcode + b.LotNo</c></b> ——
        /// 后者是 V62 盘出的头号陷阱：字符串 <c>+</c> 在表达式树里 NodeType 是 <c>Add</c>，
        /// 翻译器直译成 SQL 的 <c>+</c>，而 MySQL / SQLite 上 <c>+</c> 是<b>数值加法</b>
        /// （字符串静默算成 0）。本库把 <c>+</c> 留给数值，字符串拼接归 <c>Concat</c>。
        /// </para>
        /// <para>
        /// 另：SQLite 的 <c>Concat</c> 走 <c>||</c> 并自带一层括号
        /// （<c>GROUP_CONCAT(("a"."Barcode" || "b"."lot_no"), ',')</c>）—— 这是 <c>||</c> 的优先级要求，
        /// 不是笔误。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [a].[lot_no] AS [LotNo], STRING_AGG(CONCAT([a].[Barcode], [b].[lot_no]), ',') AS [Names]"
            + " FROM [dbo].[tb_PP_Lotdetail] AS [a] INNER JOIN [dbo].[tb_PP_Lotdetail] AS [b]"
            + " ON [a].[Seq] = [b].[Seq] GROUP BY [a].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"a\".\"lot_no\" AS \"LotNo\", STRING_AGG(CONCAT(\"a\".\"Barcode\", \"b\".\"lot_no\"), ',') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"a\" INNER JOIN \"dbo\".\"tb_PP_Lotdetail\" AS \"b\""
            + " ON \"a\".\"Seq\" = \"b\".\"Seq\" GROUP BY \"a\".\"lot_no\"")]
        [InlineData("MySql",
            "SELECT `a`.`lot_no` AS `LotNo`, GROUP_CONCAT(CONCAT_WS('', `a`.`Barcode`, `b`.`lot_no`) SEPARATOR ',') AS `Names`"
            + " FROM `dbo`.`tb_PP_Lotdetail` AS `a` INNER JOIN `dbo`.`tb_PP_Lotdetail` AS `b`"
            + " ON `a`.`Seq` = `b`.`Seq` GROUP BY `a`.`lot_no`")]
        [InlineData("Oracle",
            "SELECT \"a\".\"lot_no\" AS \"LotNo\", LISTAGG(CONCAT(\"a\".\"Barcode\", \"b\".\"lot_no\"), ',') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" \"a\" INNER JOIN \"dbo\".\"tb_PP_Lotdetail\" \"b\""
            + " ON \"a\".\"Seq\" = \"b\".\"Seq\" GROUP BY \"a\".\"lot_no\"")]
        [InlineData("Sqlite",
            "SELECT \"a\".\"lot_no\" AS \"LotNo\", GROUP_CONCAT((IFNULL(\"a\".\"Barcode\", '') || IFNULL(\"b\".\"lot_no\", '')), ',') AS \"Names\""
            + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"a\" INNER JOIN \"dbo\".\"tb_PP_Lotdetail\" AS \"b\""
            + " ON \"a\".\"Seq\" = \"b\".\"Seq\" GROUP BY \"a\".\"lot_no\"")]
        public void 跨表_参数位放Concat_双表链(string dialectName, string expected)
        {
            string sql = Render(dialectName, false, db => db.From<PpLotDetail, PpLotDetail>("a", "b")
                .InnerJoin<PpLotDetail, PpLotDetail>((a, b) => a.Seq == b.Seq)
                .GroupBy((a, b) => new object[] { a.LotNo })
                .Select((a, b) => new
                {
                    a.LotNo,
                    Names = Sql.StringAgg(Sql.Func.Concat(a.Barcode, b.LotNo), ",")
                })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ G 回归：分组投影守卫必须认识 StringAggNode ═══════════

        /// <summary>
        /// ★ <b>V63 落地时被真渲染器逮到的洞</b>：<c>GroupKeyProjectionGuard</c> 的
        /// 「GROUP BY 之后投影里只能出现分组键或聚合值」判定，靠
        /// <c>OrderKeyProjectionGuard.IsAggregateCall</c> 的白名单识别聚合容器；
        /// 该白名单原先只有 <c>Count/Sum/Avg/Min/Max</c> 一族<b>没有 <c>StringAgg</c></b> ⇒
        /// <c>StringAgg(x.Barcode, ",")</c> 里的 <c>Barcode</c> 被当成<b>裸列</b>，几乎全部
        /// 带 <c>GroupBy</c> 的 StringAgg 查询被误拦。
        /// <para>
        /// 症状极具误导性：报的是「列不在 GROUP BY 里」，与真正的原因（门禁不认识新节点）
        /// 毫无字面关联 —— 这正是「白名单式判据」的固有风险。
        /// </para>
        /// <para>
        /// 本条断言的是<b>投影里的 StringAgg 参数位放非分组键列不被拦</b>：
        /// <c>LotNo</c> 是分组键，<c>Barcode</c> 不是，但它在聚合里 ⇒ 合法。
        /// 同时它顺带钉住了「<c>StringAgg</c> 内的列不需要在分组键内」这条语义。
        /// </para>
        /// </summary>
        [Fact]
        public void 分组投影_StringAgg的参数不是分组键列_不被误拦()
        {
            string sql = Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, ",") })
                .ToRendered().Sql);

            Assert.Contains("STRING_AGG", sql);
        }

        /// <summary>
        /// 上一条的<b>反面</b>：真正裸奔的列（既不在分组键、也不在任何聚合里）仍然必须被拦。
        /// <para>
        /// 没有这一格，把 <c>GroupKeyProjectionGuard</c> 整个删掉也能让上一条通过 ——
        /// 「补白名单」与「拆门禁」在单条用例上不可区分。两格合起来才叫回归。
        /// </para>
        /// </summary>
        [Fact]
        public void 分组投影_真裸列仍被拦()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { x.LotNo, x.Seq })
                    .ToRendered().Sql);
            });

            Assert.Contains("GROUP BY", ex.Message);
            Assert.Contains("Seq", ex.Message);
        }

        /// <summary>
        /// 排序键里的列<b>也不需要</b>出现在分组键内：<c>WITHIN GROUP (ORDER BY k)</c> 的 <c>k</c>
        /// 是聚合的实参一部分，与「排序键 ∈ 投影」是两回事（后者是 <c>OrderKeyProjectionGuard</c>，
        /// 只管查询级 <c>OrderBy</c>）。
        /// </summary>
        [Fact]
        public void 分组投影_排序键里的列不是分组键_不被误拦()
        {
            string sql = Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "|", new object[] { x.Seq }) })
                .ToRendered().Sql);

            Assert.Contains("WITHIN GROUP (ORDER BY [o].[Seq])", sql);
        }

        // ═══════════ H 守卫：分隔符必须是编译期常量、且不能为 null ═══════════

        /// <summary>
        /// 分隔符写成<b>运行期变量</b> ⇒ 构建期抛（表达式树里它是闭包成员访问，不是 <c>ConstantExpression</c>）。
        /// <para>
        /// 根因是 MySQL 的 <c>SEPARATOR</c> <b>语法位置只吃字符串字面量</b>，参数占位符在那里编不过 ⇒
        /// 本库统一把分隔符内联为字面量。一旦允许运行期值，MySQL 上就无路可走。
        /// </para>
        /// <para>
        /// 文案必须给<b>出路</b>：写成字面量（<c>const</c> 局部变量也算编译期常量），
        /// 或按分支各构造一条链。
        /// </para>
        /// </summary>
        [Fact]
        public void 分隔符守卫_运行期变量_构建期否决()
        {
            // 刻意留一个「看起来像常量」的局部变量：它要么进闭包、要么被编译器折叠成常量，
            // 两种走法都必须落到同一条判定上 —— 这里用非 const 局部变量钉住「闭包」那条。
            string runningSeparator = ",";

            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { Names = Sql.StringAgg(x.Barcode, runningSeparator) })
                    .ToRendered().Sql);
            });

            Assert.Contains("编译期字符串常量", ex.Message);
            Assert.Contains("SEPARATOR", ex.Message);
        }

        /// <summary>
        /// 分隔符为 <c>null</c> ⇒ 构建期抛。<b>不是洁癖，是防静默不同</b>：
        /// Oracle 的 <c>LISTAGG(expr)</c> 省略分隔符时默认 <c>NULL</c>（不是逗号），
        /// 而 SQL Server / MySQL 的默认值是逗号（SQL Server 的 <c>STRING_AGG</c> 甚至<b>必须</b>给分隔符）。
        /// 允许 <c>null</c> 就等于让同一份链在五家上产出不同结果。
        /// </summary>
        [Fact]
        public void 分隔符守卫_Null_构建期否决()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { Names = Sql.StringAgg(x.Barcode, null) })
                    .ToRendered().Sql);
            });

            Assert.Contains("LISTAGG", ex.Message);
            Assert.Contains("分隔符", ex.Message);
        }

        /// <summary>
        /// ★ <b>守卫的次序也是被断言的</b>：同时踩「分隔符不是常量」与「排序键不是数组字面量」
        /// 两个坑时，报出来的必须是<b>分隔符</b>那条 —— 对应 <c>BuildStringAgg</c> 里
        /// 「先分隔符、再排序键、最后求值参数位」的固定次序。
        /// <para>
        /// <b>为什么次序要钉住</b>：分隔符是<b>全库唯一</b>「必须内联成字面量」的入参
        /// （MySQL 逼的），它的守卫必须先于一切「会去碰 SQL 文本/参数」的步骤；
        /// 一旦有人把参数位求值提到前面，用户会先撞到 <c>.NET</c> 内部异常
        /// （<c>variable 'x' … referenced from scope ''</c>），既看不懂也找不到出路 ——
        /// 与 V62 盘出的 <c>o.Status.Length</c> 那个「内部异常 + 无出路」是同一类体验问题。
        /// </para>
        /// </summary>
        [Fact]
        public void 守卫次序_分隔符先于排序键()
        {
            string runningSeparator = ",";

            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { Names = Sql.StringAgg(x.Barcode, runningSeparator, x.Seq) })
                    .ToRendered().Sql);
            });

            Assert.Contains("编译期字符串常量", ex.Message);
        }

        // ═══════════ I 守卫：聚合位置（WHERE / 聚合套聚合 / 排序键形态） ═══════════

        /// <summary>
        /// <c>StringAgg</c> 出现在 <c>WHERE</c> 里 ⇒ 构建期抛，且文案必须点名是哪个 API
        /// （<c>EnsureAggregateAllowed</c> 的 <c>apiList</c> 参数化就是为了这一格：
        /// 报「Sql.Count/Sum/Avg/Min/Max」而不报 <c>Sql.StringAgg</c>，用户会以为写错了地方）。
        /// </summary>
        [Fact]
        public void 位置守卫_WHERE里用StringAgg_构建期否决()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                    .Where(x => Sql.StringAgg(x.Barcode, ",") == "x")
                    .Select(x => x)
                    .ToRendered().Sql);
            });

            Assert.Contains("Sql.StringAgg", ex.Message);
            Assert.Contains("WHERE", ex.Message);
        }

        /// <summary>
        /// <c>StringAgg</c> 套在别的聚合上（或别的聚合套在它上面）⇒ 构建期抛，
        /// 判据是共享的 <c>_aggregateDepth</c> 计数（与 <c>Sum(Count(x))</c> 同一条门）。
        /// </summary>
        [Fact]
        public void 位置守卫_聚合套StringAgg_构建期否决()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { Names = Sql.StringAgg(Sql.Sum(x.Qty), ",") })
                    .ToRendered().Sql);
            });

            Assert.Contains("聚合套聚合", ex.Message);
        }

        /// <summary>
        /// 排序位必须写成<b>编译期数组字面量</b>（与查询级 <c>OrderBy</c> 同形）。
        /// 直接把单列传进 <c>object</c> 槽 ⇒ 构建期抛，且文案给出正确写法
        /// （复用 <c>TranslateOrderKeyArray</c>，故与 <c>OrderBy</c> 的文案同骨架）。
        /// </summary>
        [Fact]
        public void 位置守卫_排序键不是数组字面量_构建期否决()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render("SqlServer", false, db => db.From<PpLotDetail>("o")
                    .GroupBy(x => new object[] { x.LotNo })
                    .Select(x => new { Names = Sql.StringAgg(x.Barcode, ",", x.Seq) })
                    .ToRendered().Sql);
            });

            Assert.Contains("new object[]", ex.Message);
            Assert.Contains("Sql.StringAgg", ex.Message);
        }

        /// <summary>
        /// ★ <b>能力位是「能不能」、渲染器是「怎么写」</b>：SQLite 的否决<b>不出现在 SQL 文本里</b>，
        /// 而是在 <c>ToRendered()</c> 那一刻抛 —— 故不带排序时 SQLite 照常渲染。
        /// 这一格钉住「不支持的是排序位，不是整个 StringAgg」这条边界，
        /// 免得将来有人把 SQLite 的 <c>SupportsStringAggOrderBy = false</c> 误读成
        /// 「SQLite 不支持 StringAgg」而把整个能力位关掉。
        /// </summary>
        [Fact]
        public void Sqlite_不带排序_照常渲染()
        {
            string sql = Render("Sqlite", false, db => db.From<PpLotDetail>("o")
                .GroupBy(x => new object[] { x.LotNo })
                .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, ",") })
                .ToRendered().Sql);

            Assert.Equal(
                "SELECT \"o\".\"lot_no\" AS \"LotNo\", GROUP_CONCAT(\"o\".\"Barcode\", ',') AS \"Names\""
                + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"o\" GROUP BY \"o\".\"lot_no\"",
                sql);
        }
    }
}
