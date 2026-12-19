using System;
using System.Collections.Generic;
using WaahDBL.Ddl;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// <b>D381：表达式索引与前缀长度</b>的渲染与构建期否决。
    /// <para>
    /// 这一批的核心不变式有两条，都必须<b>按完整 SQL 文本</b>咬住：
    /// ① 表达式在 PostgreSQL / MySQL 上要<b>双层</b>括号、在 Oracle / SQLite 上<b>单层</b> ——
    /// 少一层 PostgreSQL 会把它当列名，报「列不存在」；多一层 MySQL 也会报语法错。
    /// ② 前缀长度只有 MySQL 有，其余四家必须<b>抛</b>而不是忽略。
    /// </para>
    /// <para>
    /// 列序与能力矩阵一致：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite。
    /// </para>
    /// </summary>
    public class DdlIndexExpressionTests
    {
        // ───────────────────────── 表达式索引 ─────────────────────────

        /// <summary>
        /// 表达式索引：四家各有括号形态，SQL Server 构建期拒绝。
        /// <para>
        /// SQL Server 不是「写法不同」，是<b>不支持</b> —— 它要求先建计算列。
        /// 因此这里断言的是异常，不是文本：静默退化成普通列索引会让查询依旧全表扫，
        /// 而语句还成功，用户没有任何线索。
        /// </para>
        /// </summary>
        [Fact]
        public void 表达式索引_四家黄金文本_SQLServer构建期拒绝()
        {
            DdlIndex index = ExpressionIndex();

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqlServerDialect().RenderCreateIndex(null, "t", index); });
            Assert.Equal("DDL.INDEX", ex.Feature);

            Assert.Equal("CREATE INDEX \"ix\" ON \"t\" ((lower(name)))",
                new PostgreSqlDialect().RenderCreateIndex(null, "t", index));
            Assert.Equal("CREATE INDEX `ix` ON `t` ((lower(name)))",
                new MySqlDialect().RenderCreateIndex(null, "t", index));
            Assert.Equal("CREATE INDEX \"ix\" ON \"t\" (lower(name))",
                new OracleDialect().RenderCreateIndex(null, "t", index));
            Assert.Equal("CREATE INDEX \"ix\" ON \"t\" (lower(name))",
                new SqliteDialect().RenderCreateIndex(null, "t", index));
        }

        /// <summary>
        /// 表达式可以和普通列混排，也可以带 <c>DESC</c>。
        /// <para>
        /// 混排是最容易被写坏的位置：把「列名 → 加引用符」的分支走成「表达式 → 也加引用符」，
        /// 会渲染出 <c>"lower(name)"</c> —— 那是一个列名，不是表达式，索引语义全变。
        /// </para>
        /// </summary>
        [Fact]
        public void 表达式索引_与普通列混排且可降序()
        {
            DdlIndex index = new DdlIndex { Name = "ix" };
            index.Columns.Add(new DdlIndexColumn("a"));
            index.Columns.Add(DdlIndexColumn.FromExpression("lower(name)", true));

            Assert.Equal("CREATE INDEX \"ix\" ON \"t\" (\"a\", (lower(name)) DESC)",
                new PostgreSqlDialect().RenderCreateIndex(null, "t", index));

            Assert.Equal("CREATE INDEX \"ix\" ON \"t\" (\"a\", lower(name) DESC)",
                new OracleDialect().RenderCreateIndex(null, "t", index));
        }

        /// <summary>
        /// 幂等建索引出口也必须带表达式（D370 的 <c>IF NOT EXISTS</c> 那条路）。
        /// <para>
        /// <b>为什么要单独咬这一条</b>：普通出口与幂等出口是两条语句，历史上（D376）
        /// 幂等分支就静默丢过 <c>INCLUDE</c> 与 <c>WHERE</c> —— 语句成功、索引变了形。
        /// 表达式丢了更糟：会变成一条建在<b>同名列</b>上的索引，或者直接报列不存在。
        /// </para>
        /// </summary>
        [Fact]
        public void 表达式索引_幂等出口同样带表达式()
        {
            DdlIndex index = ExpressionIndex();

            Assert.Equal("CREATE INDEX IF NOT EXISTS \"ix\" ON \"t\" ((lower(name)))",
                new PostgreSqlDialect().RenderCreateIndexIfNotExists(null, "t", index));
            Assert.Equal("CREATE INDEX IF NOT EXISTS \"ix\" ON \"t\" (lower(name))",
                new SqliteDialect().RenderCreateIndexIfNotExists(null, "t", index));

            // MySQL 的幂等建索引整体被否决（D370），与表达式无关 —— 这里确认否决先于渲染发生。
            Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderCreateIndexIfNotExists(null, "t", index); }).Feature);
        }

        // ───────────────────────── 前缀长度 ─────────────────────────

        /// <summary>
        /// 前缀长度：只有 MySQL 兑现，其余四家构建期拒绝。
        /// <para>
        /// <b>为什么不能忽略</b>：忽略 <c>(10)</c> 会建出整列索引 —— 在 <c>TEXT</c> 列上
        /// MySQL 直接报 1170（建不出来）；在 <c>VARCHAR(200)</c> 上倒是能建，
        /// 但体积与写放大和预期完全不同，而且没有任何提示。
        /// </para>
        /// </summary>
        [Fact]
        public void 前缀长度_只有MySQL兑现其余四家构建期拒绝()
        {
            DdlIndex index = PrefixIndex();

            Assert.Equal("CREATE INDEX `ix` ON `t` (`name`(10))",
                new MySqlDialect().RenderCreateIndex(null, "t", index));

            IDdlDialect[] unsupported = new IDdlDialect[]
            {
                new SqlServerDialect(),
                new PostgreSqlDialect(),
                new OracleDialect(),
                new SqliteDialect()
            };

            for (int i = 0; i < unsupported.Length; i++)
            {
                Assert.Equal("DDL.INDEX", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { unsupported[i].RenderCreateIndex(null, "t", index); }).Feature);
            }
        }

        /// <summary>
        /// MySQL 的内联 <c>KEY</c>（<b>幂等建表</b>那条路）与前缀长度共用同一份拼装。
        /// <para>
        /// 普通建表把索引作为独立 <c>CREATE INDEX</c> 发，只有幂等建表才内联 ——
        /// 这两条加上「事后 CreateIndex」共<b>三个出口</b>，只改一处就会让同一个
        /// <see cref="DdlIndex"/> 渲染出不同的键（P-01）。
        /// </para>
        /// </summary>
        [Fact]
        public void 前缀长度_MySQL幂等建表内联出口同形()
        {
            DdlTable table = new DdlTable { Name = "t" };
            table.Columns.Add(new DdlColumn
            {
                Name = "id",
                ClrType = typeof(int),
                IsPrimary = true,
                IsNullable = false
            });
            table.Columns.Add(new DdlColumn
            {
                Name = "name",
                ClrType = typeof(string),
                DbType = "TEXT",
                IsNullable = true
            });
            table.Indexes.Add(PrefixIndex());

            string sql = new MySqlDialect().RenderCreateTableIfNotExists(table)[0];

            Assert.Contains("KEY `ix` (`name`(10))", sql);
        }

        // ───────────────────────── 构建期守卫 ─────────────────────────

        /// <summary>
        /// 键列的三种定义错误：两个都给、都不给、表达式空白。
        /// <para>
        /// 「两个都给」必须拦而不是二选一：让列名优先，用户以为建了函数索引、实际建了普通列索引；
        /// 让表达式优先，那一列永远进不了索引。两种都是静默的语义改变。
        /// </para>
        /// </summary>
        [Fact]
        public void 键列_列名与表达式必须恰择其一()
        {
            DdlIndex both = new DdlIndex { Name = "ix" };
            both.Columns.Add(new DdlIndexColumn { Name = "name", Expression = "lower(name)" });
            Assert.Throws<ArgumentException>(
                delegate { new PostgreSqlDialect().RenderCreateIndex(null, "t", both); });

            DdlIndex neither = new DdlIndex { Name = "ix" };
            neither.Columns.Add(new DdlIndexColumn());
            Assert.Throws<ArgumentException>(
                delegate { new PostgreSqlDialect().RenderCreateIndex(null, "t", neither); });

            DdlIndex blank = new DdlIndex { Name = "ix" };
            blank.Columns.Add(DdlIndexColumn.FromExpression("   "));
            Assert.Throws<ArgumentException>(
                delegate { new PostgreSqlDialect().RenderCreateIndex(null, "t", blank); });
        }

        /// <summary>
        /// 前缀长度必须是正整数，且不能与表达式并存。
        /// <para>
        /// <c>0</c> 或负数渲染成 <c>(0)</c> / <c>(-1)</c>，数据库报的是语法错 ——
        /// 报文指不出是哪一列漏填，所以在构建期拦。
        /// </para>
        /// </summary>
        [Fact]
        public void 前缀长度_必须为正且不与表达式并存()
        {
            DdlIndex zero = new DdlIndex { Name = "ix" };
            zero.Columns.Add(new DdlIndexColumn { Name = "name", PrefixLength = 0 });
            Assert.Throws<ArgumentException>(
                delegate { new MySqlDialect().RenderCreateIndex(null, "t", zero); });

            DdlIndex mixed = new DdlIndex { Name = "ix" };
            mixed.Columns.Add(new DdlIndexColumn
            {
                Expression = "lower(name)",
                PrefixLength = 10
            });
            Assert.Throws<ArgumentException>(
                delegate { new MySqlDialect().RenderCreateIndex(null, "t", mixed); });
        }

        // ───────────────────────── 夹具 ─────────────────────────

        private static DdlIndex ExpressionIndex()
        {
            DdlIndex index = new DdlIndex { Name = "ix" };
            index.Columns.Add(DdlIndexColumn.FromExpression("lower(name)"));
            return index;
        }

        private static DdlIndex PrefixIndex()
        {
            DdlIndex index = new DdlIndex { Name = "ix" };
            index.Columns.Add(new DdlIndexColumn { Name = "name", PrefixLength = 10 });
            return index;
        }
    }
}
