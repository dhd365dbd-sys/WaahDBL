using System;
using System.Collections.Generic;
using System.IO;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>需要真库的引擎。</summary>
    public enum DbEngine
    {
        SqlServer = 0,
        MySql = 1,
        PostgreSql = 2,
        Oracle = 3,
        Sqlite = 4
    }

    /// <summary>
    /// 真库连接串的来源：<b>环境变量优先，其次仓库根的 <c>.realdb.env</c></b>。
    /// <para>
    /// 为什么要两层：CI 用环境变量（由流水线注入，不落盘）；开发者本地把三行写进
    /// <c>.realdb.env</c> 一次，之后 <c>dotnet test</c> 直接能跑，不必每次 export。
    /// 该文件已在 <c>.gitignore</c> 里 —— 连接串含密码，绝不能进版本库。
    /// </para>
    /// <para>
    /// <b>一个都没有配置时视为「不跑」</b>：所有用例由 <see cref="RealDbFactAttribute"/>
    /// 标成 Skip，CI 保持绿。这是刻意的 —— 没有真库就把测试当失败，等于逼所有人
    /// 在本地装三个数据库。
    /// </para>
    /// </summary>
    public static class RealDbEnvironment
    {
        /// <summary>SQL Server 连接串的环境变量名。</summary>
        public const string SqlServerVariable = "WAAHDBL_IT_MSSQL";

        /// <summary>MySQL 连接串的环境变量名。</summary>
        public const string MySqlVariable = "WAAHDBL_IT_MYSQL";

        /// <summary>PostgreSQL 连接串的环境变量名。</summary>
        public const string PostgreSqlVariable = "WAAHDBL_IT_PG";

        /// <summary>Oracle 连接串的环境变量名。</summary>
        public const string OracleVariable = "WAAHDBL_IT_ORA";

        /// <summary>
        /// Oracle <b>专用测试 schema 账号</b>的连接串变量名（可选）。
        /// <para>
        /// Oracle 的「库」隔离单位是<b>用户 / schema</b>：想和其他四家一样拥有独立命名空间，
        /// 必须用另一个账号登录，而不是在 <c>DEVELOPER</c> 用户下加表名前缀。
        /// 该账号需要 <c>CREATE USER</c> 权限才能建，而 <c>DEVELOPER</c> 账号没有 —— 所以由人手工建一次，
        /// 再把它的连接串写在这里；配置了它，测试就整条链路切过去。
        /// </para>
        /// <para>
        /// <b>留空 = 维持旧行为</b>（当前用户 + <c>waahdbltest_</c> 表名前缀折叠），
        /// 这样没有 DBA 权限的环境仍然跑得起来。
        /// </para>
        /// </summary>
        public const string OracleTestVariable = "WAAHDBL_IT_ORA_TEST";

        /// <summary>
        /// SQLite 连接串的环境变量名。指向<b>任意</b> .db 文件即可（如 <c>Data Source=…\smoke.db</c>）——
        /// 表由测试自建，不需要预先导入任何数据。
        /// </summary>
        public const string SqliteVariable = "WAAHDBL_IT_SQLITE";

        private const string FileName = ".realdb.env";

        /// <summary>从 bin 目录往上找 <c>.realdb.env</c> 的最大层数（bin/Debug/net8.0 到仓库根是 7 层）。</summary>
        private const int MaxWalkUpLevels = 10;

        private static Dictionary<string, string> _fileValues;
        private static bool _fileProbed;

        /// <summary>该引擎对应的环境变量名。</summary>
        public static string VariableName(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return SqlServerVariable;

                case DbEngine.MySql:
                    return MySqlVariable;

                case DbEngine.Oracle:
                    return OracleVariable;

                case DbEngine.Sqlite:
                    return SqliteVariable;

                default:
                    return PostgreSqlVariable;
            }
        }

        /// <summary>四个环境变量名的可读串联，用于 Skip 提示。</summary>
        public static string AllVariableNames
        {
            get
            {
                return SqlServerVariable + " / " + MySqlVariable + " / " + PostgreSqlVariable + " / " + OracleVariable + " / " + SqliteVariable;
            }
        }

        /// <summary>取连接串；未配置返回 null（不是空串，便于区分「没配」与「配错了」）。</summary>
        /// <remarks>
        /// Oracle 有一个额外的<b>优先层</b>：<c>WAAHDBL_IT_ORA_TEST</c> 配了就用它 —— 那条串指向
        /// 专用测试 schema 账号，意味着「独立库」模式；没配才回落到 <c>WAAHDBL_IT_ORA</c>
        /// （当前用户 + 表名前缀折叠的旧模式）。
        /// </remarks>
        public static string GetConnectionString(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                string dedicated = GetRaw(OracleTestVariable);
                if (!string.IsNullOrEmpty(dedicated))
                {
                    return dedicated;
                }
            }

            return GetRaw(VariableName(engine));
        }

        /// <summary>按变量名取值（环境变量优先，其次 .realdb.env）。</summary>
        private static string GetRaw(string name)
        {
            string fromEnvironment = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(fromEnvironment))
            {
                return fromEnvironment.Trim();
            }

            Dictionary<string, string> fileValues = FileValues();
            string fromFile;
            if (fileValues != null && fileValues.TryGetValue(name, out fromFile))
            {
                return string.IsNullOrEmpty(fromFile) ? null : fromFile.Trim();
            }

            return null;
        }

        /// <summary>该引擎是否配了连接串。</summary>
        public static bool IsConfigured(DbEngine engine)
        {
            return !string.IsNullOrEmpty(GetConnectionString(engine));
        }

        /// <summary>
        /// 是否配置了 Oracle 的专用测试账号（<see cref="OracleTestVariable"/>）。
        /// <para>
        /// 这个布尔值决定 Oracle 走哪条路：<c>true</c> = 独立 schema（表名 <c>"waahdbltest"."t"</c>，
        /// 与其他四家一致）；<c>false</c> = 旧模式（当前用户 + <c>waahdbltest_</c> 前缀折叠）。
        /// </para>
        /// </summary>
        public static bool HasDedicatedOracleAccount
        {
            get { return !string.IsNullOrEmpty(GetRaw(OracleTestVariable)); }
        }


        /// <summary>四个引擎里至少配了一个。</summary>
        public static bool AnyConfigured
        {
            get
            {
                return IsConfigured(DbEngine.SqlServer)
                    || IsConfigured(DbEngine.MySql)
                    || IsConfigured(DbEngine.PostgreSql)
                    || IsConfigured(DbEngine.Oracle)
                    || IsConfigured(DbEngine.Sqlite);
            }
        }

        /// <summary>已配置的引擎，按 SQL Server → MySQL → PostgreSQL → Oracle 固定顺序。</summary>
        public static List<DbEngine> ConfiguredEngines()
        {
            List<DbEngine> list = new List<DbEngine>();
            if (IsConfigured(DbEngine.SqlServer)) { list.Add(DbEngine.SqlServer); }
            if (IsConfigured(DbEngine.MySql)) { list.Add(DbEngine.MySql); }
            if (IsConfigured(DbEngine.PostgreSql)) { list.Add(DbEngine.PostgreSql); }
            if (IsConfigured(DbEngine.Oracle)) { list.Add(DbEngine.Oracle); }
            if (IsConfigured(DbEngine.Sqlite)) { list.Add(DbEngine.Sqlite); }
            return list;
        }

        /// <summary>解析结果的人类可读说明，断言失败时用来判断「连错库了」还是「代码错了」。</summary>
        public static string Describe(DbEngine engine)
        {
            string connectionString = GetConnectionString(engine);

            // Oracle 要报出「实际生效的是哪个变量」—— 配了专用账号却仍用旧串排查时，这一行能直接定位。
            string name = engine == DbEngine.Oracle && !string.IsNullOrEmpty(GetRaw(OracleTestVariable))
                ? OracleTestVariable
                : VariableName(engine);

            return string.IsNullOrEmpty(connectionString)
                ? name + " 未配置"
                : name + " = " + Mask(connectionString);
        }

        /// <summary>把连接串里的密码遮掉，避免失败信息把凭据写进 CI 日志。</summary>
        private static string Mask(string connectionString)
        {
            if (string.IsNullOrEmpty(connectionString)) { return connectionString; }

            string[] keys = new string[] { "Password=", "Pwd=", "password=", "pwd=" };
            string masked = connectionString;
            for (int i = 0; i < keys.Length; i++)
            {
                int at = masked.IndexOf(keys[i], StringComparison.OrdinalIgnoreCase);
                while (at >= 0)
                {
                    int valueStart = at + keys[i].Length;
                    int valueEnd = masked.IndexOf(';', valueStart);
                    if (valueEnd < 0) { valueEnd = masked.Length; }
                    masked = masked.Substring(0, valueStart) + "***" + masked.Substring(valueEnd);
                    at = masked.IndexOf(keys[i], valueStart, StringComparison.OrdinalIgnoreCase);
                }
            }
            return masked;
        }

        private static Dictionary<string, string> FileValues()
        {
            if (_fileProbed) { return _fileValues; }
            _fileProbed = true;

            string path = FindFile();
            if (path == null) { return null; }

            Dictionary<string, string> map =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') { continue; }

                int equals = line.IndexOf('=');
                if (equals <= 0) { continue; }

                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();

                // 允许把值用单双引号包起来（连接串里有分号，某些 shell 里需要引号）
                if (value.Length >= 2
                    && ((value[0] == '"' && value[value.Length - 1] == '"')
                        || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                {
                    value = value.Substring(1, value.Length - 2);
                }

                map[key] = value;
            }

            _fileValues = map;
            return map;
        }

        private static string FindFile()
        {
            string directory = AppContext.BaseDirectory;
            for (int depth = 0; depth <= MaxWalkUpLevels; depth++)
            {
                if (string.IsNullOrEmpty(directory)) { break; }

                string candidate = Path.Combine(directory, FileName);
                if (File.Exists(candidate)) { return candidate; }

                DirectoryInfo parent = Directory.GetParent(directory);
                if (parent == null) { break; }
                directory = parent.FullName;
            }
            return null;
        }
    }
}
