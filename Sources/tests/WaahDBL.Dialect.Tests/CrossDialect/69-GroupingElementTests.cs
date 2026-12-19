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
    /// D222：分组元素（<c>ROLLUP</c> / <c>CUBE</c> / <c>GROUPING SETS</c>）的跨方言金样。
    /// <para>
    /// <b>★ 这三样只有部分数据库支持</b>，本库<b>不做 UNION ALL 模拟</b>：
    /// SQLite 三种全无（构建期否决）、MySQL 只有 <c>ROLLUP</c>（且渲染成后缀 <c>WITH ROLLUP</c>）。
    /// 本文件把「支持时长什么样」和「不支持时怎么报」都钉住。
    /// </para>
    /// </summary>
    public class GroupingElementTests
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

        private static string RenderRollup(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<TinyProbe>("t")
                    .GroupBy(x => new object[] { Sql.Rollup(x.Id, x.LotNo) })
                    .Select(x => new
                    {
                        x.Id,
                        x.LotNo,
                        G = Sql.Func.Grouping(x.Id),
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;
            }
        }

        // ───────────────── ① ROLLUP：三家函数式、MySQL 后缀 ─────────────────

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        public void Rollup_函数式方言_渲染ROLLUP关键字(string dialectName)
        {
            string sql = RenderRollup(dialectName);

            Assert.Contains("GROUP BY ROLLUP(", sql);
            Assert.Contains("GROUPING(", sql);
            Assert.DoesNotContain("WITH ROLLUP", sql);
        }

        [Fact]
        public void Rollup_MySql_渲染成WITH_ROLLUP后缀()
        {
            string sql = RenderRollup("MySql");

            // MySQL 没有 ROLLUP(...) 元素语法，只有整条子句的后缀。
            Assert.Contains("WITH ROLLUP", sql);
            Assert.DoesNotContain("ROLLUP(", sql);
            Assert.Contains("GROUPING(", sql);
        }

        [Fact]
        public void Rollup_Sqlite_构建期否决()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { RenderRollup("Sqlite"); });

            Assert.Contains("不支持 Sql.Rollup", ex.Message);
            Assert.Contains("只有部分数据库", ex.Message);
            Assert.Contains("不做 UNION ALL 模拟", ex.Message);
        }

        // ───────────────── ② CUBE：三家有、MySQL/SQLite 都没有 ─────────────────

        private static string RenderCube(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<TinyProbe>("t")
                    .GroupBy(x => new object[] { Sql.Cube(x.Id, x.LotNo) })
                    .Select(x => new { x.Id, x.LotNo, Cnt = Sql.Count() })
                    .ToRendered().Sql;
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        public void Cube_三家原生_渲染CUBE关键字(string dialectName)
        {
            Assert.Contains("GROUP BY CUBE(", RenderCube(dialectName));
        }

        [Theory]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void Cube_缺语法的两家_构建期否决(string dialectName)
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { RenderCube(dialectName); });

            Assert.Contains("不支持 Sql.Cube", ex.Message);
        }

        // ───────────────── ③ GROUPING SETS ─────────────────

        private static string RenderGroupingSets(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<TinyProbe>("t")
                    .GroupBy(x => new object[]
                    {
                        Sql.GroupingSet(x.Id, x.LotNo),
                        Sql.GroupingSet(x.Id),
                        Sql.GroupingSet()
                    })
                    .Select(x => new { x.Id, x.LotNo, Cnt = Sql.Count() })
                    .ToRendered().Sql;
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        public void GroupingSets_三家原生_渲染空集也带上(string dialectName)
        {
            string sql = RenderGroupingSets(dialectName);

            Assert.Contains("GROUPING SETS (", sql);
            // 空集必须出现在列表里（它才是「总计行」的来源）
            Assert.Contains("()", sql);
        }

        [Theory]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void GroupingSets_缺语法的两家_构建期否决(string dialectName)
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { RenderGroupingSets(dialectName); });

            Assert.Contains("不支持 Sql.GroupingSet", ex.Message);
        }

        // ───────────────── ④ 部分 ROLLUP：普通列在前、元素在尾 ─────────────────

        [Fact]
        public void 部分Rollup_SqlServer_普通列在ROLLUP之外()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<TinyProbe>("t")
                    .GroupBy(x => new object[] { x.LotNo, Sql.Rollup(x.Id) })
                    .Select(x => new { x.LotNo, x.Id, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                // SQL Server 用方括号引用：[t].[lot_no] / ROLLUP([t].[Id])
                Assert.Contains("GROUP BY [t].[lot_no], ROLLUP([t].[Id])", sql);
            }
        }

        [Fact]
        public void 部分Rollup_MySql_构建期否决()
        {
            // 真库实测（2026-11-10）发现的真缺陷：
            //   MySQL 的 WITH ROLLUP 是**整条子句的后缀**，只作用于全部分组列，
            //   所以 `GROUP BY name, flag WITH ROLLUP` == `GROUP BY ROLLUP(name, flag)`，
            //   比用户要的 `GROUP BY name, ROLLUP(flag)` **多一行总计**。
            //   ⇒ 语义不同而不是写法不同，构建期否决（不偷偷补 HAVING 过滤）。
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<TinyProbe>("t")
                        .GroupBy(x => new object[] { x.LotNo, Sql.Rollup(x.Id) })
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("部分 ROLLUP", ex.Message);
                Assert.Contains("多一行总计", ex.Message);
            }
        }
    }
}
