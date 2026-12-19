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
    /// <b>V78 分表能力</b>：<c>db.Table(物理表名, 别名?)</c> 造一个「物理表名覆盖」的表位，
    /// 让同一个实体类型映射到另一张结构相同的物理表（如按月分表 <c>order_202601</c>），
    /// 而不用为每张分表写一个实体类。
    /// <para>
    /// 语义三件套（本文件的断言都围绕它）：
    /// ① <b>表名覆盖</b>：渲染用 <c>db.Table</c> 给的表名，不是 <c>[Table]</c> 特性里的默认名；
    /// ② <b>schema 沿用</b>：沿用 <c>[Table]</c> 特性里的默认 schema（分表与主表同库同 schema）；
    /// ③ <b>列结构照旧</b>：列名映射仍从实体类型取，不因换表名而变。
    /// </para>
    /// </summary>
    public class TableOverrideRenderingTests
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
        // TinyProbe 默认表名 = dbo.tiny；db.Table("tiny_202601","t") 覆盖表名为 tiny_202601，schema 沿用 dbo。
        [InlineData("SqlServer", "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny_202601] AS [t]")]
        [InlineData("PostgreSql", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny_202601\" AS \"t\"")]
        [InlineData("MySql", "SELECT `t`.`Id` AS `t_Id`, `t`.`lot_no` AS `t_LotNo` FROM `dbo`.`tiny_202601` AS `t`")]
        [InlineData("Oracle", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny_202601\" \"t\"")]
        [InlineData("Sqlite", "SELECT \"t\".\"Id\" AS \"t_Id\", \"t\".\"lot_no\" AS \"t_LotNo\" FROM \"dbo\".\"tiny_202601\" AS \"t\"")]
        public void 单表分表_表名覆盖_带别名_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.From<TinyProbe>(db.Table("tiny_202601", "t"))
                    .Select(x => x)
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        // 不带别名：表名覆盖生效、无 AS 子句（列引用也不加表限定）。列名与属性名相同省略 AS。
        [InlineData("SqlServer", "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny_202601]")]
        [InlineData("PostgreSql", "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny_202601\"")]
        [InlineData("MySql", "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny_202601`")]
        [InlineData("Oracle", "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny_202601\"")]
        [InlineData("Sqlite", "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny_202601\"")]
        public void 单表分表_表名覆盖_不带别名_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.From<TinyProbe>(db.Table("tiny_202601"))
                    .Select(x => x)
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        // 多表各自分表：两张表位各自覆盖表名，JOIN 照常。投影匿名类型：列名与属性名相同才省略 AS。
        [InlineData("SqlServer", "SELECT [o].[Id], [o].[lot_no] AS [LotNo], [i].[Id] AS [RightId], [i].[lot_no] AS [RightLotNo] FROM [dbo].[tiny_202601] AS [o] INNER JOIN [dbo].[tiny_202602] AS [i] ON [o].[Id] = [i].[Id]")]
        [InlineData("PostgreSql", "SELECT \"o\".\"Id\", \"o\".\"lot_no\" AS \"LotNo\", \"i\".\"Id\" AS \"RightId\", \"i\".\"lot_no\" AS \"RightLotNo\" FROM \"dbo\".\"tiny_202601\" AS \"o\" INNER JOIN \"dbo\".\"tiny_202602\" AS \"i\" ON \"o\".\"Id\" = \"i\".\"Id\"")]
        [InlineData("MySql", "SELECT `o`.`Id`, `o`.`lot_no` AS `LotNo`, `i`.`Id` AS `RightId`, `i`.`lot_no` AS `RightLotNo` FROM `dbo`.`tiny_202601` AS `o` INNER JOIN `dbo`.`tiny_202602` AS `i` ON `o`.`Id` = `i`.`Id`")]
        [InlineData("Oracle", "SELECT \"o\".\"Id\", \"o\".\"lot_no\" AS \"LotNo\", \"i\".\"Id\" AS \"RightId\", \"i\".\"lot_no\" AS \"RightLotNo\" FROM \"dbo\".\"tiny_202601\" \"o\" INNER JOIN \"dbo\".\"tiny_202602\" \"i\" ON \"o\".\"Id\" = \"i\".\"Id\"")]
        [InlineData("Sqlite", "SELECT \"o\".\"Id\", \"o\".\"lot_no\" AS \"LotNo\", \"i\".\"Id\" AS \"RightId\", \"i\".\"lot_no\" AS \"RightLotNo\" FROM \"dbo\".\"tiny_202601\" AS \"o\" INNER JOIN \"dbo\".\"tiny_202602\" AS \"i\" ON \"o\".\"Id\" = \"i\".\"Id\"")]
        public void 多表各自分表_JOIN_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.From<TinyProbe, TinyProbe>(
                        db.Table("tiny_202601", "o"),
                        db.Table("tiny_202602", "i"))
                    .InnerJoin<TinyProbe, TinyProbe>((o, i) => o.Id == i.Id)
                    .Select((o, i) => new { o.Id, o.LotNo, RightId = i.Id, RightLotNo = i.LotNo })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        // 分表 UPDATE：表名覆盖生效，SET 列名仍从实体类型映射。
        [InlineData("SqlServer", "UPDATE [dbo].[tiny_202601] SET [lot_no] = @p0 WHERE [Id] = @p1")]
        [InlineData("PostgreSql", "UPDATE \"dbo\".\"tiny_202601\" SET \"lot_no\" = @p0 WHERE \"Id\" = @p1")]
        [InlineData("MySql", "UPDATE `dbo`.`tiny_202601` SET `lot_no` = @p0 WHERE `Id` = @p1")]
        [InlineData("Oracle", "UPDATE \"dbo\".\"tiny_202601\" SET \"lot_no\" = :p0 WHERE \"Id\" = :p1")]
        [InlineData("Sqlite", "UPDATE \"dbo\".\"tiny_202601\" SET \"lot_no\" = @p0 WHERE \"Id\" = @p1")]
        public void 分表UPDATE_表名覆盖_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.Update<TinyProbe>(db.Table("tiny_202601"))
                    .Set(x => x.LotNo, "L1")
                    .Where(x => x.Id == 1)
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Fact]
        public void 空表名_构建期抛()
        {
            using (WaahDBLContext db = CreateContext("SqlServer"))
            {
                Assert.Throws<ArgumentNullException>(delegate
                {
                    db.Table(null);
                });

                Assert.Throws<ArgumentNullException>(delegate
                {
                    db.Table("   ");
                });
            }
        }

        [Theory]
        // 分表 INSERT：目标表名覆盖（用 Contains 验证关键点，INSERT 其余格式细节各库略异）。
        [InlineData("SqlServer", "INSERT INTO [dbo].[tiny_202601]")]
        [InlineData("PostgreSql", "INSERT INTO \"dbo\".\"tiny_202601\"")]
        [InlineData("MySql", "INSERT INTO `dbo`.`tiny_202601`")]
        [InlineData("Oracle", "INSERT INTO \"dbo\".\"tiny_202601\"")]
        [InlineData("Sqlite", "INSERT INTO \"dbo\".\"tiny_202601\"")]
        public void 分表INSERT_表名覆盖_五方言对照(string dialectName, string expectedPrefix)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.InsertInto<TinyProbe>(db.Table("tiny_202601"))
                    .Columns(x => new { x.LotNo })
                    .Values(new TinyProbe { LotNo = "L1" })
                    .ToRendered().Sql;

                Assert.Contains(expectedPrefix, sql);
            }
        }

        [Fact]
        public void 不带覆盖_回退默认表名()
        {
            // 对照组：db["t"]（纯别名）不覆盖表名，仍渲染默认 tiny。
            using (WaahDBLContext db = CreateContext("SqlServer"))
            {
                string sql = db.From<TinyProbe>(db["t"]).Select(x => x).ToRendered().Sql;

                Assert.Equal(
                    "SELECT [t].[Id] AS [t_Id], [t].[lot_no] AS [t_LotNo] FROM [dbo].[tiny] AS [t]",
                    sql);
            }
        }

        // ── DML 相关子查询的「外层限定符」（P81）───────────────────────────────
        // SQL 标准形态：`DELETE FROM t WHERE … t.col …` —— 外层无别名时，相关子查询里
        // 引用外层列必须用**表名**限定（SQL Server 官方示例即此形；五库一致）。
        // 修复前这里吐的是 lambda 形参名（如 `[x].[Id]`），而外层根本没有 `x` 这个别名
        // ⇒ 构建期不报错、运行期才报「multi-part identifier / Unknown column / 42P01 / ORA-00904」。
        // 下面三条钉住三种组合：无表位、有表位别名（且与形参名故意不同）、UPDATE。

        [Theory]
        [InlineData("SqlServer",
            "DELETE FROM [dbo].[tiny] WHERE NOT EXISTS (SELECT 1 FROM [dbo].[tiny] AS [qi] WHERE [qi].[Id] = [tiny].[Id])")]
        [InlineData("PostgreSql",
            "DELETE FROM \"dbo\".\"tiny\" WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" AS \"qi\" WHERE \"qi\".\"Id\" = \"tiny\".\"Id\")")]
        [InlineData("MySql",
            "DELETE FROM `dbo`.`tiny` WHERE NOT EXISTS (SELECT 1 FROM `dbo`.`tiny` AS `qi` WHERE `qi`.`Id` = `tiny`.`Id`)")]
        [InlineData("Oracle",
            "DELETE FROM \"dbo\".\"tiny\" WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" \"qi\" WHERE \"qi\".\"Id\" = \"tiny\".\"Id\")")]
        [InlineData("Sqlite",
            "DELETE FROM \"dbo\".\"tiny\" WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" AS \"qi\" WHERE \"qi\".\"Id\" = \"tiny\".\"Id\")")]
        public void 删除_无表位_相关子查询用表名限定_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.Delete<TinyProbe>()
                    .Where(x => !db.From<TinyProbe>("qi").Where(i => i.Id == x.Id).Any())
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        [InlineData("SqlServer",
            "DELETE [d] FROM [dbo].[tiny] AS [d] WHERE NOT EXISTS (SELECT 1 FROM [dbo].[tiny] AS [qi] WHERE [qi].[Id] = [d].[Id])")]
        [InlineData("PostgreSql",
            "DELETE FROM \"dbo\".\"tiny\" AS \"d\" WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" AS \"qi\" WHERE \"qi\".\"Id\" = \"d\".\"Id\")")]
        [InlineData("MySql",
            "DELETE FROM `dbo`.`tiny` AS `d` WHERE NOT EXISTS (SELECT 1 FROM `dbo`.`tiny` AS `qi` WHERE `qi`.`Id` = `d`.`Id`)")]
        [InlineData("Oracle",
            "DELETE FROM \"dbo\".\"tiny\" \"d\" WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" \"qi\" WHERE \"qi\".\"Id\" = \"d\".\"Id\")")]
        [InlineData("Sqlite",
            "DELETE FROM \"dbo\".\"tiny\" AS \"d\" WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" AS \"qi\" WHERE \"qi\".\"Id\" = \"d\".\"Id\")")]
        public void 删除_有表位别名_相关子查询用别名限定_不随形参名漂移(string dialectName, string expected)
        {
            // 形参叫 x、表位别名叫 d —— 二者刻意不同。修复前列引用会吐 [x]，与 `AS [d]` 对不上。
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.Delete<TinyProbe>(db["d"])
                    .Where(x => !db.From<TinyProbe>("qi").Where(i => i.Id == x.Id).Any())
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        [Theory]
        [InlineData("SqlServer",
            "UPDATE [dbo].[tiny] SET [lot_no] = @p0 WHERE NOT EXISTS (SELECT 1 FROM [dbo].[tiny] AS [qi] WHERE [qi].[Id] = [tiny].[Id])")]
        [InlineData("PostgreSql",
            "UPDATE \"dbo\".\"tiny\" SET \"lot_no\" = @p0 WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" AS \"qi\" WHERE \"qi\".\"Id\" = \"tiny\".\"Id\")")]
        [InlineData("MySql",
            "UPDATE `dbo`.`tiny` SET `lot_no` = @p0 WHERE NOT EXISTS (SELECT 1 FROM `dbo`.`tiny` AS `qi` WHERE `qi`.`Id` = `tiny`.`Id`)")]
        [InlineData("Oracle",
            "UPDATE \"dbo\".\"tiny\" SET \"lot_no\" = :p0 WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" \"qi\" WHERE \"qi\".\"Id\" = \"tiny\".\"Id\")")]
        [InlineData("Sqlite",
            "UPDATE \"dbo\".\"tiny\" SET \"lot_no\" = @p0 WHERE NOT EXISTS (SELECT 1 FROM \"dbo\".\"tiny\" AS \"qi\" WHERE \"qi\".\"Id\" = \"tiny\".\"Id\")")]
        public void 更新_无表位_相关子查询用表名限定_五方言对照(string dialectName, string expected)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.Update<TinyProbe>()
                    .Set(x => x.LotNo, "L1")
                    .Where(x => !db.From<TinyProbe>("qi").Where(i => i.Id == x.Id).Any())
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }
    }
}
