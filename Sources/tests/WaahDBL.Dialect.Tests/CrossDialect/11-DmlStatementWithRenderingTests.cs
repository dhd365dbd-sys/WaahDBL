using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>语句级 WITH 用例的写入目标表。</summary>
    [Table("t_cte_target", Schema = "dbo")]
    public class CteWriteTargetProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }
    }

    /// <summary>CTE 引用行（属性名 = CTE 投影列名，无表特性）。</summary>
    public class CteNameRow
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    /// <summary>
    /// 语句级 WITH 的 DML 渲染（V22 / S2 + S3）—— 五方言的<b>位置策略</b>全覆盖。
    /// <para>
    /// 位置策略分三族：
    /// <list type="number">
    /// <item><b>语句首族</b>：SQL Server / PostgreSQL / SQLite，以及 MySQL 的 UPDATE · DELETE
    ///   —— <c>WITH c AS (…) UPDATE / DELETE …</c>；</item>
    /// <item><b>列清单族</b>：MySQL 与 Oracle 的 INSERT…SELECT
    ///   —— <c>INSERT INTO t (cols) WITH c AS (…) SELECT …</c>。因为 WITH 是 SELECT 自己的子句，
    ///   而 INSERT 能挂载它的位置只有"值来源"，所以它必然落在列清单之后；</item>
    /// <item><b>下沉族</b>：Oracle 的 UPDATE / DELETE —— Oracle 语法里没有语句首 WITH，
    ///   定义只能挂进 SET 的标量子查询（<c>= (WITH …)</c>）或 WHERE 的子查询（<c>IN (WITH …)</c>）。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>断言策略刻意不逐字符对期望串</b>：本组锁的是「位置」不变量 ——
    /// WITH 落在哪儿、整句出现几次、有没有跑错地方。逐字符对串是既有
    /// <c>10-CteRenderingTests</c> 的职责（那边锁 CTE 定义体本身）；
    /// 这里若照渲染器抄一份期望串，用例只会退化成复读机（上一批"非法 SQL 期望串"的教训）。
    /// </para>
    /// <para>
    /// UPDATE / DELETE 走<b>直喂 AST</b>（<c>new UpdateNode(…)</c> + <c>With.Add(…)</c>）：
    /// 渲染器对语句级 WITH 的支持必须独立于 Api 层成立 —— 与 <c>17-Join</c> 里
    /// 「绕过 Api 层直喂 AST」的做法同源。（V29 之后 DML 的定义区由**表位**带入，
    /// 路径是 <c>db.Update&lt;Row&gt;(ctes[…])</c>；本组刻意仍不走它，
    /// 免得把渲染器行为与构建器行为绑死。）
    /// </para>
    /// </summary>
    public class DmlStatementWithRenderingTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "Sqlite": return new SqliteDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;

            options.Format = new SqlFormatOptions();
            options.Format.Enabled = true;

            return new WaahDBLContext(options);
        }

        /// <summary>按方言风格给标识符加引号（SQL Server 方括号、MySQL 反引号、其余双引号）。</summary>
        private static string Quote(string dialectName, string identifier)
        {
            switch (dialectName)
            {
                case "SqlServer": return "[" + identifier + "]";
                case "MySql": return "`" + identifier + "`";
                default: return "\"" + identifier + "\"";
            }
        }

        /// <summary>直喂 AST：绕开 Api 层，直接用 provider 渲染器渲染。</summary>
        private static string RenderDirect(string dialectName, SqlNodeBase node)
        {
            switch (dialectName)
            {
                case "SqlServer": return new SqlServerDialect().CreateRenderer().Render(node, null).Sql;
                case "PostgreSql": return new PostgreSqlDialect().CreateRenderer().Render(node, null).Sql;
                case "Sqlite": return new SqliteDialect().CreateRenderer().Render(node, null).Sql;
                case "MySql": return new MySqlDialect().CreateRenderer().Render(node, null).Sql;
                case "Oracle": return new OracleDialect().CreateRenderer().Render(node, null).Sql;
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        /// <summary>造一个 CTE 定义体（取 Api 构建出的投影查询的底层 SELECT 节点）。</summary>
        private static CteNode BuildCte(WaahDBLContext db, string name, bool recursive)
        {
            var query = db.From<CteMaterial>()
                .Where(m => m.ParentId == null)
                .Select(m => new { m.Id, m.Name });

            SelectNode body = ((IProjectionNode)query).Node;
            return new CteNode(name, body, recursive);
        }

        /// <summary>
        /// 造一个经 Api 的定义区（INSERT 用例用，覆盖真实构建链）。
        /// <para>
        /// <b>V32 三段式</b>：<c>db.Ctes&lt;T&gt;(名)</c> 声明 → <c>ctes["名"].Body = 体</c> 装载。
        /// 定义区随后由<b>源表位</b>带入语句 —— 用户侧不写任何显式挂 WITH 的调用。
        /// </para>
        /// </summary>
        private static CteSet BuildSet(WaahDBLContext db, string name)
        {
            CteSet<CteNameRow> ctes = db.Ctes<CteNameRow>(name);

            ctes[name].Body = db.From<CteMaterial>()
                .Where<CteMaterial>(m => m.ParentId == null)
                .Select<CteMaterial, CteNameRow>(m => new CteNameRow { Id = m.Id, Name = m.Name });

            return ctes;
        }

        private static List<SetAssignment> BuildSetClause()
        {
            return new List<SetAssignment>
            {
                new SetAssignment(new ColumnNode(null, "name"), new ParamNode("p0", "X"))
            };
        }

        /// <summary>单列投影的子查询（下沉用例的挂载点）。</summary>
        private static SelectNode BuildSubQuery(WaahDBLContext db)
        {
            return ((IProjectionNode)db.From<CteMaterial>()
                .Select(m => new { m.Id })).Node;
        }

        /// <summary>多表形态的跨表谓词（JOIN 的 ON 与本用例的 WHERE 用同一个）。</summary>
        private static BinaryNode BuildJoinPredicate()
        {
            return new BinaryNode(
                BinaryOperator.Equal,
                new ColumnNode("t", "Id"),
                new ColumnNode("m", "Id"));
        }

        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }

            return count;
        }

        // ───────────────────────────── 三族位置不变量 ─────────────────────────────

        /// <summary>
        /// 语句首族：WITH 是整条语句的第一个 token，DML 关键字在其后，且整句只出现一次 WITH。
        /// </summary>
        private static void AssertWithIsAtStatementHead(string dialectName, string sql, string dmlKeyword)
        {
            Assert.StartsWith("WITH " + Quote(dialectName, "src") + " AS (", sql);
            Assert.Contains(dmlKeyword + " ", sql);

            Assert.True(
                sql.IndexOf(dmlKeyword + " ", StringComparison.Ordinal)
                    > sql.IndexOf("WITH ", StringComparison.Ordinal),
                dmlKeyword + " 必须排在 WITH 之后。实际：" + sql);

            Assert.Equal(1, CountOccurrences(sql, "WITH "));
            Assert.DoesNotContain(") WITH ", sql);
        }

        /// <summary>
        /// 列清单族（MySQL / Oracle 的 INSERT…SELECT）：WITH 紧跟列清单的右括号，
        /// 且在 SELECT 之前；绝不允许出现在语句最前。
        /// </summary>
        private static void AssertWithAfterColumnList(string dialectName, string sql)
        {
            Assert.Contains(") WITH " + Quote(dialectName, "src") + " AS (", sql);
            Assert.Contains("INSERT INTO ", sql);

            Assert.False(
                sql.StartsWith("WITH ", StringComparison.Ordinal),
                "本方言的 INSERT 不能把 WITH 放在语句首。实际：" + sql);

            Assert.True(
                sql.IndexOf("SELECT ", StringComparison.Ordinal)
                    > sql.IndexOf("WITH ", StringComparison.Ordinal),
                "WITH 必须排在 INSERT 的 SELECT 源之前。实际：" + sql);

            Assert.Equal(1, CountOccurrences(sql, "WITH "));
        }

        /// <summary>
        /// 下沉族（Oracle 的 UPDATE / DELETE）：WITH 落在子查询括号内，
        /// 由 <paramref name="marker"/>（如 <c>"IN "</c> / <c>"= "</c>）定位具体挂载点；
        /// 语句首绝不出现 WITH。
        /// </summary>
        private static void AssertWithSunkIntoSubquery(
            string dialectName,
            string sql,
            string dmlKeyword,
            string marker)
        {
            Assert.Contains(marker + "(WITH " + Quote(dialectName, "src") + " AS (", sql);

            Assert.False(
                sql.StartsWith("WITH ", StringComparison.Ordinal),
                "Oracle 没有语句首 WITH，定义必须下沉进子查询。实际：" + sql);

            Assert.True(
                sql.IndexOf("WITH ", StringComparison.Ordinal)
                    > sql.IndexOf(dmlKeyword + " ", StringComparison.Ordinal),
                "WITH 必须排在下沉点（" + dmlKeyword + " 关键字之后）。实际：" + sql);

            Assert.Equal(1, CountOccurrences(sql, "WITH "));
        }

        // ─────────────────────────── INSERT：Api 可达路径 ───────────────────────────

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Sqlite")]
        public void InsertSelect_带CTE_WITH在语句首(string dialectName)
        {
            using (WaahDBLContext db = Create(CreateDialect(dialectName)))
            {
                CteSet ctes = BuildSet(db, "src");

                // 新写法：定义区随**源表位**带入（ctes["src", "s"]），不写 .With(ctes)。
                string sql = db.InsertInto<CteWriteTargetProbe>()
                    .Columns(t => new { t.Id, t.Name })
                    .From(db.From<CteNameRow>(ctes["src", "s"])
                        .Select<CteNameRow, CteNameRow>(r => new CteNameRow { Id = r.Id, Name = r.Name }))
                    .ToRendered().Sql;

                AssertWithIsAtStatementHead(dialectName, sql, "INSERT INTO");

                // CTE 定义体与引用都在（位置对不等于内容对）。
                Assert.Contains("FROM " + Quote(dialectName, "src"), sql);
            }
        }

        /// <summary>
        /// MySQL / Oracle 的 INSERT…SELECT：这是两家唯一"WITH 不在语句首"的形态。
        /// </summary>
        [Theory]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        public void InsertSelect_带CTE_WITH在列清单之后(string dialectName)
        {
            using (WaahDBLContext db = Create(CreateDialect(dialectName)))
            {
                CteSet ctes = BuildSet(db, "src");

                string sql = db.InsertInto<CteWriteTargetProbe>()
                    .Columns(t => new { t.Id, t.Name })
                    .From(db.From<CteNameRow>(ctes["src", "s"])
                        .Select<CteNameRow, CteNameRow>(r => new CteNameRow { Id = r.Id, Name = r.Name }))
                    .ToRendered().Sql;

                AssertWithAfterColumnList(dialectName, sql);
                Assert.Contains("FROM " + Quote(dialectName, "src"), sql);
            }
        }

        // ── 已退役（V29 / P2）：原 `InsertValues_带CTE_WITH仍在语句首` 与
        //    `InsertValues_带CTE_无处安放则静默降级` 两条用例 ──
        //
        // 它们原本守的是「`INSERT … VALUES` + 定义区时 WITH 往哪儿放」：
        //   · SS / PG / SQLite → WITH 在语句首；
        //   · MySQL / Oracle  → 没有 SELECT 源、WITH 无处安放 → 静默降级（口径 B）。
        // V29 拍板 B 项把 `InsertBuilder.With(CteSet)` 删掉之后，定义区**只能**由源/目标表位带入，
        // 而 `INSERT … VALUES` 既没有源表位（列清单 + 值）、目标位也不是表位入口
        // ⇒ 该组合在 API 层**已不可表达**，比「可表达但静默降级」更强。
        // 故两条用例整体退役：不是丢掉守卫，是守卫的对象不存在了。
        //
        // ★ 口径 B（静默丢弃 CTE）已<b>整体废除</b>：Oracle 无处安放时改为<b>拒绝渲染</b>，
        //   由下面直喂 AST 的 UPDATE / DELETE 两条用例守着（断言抛 NotSupportedException）。
        //   渲染器侧见 OracleRenderer.ThrowUnplaceableStatementWith。

        // ─────────────────────── UPDATE / DELETE：直喂 AST 路径 ───────────────────────

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Sqlite")]
        [InlineData("MySql")]
        public void Update_单表带CTE_WITH在语句首(string dialectName)
        {
            using (WaahDBLContext db = Create(CreateDialect(dialectName)))
            {
                UpdateNode node = new UpdateNode(
                    new FromNode("dbo", "t_cte_target", null),
                    BuildSetClause(),
                    null);

                node.With.Add(BuildCte(db, "src", false));

                string sql = RenderDirect(dialectName, node);

                AssertWithIsAtStatementHead(dialectName, sql, "UPDATE");
            }
        }

        /// <summary>
        /// Oracle 的单表 UPDATE 若 SET / WHERE 里都没有子查询，WITH 无处下沉
        /// → <b>拒绝渲染</b>（历史上是「口径 B 静默降级」，现已废除）。
        /// <para>
        /// 废弃静默降级的理由：丢弃用户显式写的 CTE 属静默降级，若语句里还有引用它的位置
        /// （如 SET 值里的标量子查询嵌套），就会生成引用不存在 CTE 的 SQL，
        /// 直到执行期才以 <c>ORA-00942</c> 暴露。项目铁律是「不支持就抛」。
        /// </para>
        /// </summary>
        [Fact]
        public void Update_Oracle_无子查询_拒绝渲染而不是丢弃CTE()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                UpdateNode node = new UpdateNode(
                    new FromNode("dbo", "t_cte_target", null),
                    BuildSetClause(),
                    null);

                node.With.Add(BuildCte(db, "src", false));

                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(() => RenderDirect("Oracle", node));

                Assert.Equal("语句级 WITH", ex.Feature);
                Assert.Contains("UPDATE", ex.Message);
                Assert.Contains("无处安放", ex.Message);
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Sqlite")]
        [InlineData("MySql")]
        public void Delete_单表带CTE_WITH在语句首(string dialectName)
        {
            using (WaahDBLContext db = Create(CreateDialect(dialectName)))
            {
                DeleteNode node = new DeleteNode(
                    new FromNode("dbo", "t_cte_target", null),
                    null);

                node.With.Add(BuildCte(db, "src", false));

                string sql = RenderDirect(dialectName, node);

                AssertWithIsAtStatementHead(dialectName, sql, "DELETE");
            }
        }

        /// <summary>
        /// Oracle 的单表 DELETE 同理：WHERE 唯一挂载点没有子查询 ⇒ <b>拒绝渲染</b>
        /// （历史上的「静默降级」已废除，理由见 UPDATE 那条）。
        /// </summary>
        [Fact]
        public void Delete_Oracle_无子查询_拒绝渲染而不是丢弃CTE()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                DeleteNode node = new DeleteNode(
                    new FromNode("dbo", "t_cte_target", null),
                    null);

                node.With.Add(BuildCte(db, "src", false));

                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(() => RenderDirect("Oracle", node));

                Assert.Equal("语句级 WITH", ex.Feature);
                Assert.Contains("DELETE", ex.Message);
                Assert.Contains("无处安放", ex.Message);
            }
        }

        /// <summary>
        /// 多表分支的回归点：WITH 的渲染语句必须写在**分流之前**——
        /// 若有人把它挪进单表分支，多表 UPDATE/DELETE 会静默丢掉定义。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Sqlite")]
        [InlineData("MySql")]
        public void Update_多表带CTE_WITH在语句首(string dialectName)
        {
            using (WaahDBLContext db = Create(CreateDialect(dialectName)))
            {
                UpdateNode node = new UpdateNode(
                    new FromNode("dbo", "t_cte_target", "t"),
                    BuildSetClause(),
                    BuildJoinPredicate());

                node.From = new FromNode("dbo", "t_cte_target", "t");
                node.From.Joins.Add(new JoinNode(
                    JoinType.Inner,
                    new FromNode("dbo", "material", "m"),
                    BuildJoinPredicate()));

                node.With.Add(BuildCte(db, "src", false));

                string sql = RenderDirect(dialectName, node);

                AssertWithIsAtStatementHead(dialectName, sql, "UPDATE");
                Assert.Contains("material", sql);
            }
        }

        /// <summary>
        /// 多表 DELETE 只有 SS / PG / MySQL 三种骨架 —— SQLite 的多表 DELETE 是<b>既有</b>硬抛
        /// （见 <c>SqliteRenderer.RenderMultiTableDelete</c>），与 WITH 无关，故不在此列。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        public void Delete_多表带CTE_WITH在语句首(string dialectName)
        {
            using (WaahDBLContext db = Create(CreateDialect(dialectName)))
            {
                DeleteNode node = new DeleteNode(
                    new FromNode("dbo", "t_cte_target", "t"),
                    BuildJoinPredicate());

                node.From = new FromNode("dbo", "t_cte_target", "t");
                node.From.Joins.Add(new JoinNode(
                    JoinType.Inner,
                    new FromNode("dbo", "material", "m"),
                    BuildJoinPredicate()));

                node.With.Add(BuildCte(db, "src", false));

                string sql = RenderDirect(dialectName, node);

                AssertWithIsAtStatementHead(dialectName, sql, "DELETE");
                Assert.Contains("material", sql);
            }
        }

        /// <summary>
        /// SQLite 的多表 DELETE 仍是硬抛（既有防线）。
        /// <para>
        /// WITH 的渲染发生在分支分流<b>之前</b>，但异常会把整条语句否决 ——
        /// 不会产出"带 WITH 的半成品 SQL"流到外面。这条用例守的是这个次序。
        /// </para>
        /// </summary>
        [Fact]
        public void Delete_多表带CTE_SQLite仍硬抛()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                DeleteNode node = new DeleteNode(
                    new FromNode("dbo", "t_cte_target", "t"),
                    BuildJoinPredicate());

                node.From = new FromNode("dbo", "t_cte_target", "t");
                node.From.Joins.Add(new JoinNode(
                    JoinType.Inner,
                    new FromNode("dbo", "material", "m"),
                    BuildJoinPredicate()));

                node.With.Add(BuildCte(db, "src", false));

                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { RenderDirect("Sqlite", node); });

                // ★ P67b：主句改为「联表 DELETE」（消歧：不是"一次删多张表"）。
                Assert.Contains("当前方言 Sqlite 不支持联表 DELETE", ex.Message);
            }
        }

        // ───────────────────── Oracle 专有：WITH 的位置下沉 ─────────────────────

        /// <summary>
        /// Oracle 的 UPDATE 把定义下沉进 WHERE 的子查询（<c>IN (WITH …)</c>）——
        /// SET 里没有子查询时的挂载点。
        /// </summary>
        [Fact]
        public void Update_Oracle_WHERE有子查询_WITH下沉进子查询()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                UpdateNode node = new UpdateNode(
                    new FromNode("dbo", "t_cte_target", null),
                    BuildSetClause(),
                    new InSubqueryNode(new ColumnNode(null, "Id"), BuildSubQuery(db), false));

                node.With.Add(BuildCte(db, "src", false));

                string sql = RenderDirect("Oracle", node);

                AssertWithSunkIntoSubquery("Oracle", sql, "UPDATE", "IN ");
            }
        }

        /// <summary>Oracle 的 DELETE 只有 WHERE 一个挂载点，同样下沉进子查询。</summary>
        [Fact]
        public void Delete_Oracle_WHERE有子查询_WITH下沉进子查询()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                DeleteNode node = new DeleteNode(
                    new FromNode("dbo", "t_cte_target", null),
                    new InSubqueryNode(new ColumnNode(null, "Id"), BuildSubQuery(db), false));

                node.With.Add(BuildCte(db, "src", false));

                string sql = RenderDirect("Oracle", node);

                AssertWithSunkIntoSubquery("Oracle", sql, "DELETE", "IN ");
            }
        }

        /// <summary>
        /// SET 与 WHERE 各含子查询时，定义落在<b>先渲染的 SET 侧</b>
        /// （渲染次序 SET → WHERE 决定，见 <c>OracleRenderer.RenderUpdate</c>）。
        /// <para>
        /// ⚠️ 这也暴露了下沉的固有局限：WHERE 里的子查询作用域内看不到这份定义。
        /// 单引用点场景（本用例就是）不受影响；多引用点场景是 Oracle 语法本身的硬伤，
        /// 已记在计划 §十二 与 <c>SinkPendingWithIntoSubQuery</c> 的注释里。
        /// </para>
        /// </summary>
        [Fact]
        public void Update_Oracle_SET与WHERE都有子查询_WITH落在SET侧()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                List<SetAssignment> set = new List<SetAssignment>
                {
                    new SetAssignment(
                        new ColumnNode(null, "name"),
                        new ScalarSubqueryNode(BuildSubQuery(db)))
                };

                UpdateNode node = new UpdateNode(
                    new FromNode("dbo", "t_cte_target", null),
                    set,
                    new InSubqueryNode(new ColumnNode(null, "Id"), BuildSubQuery(db), false));

                node.With.Add(BuildCte(db, "src", false));

                string sql = RenderDirect("Oracle", node);

                // 下沉点在 SET 的标量子查询里，而不是 WHERE。
                AssertWithSunkIntoSubquery("Oracle", sql, "UPDATE", "= ");
                Assert.DoesNotContain("IN (WITH ", sql);
            }
        }

        // ─────────────────────────── 递归 CTE 的 RECURSIVE ───────────────────────────

        /// <summary>
        /// 语句级路径同样要按方言决定 RECURSIVE 关键字 ——
        /// 若哪天有人为 DML 另写一份 WITH 输出（而不是复用 <c>RenderWithClause</c>），这条会红。
        /// <para>
        /// 定义体用普通 SELECT：真实的递归形态（seed UNION ALL 递归）由
        /// <c>10-CteRenderingTests</c> 锁，本用例只验证 <c>IsRecursive</c> 标志在 DML 路径上生效。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Sqlite")]
        [InlineData("MySql")]
        public void Update_带递归CTE_RECURSIVE按方言决定(string dialectName)
        {
            using (WaahDBLContext db = Create(CreateDialect(dialectName)))
            {
                UpdateNode node = new UpdateNode(
                    new FromNode("dbo", "t_cte_target", null),
                    BuildSetClause(),
                    null);

                node.With.Add(BuildCte(db, "src", true));

                string sql = RenderDirect(dialectName, node);

                if (dialectName == "SqlServer")
                {
                    // SQL Server 的递归 CTE 直接 WITH cte AS (…) 就成立。
                    Assert.StartsWith("WITH " + Quote(dialectName, "src") + " AS (", sql);
                    Assert.DoesNotContain("RECURSIVE", sql);
                }
                else
                {
                    // PG / SQLite / MySQL 必须显式写 WITH RECURSIVE，否则语法错误。
                    Assert.StartsWith("WITH RECURSIVE " + Quote(dialectName, "src") + " AS (", sql);
                }

                Assert.Equal(1, CountOccurrences(sql, "WITH "));
            }
        }

        /// <summary>
        /// Oracle 的递归 CTE 走下沉路径：<c>WITH</c> 不带 RECURSIVE
        /// （Oracle 的 <c>WITH</c> 本身即支持递归，无 RECURSIVE 关键字）。
        /// <para>
        /// <b>★ 递归时必须带列别名列表</b>：Oracle 报 <c>ORA-32039</c>
        /// 「递归 WITH 子句必须具有列别名列表」。这是真库跑出来的硬要求
        /// （渲染层原用例的期望是 <c>WITH "src" AS (</c>，连库才发现缺列清单直接失败）。
        /// 故这里断言名字后紧跟 <c>(</c> —— 即列清单存在。
        /// </para>
        /// </summary>
        [Fact]
        public void Update_Oracle_带递归CTE_下沉且不带RECURSIVE()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                UpdateNode node = new UpdateNode(
                    new FromNode("dbo", "t_cte_target", null),
                    BuildSetClause(),
                    new InSubqueryNode(new ColumnNode(null, "Id"), BuildSubQuery(db), false));

                node.With.Add(BuildCte(db, "src", true));

                string sql = RenderDirect("Oracle", node);

                // 下沉进子查询 + 列清单存在（Oracle 递归硬要求）。
                Assert.Contains("IN (WITH " + Quote("Oracle", "src") + " (", sql);
                Assert.False(
                    sql.StartsWith("WITH ", StringComparison.Ordinal),
                    "Oracle 没有语句首 WITH，定义必须下沉进子查询。实际：" + sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.DoesNotContain("RECURSIVE", sql);
            }
        }

        // ─────────────────────────── 兜底：源上残留 WITH ───────────────────────────

        /// <summary>
        /// 直喂 AST 且 <c>InsertNode.SelectSource.With</c> 非空（构建层 hoisting 漏了）时，
        /// 渲染器必须<b>拒绝渲染</b>。五家一律拒绝，但理由分两种：
        /// <list type="bullet">
        /// <item>语句首族（SS / PG / SQLite）：该位置<b>非法</b> —— 会产出
        ///   <c>INSERT INTO t (cols) WITH … SELECT …</c>，五库里没一家认这个形状；</item>
        /// <item>列清单族（MySQL / Oracle）：位置本身合法，但会与语句上的定义<b>连写</b>成
        ///   <c>WITH a AS (…) WITH b AS (…) </c>。</item>
        /// </list>
        /// 两条路径的结论一致：这是构建层 hoisting 该清理的东西，渲染器不接受。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("Sqlite")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        public void 直喂AST_Insert源残留WITH_五家一律拒绝渲染(string dialectName)
        {
            using (WaahDBLContext db = Create(CreateDialect(dialectName)))
            {
                SelectNode source = ((IProjectionNode)db.From<CteMaterial>()
                    .Select(m => new { m.Id, m.Name })).Node;

                // 故意把定义留在源上（不提升到语句节点）—— 模拟 hoisting 失效。
                source.With.Add(BuildCte(db, "src", false));

                InsertNode insert = new InsertNode(
                    new FromNode("dbo", "t_cte_target", null),
                    new List<ColumnNode>
                    {
                        new ColumnNode(null, "Id"),
                        new ColumnNode(null, "name")
                    },
                    new List<IList<SqlNodeBase>>());
                insert.SelectSource = source;

                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { RenderDirect(dialectName, insert); });

                Assert.Contains("WITH", ex.Message);
            }
        }
    }
}
