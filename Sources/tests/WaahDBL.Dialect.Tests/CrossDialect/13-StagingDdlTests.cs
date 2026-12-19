using System.Collections.Generic;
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
    /// <summary>
    /// <b>Upsert 的 staging 建表 SQL：五方言都必须「按插入列建窄表」</b>（D308）。
    /// <para>
    /// <b>为什么要有这一组</b>：D308 的缺陷是 SQL Server 用了
    /// <c>SELECT TOP 0 * INTO #t FROM target</c> —— 忽略 <c>columns</c> 参数、复制全部列。
    /// 它之所以能活到今天，是因为**没有任何用例断言过这个 SQL 长什么样**：
    /// 真库用例只看结果（插入/更新成功），而四家里只有 SS 走 <c>SELECT INTO</c>，
    /// MySQL / Oracle / PG 的注释里甚至写着「规避 <c>AS SELECT *</c> 复制元数据的问题」——
    /// 也就是说 <b>另外三家早就知道这个坑，却没有一条用例钉住它</b>。
    /// </para>
    /// <para>
    /// 断言口径（三件事，不是逐字比对）：① 每个插入列都出现在 DDL 里；
    /// ② 不含 <c>*</c>；③ 不是 <c>AS SELECT</c> / <c>SELECT INTO</c> 那种「整表复制」形态
    /// （SS 的 <c>SELECT INTO</c> 例外 —— 它必须带显式列清单，见下）。
    /// </para>
    /// </summary>
    public class StagingDdlTests
    {
        [Table("t_staging_probe")]
        public class StagingProbe
        {
            // ★ 属性名**就是**列名：`ColumnInfo.ForProjection` 的契约是「列名 = 属性名」
            //   （它不读 [Column(Name)] —— 投影类型本来也没有实体特性）。
            //   生产路径传进方言的是实体元数据的 ColumnName（"lot_no"），这里必须造出同样的输入。
            [Column(IsPrimary = true, Length = 50)]
            public string lot_no { get; set; }

            [Column]
            public int seq { get; set; }
        }

        private static IList<ColumnInfo> Columns()
        {
            return new List<ColumnInfo>
            {
                ColumnInfo.ForProjection(typeof(StagingProbe).GetProperty("lot_no")),
                ColumnInfo.ForProjection(typeof(StagingProbe).GetProperty("seq"))
            };
        }

        /// <summary>三件共性断言（五方言共用）。</summary>
        private static void AssertNarrow(string ddl)
        {
            Assert.Contains("lot_no", ddl);
            Assert.Contains("seq", ddl);

            // ★ 核心：不能是「复制全部列」。
            Assert.DoesNotContain("*", ddl);

            // 「ASH SELECT」不存在，这里查两种整表复制形态（SS 的 SELECT INTO 由下一条精确断言覆盖）。
            Assert.DoesNotContain("AS SELECT", ddl, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// <b>SQL Server</b>：<c>SELECT TOP 0 &lt;插入列&gt; INTO #stg FROM target</c>。
        /// <para>
        /// 这里保留<b>精确</b>断言：它是唯一用 <c>SELECT INTO</c> 的方言，
        /// 而「带不带列清单」正是 D308 的缺陷点，模糊断言钉不住。
        /// </para>
        /// </summary>
        [Fact]
        public void SqlServer_建staging表_只复制插入列()
        {
            SqlServerDialect dialect = new SqlServerDialect();

            string ddl = dialect.RenderCreateStagingTable("[dbo].[t]", "#stg", Columns());

            Assert.Equal("SELECT TOP 0 [lot_no], [seq] INTO [#stg] FROM [dbo].[t]", ddl);
        }

        /// <summary><b>PostgreSQL</b>：<c>CREATE TEMP TABLE … (列 类型, …)</c> —— 显式列定义。</summary>
        [Fact]
        public void PostgreSql_建staging表_按列定义()
        {
            PostgreSqlDialect dialect = new PostgreSqlDialect();

            string ddl = ((IUpsertBulkDialect)dialect).RenderCreateStagingTable("[dbo].[t]", "stg", Columns());

            AssertNarrow(ddl);
            Assert.Contains("TEMP TABLE", ddl, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary><b>MySQL</b>：<c>CREATE TEMPORARY TABLE … (列 类型, …)</c> —— 显式列定义。</summary>
        [Fact]
        public void MySql_建staging表_按列定义()
        {
            MySqlDialect dialect = new MySqlDialect();

            string ddl = ((IUpsertBulkDialect)dialect).RenderCreateStagingTable("[dbo].[t]", "stg", Columns());

            AssertNarrow(ddl);
            Assert.Contains("TEMPORARY TABLE", ddl, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary><b>Oracle</b>：<c>CREATE GLOBAL TEMPORARY TABLE … (列 类型, …)</c>。</summary>
        [Fact]
        public void Oracle_建staging表_按列定义()
        {
            OracleDialect dialect = new OracleDialect();

            string ddl = ((IUpsertBulkDialect)dialect).RenderCreateStagingTable("[dbo].[t]", "stg", Columns());

            AssertNarrow(ddl);
            Assert.Contains("GLOBAL TEMPORARY TABLE", ddl, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// <b>SQLite 不实现该通道</b>：<c>dialect as IUpsertBulkDialect == null</c>。
        /// <para>
        /// 这里断言的是<b>接口实现与否</b>，不是 SQL —— SQLite 既无驱动级灌数也无临时表两件套，
        /// 核心层据此在构建期抛可读报文（另一条用例钉住那段报文）。
        /// </para>
        /// </summary>
        [Fact]
        public void Sqlite_不实现临时表批量通道()
        {
            SqliteDialect dialect = new SqliteDialect();

            // ★ 走 object 再转：SqliteDialect 是 sealed 且**未**实现该接口，
            //   直接 `dialect as IUpsertBulkDialect` 会被编译器判为 CS0039（不可能成功）。
            object boxed = dialect;

            Assert.Null(boxed as IUpsertBulkDialect);
        }
    }
}
