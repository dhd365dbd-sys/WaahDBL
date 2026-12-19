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
    /// <b>谓词落进投影位</b>：五方言必须**一致否决**（N2）。
    /// <para>
    /// 这条守的<b>不是"某家渲染不出来"，而是"跨库不一致"</b>：同一个 <c>Select(x =&gt; …Any())</c>
    /// 在 PG / MySQL 上语法合法（有 boolean 值类型），在 SQL Server / Oracle 上是运行期语法错。
    /// 如果按方言放行，就会出现「本地 PG 跑得好好的，上生产 SS 才炸」—— 这正是本项目
    /// 「同一份代码换库不该炸」要消灭的情形。
    /// </para>
    /// <para>
    /// 所以本文件跑**五家全都抛**，而不是「四家抛、PG/MySQL 放行」。
    /// </para>
    /// </summary>
    public class PredicatePositionTests
    {
        private static readonly IDialect[] AllDialects = new IDialect[]
        {
            new SqlServerDialect(),
            new MySqlDialect(),
            new PostgreSqlDialect(),
            new OracleDialect(),
            new SqliteDialect()
        };

        private static WaahDBLContext Ctx(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        private static IDialect ByName(string name)
        {
            for (int i = 0; i < AllDialects.Length; i++)
            {
                if (AllDialects[i].Name == name)
                {
                    return AllDialects[i];
                }
            }

            throw new ArgumentOutOfRangeException("name", name, "未知方言。");
        }

        /// <summary>
        /// <b>五方言一律抛</b>：<c>Select(x =&gt; subquery.Any())</c>。
        /// <para>
        /// 注意 PG / MySQL 本来<b>能</b>跑这条 —— 它们也抛，是刻意的：放行会让同一份代码
        /// 在两家的行为与 SS / Oracle 分叉。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 投影位Any子查询_五方言一致否决(string name)
        {
            using (WaahDBLContext db = Ctx(ByName(name)))
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<DmlOrderProbe>()
                            .Select(x => db.From<DmlOrderProbe>("u").Where(u => u.Id == x.Id).Any());
                    });

                Assert.Equal("谓词位置", error.Feature);
                Assert.Contains("Sql.CaseWhen", error.Message);
            }
        }

        /// <summary>比较运算同理：五家一致否决。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 投影位比较运算_五方言一致否决(string name)
        {
            using (WaahDBLContext db = Ctx(ByName(name)))
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.From<DmlOrderProbe>().Select(x => x.Id > 5); });

                Assert.Equal("谓词位置", error.Feature);
            }
        }

        /// <summary>
        /// <b>指路的写法在五家都能渲染</b>：<c>Sql.CaseWhen(条件, 1).Else(0).End&lt;int&gt;()</c>。
        /// <para>
        /// 这条是「否决必须有出路」的验收：不能只说不行，给的替代品得真的五家都能用。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void CaseWhen正例_五方言都能渲染(string name)
        {
            using (WaahDBLContext db = Ctx(ByName(name)))
            {
                string sql = db.From<DmlOrderProbe>()
                    .Select(x => Sql.CaseWhen(x.Id > 5, 1).Else(0).End())
                    .ToRendered().Sql;

                Assert.Contains("CASE", sql);
            }
        }
    }
}
