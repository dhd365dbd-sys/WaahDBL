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
    /// <c>Last</c> / <c>LastOrDefault</c> 族的 SQL 形态（V87）。
    /// <para>
    /// <b>它修的是什么</b>：这族此前<b>根本不存在</b>。用户要「最后一行」只能
    /// <c>ToList().Last()</c> —— 把整个结果集拉回内存再取尾。
    /// </para>
    /// <para>
    /// <b>实现原理</b>：SQL 没有通用的「取尾」子句（只有 <c>LIMIT 1</c> / <c>TOP (1)</c> /
    /// <c>FETCH FIRST 1 ROWS ONLY</c> 这些「取头」写法），所以把整条 <c>ORDER BY</c> 反转后
    /// 取第一行。<b>反转必须逐键进行</b>：多键排序只翻第一键是错的
    /// （<c>ORDER BY a, b DESC</c> 的最后一行 ≠ <c>ORDER BY a DESC</c> 的第一行），
    /// NULL 排位也必须一起翻（<c>NULLS FIRST</c> → <c>NULLS LAST</c>）。
    /// 本文件把这些细节逐方言钉成金样。
    /// </para>
    /// </summary>
    public class LastTerminalTests
    {
        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();

            switch (dialectName)
            {
                case "SqlServer": options.Dialect = new SqlServerDialect(); break;
                case "PostgreSql": options.Dialect = new PostgreSqlDialect(); break;
                case "MySql": options.Dialect = new MySqlDialect(); break;
                case "Oracle": options.Dialect = new OracleDialect(); break;
                case "Sqlite": options.Dialect = new SqliteDialect(); break;
                default:
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>多键 + NULL 排位：整条排序逐项反转</b>（五方言对照）。
        /// <para>
        /// 原排序 <c>Id ASC, lot_no DESC NULLS FIRST</c> ⇒ 反转后
        /// <c>Id DESC, lot_no ASC NULLS LAST</c>，并且限 1 行。
        /// </para>
        /// <para>
        /// 这一条同时钉住三件事：①方向反转；②<b>非首键也反转</b>（<c>lot_no DESC</c> 变回 ASC，
        /// 即渲染里不再出现 <c>DESC</c>）；③NULL 排位跟着翻转
        /// （SS/MySQL 的 <c>CASE</c> 改写从 <c>0/1</c> 变 <c>1/0</c>，原生方言从
        /// <c>NULLS FIRST</c> 变 <c>NULLS LAST</c>）。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT TOP (1) [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [t].[Id] DESC, CASE WHEN [t].[lot_no] IS NULL THEN 1 ELSE 0 END, [t].[lot_no]")]
        [InlineData("PostgreSql",
            "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\" DESC, \"t\".\"lot_no\" NULLS LAST LIMIT 1")]
        [InlineData("MySql",
            "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `t`.`Id` DESC, CASE WHEN `t`.`lot_no` IS NULL THEN 1 ELSE 0 END, `t`.`lot_no` LIMIT 1")]
        [InlineData("Oracle",
            "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" \"t\" ORDER BY \"t\".\"Id\" DESC, \"t\".\"lot_no\" NULLS LAST FETCH FIRST 1 ROWS ONLY")]
        [InlineData("Sqlite",
            "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny\" AS \"t\" ORDER BY \"t\".\"Id\" DESC, \"t\".\"lot_no\" NULLS LAST LIMIT 1")]
        public void Last族_逐键反转排序并只取1行(string dialectName, string expected)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .Select(x => x)
                    .OrderBy<TinyProbe>(t => new object[] { t.Id.Asc(), t.LotNo.Desc(NullPosition.First) });

                Assert.Equal(expected, projection.RenderLastSql().Sql);
            }
        }

        /// <summary>
        /// <b>单键升序 → 降序</b>：最小的那个键位写法（无 NULL 排位、无第二键）。
        /// <para>
        /// 反向断言 <c>DoesNotContain("ORDER BY … Id] LIMIT")</c> 之类容易误伤，改用
        /// 「必须含 <c>DESC</c>」+「必须限 1 行」两条正向断言。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "TOP (1)", "ORDER BY [t].[Id] DESC")]
        [InlineData("PostgreSql", "LIMIT 1", "ORDER BY \"t\".\"Id\" DESC")]
        [InlineData("MySql", "LIMIT 1", "ORDER BY `t`.`Id` DESC")]
        [InlineData("Oracle", "FETCH FIRST 1 ROWS ONLY", "ORDER BY \"t\".\"Id\" DESC")]
        [InlineData("Sqlite", "LIMIT 1", "ORDER BY \"t\".\"Id\" DESC")]
        public void 单键Last_方向反转且只取1行(string dialectName, string limitClause, string orderClause)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .Select(x => x)
                    .OrderBy<TinyProbe>(t => new object[] { t.Id.Asc() });

                string sql = projection.RenderLastSql().Sql;

                Assert.Contains(limitClause, sql);
                Assert.Contains(orderClause, sql);
            }
        }

        /// <summary>
        /// <b>按结果列排序同样反转</b>（<c>OrderBy(r =&gt; …)</c> 那条重载）。
        /// <para>
        /// 两条排序重载最终都落到同一个 <c>_node.OrderBy</c> 上，所以反转逻辑不需要分叉；
        /// 但必须有用例证明「走另一条入口时也被反转」，否则将来给其中一条单独做短路就会漏。
        /// </para>
        /// </summary>
        [Fact]
        public void 按结果列排序也反转()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .Select(x => x)
                    .OrderBy(r => new object[] { r.LotNo.Asc() });

                string sql = projection.RenderLastSql().Sql;

                Assert.Contains("DESC", sql);
                Assert.Contains("LIMIT 1", sql);
            }
        }

        /// <summary>
        /// <b>没有 ORDER BY ⇒ 构建期否决</b>：SQL 结果集没有行序，「最后一行」无定义。
        /// <para>
        /// 若这里放行，生成的 SQL 会是一条「随便回一行」的查询 —— 能跑、不报错、
        /// 结果是执行计划说了算。这正是本库「绝不静默降级」要挡的形态。
        /// </para>
        /// </summary>
        [Fact]
        public void 无ORDERBY_构建期否决()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .Select(x => x);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { projection.RenderLastSql(); });

                Assert.Equal("Last 族", ex.Feature);
                Assert.Contains("ORDER BY", ex.Message);
                // 报文必须带替代方案，不能只说「不支持」。
                Assert.Contains("OrderBy", ex.Message);
            }
        }

        /// <summary>
        /// <b>已有 <c>Take</c> ⇒ 构建期否决</b>：反转排序取到的是全集最后一行，不是区间内的最后一行。
        /// <para>
        /// 例：<c>Take(10).Last()</c> 要的是<b>第 10 行</b>，反转后拿到的却是全集最后一行 ——
        /// 结果「看起来正常」，错得很隐蔽。
        /// </para>
        /// </summary>
        [Fact]
        public void 已有Take_构建期否决()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .Select(x => x)
                    .OrderBy<TinyProbe>(t => new object[] { t.Id.Asc() })
                    .Take(10);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { projection.RenderLastSql(); });

                Assert.Equal("Last 族", ex.Feature);
                Assert.Contains("Skip/Take", ex.Message);
            }
        }

        /// <summary>
        /// <b>已有 <c>Skip</c> ⇒ 构建期否决</b>：<c>Skip(2).Last()</c> 在原结果不足 3 行时
        /// 本该返回空，反转后会返回一行 —— 边界语义不同，不能靠改写糊过去。
        /// </summary>
        [Fact]
        public void 已有Skip_构建期否决()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .Select(x => x)
                    .OrderBy<TinyProbe>(t => new object[] { t.Id.Asc() })
                    .Skip(2)
                    .Take(3);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { projection.RenderLastSql(); });

                Assert.Equal("Last 族", ex.Feature);
                Assert.Contains("Skip/Take", ex.Message);
            }
        }

        /// <summary>
        /// <b>Last 不能污染同一个 builder</b>：<see cref="SelectNode.CloneForLast"/> 是克隆 + 改副本，
        /// 所以诊断出口跑完之后，<c>ToRendered()</c> 必须<b>仍是原来的升序、且没有限行</b>。
        /// <para>
        /// 就地反转 <c>_node.OrderBy</c> 的实现会让「先 Last() 再 ToList()」的排序整体倒过来 ——
        /// 静默改变结果顺序，是最难被发现的那类 bug。
        /// </para>
        /// </summary>
        [Fact]
        public void Last不污染同一builder的ToRendered()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                ProjectionBuilder<TinyProbe> projection = (ProjectionBuilder<TinyProbe>)db.From<TinyProbe>("t")
                    .Select(x => x)
                    .OrderBy<TinyProbe>(t => new object[] { t.Id.Asc() });

                // 先走 Last 的出口（会反转排序）。
                projection.RenderLastSql();

                string plain = projection.ToRendered().Sql;

                Assert.Contains("ORDER BY \"t\".\"Id\"", plain);
                Assert.DoesNotContain("DESC", plain);
                Assert.DoesNotContain("LIMIT", plain);
            }
        }
    }
}
