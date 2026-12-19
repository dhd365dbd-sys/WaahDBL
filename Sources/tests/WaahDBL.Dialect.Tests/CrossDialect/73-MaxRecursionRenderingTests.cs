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
    /// <c>ctes["x"].WithMaxRecursion(n)</c> 的五方言落点（<b>D235</b>）。
    /// <para>
    /// <b>为什么必须逐方言钉</b>：<c>OPTION (MAXRECURSION n)</c> 是 SQL Server 的<b>语句级</b>语法
    /// （默认上限 100，允许 0–32767）。另外四家<b>没有</b>这条语法，但情况并不相同：
    /// <list type="bullet">
    /// <item><b>MySQL</b>：上限是会话变量 <c>@@cte_max_recursion_depth</c>（默认 1000），
    ///   <b>没有</b>语句级写法 ⇒ 构建期否决（静默忽略 = 用户以为已生效，实际 1001 层就炸）；
    ///   真库实测报文：<c>Recursive query aborted after 1001 iterations.</c></item>
    /// <item><b>PG / Oracle / SQLite</b>：<b>无上限</b>（实测 1200 层直接通过）⇒ 无操作。
    ///   请求本来就已经满足，省略不是降级。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ★ 本文件同时钉反面：<b>没有设置就一个字符都不该多出来</b>，设了也只有 SQL Server 会写。
    /// </para>
    /// </summary>
    public class MaxRecursionRenderingTests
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

        private static WaahDBLContext Create(string dialectName, bool pretty)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            if (pretty)
            {
                options.Format = new SqlFormatOptions();
                options.Format.Enabled = true;
            }

            return new WaahDBLContext(options);
        }

        /// <summary>递归 BOM 的锚点 + 递归成员（与 <c>10-CteRenderingTests</c> 同一形状）。</summary>
        private static void LoadBom(WaahDBLContext db, CteSet<CteBomRow> ctes, string name)
        {
            LoadBom(db, ctes[name], ctes[name, "t"]);
        }

        /// <summary>
        /// 同上，但定义体与自引用表位<b>分开传</b> —— 一个集合里有多份 CTE 时
        /// （<c>CteSet&lt;A, B&gt;</c> 不是 <c>CteSet&lt;A&gt;</c>），只能这样逐个装载。
        /// </summary>
        private static void LoadBom(WaahDBLContext db, CteBody body, TableSlot self)
        {
            // 别名沿用 "m" / "c" / "t"：每个 CTE 体是**独立的子查询作用域**，
            // 同一语句里两份定义各用一遍同名别名互不冲突（派生表各层各自解析）。
            body.Body = db.From<CteMaterial>(db["m"])
                .Where<CteMaterial>(m => m.ParentId == null)
                .Select<CteMaterial, CteBomRow>(m => new CteBomRow
                {
                    Id = m.Id,
                    Path = m.Name,
                    Level = 1
                });

            body.UnionAll(
                db.From<CteMaterial, CteBomRow>(db["c"], self)
                    .InnerJoin<CteMaterial, CteBomRow>((c, t) => c.ParentId == t.Id)
                    .Select<CteMaterial, CteBomRow, CteBomRow>((c, t) => new CteBomRow
                    {
                        Id = c.Id,
                        Path = t.Path + " / " + c.Name,
                        Level = t.Level + 1
                    }));
        }

        /// <summary>渲染「递归 CTE + 消费查询」的完整 SQL（可指定上限，null = 不设置）。</summary>
        private static string RenderRecursive(string dialectName, int? maxRecursion, bool pretty = false)
        {
            using (WaahDBLContext db = Create(dialectName, pretty))
            {
                CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom_tree");
                LoadBom(db, ctes, "bom_tree");

                if (maxRecursion.HasValue)
                {
                    ctes["bom_tree"].WithMaxRecursion(maxRecursion.Value);
                }

                return db.From<CteBomRow>(ctes["bom_tree", "x"])
                    .Select<CteBomRow, CteBomRow>(b => new CteBomRow
                    {
                        Id = b.Id,
                        Path = b.Path,
                        Level = b.Level
                    })
                    .ToRendered().Sql;
            }
        }

        // ═══════════════ SQL Server：唯一会渲染 OPTION 的一家 ═══════════════

        [Fact]
        public void SqlServer_设置上限_渲染OPTION_MAXRECURSION()
        {
            string sql = RenderRecursive("SqlServer", 500);

            Assert.Contains("OPTION (MAXRECURSION 500)", sql);

            // 必须是**语句末尾**（OPTION 是整条语句的尾子句；跑到 WITH 前面就是语法错）。
            Assert.EndsWith("OPTION (MAXRECURSION 500)", sql.TrimEnd());
        }

        [Fact]
        public void SqlServer_零表示无上限()
        {
            // SQL Server 自己的约定：0 = 不限制。
            string sql = RenderRecursive("SqlServer", 0);

            Assert.Contains("OPTION (MAXRECURSION 0)", sql);
        }

        [Fact]
        public void SqlServer_未设置_不渲染任何OPTION()
        {
            // ★ 反面：不设置就一个字符都不多 —— 否则每条递归查询都会被加上尾子句。
            string sql = RenderRecursive("SqlServer", null);

            Assert.DoesNotContain("OPTION", sql);
        }

        [Fact]
        public void SqlServer_美化格式_OPTION仍在末尾()
        {
            string sql = RenderRecursive("SqlServer", 200, pretty: true);

            Assert.Contains("OPTION (MAXRECURSION 200)", sql);
            Assert.EndsWith("OPTION (MAXRECURSION 200)", sql.TrimEnd());
        }

        /// <summary>
        /// <b>一条语句只能有一个 OPTION</b>：两个 CTE 各设不同值时取<b>最大值</b>。
        /// <para>
        /// 取最大 = 最宽松：放松上限不改变结果正确性，只降低失控递归的保护强度；
        /// 取最小则会静默截掉别人明确要求的深度。
        /// </para>
        /// </summary>
        [Fact]
        public void SqlServer_多个CTE各设不同值_取最大值()
        {
            using (WaahDBLContext db = Create("SqlServer", false))
            {
                CteSet<CteBomRow, CteBomRow> ctes = db.Ctes<CteBomRow, CteBomRow>("a", "b");

                LoadBom(db, ctes["a"], ctes["a", "t"]);

                // b 不是递归的，但同样可以声明深度 —— 这里只为验证「合流取最大」。
                ctes["b"].Body = db.From<CteMaterial>(db["m2"])
                    .Select<CteMaterial, CteBomRow>(m => new CteBomRow
                    {
                        Id = m.Id,
                        Path = m.Name,
                        Level = 1
                    });

                ctes["a"].WithMaxRecursion(2000);
                ctes["b"].WithMaxRecursion(500);

                string sql = db.From<CteBomRow>(ctes["a", "x"])
                    .Select<CteBomRow, CteBomRow>(r => new CteBomRow
                    {
                        Id = r.Id,
                        Path = r.Path,
                        Level = r.Level
                    })
                    .ToRendered().Sql;

                Assert.Contains("OPTION (MAXRECURSION 2000)", sql);
                Assert.DoesNotContain("MAXRECURSION 500", sql);
                // 只出现一次（多个 OPTION 是语法错）。
                Assert.Equal(1, CountOccurrences(sql, "OPTION (MAXRECURSION"));
            }
        }

        /// <summary>
        /// <b>先渲染、后设置，第二次必须生效</b>（缓存失效回归钉）。
        /// <para>
        /// <c>CteBody.ToCteNode()</c> 把「锚点 + 递归成员」组装成一个 <c>CteNode</c> 并<b>缓存</b>
        /// 在 <c>_node</c> 上；<c>WithMaxRecursion</c> 只改一个字段，若不把这个缓存置空，
        /// 渲染器读到的仍是<b>旧节点</b>（<c>MaxRecursion == null</c>）⇒ 设置静默丢失，
        /// 而且症状是「有时生效、有时不生效」（取决于先后顺序），最难查。
        /// </para>
        /// <para>
        /// 同一处理在 <c>Combine</c> 里已有先例（体变了 ⇒ <c>_node</c> / <c>_isRecursive</c> 双双失效）。
        /// </para>
        /// </summary>
        [Fact]
        public void SqlServer_先渲染再设置_第二次生效()
        {
            using (WaahDBLContext db = Create("SqlServer", false))
            {
                CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom_tree");
                LoadBom(db, ctes, "bom_tree");

                // 第一次：还没设置 ⇒ 不该有 OPTION（同时把 _node 缓存填上）。
                string before = db.From<CteBomRow>(ctes["bom_tree", "x"])
                    .Select<CteBomRow, CteBomRow>(b => new CteBomRow
                    {
                        Id = b.Id,
                        Path = b.Path,
                        Level = b.Level
                    })
                    .ToRendered().Sql;

                Assert.DoesNotContain("OPTION", before);

                ctes["bom_tree"].WithMaxRecursion(700);

                // 第二次：设置之后必须出现在末尾（证明缓存被正确失效）。
                string after = db.From<CteBomRow>(ctes["bom_tree", "x"])
                    .Select<CteBomRow, CteBomRow>(b => new CteBomRow
                    {
                        Id = b.Id,
                        Path = b.Path,
                        Level = b.Level
                    })
                    .ToRendered().Sql;

                Assert.Contains("OPTION (MAXRECURSION 700)", after);
                Assert.EndsWith("OPTION (MAXRECURSION 700)", after.TrimEnd());
            }
        }

        // ═══════════ PostgreSQL / Oracle / SQLite：无上限 ⇒ 无操作 ═══════════

        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 无上限方言_设置后不渲染且不抛(string dialectName)
        {
            // 这三家没有递归深度上限（实测 1200 层通过）⇒ 请求已满足，不渲染、不抛。
            string sql = RenderRecursive(dialectName, 500);

            Assert.DoesNotContain("OPTION", sql);
            Assert.Contains("WITH", sql);
        }

        // ═══════════════ MySQL：只有会话级设置 ⇒ 构建期否决 ═══════════════

        [Fact]
        public void MySql_构建期否决_并指路会话变量()
        {
            using (WaahDBLContext db = Create("MySql", false))
            {
                CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom_tree");
                LoadBom(db, ctes, "bom_tree");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { ctes["bom_tree"].WithMaxRecursion(500); });

                // ★ 钉能力名：只断类型会被别的 NotSupportedException 顶包。
                Assert.Equal("CTE 递归深度上限", ex.Feature);
                Assert.Contains("cte_max_recursion_depth", ex.Message);
                Assert.Contains("SET SESSION", ex.Message);
                Assert.Contains("1000", ex.Message);
            }
        }

        [Fact]
        public void MySql_不设置上限时_照常渲染()
        {
            // ★ 反面：否决只发生在调用 WithMaxRecursion 那一刻，不影响普通递归 CTE。
            string sql = RenderRecursive("MySql", null);

            Assert.DoesNotContain("OPTION", sql);
            Assert.Contains("WITH RECURSIVE", sql);
        }

        // ═══════════════ 值域：0–32767（SQL Server 的硬边界） ═══════════════

        [Theory]
        [InlineData(32768)]
        [InlineData(-1)]
        [InlineData(int.MaxValue)]
        public void 越界值_构建期抛(int maxRecursion)
        {
            using (WaahDBLContext db = Create("SqlServer", false))
            {
                CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom_tree");
                LoadBom(db, ctes, "bom_tree");

                // 真库实测：32768 →「The value … exceeds the allowed maximum of 32767」；
                // -1 →「Incorrect syntax near '-'」。两条都在构建期拦掉，不发给数据库。
                Assert.Throws<ArgumentOutOfRangeException>(
                    delegate { ctes["bom_tree"].WithMaxRecursion(maxRecursion); });
            }
        }

        [Fact]
        public void 边界值32767_放行()
        {
            string sql = RenderRecursive("SqlServer", 32767);

            Assert.Contains("OPTION (MAXRECURSION 32767)", sql);
        }

        private static int CountOccurrences(string text, string needle)
        {
            int count = 0;
            int index = 0;

            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }

            return count;
        }
    }
}
