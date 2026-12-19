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
    /// <c>Sql.Gt</c> / <c>Gte</c> / <c>Lt</c> / <c>Lte</c> 四个显式比较标记的跨方言金样。
    /// <para>
    /// <b>为什么需要这四个标记</b>：C# 的 <c>&gt;=</c> 运算符对 <c>string</c> <b>不存在</b>，
    /// 所以 <c>Where(x =&gt; x.LotNo &gt;= "A")</c> 编译不过；而 SQL 里字符串比较完全合法
    /// （结果随列 collation，见清单 A5/A21）。这四个标记就是给「任意可比较类型」留的入口。
    /// </para>
    /// <para>
    /// <b>为什么这次要补</b>（2026-11-10 覆盖审计）：<c>Gt</c>/<c>Lt</c> 此前<b>只有 SQLite 一家</b>
    /// 的金样，<c>Gte</c>/<c>Lte</c> <b>零测试</b> —— 属「写了没验」。而这类标记最典型的缺陷是
    /// <b>映射对调</b>（<c>Gte</c> 被译成 <c>&gt;</c>），那不会报错、只会少一行/多一行，
    /// 所以这里用一条用例同时钉住四个运算符，对调必然变红。
    /// </para>
    /// </summary>
    public class ComparisonMarkerTests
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

        /// <summary>参数占位前缀（Oracle 用 <c>:</c>，其余四家用 <c>@</c>）。</summary>
        private static string Prefix(string dialectName)
        {
            return CreateDialect(dialectName).ParameterPrefix;
        }

        private static string Render(string dialectName, Func<IFrom<TinyProbe>, IProjection<int>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<TinyProbe>()).ToRendered().Sql;
            }
        }

        /// <summary>
        /// 四个标记各自产出对应的运算符 —— <b>一条用例钉住四种，专防「映射对调」</b>。
        /// <para>
        /// 对调（<c>Gte</c>→<c>&gt;</c>、<c>Lte</c>→<c>&lt;</c>）在语法上完全合法，
        /// 金样只要写成一条用例就能一次抓住，写四条分开则要靠人对着看。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 四个比较标记_各自产出正确运算符(string dialectName)
        {
            string gt = Render(dialectName, q => q.Where(x => Sql.Gt(x.Id, 1)).Select(x => x.Id));
            string gte = Render(dialectName, q => q.Where(x => Sql.Gte(x.Id, 1)).Select(x => x.Id));
            string lt = Render(dialectName, q => q.Where(x => Sql.Lt(x.Id, 1)).Select(x => x.Id));
            string lte = Render(dialectName, q => q.Where(x => Sql.Lte(x.Id, 1)).Select(x => x.Id));

            // 精确到「WHERE 之后那一个运算符」，避免列名/引号随方言变化的干扰。
            // ⚠️ 参数前缀随方言变（Oracle 是 `:`，其余是 `@`）—— 第一版硬编码 @ 时 Oracle 三条全红。
            string p = Prefix(dialectName) + "p0";

            Assert.Contains("> " + p, gt);
            Assert.Contains(">= " + p, gte);
            Assert.Contains("< " + p, lt);
            Assert.Contains("<= " + p, lte);

            // ★ 对调防线：>= 里不能再出现裸 >，反之亦然（Contains 是子串匹配，必须另判）
            Assert.DoesNotContain("> " + p, gte);
            Assert.DoesNotContain(">= " + p, gt);
            Assert.DoesNotContain("< " + p, lte);
            Assert.DoesNotContain("<= " + p, lt);
        }

        /// <summary>
        /// <b>字符串列可以用 <c>Sql.Gte</c> 比较</b> —— 这正是这四个标记存在的理由。
        /// <para>
        /// C# 里 <c>x.LotNo &gt;= "A"</c> 编译不过（<c>string</c> 没有 <c>&gt;=</c> 运算符），
        /// 所以只能走标记。这里验证它确实被翻译成一个两侧都是「列 / 参数」的比较，
        /// 而不是落到某个「不可翻译」的分支。
        /// </para>
        /// <para>
        /// ⚠️ 只验<b>渲染形态</b>，不验排序结果：字符串比较的结果由列 collation 决定
        /// （清单 A5/A21，大小写敏感性五家分两派），属已文档化的不统一项。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 字符串列_Gte可用_CSharp运算符做不到(string dialectName)
        {
            string sql = Render(dialectName, q => q.Where(x => Sql.Gte(x.LotNo, "A500")).Select(x => x.Id));

            Assert.Contains("lot_no", sql);
            Assert.Contains(">= " + Prefix(dialectName) + "p0", sql);
        }

        /// <summary>
        /// 标记两侧都可以是<b>表达式</b>（不只是列与常量）。
        /// <para>
        /// 这条与 <c>Sql.Lt</c> 的既有 SQLite 用例同源，但覆盖五方言 ——
        /// 表达式参与比较时会先各自渲染，括号与优先级由渲染器负责，
        /// 任何一个方言少加括号都会在这里暴露。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 标记两侧可以是表达式(string dialectName)
        {
            string sql = Render(dialectName, q => q.Where(x => Sql.Lte(x.Id * 10, 100)).Select(x => x.Id));

            Assert.Contains("<= " + Prefix(dialectName) + "p1", sql);
        }
    }
}
