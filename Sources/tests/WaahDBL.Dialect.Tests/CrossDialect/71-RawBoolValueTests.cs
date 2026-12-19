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
    /// <b><c>Sql.Raw&lt;bool&gt;</c> 出现在值位要构建期否决</b>（D224）。
    /// <para>
    /// <b>修前的事实</b>（五引擎实测 2026-11-10）：<c>Select(x =&gt; new { V = Sql.Raw&lt;bool&gt;("1 = 1") })</c>
    /// 在五家<b>全部</b>渲染成 <c>SELECT (1 = 1) AS "V"</c> —— PostgreSQL / MySQL 合法（有 boolean 类型），
    /// 而 <b>SQL Server / Oracle 是运行期语法错</b>（它们没有布尔值类型，<c>=</c> 不是表达式）。
    /// </para>
    /// <para>
    /// <b>为什么这是缺口而不是「Raw 本来就自担风险」</b>：本库对<b>普通</b>比较表达式在值位
    /// 早已构建期否决（<c>EnsureNotPredicateInValuePosition</c>，D144 的「谓词位置」守卫），
    /// 理由是「同一份代码换库不该炸」。而 <c>Sql.Raw&lt;bool&gt;</c> 恰好绕过了它 ——
    /// 因为 Raw 的文本不可知，守卫只能靠形态判断，看不到它是布尔。
    /// <b>同一条规则不能因为走了 Raw 就失效</b>，所以 D224 给 <see cref="RawNode"/> 补了
    /// <c>ClrType</c>，让守卫认得出「用户声明了布尔结果」。
    /// </para>
    /// </summary>
    public class RawBoolValueTests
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

        /// <summary>
        /// <c>Sql.Raw&lt;bool&gt;</c> 在<b>值位</b>（投影）⇒ 五方言一律构建期否决。
        /// <para>
        /// 断言的是<b>五家都拒绝</b>而不只是「某家拒绝」：本库的口径是「要么五家对、
        /// 要么构建期否决」，若只按方言放行（PG/MySQL 放、SS/Oracle 拒），
        /// 同一份代码在开发机（多半是 PG）跑通、上线换库才炸 —— 那正是要避免的。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Raw布尔_在值位_五方言都否决(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<TinyProbe>()
                        .Select(x => new { V = Sql.Raw<bool>("1 = 1") })
                        .ToRendered();
                });

                // 报文要点名它是什么、为什么、以及出路 —— 三样缺一不可。
                Assert.Contains("Sql.Raw", ex.Message);
                Assert.Contains("Raw 布尔值位", ex.Feature);
                Assert.Contains("谓词位不受影响", ex.Message);
                Assert.Contains("CaseWhen", ex.Message);
            }
        }

        /// <summary>
        /// <c>Sql.Raw&lt;bool&gt;</c> 在<b>谓词位</b>照常可用 —— <b>不能误伤</b>。
        /// <para>
        /// 这是 <c>Sql.Raw&lt;bool&gt;</c> 最常见的正当用法（手写一段方言专有谓词放进 <c>Where</c>），
        /// 若守卫按「节点是 Raw 就拒」写，这条会红。所以判据必须是
        /// 「Raw <b>且</b> 声明类型为 bool <b>且</b> 处于值位」三者同时成立。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Raw布尔_在谓词位_不误伤(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.From<TinyProbe>()
                    .Where(x => Sql.Raw<bool>("1 = 1"))
                    .Select(x => x.Id)
                    .ToRendered().Sql;

                Assert.Contains("WHERE (1 = 1)", sql);
            }
        }

        /// <summary>
        /// <c>Sql.Raw&lt;int&gt;</c> 等<b>非布尔</b>类型在值位照常可用 —— <b>不能误伤</b>。
        /// <para>
        /// 整数在五家都有值类型，没有任何跨方言风险，是 D224 报文里推荐的第一条出路。
        /// 若守卫写成「Raw 一律不进值位」，这条会红。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Raw整数_在值位_照常可用(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.From<TinyProbe>()
                    .Select(x => new { V = Sql.Raw<int>("CASE WHEN 1 = 1 THEN 1 ELSE 0 END") })
                    .ToRendered().Sql;

                Assert.Contains("CASE WHEN 1 = 1 THEN 1 ELSE 0 END", sql);
            }
        }
    }
}
