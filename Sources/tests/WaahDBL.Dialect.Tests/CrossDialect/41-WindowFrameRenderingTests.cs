using System;
using WaahDBL;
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
    /// <b>window frame 类型（ROWS / RANGE / GROUPS）的跨方言渲染与门禁</b>。
    /// <para>
    /// 三种帧<b>不是</b>同一件事的不同写法，差别只在"有并列值时"显形 ——
    /// 数据 <c>10, 20, 20, 30</c> 按值排序：
    /// <c>ROWS UNBOUNDED PRECEDING … CURRENT ROW</c> = 10/30/50/80，
    /// <c>RANGE</c> 同款 = 10/<b>50</b>/<b>50</b>/80（并列值整组进帧），
    /// <c>GROUPS 1 PRECEDING</c> = 10/50/50/<b>70</b>（按并列组，不是按行）。
    /// 因此框架<b>绝不降级</b>：方言不支持就在构建期抛。
    /// </para>
    /// <para>
    /// 支持矩阵（五真库实测 + 官方文档，见 <c>DialectCapabilities</c> 的两个能力位）：
    /// <list type="table">
    /// <listheader><term>形态</term><description>不支持的方言</description></listheader>
    /// <item><term>ROWS（含偏移）</term><description>无</description></item>
    /// <item><term>RANGE + UNBOUNDED/CURRENT ROW</term><description>无</description></item>
    /// <item><term>RANGE + 偏移</term><description>SQL Server</description></item>
    /// <item><term>GROUPS</term><description>SQL Server、MySQL</description></item>
    /// </list>
    /// 另外 <c>RANGE</c> <b>必须带 ORDER BY</b>（五家一致，属语法要求而非方言差异）。
    /// </para>
    /// </summary>
    public class WindowFrameRenderingTests
    {
        private const string Alias = "\"F\"";

        private static IDialect DialectByName(string name)
        {
            switch (name)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                case "Sqlite": return new SqliteDialect();
                default: throw new ArgumentException("未知方言：" + name, "name");
            }
        }

        private static string Render(string dialectName, Func<WaahDBLContext, string> body)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = DialectByName(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return body(db);
            }
        }

        // ───────────────────── ROWS：五家全支持 ─────────────────────

        /// <summary>
        /// <b><c>ROWS BETWEEN 1 PRECEDING AND CURRENT ROW</c>（逐字金样）</b>。
        /// <para>
        /// 这是唯一<b>五家全支持</b>的帧（含偏移），也是既有用例一直在用的形态；
        /// 这里保留金样是为了给 RANGE/GROUPS 当"参照系"—— 三种帧的 SQL 只差关键字，
        /// 一旦关键字写错，三条金样会同时体现出来。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT SUM([s].[amount]) OVER (ORDER BY [s].[created_at] ROWS BETWEEN 1 PRECEDING AND CURRENT ROW)"
            + " AS [F] FROM [dbo].[t_sale] AS [s]")]
        [InlineData("PostgreSql",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\" ROWS BETWEEN 1 PRECEDING AND CURRENT ROW)"
            + " AS \"F\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        [InlineData("MySql",
            "SELECT SUM(`s`.`amount`) OVER (ORDER BY `s`.`created_at` ROWS BETWEEN 1 PRECEDING AND CURRENT ROW)"
            + " AS `F` FROM `dbo`.`t_sale` AS `s`")]
        [InlineData("Oracle",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\" ROWS BETWEEN 1 PRECEDING AND CURRENT ROW)"
            + " AS \"F\" FROM \"dbo\".\"t_sale\" \"s\"")]
        [InlineData("Sqlite",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\" ROWS BETWEEN 1 PRECEDING AND CURRENT ROW)"
            + " AS \"F\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        public void ROWS帧_五方言逐字金样(string dialectName, string expected)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Preceding(1).To(Sql.Frame.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// <b>单边界形态</b>：<c>RANGE UNBOUNDED PRECEDING</c>（省略 <c>BETWEEN … AND CURRENT ROW</c>）。
        /// <para>
        /// 五家都接受这种简写，语义等价于 <c>BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW</c>。
        /// 断言用 <c>Contains</c> 而不是整句金样：这里要钉的是<b>帧关键字与单边界形态</b>，
        /// 整句已在别的用例里钉过，重复钉只会让失败信息更难读。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "RANGE UNBOUNDED PRECEDING)")]
        [InlineData("PostgreSql", "RANGE UNBOUNDED PRECEDING)")]
        [InlineData("MySql", "RANGE UNBOUNDED PRECEDING)")]
        [InlineData("Oracle", "RANGE UNBOUNDED PRECEDING)")]
        [InlineData("Sqlite", "RANGE UNBOUNDED PRECEDING)")]
        public void RANGE单边界形态_五方言都接受(string dialectName, string expectedFragment)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt, Sql.Frame.Range.UnboundedPreceding)
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains(expectedFragment, sql);
        }

        // ───────────────────── RANGE：无偏移五家全支持 ─────────────────────

        /// <summary>
        /// <b><c>RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW</c>（逐字金样，五家）</b>。
        /// <para>
        /// 这条是 SQL 里<b>带 ORDER BY 时的默认帧</b>，也是"按值累计"的标准写法：
        /// 与 ROWS 的差别只在并列值 —— 并列行会拿到同一个累计值（10/50/50/80 vs 10/30/50/80）。
        /// 五家全部支持，所以它是 RANGE 里唯一"可以放心写"的形态。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT SUM([s].[amount]) OVER (ORDER BY [s].[created_at]"
            + " RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS [F] FROM [dbo].[t_sale] AS [s]")]
        [InlineData("PostgreSql",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        [InlineData("MySql",
            "SELECT SUM(`s`.`amount`) OVER (ORDER BY `s`.`created_at`"
            + " RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS `F` FROM `dbo`.`t_sale` AS `s`")]
        [InlineData("Oracle",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" \"s\"")]
        [InlineData("Sqlite",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        public void RANGE无偏移_五方言逐字金样(string dialectName, string expected)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            Assert.Equal(expected, sql);
        }

        // ───────────────────── RANGE + 偏移：SQL Server 不支持 ─────────────────────

        /// <summary>
        /// <b><c>RANGE BETWEEN 1 PRECEDING AND CURRENT ROW</c>（四家金样）</b>：
        /// 按"值域"取窗口，常用于「最近 1 个单位内的记录之和」。
        /// <para>
        /// 与 <c>ROWS 1 PRECEDING</c> 的区别在有并列值时最明显：并列的两行会拿到同一段值域，
        /// 而 ROWS 只给前一行。SQL Server 不支持这种带偏移的 RANGE（见下一条用例），
        /// 所以这里只列四家。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " RANGE BETWEEN 1 PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        [InlineData("MySql",
            "SELECT SUM(`s`.`amount`) OVER (ORDER BY `s`.`created_at`"
            + " RANGE BETWEEN 1 PRECEDING AND CURRENT ROW) AS `F` FROM `dbo`.`t_sale` AS `s`")]
        [InlineData("Oracle",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " RANGE BETWEEN 1 PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" \"s\"")]
        [InlineData("Sqlite",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " RANGE BETWEEN 1 PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        public void RANGE带偏移_四家逐字金样(string dialectName, string expected)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Range.Preceding(1).To(Sql.Frame.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// <b>SQL Server：带偏移的 RANGE 在构建期就被否决</b>（不渲染、不降级成 ROWS）。
        /// <para>
        /// 官方原文：<c>RANGE is only supported with UNBOUNDED and CURRENT ROW window frame delimiters</c>。
        /// 断言三件事：① 抛 <see cref="NotSupportedException"/>；② 消息点名方言；
        /// ③ 消息里出现 <c>RANGE</c>（便于用户搜到根因）。<b>不</b>断言整段文案 —— 文案会调整。
        /// </para>
        /// <para>
        /// 为什么必须"构建期"：渲染期才抛意味着用户已经把 SQL 拼出来了，
        /// 甚至可能写进日志/脚本；构建期抛则连语句都产生不了。
        /// </para>
        /// </summary>
        [Fact]
        public void RANGE带偏移_SQLServer构建期否决()
        {
            NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
            {
                Render("SqlServer", delegate(WaahDBLContext db)
                {
                    return db.From<WinSale>("s")
                        .Select(x => new
                        {
                            F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                                Sql.Frame.Range.Preceding(1).To(Sql.Frame.CurrentRow))
                        })
                        .ToRendered().Sql;
                });
            });

            Assert.Contains("SqlServer", error.Message);
            Assert.Contains("RANGE", error.Message);
        }

        // ───────────────────── GROUPS：只有三家支持 ─────────────────────

        /// <summary>
        /// <b><c>GROUPS BETWEEN 1 PRECEDING AND CURRENT ROW</c>（三家金样）</b>：
        /// 按"并列组"偏移，<c>1 PRECEDING</c> 指<b>上一个值相等的组</b>，不是上一行。
        /// <para>
        /// 数据 <c>10, 20, 20, 30</c> 上它得 10/50/50/<b>70</b> —— 与 RANGE、ROWS 都不同
        /// （RANGE 1 PRECEDING 是 10/40/40/30，按值域算）。三个结果都不同，正说明不能互相降级。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " GROUPS BETWEEN 1 PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        [InlineData("Oracle",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " GROUPS BETWEEN 1 PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" \"s\"")]
        [InlineData("Sqlite",
            "SELECT SUM(\"s\".\"amount\") OVER (ORDER BY \"s\".\"created_at\""
            + " GROUPS BETWEEN 1 PRECEDING AND CURRENT ROW) AS \"F\" FROM \"dbo\".\"t_sale\" AS \"s\"")]
        public void GROUPS帧_三家逐字金样(string dialectName, string expected)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Groups.Preceding(1).To(Sql.Frame.Groups.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// <b>SQL Server 与 MySQL：GROUPS 构建期否决</b>。
        /// <para>
        /// 实测原文：SQL Server <c>Incorrect syntax near 'GROUPS'.</c>；
        /// MySQL <c>This version of MySQL doesn't yet support 'GROUPS'</c>
        /// （MySQL 8.4 手册的 <c>frame_units</c> 也只有 <c>{ROWS | RANGE}</c>）。
        /// 两家的错误信息里都出现 <c>GROUPS</c> 这个词，所以断言用 "GROUPS" + 方言名。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("MySql")]
        public void GROUPS帧_不支持的两家构建期否决(string dialectName)
        {
            NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
            {
                Render(dialectName, delegate(WaahDBLContext db)
                {
                    return db.From<WinSale>("s")
                        .Select(x => new
                        {
                            F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                                Sql.Frame.Groups.Preceding(1).To(Sql.Frame.Groups.CurrentRow))
                        })
                        .ToRendered().Sql;
                });
            });

            Assert.Contains(dialectName, error.Message);
            Assert.Contains("GROUPS", error.Message);
        }

        // ───────────────────── RANGE 必须有 ORDER BY（五家一致） ─────────────────────

        /// <summary>
        /// <b><c>RANGE</c> 不带 <c>ORDER BY</c> ⇒ 五家全部构建期否决</b>。
        /// <para>
        /// 这不是方言差异，而是语法要求：RANGE 的意义就是"按排序值取范围"，
        /// 没有排序就没有值域。五家都会直接拒绝这条 SQL（我们把它提前到构建期）。
        /// </para>
        /// <para>
        /// 顺带钉住一个易错的组合：<c>partitionBy</c> 有、<c>orderBy</c> 没有时也必须拒绝 ——
        /// 只有分区没有排序，RANGE 依然无从计算。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void RANGE帧缺ORDERBY_五方言都构建期否决(string dialectName)
        {
            NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
            {
                Render(dialectName, delegate(WaahDBLContext db)
                {
                    return db.From<WinSale>("s")
                        .Select(x => new
                        {
                            F = Sql.Window.Sum(x.Amount, x.CustomerId, null,
                                Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow))
                        })
                        .ToRendered().Sql;
                });
            });

            Assert.Contains("ORDER BY", error.Message);
        }

        /// <summary>
        /// <b>RANGE 带偏移 + 多个排序键 ⇒ 构建期否决</b>（"更具体"的那道守卫）。
        /// <para>
        /// RANGE 的偏移是「排序值的差」（当前值 ± n）。排序键有两个时，"值域"没有定义 ——
        /// PostgreSQL / Oracle / MySQL 都会直接拒绝这条 SQL。既然四家都不认，
        /// 就不该等到运行期才发现：在构建期抛，并给出两条出路（改单键 / 换 ROWS）。
        /// </para>
        /// <para>
        /// SQL Server 不在此列：它连「RANGE 带偏移」都不支持，会先撞上一条门禁（消息不同）。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void RANGE带偏移_多个排序键_构建期否决(string dialectName)
        {
            NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
            {
                Render(dialectName, delegate(WaahDBLContext db)
                {
                    return db.From<WinSale>("s")
                        .Select(x => new
                        {
                            F = Sql.Window.Sum(x.Amount, null, new { A = x.Amount, B = x.CreatedAt },
                                Sql.Frame.Range.Preceding(1).To(Sql.Frame.CurrentRow))
                        })
                        .ToRendered().Sql;
                });
            });

            Assert.Contains("ORDER BY", error.Message);
        }

        // ───────────────────── EXCLUDE：只有 PG / Oracle / SQLite ─────────────────────

        /// <summary>
        /// <b><c>EXCLUDE CURRENT ROW</c>（三家金样）</b>：把当前行从帧里挖掉。
        /// <para>
        /// 用途：「不含自己」的移动聚合（自身的值已经单独算过了）。
        /// 与 <c>ROWS 1 PRECEDING</c> 的区别在于它<b>保留后界</b> ——
        /// <c>ROWS BETWEEN 1 PRECEDING AND 1 FOLLOWING EXCLUDE CURRENT ROW</c>
        /// 取的是「前一行 + 后一行」，而不是「前一行 + 自己」。
        /// </para>
        /// <para>
        /// 断言用关键字片段而非整句金样：帧之前的 SQL（SELECT/OVER/ORDER BY/引用符）已由
        /// ROWS/RANGE 的金样钉过，这里要钉的是<b>排除子句出现的位置与写法</b>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void EXCLUDE_CURRENT_ROW_三家金样(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.Preceding(1).To(Sql.Frame.Rows.Following(1)).ExcludeCurrentRow())
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains(
                "ROWS BETWEEN 1 PRECEDING AND 1 FOLLOWING EXCLUDE CURRENT ROW", sql);
        }

        /// <summary>
        /// <b><c>EXCLUDE GROUP</c>（三家金样）</b>：挖掉当前行<b>及其并列行</b>。
        /// <para>
        /// 并列 = 排序键值相同（各库实现一致：按 ORDER BY 的"peer group"判定）。
        /// 这是"去掉与自己同分的所有行"的语义 —— 与 TIES 只差"要不要保留自己"。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void EXCLUDE_GROUP_三家金样(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.UnboundedPreceding.To(Sql.Frame.Rows.CurrentRow).ExcludeGroup())
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains("ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW EXCLUDE GROUP", sql);
        }

        /// <summary>
        /// <b><c>EXCLUDE TIES</c>（三家金样）</b>：挖掉并列行但<b>保留当前行</b>。
        /// <para>它和 GROUP 的唯一区别就是当前行留不留 —— 真库用例里用同值成组的数据把这个差别钉住。</para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void EXCLUDE_TIES_三家金样(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.UnboundedPreceding.To(Sql.Frame.Rows.CurrentRow).ExcludeTies())
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains("ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW EXCLUDE TIES", sql);
        }

        /// <summary>
        /// <b><c>EXCLUDE NO OTHERS</c>（三家金样）</b>：语义上的空操作，但<b>语法照样输出</b>。
        /// <para>
        /// 值得单独钉一下：它"什么都没排除"，很容易被想当然地当成"可以跨库写"。
        /// 事实相反 —— 它和另外三种一样是方言专有语法，SQL Server / MySQL 同样语法错。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void EXCLUDE_NO_OTHERS_三家金样(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.UnboundedPreceding.To(Sql.Frame.Rows.CurrentRow).ExcludeNoOthers())
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains("ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW EXCLUDE NO OTHERS", sql);
        }

        /// <summary>
        /// <b>SQL Server / MySQL：EXCLUDE 构建期否决</b>（四种形态一个都不认）。
        /// <para>
        /// 实测原文：SS <c>Incorrect syntax near 'EXCLUDE'</c>；
        /// MySQL <c>This version of MySQL doesn't yet support 'EXCLUDE'</c>。
        /// 这里用 <c>EXCLUDE CURRENT ROW</c> 作代表 —— 门禁是按"有没有排除"判的，
        /// 与具体形态无关（NO OTHERS 那条用例单独钉住"空操作也照样拦"）。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("MySql")]
        public void EXCLUDE_不支持的两家构建期否决(string dialectName)
        {
            NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
            {
                Render(dialectName, delegate(WaahDBLContext db)
                {
                    return db.From<WinSale>("s")
                        .Select(x => new
                        {
                            F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                                Sql.Frame.Rows.Preceding(1).To(Sql.Frame.Rows.Following(1)).ExcludeCurrentRow())
                        })
                        .ToRendered().Sql;
                });
            });

            Assert.Contains(dialectName, error.Message);
            Assert.Contains("EXCLUDE", error.Message);
        }

        /// <summary>
        /// <b><c>EXCLUDE NO OTHERS</c> 虽语义空操作，仍受门禁约束</b>（两家照样抛）。
        /// <para>
        /// 这条防的是"想当然"：它没有任何排除效果，直觉上应该可以随便写。
        /// 但语法是方言专有的 —— 一旦允许，用户会在 SS/MySQL 上拿到一条跑不通的 SQL。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("MySql")]
        public void EXCLUDE_NO_OTHERS_语义空操作但仍受门禁(string dialectName)
        {
            Assert.Throws<NotSupportedException>(delegate
            {
                Render(dialectName, delegate(WaahDBLContext db)
                {
                    return db.From<WinSale>("s")
                        .Select(x => new
                        {
                            F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                                Sql.Frame.Rows.UnboundedPreceding.To(Sql.Frame.Rows.CurrentRow).ExcludeNoOthers())
                        })
                        .ToRendered().Sql;
                });
            });
        }

        // ───────────────────── API 不变量：帧类型只取起点那一侧 ─────────────────────

        /// <summary>
        /// <b>帧类型由「起点」决定，终点写什么都不影响</b>。
        /// <para>
        /// <c>Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.CurrentRow)</c> 与
        /// <c>.To(Sql.Frame.Range.CurrentRow)</c> 必须产出<b>完全相同</b>的 SQL。
        /// 这条守的是 API 的单一事实来源：如果 <c>To</c> 也从终点取类型，
        /// 同一句话就会有两种写法、两种结果，那是纯自找的坑。
        /// </para>
        /// </summary>
        [Fact]
        public void 帧类型只取起点_终点的写法不影响结果()
        {
            string plainEnd = Render("PostgreSql", delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            string rangeEnd = Render("PostgreSql", delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            Assert.Equal(plainEnd, rangeEnd);
            Assert.Contains("RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW", plainEnd);
        }

        /// <summary>
        /// <b>把 frame 存进局部变量再传进来 ⇒ 构建期否决</b>（而不是悄悄丢掉这段帧）。
        /// <para>
        /// 帧是<b>表达式树标记</b>，翻译器只能识别"内联写出来的"形态
        /// （<c>Sql.Frame.Preceding(1).To(Sql.Frame.CurrentRow)</c>）。写成
        /// <c>SqlFrame f = …; Sum(…, f)</c> 时，表达式树里只剩一个"取闭包字段"的节点，
        /// 还原不出帧 —— 旧实现会<b>静默忽略</b>这个实参，SQL 里少了帧子句，
        /// 结果从"移动窗口"变成"整分区"：不报错、数字错。
        /// </para>
        /// <para>
        /// 这条用例钉的就是"不许静默"：必须抛，且消息里点明原因。
        /// </para>
        /// </summary>
        [Fact]
        public void frame存进局部变量_构建期否决而不是静默丢弃()
        {
            SqlFrame frame = Sql.Frame.Preceding(1).To(Sql.Frame.CurrentRow);

            NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
            {
                Render("PostgreSql", delegate(WaahDBLContext db)
                {
                    return db.From<WinSale>("s")
                        .Select(x => new
                        {
                            F = Sql.Window.Sum(x.Amount, null, x.CreatedAt, frame)
                        })
                        .ToRendered().Sql;
                });
            });

            Assert.Contains("frame", error.Message);
        }

        /// <summary>
        /// <b>历史写法必须原样保持</b>：<c>Sql.Frame.Preceding(1)</c> 仍是 ROWS 帧。
        /// <para>
        /// 这条是"兼容性钉子"：<c>Sql.Frame.*</c> 早于 RANGE/GROUPS 存在，
        /// 若哪天把默认类型改成别的（比如按什么规则推断），既有用户代码的<b>语义</b>会静默变化 ——
        /// 那是最不该发生的一类回归。断言参数名 <c>F</c> 与关键字 <c>ROWS</c> 同时出现即可。
        /// </para>
        /// </summary>
        [Fact]
        public void 历史写法_默认仍是ROWS帧()
        {
            string sql = Render("PostgreSql", delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Preceding(2).To(Sql.Frame.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains("ROWS BETWEEN 2 PRECEDING AND CURRENT ROW", sql);
        }

        // ─────────────── EXCLUDE 写在「哪一端」都该认（B11）───────────────

        /// <summary>
        /// <b>起点带 <c>Exclude*()</c></b>：<c>Preceding(1).ExcludeCurrentRow().To(CurrentRow)</c>。
        /// <para>
        /// <b>修前</b>：<c>TryParseFrame</c> 只在<b>最外层</b>剥 <c>Exclude*()</c>，进了 <c>To</c> 分支后
        /// 直接用 <c>ParseFrameBound</c> 解析两端 ⇒ 起点的排除调用解析不出来 ⇒ 返回 null ⇒
        /// <c>BuildWindow</c> 抛「无法识别这个 window frame 写法：请用 Sql.Frame.* 在查询里直接写出」
        /// —— 而用户写的正是 <c>Sql.Frame.*</c>，报文把人指向一条**仍然写不通**的路。
        /// </para>
        /// <para>
        /// 语义：SQL 的 <c>EXCLUDE</c> 是<b>整帧</b>的子句，写在起点上只是写法便利，
        /// 最终渲染仍落在帧末尾（<c>… AND CURRENT ROW EXCLUDE CURRENT ROW</c>）。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 起点带EXCLUDE_也能解析(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.Preceding(1).ExcludeCurrentRow().To(Sql.Frame.Rows.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains("ROWS BETWEEN 1 PRECEDING AND CURRENT ROW EXCLUDE CURRENT ROW", sql);
        }

        /// <summary>
        /// <b>终点带 <c>Exclude*()</c></b>：<c>To(CurrentRow.ExcludeGroup())</c>。
        /// <para>
        /// 这条同时钉住 <c>SqlFrame.To</c> 的「语义镜像」（<c>Window.cs</c>）：它此前只搬起点的排除，
        /// 终点那份被<b>静默丢掉</b> —— 与翻译期「总是抛」不冲突，但两处对同一写法给出两种理解。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 终点带EXCLUDE_也能解析(string dialectName)
        {
            string sql = Render(dialectName, delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.UnboundedPreceding.To(Sql.Frame.Rows.CurrentRow.ExcludeGroup()))
                    })
                    .ToRendered().Sql;
            });

            Assert.Contains("ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW EXCLUDE GROUP", sql);
        }

        /// <summary>
        /// <b>三种写法产出同一条 SQL</b>（整帧 / 起点 / 终点）—— 它们的区别只是"写在哪儿"。
        /// <para>
        /// 这条是 B11 的<b>语义判据</b>：如果哪天有人把某一端的排除按"另一个含义"实现
        /// （比如终点排除变成 <c>AND … EXCLUDE TIES</c> 之类），三者就不再相等，这里立刻红。
        /// </para>
        /// </summary>
        [Fact]
        public void 整帧与两端三种写法_渲染结果必须相同()
        {
            string onFrame = Render("PostgreSql", delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.Preceding(1).To(Sql.Frame.Rows.CurrentRow).ExcludeCurrentRow())
                    })
                    .ToRendered().Sql;
            });

            string onStart = Render("PostgreSql", delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.Preceding(1).ExcludeCurrentRow().To(Sql.Frame.Rows.CurrentRow))
                    })
                    .ToRendered().Sql;
            });

            string onEnd = Render("PostgreSql", delegate(WaahDBLContext db)
            {
                return db.From<WinSale>("s")
                    .Select(x => new
                    {
                        F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                            Sql.Frame.Rows.Preceding(1).To(Sql.Frame.Rows.CurrentRow.ExcludeCurrentRow()))
                    })
                    .ToRendered().Sql;
            });

            Assert.Equal(onFrame, onStart);
            Assert.Equal(onFrame, onEnd);
        }

        /// <summary>
        /// <b>两端写了不同的排除 ⇒ 构建期抛</b>（不挑一个、不静默丢）。
        /// <para>
        /// SQL 里每个 frame 只有一个 <c>EXCLUDE</c>；两处不同就是两个意图。
        /// 报文必须给出"只能写一次"以及三种合法写法 —— 而不是让用户去猜哪一端生效。
        /// </para>
        /// </summary>
        [Fact]
        public void 两端EXCLUDE不一致_构建期抛()
        {
            NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
            {
                Render("PostgreSql", delegate(WaahDBLContext db)
                {
                    return db.From<WinSale>("s")
                        .Select(x => new
                        {
                            F = Sql.Window.Sum(x.Amount, null, x.CreatedAt,
                                Sql.Frame.Rows.Preceding(1).ExcludeCurrentRow()
                                    .To(Sql.Frame.Rows.CurrentRow.ExcludeGroup()))
                        })
                        .ToRendered().Sql;
                });
            });

            Assert.Equal("窗口帧", error.Feature);
            Assert.Contains("只能有一个", error.Message);
            Assert.Contains("CurrentRow", error.Message);
            Assert.Contains("Group", error.Message);
        }
    }
}
