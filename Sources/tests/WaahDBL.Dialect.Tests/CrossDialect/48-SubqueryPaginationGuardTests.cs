using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>子查询 / APPLY 链里的 <c>Take(-1)</c> / <c>Skip(-1)</c> 必须同样被构建期否决</b>（B34 / D323）。
    /// <para>
    /// <b>缺陷</b>：<c>PageRange.RequireNonNegative</c> 只有 4 个调用点，全在 builder 层
    /// （<c>ProjectionBuilder.Skip/Take</c>、<c>SetOperationBuilder.Skip/Take</c>）。
    /// 而子查询链的 <c>Take</c>/<c>Skip</c> 在 <c>SqlExpressionTranslator</c> 里是<b>裸赋值</b>
    /// （<c>subQuery.Take = Convert.ToInt32(Evaluate(…))</c>），6 处全都没过守卫。
    /// </para>
    /// <para>
    /// <b>后果</b>（守卫自己的文档就写着）：SQLite 的 <c>LIMIT -1</c> 是<b>合法语法</b>，
    /// 含义是「无限制」⇒ <c>Take(-1)</c> 静默返回全表。于是 <c>Any()</c> 恒 true、
    /// <c>Where</c> 条件整体失效、结果集膨胀。而其余四家会报错 ——
    /// 典型的「四家绿、SQLite 静默错」。
    /// </para>
    /// <para>
    /// <b>为什么这是遗漏而不是有意</b>：同一个 <c>switch</c> 里，<c>Page</c> 分支走
    /// <c>PageRange.ComputeSkip</c>（内部会对 <c>pageNumber / pageSize &lt; 1</c> 抛），
    /// 而紧挨着的 <c>Take</c> / <c>Skip</c> 两个 case 完全没拦。
    /// </para>
    /// </summary>
    public class SubqueryPaginationGuardTests
    {
        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer":
                    return new SqlServerDialect();
                case "PostgreSql":
                    return new PostgreSqlDialect();
                case "Sqlite":
                    return new SqliteDialect();
                default:
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        /// <summary>
        /// <b>子查询里的 <c>Take(-1)</c> ⇒ 构建期抛</b>（修前不抛，SQLite 上静默返回全表）。
        /// </summary>
        [Fact]
        public void 子查询Take负值_构建期拒绝()
        {
            using (WaahDBLContext db = CreateContext("Sqlite"))
            {
                ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.From<TinyProbe>("a")
                        .Where(x => db.From<TinyProbe>("b").Select(y => y).Take(-1).Any())
                        .ToRendered();
                });

                Assert.Contains("不能为负", ex.Message);
            }
        }

        /// <summary><b>子查询里的 <c>Skip(-1)</c> ⇒ 构建期抛</b>（同理）。</summary>
        [Fact]
        public void 子查询Skip负值_构建期拒绝()
        {
            using (WaahDBLContext db = CreateContext("Sqlite"))
            {
                ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.From<TinyProbe>("a")
                        .Where(x => db.From<TinyProbe>("b").Select(y => y).Skip(-1).Any())
                        .ToRendered();
                });

                Assert.Contains("不能为负", ex.Message);
            }
        }

        /// <summary>
        /// <b>合法值不受影响</b>：<c>Take(0)</c> / <c>Take(5)</c> 照常渲染。
        /// <para>这条防「一刀切」—— 守卫只该拒绝负数。</para>
        /// </summary>
        [Fact]
        public void 子查询Take合法值_正常渲染()
        {
            using (WaahDBLContext db = CreateContext("Sqlite"))
            {
                string sql = db.From<TinyProbe>("a")
                    .Where(x => db.From<TinyProbe>("b").Select(y => y).Take(5).Any())
                    .ToRendered().Sql;

                Assert.Contains("LIMIT 5", sql);
            }
        }
    }
}
