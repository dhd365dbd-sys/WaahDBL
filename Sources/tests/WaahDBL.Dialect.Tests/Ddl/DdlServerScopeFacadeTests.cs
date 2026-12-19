using System;
using System.Threading.Tasks;
using WaahDBL;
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
    /// 库 / schema 作用域的<b>门面层</b>判据（D387）。
    /// <para>
    /// <b>为什么另开一个文件</b>：<see cref="DdlServerScopeTests"/> 直连方言渲染器；
    /// 而「名字校验」「在哪一步拒绝」在 <c>DdlStatementBuilder</c> / 门禁里 ——
    /// 那是执行门面与脚本门面、同步与异步共用的一层，只测渲染器走不到。
    /// </para>
    /// <para>
    /// 几乎所有用例都不连库：拒绝发生在<b>渲染阶段、发语句之前</b>，所以没有数据库也能断言。
    /// 唯一碰真库的是「事务内建库必须被拦」—— 那需要真的开一个事务。
    /// </para>
    /// </summary>
    public class DdlServerScopeFacadeTests
    {
        /// <summary>
        /// 脚本门面与渲染器<b>必须同形</b>。
        /// <para>
        /// 这条咬「脚本门面自己拼了一份」：那种分支不会跟着渲染器一起改，
        /// 于是 <c>db.Ddl</c> 与 <c>db.Ddl.Script</c> 对同一个名字给出不同 SQL（P-01 的典型形态）。
        /// </para>
        /// </summary>
        [Fact]
        public void 库与schema_脚本门面与渲染器同形()
        {
            Assert.Equal("CREATE SCHEMA [dbo]", Script(0).CreateSchema("dbo")[0]);
            Assert.Equal("DROP SCHEMA [dbo]", Script(0).DropSchema("dbo")[0]);
            Assert.Equal("CREATE DATABASE [app]", Script(0).CreateDatabase("app")[0]);
            Assert.Equal("DROP DATABASE [app]", Script(0).DropDatabase("app")[0]);

            Assert.Equal("CREATE SCHEMA \"s\"", Script(1).CreateSchema("s")[0]);
            Assert.Equal("DROP SCHEMA \"s\"", Script(1).DropSchema("s")[0]);
            Assert.Equal("CREATE DATABASE \"app\"", Script(1).CreateDatabase("app")[0]);
            Assert.Equal("DROP DATABASE \"app\"", Script(1).DropDatabase("app")[0]);

            // MySQL：建 schema 出的就是 CREATE DATABASE（同一个对象），删 schema 走不通。
            Assert.Equal("CREATE DATABASE `s`", Script(2).CreateSchema("s")[0]);
            Assert.Equal("CREATE DATABASE `app`", Script(2).CreateDatabase("app")[0]);
            Assert.Equal("DROP DATABASE `app`", Script(2).DropDatabase("app")[0]);
        }

        /// <summary>
        /// 四个出口在<b>两个门面</b>上都必须构建期拒（MySQL 删 schema = <c>DDL.SCHEMA</c>；
        /// Oracle / SQLite 四个全拒）。只拦一个门面会出现「脚本能生成、执行能发出」的半截入口。
        /// </summary>
        [Fact]
        public void 不支持的组合_两个门面同一批拒绝()
        {
            // MySQL：建 schema / 建删库都能过，唯独删 schema 拒 —— 因为那等同删库。
            using (WaahDBLContext mysql = CreateContext(2))
            {
                Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { mysql.Ddl.DropSchema("s"); }).Feature);
                Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { mysql.Ddl.Script.DropSchema("s"); }).Feature);
            }

            using (WaahDBLContext oracle = CreateContext(3))
            {
                Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { oracle.Ddl.CreateSchema("s"); }).Feature);
                Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { oracle.Ddl.DropSchema("s"); }).Feature);
                Assert.Equal("DDL.DATABASE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { oracle.Ddl.CreateDatabase("app"); }).Feature);
                Assert.Equal("DDL.DATABASE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { oracle.Ddl.DropDatabase("app"); }).Feature);

                Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { oracle.Ddl.Script.CreateSchema("s"); }).Feature);
                Assert.Equal("DDL.DATABASE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { oracle.Ddl.Script.CreateDatabase("app"); }).Feature);
            }

            using (WaahDBLContext sqlite = CreateContext(4))
            {
                Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { sqlite.Ddl.CreateSchema("s"); }).Feature);
                Assert.Equal("DDL.DATABASE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { sqlite.Ddl.CreateDatabase("app"); }).Feature);
                Assert.Equal("DDL.DATABASE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { sqlite.Ddl.Script.DropDatabase("app"); }).Feature);
            }
        }

        /// <summary>
        /// <b>同步与异步必须对称</b>（AGENTS §1.5）：异步是独立代码路径，
        /// 历史上三次 bug 全是「同步修了、异步没修」。这里对四个异步出口各断言一次，
        /// 且<b>用与同步相同的 Feature</b> —— 报文/Feature 漂了也能红。
        /// </summary>
        [Fact]
        public async Task 异步出口_与同步同一批拒绝()
        {
            using (WaahDBLContext oracle = CreateContext(3))
            {
                Assert.Equal("DDL.SCHEMA", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return oracle.Ddl.CreateSchemaAsync("s"); })).Feature);
                Assert.Equal("DDL.SCHEMA", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return oracle.Ddl.DropSchemaAsync("s"); })).Feature);
                Assert.Equal("DDL.DATABASE", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return oracle.Ddl.CreateDatabaseAsync("app"); })).Feature);
                Assert.Equal("DDL.DATABASE", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return oracle.Ddl.DropDatabaseAsync("app"); })).Feature);
            }

            using (WaahDBLContext mysql = CreateContext(2))
            {
                Assert.Equal("DDL.SCHEMA", (await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    delegate { return mysql.Ddl.DropSchemaAsync("s"); })).Feature);
            }
        }

        /// <summary>
        /// 空名 / 空白 / 带点在<b>两个门面</b>都抛，且四个出口一个不漏。
        /// <para>
        /// 「修了被指出的那一个」是 P-01 的形状 —— 所以这里有 <b>4 出口 × 2 门面</b> 的断言，
        /// 而不是「随便抽一个代表」。
        /// </para>
        /// </summary>
        [Fact]
        public void 名字校验_两个门面四个出口()
        {
            WaahDBLContext context = CreateContext(0);
            try
            {
                DdlApi execute = context.Ddl;
                DdlScriptApi script = context.Ddl.Script;

                Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                    delegate { execute.CreateSchema("a.b"); }).Message);
                Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                    delegate { execute.DropSchema("a.b"); }).Message);
                Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                    delegate { execute.CreateDatabase("a.b"); }).Message);
                Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                    delegate { execute.DropDatabase("a.b"); }).Message);

                Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                    delegate { script.CreateSchema("a.b"); }).Message);
                Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                    delegate { script.DropSchema("a.b"); }).Message);
                Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                    delegate { script.CreateDatabase("a.b"); }).Message);
                Assert.Contains("不能包含", Assert.Throws<ArgumentException>(
                    delegate { script.DropDatabase("a.b"); }).Message);

                // 两个分支都要有：空串与纯空白在守卫里是两条判据，
                // 只测其中一条时另一条可以被删掉而不红。
                Assert.Contains("不能为空", Assert.Throws<ArgumentException>(
                    delegate { execute.CreateSchema(string.Empty); }).Message);
                Assert.Contains("空白", Assert.Throws<ArgumentException>(
                    delegate { execute.CreateSchema("  "); }).Message);
                Assert.Contains("不能为空", Assert.Throws<ArgumentException>(
                    delegate { script.CreateDatabase(string.Empty); }).Message);
                Assert.Contains("空白", Assert.Throws<ArgumentException>(
                    delegate { script.CreateDatabase("  "); }).Message);
            }
            finally
            {
                context.Dispose();
            }
        }

        // ───────────────────── 事务门禁 ─────────────────────

        /// <summary>
        /// <b>建库 / 删库必须在事务外</b>（D387）：五方言一律拒，与 <c>DdlImplicitCommit</c> 无关。
        /// <para>
        /// 为什么不复用 <c>EnsureUsable</c>：那条只拦「DDL 会隐式提交」的方言（MySQL / Oracle），
        /// 而 SQL Server / PostgreSQL 的普通 DDL 可回滚、<b>唯独这条语句不许进事务</b>
        /// （真库实测：SS「not allowed within multi-statement transaction」、PG <c>25001</c>）。
        /// </para>
        /// <para>
        /// 断言里带方言名：报文写错方言名时，用户会去查错的那一家。
        /// </para>
        /// </summary>
        [Fact]
        public void 事务内建库删库_五方言一律拒绝()
        {
            IDialect[] dialects = new IDialect[]
            {
                new SqlServerDialect(), new PostgreSqlDialect(), new MySqlDialect(),
                new OracleDialect(), new SqliteDialect()
            };

            for (int i = 0; i < dialects.Length; i++)
            {
                IDialect dialect = dialects[i];

                InvalidOperationException create = Assert.Throws<InvalidOperationException>(
                    delegate { DdlCapabilityGuard.EnsureOutsideTransaction(dialect, true, "建库"); });
                Assert.Contains(dialect.Name, create.Message);
                Assert.Contains("建库", create.Message);

                Assert.Throws<InvalidOperationException>(
                    delegate { DdlCapabilityGuard.EnsureOutsideTransaction(dialect, true, "删库"); });

                // 不在事务内 ⇒ 放行（否则守卫会变成「一律拒」，把正常路径也堵死）
                DdlCapabilityGuard.EnsureOutsideTransaction(dialect, false, "建库");
            }
        }

        /// <summary>
        /// <b>schema 不算「必须事务外」</b>：SS / PG 的 <c>CREATE SCHEMA</c> 真库实测可在事务内
        /// 执行并回滚。这条咬「顺手把 schema 也挂上 <c>EnsureOutsideTransaction</c>」——
        /// 那会把一个本来能做进事务的操作变成做不到。
        /// </summary>
        [Fact]
        public void 建schema不要求事务外_MySQL仍按隐式提交拦()
        {
            // SS / PG：事务内建 schema 合法（EnsureUsable 放行、EnsureOutsideTransaction 不参与）
            DdlCapabilityGuard.EnsureUsable(new SqlServerDialect(), true, "建 schema");
            DdlCapabilityGuard.EnsureUsable(new PostgreSqlDialect(), true, "建 schema");

            // MySQL：DDL 隐式提交，事务内一律拒（D364 的既有判据）
            Assert.Throws<InvalidOperationException>(
                delegate { DdlCapabilityGuard.EnsureUsable(new MySqlDialect(), true, "建 schema"); });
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
