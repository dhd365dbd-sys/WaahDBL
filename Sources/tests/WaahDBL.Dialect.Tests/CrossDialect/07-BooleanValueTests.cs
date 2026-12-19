using System;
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
    /// <summary>
    /// 布尔列的「位置语义」跨方言测试（V67）。
    /// <para>
    /// 同一个 C# 布尔值，落在<b>谓词位</b>与<b>值位</b>要出两种 SQL；而「值位取反」在
    /// 「有布尔类型」与「只有 bit / NUMBER(1)」的两族方言里又是两种写法。
    /// 本文件把这四个维度（位置 × 是否取反 × 取反层数 × 可空性）在五方言上钉死。
    /// </para>
    /// <para>
    /// <b>为什么断言里要查参数值</b>：<c>!x.Flag</c> 译成 <c>col = @p0</c> 之后，
    /// 「取反」这件事不再体现在 SQL 文本里，而是体现在<b>参数值</b>上 ——
    /// 只看文本会放过「文本对、参数错」的缺陷。
    /// </para>
    /// </summary>
    [Collection("DialectRegistry")]
    public class BooleanValueTests
    {
        /// <summary>「有真正的布尔类型」的方言（其余是只有 bit / NUMBER(1) 的那族）。</summary>
        private static readonly string[] BooleanTypeDialects = { "PostgreSql", "MySql", "Sqlite" };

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
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static RenderedSql RenderWhere(string dialectName, System.Linq.Expressions.Expression<Func<BoolProbe, bool>> predicate)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<BoolProbe>().Where(predicate).ToRendered();
            }
        }

        private static RenderedSql RenderSelect(string dialectName, System.Linq.Expressions.Expression<Func<BoolProbe, bool>> selector)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 显式泛型实参：Select 有「单表」与「多表」两个重载，
                // 传变量（而非内联 lambda）时两者都能匹配，必须点名单表那个。
                return db.From<BoolProbe>().Select<bool>(selector).ToRendered();
            }
        }

        private static bool DialectHasBooleanType(string dialectName)
        {
            return Array.IndexOf(BooleanTypeDialects, dialectName) >= 0;
        }

        /// <summary>
        /// 布尔参数的期望值：Oracle 把 bool 归一化成 <c>short</c>（<c>NUMBER(1)</c> 列，0/1），
        /// 其余方言保留 CLR <c>bool</c>。这是执行层的方言差异 —— 渲染产物里 Oracle 的参数值
        /// 天然就是 0/1，断言按此分支。
        /// </summary>
        private static object BoolParameterValue(string dialectName, bool value)
        {
            if (dialectName == "Oracle")
            {
                return value ? (short)1 : (short)0;
            }

            return value;
        }

        // ══════════════════════════ 谓词位 ══════════════════════════

        /// <summary>
        /// 裸布尔列作条件：五方言一律出 <c>col = @p0</c>，参数为 true。
        /// <para>
        /// 这是原来的「构建期否决」变成「构建期翻译」的那一条 —— SQL Server 的
        /// <c>WHERE [bit_col]</c> 是 4145，Oracle 的 <c>NUMBER(1)</c> 同理，直译必炸。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 谓词位_裸布尔列_出等值比较(string dialectName)
        {
            RenderedSql rendered = RenderWhere(dialectName, p => p.IsActive);

            Assert.DoesNotContain("NOT", rendered.Sql);
            Assert.EndsWith("= @p0", rendered.Sql.Replace(":p0", "@p0"));
            Assert.Single(rendered.Parameters);
            Assert.Equal(BoolParameterValue(dialectName, true), rendered.Parameters[0].Value);
        }

        /// <summary>取反：仍然是 <c>col = @p0</c>，但参数变成 false —— 不生成 <c>NOT</c>。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 谓词位_取反_翻参数不翻运算符(string dialectName)
        {
            RenderedSql rendered = RenderWhere(dialectName, p => !p.IsActive);

            Assert.DoesNotContain("NOT", rendered.Sql);
            Assert.EndsWith("= @p0", rendered.Sql.Replace(":p0", "@p0"));
            Assert.Single(rendered.Parameters);
            Assert.Equal(BoolParameterValue(dialectName, false), rendered.Parameters[0].Value);
        }

        /// <summary>
        /// 奇偶折叠：<c>!!x</c> ≡ <c>x</c>，<c>!!!x</c> ≡ <c>!x</c>。
        /// <para>
        /// 层数不限 —— 折叠是 while 迭代剥的，不是递归展开，所以 <c>!!!!!</c> 也不会有额外代价。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 谓词位_多层取反按奇偶折叠(string dialectName)
        {
            Assert.Equal(BoolParameterValue(dialectName, true), RenderWhere(dialectName, p => !!p.IsActive).Parameters[0].Value);
            Assert.Equal(BoolParameterValue(dialectName, false), RenderWhere(dialectName, p => !!!p.IsActive).Parameters[0].Value);
            Assert.Equal(BoolParameterValue(dialectName, true), RenderWhere(dialectName, p => !!!!p.IsActive).Parameters[0].Value);

            // 三层以上也不产生 NOT：极性只折进参数。
            Assert.DoesNotContain("NOT", RenderWhere(dialectName, p => !!!p.IsActive).Sql);
        }

        /// <summary>
        /// <c>== true</c> / <c>== false</c> 与裸写 <c>x</c> / <c>!x</c> 出<b>同一种</b> SQL。
        /// <para>
        /// 折叠掉比较之后少一个「布尔参数比布尔列」的跨库不稳形态，
        /// 也让两种等价写法不可能漂移。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 谓词位_与布尔常量比较_折叠成同一形态(string dialectName)
        {
            Assert.Equal(BoolParameterValue(dialectName, true), RenderWhere(dialectName, p => p.IsActive == true).Parameters[0].Value);
            Assert.Equal(BoolParameterValue(dialectName, false), RenderWhere(dialectName, p => p.IsActive == false).Parameters[0].Value);
            Assert.Equal(BoolParameterValue(dialectName, false), RenderWhere(dialectName, p => p.IsActive != true).Parameters[0].Value);
            Assert.Equal(BoolParameterValue(dialectName, true), RenderWhere(dialectName, p => p.IsActive != false).Parameters[0].Value);
        }

        /// <summary>
        /// 可空布尔的 <c>!=</c> 必须补 <c>OR col IS NULL</c>。
        /// <para>
        /// C# 的 lifted <c>!=</c> 里 <c>null != false</c> 是 <c>true</c>，
        /// 而 SQL 的 <c>col = @p0</c> 遇 NULL 是 UNKNOWN、不命中 —— 不补就漏行。
        /// 这是三家主流 ORM 里只有 EF Core 做对的那一条。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 谓词位_可空布尔的不等_补IS_NULL(string dialectName)
        {
            Assert.Contains("IS NULL", RenderWhere(dialectName, p => p.MaybeActive != false).Sql);
            Assert.Contains("IS NULL", RenderWhere(dialectName, p => p.MaybeActive != true).Sql);

            // 非空布尔没有这个问题：不等于常量就是等值比较，不该多出 IS NULL。
            Assert.DoesNotContain("IS NULL", RenderWhere(dialectName, p => p.IsActive != true).Sql);

            // == 也不需要：null == false 在 C# 里就是 false。
            Assert.DoesNotContain("IS NULL", RenderWhere(dialectName, p => p.MaybeActive == false).Sql);
        }

        /// <summary>
        /// 布尔常量整体作条件：<c>1 = 1</c> / <c>1 = 0</c>，五方言逐字相同。
        /// <para>
        /// 直译成 <c>WHERE @p0</c> 的话，MySQL / PG / SQLite 恰好能跑、
        /// SQL Server / Oracle 报语法错 —— 又是一个「三库能跑、两库报错」。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 谓词位_布尔常量_退化成恒真恒假(string dialectName)
        {
            Assert.EndsWith("WHERE 1 = 1", RenderWhere(dialectName, p => true).Sql);
            Assert.EndsWith("WHERE 1 = 0", RenderWhere(dialectName, p => false).Sql);
        }

        /// <summary>逻辑组合里两侧仍是谓词位：<c>&amp;&amp;</c> 的右操作数是裸布尔列也要变成等值比较。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 谓词位_逻辑组合的操作数保持谓词位(string dialectName)
        {
            RenderedSql rendered = RenderWhere(dialectName, p => p.IsActive && p.Qty > 1);

            // 两个参数：true（布尔列）与 1（比较值）。
            Assert.Equal(2, rendered.Parameters.Count);
            Assert.Equal(BoolParameterValue(dialectName, true), rendered.Parameters[0].Value);
            Assert.DoesNotContain("NOT", rendered.Sql);
        }

        // ══════════════════════════ 值位 ══════════════════════════

        /// <summary>值位的裸布尔列：五方言都出裸列（未取反无需包装），既有输出零漂移。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 值位_裸布尔列_不包装(string dialectName)
        {
            RenderedSql rendered = RenderSelect(dialectName, p => p.IsActive);

            Assert.DoesNotContain("CASE", rendered.Sql);
            Assert.DoesNotContain("NOT", rendered.Sql);
            Assert.Empty(rendered.Parameters);
        }

        /// <summary>
        /// 值位取反：有布尔类型的方言出 <c>NOT col</c>，
        /// 只有 bit / NUMBER(1) 的出三支 CASE。
        /// <para>
        /// 分界线的判据不是「厂商」而是「有没有布尔类型」—— 这也解释了为什么
        /// EF Core 在 SQL Server 上落 <c>CASE</c>、在 PG 上落裸 <c>NOT</c>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 值位_取反_按有无布尔类型分两族(string dialectName)
        {
            string sql = RenderSelect(dialectName, p => !p.IsActive).Sql;

            if (DialectHasBooleanType(dialectName))
            {
                Assert.Contains("NOT ", sql);
                Assert.DoesNotContain("CASE", sql);
            }
            else
            {
                Assert.Contains("CASE WHEN ", sql);
                Assert.DoesNotContain(" NOT ", sql);
            }
        }

        /// <summary>
        /// 三支 CASE <b>不带 ELSE</b>：隐式 ELSE 即 NULL，保住三值逻辑。
        /// <para>
        /// 补 <c>ELSE 0</c> 是三家 ORM 的通行做法，也是通行错误：
        /// NULL 会被读成 false，而 C# 里 <c>!null</c> 是 <c>null</c>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("Oracle")]
        public void 值位_取反_三支CASE不带ELSE(string dialectName)
        {
            string sql = RenderSelect(dialectName, p => !p.IsActive).Sql;

            Assert.Contains("= 1 THEN 0", sql);
            Assert.Contains("= 0 THEN 1", sql);
            Assert.DoesNotContain("ELSE", sql);
        }

        /// <summary>值位的多层取反同样按奇偶折：<c>!!x</c> 回到裸列。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 值位_多层取反按奇偶折叠(string dialectName)
        {
            // 偶数层 ≡ 原值，奇数层 ≡ 取反 —— 直接与单层写法逐字比对，
            // 比"查有没有 NOT 字样"可靠：SS / Oracle 的取反形是 CASE，根本没有 NOT。
            Assert.Equal(
                RenderSelect(dialectName, p => p.IsActive).Sql,
                RenderSelect(dialectName, p => !!p.IsActive).Sql);

            Assert.Equal(
                RenderSelect(dialectName, p => !p.IsActive).Sql,
                RenderSelect(dialectName, p => !!!p.IsActive).Sql);
        }
    }

    /// <summary>布尔位置语义专用实体。</summary>
    [Table("BoolProbe")]
    public class BoolProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>非空布尔（SS 上映射 bit，PG 上 boolean）。</summary>
        public bool IsActive { get; set; }

        /// <summary>可空布尔，用于验证 <c>!=</c> 的补 NULL。</summary>
        public bool? MaybeActive { get; set; }

        public int Qty { get; set; }
    }
}
