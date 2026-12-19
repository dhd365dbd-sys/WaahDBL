using WaahDBL.Providers.Oracle;
using Xunit;

namespace WaahDBL.Dialect.Tests.Oracle
{
    /// <summary>
    /// Oracle SQL 生成金样：builder 链 → <c>ToRendered()</c> → 逐字符断言（版本基线 19c）。
    /// <para>
    /// 本库特征：<b>冒号</b>参数前缀 <c>:p0</c>（五家唯一）、ANSI 双引号标识符（大小写敏感）、
    /// <c>FETCH FIRST n ROWS ONLY</c> 分页。
    /// </para>
    /// <para>
    /// ⚠️ 本文件里 <c>:p0</c> 是 Oracle 的绑定变量写法 —— 这是最容易被误判为"写法错了"的地方，
    ///     故把事实钉成金样。Oracle 的 SQL 生成与其余四家**不应该同形**，这是设计要的结果。
    /// </para>
    /// </summary>
    public class OracleGoldenTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();
            return new WaahDBLContext(options);
        }

        // ───────────────────────── 基础查询 ─────────────────────────

        [Fact]
        public void 全表查询_无别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\"",
                    db.From<TinyProbe>().ToRendered().Sql);
            }
        }

        [Fact]
        public void 全表查询_带别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // Oracle 的表别名不带 AS。官方 SELECT 语法图里 t_alias（相关名）直接跟在
                // query_table_expression 之后，语法图与 t_alias 定义中均无 AS；只有 c_alias
                // （列别名）那一节才写明 "The AS keyword is optional"。
                // 写成 FROM t AS x 会报 ORA-00933: SQL command not properly ended
                // （五家里只有 Oracle 如此；SQL Server / MySQL / PG / SQLite 都接受 AS）。
                Assert.Equal(
                    "SELECT \"t\".\"Id\", \"t\".\"lot_no\" FROM \"dbo\".\"tiny\" \"t\"",
                    db.From<TinyProbe>("t").ToRendered().Sql);
            }
        }

        [Fact]
        public void 单条件_常量参数化_冒号前缀()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<TinyProbe>().Where(x => x.LotNo == "L001").ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" = :p0",
                    sql);
                Assert.DoesNotContain("L001", sql);
                Assert.DoesNotContain("@p0", sql);
            }
        }

        [Fact]
        public void 多条件_参数编号连续_冒号前缀()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\""
                    + " WHERE \"lot_no\" = :p0 AND \"Id\" > :p1",
                    db.From<TinyProbe>()
                        .Where(x => x.LotNo == "L001")
                        .Where(x => x.Id > 5)
                        .ToRendered().Sql);
            }
        }

        [Fact]
        public void 空值判断_渲染为IS_NULL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\" WHERE \"lot_no\" IS NULL",
                    db.From<TinyProbe>().Where(x => x.LotNo == null).ToRendered().Sql);
            }
        }

        [Fact]
        public void 排序_单列升序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\"",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).ToRendered().Sql);
            }
        }

        [Fact]
        public void 排序_降序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" DESC",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id.Desc() }).ToRendered().Sql);
            }
        }

        // ───────────────────────── 分页（本库特有形态）─────────────────────────

        [Fact]
        public void 取前N行_走FETCH_FIRST()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\" FETCH FIRST 5 ROWS ONLY",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).Take(5).ToRendered().Sql);
            }
        }

        [Fact]
        public void 跳行取行_走OFFSET_FETCH_NEXT()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY \"Id\""
                    + " OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).Skip(20).Take(10).ToRendered().Sql);
            }
        }

        // ───────────────────────── 投影 ─────────────────────────

        [Fact]
        public void 投影两列_带别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"Sn\" FROM \"dbo\".\"tiny\"",
                    db.From<TinyProbe>().Select(x => new { x.Id, Sn = x.LotNo }).ToRendered().Sql);
            }
        }

        [Fact]
        public void 投影_标量函数列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT TRUNC(LAST_DAY(\"created_at\")) AS \"MonthEnd\" FROM \"dbo\".\"f\"",
                    db.From<FuncProbe>().Select(x => new { MonthEnd = Sql.Func.EoMonth(x.CreatedAt) }).ToRendered().Sql);
            }
        }

        // ───────────────────────── 标识符引用 ─────────────────────────

        [Fact]
        public void 标识符含双引号_翻倍转义()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 表别名不带 AS，但内嵌的双引号仍要翻倍转义成 ""。
                // ★ B19：别名入口校验「单个标识符」⇒ 直接测 QuoteIdentifier（转义是它的契约）。
                Assert.Equal("\"we\"\"ird\"", db.Dialect.QuoteIdentifier("we\"ird"));
            }
        }

        // ───────────────────────── schema 折叠（单用户布局） ─────────────────────────

        [Fact]
        public void schema折叠_默认关闭_保持点分隔()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 默认（不折叠）：[Table("tiny", Schema="dbo")] 渲染成 "dbo"."tiny"。
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo\".\"tiny\"",
                    db.From<TinyProbe>().ToRendered().Sql);
            }
        }

        [Fact]
        public void schema折叠_开启后_合并为单标识符()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect { CollapseSchemaIntoTablename = true };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 折叠后：[Table("tiny", Schema="dbo")] 渲染成 "dbo_tiny"（一个标识符，下划线连接）。
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" FROM \"dbo_tiny\"",
                    db.From<TinyProbe>().ToRendered().Sql);
            }
        }

        [Fact]
        public void schema折叠_开启后_带别名()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect { CollapseSchemaIntoTablename = true };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 折叠只影响表名本身，别名照旧不带 AS。
                Assert.Equal(
                    "SELECT \"t\".\"Id\", \"t\".\"lot_no\" FROM \"dbo_tiny\" \"t\"",
                    db.From<TinyProbe>("t").ToRendered().Sql);
            }
        }
    }
}
