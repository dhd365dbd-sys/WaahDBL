using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.Oracle;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.Oracle
{
    /// <summary>
    /// Oracle 标量函数映射测试（版本基线 19c）。
    /// <para>
    /// Oracle 的关键差异：<c>SUBSTR</c> 正负位置实现左右取字符、
    /// <c>INSTR(b, a)</c> 查找（参数序与 SQL Server 相反）、<c>MOD(a, b)</c> 取模、
    /// <c>SYSDATE</c> 当前时间、<c>TO_CHAR</c> 格式化、分单位走不同函数的加增量
    /// （日/周/时/分/秒用算术、月/年用 <c>ADD_MONTHS</c>）。
    /// </para>
    /// </summary>
    public class OracleFunctionTests
    {
        private static readonly IFunctionDialect Dialect = new OracleDialect();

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
        public void 取子串_用SUBSTR()
        {
            // ⭐ Oracle 用 SUBSTR（无 STRING 全称）。
            Assert.Equal("SUBSTR(a, b, c)", F(SqlFunction.Substring, "a", "b", "c"));
        }

        [Fact]
        public void 取左N字符_用SUBSTR位置1()
        {
            // ⭐ Oracle 无 LEFT 函数 —— 用 SUBSTR(a, 1, n) 等价改写。
            Assert.Equal("SUBSTR(a, 1, b)", F(SqlFunction.Left, "a", "b"));
        }

        [Fact]
        public void 取右N字符_用SUBSTR负位置()
        {
            // ⭐ Oracle 无 RIGHT 函数 —— 用 SUBSTR(a, -n) 等价改写。
            Assert.Equal("SUBSTR(a, -b)", F(SqlFunction.Right, "a", "b"));
        }

        [Fact]
        public void 查找子串_用INSTR_参数序与SQLServer相反()
        {
            // ⭐ ORACLE INSTR(目标串, 子串) —— 与 SQL Server 的 CHARINDEX(子串, 目标串) 相反！
            //    这是最容易被"看起来都是函数调用"蒙过去的差异点。
            Assert.Equal("INSTR(b, a)", F(SqlFunction.CharIndex, "a", "b"));
        }

        [Fact]
        public void 替换_用REPLACE()
        {
            Assert.Equal("REPLACE(a, b, c)", F(SqlFunction.Replace, "a", "b", "c"));
        }

        [Fact]
        public void 反转_按字符展开_不用原生()
        {
            // D363：Oracle 的 REVERSE 按**字节**倒排（REVERSE('abc中') 得 '���cba'），
            // 所以不能用它 —— 改成「逐字符 + 按 LEVEL 倒序聚合」。
            // ★ 这条断言把展开式整段钉住：LISTAGG 一旦写成 ASC（或漏掉 ORDER BY），
            //   真库会给出 'abc中' 而不是 '中cba'。
            Assert.Equal(
                "(SELECT LISTAGG(SUBSTR(a, LEVEL, 1)) WITHIN GROUP (ORDER BY LEVEL DESC)"
                + " FROM dual CONNECT BY LEVEL <= LENGTH(a))",
                F(SqlFunction.Reverse, "a"));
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
        public void 向上取整_用CEIL而非CEILING()
        {
            // ⭐ Oracle 用 CEIL（对比 SQL Server / PG / MySQL 的 CEILING）。
            Assert.Equal("CEIL(a)", F(SqlFunction.Ceiling, "a"));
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
            // Oracle 只认自带类型名：BIGINT / DATETIME / BIT 都会抛 ORA-00902 invalid datatype。
            Assert.Equal("CAST(a AS NUMBER(1))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(bool) }));
            Assert.Equal("CAST(a AS NUMBER(5))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(short) }));
            Assert.Equal("CAST(a AS NUMBER(10))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(int) }));
            Assert.Equal("CAST(a AS NUMBER(19))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(long) }));
            Assert.Equal("CAST(a AS BINARY_FLOAT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(float) }));
            Assert.Equal("CAST(a AS BINARY_DOUBLE)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(double) }));
            Assert.Equal("CAST(a AS NUMBER)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal) }));
            Assert.Equal("CAST(a AS TIMESTAMP)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(DateTime) }));
        }

        [Fact]
        public void CAST_字符串走VARCHAR2()
        {
            // Oracle 的 VARCHAR2 在 SQL 层上限 4000 字符，CAST 也不支持 CLOB。
            Assert.Equal("CAST(a AS VARCHAR2(4000))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string) }));
            Assert.Equal("CAST(a AS VARCHAR2(1000))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string), 1000 }));
        }

        [Fact]
        public void CAST_精度参与关键词()
        {
            Assert.Equal("CAST(a AS NUMBER(18))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal), 18 }));
            Assert.Equal("CAST(a AS NUMBER(18, 4))",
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
        public void 当前时间_用LOCALTIMESTAMP与SYS_EXTRACT_UTC()
        {
            // ★ SYSDATE 是 DATE（秒精度），会把毫秒抹掉；LOCALTIMESTAMP 是会话时区的 TIMESTAMP。
            Assert.Equal("LOCALTIMESTAMP", F(SqlFunction.Now));
            Assert.Equal("SYS_EXTRACT_UTC(SYSTIMESTAMP)", F(SqlFunction.UtcNow));
        }

        [Fact]
        public void 加时间增量_日为纯算术()
        {
            // ⭐ Oracle 日期是数值型（1 = 1 天），故日单位直接相加。
            Assert.Equal("(dt + n)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Day }));
        }

        [Fact]
        public void 加时间增量_周用乘7()
        {
            Assert.Equal("(dt + n * 7)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Week }));
        }

        [Fact]
        public void 加时间增量_时分秒用分数除法()
        {
            // ⭐ 1 小时 = 1/24 天，1 分 = 1/1440 天，1 秒 = 1/86400 天。
            Assert.Equal("(dt + n / 24)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Hour }));
            Assert.Equal("(dt + n / 1440)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Minute }));
            Assert.Equal("(dt + n / 86400)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Second }));
        }

        [Fact]
        public void 加时间增量_月年用ADD_MONTHS()
        {
            Assert.Equal("ADD_MONTHS(dt, n)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Month }));
            Assert.Equal("ADD_MONTHS(dt, n * 12)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Year }));
        }

        [Fact]
        public void 时间差_拆INTERVAL分量求秒数_不乘间隔()
        {
            // ★ 真库实测 2026-11-08：TIMESTAMP 相减是 INTERVAL DAY TO SECOND，
            //   `(b - a) * 86400` 直接 ORA-00936（应为 NUMBER，却获得 INTERVAL）。
            //   只有 DATE 相减才是天数 —— 而真库表大量是 TIMESTAMP，故必须拆分量求和。
            const string total =
                "EXTRACT(DAY FROM (CAST(b AS TIMESTAMP) - CAST(a AS TIMESTAMP))) * 86400"
                + " + EXTRACT(HOUR FROM (CAST(b AS TIMESTAMP) - CAST(a AS TIMESTAMP))) * 3600"
                + " + EXTRACT(MINUTE FROM (CAST(b AS TIMESTAMP) - CAST(a AS TIMESTAMP))) * 60"
                + " + EXTRACT(SECOND FROM (CAST(b AS TIMESTAMP) - CAST(a AS TIMESTAMP)))";

            Assert.Equal("TRUNC(" + total + ")",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Second }));
            Assert.Equal("TRUNC((" + total + ") / 3600)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Hour }));
            Assert.Equal("TRUNC((" + total + ") / 60)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Minute }));
            Assert.Equal("TRUNC((" + total + ") / 86400)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Day }));
        }

        [Fact]
        public void 取时间部分_用EXTRACT_单位大写()
        {
            Assert.Equal("EXTRACT(YEAR FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Year }));
            Assert.Equal("EXTRACT(MONTH FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Month }));
            Assert.Equal("EXTRACT(DAY FROM a)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Day }));
        }

        [Fact]
        public void 取时间部分_周单位构建期否决()
        {
            // ⚠️ 旧实现让 Week 落到 default、渲染成 EXTRACT(DAY …)——那是「日」不是「周」，静默错值。
            //    现在与 SQL Server / MySQL / SQLite 一致：构建期抛，不猜。
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Week });
            });

            Assert.Contains("Week", ex.Message);
        }

        [Fact]
        public void 取时间部分_时分秒用大写()
        {
            // ★ D138：时分秒必须先把 DATE 转 TIMESTAMP —— EXTRACT(HOUR FROM DATE) 报 ORA-30076
            //   （DATE 只允许取 YEAR/MONTH/DAY）；对 TIMESTAMP 列是 no-op。
            Assert.Equal("EXTRACT(HOUR FROM CAST(a AS TIMESTAMP))",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Hour }));
            Assert.Equal("EXTRACT(MINUTE FROM CAST(a AS TIMESTAMP))",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Minute }));

            // SECOND 还要 FLOOR：EXTRACT(SECOND FROM TIMESTAMP) 带小数（30.5），C# 是整数 30。
            Assert.Equal("FLOOR(EXTRACT(SECOND FROM CAST(a AS TIMESTAMP)))",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Second }));
        }

        [Fact]
        public void 截断到日_用无格式串的TRUNC()
        {
            // ★ 真库实测 2026-11-08：Oracle 的 'DAY' 不是「一天」，而是「本周第一天（周日）」——
            //   TRUNC(2024-01-31, 'DAY') = 2024-01-28，早 3 天且不报错。
            Assert.Equal("TRUNC(a)",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Day }));
        }

        [Fact]
        public void 截断到其余单位_格式串逐一对齐()
        {
            Assert.Equal("TRUNC(a, 'YYYY')",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Year }));
            Assert.Equal("TRUNC(a, 'MM')",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Month }));
            Assert.Equal("TRUNC(a, 'IW')",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Week }));

            // 小时是 'HH24'（旧实现写的 'HOUR' 会 ORA-01821 日期格式无法识别），分钟是 'MI'。
            Assert.Equal("TRUNC(a, 'HH24')",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Hour }));
            Assert.Equal("TRUNC(a, 'MI')",
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Minute }));
        }

        [Fact]
        public void 截断到秒_构建期否决()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.DateTrunc, new string[] { "a" }, new object[] { DateUnit.Second });
            });

            Assert.Contains("Second", ex.Message);
        }

        [Fact]
        public void 当月最后一天_外层加TRUNC抹掉时间()
        {
            // ★ 真库实测：LAST_DAY(2024-01-31 13:45) 保留 13:45（Oracle 的 DATE 带时间），
            //   而另外四家都返回当日 00:00:00。加 TRUNC 统一到「当天零点」。
            Assert.Equal("TRUNC(LAST_DAY(a))", F(SqlFunction.EoMonth, "a"));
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
