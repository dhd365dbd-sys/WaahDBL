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
    /// <c>ValuesRaw</c> 的跨方言金样（D197）：值位可以是表达式，列由对象属性给出。
    /// <para>
    /// 两件事必须在五方言上同时钉住：
    /// ① <b>表达式不被参数化</b>（<c>NOW()</c> 按方言各译，不是 <c>@p1</c>）；
    /// ② <b><c>DEFAULT</c> 的能力边界</b> —— 四家接受，SQLite 构建期否决（它的 VALUES 列表里
    /// 没有 DEFAULT 这个位置，实测 <c>near "DEFAULT": syntax error</c>）。
    /// </para>
    /// </summary>
    public class InsertValuesRawTests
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

        private static WaahDBLContext Ctx(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        private static string NowText(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return "SYSDATETIME()";
                case "PostgreSql": return "LOCALTIMESTAMP";
                case "MySql": return "NOW(3)";
                case "Oracle": return "LOCALTIMESTAMP";
                case "Sqlite": return "strftime(";
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Now值_按方言翻译_不参数化(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                RenderedSql rendered = db.InsertInto<PpLotDetail>()
                    .ValuesRaw(() => new { LotNo = "L001", CreatedAt = Sql.Func.Now() })
                    .ToRendered();

                Assert.Contains("lot_no", rendered.Sql);
                Assert.Contains(NowText(dialectName), rendered.Sql);

                // 只有 LotNo 一个参数；NOW() 是表达式，不占参数位。
                Assert.Single(rendered.Parameters);
                Assert.Equal("L001", rendered.Parameters[0].Value);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        public void Default值_四家渲染DEFAULT关键字(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                string sql = db.InsertInto<PpLotDetail>()
                    .ValuesRaw(() => new { LotNo = "L001", Barcode = Sql.Default<string>() })
                    .ToRendered().Sql;

                Assert.Contains("DEFAULT", sql);
                Assert.DoesNotContain("@p1", sql);
                Assert.DoesNotContain(":p1", sql);
            }
        }

        [Fact]
        public void Default值_SQLite构建期否决()
        {
            using (WaahDBLContext db = Ctx("Sqlite"))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<PpLotDetail>()
                        .ValuesRaw(() => new { LotNo = "L001", Barcode = Sql.Default<string>() });
                });

                Assert.Equal("INSERT DEFAULT", ex.Feature);
                Assert.Contains("省掉", ex.Message);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 嵌套Default_五家都构建期否决(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<PpLotDetail>()
                        .ValuesRaw(() => new { LotNo = Sql.Func.Coalesce(Sql.Default<string>(), "x") });
                });

                Assert.Equal("DEFAULT", ex.Feature);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 与Columns互斥_五家一致(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<PpLotDetail>()
                        .Columns(x => new { x.LotNo })
                        .ValuesRaw(() => new { LotNo = "L" });
                });
            }
        }
    }
}
