using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.MySql
{
    /// <summary>
    /// MySQL 标量函数映射测试（版本基线 8.0.19，D8）。
    /// <para>
    /// MySQL 的关键差异：<c>CHAR_LENGTH</c> 长度、<c>LOCATE(a, b)</c> 查找、
    /// <c>MOD(a, b)</c> 函数形态取模、<c>DATE_FORMAT</c> 格式化、
    /// <c>DATE_ADD(dt, INTERVAL n unit)</c> 加增量、<c>TIMESTAMPDIFF</c> 求差（原生完整间隔语义）。
    /// </para>
    /// </summary>
    public class MySqlFunctionTests
    {
        private static readonly IFunctionDialect Dialect = new MySqlDialect();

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
        public void 长度_用CHAR_LENGTH()
        {
            // ⭐ MySQL 用 CHAR_LENGTH（字符数）；LENGTH 在 MySQL 里是字节数，语义不同。
            Assert.Equal("CHAR_LENGTH(a)", F(SqlFunction.Length, "a"));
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
        public void 查找子串_用LOCATE()
        {
            // ⭐ MySQL 用 LOCATE(子串, 目标串)。
            Assert.Equal("LOCATE(a, b)", F(SqlFunction.CharIndex, "a", "b"));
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
        public void 拼接_用CONCAT_WS跳过NULL()
        {
            // ⭐ D139：C# 的 `null + "x"` 得 "x"（NULL 当空串），而 MySQL 的 CONCAT 遇 NULL 返回 NULL。
            //    CONCAT_WS('', …) 会**跳过 NULL 参数**，与 C# 语义一致；分隔符 '' 是结构常量、不进参数。
            Assert.Equal("CONCAT_WS('', a, b, c)", F(SqlFunction.Concat, "a", "b", "c"));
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
            Assert.Equal("MOD(a, b)", F(SqlFunction.Mod, "a", "b"));
        }

        // ───────────────────────── 类型转换 / 格式化 ─────────────────────────

        [Fact]
        public void CAST_走白名单类型映射()
        {
            // ★ MySQL 的 CAST 允许清单（官方手册 14.10）里**没有 VARCHAR / INT / BIGINT / SMALLINT / BIT**：
            //   整数一律 SIGNED，字符串一律 CHAR。旧版落成 BIGINT 的 SQL 在 MySQL 上是跑不起来的。
            Assert.Equal("CAST(a AS SIGNED)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(short) }));
            Assert.Equal("CAST(a AS SIGNED)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(int) }));
            Assert.Equal("CAST(a AS SIGNED)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(long) }));
            Assert.Equal("CAST(a AS FLOAT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(float) }));
            Assert.Equal("CAST(a AS DOUBLE)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(double) }));
            Assert.Equal("CAST(a AS DECIMAL)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal) }));
            Assert.Equal("CAST(a AS DATETIME)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(DateTime) }));
        }

        [Fact]
        public void CAST_布尔在MySQL上构建期否决()
        {
            // MySQL 的 CAST 没有布尔目标（BOOL 只是 TINYINT(1) 别名，不在允许清单里）。
            // 用 SIGNED 顶替会把「转成布尔」变成「转成整数」——语义不同，按铁律否决而非降级。
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(bool) });
            });

            Assert.Equal("CAST", ex.Feature);
            Assert.Contains("As<int>()", ex.Message);
        }

        [Fact]
        public void CAST_字符串走CHAR不走VARCHAR()
        {
            // CHAR 不带长度时由 MySQL 按表达式推算最大长度；VARCHAR 在 CAST 里是非法的。
            Assert.Equal("CAST(a AS CHAR)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string) }));
            Assert.Equal("CAST(a AS CHAR(1000))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string), 1000 }));
        }

        [Fact]
        public void CAST_精度参与关键词()
        {
            Assert.Equal("CAST(a AS DECIMAL(18))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal), 18 }));
            Assert.Equal("CAST(a AS DECIMAL(18, 4))",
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
        public void 日期格式化_用DATE_FORMAT()
        {
            // ⭐ MySQL 的 %i 是"分"（%m 是月），与 .NET/PG 的 token 不同。
            Assert.Equal("DATE_FORMAT(a, '%Y-%m-%d %H:%i:%s')",
                FM(SqlFunction.FormatDate, new string[] { "a" }, new object[] { "yyyy-MM-dd HH:mm:ss" }));
            Assert.Equal("DATE_FORMAT(a, '%Y-%m-%d')",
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
                "DATE_FORMAT(a, '%H:%i:%s')",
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
        public void 当前时间_用NOW与UTC_TIMESTAMP()
        {
            // ★ NOW(3)：不带 fsp 的 NOW() 只有秒精度（真库实测：连取 10 次毫秒全为 0）。
            Assert.Equal("NOW(3)", F(SqlFunction.Now));
            Assert.Equal("UTC_TIMESTAMP(3)", F(SqlFunction.UtcNow));
        }

        [Fact]
        public void 加时间增量_用DATE_ADD与INTERVAL_单位大写()
        {
            // ⭐ MySQL 的 DateUnitKeyword 返回**大写**单位（DAY/MONTH/...），
            //    这与 SQL Server/PG/Oracle 的小写/大写各有不同，逐字钉死。
            Assert.Equal("DATE_ADD(dt, INTERVAL n DAY)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Day }));
            Assert.Equal("DATE_ADD(dt, INTERVAL n MONTH)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Month }));
            Assert.Equal("DATE_ADD(dt, INTERVAL n WEEK)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Week }));
        }

        [Fact]
        public void 时间差_用TIMESTAMPDIFF_单位大写()
        {
            // ⭐ MySQL 的 TIMESTAMPDIFF 原生就是"完整间隔"语义，
            //    不需要像 SQL Server/PG 那样除以秒数换算。
            Assert.Equal("TIMESTAMPDIFF(SECOND, a, b)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Second }));
            Assert.Equal("TIMESTAMPDIFF(HOUR, a, b)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Hour }));
            Assert.Equal("TIMESTAMPDIFF(MINUTE, a, b)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Minute }));
            Assert.Equal("TIMESTAMPDIFF(DAY, a, b)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Day }));
        }

        [Fact]
        public void 取时间部分_用大写函数名()
        {
            Assert.Equal("YEAR(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Year }));
            Assert.Equal("MONTH(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Month }));
            Assert.Equal("DAY(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Day }));
            Assert.Equal("HOUR(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Hour }));
            Assert.Equal("MINUTE(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Minute }));
            Assert.Equal("SECOND(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Second }));
        }

        [Fact]
        public void 取时间部分_不支持周单位()
        {
            // MySQL 实装拒绝 Week（YEARWEEK 语义跨库不一致）。
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Week });
            });

            Assert.Equal("DatePart", ex.Feature);
        }

        [Fact]
        public void 截断到日_用DATE()
        {
            Assert.Equal("DATE(a)",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Day }));
        }

        [Fact]
        public void 截断到非日单位抛异常()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Month });
            });

            Assert.Equal("DateTrunc", ex.Feature);
        }

        [Fact]
        public void 当月最后一天_用LAST_DAY()
        {
            Assert.Equal("LAST_DAY(a)", F(SqlFunction.EoMonth, "a"));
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
