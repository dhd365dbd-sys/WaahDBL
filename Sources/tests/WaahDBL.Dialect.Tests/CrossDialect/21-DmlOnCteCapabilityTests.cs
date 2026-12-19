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
    /// <b>P2 闸门</b>：DML 写目标位的方言能力门禁（V29 §8 三态守卫第 7 条）。
    /// <para>
    /// 判据只有一个 —— <c>SupportsDmlOnCte</c>：把 CTE 当作 <c>UPDATE</c> / <c>DELETE</c>
    /// 的<b>写目标</b>只有 SQL Server 支持（PG / Oracle / MySQL / SQLite 的 CTE 不能作 DML 目标，
    /// 这是方言事实）。该能力位此前在生产代码里<b>零消费</b> —— 本批把它接到
    /// <c>DmlCapabilityGuard</c>，并在 <c>UpdateBuilder</c> / <c>DeleteBuilder</c> 的<b>表位构造</b>里
    /// 于<b>构建期</b>调用（与锁 / OUTPUT / SAVEPOINT 三域既有做法一致，不把否决推迟到渲染期）。
    /// </para>
    /// <para>
    /// <b>与「物理目标位」的边界</b>：<c>db.Update&lt;T&gt;(db["t"])</c> 不受任何方言限制，
    /// 五家全放行 —— 门禁只拦 CTE 目标。本文件专门有一条反例守这个边界，防止门禁越界。
    /// </para>
    /// <para>
    /// ⚠️ 本文件<b>不得</b>原地修改方言能力位来构造「反例」：五家 <c>XxxDialect.Capabilities</c>
    /// 都直接返回静态单例 <c>XxxCapabilities.Instance</c>，改了会跨测试泄漏
    /// （xUnit 默认并行跑测试类）。要反差例只能靠「物理目标位」这条与本能力位无关的路径。
    /// </para>
    /// </summary>
    public class DmlOnCteCapabilityTests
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
        /// 造一个带定义区的 CTE 表位（CTE 名 <c>src</c>、别名 <c>s</c>）。
        /// 行类型用无表特性的 <see cref="CteNameRow"/> —— CTE 表位不要求 <c>[Table]</c>。
        /// </summary>
        private static TableSlot CteSlot(WaahDBLContext db)
        {
            CteSet<CteNameRow> ctes = db.Ctes<CteNameRow>("src");

            ctes["src"].Body = db.From<CteWriteTargetProbe>()
                .Where<CteWriteTargetProbe>(t => t.Id > 0)
                .Select<CteWriteTargetProbe, CteNameRow>(t => new CteNameRow
                {
                    Id = t.Id,
                    Name = t.Name
                });

            return ctes["src", "s"];
        }

        // ─────────────────── 一、门禁本体：金样放行 / 否决 ───────────────────

        /// <summary>逐家金样：CTE 作 UPDATE 写目标，只有 SQL Server 放行。</summary>
        [Theory]
        [InlineData("SqlServer", true)]
        [InlineData("PostgreSql", false)]
        [InlineData("MySql", false)]
        [InlineData("Oracle", false)]
        [InlineData("Sqlite", false)]
        public void 门禁_CTE作UPDATE目标_仅SQLServer放行(string dialectName, bool allowed)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                TableSlot target = CteSlot(db);

                if (allowed)
                {
                    string sql = db.Update<CteNameRow>(target)
                        .Set<string>(t => t.Name, "x")
                        .AllowAllRows()
                        .ToRendered().Sql;

                    Assert.StartsWith("WITH ", sql);
                }
                else
                {
                    NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                    {
                        db.Update<CteNameRow>(target);
                    });

                    Assert.Contains("UPDATE", ex.Message);
                }
            }
        }

        /// <summary>逐家金样：CTE 作 DELETE 写目标，同样只有 SQL Server 放行。</summary>
        [Theory]
        [InlineData("SqlServer", true)]
        [InlineData("PostgreSql", false)]
        [InlineData("MySql", false)]
        [InlineData("Oracle", false)]
        [InlineData("Sqlite", false)]
        public void 门禁_CTE作DELETE目标_仅SQLServer放行(string dialectName, bool allowed)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                TableSlot target = CteSlot(db);

                if (allowed)
                {
                    string sql = db.Delete<CteNameRow>(target)
                        .Where(t => t.Id > 0)
                        .ToRendered().Sql;

                    Assert.StartsWith("WITH ", sql);
                    Assert.Contains("DELETE", sql);
                }
                else
                {
                    NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                    {
                        db.Delete<CteNameRow>(target);
                    });

                    Assert.Contains("DELETE", ex.Message);
                }
            }
        }

        /// <summary>
        /// <b>防漂移</b>：门禁判定必须逐字等于 <c>Capabilities.SupportsDmlOnCte</c>。
        /// 能力表改了而门禁没跟上（或门禁擅自偏离能力表），本用例立刻红 ——
        /// 这是「能力位是唯一依据」的可执行表达。两个入口（UPDATE / DELETE）必须同判。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 防漂移_门禁判定等于SupportsDmlOnCte(string dialectName)
        {
            IDialect dialect = CreateDialect(dialectName);
            bool expected = dialect.Capabilities.SupportsDmlOnCte;

            using (WaahDBLContext db = CreateContext(dialectName))
            {
                TableSlot target = CteSlot(db);

                bool updateThrown = Throws(delegate { db.Update<CteNameRow>(target); });
                bool deleteThrown = Throws(delegate { db.Delete<CteNameRow>(target); });

                Assert.Equal(expected, !updateThrown);
                Assert.Equal(expected, !deleteThrown);
            }
        }

        /// <summary>
        /// 否决文案必须<b>点名能力位</b>并给出<b>两条出路</b> —— 证明判定来自能力表，
        /// 而不是硬编码一句「这个方言不行」。
        /// </summary>
        [Fact]
        public void 否决文案_点名能力位与两条出路()
        {
            using (WaahDBLContext db = CreateContext("Sqlite"))
            {
                TableSlot target = CteSlot(db);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<CteNameRow>(target);
                });

                Assert.Contains("SupportsDmlOnCte", ex.Message);
                Assert.Contains("SQL Server", ex.Message);
                Assert.Contains("ctes[", ex.Message);
            }
        }

        // ─────────────────── 二、抛点在构建期（不渲染也抛） ───────────────────

        /// <summary>
        /// <b>本批核心断言</b>：四家在<b>只构造链、不调 <c>ToRendered()</c></b> 时就抛。
        /// 用例里没有一次 <c>ToRendered()</c> —— 若门禁停在渲染期，这里会「不抛」而失败。
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 构建期否决_不渲染也抛_两个入口(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                TableSlot target = CteSlot(db);

                NotSupportedException update = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<CteNameRow>(target);
                });
                Assert.Contains("SupportsDmlOnCte", update.Message);

                NotSupportedException delete = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Delete<CteNameRow>(target);
                });
                Assert.Contains("SupportsDmlOnCte", delete.Message);
            }
        }

        // ─────────────────── 三、反例：门禁不得越界 ───────────────────

        /// <summary>
        /// <b>反例（防过度门禁）</b>：<b>物理</b>目标位（<c>db["t"]</c>）不受 CTE 能力位约束，
        /// 四家全放行 —— 门禁只该拦 CTE 目标。若哪天有人把判定写成「DML 一律查能力位」，
        /// 本用例立刻红。
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 反例_物理目标位在四家都放行(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.Update<CteWriteTargetProbe>(db["t"])
                    .Set<string>(t => t.Name, "x")
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.Contains("UPDATE", sql);
                Assert.DoesNotContain("WITH ", sql);
            }
        }

        // ─────────────────── 四、SQL Server 的金样形状 ───────────────────

        /// <summary>
        /// SQL Server 的正向形状：<c>WITH src AS (…) UPDATE [s] SET [s].[Name] = @p1 FROM src AS [s]</c>。
        /// <para>
        /// 两点必须锁住：① 定义区随表位带入、WITH 在<b>语句首</b>；
        /// ② 目标位写的是<b>别名</b>、真实表引用（这里是 CTE 名）交给 FROM 段 ——
        /// T-SQL 的目标位语法是 <c>{ table_alias | &lt;object&gt; | … }</c>，写成
        /// <c>UPDATE src AS s</c> 会直接报 Msg 156（五家里只有 SQL Server 如此）。
        /// </para>
        /// </summary>
        [Fact]
        public void SQLServer_CTE作写目标_目标位写别名且CTE名交给FROM段()
        {
            using (WaahDBLContext db = CreateContext("SqlServer"))
            {
                string sql = db.Update<CteNameRow>(CteSlot(db))
                    .Set<string>(t => t.Name, "x")
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.StartsWith("WITH [src] AS (", sql);

                // 目标位只有别名，没有 `AS`（否则 Msg 156）。
                Assert.Contains("UPDATE [s] SET ", sql);
                Assert.DoesNotContain("UPDATE [src] AS [s]", sql);

                // 真实引用（CTE 名）在 FROM 段。
                Assert.Contains("FROM [src] AS [s]", sql);

                // WITH 只出现一次，且不在 FROM 之后。
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
            }
        }

        /// <summary>
        /// DELETE 同理：<c>WITH src AS (…) DELETE [s] FROM [src] AS [s] WHERE …</c>。
        /// <para>
        /// T-SQL 的 DELETE 目标位同样不认 <c>AS</c> 别名（<c>DELETE FROM [src] AS [s]</c> 是语法错），
        /// 别名只能由第二段 FROM 定义 —— 与 UPDATE（<c>UPDATE [s] SET … FROM [src] AS [s]</c>）同一规则。
        /// </para>
        /// </summary>
        [Fact]
        public void SQLServer_CTE作DELETE目标_FROM给CTE名()
        {
            using (WaahDBLContext db = CreateContext("SqlServer"))
            {
                string sql = db.Delete<CteNameRow>(CteSlot(db))
                    .Where(t => t.Id > 0)
                    .ToRendered().Sql;

                Assert.StartsWith("WITH [src] AS (", sql);

                // 目标位只有别名，没有 `AS`（否则语法错）。
                Assert.Contains("DELETE [s] FROM ", sql);
                Assert.DoesNotContain("DELETE FROM [src] AS [s]", sql);

                // 真实引用（CTE 名）在 FROM 段。
                Assert.Contains("FROM [src] AS [s]", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
            }
        }

        // ─────────────────── 五、多表 DML 的**源**表位带 CTE ───────────────────

        /// <summary>
        /// 多表 UPDATE 的<b>源</b>表位带 CTE 时，定义区必须随「转向」搬进 DML 语句节点。
        /// <para>
        /// 这是一个<b>真实修掉的缺口</b>：表位带来的定义挂在转向前的 <c>SelectNode.With</c> 上，
        /// 而 <c>MultiTableUpdateBuilder</c> 的构造只收了 <c>From</c>/<c>Where</c> —— 定义没跟过来，
        /// 渲染出「引用了 CTE 却没有 WITH」的错 SQL（静默产错）。修法是转向时把 <c>_node.With</c>
        /// 一并交出、由 <c>BuildNode</c> 挂进 <c>UpdateNode.With</c>。本条闸门守住它。
        /// </para>
        /// </summary>
        [Fact]
        public void 多表UPDATE_源表位带CTE_定义随转向进入语句()
        {
            using (WaahDBLContext db = CreateContext("SqlServer"))
            {
                string sql = db.From<CteWriteTargetProbe, CteNameRow>(db["t"], CteSlot(db))
                    .Where<CteWriteTargetProbe, CteNameRow>((t, s) => t.Id == s.Id)
                    .Update<CteWriteTargetProbe>().AllowAllRows()
                    .Set<string>(t => t.Name, "x")
                    .ToRendered().Sql;

                Assert.StartsWith("WITH [src] AS (", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));

                // 源表位的 CTE 引用带着它自己的别名出现。
                Assert.Contains("[src] AS [s]", sql);
            }
        }

        /// <summary>
        /// <b>反例（防门禁越界）</b>：CTE 作<b>数据源</b>（源表位）这些家都支持 ——
        /// 只有 CTE 作<b>写目标</b>才被 <c>SupportsDmlOnCte</c> 拦。必须能构建成功，
        /// 否则说明门禁拦宽了。
        /// <para>
        /// 列的是 PG / MySQL / SQLite 三家：<b>Oracle 不在内</b>，因为 Oracle 的渲染器
        /// 对<b>多表 UPDATE</b> 本身就显式不支持（与本能力位无关）—— 别把两件事混在一起。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void 反例_多表DML的CTE源不被门禁误伤(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.From<CteWriteTargetProbe, CteNameRow>(db["t"], CteSlot(db))
                    .Where<CteWriteTargetProbe, CteNameRow>((t, s) => t.Id == s.Id)
                    .Update<CteWriteTargetProbe>().AllowAllRows()
                    .Set<string>(t => t.Name, "x")
                    .ToRendered().Sql;

                Assert.False(string.IsNullOrEmpty(sql));
            }
        }

        // ─────────────────── 工具 ───────────────────

        /// <summary>跑一次动作，报告是否抛（只认 NotSupportedException）。</summary>
        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (System.NotSupportedException)
            {
                return true;
            }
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
    }
}
