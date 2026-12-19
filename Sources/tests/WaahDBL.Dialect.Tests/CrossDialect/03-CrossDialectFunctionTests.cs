using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 标量函数与 LIKE 的跨方言对照：**同一个 Sql.Func 调用**在五方言下的函数名/形态差异。
    /// <para>
    /// 这是 D38（数据驱动）在函数层面的直接证据：核心渲染器输出 <c>FunctionNode</c>，
    /// 具体函数名由各 provider 的 <c>IFunctionDialect</c> 翻译——
    /// 差异全部收敛到"函数名表"这一处，渲染器里没有任何方言判断。
    /// </para>
    /// </summary>
    public class CrossDialectFunctionTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                case "Sqlite": return new SqliteDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static string Render(string dialectName, Func<IFrom<TinyProbe>, IFrom<TinyProbe>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<TinyProbe>()).ToRendered().Sql;
            }
        }

        [Theory]
        // 差异点：长度函数名 LEN / LENGTH / CHAR_LENGTH
        [InlineData("SqlServer", "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE (LEN([lot_no] + '|') - 1) > @p0")]
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE LENGTH(\"lot_no\") > @p0")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE CHAR_LENGTH(`lot_no`) > @p0")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE LENGTH(\"lot_no\") > :p0")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE LENGTH(\"lot_no\") > @p0")]
        public void 长度函数_五方言函数名对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Length(x.LotNo) > 5));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // 差异点：子串函数名 SUBSTRING / SUBSTR；向上取整 CEILING / CEIL
        [InlineData("SqlServer", "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE SUBSTRING([lot_no], @p0, @p1) = @p2")]
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE SUBSTRING(\"lot_no\", @p0, @p1) = @p2")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE SUBSTRING(`lot_no`, @p0, @p1) = @p2")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE SUBSTR(\"lot_no\", :p0, :p1) = :p2")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE SUBSTR(\"lot_no\", @p0, @p1) = @p2")]
        public void 子串函数_五方言函数名对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Substring(x.LotNo, 1, 3) == "AB"));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // 差异点：LIKE 的 ESCAPE 子句——MySQL 双写反斜杠
        [InlineData("SqlServer", "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE [lot_no] LIKE @p0 ESCAPE '\\'")]
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE `lot_no` LIKE @p0 ESCAPE '\\\\'")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" LIKE :p0 ESCAPE '\\'")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'")]
        public void LIKE包含_五方言ESCAPE子句对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => x.LotNo.Contains("A")));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // 差异点：字符串连接的形态 + <b>NULL 口径</b>（D139 起五家统一为「NULL 当空串」，与 C# 的 `null + "x"` 一致）：
        //   SS / PG / Oracle 的 CONCAT 本就忽略 NULL；
        //   MySQL 的 CONCAT 会传播 NULL ⇒ 改用 CONCAT_WS('', …)（跳过 NULL 参数）；
        //   SQLite 的 || 会传播 NULL ⇒ 每个操作数裹 IFNULL(x, '')。
        [InlineData("SqlServer", "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE CONCAT([lot_no], @p0) = @p1")]
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE CONCAT(\"lot_no\", @p0) = @p1")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE CONCAT_WS('', `lot_no`, @p0) = @p1")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE CONCAT(\"lot_no\", :p0) = :p1")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE (IFNULL(\"lot_no\", '') || IFNULL(@p0, '')) = @p1")]
        public void 字符串连接_五方言形态对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Concat(x.LotNo, "X") == "ABX"));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // ★ V81（P0）：C# 的 `+` 拼接必须译成各家的拼接形态 —— 与上一格的 Sql.Func.Concat 同形。
        //   直译成 SQL 的 `+` 只有 SQL Server 恰好对；另外四家两死两伤：
        //   PG 42883、Oracle ORA-01722、MySQL / SQLite 静默算 0（**不报错、结果是错的**）。
        //   多段拼接左结合 ⇒ 两层嵌套（Oracle 的 CONCAT 只收两个实参，嵌套是唯一合法形态）。
        [InlineData("SqlServer", "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE CONCAT(CONCAT([lot_no], @p0), [lot_no]) = @p1")]
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE CONCAT(CONCAT(\"lot_no\", @p0), \"lot_no\") = @p1")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE CONCAT_WS('', CONCAT_WS('', `lot_no`, @p0), `lot_no`) = @p1")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE CONCAT(CONCAT(\"lot_no\", :p0), \"lot_no\") = :p1")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE (IFNULL((IFNULL(\"lot_no\", '') || IFNULL(@p0, '')), '') || IFNULL(\"lot_no\", '')) = @p1")]
        public void 加号拼接_五方言都译成拼接形态(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => x.LotNo + "-" + x.LotNo == "A-B"));

            Assert.Equal(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        // ★ V81：`+` 与 `Sql.Func.Concat` 必须产出**逐字节相同**的 SQL —— 这是
        //   「库自带的正确写法」与「C# 运算符」在翻译期被收口到同一处的证明。
        //   哪天有人给 `+` 单独加一条渲染分支，这条会立刻红。
        public void 加号拼接_与Concat函数产出逐字节相同(string dialectName)
        {
            string viaOperator = Render(dialectName, chain => chain
                .Where(x => x.LotNo + "-" + x.LotNo == "A-B"));

            string viaFunction = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Concat(Sql.Func.Concat(x.LotNo, "-"), x.LotNo) == "A-B"));

            Assert.Equal(viaFunction, viaOperator);
        }

        [Theory]
        // ★ V81e：C# 的 `x.Col.Length`（string 列）自动翻成各家的长度函数。
        //   注意**不是所有库都叫 LEN**：只有 SQL Server 是 LEN，其余是 LENGTH，
        //   而 MySQL 必须 CHAR_LENGTH（它的 LENGTH 按**字节**数，中文会大 3 倍）。
        [InlineData("SqlServer", "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE (LEN([lot_no] + '|') - 1) > @p0")]
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE LENGTH(\"lot_no\") > @p0")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE CHAR_LENGTH(`lot_no`) > @p0")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE LENGTH(\"lot_no\") > :p0")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE LENGTH(\"lot_no\") > @p0")]
        public void 列Length_五方言函数名对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => x.LotNo.Length > 5));

            Assert.Equal(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        // `.Length` 与 `Sql.Func.Length` 必须产出**逐字节相同**的 SQL：
        // 两条路收口到同一个 SqlFunction.Length，不存在「运算符一条渲染分支、函数另一条」的漂移。
        public void 列Length_与SqlFuncLength产出逐字节相同(string dialectName)
        {
            string viaMember = Render(dialectName, chain => chain
                .Where(x => x.LotNo.Length > 5));

            string viaFunction = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Length(x.LotNo) > 5));

            Assert.Equal(viaFunction, viaMember);
        }

        [Theory]
        // COALESCE 是 ANSI 标准，五库全同名——验证"同形函数不被方言翻译破坏"。
        [InlineData("SqlServer", "SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE COALESCE([lot_no], @p0) = @p1")]        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE COALESCE(\"lot_no\", @p0) = @p1")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE COALESCE(`lot_no`, @p0) = @p1")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE COALESCE(\"lot_no\", :p0) = :p1")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE COALESCE(\"lot_no\", @p0) = @p1")]
        public void Coalesce_五库同形(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Coalesce(x.LotNo, "N/A") == "N/A"));

            Assert.Equal(expected, sql);
        }
    }
}
