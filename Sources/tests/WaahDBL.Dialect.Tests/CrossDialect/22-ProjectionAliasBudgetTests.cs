using System;
using System.Collections.Generic;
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
    /// 列别名的长度预算（P29/P30）跨方言对照。
    /// <para>
    /// <b>动机</b>：投影会产出列别名 —— 自动拼的（<c>表别名_属性名</c>）与<b>用户显式写的成员名</b>。
    /// 两者长度都不可预知，而各库对标识符长度是硬约束：
    /// Oracle 30（报错）、PostgreSQL 63（<b>静默截断</b>）、MySQL 64（报错）、SQL Server 128（报错）、
    /// SQLite 不限制。所以超长时必须换个短名，否则要么报错、要么别名被悄悄改掉。
    /// </para>
    /// <para>
    /// <b>本组用例钉四件事</b>：① 只有 Oracle 会触发兜底（其余四家上限都大于本用例的 33 字符）；
    /// ② 兜底<b>只改超长的那一列</b>，没超长的（28/29 字符）保持原名；
    /// ③ 绑定表里的别名与 SELECT 文本<b>逐字一致</b>（物化按序号读，别名是给人看的，
    /// 但不一致会误导诊断）；④ ★ <b>P30：用户显式成员名超长时同样兜底</b>。
    /// </para>
    /// </summary>
    public class ProjectionAliasBudgetTests
    {
        /// <summary>25 字符的表别名 —— 拼上 3~7 字符的属性名就能越过 Oracle 的 30。</summary>
        private const string LongAlias = "veryLongAliasForOracleXYZ";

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

        private static WaahDBLContext CreateContext(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        // ───────────────────────── 上限值本身（防漂移） ─────────────────────────

        [Theory]
        [InlineData("SqlServer", 128)]
        [InlineData("PostgreSql", 63)]
        [InlineData("MySql", 64)]
        [InlineData("Oracle", 30)]
        public void 方言声明标识符上限(string dialectName, int expected)
        {
            IIdentifierDialect limited = CreateDialect(dialectName) as IIdentifierDialect;
            Assert.NotNull(limited);
            Assert.Equal(expected, limited.MaxIdentifierLength);
        }

        [Fact]
        public void SQLite不实现标识符上限接口_即不限制()
        {
            // 「不实现 = 不限制」是本接口的约定，不是漏做（见 IIdentifierDialect 的说明）。
            // ⚠️ 不能直接写 `new SqliteDialect() as IIdentifierDialect` —— sealed 类型与
            //    未实现的接口之间没有转换，编译器直接报 CS0039；要先当 IDialect 用。
            IDialect sqlite = CreateDialect("Sqlite");
            Assert.Null(sqlite as IIdentifierDialect);
        }

        // ─────────────────────── 超长别名：只有 Oracle 兜底 ───────────────────────

        [Theory]
        [InlineData("SqlServer", false)]
        [InlineData("PostgreSql", false)]
        [InlineData("MySql", false)]
        [InlineData("Sqlite", false)]
        [InlineData("Oracle", true)]
        public void 自动别名超长_仅超限方言改用C序短名(string dialectName, bool expectFallback)
        {
            IDialect dialect = CreateDialect(dialectName);
            using (WaahDBLContext db = CreateContext(dialect))
            {
                // 整实体展开三列：_Id(28) / _OrderId(33) / _Qty(29) —— 只有 _OrderId 越线。
                RenderedSql rendered = db.From<DmlDetailProbe>(LongAlias)
                    .Select<DmlDetailProbe, DmlDetailProbe>(x => x)
                    .ToRendered();

                Assert.Equal(3, rendered.ProjectionBindings.Count);

                ProjectionBinding id = rendered.ProjectionBindings[0];
                ProjectionBinding orderId = rendered.ProjectionBindings[1];
                ProjectionBinding qty = rendered.ProjectionBindings[2];

                // ① 没越线的两列保持原名（28 / 29 字符）。
                Assert.Equal(LongAlias + "_Id", id.SqlAlias);
                Assert.Equal(LongAlias + "_Qty", qty.SqlAlias);

                // ② 越线的那列：Oracle 换 C01，其余四家不换。
                Assert.Equal(expectFallback ? "C01" : LongAlias + "_OrderId", orderId.SqlAlias);
                Assert.Equal(1, orderId.ColumnIndex);

                // ③ 别名必须真的出现在 SQL 里（用方言自己的引用符），且绑定表与 SQL 一致。
                Assert.Contains(dialect.QuoteIdentifier(orderId.SqlAlias), rendered.Sql);
                Assert.Contains(dialect.QuoteIdentifier(LongAlias + "_Id"), rendered.Sql);
                Assert.Contains(dialect.QuoteIdentifier(LongAlias + "_Qty"), rendered.Sql);
            }
        }

        [Theory]
        [InlineData("SqlServer", false)]
        [InlineData("PostgreSql", false)]
        [InlineData("MySql", false)]
        [InlineData("Sqlite", false)]
        [InlineData("Oracle", true)]
        public void 用户显式成员名超长_同样兜底为C序短名(string dialectName, bool expectFallback)
        {
            IDialect dialect = CreateDialect(dialectName);
            using (WaahDBLContext db = CreateContext(dialect))
            {
                // ★ P30：用户显式成员名（38 字符）也纳入兜底 —— 只有上限 30 的 Oracle 会换。
                RenderedSql rendered = db.From<DmlDetailProbe>(LongAlias)
                    .Select(x => new { VeryLongMemberNameForOracleBudgetTest = x.OrderId })
                    .ToRendered();

                string expectedAlias = expectFallback
                    ? "C01"
                    : "VeryLongMemberNameForOracleBudgetTest";
                Assert.Contains(dialect.QuoteIdentifier(expectedAlias), rendered.Sql);
            }
        }

        // ──────────────── 越线多列：短名连续分配且互不相同 ────────────────

        [Fact]
        public void Oracle超长别名_多列越线时短名逐个递增且互不相同()
        {
            IDialect dialect = CreateDialect("Oracle");
            using (WaahDBLContext db = CreateContext(dialect))
            {
                // 两张表的别名都取 28 字符 ⇒ 两侧整实体展开的列几乎全部越线（31~36 字符），
                // 于是能一次看到 C01/C02/C03… 的连续分配与「互不重复」。
                // ⚠️ 多表链要求 lambda 形参名 == 别名（别名空间校验）。
                RenderedSql rendered = db
                    .From<DmlOrderProbe, DmlDetailProbe>(
                        "veryLongAliasForOracleXYZB1", "veryLongAliasForOracleXYZB2")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>(
                        (veryLongAliasForOracleXYZB1, veryLongAliasForOracleXYZB2)
                            => veryLongAliasForOracleXYZB1.Id == veryLongAliasForOracleXYZB2.OrderId)
                    .Select((veryLongAliasForOracleXYZB1, veryLongAliasForOracleXYZB2) => new
                    {
                        A = veryLongAliasForOracleXYZB1,
                        B = veryLongAliasForOracleXYZB2,
                    })
                    .ToRendered();

                List<string> aliases = new List<string>();
                for (int i = 0; i < rendered.ProjectionBindings.Count; i++)
                {
                    ProjectionBinding container = rendered.ProjectionBindings[i];
                    for (int j = 0; j < container.Children.Count; j++)
                    {
                        aliases.Add(container.Children[j].SqlAlias);
                    }
                }

                Assert.Contains("C01", aliases);
                Assert.Contains("C02", aliases);
                Assert.Contains("C03", aliases);

                // 短名两两不同（并且都在 SQL 里出现）。
                Assert.Equal(aliases.Count, new HashSet<string>(aliases).Count);
                Assert.Contains(dialect.QuoteIdentifier("C01"), rendered.Sql);
                Assert.Contains(dialect.QuoteIdentifier("C03"), rendered.Sql);
            }
        }
    }
}
