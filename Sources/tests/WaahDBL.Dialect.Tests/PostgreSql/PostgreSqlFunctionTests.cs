using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.PostgreSql
{
    /// <summary>
    /// PostgreSQL 标量函数映射测试（版本基线 8.4+）。
    /// <para>
    /// PG 的关键差异：<c>POSITION(a IN b)</c> 中缀形态的 CharIndex、
    /// <c>MOD(a, b)</c> 函数形态的取模、<c>EXTRACT(unit FROM dt)</c> 取部分、
    /// <c>TO_CHAR</c> 格式化、<c>dt + (n * INTERVAL '1 unit')</c> 加增量、
    /// <c>EXTRACT(EPOCH FROM b - a)</c> 求差。
    /// </para>
    /// </summary>
    public class PostgreSqlFunctionTests
    {
        private static readonly IFunctionDialect Dialect = new PostgreSqlDialect();

        private static string F(SqlFunction function, params string[] arguments)
        {
            return Dialect.RenderFunction(function, new List<string>(arguments), null);
        }

        private static string FM(SqlFunction function, string[] arguments, object[] meta)
        {
            return Dialect.RenderFunction(function, new List<string>(arguments), new List<object>(meta));
        }

        // ───────────────────────── 通用 ─────────────────────────

        [Fact]
        public void 空值合并与空值判断()
        {
            Assert.Equal("COALESCE(a, b)", F(SqlFunction.Coalesce, "a", "b"));
            Assert.Equal("NULLIF(a, b)", F(SqlFunction.NullIf, "a", "b"));
        }

        [Fact]
        public void 大小写转换()
        {
            Assert.Equal("LOWER(a)", F(SqlFunction.Lower, "a"));
            Assert.Equal("UPPER(a)", F(SqlFunction.Upper, "a"));
        }

        [Fact]
        public void 去空格三种()
        {
            Assert.Equal("RTRIM(a)", F(SqlFunction.TrimEnd, "a"));
            Assert.Equal("LTRIM(a)", F(SqlFunction.TrimStart, "a"));
            Assert.Equal("TRIM(a)", F(SqlFunction.Trim, "a"));
        }

        // ───────────────────────── 字符串 ─────────────────────────

        [Fact]
        public void 长度_用LENGTH()
        {
            Assert.Equal("LENGTH(a)", F(SqlFunction.Length, "a"));
        }

        [Fact]
        public void 取子串_用SUBSTRING()
        {
            Assert.Equal("SUBSTRING(a, b, c)", F(SqlFunction.Substring, "a", "b", "c"));
        }

        [Fact]
        public void 取左右N字符_用LEFT与RIGHT()
        {
            Assert.Equal("LEFT(a, b)", F(SqlFunction.Left, "a", "b"));
            Assert.Equal("RIGHT(a, b)", F(SqlFunction.Right, "a", "b"));
        }

        [Fact]
        public void 查找子串_用POSITION中缀形态()
        {
            // ⭐ PG 独有：POSITION(子串 IN 目标串) 是 SQL 标准的中缀写法，
            //    与 SQL Server 的 CHARINDEX(a, b)、MySQL 的 LOCATE(a, b) 形态都不同。
            Assert.Equal("POSITION(a IN b)", F(SqlFunction.CharIndex, "a", "b"));
        }

        [Fact]
        public void 替换_用REPLACE()
        {
            Assert.Equal("REPLACE(a, b, c)", F(SqlFunction.Replace, "a", "b", "c"));
        }

        [Fact]
        public void 反转_用REVERSE()
        {
            // D362：四家原生同名同形。
            Assert.Equal("REVERSE(a)", F(SqlFunction.Reverse, "a"));
        }

        [Fact]
        public void 拼接_用CONCAT函数()
        {
            Assert.Equal("CONCAT(a, b, c)", F(SqlFunction.Concat, "a", "b", "c"));
        }

        // ───────────────────────── 数学 ─────────────────────────

        [Fact]
        public void 数学函数常规形态()
        {
            Assert.Equal("ROUND(a, b)", F(SqlFunction.Round, "a", "b"));
            Assert.Equal("ABS(a)", F(SqlFunction.Abs, "a"));
            Assert.Equal("FLOOR(a)", F(SqlFunction.Floor, "a"));
            Assert.Equal("POWER(a, b)", F(SqlFunction.Power, "a", "b"));
        }

        [Fact]
        public void 向上取整_用CEILING()
        {
            Assert.Equal("CEILING(a)", F(SqlFunction.Ceiling, "a"));
        }

        [Fact]
        public void 取模_用MOD函数()
        {
            // ⭐ PG 走 MOD(a, b) 函数形态（对比 SQL Server 的 (a % b) 运算符形态）。
            Assert.Equal("MOD(a, b)", F(SqlFunction.Mod, "a", "b"));
        }

        // ───────────────────────── 类型转换 / 格式化 ─────────────────────────

        [Fact]
        public void CAST_走白名单类型映射()
        {
            // 与 ANSI 的两处实质差异：BIT 是位串不是布尔 → BOOLEAN；DATETIME 不存在 → TIMESTAMP。
            Assert.Equal("CAST(a AS BOOLEAN)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(bool) }));
            Assert.Equal("CAST(a AS SMALLINT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(short) }));
            Assert.Equal("CAST(a AS INTEGER)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(int) }));
            Assert.Equal("CAST(a AS BIGINT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(long) }));
            Assert.Equal("CAST(a AS REAL)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(float) }));
            Assert.Equal("CAST(a AS DOUBLE PRECISION)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(double) }));
            Assert.Equal("CAST(a AS NUMERIC)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal) }));
            Assert.Equal("CAST(a AS TIMESTAMP)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(DateTime) }));
        }

        [Fact]
        public void CAST_字符串无长度走TEXT()
        {
            // PostgreSQL 的惯用不限长字符串是 TEXT（varchar(50) 那种假默认会静默截断）。
            Assert.Equal("CAST(a AS TEXT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string) }));
        }

        [Fact]
        public void CAST_长度与精度参与关键词()
        {
            Assert.Equal("CAST(a AS VARCHAR(1000))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string), 1000 }));
            Assert.Equal("CAST(a AS NUMERIC(18))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal), 18 }));
            Assert.Equal("CAST(a AS NUMERIC(18, 4))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal), 18, 4 }));
        }

        [Fact]
        public void CAST_不支持的类型抛异常()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(Guid) });
            });

            Assert.Equal("CAST", ex.Feature);
        }

        [Fact]
        public void 日期格式化_用TO_CHAR()
        {
            Assert.Equal("TO_CHAR(a, 'YYYY-MM-DD HH24:MI:SS')",
                FM(SqlFunction.FormatDate, new string[] { "a" }, new object[] { "yyyy-MM-dd HH:mm:ss" }));
            Assert.Equal("TO_CHAR(a, 'YYYY-MM-DD')",
                FM(SqlFunction.FormatDate, new string[] { "a" }, new object[] { "yyyy-MM-dd" }));
        }

        /// <summary>
        /// <b>任意格式串按 token 映射渲染</b>（P37）：<c>"HH:mm:ss"</c> 以前属于"白名单外"会抛，
        /// 现在把 token 译成各家格式符。★ 特别注意分钟与月份的写法差异
        /// （TO_CHAR 是 <c>MI</c>、MySQL 是 <c>%i</c>、SQLite 反过来 <c>%M</c>）。
        /// </summary>
        [Fact]
        public void 日期格式化_任意格式串按token映射()
        {
            Assert.Equal(
                "TO_CHAR(a, 'HH24:MI:SS')",
                FM(SqlFunction.FormatDate, new string[] { "a" }, new object[] { "HH:mm:ss" }));
        }

        /// <summary>不支持的 token 仍然构建期拒绝（<c>yy</c> 在别处常见、这里没有确定映射）。</summary>
        [Fact]
        public void 日期格式化_非法token抛异常()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.FormatDate, new string[] { "a" }, new object[] { "yy-MM-dd" });
            });

            Assert.Equal("FormatDate", ex.Feature);
        }

        // ───────────────────────── 日期时间 ─────────────────────────

        [Fact]
        public void 当前时间_用NOW与AT_TIME_ZONE()
        {
            // ★ 真库实测：NOW() 是 timestamptz，读回被换成 UTC 墙上时间（Kind=Utc）；
            //   LOCALTIMESTAMP 才是「会话本地墙钟」，与另外四家同口径。
            Assert.Equal("LOCALTIMESTAMP", F(SqlFunction.Now));
            Assert.Equal("(NOW() AT TIME ZONE 'UTC')", F(SqlFunction.UtcNow));
        }

        [Fact]
        public void 加时间增量_用INTERVAL乘法形态()
        {
            // ⭐ PG 形态：dt + (n * INTERVAL '1 unit')。
            Assert.Equal("(dt + (n * INTERVAL '1 day'))",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Day }));
            Assert.Equal("(dt + (n * INTERVAL '1 month'))",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Month }));
        }

        [Fact]
        public void 时间差_用EXTRACT_EPOCH并套TRUNC()
        {
            // ⭐ PG 形态：TRUNC(EXTRACT(EPOCH FROM (b - a)) / 单位秒数)。
            //   必套 TRUNC：numeric 除法不做截断，1.5 天会算成 1.5，物化 int 时被驱动四舍五入成 2
            //   （另外四家都给 1）。取 TRUNC 而非 FLOOR：负数时四家都朝零（-1.5 天 → -1）。
            Assert.Equal("TRUNC(EXTRACT(EPOCH FROM (b - a)))",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Second }));
            Assert.Equal("TRUNC(EXTRACT(EPOCH FROM (b - a)) / 3600)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Hour }));
            Assert.Equal("TRUNC(EXTRACT(EPOCH FROM (b - a)) / 86400)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Day }));
        }

        [Fact]
        public void 取时间部分_用EXTRACT_FROM()
        {
            Assert.Equal("EXTRACT(year FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Year }));
            Assert.Equal("EXTRACT(month FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Month }));
            Assert.Equal("EXTRACT(day FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Day }));
        }

        [Fact]
        public void 取时间部分_支持周与时分秒_不同于SQLServer()
        {
            // ⭐ PG 的 DatePart 覆盖 7 档全部单位（SQL Server 只支持 Y/M/D + 时分秒，周仍抛）。
            Assert.Equal("EXTRACT(week FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Week }));
            Assert.Equal("EXTRACT(hour FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Hour }));
            Assert.Equal("EXTRACT(minute FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Minute }));

            // ★ D138：SECOND 套 FLOOR —— EXTRACT(SECOND) 带小数（30.5），C# 的 Second 是整数 30；
            //   不 FLOOR 时物化成 int 会四舍五入（30.7 → 31），静默差 1。
            Assert.Equal("FLOOR(EXTRACT(second FROM a))",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Second }));
        }

        [Fact]
        public void 截断到单位_用date_trunc()
        {
            Assert.Equal("date_trunc('day', a)",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Day }));
            Assert.Equal("date_trunc('month', a)",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Month }));
        }

        [Fact]
        public void 当月最后一天_用date_trunc与INTERVAL组合()
        {
            Assert.Equal("(date_trunc('month', a) + INTERVAL '1 month' - INTERVAL '1 day')",
                F(SqlFunction.EoMonth, "a"));
        }

        // ───────────────────────── 覆盖率闸门 ─────────────────────────

        [Fact]
        public void 函数族总数_是40()
        {
            Assert.True(
                Enum.GetNames(typeof(SqlFunction)).Length == 40,
                "SqlFunction 成员数变化，五库函数测试需同步核对。");
        }
    }
}
