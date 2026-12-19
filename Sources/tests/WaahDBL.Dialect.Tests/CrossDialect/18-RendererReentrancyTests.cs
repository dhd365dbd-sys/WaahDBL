using System.Collections.Generic;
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
    /// <summary>重入闸门用的物理实体。</summary>
    [Table("reentrant_material", Schema = "dbo")]
    public class ReentrancyMaterial
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "parent_id")]
        public int? ParentId { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }
    }

    /// <summary>重入闸门用的行类型（无 [Table]，只作 CTE 行类型）。</summary>
    public class ReentrancyRow
    {
        public int Id { get; set; }
        public string Path { get; set; }
        public int Level { get; set; }
    }

    /// <summary>
    /// <b>渲染器重入闸门</b>：语句带 WITH 子句时，「本语句 FROM 的多表形态」不得被
    /// <b>CTE 定义体内部的渲染</b>污染。
    /// <para>
    /// <b>缺陷背景</b>：渲染器把 <c>MultiTableShapeClassifier.Classify(…)</c> 的结果
    /// 存进实例字段、在渲染完 WITH 子句之后才取用；而渲染 CTE 定义体会重入
    /// <c>RenderSelect</c>（WITH → CteNode → SetOperationNode → 各分支 SelectNode），
    /// 内层把该字段覆盖掉，外层随后读到的是<b>内层的形态</b>：
    /// </para>
    /// <list type="bullet">
    /// <item>外层单表 + 内层逗号形态 → 外层按逗号形态渲染，而外层 <c>FromNode</c> 的
    /// <c>DeclaredTables</c> 为空（CTE 表位没有表池）→ <c>NullReferenceException</c>；</item>
    /// <item>外层逗号 + 内层单表 → 外层表池成员被静默跳过 → SQL 里<b>少一张表</b>。</item>
    /// </list>
    /// <para>
    /// 该缺陷此前一直潜伏，因为旧路径的递归 CTE 定义体一律用 <c>InnerJoin</c>（JOIN 形态），
    /// 而分支只在「内层 = 逗号形态」时才被踩到。修法是让判定结果只走<b>局部变量</b>，
    /// 与同一文件里 DML 侧的写法一致 —— 本闸门锁住该不变式，五家同锁。
    /// </para>
    /// </summary>
    public class RendererReentrancyTests
    {
        /// <summary>五家方言（名字用于测试显示，实例用于建 Context）。</summary>
        public static IEnumerable<object[]> AllDialects
        {
            get
            {
                yield return new object[] { "SqlServer", new SqlServerDialect() };
                yield return new object[] { "PostgreSql", new PostgreSqlDialect() };
                yield return new object[] { "MySql", new MySqlDialect() };
                yield return new object[] { "Oracle", new OracleDialect() };
                yield return new object[] { "Sqlite", new SqliteDialect() };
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

        /// <summary>锚点：顶层物料（单表）。</summary>
        private static IProjection<ReentrancyRow> Anchor(WaahDBLContext db)
        {
            return db.From<ReentrancyMaterial>(db["r"])
                .Where<ReentrancyMaterial>(r => r.ParentId == null)
                .Select<ReentrancyMaterial, ReentrancyRow>(r => new ReentrancyRow
                {
                    Id = r.Id,
                    Path = r.Name,
                    Level = 1
                });
        }

        /// <summary>
        /// 外层单表 + CTE 定义体是<b>逗号形态</b>（两表 + 无 JOIN + WHERE 里有跨表谓词）。
        /// <para>
        /// 修复前：外层形态被内层覆盖成逗号形态 → 外层 <c>DeclaredTables</c> 为空 → NRE。
        /// </para>
        /// </summary>
        [Theory]
        [MemberData(nameof(AllDialects))]
        public void 外层单表_内层逗号形态_不抛且自引用CTE名出现两次(string name, IDialect dialect)
        {
            using (WaahDBLContext db = Create(dialect))
            {
                CteSet<ReentrancyRow> ctes = db.Ctes<ReentrancyRow>("bom_tree");
                ctes["bom_tree"].Body = Anchor(db);
                ctes["bom_tree"].UnionAll(
                    db.From<ReentrancyMaterial, ReentrancyRow>(db["c"], ctes["bom_tree", "p"])
                        .Where<ReentrancyMaterial, ReentrancyRow>((c, p) => c.ParentId == p.Id)
                        .Select<ReentrancyMaterial, ReentrancyRow, ReentrancyRow>((c, p) => new ReentrancyRow
                        {
                            Id = c.Id,
                            Path = c.Name,
                            Level = p.Level + 1
                        }));

                string sql = db.From<ReentrancyRow>(ctes["bom_tree", "t"])
                    .Select<ReentrancyRow, ReentrancyRow>(t => new ReentrancyRow
                    {
                        Id = t.Id,
                        Path = t.Path,
                        Level = t.Level
                    })
                    .ToRendered().Sql;

                Assert.False(string.IsNullOrEmpty(sql), name + "：SQL 不应为空");

                // CTE 名恰好三次：① WITH 的定义名 ② 定义体内的自引用表位
                // ③ 外层主查询 FROM 里的表位（这一处正是「外层形态被内层污染」时会消失的地方）。
                Assert.Equal(3, CountOccurrences(sql, "bom_tree"));

                // 递归成员是 UNION ALL 接上去的，且只接一次。
                Assert.Equal(1, CountOccurrences(sql, "UNION ALL"));
            }
        }

        /// <summary>
        /// 外层<b>逗号形态</b>（两个 CTE 表位）+ CTE 定义体是<b>单表</b>。
        /// <para>
        /// 修复前：外层形态被内层覆盖成单表 → 第二个 CTE 表位所在的表池成员被静默跳过，
        /// SQL 里少一张表（<c>cte_b</c> 只剩定义、主查询 FROM 里消失）。
        /// </para>
        /// </summary>
        [Theory]
        [MemberData(nameof(AllDialects))]
        public void 外层逗号形态_内层单表_两张CTE表位都进FROM(string name, IDialect dialect)
        {
            using (WaahDBLContext db = Create(dialect))
            {
                CteSet<ReentrancyRow, ReentrancyRow> ctes = db.Ctes<ReentrancyRow, ReentrancyRow>("cte_a", "cte_b");

                ctes["cte_a"].Body = Anchor(db);

                ctes["cte_b"].Body = db.From<ReentrancyMaterial>(db["m"])
                    .Where<ReentrancyMaterial>(m => m.Id > 0)
                    .Select<ReentrancyMaterial, ReentrancyRow>(m => new ReentrancyRow
                    {
                        Id = m.Id,
                        Path = m.Name,
                        Level = 1
                    });

                string sql = db.From<ReentrancyRow, ReentrancyRow>(ctes["cte_a", "a"], ctes["cte_b", "b"])
                    .Where<ReentrancyRow, ReentrancyRow>((a, b) => a.Id == b.Id)
                    .Select<ReentrancyRow, ReentrancyRow, ReentrancyRow>((a, b) => new ReentrancyRow
                    {
                        Id = a.Id,
                        Path = b.Path,
                        Level = a.Level
                    })
                    .ToRendered().Sql;

                Assert.False(string.IsNullOrEmpty(sql), name + "：SQL 不应为空");

                // 各两次：① WITH 的定义名 ② 主查询 FROM 里的表位。
                // 修复前 cte_b 只有定义那一次（主查询 FROM 里被静默丢掉）。
                Assert.Equal(2, CountOccurrences(sql, "cte_a"));
                Assert.Equal(2, CountOccurrences(sql, "cte_b"));
            }
        }

        private static int CountOccurrences(string text, string token)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token))
            {
                return 0;
            }

            int count = 0;
            int index = text.IndexOf(token, System.StringComparison.Ordinal);
            while (index >= 0)
            {
                count++;
                index = text.IndexOf(token, index + token.Length, System.StringComparison.Ordinal);
            }

            return count;
        }
    }
}
