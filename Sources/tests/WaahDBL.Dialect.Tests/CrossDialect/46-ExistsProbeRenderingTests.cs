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
    /// <c>Any()</c> 的产物：从 <c>COUNT(*) &gt; 0</c> 改成 <c>EXISTS</c>。
    /// <para>
    /// <b>为什么断言文本而不是行为</b>：两种实现的<b>返回值完全一样</b>，只有执行计划不同 ——
    /// 行为测试永远区分不开「跑了 COUNT」和「跑了 EXISTS」。要防止有人改回 COUNT，
    /// 只能钉住产物形态。
    /// </para>
    /// <para>
    /// <b>为什么需要 <c>RenderAnySql</c> 这条 internal 出口</b>：<c>Any()</c> 只回 <c>bool</c>，
    /// 不像 <c>ToList()</c> 那样有 <c>ToRendered()</c> 可看。没有出口就只能靠真库倒推。
    /// </para>
    /// </summary>
    public class ExistsProbeRenderingTests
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

        /// <summary>
        /// 五方言统一：<c>Any()</c> 是 <c>CASE WHEN EXISTS (SELECT 1 …)</c>，绝不出现 <c>COUNT</c>。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Any_渲染成EXISTS_不出现COUNT(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                QueryBuilder<TinyProbe> query = (QueryBuilder<TinyProbe>)db.From<TinyProbe>("a");

                string sql = query.RenderAnySql().Sql;

                Assert.Contains("CASE WHEN EXISTS", sql);
                Assert.Contains("SELECT 1 FROM", sql);
                Assert.DoesNotContain("COUNT(", sql);
            }
        }

        /// <summary>
        /// <b>B44 / D319：<c>Skip(n).Take(m).Any()</c> 必须与 <c>ToList()</c> 抛同一条报文</b>。
        /// <para>
        /// <b>缺陷</b>：<c>PaginationOrderByGuard</c> 只挂在 <c>GuardSet.SelectChain</c> /
        /// <c>SetOperation</c> 上，而 <c>Any()</c> 走 <c>CteOnly</c> —— 于是
        /// <c>Skip(2).Take(1).Any()</c> 构建期一声不吭，渲染出
        /// <c>EXISTS (… OFFSET 2 ROWS FETCH NEXT 1 ROWS ONLY)</c>，
        /// 而 SQL Server 的 <c>OFFSET…FETCH</c> 没有 <c>ORDER BY</c> 就是语法错误。
        /// </para>
        /// <para>
        /// <b>为什么 PG 不抛</b>：Postgres 允许无 <c>ORDER BY</c> 的 <c>OFFSET</c>（结果不确定但不报错），
        /// 所以守卫按方言能力判。这条对照也钉住了「不能一刀切」。
        /// </para>
        /// </summary>
        [Fact]
        public void Any_SkipTake无排序_SqlServer构建期拒绝()
        {
            using (WaahDBLContext db = CreateContext("SqlServer"))
            {
                // ★ 用户的原始写法：Skip/Take 在**投影链**上，Any() 再走 EXISTS 探测。
                IProjection<TinyProbe> query =
                    db.From<TinyProbe>("a").Select(x => x).Skip(2).Take(1);

                // 构建期就抛，不需要连接 —— 与 `.Skip(2).Take(1).ToList()` 同一条报文。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { query.Any(); });

                Assert.Contains("ORDER BY", ex.Message);
            }
        }

        /// <summary>
        /// <b>对照：PG 允许无 <c>ORDER BY</c> 的 <c>OFFSET</c> ⇒ 探测子查询照常渲染</b>。
        /// <para>守卫按方言能力判，不是一刀切 —— 这条钉住「别为了修 SS 把四家一起拦了」。</para>
        /// </summary>
        [Fact]
        public void Any_SkipTake无排序_PostgreSql放行()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                IProjection<TinyProbe> query =
                    db.From<TinyProbe>("a").Select(x => x).Skip(2).Take(1);

                string sql = query.ToRendered().Sql;

                Assert.Contains("OFFSET", sql);
            }
        }

        /// <summary>
        /// 只有 Oracle 需要补 <c>FROM dual</c>：它的 SELECT 语法强制要数据源，
        /// 其余四家允许无 FROM 的标量查询。
        /// <para>
        /// 反向断言同样重要 —— 若五家都补 dual，前三家直接语法错，但上面那条仍会通过。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer", false)]
        [InlineData("PostgreSql", false)]
        [InlineData("MySql", false)]
        [InlineData("Oracle", true)]
        [InlineData("Sqlite", false)]
        public void Any_仅Oracle补dual(string dialectName, bool expectsDual)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                QueryBuilder<TinyProbe> query = (QueryBuilder<TinyProbe>)db.From<TinyProbe>("a");

                string sql = query.RenderAnySql().Sql;

                if (expectsDual)
                {
                    Assert.Contains("FROM dual", sql);
                }
                else
                {
                    Assert.DoesNotContain("dual", sql);
                }
            }
        }

        /// <summary>
        /// <c>Where</c> 必须落进 EXISTS 的子查询，而不是被丢掉 ——
        /// 丢掉的后果是「有任意一行就返回 true」，过滤条件形同虚设。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Any_Where落进EXISTS子查询(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                QueryBuilder<TinyProbe> query =
                    (QueryBuilder<TinyProbe>)db.From<TinyProbe>("a").Where(x => x.Id > 5);

                string sql = query.RenderAnySql().Sql;

                Assert.Contains("WHERE", sql);
                Assert.Contains("Id", sql);
            }
        }

        /// <summary>
        /// 投影链（<c>Select</c> 之后）的 <c>Any()</c> 同样是 EXISTS。
        /// <para>
        /// 这条链是独立实现（<c>ProjectionBuilder</c>），与表链分头写 —— 只改一处会漏。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 投影链Any_渲染成EXISTS(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                ProjectionBuilder<IdRow> projection =
                    (ProjectionBuilder<IdRow>)db.From<TinyProbe>("a").Select(x => new IdRow { Id = x.Id });

                string sql = projection.RenderAnySql().Sql;

                Assert.Contains("CASE WHEN EXISTS", sql);
                Assert.DoesNotContain("COUNT(", sql);
            }
        }

        /// <summary>
        /// 集合运算链的 <c>Any()</c>：compound 不能直接当 EXISTS 的子查询，
        /// 必须先包派生表 —— <c>EXISTS (SELECT 1 FROM (A UNION B) AS "sq")</c>。
        /// <para>
        /// 三个要点：① 有 EXISTS；② 有 UNION（没退化成只查一边）；
        /// ③ 有派生表（否则渲染器会因「EXISTS 的子查询不是 SELECT」直接失败）。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 集合运算Any_包派生表后EXISTS(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                IProjection<IdRow> left = db.From<TinyProbe>("a").Select(x => new IdRow { Id = x.Id });
                IProjection<IdRow> right = db.From<TinyProbe>("b").Select(x => new IdRow { Id = x.Id });

                SetOperationBuilder<IdRow> set = (SetOperationBuilder<IdRow>)left.Union(right);

                string sql = set.RenderAnySql().Sql;

                Assert.Contains("CASE WHEN EXISTS", sql);
                Assert.Contains("UNION", sql);
                Assert.Contains("sq", sql);
                Assert.DoesNotContain("COUNT(", sql);
            }
        }

        /// <summary>命名投影类型 —— 匿名类型写不进泛型实参，测试要 cast 回具体 builder。</summary>
        public class IdRow
        {
            public int Id { get; set; }
        }
    }
}
