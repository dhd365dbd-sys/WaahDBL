using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>拆段探针实体：一个主键列 + 一个布尔列（用来验「拆段后与外层 AND/OR 的括号」）。</summary>
    [Table("t_in", Schema = "dbo")]
    public class InChunkProbe
    {
        /// <summary>主键（同时也是 IN 的左值）。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>布尔列（拼在外层条件里）。</summary>
        [Column(Name = "flag")]
        public bool Flag { get; set; }

        /// <summary>整数列（给「左值含参数」那条用例做偏移量）。</summary>
        [Column(Name = "qty")]
        public int Qty { get; set; }
    }

    /// <summary>
    /// <b>超长 <c>IN</c> 的自动拆段</b>（D192）。
    /// <para>
    /// <b>背景</b>：以前把两种「IN 上限」当成一个数字 —— 其实
    /// Oracle 限的是「<b>单个列表里的表达式个数</b>」（1000，ORA-01795），
    /// SQL Server / SQLite / MySQL / PG 限的是「<b>整条语句的绑定参数总数</b>」。
    /// 前者拆成 <c>IN (…) OR IN (…)</c> 有效（参数总数不变），后者完全无效。
    /// 真库实测（2026-11-09）：Oracle 1001 个 → ORA-01795，拆成 500+501 通过；SQL Server 2099 个
    /// 拆成 1049+1050 仍然 too many parameters。
    /// </para>
    /// <para>
    /// <b>断言重点</b>：拆段后仍然是**一条语句、一次往返、一个结果集** ——
    /// 参数个数 == 元素个数（没有变成多批查询），且段之间的连接符正确
    /// （<c>IN</c> → <c>OR</c>，<c>NOT IN</c> → <c>AND</c>）。
    /// </para>
    /// </summary>
    public class InChunkingTests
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
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static RenderedSql Render(string dialectName, Func<IFrom<InChunkProbe>, ITerminal<int>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<InChunkProbe>()).ToRendered();
            }
        }

        private static List<int> Range(int count)
        {
            List<int> values = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                values.Add(i);
            }

            return values;
        }

        private static int CountOf(string text, string needle)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }

            return count;
        }

        /// <summary>
        /// Oracle：1500 个元素 ⇒ 两段 <c>IN</c>（1000 + 500），<c>OR</c> 连接，参数仍是 1500 个。
        /// </summary>
        [Fact]
        public void Oracle_超限自动拆成两段()
        {
            List<int> ids = Range(1500);

            RenderedSql rendered = Render(
                "Oracle", x => x.Where(o => ids.Contains(o.Id)).Select(o => o.Id));

            Assert.Equal(1500, rendered.Parameters.Count);
            Assert.Equal(2, CountOf(rendered.Sql, " IN ("));
            Assert.Equal(1, CountOf(rendered.Sql, " OR "));
            Assert.Equal(0, CountOf(rendered.Sql, " AND "));

            // 第一段 1000 个（:p0 … :p999），第二段从 :p1000 开始。
            Assert.Contains(" IN (:p0, ", rendered.Sql);
            Assert.Contains(") OR \"Id\" IN (:p1000, ", rendered.Sql);
            Assert.EndsWith(":p1499)", rendered.Sql);
        }

        /// <summary>Oracle：2001 个元素 ⇒ 三段（1000 + 1000 + 1），两个 <c>OR</c>。</summary>
        [Fact]
        public void Oracle_三段()
        {
            List<int> ids = Range(2001);

            RenderedSql rendered = Render(
                "Oracle", x => x.Where(o => ids.Contains(o.Id)).Select(o => o.Id));

            Assert.Equal(3, CountOf(rendered.Sql, " IN ("));
            Assert.Equal(2, CountOf(rendered.Sql, " OR "));
            Assert.Equal(2001, rendered.Parameters.Count);
        }

        /// <summary>边界：恰好 1000 个不拆（拆段只发生在「超过」时）。</summary>
        [Fact]
        public void Oracle_恰好一千个不拆()
        {
            List<int> ids = Range(1000);

            RenderedSql rendered = Render(
                "Oracle", x => x.Where(o => ids.Contains(o.Id)).Select(o => o.Id));

            Assert.Equal(1, CountOf(rendered.Sql, " IN ("));
            Assert.Equal(0, CountOf(rendered.Sql, " OR "));
            Assert.Equal(1000, rendered.Parameters.Count);
        }

        /// <summary>
        /// <b>否定形态</b>：<c>!ids.Contains(x.Id)</c> 走的是 <c>VisitNot</c>，
        /// 在拆段结果外面包一层 <c>NOT (…)</c>（带括号，见 <c>NeedsNotParentheses</c>）。
        /// 语义上与 <c>NOT IN (…) AND NOT IN (…)</c> 等价（德摩根），参数仍是 1500 个。
        /// </summary>
        [Fact]
        public void Oracle_否定形态_外层NOT包住拆段()
        {
            List<int> ids = Range(1500);

            RenderedSql rendered = Render(
                "Oracle", x => x.Where(o => !ids.Contains(o.Id)).Select(o => o.Id));

            Assert.Contains("WHERE NOT (", rendered.Sql);
            Assert.Equal(2, CountOf(rendered.Sql, " IN ("));
            Assert.Equal(1, CountOf(rendered.Sql, " OR "));
            Assert.Equal(1500, rendered.Parameters.Count);
        }

        /// <summary>
        /// 拆出来的 <c>OR</c> 链在外层 <c>AND</c> 下<b>必须被括号包住</b>：
        /// <c>a IN (…) OR a IN (…) AND flag = 1</c> 会被解析成 <c>a IN (…) OR (… AND …)</c>（错）。
        /// </summary>
        [Fact]
        public void Oracle_拆段后与外层AND组合_加括号()
        {
            List<int> ids = Range(1500);

            RenderedSql rendered = Render(
                "Oracle", x => x.Where(o => ids.Contains(o.Id) && o.Flag).Select(o => o.Id));

            Assert.Contains("(\"Id\" IN (:p0, ", rendered.Sql);
            Assert.Contains(") OR \"Id\" IN (:p1000, ", rendered.Sql);
            Assert.Contains(")) AND ", rendered.Sql);
        }

        /// <summary>
        /// <b>非 per-list 方言不拆</b>：它们的上限是整语句参数总数，拆了完全无效。
        /// 取 900 个元素（这四家里 SQL Server 的 2098 最小，900 都合法）⇒ 生成**单个** IN，且没有 <c>OR</c>。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void 语句总数上限的方言_不拆段(string dialectName)
        {
            List<int> ids = Range(900);

            RenderedSql rendered = Render(
                dialectName, x => x.Where(o => ids.Contains(o.Id)).Select(o => o.Id));

            Assert.Equal(1, CountOf(rendered.Sql, " IN ("));
            Assert.Equal(0, CountOf(rendered.Sql, " OR "));
            Assert.Equal(900, rendered.Parameters.Count);
        }

        /// <summary>
        /// <b>左值含参数时不拆</b>：同一个占位符会被渲染多次 ⇒ 参数清单重名，驱动直接拒。
        /// 这种形态退回「构建期否决 + 两条出路」。
        /// </summary>
        [Fact]
        public void Oracle_左值含参数时否决()
        {
            List<int> ids = Range(1500);
            int offset = 7;

            WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    Render("Oracle", x => x.Where(o => ids.Contains(o.Id + offset)).Select(o => o.Id));
                });

            Assert.Equal("IN", error.Feature);
            Assert.Contains("左值里含参数", error.Message);
            Assert.Contains("1000", error.Message);
        }
    }
}
