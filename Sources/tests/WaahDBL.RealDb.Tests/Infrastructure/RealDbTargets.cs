using System;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;
using WaahDBL;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 三个引擎的上下文工厂与标识符拼装。
    /// <para>
    /// <b>为什么表名三库逐字相同</b>：真库上的结构是从 SQL Server 的 <c>sys.*</c> 生成的。
    /// PostgreSQL 用 schema（<c>dbo</c> / <c>person</c> / …）；MySQL 没有 schema 层，
    /// 于是「一个 SQL Server schema = 一个 MySQL database」，表名与 schema 名都保持一致。
    /// 这样才能用<b>一份实体模型</b>跑三个引擎 —— 否则每个引擎都要 <c>#if</c> 一套表名，
    /// 「跨引擎结果一致性」就无从谈起。
    /// </para>
    /// <para>
    /// MySQL 连接串<b>不需要指定默认 database</b>：所有表都靠 <c>`schema`.`table`</c> 全限定，
    /// 指定默认库反而会让人以为「schema 名是库名」。
    /// </para>
    /// </summary>
    public static class RealDbTargets
    {
        /// <summary>
        /// 所有测试自建表使用的 <b>schema 名</b>（SQL Server / PostgreSQL 的 schema、
        /// MySQL 的库名、Oracle / SQLite 折叠后的表名前缀）。
        /// <para>
        /// <b>为什么不用 <c>dbo</c></b>：<c>dbo</c> 是第三方示例库的 schema，与它的表同处一个命名空间；
        /// 换成专有名字后，即使某个引擎无法单独建库（Oracle 用当前用户、MySQL 的 schema 就是库），
        /// 测试表也与外部表<b>零交集</b>。
        /// </para>
        /// </summary>
        public const string TestSchema = "waahdbltest";

        /// <summary>
        /// Oracle 测试账号的 schema 名（<b>大写</b>）—— <b>只有「不折叠」的用例才该用它</b>（P49）。
        /// <para>
        /// 为什么与 <see cref="TestSchema"/> 不同：Oracle 的用户是<b>未加引号创建</b>的 ⇒ 在数据字典里
        /// 是 <c>SQLSHARPTEST</c>；而本库给标识符一律加双引号（引号内大小写<b>敏感</b>），
        /// 于是 <c>Schema = "waahdbltest"</c> 渲染出的 <c>"waahdbltest"."t"</c> 指向<b>另一个 schema</b>
        /// （<c>ORA-00942</c>）。其余四家的 schema 本来就是小写，所以共享实体只能写小写。
        /// </para>
        /// <para>
        /// ★ 名字渲染类（限定名 / TRUNCATE / MERGE / staging）的改动，必须在
        /// <b>不折叠</b>模式下也有一条真库用例 —— 见 <c>56-NonFoldedSchema</c>。
        /// 默认折叠那条路走的是「schema 并进表名」，它<b>绕过了</b>「两段各加引用符」这段代码，
        /// P47 的 ORA-00942 就是这样藏了一整轮。
        /// </para>
        /// </summary>
        public const string OracleSchema = "SQLSHARPTEST";

        /// <summary>
        /// 本工程使用的<b>测试库名</b>（按引擎不同，由 <see cref="RealDbBootstrap"/> 接管）。
        /// <para>
        /// 环境变量里只配「服务器 + 账号」，库名不归用户管：<c>Prepare</c> 会把连接串改指到这里，
        /// 库不存在就先建。SQL Server = <c>WaahDBLTest</c>、PostgreSQL = <c>waahdbltest</c>、
        /// MySQL = <c>waahdbltest</c>、SQLite = 同目录的 <c>waahdbltest.db</c>、
        /// Oracle 用当前用户 schema（无需建库）。
        /// </para>
        /// </summary>
        public static string Database
        {
            get { return RealDbBootstrap.Describe(DbEngine.SqlServer); }
        }

        private static readonly string[] Schemas =
            new string[] { "dbo", "person", "production", "sales", "purchasing", "humanresources" };

        /// <summary>造一个指向该引擎真库的上下文。</summary>
        /// <param name="engine">目标引擎。</param>
        /// <param name="configure">
        /// 可选的选项微调（如 <c>o =&gt; o.CommandTimeout = 1</c>）。
        /// <para>
        /// 只做「加一项」，不改方言与连接工厂 —— 那些是各引擎的硬事实，
        /// 允许用例改会让「同一用例在五库跑的是不同东西」。
        /// </para>
        /// </param>
        public static WaahDBLContext CreateContext(DbEngine engine, Action<WaahDBLOptions> configure = null)
        {
            string connectionString = RealDbEnvironment.GetConnectionString(engine);
            if (string.IsNullOrEmpty(connectionString))
            {
                // 走到这里说明 Skip 门控失效了 —— 显式报错，别让它变成「连接串为空」的怪异异常。
                throw new InvalidOperationException(
                    "未配置 " + RealDbEnvironment.VariableName(engine)
                    + "，本用例本应被 [RealDbFact] 跳过。检查门控是否被绕过。");
            }

            // ★ 引导：把「服务器连接」改指到本工程专用的测试库（不存在就建）。
            //   环境变量里配的是服务器与账号，库名由这里接管 —— 绝不往别人的库里写。
            connectionString = RealDbBootstrap.Prepare(engine, connectionString);

            WaahDBLOptions options = new WaahDBLOptions();
            options.ConnectionString = connectionString;

            switch (engine)
            {
                case DbEngine.SqlServer:
                    options.Dialect = new SqlServerDialect();
                    options.ConnectionFactory = delegate(string cs) { return new SqlConnection(cs); };
                    break;

                case DbEngine.MySql:
                    options.Dialect = new MySqlDialect();
                    options.ConnectionFactory = delegate(string cs) { return new MySqlConnection(cs); };
                    break;

                case DbEngine.Oracle:
                    // ★ 即使配了专用测试账号（独立 schema），仍然<b>折叠</b>。
                    //   原因：Oracle 的用户名是<b>未加引号创建 → 大写 SQLSHARPTEST</b>，而 [Table] 里的
                    //   schema 常量是小写 "waahdbltest"（要给另外四家用）。若照直渲染成
                    //   "waahdbltest"."t"，Oracle 认为是另一个 schema，直接 ORA-00942。
                    //   折叠后表名是 "waahdbltest_smoke_x" 这一个标识符，不带 schema 限定 → 与大小写无关；
                    //   顺带还保留了一层保险：万一某天误连 developer 用户，表名也撞不上外部表。
                    //   代价只是表名多了个冗余前缀，不影响任何行为。
                    //   ★ 但这条「默认」是有代价的（P49）：折叠会<b>绕过</b>「schema 与表名各加引用符」
                    //   那段代码，于是非折叠路径在真库上<b>默认零覆盖</b> —— P47 的 ORA-00942 就是这么
                    //   藏了一整轮。要验证限定名渲染，用 <see cref="CreateOracleContext"/> 显式关掉折叠，
                    //   并让实体声明 <c>Schema = OracleSchema</c>（大写）。
                    options.Dialect = new OracleDialect { CollapseSchemaIntoTablename = true };
                    options.ConnectionFactory = delegate(string cs) { return new OracleConnection(cs); };
                    break;

                case DbEngine.Sqlite:
                    // SQLite 没有 schema 层，"schema"."table" 会被解析成「ATTACH 库名.表名」。
                    // 与 Oracle 同一套折叠规则：schema 并进表名，渲染成 schema_table 单标识符。
                    options.Dialect = new SqliteDialect { CollapseSchemaIntoTablename = true };
                    options.ConnectionFactory = delegate(string cs) { return new SqliteConnection(cs); };
                    break;

                default:
                    options.Dialect = new PostgreSqlDialect();
                    options.ConnectionFactory = delegate(string cs) { return new NpgsqlConnection(cs); };
                    break;
            }

            if (configure != null)
            {
                configure(options);
            }

            return new WaahDBLContext(options);
        }

        /// <summary>报告里显示的名字。</summary>
        public static string DisplayName(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "SQL Server";

                case DbEngine.MySql:
                    return "MySQL";

                case DbEngine.Oracle:
                    return "Oracle";

                case DbEngine.Sqlite:
                    return "SQLite";

                default:
                    return "PostgreSQL";
            }
        }

        /// <summary>断言消息里的短标签。</summary>
        public static string Tag(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "mssql";

                case DbEngine.MySql:
                    return "mysql";

                case DbEngine.Oracle:
                    return "ora";

                case DbEngine.Sqlite:
                    return "sqlite";

                default:
                    return "pg";
            }
        }

        /// <summary>
        /// 造一个 <b>Oracle「不折叠 schema」</b>的上下文（P49）—— 用于验证「限定名是怎么写出来的」。
        /// <para>
        /// <b>为什么单独一个方法</b>：<see cref="CreateContext"/> 给 Oracle <b>一律折叠</b>
        /// （原因见那里的注释：实体里的 schema 常量是小写，照直渲染会 ORA-00942）。
        /// 折叠的写法是 <c>"schema_table"</c> 一个标识符 —— 它<b>根本不经过</b>
        /// 「两段各加引用符」那段代码，于是非折叠路径在真库上<b>默认零覆盖</b>。
        /// P47 的 <c>INSERT INTO "APP.Orders"</c>（Oracle 把它当一个表名）就是这么藏了一整轮的。
        /// </para>
        /// <para>
        /// ★ <b>用它的前提</b>：被测实体的 <c>[Table]</c> 必须声明
        /// <c>Schema = <see cref="OracleSchema"/></c>（大写），且建表 DDL 也写成
        /// <c>"SQLSHARPTEST"."t"</c>。写小写会得到 <c>ORA-00942</c> ——
        /// 那不是本库的 bug，是「Oracle 的引号内标识符大小写敏感」这条事实。
        /// </para>
        /// </summary>
        /// <param name="configure">可选的选项微调（与 <see cref="CreateContext"/> 同义）。</param>
        /// <returns>非折叠的 Oracle 上下文。</returns>
        public static WaahDBLContext CreateOracleContext(Action<WaahDBLOptions> configure = null)
        {
            return CreateContext(DbEngine.Oracle, delegate(WaahDBLOptions options)
            {
                ((OracleDialect)options.Dialect).CollapseSchemaIntoTablename = false;

                if (configure != null)
                {
                    configure(options);
                }
            });
        }

        /// <summary>按方言引用一个标识符：<c>[x]</c> / <c>`x`</c> / <c>"x"</c>（Oracle 同为双引号）。</summary>
        public static string Quote(DbEngine engine, string identifier)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[" + identifier + "]";

                case DbEngine.MySql:
                    return "`" + identifier + "`";

                default:
                    return "\"" + identifier + "\"";
            }
        }

        /// <summary>按方言引用 <c>schema.table</c>。</summary>
        public static string Rel(DbEngine engine, string schema, string table)
        {
            if (engine == DbEngine.Oracle || engine == DbEngine.Sqlite)
            {
                // Oracle 单用户布局 / SQLite 无 schema 层：schema 折叠进表名，
                // 渲染成 schema_table 单标识符。与 CollapseSchemaIntoTablename 的折叠规则保持一致。
                // ★ Oracle 即使换成专用测试账号也照样折叠 —— 该账号在 Oracle 里是大写
                //   SQLSHARPTEST，而这里的 schema 常量是小写，做真 schema 引用会 ORA-00942。
                return Quote(engine, schema + "_" + table);
            }

            return Quote(engine, schema) + "." + Quote(engine, table);
        }

        /// <summary>
        /// <b>环境自检</b>：建自建表 → 灌固定种子 → 读回校验。
        /// <para>
        /// <b>为什么改成这样</b>：原实现数的是第三方示例库的「71 张业务表 + <c>person</c> 19,972 行」，
        /// 那等于把测试绑在一个外部数据集上 —— 换版本、换一份导出就全红，而红的不是本库。
        /// 现在验的是<b>测试自己要用的那套东西能不能用</b>：四张 <c>smoke_*</c> 表建得起来、
        /// 种子写进去、按主键读回来的值正确。这三步任一失败，后面的用例都不必跑。
        /// </para>
        /// <para>
        /// 真库测试最隐蔽的失败模式仍然是<b>连错库 / 没权限</b>——不报错，只是后面几十条断言一起红。
        /// 这条通过之后，后面所有用例的失败就只可能是 ORM 的问题（或种子被并发改动）。
        /// </para>
        /// </summary>
        public static void AssertFingerprint(DbEngine engine)
        {
            using (WaahDBLContext db = CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                AssertCount(db.From<Person>().Count(), 12L, "smoke_person", engine);
                AssertCount(db.From<Product>().Count(), 12L, "smoke_product", engine);
                AssertCount(db.From<SalesOrderHeader>().Count(), 12L, "smoke_order_header", engine);
                AssertCount(db.From<SalesOrderDetail>().Count(), 24L, "smoke_order_detail", engine);

                // 读回一个已知值：行数对但值错（列错位 / 类型映射错）在这条上会露出来。
                Person first = db.From<Person>()
                    .Where(p => p.BusinessEntityId == 1)
                    .Select(p => p)
                    .FirstOrDefault();

                Assert.True(
                    first != null && first.FirstName == "Ken" && first.Title == "Mr.",
                    DisplayName(engine) + " 的 smoke_person 读回值与种子不符（期望 id=1 / Ken / Mr.，实际 "
                    + (first == null ? "无此行" : first.FirstName + " / " + first.Title) + "）。"
                    + "可能连错了库、或种子被并发用例改动。" + RealDbEnvironment.Describe(engine));
            }
        }

        private static void AssertCount(long actual, long expected, string table, DbEngine engine)
        {
            Assert.True(
                actual == expected,
                DisplayName(engine) + " 的 " + table + " 是 " + actual + " 行，期望 " + expected
                + "（RealDbBusinessScratch.Seed 的固定种子）。"
                + "可能连错了库、建表失败、或种子被并发用例改动。" + RealDbEnvironment.Describe(engine));
        }

        /// <summary>schema 清单，供「按 schema 统计」这类诊断用。</summary>
        public static string[] SchemaNames
        {
            get { return (string[])Schemas.Clone(); }
        }
    }
}
