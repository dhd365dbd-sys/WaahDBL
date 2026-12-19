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
    /// <b>D387：库 / schema 作用域（建 / 删 schema、建 / 删库）</b>。
    /// <para>
    /// 五方言只有三家真的能做，另两家的拒绝理由都不同 —— 所以每条用例都写成
    /// 「支持的给黄金文本 + 不支持的必须抛」，只测支持侧会让「静默降级」永远绿。
    /// </para>
    /// <para>
    /// <b>本文件的判据来自真库探针</b>（2026-12-14，SS / PG / MySQL 实跑，Oracle / SQLite 无对象可探）：
    /// <c>DROP SCHEMA</c> 在 SS 报「because it is being referenced by object」、在 PG 报 <c>2BP01</c>
    /// （只有 <c>CASCADE</c> 才连带删）；MySQL 的库里<b>有表也照样删成功</b>
    /// —— 那一格就是「删命名空间」与「删整个库」不能混为一谈的依据。
    /// </para>
    /// <para>
    /// 列序与能力矩阵一致：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite。
    /// </para>
    /// </summary>
    public class DdlServerScopeTests
    {
        // ───────────────────── 建 schema ─────────────────────

        /// <summary>
        /// 建 schema：SS / PG 两家同形（<c>CREATE SCHEMA &lt;名&gt;</c>，只有引号风格不同）；
        /// MySQL 渲染成 <c>CREATE DATABASE</c>；Oracle / SQLite 构建期抛 <c>DDL.SCHEMA</c>。
        /// </summary>
        [Fact]
        public void 建schema_两家黄金文本_MySQL建库_两家构建期拒绝()
        {
            Assert.Equal("CREATE SCHEMA [dbo]", new SqlServerDialect().RenderCreateSchema("dbo"));
            Assert.Equal("CREATE SCHEMA \"s\"", new PostgreSqlDialect().RenderCreateSchema("s"));

            // MySQL 没有独立的 schema 层：SQL 文本必须如实说出「实际建的是库」，
            // 写成 CREATE SCHEMA 会让用户以为两者是不同东西（它们在本方言里是同一个对象）。
            string mySql = new MySqlDialect().RenderCreateSchema("s");
            Assert.Equal("CREATE DATABASE `s`", mySql);
            Assert.DoesNotContain("SCHEMA", mySql);

            WaahDBL.NotSupportedException oracle = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderCreateSchema("s"); });
            Assert.Equal("DDL.SCHEMA", oracle.Feature);

            WaahDBL.NotSupportedException sqlite = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderCreateSchema("s"); });
            Assert.Equal("DDL.SCHEMA", sqlite.Feature);
        }

        // ───────────────────── 删 schema ─────────────────────

        /// <summary>
        /// 删 schema：SS / PG 两家同形；<b>MySQL 构建期抛</b>（它的 <c>DROP SCHEMA</c> 等同
        /// <c>DROP DATABASE</c>，会连带删掉库内全部对象）；Oracle / SQLite 抛。
        /// <para>
        /// 这条是本文件的核心判据：把 MySQL 的 <c>RenderDropSchema</c> 改成直接渲染
        /// <c>DROP DATABASE</c> 时，<b>文本看起来完全正确、真库也真的成功</b> ——
        /// 只有这条断言会红。
        /// </para>
        /// </summary>
        [Fact]
        public void 删schema_两家黄金文本_MySQL不放大成删库_两家拒绝()
        {
            Assert.Equal("DROP SCHEMA [dbo]", new SqlServerDialect().RenderDropSchema("dbo"));
            Assert.Equal("DROP SCHEMA \"s\"", new PostgreSqlDialect().RenderDropSchema("s"));

            WaahDBL.NotSupportedException mySql = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new MySqlDialect().RenderDropSchema("s"); });
            Assert.Equal("DDL.SCHEMA", mySql.Feature);

            // 报文必须指出「替代出口」——只说「不支持」，用户会以为没有别的写法。
            Assert.Contains("DropDatabase", mySql.Message);

            Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderDropSchema("s"); }).Feature);
            Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderDropSchema("s"); }).Feature);
        }

        // ───────────────────── 建库 ─────────────────────

        /// <summary>
        /// 建库：三家同形（只有引号风格不同）；Oracle / SQLite 抛 <c>DDL.DATABASE</c>。
        /// </summary>
        [Fact]
        public void 建库_三家黄金文本_两家构建期拒绝()
        {
            Assert.Equal("CREATE DATABASE [app]", new SqlServerDialect().RenderCreateDatabase("app"));
            Assert.Equal("CREATE DATABASE \"app\"", new PostgreSqlDialect().RenderCreateDatabase("app"));
            Assert.Equal("CREATE DATABASE `app`", new MySqlDialect().RenderCreateDatabase("app"));

            WaahDBL.NotSupportedException oracle = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderCreateDatabase("app"); });
            Assert.Equal("DDL.DATABASE", oracle.Feature);

            // Oracle 的 CREATE DATABASE 是整实例初始化 —— 报文必须说清「不是普通连接能做的事」，
            // 否则用户会以为是缺个参数。
            Assert.Contains("SYSDBA", oracle.Message);

            WaahDBL.NotSupportedException sqlite = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderCreateDatabase("app"); });
            Assert.Equal("DDL.DATABASE", sqlite.Feature);
            Assert.Contains("连接串", sqlite.Message);
        }

        // ───────────────────── 删库 ─────────────────────

        /// <summary>删库：三家同形；Oracle / SQLite 抛 <c>DDL.DATABASE</c>。</summary>
        [Fact]
        public void 删库_三家黄金文本_两家构建期拒绝()
        {
            Assert.Equal("DROP DATABASE [app]", new SqlServerDialect().RenderDropDatabase("app"));
            Assert.Equal("DROP DATABASE \"app\"", new PostgreSqlDialect().RenderDropDatabase("app"));
            Assert.Equal("DROP DATABASE `app`", new MySqlDialect().RenderDropDatabase("app"));

            Assert.Equal("DDL.DATABASE", Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new OracleDialect().RenderDropDatabase("app"); }).Feature);

            WaahDBL.NotSupportedException sqlite = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderDropDatabase("app"); });
            Assert.Equal("DDL.DATABASE", sqlite.Feature);
            Assert.Contains("-wal", sqlite.Message);
        }

        /// <summary>
        /// <b>MySQL 的 schema 与 database 是两个名字同一个对象</b>：建的两个出口必须给出同一句
        /// <c>CREATE DATABASE</c>，删的两个出口却只有 <c>DropDatabase</c> 能过。
        /// <para>
        /// 这条锁的是「对称性」：如果哪天有人给 <c>RenderDropSchema</c>「补」上实现让它能跑，
        /// 那 <c>CreateSchema</c> / <c>DropSchema</c> 就成了「建的是库、删的也是库」的陷阱 ——
        /// 用户以为在建命名空间，其实在建库；以为在删命名空间，其实在删库。
        /// </para>
        /// </summary>
        [Fact]
        public void MySQL的schema就是库_建的两个出口同形_删的两个出口不对称()
        {
            MySqlDialect dialect = new MySqlDialect();

            Assert.Equal(dialect.RenderCreateDatabase("app"), dialect.RenderCreateSchema("app"));
            Assert.Throws<WaahDBL.NotSupportedException>(delegate { dialect.RenderDropSchema("app"); });
            Assert.Equal("DROP DATABASE `app`", dialect.RenderDropDatabase("app"));
        }

        // ───────────────────── 构建期校验（builder 一层） ─────────────────────

        /// <summary>
        /// 名字校验：空 / 空白 / 带 <c>.</c> 都在构建期拒。
        /// <para>
        /// <b>带点必须拒的理由</b>：<c>CREATE SCHEMA a.b</c> 在任何方言里都不是「建 a 下的 b」，
        /// 而是语法错（SS 102 / PG syntax error）—— 让它在发送后才报错，报文指不出是名字写错了。
        /// </para>
        /// <para>
        /// <b>只拦形态、不拦长度</b>：各家的上限不同（Oracle 30 / PG 63 / MySQL 64 / SS 128），
        /// 写死一个数字会在别的方言上误杀；长度交给执行期（报文里带着名字）。
        /// </para>
        /// </summary>
        [Fact]
        public void 名字校验_空_空白_带点_构建期拒绝()
        {
            SqlServerDialect dialect = new SqlServerDialect();

            Assert.Equal("name", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSchema(dialect, null); }).ParamName);
            Assert.Equal("name", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSchema(dialect, string.Empty); }).ParamName);
            Assert.Contains("空白", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.DropSchema(dialect, "   "); }).Message);
            Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateSchema(dialect, "a.b"); }).Message);

            Assert.Equal("name", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateDatabase(dialect, null); }).ParamName);
            Assert.Contains("空白", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.CreateDatabase(dialect, "  "); }).Message);
            Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                delegate { DdlStatementBuilder.DropDatabase(dialect, "a.b"); }).Message);
        }

        /// <summary>
        /// <b>四个出口共用同一份校验</b>：只给 <c>CreateSchema</c> 加校验、
        /// <c>DropSchema</c> 漏掉，就会出现「建得进、删不掉」的半截入口。
        /// <para>
        /// 这里对四个 builder 各用一次非法名字 —— 四条断言缺一不可，
        /// 因为「修了被指出的那一个」正是 P-01 的形状。
        /// </para>
        /// </summary>
        [Fact]
        public void 四个出口共用同一份名字校验()
        {
            SqlServerDialect dialect = new SqlServerDialect();

            Assert.Throws<ArgumentException>(delegate { DdlStatementBuilder.CreateSchema(dialect, "a.b"); });
            Assert.Throws<ArgumentException>(delegate { DdlStatementBuilder.DropSchema(dialect, "a.b"); });
            Assert.Throws<ArgumentException>(delegate { DdlStatementBuilder.CreateDatabase(dialect, "a.b"); });
            Assert.Throws<ArgumentException>(delegate { DdlStatementBuilder.DropDatabase(dialect, "a.b"); });
        }

        /// <summary>
        /// 名字里的引号必须被引用语法消化掉，而不是原样拼进 SQL。
        /// <para>
        /// 这条咬「有人为了支持「名里有空格」改成字符串拼接」：三家的转义规则不同
        /// （<c>]]</c> / <c>""</c> / <c>``</c>），手拼会漏其中一家。
        /// </para>
        /// </summary>
        [Fact]
        public void 名字里的引号走引用语法()
        {
            Assert.Equal("CREATE SCHEMA [we]]ird]", new SqlServerDialect().RenderCreateSchema("we]ird"));
            Assert.Equal("CREATE SCHEMA \"we\"\"ird\"", new PostgreSqlDialect().RenderCreateSchema("we\"ird"));
            Assert.Equal("CREATE DATABASE `we``ird`", new MySqlDialect().RenderCreateDatabase("we`ird"));
        }
    }
}
