using System;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>CTE 测试用的物料实体。</summary>
    [Table("material", Schema = "dbo")]
    public class CteMaterial
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "parent_id")]
        public int? ParentId { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }
    }

    /// <summary>BOM 投影类型（CTE 行类型，<b>故意不带 [Table]</b>）。</summary>
    public class CteBomRow
    {
        public int Id { get; set; }
        public string Path { get; set; }
        public int Level { get; set; }
    }

    /// <summary>
    /// 递归 CTE 的 RECURSIVE 关键字跨方言对照（主计划 §4.7.5）：
    /// PG/MySQL/SQLite 需要 WITH RECURSIVE；SQL Server/Oracle 不需要。
    /// <para>
    /// <b>V32 三段式写法</b>：<c>db.Ctes&lt;行类型&gt;(名)</c> 声明 →
    /// <c>ctes["名"].Body = 锚点</c> / <c>ctes["名"].UnionAll(成员)</c> 装载 →
    /// <c>ctes["名", "别名"]</c> 进 FROM。递归成员的自引用就用<b>本集合的表位</b>
    /// <c>ctes[本名, 别名]</c>（原静态表位 <c>db.Slot</c> 已退役）。
    /// </para>
    /// </summary>
    public class CteRenderingTests
    {
        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;

            options.Format = new SqlFormatOptions();
            options.Format.Enabled = true;

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 递归 BOM 的定义本体（锚点 = 顶层物料；成员 = 自引用 JOIN 上一层）。
        /// <para>
        /// 自引用写法：多表表池 <c>From&lt;CteMaterial, CteBomRow&gt;(db["c"], ctes["bom_tree", "t"])</c>
        /// + <c>InnerJoin&lt;…&gt;(on)</c> —— 想保留 <c>INNER JOIN … ON</c> 形状就必须显式调 InnerJoin
        /// （只用 Where 会渲染成逗号形态）。
        /// </para>
        /// <para>
        /// 返回<b>集合</b>而非定义本体：消费端要的是 <c>ctes["bom_tree", "x"]</c> 这个表位，
        /// 而表位只能从集合上取（定义本体的索引器带不了泛型）。
        /// </para>
        /// </summary>
        private static CteSet<CteBomRow> BuildBom(WaahDBLContext db)
        {
            CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom_tree");

            ctes["bom_tree"].Body = db.From<CteMaterial>(db["m"])
                .Where<CteMaterial>(m => m.ParentId == null)
                .Select<CteMaterial, CteBomRow>(m => new CteBomRow { Id = m.Id, Path = m.Name, Level = 1 });

            ctes["bom_tree"].UnionAll(
                db.From<CteMaterial, CteBomRow>(db["c"], ctes["bom_tree", "t"])
                    .InnerJoin<CteMaterial, CteBomRow>((c, t) => c.ParentId == t.Id)
                    .Select<CteMaterial, CteBomRow, CteBomRow>((c, t) => new CteBomRow
                    {
                        Id = c.Id,
                        Path = t.Path + " / " + c.Name,
                        Level = t.Level + 1
                    }));

            return ctes;
        }

        /// <summary>把定义本体包成完整查询（定义区随表位带入）。</summary>
        private static IProjection<CteBomRow> QueryBom(WaahDBLContext db)
        {
            CteSet<CteBomRow> ctes = BuildBom(db);

            return db.From<CteBomRow>(ctes["bom_tree", "x"])
                .Select<CteBomRow, CteBomRow>(b => new CteBomRow { Id = b.Id, Path = b.Path, Level = b.Level });
        }

        /// <summary>
        /// <b>兄弟 CTE 引用：定义不得嵌套</b>（缺口②，P4+ 修复）—— 五方言一起钉。
        /// <para>
        /// 触发条件：定义体里用<b>带定义区</b>的表位（<c>aSet["a", "x"]</c>）引用同集合内的兄弟 CTE。
        /// 这类表位会把 <c>a</c> 的定义并进 <c>b</c> 的<b>定义体内部</b>。
        /// </para>
        /// <para>
        /// 修前的症状：渲染出 <c>WITH a AS (…), b AS (WITH a AS (…) SELECT …)</c> ——
        /// 同一份定义出现两次，而且<b>子查询里冒出了 WITH</b>（SQL Server 直接不接受）。
        /// 局部断言（比如只检查 StartsWith("WITH")）抓不到它，必须数「<c>(WITH </c>」这个形状。
        /// </para>
        /// </summary>
        [Fact]
        public void 兄弟CTE引用_任意方言_定义不嵌套()
        {
            IDialect[] dialects = new IDialect[]
            {
                new PostgreSqlDialect(),
                new MySqlDialect(),
                new SqlServerDialect(),
                new OracleDialect(),
                new SqliteDialect()
            };

            for (int i = 0; i < dialects.Length; i++)
            {
                using (WaahDBLContext db = Create(dialects[i]))
                {
                    CteSet<CteBomRow, CteBomRow> ctes = db.Ctes<CteBomRow, CteBomRow>("a", "b");

                    ctes["a"].Body = db.From<CteMaterial>(db["m"])
                        .Select<CteMaterial, CteBomRow>(m => new CteBomRow
                        {
                            Id = m.Id,
                            Path = m.Name,
                            Level = 1
                        });

                    // ★ 带定义区的表位 —— 正是缺口②的触发条件。
                    ctes["b"].Body = db.From<CteBomRow>(ctes["a", "x"])
                        .Select<CteBomRow, CteBomRow>(r => new CteBomRow
                        {
                            Id = r.Id,
                            Path = r.Path,
                            Level = r.Level
                        });

                    Assert.Equal(2, ctes.Count);

                    string sql = db.From<CteBomRow>(ctes["b", "y"]).ToRendered().Sql;
                    string dialectName = dialects[i].Name;

                    // ① 整条语句只有一个 WITH —— 定义体里不许再起 WITH。
                    Assert.True(
                        CountOccurrences(sql, "WITH ") == 1,
                        "[" + dialectName + "] WITH 应只出现一次，实际：" + sql);

                    // ② 定义体里没有「(WITH 」这个形状 —— 这就是嵌套 WITH 的指纹。
                    Assert.False(
                        sql.Contains("(WITH "),
                        "[" + dialectName + "] 定义体里出现了嵌套 WITH：" + sql);

                    // ③ 两个定义都渲染出来了（幂等并入后各一份）。
                    Assert.True(
                        CountOccurrences(sql, " AS (") == 2,
                        "[" + dialectName + "] 应有恰好 2 个定义，实际：" + sql);

                    // ④ 引用必须指向 CTE 名 a（不是行类型类名），且被引用者的定义在前。
                    //    各家引号风格不同（" / ` / [ ]），先归一化再断言 —— 否则断言会变成
                    //    「只对写双引号的四家成立」，MySQL 一跑就红。
                    string normalized = sql
                        .Replace("\"", string.Empty)
                        .Replace("`", string.Empty)
                        .Replace("[", string.Empty)
                        .Replace("]", string.Empty);

                    Assert.True(
                        normalized.Contains("a AS ("),
                        "[" + dialectName + "] 找不到 a 的定义：" + sql);
                    Assert.True(
                        normalized.IndexOf("a AS (", StringComparison.Ordinal)
                            < normalized.IndexOf("b AS (", StringComparison.Ordinal),
                        "[" + dialectName + "] 被引用者 a 必须排在使用者 b 之前：" + sql);
                    Assert.DoesNotContain("CteBomRow", sql);
                }
            }
        }

        [Fact]
        public void PostgreSql_递归CTE_带RECURSIVE关键字()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = QueryBom(db).ToRendered().Sql;

                Assert.StartsWith("WITH RECURSIVE", sql);

                // 定义只允许出现一次：递归 CTE 若把定义重复渲染进 UNION ALL 右侧，
                // 会冒出嵌套的第二个 WITH RECURSIVE，而 StartsWith 对它照样成立。
                Assert.Equal(1, CountOccurrences(sql, "WITH RECURSIVE"));
                Assert.Equal(1, CountOccurrences(sql, "UNION ALL"));
            }
        }

        [Fact]
        public void MySql_递归CTE_带RECURSIVE关键字()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                string sql = QueryBom(db).ToRendered().Sql;

                Assert.StartsWith("WITH RECURSIVE", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH RECURSIVE"));
                Assert.Equal(1, CountOccurrences(sql, "UNION ALL"));
            }
        }

        [Fact]
        public void SqlServer_递归CTE_不带RECURSIVE关键字()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = QueryBom(db).ToRendered().Sql;
                string sql2 = QueryBom(db).ToRenderedPretty().Sql;

                Assert.StartsWith("WITH [bom_tree]", sql);
                Assert.DoesNotContain("RECURSIVE", sql);

                // 无 RECURSIVE 关键字，但"定义只出现一次"这条不变量同样要守。
                Assert.Equal(1, CountOccurrences(sql, "WITH [bom_tree]"));
                Assert.Equal(1, CountOccurrences(sql, "UNION ALL"));

                Assert.StartsWith("WITH [bom_tree]", sql2);
            }
        }

        [Fact]
        public void Oracle_递归CTE_不带RECURSIVE关键字()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                string sql = QueryBom(db).ToRendered().Sql;

                // Oracle 走递归 WITH（而非 CONNECT BY），且不写 RECURSIVE 关键字。
                Assert.StartsWith("WITH \"bom_tree\"", sql);
                Assert.DoesNotContain("RECURSIVE", sql);

                // 与其余四家同守"定义只出现一次"这条不变量。
                Assert.Equal(1, CountOccurrences(sql, "WITH \"bom_tree\""));
                Assert.Equal(1, CountOccurrences(sql, "UNION ALL"));

                // CTE 引用只写名字，不带表别名 AS。
                // 注意别误伤：`WITH "bom_tree" AS (` 里的 AS 属于 CTE <b>定义</b>，合法，必须留；
                // 只有表别名位（FROM 之后）才不允许 AS（Oracle）——这也是本用例第一版把自己绊倒的地方。
                Assert.Contains("FROM \"bom_tree\"", sql);
                Assert.DoesNotContain("FROM \"bom_tree\" AS ", sql);

                // 递归部分的自引用表带别名，同样无 AS。
                // ★ 且表名必须是 CTE 名，不能退化成行类型的类名。
                Assert.Contains("\"dbo\".\"material\" \"c\"", sql);
                Assert.DoesNotContain("CteBomRow", sql);
            }
        }

        /// <summary>
        /// 递归 CTE 的结构不变量（与方言无关）：
        /// ① CTE 定义只出现一次；② 自引用 JOIN 只出现一次；③ 拼接里的常量走参数。
        /// 这三个探针是"嵌套 WITH"缺陷的有效捕获手段 —— 局部断言抓不到它。
        /// </summary>
        [Fact]
        public void 递归CTE_任意方言_定义不重复且自引用唯一()
        {
            IDialect[] dialects = new IDialect[]
            {
                new PostgreSqlDialect(),
                new MySqlDialect(),
                new SqlServerDialect()
            };

            for (int i = 0; i < dialects.Length; i++)
            {
                using (WaahDBLContext db = Create(dialects[i]))
                {
                    string sql = QueryBom(db).ToRendered().Sql;

                    // ① 定义不重复 —— 自引用被误当定义时会变成 2。
                    Assert.Equal(1, CountOccurrences(sql, "AS (SELECT"));

                    // ② 自引用唯一 —— 递归部分只 JOIN 一次自己。
                    //    ★ 同时钉住 JOIN 右表的 CTE 表位不退化成类名（修前是 "CteBomRow"）。
                    Assert.Equal(1, CountOccurrences(sql, "INNER JOIN"));
                    Assert.Contains("bom_tree", sql);
                    Assert.DoesNotContain("CteBomRow", sql);

                    // ③ 常量参数化 —— `" / "` 必须成参数，不能内联成字面量。
                    //    ★ V81：拼接形态同时钉住 —— `a + " / " + b` 必须译成嵌套 CONCAT
                    //    （左结合 ⇒ 两层）。直译 `+` 在 PG 上直接报 42883、MySQL 静默算 0，
                    //    这条断言就是防那种退化。
                    Assert.Contains("@p1", sql);

                    // 数 "CONCAT" 而不是 "CONCAT("：MySQL 的形态是 CONCAT_WS('', …)（D139 起跳过 NULL），
                    // 仍然包含 "CONCAT" 子串；这样一条断言同时盖三家、又不会把 MySQL 漏掉。
                    Assert.Equal(2, CountOccurrences(sql, "CONCAT"));
                }
            }
        }

        /// <summary>
        /// 列对齐守卫与方言无关（G2 / V29 §13）：五家都在<b>构建期</b>抛，不看渲染结果。
        /// <para>
        /// 这条守卫落在 <c>CteBody&lt;T&gt;.Combine</c>（Core），不经过任何 Provider ——
        /// 所以这里要钉的不是 SQL 文本，而是「同一个写法在五家下都在同一处失败」，
        /// 且报错消息里的方言名跟着各家走（便于现场定位）。
        /// </para>
        /// </summary>
        [Fact]
        public void 列对齐守卫_任意方言_构建期抛()
        {
            IDialect[] dialects = new IDialect[]
            {
                new PostgreSqlDialect(),
                new MySqlDialect(),
                new SqlServerDialect(),
                new OracleDialect(),
                new SqliteDialect()
            };

            for (int i = 0; i < dialects.Length; i++)
            {
                using (WaahDBLContext db = Create(dialects[i]))
                {
                    CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom_tree");
                    ctes["bom_tree"].Body = db.From<CteMaterial>(db["m"])
                        .Select<CteMaterial, CteBomRow>(m => new CteBomRow
                        {
                            Id = m.Id,
                            Path = m.Name,
                            Level = 1
                        });

                    // 锚点 3 列（Id, Path, Level），追加体换成同数不同序（Id, Level, Path）。
                    NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                    {
                        ctes["bom_tree"].UnionAll(
                            db.From<CteMaterial>(db["c"])
                                .Select<CteMaterial, CteBomRow>(c => new CteBomRow
                                {
                                    Id = c.Id,
                                    Level = 1,
                                    Path = c.Name
                                }));
                    });

                    string dialectName = dialects[i].Name;

                    Assert.True(
                        ex.Feature == "CTE 列对齐",
                        "[" + dialectName + "] Feature 应为「CTE 列对齐」，实际：" + ex.Feature);

                    Assert.True(
                        ex.DialectName == dialectName,
                        "[" + dialectName + "] 报错消息里的方言名不对：" + ex.DialectName);

                    Assert.True(
                        ex.Message.Contains("首个体是 Path") && ex.Message.Contains("第 2 个体是 Level"),
                        "[" + dialectName + "] 消息应点名第 2 列的两侧列名：" + ex.Message);

                    // 守卫在构建期抛 ⇒ 链没被改动（那个体根本没进链）。
                    Assert.True(
                        ctes["bom_tree"].Parts.Count == 1,
                        "[" + dialectName + "] 被拦下的体不应进链，实际 Parts=" + ctes["bom_tree"].Parts.Count);
                }
            }
        }

        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while (true)
            {
                index = text.IndexOf(token, index, StringComparison.Ordinal);
                if (index < 0)
                {
                    return count;
                }

                count++;
                index += token.Length;
            }
        }
    }
}
