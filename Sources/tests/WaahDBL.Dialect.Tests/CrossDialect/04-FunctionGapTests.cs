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
    /// 标量函数缺口补全的跨方言对照（主计划 §4.14.2 / §4.14.6 / §4.14.7 / §4.14.8）。
    /// <para>
    /// 覆盖：字符串（Left/Right/CharIndex/Trim/Replace/Len别名/LTrim/RTrim 别名）、
    /// 数学（Power/Mod）、CAST、FormatDate、日期时间（DateAdd/DateDiff/DatePart/DateTrunc）。
    /// </para>
    /// </summary>
    public class FunctionGapTests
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

        private static string Render(string dialectName, Func<IFrom<FuncProbe>, IFrom<FuncProbe>> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db.From<FuncProbe>()).ToRendered().Sql;
            }
        }

        // ───────── 字符串函数 ─────────

        [Theory]
        [InlineData("SqlServer", "LEFT([code], @p0)")]
        [InlineData("PostgreSql", "LEFT(\"code\", @p0)")]
        [InlineData("MySql", "LEFT(`code`, @p0)")]
        [InlineData("Oracle", "SUBSTR(\"code\", 1, :p0)")]
        [InlineData("Sqlite", "SUBSTR(\"code\", 1, @p0)")]
        public void Left_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Left(x.Code, 3) == "abc"));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "RIGHT([code], @p0)")]
        [InlineData("PostgreSql", "RIGHT(\"code\", @p0)")]
        [InlineData("MySql", "RIGHT(`code`, @p0)")]
        [InlineData("Oracle", "SUBSTR(\"code\", -:p0)")]
        [InlineData("Sqlite", "SUBSTR(\"code\", -@p0)")]
        public void Right_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Right(x.Code, 3) == "abc"));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "CHARINDEX(@p0, [code])")]
        [InlineData("PostgreSql", "POSITION(@p0 IN \"code\")")]
        [InlineData("MySql", "LOCATE(@p0, `code`)")]
        [InlineData("Oracle", "INSTR(\"code\", :p0)")]
        [InlineData("Sqlite", "INSTR(\"code\", @p0)")]
        public void CharIndex_五方言参数顺序(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.CharIndex("-", x.Code) > 0));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "REPLACE([code], @p0, @p1)")]
        [InlineData("PostgreSql", "REPLACE(\"code\", @p0, @p1)")]
        [InlineData("MySql", "REPLACE(`code`, @p0, @p1)")]
        [InlineData("Oracle", "REPLACE(\"code\", :p0, :p1)")]
        [InlineData("Sqlite", "REPLACE(\"code\", @p0, @p1)")]
        public void Replace_五方言直译(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Replace(x.Code, "-", "") == "abc"));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "TRIM([code])")]
        [InlineData("PostgreSql", "TRIM(\"code\")")]
        [InlineData("MySql", "TRIM(`code`)")]
        [InlineData("Oracle", "TRIM(\"code\")")]
        [InlineData("Sqlite", "TRIM(\"code\")")]
        public void Trim_五方言直译(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Trim(x.Code) == "abc"));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "(LEN([code] + '|') - 1)")]
        [InlineData("PostgreSql", "LENGTH(\"code\")")]
        [InlineData("MySql", "CHAR_LENGTH(`code`)")]
        [InlineData("Oracle", "LENGTH(\"code\")")]
        [InlineData("Sqlite", "LENGTH(\"code\")")]
        public void 长度函数_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Length(x.Code) > 5));

            Assert.Contains(expected, sql);
        }

        // ───────── 数学函数 ─────────

        [Theory]
        [InlineData("SqlServer", "POWER([amt], @p0)")]
        [InlineData("PostgreSql", "POWER(\"amt\", @p0)")]
        [InlineData("MySql", "POWER(`amt`, @p0)")]
        [InlineData("Oracle", "POWER(\"amt\", :p0)")]
        [InlineData("Sqlite", "POWER(\"amt\", @p0)")]
        public void Power_五方言直译(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Power(x.Amt, 2m) > 100m));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "([amt] % @p0)")]
        [InlineData("PostgreSql", "MOD(\"amt\", @p0)")]
        [InlineData("MySql", "MOD(`amt`, @p0)")]
        [InlineData("Oracle", "MOD(\"amt\", :p0)")]
        [InlineData("Sqlite", "(\"amt\" % @p0)")]
        public void Mod_五方言运算符与函数对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Mod(x.Amt, 10m) == 0m));

            Assert.Contains(expected, sql);
        }

        // ───────── CAST ─────────

        // ⚠️ CAST 的目标类型关键词**不是五家一致的**（本测试曾名为「五方言直译」，
        //    那条断言在 MySQL / Oracle 上其实是非法 SQL —— 见 V34 矩阵文档）：
        //      int   → SS INT / PG INTEGER / MySQL SIGNED / Oracle NUMBER(10) / SQLite INTEGER
        //      string→ SS VARCHAR / PG VARCHAR / MySQL CHAR / Oracle VARCHAR2 / SQLite TEXT
        [Theory]
        [InlineData("SqlServer", "CAST([amt] AS INT)")]
        [InlineData("PostgreSql", "CAST(\"amt\" AS INTEGER)")]
        [InlineData("MySql", "CAST(`amt` AS SIGNED)")]
        [InlineData("Oracle", "CAST(\"amt\" AS NUMBER(10))")]
        [InlineData("Sqlite", "CAST(\"amt\" AS INTEGER)")]
        public void Cast_目标关键词按方言解析(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Cast(x.Amt).As<int>() > 5));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "CAST([code] AS VARCHAR(1000))")]
        [InlineData("PostgreSql", "CAST(\"code\" AS VARCHAR(1000))")]
        [InlineData("MySql", "CAST(`code` AS CHAR(1000))")]
        [InlineData("Oracle", "CAST(\"code\" AS VARCHAR2(1000))")]
        [InlineData("Sqlite", "CAST(\"code\" AS TEXT)")]
        public void Cast_字符串长度按方言落地(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Cast(x.Code).As<string>(1000) == "abc"));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "CAST([amt] AS DECIMAL(18, 4))")]
        [InlineData("PostgreSql", "CAST(\"amt\" AS NUMERIC(18, 4))")]
        [InlineData("MySql", "CAST(`amt` AS DECIMAL(18, 4))")]
        [InlineData("Oracle", "CAST(\"amt\" AS NUMBER(18, 4))")]
        [InlineData("Sqlite", "CAST(\"amt\" AS NUMERIC)")]
        public void Cast_小数精度按方言落地(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.Cast(x.Amt).As<decimal>(18, 4) > 5m));

            Assert.Contains(expected, sql);
        }

        // ───────── FormatDate ─────────

        [Theory]
        [InlineData("SqlServer", "CONVERT(varchar(19), [created_at], 120)")]
        [InlineData("PostgreSql", "TO_CHAR(\"created_at\", 'YYYY-MM-DD HH24:MI:SS')")]
        [InlineData("MySql", "DATE_FORMAT(`created_at`, '%Y-%m-%d %H:%i:%s')")]
        [InlineData("Oracle", "TO_CHAR(\"created_at\", 'YYYY-MM-DD HH24:MI:SS')")]
        [InlineData("Sqlite", "strftime('%Y-%m-%d %H:%M:%S', \"created_at\")")]
        public void FormatDate_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.FormatDate(x.CreatedAt, "yyyy-MM-dd HH:mm:ss") == "2026-01-01 00:00:00"));

            Assert.Contains(expected, sql);
        }

        /// <summary>
        /// <b>任意格式串都能渲染</b>（P37 新增能力）：token 译成各方言的格式符。
        /// <para>
        /// 五家的映射各不相同，最容易错的两处写在注释里：TO_CHAR 系分钟是 <c>MI</c>（<c>MM</c> 是月份）、
        /// 小时要 <c>HH24</c>（默认 <c>HH</c> 是 12 小时制）；MySQL 分钟是 <c>%i</c>（<c>%m</c> 是月份）；
        /// SQLite 反过来：分钟 <c>%M</c>、月份 <c>%m</c>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "FORMAT([created_at], 'yyyy/MM/dd HH:mm')")]
        [InlineData("PostgreSql", "TO_CHAR(\"created_at\", 'YYYY/MM/DD HH24:MI')")]
        [InlineData("MySql", "DATE_FORMAT(`created_at`, '%Y/%m/%d %H:%i')")]
        [InlineData("Oracle", "TO_CHAR(\"created_at\", 'YYYY/MM/DD HH24:MI')")]
        [InlineData("Sqlite", "strftime('%Y/%m/%d %H:%M', \"created_at\")")]
        public void FormatDate_任意格式_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.FormatDate(x.CreatedAt, "yyyy/MM/dd HH:mm") == "2026/01/01 00:00"));

            Assert.Contains(expected, sql);
        }

        /// <summary>
        /// <b>字面量要按各家的规则转义</b>：<c>TO_CHAR</c> 系必须加双引号（否则"年"里的字母被当格式符），
        /// MySQL / SQLite 里的 <c>%</c> 要双写（否则被当成格式符）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "FORMAT([created_at], 'yyyy年MM月dd日')")]
        [InlineData("PostgreSql", "TO_CHAR(\"created_at\", 'YYYY\"年\"MM\"月\"DD\"日\"')")]
        [InlineData("Oracle", "TO_CHAR(\"created_at\", 'YYYY\"年\"MM\"月\"DD\"日\"')")]
        [InlineData("MySql", "DATE_FORMAT(`created_at`, '%Y年%m月%d日')")]
        [InlineData("Sqlite", "strftime('%Y年%m月%d日', \"created_at\")")]
        public void FormatDate_中文分隔符_按方言转义(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.FormatDate(x.CreatedAt, "yyyy年MM月dd日") == "2026年01月01日"));

            Assert.Contains(expected, sql);
        }

        /// <summary>
        /// <b>不支持的 token 必须在构建期拒绝</b>：<c>yy</c> 在别处很常见，但这里没有确定映射
        /// （有的库是 2 位年、有的库直接当字面量），放过去只会在某个库上悄悄错。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void FormatDate_非法token_构建期拒绝(string dialectName)
        {
            Assert.Throws<NotSupportedException>(delegate
            {
                Render(dialectName, chain => chain
                    .Where(x => Sql.Func.FormatDate(x.CreatedAt, "yy-MM-dd") == "26-01-01"));
            });
        }

        /// <summary>
        /// <b>毫秒 <c>fff</c>（P37）</b>：SS / PG / Oracle 能内联（<c>.fff</c> / <c>MS</c> / <c>FF3</c>），
        /// MySQL 与 SQLite 的 <c>%f</c> 不是 3 位（6 位微秒 / <c>SS.SSS</c>），必须拆成拼接。
        /// <para>五家产物形态不同，但真库输出必须逐字相同（见 06-FormatDateTests）。</para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "FORMAT([created_at], 'yyyy/MM/dd HH:mm:ss.fff')")]
        [InlineData("PostgreSql", "TO_CHAR(\"created_at\", 'YYYY/MM/DD HH24:MI:SS.MS')")]
        [InlineData("Oracle", "TO_CHAR(\"created_at\", 'YYYY/MM/DD HH24:MI:SS.FF3')")]
        [InlineData("MySql", "CONCAT(DATE_FORMAT(`created_at`, '%Y/%m/%d %H:%i:%s.'), SUBSTRING(DATE_FORMAT(`created_at`, '%f'), 1, 3))")]
        [InlineData("Sqlite", "(strftime('%Y/%m/%d %H:%M:%S.', \"created_at\") || substr(strftime('%f', \"created_at\"), 4, 3))")]
        public void FormatDate_毫秒_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.FormatDate(x.CreatedAt, "yyyy/MM/dd HH:mm:ss.fff") == "2026/01/01 00:00:00.000"));

            Assert.Contains(expected, sql);
        }

        /// <summary>
        /// <b>位数不一致的 <c>f</c> 系列仍然拒绝</b>：<c>f</c> / <c>ff</c> / <c>ffff</c> 在五家没有
        /// 一致的写法（MySQL 只能给 6 位微秒），放过去就会"同代码不同结果"。
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void FormatDate_非3位毫秒_构建期拒绝(string dialectName)
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                Render(dialectName, chain => chain
                    .Where(x => Sql.Func.FormatDate(x.CreatedAt, "yyyy-MM-dd HH:mm:ss.ff") == "x"));
            });

            Assert.Contains("fff", ex.Message);
        }

        // ───────── 日期时间函数 ─────────

        [Theory]
        [InlineData("SqlServer", "DATEADD(day, @p0, [created_at])")]
        [InlineData("PostgreSql", "(\"created_at\" + (@p0 * INTERVAL '1 day'))")]
        [InlineData("MySql", "DATE_ADD(`created_at`, INTERVAL @p0 DAY)")]
        [InlineData("Oracle", "(\"created_at\" + :p0)")]
        [InlineData("Sqlite", "datetime(\"created_at\", @p0 || ' day')")]
        public void DateAdd_Day_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.DateAdd(x.CreatedAt, 7, DateUnit.Day) > x.CreatedAt));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "DATEADD(month, @p0, [created_at])")]
        [InlineData("PostgreSql", "INTERVAL '1 month'")]
        [InlineData("MySql", "INTERVAL @p0 MONTH")]
        [InlineData("Oracle", "ADD_MONTHS(\"created_at\", :p0)")]
        [InlineData("Sqlite", "@p0 || ' month'")]
        public void DateAdd_Month_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.DateAdd(x.CreatedAt, 1, DateUnit.Month) > x.CreatedAt));

            Assert.Contains(expected, sql);
        }

        [Theory]
        // SQL Server：分段合成（整日 × 86400 + 当日秒差），不用会溢出的 DATEDIFF(second)。
        [InlineData("SqlServer", "(CAST(DATEDIFF(day, [created_at], [created_at]) AS bigint) * 86400")]
        // PostgreSQL：必须套 TRUNC —— 否则 numeric 除法给出小数、物化成 int 时被四舍五入。
        [InlineData("PostgreSql", "TRUNC(EXTRACT(EPOCH FROM (\"created_at\" - \"created_at\")))")]
        [InlineData("MySql", "TIMESTAMPDIFF(SECOND, `created_at`, `created_at`)")]
        // Oracle：TIMESTAMP 相减是 INTERVAL，不能乘数字 ⇒ 拆分量求和。
        [InlineData("Oracle", "TRUNC(EXTRACT(DAY FROM (CAST(\"created_at\" AS TIMESTAMP)")]
        [InlineData("Sqlite", "julianday(\"created_at\") - julianday(\"created_at\")")]
        public void DateDiff_Second_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.DateDiff(ElapsedUnit.Second, x.CreatedAt, x.CreatedAt) > 60));

            Assert.Contains(expected, sql);
        }

        [Theory]
        // ★ V81f：C# 的 `x.CreatedAt.Year/.Month/.Day` 自动翻成 DatePart 各家形态。
        //   （D138 起 .Hour/.Minute/.Second 也一起翻了 —— SQL Server 补上 DATEPART 后，
        //     六个分量在五家都是原生能力，不再有「4 家能跑 1 家炸」的问题。）
        [InlineData("SqlServer", "YEAR([created_at])")]
        [InlineData("PostgreSql", "EXTRACT(year FROM \"created_at\")")]
        [InlineData("MySql", "YEAR(`created_at`)")]
        [InlineData("Oracle", "EXTRACT(YEAR FROM \"created_at\")")]
        [InlineData("Sqlite", "CAST(strftime('%Y', \"created_at\") AS INTEGER)")]
        public void 列Year_五方言直接翻译(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => x.CreatedAt.Year == 2026));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "MONTH([created_at])", "DAY([created_at])")]
        [InlineData("PostgreSql", "EXTRACT(month FROM \"created_at\")", "EXTRACT(day FROM \"created_at\")")]
        [InlineData("MySql", "MONTH(`created_at`)", "DAY(`created_at`)")]
        [InlineData("Oracle", "EXTRACT(MONTH FROM \"created_at\")", "EXTRACT(DAY FROM \"created_at\")")]
        [InlineData("Sqlite", "CAST(strftime('%m', \"created_at\") AS INTEGER)", "CAST(strftime('%d', \"created_at\") AS INTEGER)")]
        // 分量必须各自落对单位：把 Month 翻成 year、把 Day 翻成 month 的实现会在这里红。
        public void 列Month与Day_各自翻到自己的单位(string dialectName, string monthExpected, string dayExpected)
        {
            Assert.Contains(monthExpected, Render(dialectName, chain => chain
                .Where(x => x.CreatedAt.Month == 3)));

            Assert.Contains(dayExpected, Render(dialectName, chain => chain
                .Where(x => x.CreatedAt.Day == 15)));
        }

        [Theory]
        // ★ D138：C# 的 `x.CreatedAt.Hour/.Minute/.Second` 也自动翻成 DatePart。
        //   SQL Server 没有 HOUR()/MINUTE()/SECOND() 同名函数，只能 DATEPART（这就是当初
        //   只翻 Y/M/D 的阻塞点）；其余四家沿用各自既有的单位形态。
        [InlineData("SqlServer", "DATEPART(hour, [created_at])", "DATEPART(minute, [created_at])", "DATEPART(second, [created_at])")]
        [InlineData("PostgreSql", "EXTRACT(hour FROM \"created_at\")", "EXTRACT(minute FROM \"created_at\")", "FLOOR(EXTRACT(second FROM \"created_at\"))")]
        [InlineData("MySql", "HOUR(`created_at`)", "MINUTE(`created_at`)", "SECOND(`created_at`)")]
        [InlineData("Oracle", "EXTRACT(HOUR FROM CAST(\"created_at\" AS TIMESTAMP))", "EXTRACT(MINUTE FROM CAST(\"created_at\" AS TIMESTAMP))", "FLOOR(EXTRACT(SECOND FROM CAST(\"created_at\" AS TIMESTAMP)))")]
        [InlineData("Sqlite", "CAST(strftime('%H', \"created_at\") AS INTEGER)", "CAST(strftime('%M', \"created_at\") AS INTEGER)", "CAST(strftime('%S', \"created_at\") AS INTEGER)")]
        public void 列Hour与Minute与Second_各自翻到自己的单位(
            string dialectName, string hourExpected, string minuteExpected, string secondExpected)
        {
            Assert.Contains(hourExpected, Render(dialectName, chain => chain
                .Where(x => x.CreatedAt.Hour == 10)));

            Assert.Contains(minuteExpected, Render(dialectName, chain => chain
                .Where(x => x.CreatedAt.Minute == 20)));

            Assert.Contains(secondExpected, Render(dialectName, chain => chain
                .Where(x => x.CreatedAt.Second == 30)));
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        // `.Hour` 与 `Sql.Func.DatePart(DateUnit.Hour, …)` 必须产出**逐字节相同**的 SQL ——
        // 两条路收口同一个 SqlFunction.DatePart，不存在第二条渲染分支可以漂移。
        public void 列Hour_与SqlFuncDatePart产出逐字节相同(string dialectName)
        {
            Assert.Equal(
                Render(dialectName, chain => chain
                    .Where(x => Sql.Func.DatePart(DateUnit.Hour, x.CreatedAt) == 10)),
                Render(dialectName, chain => chain
                    .Where(x => x.CreatedAt.Hour == 10)));
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        // `.Year` 与 `Sql.Func.DatePart(DateUnit.Year, …)` 必须产出**逐字节相同**的 SQL：
        // 两条路收口同一个 SqlFunction.DatePart，不存在第二条渲染分支。
        public void 列Year_与SqlFuncDatePart产出逐字节相同(string dialectName)
        {
            string viaMember = Render(dialectName, chain => chain
                .Where(x => x.CreatedAt.Year == 2026));

            string viaFunction = Render(dialectName, chain => chain
                .Where(x => Sql.Func.DatePart(DateUnit.Year, x.CreatedAt) == 2026));

            Assert.Equal(viaFunction, viaMember);
        }

        [Theory]
        [InlineData("SqlServer", "YEAR([created_at])")]
        [InlineData("PostgreSql", "EXTRACT(year FROM \"created_at\")")]
        [InlineData("MySql", "YEAR(`created_at`)")]
        [InlineData("Oracle", "EXTRACT(YEAR FROM \"created_at\")")]
        // SQLite 要 CAST 出 int —— strftime 返回 TEXT，`' 2026 ' = 2026` 恒假（V81f 真库实测）
        [InlineData("Sqlite", "CAST(strftime('%Y', \"created_at\") AS INTEGER)")]
        public void DatePart_Year_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.DatePart(DateUnit.Year, x.CreatedAt) == 2026));

            Assert.Contains(expected, sql);
        }

        [Theory]
        [InlineData("SqlServer", "CAST([created_at] AS DATE)")]
        [InlineData("PostgreSql", "date_trunc('day', \"created_at\")")]
        [InlineData("MySql", "DATE(`created_at`)")]
        // ★ Oracle 的 'DAY' 是「本周第一天（周日）」不是「一天」⇒ 到日必须用无格式串的 TRUNC。
        [InlineData("Oracle", "TRUNC(\"created_at\")")]
        [InlineData("Sqlite", "date(\"created_at\")")]
        public void DateTrunc_Day_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, chain => chain
                .Where(x => Sql.Func.DateTrunc(DateUnit.Day, x.CreatedAt) == x.CreatedAt));

            Assert.Contains(expected, sql);
        }
    }
}
