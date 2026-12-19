using System;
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
    /// <summary>精确字符串相等的探针实体。</summary>
    [Table("e", Schema = "dbo")]
    public class ExactProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>字符串列。</summary>
        [Column(Name = "s")]
        public string S { get; set; }
    }

    /// <summary>
    /// <b>精确字符串相等的五方言写法</b>（D190）。
    /// <para>
    /// <c>Sql.Func.ExactEquals(col, value)</c> 表达 C# 的
    /// <c>string.Equals(a, b, StringComparison.Ordinal)</c>：区分大小写、区分尾随空格。
    /// 普通 <c>==</c> 走列 collation（SQL Server 忽略尾随空格、MySQL 大小写不敏感），本库不改。
    /// </para>
    /// </summary>
    public class ExactStringEqualsRenderingTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer":
                    return new SqlServerDialect();
                case "PostgreSql":
                    return new PostgreSqlDialect();
                case "MySql":
                    return new MySqlDialect();
                case "Oracle":
                    return new OracleDialect();
                case "Sqlite":
                    return new SqliteDialect();
                default:
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static string Render(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<ExactProbe>()
                    .Where(x => Sql.Func.ExactEquals(x.S, "abc"))
                    .Select(x => x.Id)
                    .ToRendered().Sql;
            }
        }

        /// <summary>
        /// PG / Oracle / SQLite 的本就逐字节 ⇒ 直接 <c>=</c>；
        /// MySQL 两侧 <c>BINARY</c>；SQL Server 用 <c>COLLATE …_BIN2</c>（区分大小写）
        /// + <c>DATALENGTH</c> 相等（区分尾随空格 —— 光靠 COLLATE 不够，T-SQL 的 <c>=</c> 始终忽略尾随空格）。
        /// </summary>
        [Theory]
        [InlineData("PostgreSql", "SELECT \"Id\" FROM \"dbo\".\"e\" WHERE \"s\" = @p0")]
        [InlineData("Oracle", "SELECT \"Id\" FROM \"dbo\".\"e\" WHERE \"s\" = :p0")]
        [InlineData("Sqlite", "SELECT \"Id\" FROM \"dbo\".\"e\" WHERE \"s\" = @p0")]
        [InlineData("MySql", "SELECT `Id` FROM `dbo`.`e` WHERE BINARY `s` = BINARY @p0")]
        [InlineData("SqlServer",
            "SELECT [Id] FROM [dbo].[e] WHERE [s] COLLATE Latin1_General_BIN2 = @p0"
            + " COLLATE Latin1_General_BIN2 AND DATALENGTH([s]) = DATALENGTH(@p0)")]
        public void 精确相等_五方言写法(string dialectName, string expected)
        {
            string actual = Render(dialectName);

            Assert.Equal(expected, actual);
        }
    }
}
