using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// RIGHT / FULL JOIN 跨方言渲染（V22 P6 补覆盖）。
    /// <para>
    /// 动机：这两类 Join 在 P4 之前是<b>零覆盖</b>，而同期 Join 内层刚被改写
    /// （按类型查索引 → 按别名解析、恰好 2 参 → 任意 arity）、五家渲染器也各有一份
    /// <c>JoinKeyword</c> 分支。零覆盖意味着改了没人知道 —— 本组用例补上这张网。
    /// </para>
    /// <para>
    /// 结论分两半：
    /// <list type="bullet">
    /// <item><b>RIGHT JOIN</b>：五库语法齐备（MySQL 也有 <c>RIGHT [OUTER] JOIN</c>；
    ///   SQLite 自 3.39.0 起支持，本项目 SQLite 基线即该版本）→ 全断言；</item>
    /// <item><b>FULL JOIN</b>：SQL Server / PostgreSQL / Oracle / SQLite 齐备；
    ///   <b>MySQL 语法层面就没有</b> → 构建期否决（见文件末尾用例）。</item>
    /// </list>
    /// </para>
    /// </summary>
    public class JoinRenderingTests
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
                default: throw new System.ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        // ─────────────────────────── RIGHT JOIN：五库齐备 ───────────────────────────

        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[Id], [d].[qty] AS [Qty] FROM [dbo].[t_order] AS [o]"
            + " RIGHT JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " RIGHT JOIN \"dbo\".\"t_detail\" AS \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"")]
        [InlineData("MySql",
            "SELECT `o`.`Id`, `d`.`qty` AS `Qty` FROM `dbo`.`t_order` AS `o`"
            + " RIGHT JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id`")]
        [InlineData("Oracle",
            "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" \"o\""
            + " RIGHT JOIN \"dbo\".\"t_detail\" \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " RIGHT JOIN \"dbo\".\"t_detail\" AS \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"")]
        public void RightJoin_五方言对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .RightJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Select((o, d) => new { o.Id, d.Qty })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Fact]
        public void RightJoin右表不是From声明表_构建期抛()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // TinyProbe 未在 From 声明（声明的是 t_order + t_detail）。
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                            .RightJoin<DmlOrderProbe, TinyProbe>((o, t) => o.Id == t.Id)
                            .ToRendered();
                    });

                Assert.Contains("不在当前 From 声明", ex.Message);
            }
        }

        // ─────────────────────────── FULL JOIN：三家齐备 ───────────────────────────

        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[Id], [d].[qty] AS [Qty] FROM [dbo].[t_order] AS [o]"
            + " FULL JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " FULL JOIN \"dbo\".\"t_detail\" AS \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"")]
        [InlineData("Oracle",
            "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" \"o\""
            + " FULL JOIN \"dbo\".\"t_detail\" \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"")]
        public void FullJoin_三家对照(string dialectName, string expected)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .FullJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Select((o, d) => new { o.Id, d.Qty })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Fact]
        public void Inner与Full混链_SqlServer()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, TinyProbe>("o", "d", "t")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .FullJoin<DmlOrderProbe, TinyProbe>((o, t) => o.Id == t.Id)
                    .Select((o, d, t) => new { o.Id, d.Qty, t.LotNo })
                    .ToRendered().Sql;

                // JOIN 按调用顺序串接，关键字各按自己的类型渲染。
                Assert.Equal(
                    "SELECT [o].[Id], [d].[qty] AS [Qty], [t].[lot_no] AS [LotNo]"
                    + " FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " FULL JOIN [dbo].[tiny] AS [t] ON [o].[Id] = [t].[Id]",
                    sql);
            }
        }

        // ──────────────── FULL JOIN 的方言门禁（V22 §9.4 已拍板）────────────────
        //
        // 拍板结果（2026-09-19）：
        //   · MySQL：**语法层面就没有** FULL [OUTER] JOIN（只有 INNER / LEFT / RIGHT / CROSS）
        //     → 能力位 SupportsFullJoin = false，构建期否决；
        //   · SQLite：RIGHT / FULL JOIN 自 **3.39.0**（2022-06）起才支持，
        //     本项目既有特性注释散标 3.24 / 3.25 / 3.33 / 3.35，本项要求最高
        //     → 据此把 SQLite 基线定为 3.39.0，两位均放行。
        //
        // 为什么否决而不降级：FULL JOIN 的通用替身是「LEFT JOIN ∪ RIGHT JOIN 的 UNION」，
        // 但那要求写出反连接谓词（WHERE 右表.主键 IS NULL）—— 渲染层从 AST 推不出哪列是主键，
        // 硬猜出来的 SQL 会静默改变结果集，属主计划 §3.3 的"假装等价"范畴。
        //
        // 门禁有两个入口，都得拦：① 外层链经 MultiTableQueryBuilder.Join；
        // ② 内层（子查询 / WithApply 内层）经 SqlExpressionTranslator.HandleInnerJoin 直接造 JoinNode，
        // 不经过 ①。故五家渲染器的 GetJoinKeyword 各挂一道兜底，两处共用 JoinCapabilityGuard。

        [Fact]
        public void FullJoin在MySQL_构建期否决()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                            .FullJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                            .ToRendered();
                    });

                Assert.Contains("FULL JOIN", ex.Message);
            }
        }

        [Fact]
        public void FullJoin在SQLite_按3_39基线放行()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .FullJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Select((o, d) => new { o.Id, d.Qty })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" AS \"o\""
                    + " FULL JOIN \"dbo\".\"t_detail\" AS \"d\" ON \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void 渲染器兜底_绕过Api层直喂AST的FULLJOIN仍被拦()
        {
            // 模拟内层路径：SqlExpressionTranslator.HandleInnerJoin 直接 new JoinNode，
            // 不经过 MultiTableQueryBuilder.Join 的那道门禁。
            // 这里直接构造 AST 喂渲染器，证明渲染器侧的兜底**独立成立**——
            // 若哪天有人删掉 GetJoinKeyword 里的那行 guard，本用例会红。
            SelectNode node = new SelectNode();
            node.From = new FromNode("dbo", "t_order", "o");
            node.From.Joins.Add(new JoinNode(
                JoinType.Full,
                new FromNode("dbo", "t_detail", "d"),
                null));

            IQueryRenderer renderer = new MySqlDialect().CreateRenderer();

            WaahDBL.NotSupportedException ex =
                Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { renderer.Render(node, null); });

            Assert.Contains("FULL JOIN", ex.Message);
        }
    }
}
