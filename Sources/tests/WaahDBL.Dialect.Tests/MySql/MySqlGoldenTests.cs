using WaahDBL.Providers.MySql;
using Xunit;

namespace WaahDBL.Dialect.Tests.MySql
{
    /// <summary>
    /// MySQL SQL 生成金样：builder 链 → <c>ToRendered()</c> → 逐字符断言。
    /// <para>
    /// 本库特征：反引号标识符、<c>@</c> 参数前缀、<c>LIMIT … OFFSET</c> 标准形态分页。
    /// </para>
    /// </summary>
    public class MySqlGoldenTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();
            return new WaahDBLContext(options);
        }

        // ───────────────────────── 基础查询 ─────────────────────────

        [Fact]
        public void 全表查询_无别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT `Id`, `lot_no` FROM `dbo`.`tiny`",
                    db.From<TinyProbe>().ToRendered().Sql);
            }
        }

        [Fact]
        public void 全表查询_带别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT `t`.`Id`, `t`.`lot_no` FROM `dbo`.`tiny` AS `t`",
                    db.From<TinyProbe>("t").ToRendered().Sql);
            }
        }

        [Fact]
        public void 单条件_常量参数化()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<TinyProbe>().Where(x => x.LotNo == "L001").ToRendered().Sql;

                Assert.Equal(
                    "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE `lot_no` = @p0",
                    sql);
                Assert.DoesNotContain("L001", sql);
            }
        }

        [Fact]
        public void 多条件_参数编号连续()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT `Id`, `lot_no` FROM `dbo`.`tiny`"
                    + " WHERE `lot_no` = @p0 AND `Id` > @p1",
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
                    "SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE `lot_no` IS NULL",
                    db.From<TinyProbe>().Where(x => x.LotNo == null).ToRendered().Sql);
            }
        }

        [Fact]
        public void 排序_单列升序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id`",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).ToRendered().Sql);
            }
        }

        [Fact]
        public void 排序_降序()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id` DESC",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id.Desc() }).ToRendered().Sql);
            }
        }

        // ───────────────────────── 分页（本库特有形态）─────────────────────────

        [Fact]
        public void 取前N行_走LIMIT()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id` LIMIT 5",
                    db.From<TinyProbe>().Select(x => x).OrderBy<TinyProbe>(x => new object[] { x.Id }).Take(5).ToRendered().Sql);
            }
        }

        [Fact]
        public void 跳行取行_走标准LIMIT_OFFSET()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id` LIMIT 10 OFFSET 20",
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
                    "SELECT `Id`, `lot_no` AS `Sn` FROM `dbo`.`tiny`",
                    db.From<TinyProbe>().Select(x => new { x.Id, Sn = x.LotNo }).ToRendered().Sql);
            }
        }

        [Fact]
        public void 投影_标量函数列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Equal(
                    "SELECT LAST_DAY(`created_at`) AS `MonthEnd` FROM `dbo`.`f`",
                    db.From<FuncProbe>().Select(x => new { MonthEnd = Sql.Func.EoMonth(x.CreatedAt) }).ToRendered().Sql);
            }
        }

        // ───────────────────────── 标识符引用 ─────────────────────────

        [Fact]
        public void 标识符含反引号_翻倍转义()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ B19：别名入口校验「单个标识符」⇒ 直接测 QuoteIdentifier（转义是它的契约）。
                Assert.Equal("`we``ird`", db.Dialect.QuoteIdentifier("we`ird"));
            }
        }

        // ───────────────────────── schema 折叠（schema = database） ─────────────────────────

        [Fact]
        public void schema折叠_开启后_合并为单标识符()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect { CollapseSchemaIntoTablename = true };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 折叠后：[Table("tiny", Schema="dbo")] 渲染成 `dbo_tiny`（一个标识符，下划线连接）。
                Assert.Equal(
                    "SELECT `Id`, `lot_no` FROM `dbo_tiny`",
                    db.From<TinyProbe>().ToRendered().Sql);
            }
        }

        [Fact]
        public void schema折叠_开启后_带别名()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect { CollapseSchemaIntoTablename = true };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 折叠只影响表名本身，别名照旧带 AS（MySQL 语法）。
                Assert.Equal(
                    "SELECT `t`.`Id`, `t`.`lot_no` FROM `dbo_tiny` AS `t`",
                    db.From<TinyProbe>("t").ToRendered().Sql);
            }
        }
    }
}
