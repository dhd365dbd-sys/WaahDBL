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
    /// 集合运算的跨方言渲染（主计划 §4.6）。
    /// <para>
    /// <b>为什么单独成文件</b>：差集关键字是五库里唯一一处"同一个算子、名字不同"的地方 ——
    /// SQL Server / PostgreSQL / MySQL / SQLite 用 <c>EXCEPT</c>，Oracle 没有 EXCEPT 关键字，
    /// 只有等价的 <c>MINUS</c>。
    /// </para>
    /// <para>
    /// <b>为什么断言渲染结果而不是开关字段</b>：这条差异原先由 Core 的
    /// <c>RenderSwitches.ExceptUsesMinus</c> 表达，随"SQL 生成归 provider"一起删除后，
    /// 各家把它写进了自己的渲染器。若继续断言字段，等于断言一个已不存在的东西；
    /// 若直接删掉旧测试，这条差异就<b>失去覆盖</b>。所以这里改为断言渲染出的 SQL 文本。
    /// </para>
    /// </summary>
    public class SetOperationRenderingTests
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

        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 差集：仅 Oracle 输出 MINUS，其余四家输出 EXCEPT。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", " EXCEPT ")]
        [InlineData("PostgreSql", " EXCEPT ")]
        [InlineData("MySql", " EXCEPT ")]
        [InlineData("Oracle", " MINUS ")]
        [InlineData("Sqlite", " EXCEPT ")]
        public void 差集_关键字_五方言(string dialectName, string expectedKeyword)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var left = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var right = db.From<TinyProbe>("b").Select(x => new { x.Id });

                string sql = left.Except(right).ToRendered().Sql;

                Assert.Contains(expectedKeyword, sql);
            }
        }

        /// <summary>
        /// 差集的反向确认：Oracle 绝不出现 EXCEPT，其余四家绝不出现 MINUS。
        /// <para>
        /// 只断言"包含"是不够的 —— 若某家把两个关键字都写了出来（比如留下了旧分支），
        /// 上一条照样通过。这条把反向一并钉死。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer", " MINUS ")]
        [InlineData("PostgreSql", " MINUS ")]
        [InlineData("MySql", " MINUS ")]
        [InlineData("Oracle", " EXCEPT ")]
        [InlineData("Sqlite", " MINUS ")]
        public void 差集_不出现对方的关键字(string dialectName, string forbiddenKeyword)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var left = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var right = db.From<TinyProbe>("b").Select(x => new { x.Id });

                string sql = left.Except(right).ToRendered().Sql;

                Assert.DoesNotContain(forbiddenKeyword, sql);
            }
        }

        /// <summary>
        /// UNION / UNION ALL / INTERSECT 五库同形，无任何方言差异 —— 与差集形成对照。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 并集与交集_五库同形(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });
                var c = db.From<TinyProbe>("c").Select(x => new { x.Id });

                Assert.Contains(" UNION ", a.Union(b).ToRendered().Sql);
                Assert.Contains(" UNION ALL ", a.UnionAll(b).ToRendered().Sql);
                Assert.Contains(" INTERSECT ", a.Intersect(c).ToRendered().Sql);
            }
        }

        // ────────────── V84：compound 结尾的排序 / 分页挂在 SetOperationNode 自身上 ──────────────
        // ★ 之前是「外层再套一条 SELECT * FROM (…) AS "sq"，排序分页挂在那条 SELECT 上」，
        //   于是哪怕完全没写排序分页也会多一层无意义嵌套。改为节点自挂后，
        //   五方言都直接渲染成 `… UNION … ORDER BY … LIMIT …`。

        /// <summary>
        /// compound 结尾同时带排序与分页：**不再外套 <c>SELECT * FROM (…) AS "sq"</c>**，
        /// 排序与分页直接落在 compound 末尾（各库用各自的分页语法）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", " OFFSET 0 ROWS FETCH NEXT 10 ROWS ONLY")]
        [InlineData("PostgreSql", " LIMIT 10")]
        [InlineData("MySql", " LIMIT 10")]
        [InlineData("Oracle", " FETCH FIRST 10 ROWS ONLY")]
        [InlineData("Sqlite", " LIMIT 10")]
        public void V84_compound结尾排序分页_不套外层包装(string dialectName, string paginationTail)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });

                string sql = a.Union(b).OrderBy(x => new object[] { x.Id }).Take(10).ToRendered().Sql;

                // ① 外层那层派生表没有了
                Assert.DoesNotContain("SELECT * FROM", sql);

                // ② 排序 + 分页落在 compound 末尾
                Assert.Contains(" ORDER BY ", sql);
                Assert.EndsWith(paginationTail, sql);

                // ③ 排序项是结果列 —— compound 层没有表别名空间，不能带 "sq"."Col"
                Assert.DoesNotContain("sq", sql);
            }
        }

        /// <summary>
        /// compound 结尾只带排序、不带分页：同样不套外层包装，且不能被误判成
        /// 「成员自带排序」（那是另一条规则，必须配分页，见 <c>SetOperationMemberWrapper</c>）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void V84_compound结尾只排序_不套外层包装(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });

                string sql = a.Union(b).OrderBy(x => new object[] { x.Id }).ToRendered().Sql;

                Assert.DoesNotContain("SELECT * FROM", sql);
                Assert.Contains(" ORDER BY ", sql);
                Assert.DoesNotContain("sq", sql);
            }
        }

        /// <summary>
        /// Skip + Take 在 compound 结尾：各库的 OFFSET 形态。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", " OFFSET 5 ROWS FETCH NEXT 10 ROWS ONLY")]
        [InlineData("PostgreSql", " LIMIT 10 OFFSET 5")]
        [InlineData("MySql", " LIMIT 10 OFFSET 5")]
        [InlineData("Oracle", " OFFSET 5 ROWS FETCH NEXT 10 ROWS ONLY")]
        [InlineData("Sqlite", " LIMIT 10 OFFSET 5")]
        public void V84_compound结尾跳过加取行_五方言(string dialectName, string paginationTail)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });

                string sql = a.Union(b)
                    .OrderBy(x => new object[] { x.Id })
                    .Skip(5)
                    .Take(10)
                    .ToRendered().Sql;

                Assert.DoesNotContain("SELECT * FROM", sql);
                Assert.EndsWith(paginationTail, sql);
            }
        }

        // ────────────── V44：括号判据的方言分组模型（A 标准 / B Oracle 保守 / C SQLite 无括号档） ──────────────
        // ★★ 接口边界（编译期钉死）：IProjection.XXX(IProjection) 与 ISetQuery.XXX(ISetQuery)
        //    形参不同、不可混用 ⇒ API 只能构造「叶 op 叶」与「复合 op 复合」。

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void V44_双侧复合_同族_五家一律平铺(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });
                var c = db.From<TinyProbe>("c").Select(x => new { x.Id });
                var d = db.From<TinyProbe>("d").Select(x => new { x.Id });

                // (a ∪all b) ∪all (c ∪all d) —— 同族可结合 ⇒ 五家一律平铺（含 SQLite）
                string sql = a.UnionAll(b).UnionAll(c.UnionAll(d)).ToRendered().Sql;

                Assert.DoesNotContain(") UNION ALL ", sql);
                Assert.DoesNotContain("UNION ALL (", sql);
                Assert.Contains(" UNION ALL ", sql);
            }
        }

        [Theory]
        [InlineData("SqlServer", true)]
        [InlineData("PostgreSql", true)]
        [InlineData("MySql", true)]
        [InlineData("Oracle", true)]
        [InlineData("Sqlite", false)]
        public void V44_双侧复合_异族_四家右括号_SQLite构建期抛(string dialectName, bool shouldRender)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });
                var c = db.From<TinyProbe>("c").Select(x => new { x.Id });
                var d = db.From<TinyProbe>("d").Select(x => new { x.Id });

                // (a ∪ b) ∪all (c ∪ d)：左平铺（同级 + 左结合）/ 右不同族（去重语义不同）⇒ 括号。
                // SQLite 文法里没有括号档 ⇒ 构建期否决，而不是产出跑不通的 SQL。
                if (shouldRender)
                {
                    string sql = a.Union(b).UnionAll(c.Union(d)).ToRendered().Sql;
                    Assert.DoesNotContain(") UNION ALL ", sql);
                    Assert.Contains(" UNION ALL (", sql);
                }
                else
                {
                    WaahDBL.NotSupportedException ex =
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { a.Union(b).UnionAll(c.Union(d)); });
                    Assert.Equal("集合运算括号", ex.Feature);
                }
            }
        }

        [Theory]
        [InlineData("SqlServer", true)]
        [InlineData("PostgreSql", true)]
        [InlineData("MySql", true)]
        [InlineData("Oracle", true)]
        [InlineData("Sqlite", false)]
        public void V44_联合作交集操作数_四家两侧括号_SQLite构建期抛(string dialectName, bool shouldRender)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });
                var c = db.From<TinyProbe>("c").Select(x => new { x.Id });

                // (a ∪ b) ∩ (c ∪ b)：子(∪) 松于 父(∩) ⇒ A 档两侧都括号；
                // Oracle 档涉及 ∩ ⇒ 一律括号；SQLite 两侧都无从加括号 ⇒ 构建期否决。
                if (shouldRender)
                {
                    string sql = a.Union(b).Intersect(c.Union(b)).ToRendered().Sql;
                    Assert.Contains(") INTERSECT (", sql);
                }
                else
                {
                    WaahDBL.NotSupportedException ex =
                        Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { a.Union(b).Intersect(c.Union(b)); });
                    Assert.Equal("集合运算括号", ex.Feature);
                }
            }
        }

        [Theory]
        [InlineData("SqlServer", false)]
        [InlineData("PostgreSql", false)]
        [InlineData("MySql", false)]
        [InlineData("Oracle", true)]
        [InlineData("Sqlite", false)]
        public void V44_交集作左操作数_唯Oracle保守加括号(string dialectName, bool expectWrap)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });
                var c = db.From<TinyProbe>("c").Select(x => new { x.Id });
                var d = db.From<TinyProbe>("d").Select(x => new { x.Id });

                // (a ∩ b) ∪ (c ∪ d)：
                //   A 档：子(∩) 比父(∪) 紧 ⇒ 平铺；右侧同族 ⇒ 平铺 ⇒ 全裸
                //   ★ B 档（Oracle）：涉及 ∩ ⇒ 一律括号 —— 官方预告将来 INTERSECT 会变紧，
                //     只有显式括号才能让生成的 SQL 在今天与将来两种语义下都对。
                //   C 档：全同级左结合 ⇒ 左侧平铺（内层两侧也都无需括号）⇒ 与 A 档同形
                string sql = a.Intersect(b).Union(c.Union(d)).ToRendered().Sql;

                if (expectWrap)
                {
                    Assert.Contains(") UNION ", sql);
                }
                else
                {
                    Assert.DoesNotContain(") UNION ", sql);
                }
            }
        }
    }
}
