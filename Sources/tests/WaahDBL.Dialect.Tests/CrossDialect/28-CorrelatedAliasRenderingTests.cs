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
    /// P40 跨方言对照：相关子查询里「引用外层表」的限定词必须是<b>表别名</b>，
    /// 不能是 lambda 形参名 —— 形参名从没在 FROM 里声明过，是非法 SQL。
    /// <para>
    /// 五方言同构（差异只在标识符引用与参数前缀），故每条 InlineData 给两段期望片段，
    /// 并统一断言「形参名 z 不出现在 SQL 里」。
    /// </para>
    /// </summary>
    public class CorrelatedAliasRenderingTests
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
                    throw new System.ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        /// <summary>外层有显式别名 + 查询级相关子查询：限定词取表别名 "p"。</summary>
        [Theory]
        [InlineData("SqlServer",
            "FROM [dbo].[tb_PP_Lotdetail] AS [p]",
            "EXISTS (SELECT 1 FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[Seq] = [p].[Seq])", "z")]
        [InlineData("PostgreSql",
            "FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"",
            "EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" = \"p\".\"Seq\")", "z")]
        [InlineData("MySql",
            "FROM `dbo`.`tb_PP_Lotdetail` AS `p`",
            "EXISTS (SELECT 1 FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`Seq` = `p`.`Seq`)", "z")]
        [InlineData("Oracle",
            "FROM \"dbo\".\"tb_PP_Lotdetail\" \"p\"",
            "EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" \"inner\" WHERE \"inner\".\"Seq\" = \"p\".\"Seq\")", "z")]
        [InlineData("Sqlite",
            "FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"p\"",
            "EXISTS (SELECT 1 FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"inner\" WHERE \"inner\".\"Seq\" = \"p\".\"Seq\")", "z")]
        public void 相关子查询_形参名与表别名不同_外层引用用表别名(
            string dialectName, string fromFragment, string existsFragment, string leakedParamName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 表别名是 "p"，lambda 形参名却写 z。
                string sql = db.From<PpLotDetail>("p")
                    .Where(z => db.From<PpLotDetail>("inner")
                        .Where(i => i.Seq == z.Seq)
                        .Any())
                    .ToRendered().Sql;

                Assert.Contains(fromFragment, sql);
                Assert.Contains(existsFragment, sql);

                // 形参名不得泄漏进 SQL —— 泄漏即「引用未声明的别名」。
                Assert.DoesNotContain("[" + leakedParamName + "].", sql);
                Assert.DoesNotContain("\"" + leakedParamName + "\".", sql);
                Assert.DoesNotContain("`" + leakedParamName + "`.", sql);
            }
        }

        /// <summary>外层无别名 + 投影层相关子查询：限定词取形参名 "z"，且必须回填到 FROM 上。</summary>
        [Theory]
        [InlineData("SqlServer",
            "FROM [dbo].[tb_PP_Lotdetail] AS [z]",
            "[inner].[Seq] = [z].[Seq]")]
        [InlineData("PostgreSql",
            "FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"z\"",
            "\"inner\".\"Seq\" = \"z\".\"Seq\"")]
        [InlineData("MySql",
            "FROM `dbo`.`tb_PP_Lotdetail` AS `z`",
            "`inner`.`Seq` = `z`.`Seq`")]
        [InlineData("Oracle",
            "FROM \"dbo\".\"tb_PP_Lotdetail\" \"z\"",
            "\"inner\".\"Seq\" = \"z\".\"Seq\"")]
        [InlineData("Sqlite",
            "FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"z\"",
            "\"inner\".\"Seq\" = \"z\".\"Seq\"")]
        public void 投影相关子查询_外层无别名_FROM回填形参名做别名(
            string dialectName, string fromFragment, string whereFragment)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<PpLotDetail>()
                    .Select(z => new
                    {
                        z.Seq,
                        Cnt = db.From<PpLotDetail>("inner").Where(i => i.Seq == z.Seq).Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("(SELECT COUNT(*)", sql);
                Assert.Contains(fromFragment, sql);
                Assert.Contains(whereFragment, sql);
            }
        }
    }
}
