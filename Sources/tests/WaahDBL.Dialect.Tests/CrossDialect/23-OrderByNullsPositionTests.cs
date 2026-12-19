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
    /// <c>ORDER BY … NULLS FIRST|LAST</c> 的跨方言对照（W32 / Q32）。
    /// <para>
    /// ★ V36 定版形态：排序一律写成 <c>OrderBy&lt;表实体&gt;(t =&gt; new object[]{ t.Col.Asc(…) })</c>，
    /// 方向与排位都来自元素上的标记；下面每条都同时验证"五方言逐字节对齐"。
    /// </para>
    /// <para>
    /// 五家都能表达「NULL 排最前 / 最后」，差别只在<b>怎么写</b>，所以这里不新增能力位
    /// （那道「能力表字段总数必须是 25」的闸门保持不动），由各 renderer 选定写法：
    /// </para>
    /// <list type="bullet">
    /// <item><b>原生</b>：PostgreSql / Oracle / Sqlite —— <c>&lt;expr&gt; [DESC] NULLS FIRST|LAST</c></item>
    /// <item><b>精确改写</b>：SqlServer / MySql ——
    /// <c>CASE WHEN &lt;expr&gt; IS NULL THEN n ELSE m END, &lt;expr&gt; [DESC]</c>
    /// （归位键恒升序，NULL 行整块落到最前或最后；非 NULL 行内部仍由后一个键同方向决定）</item>
    /// </list>
    /// </summary>
    public class OrderByNullsPositionTests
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

        // ★ V46：返回类型放宽到 ITerminal（链可收在 IFrom 或 IProjection，两者都是 ITerminal）。
        private static string Render(string dialectName, Func<IFrom<TinyProbe>, ITerminal<TinyProbe>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<TinyProbe>("t")).ToRendered().Sql;
            }
        }

        [Theory]
        // 差异点：原生 NULLS FIRST vs CASE 改写
        [InlineData("SqlServer", "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t] ORDER BY CASE WHEN [t].[lot_no] IS NULL THEN 0 ELSE 1 END, [t].[lot_no]")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"lot_no\" NULLS FIRST")]
        [InlineData("MySql", "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY CASE WHEN `t`.`lot_no` IS NULL THEN 0 ELSE 1 END, `t`.`lot_no`")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"t\".\"lot_no\" NULLS FIRST")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"lot_no\" NULLS FIRST")]
        public void NULL排位_升序且NULL排最前_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.LotNo.Asc(NullPosition.First) }));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // 差异点：同上一例，但方向反过来 —— 归位键取 1/0、原键 DESC。
        [InlineData("SqlServer", "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t] ORDER BY CASE WHEN [t].[lot_no] IS NULL THEN 1 ELSE 0 END, [t].[lot_no] DESC")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"lot_no\" DESC NULLS LAST")]
        [InlineData("MySql", "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY CASE WHEN `t`.`lot_no` IS NULL THEN 1 ELSE 0 END, `t`.`lot_no` DESC")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"t\".\"lot_no\" DESC NULLS LAST")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"lot_no\" DESC NULLS LAST")]
        public void NULL排位_降序且NULL排最后_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.LotNo.Desc(NullPosition.Last) }));

            Assert.Equal(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "CASE WHEN [t].[lot_no] IS NULL THEN 1 ELSE 0 END, [t].[lot_no] DESC")]
        [InlineData("PostgreSql", "\"t\".\"lot_no\" DESC NULLS LAST")]
        [InlineData("MySql", "CASE WHEN `t`.`lot_no` IS NULL THEN 1 ELSE 0 END, `t`.`lot_no` DESC")]
        [InlineData("Oracle", "\"t\".\"lot_no\" DESC NULLS LAST")]
        [InlineData("Sqlite", "\"t\".\"lot_no\" DESC NULLS LAST")]
        public void 窗口排序_降序且NULL排最后_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = new WaahDBLContext(MakeOptions(dialectName)))
            {
                string sql = db.From<TinyProbe>("t")
                    .Select(t => new { Rn = Sql.Window.RowNumber(null, t.LotNo.Desc(NullPosition.Last)) })
                    .ToRendered().Sql;

                Assert.Contains("OVER (ORDER BY " + expected + ")", sql);
            }
        }

        [Theory]
        // ★ 零漂移：默认排位下，"写标记"与"不写标记"必须逐字节相同（等于本字段引入前的输出）。
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 默认排位_不输出任何NULLS子句_与引入前逐字节相同(string dialectName)
        {
            string plain = Render(dialectName, chain => chain.Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.LotNo }));
            string bareMarker = Render(dialectName, chain => chain.Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.LotNo.Asc() }));
            string explicitDefault = Render(dialectName, chain => chain.Select(x => x).OrderBy<TinyProbe>(t => new object[] { t.LotNo.Asc(NullPosition.Default) }));

            Assert.Equal(plain, bareMarker);
            Assert.Equal(plain, explicitDefault);

            // ★ D188 改判：`Default` 不再等于「什么都不输出」。
            //   它现在表示「按 C# 的 Comparer<T>.Default 语义」——把 NULL 当最小值。
            //   SQL Server / MySQL / SQLite 的默认本来就如此，SQL 逐字节不变；
            //   **PostgreSQL / Oracle 把 NULL 当最大值**，必须补 NULLS FIRST 才与 C# 一致，
            //   否则同一句 OrderBy 在五家给出不同行序、分页会漏行/重行。
            if (dialectName == "PostgreSql" || dialectName == "Oracle")
            {
                Assert.Contains("NULLS FIRST", plain);
            }
            else
            {
                Assert.DoesNotContain("NULLS", plain);
            }

            Assert.DoesNotContain("IS NULL", plain);
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 排序键形态_五方言一致构建期抛(string dialectName)
        {
            using (WaahDBLContext db = new WaahDBLContext(MakeOptions(dialectName)))
            {
                // 形态上通过编译（体是 object[] 类型的变量），但不是编译期数组字面量 ⇒ 构建期否决。
                // 五方言在这里必须完全一致：否决发生在翻译层，早于任何方言分支。
                // （原先的「方向矛盾」用例已随 OrderByDescending 退役而删除 —— 方向只剩标记一个来源。）
                object[] runtimeKeys = new object[] { "x" };

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<TinyProbe>("t").Select(x => x).OrderBy<TinyProbe>(t => runtimeKeys);
                });

                Assert.Equal("排序键形态", ex.Feature);
            }
        }

        private static WaahDBLOptions MakeOptions(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return options;
        }
    }
}
