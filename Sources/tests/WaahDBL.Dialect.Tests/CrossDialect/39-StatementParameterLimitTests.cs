using System;
using System.Collections.Generic;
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
    /// <b>「语句参数上限」能力位的取值</b>（G5）。
    /// <para>
    /// <b>为什么要单独钉</b>：多行 INSERT 的按参数分块完全依赖这个值 ——
    /// 值偏大 ⇒ SQL Server 上「too many parameters」照旧炸；值偏小 ⇒ 过度切块、白白多跑几轮往返。
    /// 而它与 <see cref="IDialect.MaxInParameterCount"/>（IN 列表元素上限）是<b>两个不同的约束</b>，
    /// 极易被后人「合并简化」成一个 —— 本文件就是防那次「简化」的。
    /// </para>
    /// <para>取值依据：<b>SQL Server 2098</b>（不是文档写的 2100 —— 真库实测 2098 通过、
    /// 2099 与 2100 都抛 <c>too many parameters</c>：驱动走 <c>sp_executesql</c>，它自占 2 个参数）；
    /// Oracle / MySQL / PostgreSQL 65535（协议层/绑定变量上限）；SQLite 32766（3.32.0+ 的
    /// <c>SQLITE_MAX_VARIABLE_NUMBER</c> 默认值）。</para>
    /// <para>⚠️ <b>「构建期放行、执行时必炸」的那个边界</b>：把 SQL Server 写成 2100
    /// 时，两个各 1050 元素的 <c>IN</c>（合计 2100 个参数）能过完全部守卫，然后在执行时被驱动的
    /// <c>too many parameters</c> 打回 —— 本条用例就是钉住这个数字。</para>
    /// </summary>
    public class StatementParameterLimitTests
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

        [Theory]
        [InlineData("SqlServer", 2098, 2100)]
        // MySQL / PG 没有独立的 IN 表达式个数限制（那是 Oracle 的 1000）；本库取
        // 「协议上限 65535 的一半 = 32767」作为政策上限，留一半给语句里其它参数（V81c）。
        [InlineData("PostgreSql", 65535, 32767)]
        [InlineData("MySql", 65535, 32767)]
        [InlineData("Oracle", 65535, 1000)]
        // SQLite：32766 是 SQLITE_MAX_VARIABLE_NUMBER 的默认值（3.32+，本项目基线 3.39）；
        // 它管的是**整条语句**，SQLite 没有 Oracle 那种「单个 IN 只能 1000 个表达式」的限制 ⇒ 两者相等。
        [InlineData("Sqlite", 32766, 32766)]
        public void 语句参数上限与IN列表上限_各自独立(string dialectName, int statementCap, int inListCap)
        {
            IDialect dialect = CreateDialect(dialectName);

            IStatementParameterLimitDialect statement = dialect as IStatementParameterLimitDialect;
            Assert.NotNull(statement);
            Assert.Equal(statementCap, statement.MaxStatementParameterCount);

            // 两个值必须各自独立：Oracle 的 IN 列表只有 1000，但语句绑定参数可达 65535；
            // SQL Server 则相反（IN 没有独立于语句上限的约束）。
            Assert.Equal(inListCap, dialect.MaxInParameterCount);
        }

        /// <summary>
        /// <b>Oracle 是两者差异最大的方言</b>：单独钉一条，防止后人把 65535 「修正」回 1000。
        /// <para>
        /// 1000 是 <c>IN (…)</c> 列表的元素上限（<c>ORA-01795</c>），不是绑定参数上限 ——
        /// 实测 Oracle 上 4000 个绑定参数的多行 INSERT 完全正常。
        /// </para>
        /// </summary>
        [Fact]
        public void Oracle_语句参数上限远高于IN列表上限()
        {
            IDialect dialect = new OracleDialect();
            IStatementParameterLimitDialect statement = (IStatementParameterLimitDialect)dialect;

            Assert.True(
                statement.MaxStatementParameterCount > dialect.MaxInParameterCount,
                "Oracle 的语句参数上限（65535）必须大于 IN 列表上限（1000）——两者是不同约束。");
        }
    
        // ───────────────── SQLite 的 IN 上限回归（D216）─────────────────

        private static RenderedSql RenderSqliteIn(List<int> ids)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<TinyProbe>()
                    .Where(x => ids.Contains(x.Id))
                    .Select(x => x.Id)
                    .ToRendered();
            }
        }

        /// <summary>
        /// <b>1000 个元素的 IN 在 SQLite 上必须放行</b>（D216）。
        /// <para>
        /// 这里曾经写死 999，理由是「<c>SQLITE_MAX_VARIABLE_NUMBER</c> 默认值」——
        /// 但那个 999 是 3.32.0 <b>之前</b>的默认值，且它管的是<b>整条语句</b>。
        /// 真库实测（3.41.2）：1000 / 1500 / 5000 / 32766 个参数全部执行成功，
        /// 32767 才报 <c>too many SQL variables</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void Sqlite_一千个元素_不再被误拒()
        {
            List<int> ids = new List<int>();
            for (int i = 0; i < 1000; i++)
            {
                ids.Add(i);
            }

            RenderedSql rendered = RenderSqliteIn(ids);

            Assert.Equal(1000, rendered.Parameters.Count);
            Assert.Contains(" IN (", rendered.Sql);
            Assert.DoesNotContain(" OR ", rendered.Sql);   // 不拆段：SQLite 的上限是语句总量，拆了没用
        }

        /// <summary>
        /// 超硬上限（32767）必须<b>构建期否决</b>，且报文要给出可用数字。
        /// <para>
        /// 「放行的边界」与「数据库的边界」之间不允许有缝：32766 由实测确认可行，
        /// 32767 由同一实测确认报 <c>too many SQL variables</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void Sqlite_超过硬上限_构建期否决并给出上限()
        {
            List<int> ids = new List<int>();
            for (int i = 0; i < 32767; i++)
            {
                ids.Add(i);
            }

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { RenderSqliteIn(ids); });

            Assert.Contains("32766", ex.Message);
            Assert.Contains("IN", ex.Message);
        }
    }
}
