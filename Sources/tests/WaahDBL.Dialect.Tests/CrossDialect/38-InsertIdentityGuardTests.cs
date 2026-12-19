using System;
using WaahDBL;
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
    /// <b>INSERT 显式列清单含自增列 → 构建期否决</b>（G2）。
    /// <para>
    /// <b>缺陷形态</b>：此前 <c>EnsureColumnsResolved</c> 首行就是 <c>if (_columns != null) return;</c>，
    /// 显式 <c>.Columns(...)</c> 完全绕过「排除自增列」的检查。于是同一段代码：
    /// SQL Server 运行期报 <c>Cannot insert explicit value for identity column … IDENTITY_INSERT is OFF</c>，
    /// 而 SQLite / PostgreSQL / MySQL / Oracle <b>静默成功</b> —— 换库就成败不同，且失败点晚在运行期。
    /// </para>
    /// <para>
    /// 修复：在 <c>Columns</c> 解析每列时检查 <c>ColumnInfo.IsIdentity</c>，命中即抛
    /// <see cref="NotSupportedException"/> 并给出两条出路。故本组用例是<b>纯构建期</b>断言，
    /// 不需要连库 —— 五个方言各跑一遍，确认「不管后端是谁都拦」。
    /// </para>
    /// </summary>
    public class InsertIdentityGuardTests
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

        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 显式Columns含自增列_构建期否决(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                // PpLotDetail.Id 是 [Column(IsPrimary = true, IsIdentity = true)]。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(() =>
                    db.InsertInto<PpLotDetail>()
                        .Columns(x => new { x.Id, x.LotNo })
                        .Values(new PpLotDetail { Id = 1L, LotNo = "L001" }));

                Assert.Contains("自增列", ex.Message);
                Assert.Contains("IDENTITY_INSERT", ex.Message);
            }
        }

        /// <summary>
        /// <b>对照组</b>：不含自增列的显式列清单照常放行（守卫不能误伤正常路径）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 显式Columns不含自增列_正常渲染(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.InsertInto<PpLotDetail>()
                    .Columns(x => new { x.LotNo, x.Seq })
                    .Values(new PpLotDetail { LotNo = "L001", Seq = 1 })
                    .ToRendered().Sql;

                Assert.StartsWith("INSERT INTO ", sql);
                Assert.DoesNotContain(
                    CreateDialect(dialectName).QuoteIdentifier("Id"),
                    sql);
            }
        }
    }
}
