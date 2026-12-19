using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// 序列族的<b>门面层</b>判据（D384）。
    /// <para>
    /// <b>为什么另开一个文件</b>：<see cref="DdlSequenceTests"/> 直连方言渲染器，
    /// 而「序列名不能为空」「一项都不给」在 <c>DdlStatementBuilder</c> 里 ——
    /// 那是执行门面与脚本门面、同步与异步共用的一层；只测渲染器走不到。
    /// </para>
    /// <para>
    /// 这里一律走 <c>db.Ddl.Script</c>（只生成文本、不连库）。
    /// 唯一碰执行门面的两处是「MySQL / SQLite 必须在<b>构建期</b>抛」——
    /// 那两条断言恰好证明「拒绝发生在发送之前」，所以不需要数据库。
    /// </para>
    /// </summary>
    public class DdlSequenceFacadeTests
    {
        /// <summary>
        /// 脚本门面与渲染器<b>必须同形</b>：脚本出口只是「加一层校验再转调」。
        /// <para>
        /// 这条咬的是「脚本门面自己拼了一份」：那种分支不会跟着渲染器一起改，
        /// 于是 <c>db.Ddl</c> 与 <c>db.Ddl.Script</c> 对同一个定义给出不同 SQL
        /// （P-01 的典型形态）。
        /// </para>
        /// </summary>
        [Fact]
        public void 序列_脚本门面与渲染器同形()
        {
            Assert.Equal(
                "CREATE SEQUENCE [dbo].[seq_ord] START WITH 5 CACHE 3 NO CYCLE",
                Script(0).CreateSequence(Seq("dbo"))[0]);
            Assert.Equal(
                "CREATE SEQUENCE \"s\".\"seq_ord\" START WITH 5 CACHE 3 NO CYCLE",
                Script(1).CreateSequence(Seq("s"))[0]);
            Assert.Equal(
                "CREATE SEQUENCE \"s\".\"seq_ord\" START WITH 5 CACHE 3 NOCYCLE",
                Script(3).CreateSequence(Seq("s"))[0]);

            Assert.Equal(
                "ALTER SEQUENCE [dbo].[seq_ord] RESTART WITH 100",
                Script(0).AlterSequence(Alter("dbo"))[0]);
            Assert.Equal(
                "ALTER SEQUENCE \"seq_ord\" RESTART START WITH 100",
                Script(3).AlterSequence(Alter(null))[0]);

            Assert.Equal("DROP SEQUENCE [dbo].[seq_ord]", Script(0).DropSequence("seq_ord", "dbo")[0]);
            Assert.Equal("DROP SEQUENCE \"seq_ord\"", Script(3).DropSequence("seq_ord")[0]);

            Assert.Equal("SELECT NEXT VALUE FOR [dbo].[seq_ord]",
                Script(0).SequenceNextValue("seq_ord", "dbo")[0]);
            Assert.Equal("SELECT nextval('\"s\".\"seq_ord\"')",
                Script(1).SequenceNextValue("seq_ord", "s")[0]);
            Assert.Equal("SELECT \"seq_ord\".NEXTVAL FROM DUAL",
                Script(3).SequenceNextValue("seq_ord")[0]);
        }

        /// <summary>
        /// MySQL 与 SQLite 在<b>执行门面</b>上也必须是构建期抛（<c>DDL.SEQUENCE</c>）——
        /// 拒绝发生在渲染阶段、发语句之前，所以不连库也能断言。
        /// </summary>
        [Fact]
        public void 序列_MySQL与SQLite执行门面构建期拒绝()
        {
            using (WaahDBLContext mysql = CreateContext(2))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { mysql.Ddl.CreateSequence(Seq(null)); });
                Assert.Equal("DDL.SEQUENCE", ex.Feature);
                Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { mysql.Ddl.AlterSequence(Alter(null)); }).Feature);
                Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { mysql.Ddl.DropSequence("seq_ord"); }).Feature);
                Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { mysql.Ddl.SequenceNextValue("seq_ord"); }).Feature);
            }

            using (WaahDBLContext sqlite = CreateContext(4))
            {
                Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { sqlite.Ddl.CreateSequence(Seq(null)); }).Feature);
                Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { sqlite.Ddl.SequenceNextValue("seq_ord"); }).Feature);
            }
        }

        /// <summary>
        /// 空名 / 空定义必须在<b>两个门面</b>都抛，且报文一致 ——
        /// 只在一个门面校验会出现「脚本能生成、执行能发出」的半截入口。
        /// </summary>
        [Fact]
        public void 序列_两个门面同一份校验()
        {
            Assert.Equal("sequence", Assert.Throws<ArgumentNullException>(
                delegate { Script(0).CreateSequence(null); }).ParamName);
            Assert.Equal("alter", Assert.Throws<ArgumentNullException>(
                delegate { Script(0).AlterSequence(null); }).ParamName);

            DdlSequence noName = new DdlSequence();
            Assert.Contains("序列名不能为空", Assert.Throws<ArgumentException>(
                delegate { Script(0).CreateSequence(noName); }).Message);

            DdlSequenceAlter empty = new DdlSequenceAlter();
            empty.Name = "seq_ord";
            Assert.Contains("至少要给", Assert.Throws<ArgumentException>(
                delegate { Script(0).AlterSequence(empty); }).Message);

            Assert.Contains("序列名不能为空", Assert.Throws<ArgumentException>(
                delegate { Script(0).DropSequence(string.Empty); }).Message);
            Assert.Contains("序列名不能为空", Assert.Throws<ArgumentException>(
                delegate { Script(0).SequenceNextValue(null); }).Message);
        }

        private static DdlSequence Seq(string schema)
        {
            DdlSequence seq = new DdlSequence();
            seq.Schema = schema;
            seq.Name = "seq_ord";
            seq.StartWith = 5;
            seq.Cache = 3;
            return seq;
        }

        private static DdlSequenceAlter Alter(string schema)
        {
            DdlSequenceAlter alter = new DdlSequenceAlter();
            alter.Schema = schema;
            alter.Name = "seq_ord";
            alter.RestartWith = 100;
            return alter;
        }

        private static DdlScriptApi Script(int dialectIndex)
        {
            return CreateContext(dialectIndex).Ddl.Script;
        }

        private static WaahDBLContext CreateContext(int dialectIndex)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            switch (dialectIndex)
            {
                case 0:
                    options.Dialect = new SqlServerDialect();
                    break;
                case 1:
                    options.Dialect = new PostgreSqlDialect();
                    break;
                case 2:
                    options.Dialect = new MySqlDialect();
                    break;
                case 3:
                    options.Dialect = new OracleDialect();
                    break;
                default:
                    options.Dialect = new SqliteDialect();
                    break;
            }

            return new WaahDBLContext(options);
        }
    }
}
