using System;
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
    /// <b>D384：序列族（建 / 改 / 删 / 取值）</b>。
    /// <para>
    /// 序列只有三家有（SQL Server / PostgreSQL / Oracle），MySQL 与 SQLite
    /// 四条语句全部构建期抛 <c>DDL.SEQUENCE</c>。所以每条用例都写成
    /// 「支持的给黄金文本 + 不支持的必须抛」两半 —— 只测支持侧会让
    /// 「静默忽略」永远绿。
    /// </para>
    /// <para>
    /// <b>本文件的判据来自真库探针</b>（2026-12-12，五引擎实跑），不是来自文档：
    /// <c>CACHE 1</c> 在 Oracle 报 <c>ORA-04010</c>、<c>NO CACHE</c> 在 PostgreSQL 报 42601、
    /// Oracle 的重启是 <c>RESTART START WITH</c>（写成 <c>RESTART WITH</c> 报 ORA-00933）。
    /// </para>
    /// <para>
    /// 列序与能力矩阵一致：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite。
    /// </para>
    /// </summary>
    public class DdlSequenceTests
    {
        // ───────────────────── 建序列 ─────────────────────

        /// <summary>
        /// 建序列：三家黄金文本，MySQL / SQLite 构建期拒绝。
        /// <para>
        /// 差异只在两处：<b>不循环的拼写</b>（<c>NO CYCLE</c> 两个词 / Oracle 的
        /// <c>NOCYCLE</c> 一个词）与<b>名字的限定</b>（Oracle 把 schema 与表名折叠成一个标识符）。
        /// </para>
        /// </summary>
        [Fact]
        public void 建序列_三家黄金文本_MySQL与SQLite构建期拒绝()
        {
            Assert.Equal(
                "CREATE SEQUENCE [dbo].[seq_ord] START WITH 5 INCREMENT BY 2 MINVALUE 1 MAXVALUE 1000 CACHE 3 NO CYCLE",
                new SqlServerDialect().RenderCreateSequence(Full("dbo")));
            Assert.Equal(
                "CREATE SEQUENCE \"s\".\"seq_ord\" START WITH 5 INCREMENT BY 2 MINVALUE 1 MAXVALUE 1000 CACHE 3 NO CYCLE",
                new PostgreSqlDialect().RenderCreateSequence(Full("s")));

            WaahDBL.NotSupportedException mysql = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderCreateSequence(Full(null)); });
            Assert.Equal("DDL.SEQUENCE", mysql.Feature);

            // Oracle 的限定名与另外两家同形（两层引用标识符）—— 渲染统一走
            // QualifiedTableName.Render，方言差异只在不循环的拼写（NOCYCLE）上。
            Assert.Equal(
                "CREATE SEQUENCE \"s\".\"seq_ord\" START WITH 5 INCREMENT BY 2 MINVALUE 1 MAXVALUE 1000 CACHE 3 NOCYCLE",
                new OracleDialect().RenderCreateSequence(Full("s")));

            WaahDBL.NotSupportedException sqlite = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderCreateSequence(Full(null)); });
            Assert.Equal("DDL.SEQUENCE", sqlite.Feature);
        }

        /// <summary>
        /// <c>Cycle = true</c> 与「一个子句都不给」两种极端：前者三家都要出现循环子句，
        /// 后者<b>只留 <c>CREATE SEQUENCE &lt;名&gt;</c> + 循环子句</b>，
        /// 绝不能渲染出 <c>START WITH</c> 的空值（那会拼出 <c>START WITH  INCREMENT BY</c>）。
        /// </summary>
        [Fact]
        public void 建序列_循环与全默认()
        {
            DdlSequence cycle = new DdlSequence();
            cycle.Name = "seq_cycle";
            cycle.Cycle = true;

            Assert.Equal("CREATE SEQUENCE [seq_cycle] CYCLE",
                new SqlServerDialect().RenderCreateSequence(cycle));
            Assert.Equal("CREATE SEQUENCE \"seq_cycle\" CYCLE",
                new PostgreSqlDialect().RenderCreateSequence(cycle));
            Assert.Equal("CREATE SEQUENCE \"seq_cycle\" CYCLE",
                new OracleDialect().RenderCreateSequence(cycle));

            DdlSequence bare = new DdlSequence();
            bare.Name = "seq_bare";

            // 三个可空值都不给 ⇒ 不能出现任何 START WITH / INCREMENT BY / MINVALUE / MAXVALUE / CACHE
            string sql = new PostgreSqlDialect().RenderCreateSequence(bare);
            Assert.Equal("CREATE SEQUENCE \"seq_bare\" NO CYCLE", sql);
            Assert.DoesNotContain("START WITH", sql);
            Assert.DoesNotContain("CACHE", sql);
        }

        /// <summary>
        /// Oracle 的缓存下限是 2：<c>CACHE 1</c> 真库报 <c>ORA-04010</c>，
        /// 所以在构建期就拒，不留给运行期。
        /// </summary>
        [Fact]
        public void 建序列_Oracle缓存1构建期拒绝()
        {
            DdlSequence seq = new DdlSequence();
            seq.Name = "seq_cache1";
            seq.Cache = 1;

            ArgumentException ex = Assert.Throws<ArgumentException>(
                delegate { new OracleDialect().RenderCreateSequence(seq); });
            Assert.Contains("ORA-04010", ex.Message);

            // 另外两家对 CACHE 1 都能跑（真库实测），所以它们不该抛。
            Assert.EndsWith(" CACHE 1 NO CYCLE", new SqlServerDialect().RenderCreateSequence(seq));
            Assert.EndsWith(" CACHE 1 NO CYCLE", new PostgreSqlDialect().RenderCreateSequence(seq));
        }

        // ───────────────────── 改序列 ─────────────────────

        /// <summary>
        /// 改序列：三项各一条语句；<b>Oracle 的重启是 <c>RESTART START WITH</c></b>。
        /// <para>
        /// 这条咬的是「三家共用一个重启模板」：把 Oracle 也写成 <c>RESTART WITH</c>
        /// 时前两家照样绿，只有 Oracle 真库报 <c>ORA-00933</c> ——
        /// 而 00933 的报文指不出缺了 <c>START</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 改序列_三家黄金文本_Oracle重启是RESTART_START_WITH()
        {
            DdlSequenceAlter alter = new DdlSequenceAlter();
            alter.Name = "seq_ord";
            alter.RestartWith = 100;
            alter.IncrementBy = 3;
            alter.Cache = 5;

            DdlSequenceAlter sqlServer = new DdlSequenceAlter();
            sqlServer.Name = "seq_ord";
            sqlServer.Schema = "dbo";
            sqlServer.RestartWith = 100;
            sqlServer.IncrementBy = 3;
            sqlServer.Cache = 5;

            string[] ss = ToArray(new SqlServerDialect().RenderAlterSequence(sqlServer));
            Assert.Equal(3, ss.Length);
            Assert.Equal("ALTER SEQUENCE [dbo].[seq_ord] RESTART WITH 100", ss[0]);
            Assert.Equal("ALTER SEQUENCE [dbo].[seq_ord] INCREMENT BY 3", ss[1]);
            Assert.Equal("ALTER SEQUENCE [dbo].[seq_ord] CACHE 5", ss[2]);

            DdlSequenceAlter pg = new DdlSequenceAlter();
            pg.Name = "seq_ord";
            pg.Schema = "s";
            pg.RestartWith = 100;

            string[] postgre = ToArray(new PostgreSqlDialect().RenderAlterSequence(pg));
            Assert.Single(postgre);
            Assert.Equal("ALTER SEQUENCE \"s\".\"seq_ord\" RESTART WITH 100", postgre[0]);

            string[] oracle = ToArray(new OracleDialect().RenderAlterSequence(alter));
            Assert.Equal(3, oracle.Length);
            Assert.Equal("ALTER SEQUENCE \"seq_ord\" RESTART START WITH 100", oracle[0]);
            Assert.DoesNotContain("RESTART WITH", oracle[0]);
            Assert.Equal("ALTER SEQUENCE \"seq_ord\" INCREMENT BY 3", oracle[1]);
            Assert.Equal("ALTER SEQUENCE \"seq_ord\" CACHE 5", oracle[2]);

            Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderAlterSequence(alter); }).Feature);
            Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderAlterSequence(alter); }).Feature);
        }

        // ───────────────────── 删序列 / 取值 ─────────────────────

        /// <summary>删序列三家同一句法；取值三家三种写法。</summary>
        [Fact]
        public void 删序列与取值_三家黄金文本()
        {
            Assert.Equal("DROP SEQUENCE [dbo].[seq_ord]",
                new SqlServerDialect().RenderDropSequence("dbo", "seq_ord"));
            Assert.Equal("DROP SEQUENCE \"s\".\"seq_ord\"",
                new PostgreSqlDialect().RenderDropSequence("s", "seq_ord"));
            Assert.Equal("DROP SEQUENCE \"seq_ord\"",
                new OracleDialect().RenderDropSequence(null, "seq_ord"));

            Assert.Equal("SELECT NEXT VALUE FOR [dbo].[seq_ord]",
                new SqlServerDialect().RenderSequenceNextValue("dbo", "seq_ord"));

            // PG 的 nextval 收的是 regclass（字符串）：标识符先引用，再包进单引号字面量。
            Assert.Equal("SELECT nextval('\"s\".\"seq_ord\"')",
                new PostgreSqlDialect().RenderSequenceNextValue("s", "seq_ord"));

            Assert.Equal("SELECT \"seq_ord\".NEXTVAL FROM DUAL",
                new OracleDialect().RenderSequenceNextValue(null, "seq_ord"));

            Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderDropSequence(null, "seq_ord"); }).Feature);
            Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderSequenceNextValue(null, "seq_ord"); }).Feature);
        }

        // ───────────────────── 构建期校验（builder 一层） ─────────────────────

        /// <summary>
        /// 定义错误必须在构建期拦：空名 / 步长 0 / 缓存 0 / MinValue &gt; MaxValue /
        /// StartWith 越界 / 改序列一项都不给。
        /// <para>
        /// <b>这些不是「数据库也会报」所以可以不拦</b>：数据库报的是 1064 / ORA-00933 一类
        /// 语法错，报文里看不到是自己漏填了哪个属性。
        /// </para>
        /// </summary>
        [Fact]
        public void 序列定义_构建期校验()
        {
            SqlServerDialect dialect = new SqlServerDialect();

            Assert.Equal("sequence", Assert.Throws<ArgumentNullException>(
                delegate { DdlStatementBuilder.CreateSequence(dialect, null); }).ParamName);

            DdlSequence noName = new DdlSequence();
            Assert.Equal("sequence", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSequence(dialect, noName); }).ParamName);

            DdlSequence zeroStep = new DdlSequence();
            zeroStep.Name = "seq_zero";
            zeroStep.IncrementBy = 0;
            Assert.Contains("不能为 0", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSequence(dialect, zeroStep); }).Message);

            DdlSequence badCache = new DdlSequence();
            badCache.Name = "seq_cache0";
            badCache.Cache = 0;
            Assert.Contains("Cache 必须", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSequence(dialect, badCache); }).Message);

            DdlSequence badRange = new DdlSequence();
            badRange.Name = "seq_range";
            badRange.MinValue = 10;
            badRange.MaxValue = 1;
            Assert.Contains("大于 MaxValue", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSequence(dialect, badRange); }).Message);

            DdlSequence badStart = new DdlSequence();
            badStart.Name = "seq_start";
            badStart.MinValue = 10;
            badStart.StartWith = 1;
            Assert.Contains("小于 MinValue", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSequence(dialect, badStart); }).Message);

            DdlSequence badStartHigh = new DdlSequence();
            badStartHigh.Name = "seq_start_high";
            badStartHigh.MaxValue = 10;
            badStartHigh.StartWith = 100;
            Assert.Contains("大于 MaxValue", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSequence(dialect, badStartHigh); }).Message);

            Assert.Equal("alter", Assert.Throws<ArgumentNullException>(
                delegate { DdlStatementBuilder.AlterSequence(dialect, null); }).ParamName);

            DdlSequenceAlter empty = new DdlSequenceAlter();
            empty.Name = "seq_ord";
            Assert.Contains("至少要给", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.AlterSequence(dialect, empty); }).Message);

            DdlSequenceAlter zeroStepAlter = new DdlSequenceAlter();
            zeroStepAlter.Name = "seq_ord";
            zeroStepAlter.IncrementBy = 0;
            Assert.Contains("不能为 0", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.AlterSequence(dialect, zeroStepAlter); }).Message);

            Assert.Equal("sequenceName", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.DropSequence(dialect, null, string.Empty); }).ParamName);
            Assert.Equal("sequenceName", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.SequenceNextValue(dialect, null, null); }).ParamName);
        }

        /// <summary>
        /// 取值与删序列<b>共用同一份名字校验</b>（<c>RequireSequenceName</c>）：
        /// 只改一处另一处漏，就会出现「能建不能删」或「删得掉却取不到值」。
        /// </summary>
        [Fact]
        public void 序列名校验_共用一份()
        {
            OracleDialect oracle = new OracleDialect();

            Assert.Contains("序列名不能为空", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.DropSequence(oracle, "s", string.Empty); }).Message);
            Assert.Contains("序列名不能为空", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.SequenceNextValue(oracle, "s", string.Empty); }).Message);
        }

        private static DdlSequence Full(string schema)
        {
            DdlSequence seq = new DdlSequence();
            seq.Schema = schema;
            seq.Name = "seq_ord";
            seq.StartWith = 5;
            seq.IncrementBy = 2;
            seq.MinValue = 1;
            seq.MaxValue = 1000;
            seq.Cache = 3;
            return seq;
        }

        private static string[] ToArray(System.Collections.Generic.IList<string> list)
        {
            string[] result = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                result[i] = list[i];
            }

            return result;
        }
    }
}
