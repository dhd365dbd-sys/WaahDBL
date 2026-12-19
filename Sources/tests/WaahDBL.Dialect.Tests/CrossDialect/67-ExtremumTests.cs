using System;
using System.Data;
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
    /// <c>Sql.Func.Greatest</c> / <c>Least</c>（D214）的五方言金样。
    /// <para>
    /// 这组用例钉的是<b>语义统一</b>而不是函数名：SQL 标准规定「任一实参为 NULL ⇒ 结果 NULL」，
    /// 真库实测（2026-11-10）只有 MySQL / Oracle / SQLite 原生符合，PostgreSQL 与
    /// SQL Server 2022+ 都<b>忽略 NULL</b>。所以三家原生直出、两家必须改写：
    /// PG 用「NULL 守卫 + 原生」，SQL Server 用「全对比较链」（因为它连原生都没有——
    /// 基线是 2012，原生要 2022+ 且兼容级别 160）。
    /// </para>
    /// </summary>
    public class ExtremumTests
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

        private static string Render<T>(string dialectName, Func<IFrom<TinyProbe>, IProjection<T>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<TinyProbe>()).ToRendered().Sql;
            }
        }

        [Theory]
        // 两个实参：MySQL / Oracle / SQLite 原生直出；PG 补 NULL 守卫；SQL Server 用比较链
        [InlineData("SqlServer",
            "SELECT (CASE WHEN [Id] IS NULL OR @p0 IS NULL THEN NULL WHEN [Id] >= @p0 THEN [Id] ELSE @p0 END) AS [V] FROM [dbo].[tiny]")]
        [InlineData("PostgreSql",
            "SELECT (CASE WHEN \"Id\" IS NULL OR @p0 IS NULL THEN NULL ELSE GREATEST(\"Id\", @p0) END) AS \"V\" FROM \"dbo\".\"tiny\"")]
        [InlineData("MySql",
            "SELECT GREATEST(`Id`, @p0) AS `V` FROM `dbo`.`tiny`")]
        [InlineData("Oracle",
            "SELECT GREATEST(\"Id\", :p0) AS \"V\" FROM \"dbo\".\"tiny\"")]
        [InlineData("Sqlite",
            "SELECT max(\"Id\", @p0) AS \"V\" FROM \"dbo\".\"tiny\"")]
        public void Greatest_两个实参_五方言(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => new { V = Sql.Func.Greatest(x.Id, 5) }));

            Assert.Equal(expected, sql);
        }

        [Theory]
        // 三个实参：比较链会展开成「对剩余全部比较」，参数按出现顺序编号
        [InlineData("SqlServer",
            "SELECT (CASE WHEN [Id] IS NULL OR @p0 IS NULL OR @p1 IS NULL THEN NULL WHEN [Id] <= @p0 AND [Id] <= @p1 THEN [Id] WHEN @p0 <= @p1 THEN @p0 ELSE @p1 END) AS [V] FROM [dbo].[tiny]")]
        [InlineData("PostgreSql",
            "SELECT (CASE WHEN \"Id\" IS NULL OR @p0 IS NULL OR @p1 IS NULL THEN NULL ELSE LEAST(\"Id\", @p0, @p1) END) AS \"V\" FROM \"dbo\".\"tiny\"")]
        [InlineData("MySql",
            "SELECT LEAST(`Id`, @p0, @p1) AS `V` FROM `dbo`.`tiny`")]
        [InlineData("Oracle",
            "SELECT LEAST(\"Id\", :p0, :p1) AS \"V\" FROM \"dbo\".\"tiny\"")]
        [InlineData("Sqlite",
            "SELECT min(\"Id\", @p0, @p1) AS \"V\" FROM \"dbo\".\"tiny\"")]
        public void Least_三个实参_五方言(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Select(x => new { V = Sql.Func.Least(x.Id, 5, 9) }));

            Assert.Equal(expected, sql);
        }

        [Fact]
        public void SqlServer_绝不出现原生GREATEST()
        {
            // SQL Server 基线是 2012（D164），原生 GREATEST 要 2022 + 兼容级别 160。
            // 这条用例是「不许有人图省事改回原生」的钉子。
            string sql = Render("SqlServer", chain => chain
                .Select(x => new { V = Sql.Func.Greatest(x.Id, 5, 7) }));

            Assert.DoesNotContain("GREATEST", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("CASE WHEN", sql);
        }

        [Fact]
        public void PostgreSql_原生GREATEST必须带NULL守卫()
        {
            // PG 原生忽略 NULL ⇒ 只用原生就会与标准语义相反。守卫是这条语义的**唯一**保证，
            // 去掉它不会报错、只会静默换语义，所以单独钉一条。
            string sql = Render("PostgreSql", chain => chain
                .Select(x => new { V = Sql.Func.Greatest(x.Id, 5) }));

            Assert.Contains("GREATEST", sql);
            Assert.Contains("IS NULL", sql);
            Assert.Contains("THEN NULL", sql);
        }

    
        [Fact]
        public void 空值实参_必须带声明类型出库()
        {
            // D214 的真库副产物：PG 会拒绝「无类型参数」出现在 IS NULL 里（42P08），
            // 而 null 常量既没有列元数据、也没有运行时值 —— 唯一线索是表达式的静态类型。
            // 这条用例钉的就是那条线索：参数必须带着 DbType/ClrType 出库，
            // 否则渲染全对、执行必炸（且只有真库能发现）。
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.From<TinyProbe>()
                    .Select(x => new { V = Sql.Func.Greatest<decimal?>(x.Id, null, 5m) })
                    .ToRendered();

                ParameterSpec nullParameter = null;
                for (int i = 0; i < rendered.Parameters.Count; i++)
                {
                    if (rendered.Parameters[i].Value == null)
                    {
                        nullParameter = rendered.Parameters[i];
                    }
                }

                Assert.NotNull(nullParameter);
                Assert.Equal(DbType.Decimal, nullParameter.DbType);

                // 两条断言各钉一段：DbType 决定「绑什么」，ClrType 决定「方言钩子认不认」
                // （PG 就是靠 ClrType 翻 NpgsqlDbType）。少任意一条，修复都会部分失效。
                Assert.NotNull(nullParameter.ClrType);
                Type declared = Nullable.GetUnderlyingType(nullParameter.ClrType) ?? nullParameter.ClrType;
                Assert.Equal(typeof(decimal), declared);
            }
        }
    }
}
