using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// <b>把「用户给的服务器连接」引导成「本工程专用的测试库」</b>：库不存在就建，连接串改指过去。
    /// <para>
    /// <b>为什么需要它</b>：环境变量里配的是「哪台服务器、哪个账号」，末尾那个库名历史上指向
    /// 第三方示例库。测试不该往那个库里写东西（哪怕只建 <c>smoke_*</c> 表，也是污染别人的库），
    /// 更不该依赖它的数据。所以这里统一接管库名：
    /// </para>
    /// <list type="bullet">
    /// <item>SQL Server → <c>WaahDBLTest</c>（连 <c>master</c> 建，若不存在）；</item>
    /// <item>PostgreSQL → <c>waahdbltest</c>（连 <c>postgres</c> 建，若不存在）；</item>
    /// <item>MySQL → <c>waahdbltest</c>（MySQL 的「schema」就是库，本工程所有表都写
    /// <c>`waahdbltest`.`…`</c>，故库名与 schema 名取同一个，只确保库存在）；</item>
    /// <item>Oracle → <b>不改</b>（单用户布局，表都建在当前用户的 schema 下，库的概念由帐户决定）。
    /// 但若配置了 <c>WAAHDBL_IT_ORA_TEST</c>（专用测试账号），测试会整条链路切到那个 schema，
    /// 效果等价于「独立库」；见 <see cref="OracleUsesDedicatedSchema"/>。</item>
    /// <item>SQLite → 换成同目录下的 <c>waahdbltest.db</c>（新文件即新库，绝不往原 .db 里写）。</item>
    /// </list>
    /// <para>
    /// <b>只做一次</b>：<see cref="Prepare"/> 按引擎缓存结果；建库本身用幂等 SQL
    /// （<c>IF DB_ID(…) IS NULL</c> / <c>CREATE DATABASE IF NOT EXISTS</c> / 先查 <c>pg_database</c>），
    /// 重复执行无副作用。
    /// </para>
    /// <para>
    /// <b>权限要求</b>：建库需要 <c>dbcreator</c>（SQL Server）/ <c>CREATEDB</c>（PG）/
    /// <c>CREATE</c>（MySQL）权限。没有权限时会在建库这一步失败，并明确报出是哪一个库 ——
    /// 比后面几十条「表不存在」清楚得多。
    /// </para>
    /// </summary>
    internal static class RealDbBootstrap
    {
        /// <summary>SQL Server 的测试库名。</summary>
        internal const string SqlServerDatabase = "WaahDBLTest";

        /// <summary>PostgreSQL 的测试库名（PG 会把裸标识符折叠成小写，这里直接用小写避免歧义）。</summary>
        internal const string PostgreSqlDatabase = "waahdbltest";

        /// <summary>MySQL 的测试库名 —— 与工程里统一使用的 schema 名一致（MySQL 的 schema 就是库）。</summary>
        internal const string MySqlDatabase = "waahdbltest";

        /// <summary>SQLite 的测试库文件名。</summary>
        internal const string SqliteFileName = "waahdbltest.db";

        /// <summary>
        /// schema 名（与 <see cref="RealDbTargets.TestSchema"/> 保持一致）。
        /// 这里单独写一份是为了让本类能独立使用，不依赖 Targets 的静态初始化顺序。
        /// </summary>
        private const string RealDbBootstrapSchemaName = "waahdbltest";

        private static readonly Dictionary<DbEngine, string> _prepared = new Dictionary<DbEngine, string>();
        private static readonly object _gate = new object();

        /// <summary>
        /// 返回<b>指向测试库</b>的连接串（必要时先建库）。同一引擎只真正执行一次。
        /// </summary>
        /// <param name="engine">目标引擎。</param>
        /// <param name="connectionString">用户配置的原始连接串（非空）。</param>
        /// <returns>改写后的连接串。</returns>
        internal static string Prepare(DbEngine engine, string connectionString)
        {
            if (string.IsNullOrEmpty(connectionString))
            {
                return connectionString;
            }

            lock (_gate)
            {
                string cached;
                if (_prepared.TryGetValue(engine, out cached))
                {
                    return cached;
                }

                string prepared = engine == DbEngine.Sqlite
                    ? PrepareSqlite(connectionString)
                    : PrepareServerDatabase(engine, connectionString);

                _prepared[engine] = prepared;
                return prepared;
            }
        }

        /// <summary>
        /// Oracle 是否走<b>专用测试账号</b>（配了 <c>WAAHDBL_IT_ORA_TEST</c>）。
        /// <para>
        /// Oracle 的隔离单位是用户/schema，没有 <c>CREATE USER</c> 就建不出新 schema；
        /// 所以专用账号由人手工建一次，这里只负责「配了就用、没配就退回旧模式」。
        /// </para>
        /// <para>
        /// <b>它不改变命名规则</b>：两种模式下表名都折叠成 <c>"waahdbltest_t"</c>。
        /// 原因是 Oracle 的用户名未加引号创建时为<b>大写</b> <c>SQLSHARPTEST</c>，
        /// 而 <c>[Table]</c> 里的 schema 常量是小写（另外四家要用小写）；
        /// 做真 schema 引用会指向不存在的 <c>"waahdbltest"</c>。
        /// 折叠后表名是个不带 schema 限定的单标识符，天然绕开大小写。
        /// </para>
        /// </summary>
        internal static bool OracleUsesDedicatedSchema
        {
            get { return RealDbEnvironment.HasDedicatedOracleAccount; }
        }

        /// <summary>报告用：测试库的显示名。</summary>
        internal static string Describe(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return SqlServerDatabase;

                case DbEngine.PostgreSql:
                    return PostgreSqlDatabase;

                case DbEngine.MySql:
                    return MySqlDatabase;

                case DbEngine.Sqlite:
                    return SqliteFileName;

                default:
                    if (!OracleUsesDedicatedSchema)
                    {
                        return "（当前用户 schema）";
                    }

                    return "（专用 schema：" + OracleAccountName() + "）";
            }
        }

        /// <summary>
        /// 从 Oracle 连接串里取出账号名（只用于报错文案）。
        /// 取不到就返回「专用 schema」，不让诊断信息本身抛异常。
        /// </summary>
        private static string OracleAccountName()
        {
            string connectionString = RealDbEnvironment.GetConnectionString(DbEngine.Oracle);
            if (string.IsNullOrEmpty(connectionString))
            {
                return "专用 schema";
            }

            string[] parts = connectionString.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                int equals = parts[i].IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                string key = parts[i].Substring(0, equals).Trim();
                if (string.Equals(key, "User Id", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(key, "User ID", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(key, "Userid", StringComparison.OrdinalIgnoreCase))
                {
                    return parts[i].Substring(equals + 1).Trim();
                }
            }

            return "专用 schema";
        }

        // ─────────────────────────── 各库 ───────────────────────────

        private static string PrepareServerDatabase(DbEngine engine, string connectionString)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                {
                    SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(connectionString);
                    builder.InitialCatalog = SqlServerDatabase;
                    EnsureSqlServerDatabase(new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString);

                    // 新建的库里只有 dbo / guest 等内置 schema，测试用的 schema 要自己建。
                    EnsureSqlServerSchema(builder.ConnectionString);
                    return builder.ConnectionString;
                }

                case DbEngine.PostgreSql:
                {
                    NpgsqlConnectionStringBuilder builder = new NpgsqlConnectionStringBuilder(connectionString);
                    builder.Database = PostgreSqlDatabase;

                    EnsurePostgreSqlDatabase(
                        new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres" }.ConnectionString);

                    // ★ 新建的库里<b>没有 dbo schema</b>（第三方示例库自带一个，所以以前不用建）。
                    //   本工程所有表都写 <c>"waahdbltest"."…"</c>，缺了它会在建表时直接 3F000。
                    EnsurePostgreSqlSchema(builder.ConnectionString);

                    return builder.ConnectionString;
                }

                case DbEngine.MySql:
                {
                    MySqlConnectionStringBuilder builder = new MySqlConnectionStringBuilder(connectionString);
                    builder.Database = MySqlDatabase;
                    EnsureMySqlDatabase(new MySqlConnectionStringBuilder(connectionString) { Database = "" }.ConnectionString);
                    return builder.ConnectionString;
                }

                default:
                    // Oracle：库的概念由帐户决定，表都建在当前用户 schema 下，无需建库。
                    return connectionString;
            }
        }

        private static void EnsureSqlServerDatabase(string masterConnectionString)
        {
            using (SqlConnection connection = new SqlConnection(masterConnectionString))
            {
                connection.Open();
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "IF DB_ID(N'" + SqlServerDatabase + "') IS NULL CREATE DATABASE [" + SqlServerDatabase + "]";
                    command.ExecuteNonQuery();
                }
            }
        }

        private static void EnsureSqlServerSchema(string databaseConnectionString)
        {
            using (SqlConnection connection = new SqlConnection(databaseConnectionString))
            {
                connection.Open();
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'" + RealDbBootstrapSchemaName + "') "
                        + "EXEC(N'CREATE SCHEMA [" + RealDbBootstrapSchemaName + "]')";
                    command.ExecuteNonQuery();
                }
            }
        }

        private static void EnsurePostgreSqlDatabase(string postgresConnectionString)
        {
            // PG 的 CREATE DATABASE 不能在事务块里执行；驱动在未显式开事务时是自动提交，这里是单条语句。
            using (NpgsqlConnection connection = new NpgsqlConnection(postgresConnectionString))
            {
                connection.Open();

                using (NpgsqlCommand exists = connection.CreateCommand())
                {
                    exists.CommandText = "SELECT 1 FROM pg_database WHERE datname = @name";
                    exists.Parameters.AddWithValue("name", PostgreSqlDatabase);
                    if (exists.ExecuteScalar() != null)
                    {
                        return;
                    }
                }

                using (NpgsqlCommand create = connection.CreateCommand())
                {
                    create.CommandText = "CREATE DATABASE \"" + PostgreSqlDatabase + "\"";
                    create.ExecuteNonQuery();
                }
            }
        }

        private static void EnsurePostgreSqlSchema(string databaseConnectionString)
        {
            using (NpgsqlConnection connection = new NpgsqlConnection(databaseConnectionString))
            {
                connection.Open();
                using (NpgsqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "CREATE SCHEMA IF NOT EXISTS \"" + RealDbBootstrapSchemaName + "\"";
                    command.ExecuteNonQuery();
                }
            }
        }

        private static void EnsureMySqlDatabase(string serverConnectionString)
        {
            using (MySqlConnection connection = new MySqlConnection(serverConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "CREATE DATABASE IF NOT EXISTS `" + MySqlDatabase + "` DEFAULT CHARSET utf8mb4";
                    command.ExecuteNonQuery();
                }
            }
        }

        private static string PrepareSqlite(string connectionString)
        {
            SqliteConnectionStringBuilder builder = new SqliteConnectionStringBuilder(connectionString);
            string dataSource = builder.DataSource;

            // 内存库 / ATTACH 之类的特殊写法不动。
            if (string.IsNullOrEmpty(dataSource)
                || dataSource == ":memory:"
                || dataSource.IndexOf("waahdbltest", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return connectionString;
            }

            string directory = Path.GetDirectoryName(dataSource);
            builder.DataSource = string.IsNullOrEmpty(directory)
                ? SqliteFileName
                : Path.Combine(directory, SqliteFileName);

            return builder.ConnectionString;
        }
    }
}
