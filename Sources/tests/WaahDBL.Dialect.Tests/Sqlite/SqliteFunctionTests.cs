using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.Sqlite
{
    /// <summary>
    /// SQLite 标量函数映射测试（窗口函数基线 3.25.0+）。
    /// <para>
    /// SQLite 的关键差异：<c>INSTR(b, a)</c> 查找（参数序同 Oracle、反 SQL Server）、
    /// <c>(a % b)</c> 运算符取模、<c>CEIL</c> 向上取整、<c>SUBSTR</c> 正负位置实现左右取字符、
    /// 日期函数走 <c>strftime</c> / <c>julianday</c> / <c>datetime</c> 家族
    /// —— 这是五家中形态与其余四家相差最大的一家。
    /// </para>
    /// </summary>
    public class SqliteFunctionTests
    {
        private static readonly IFunctionDialect Dialect = new SqliteDialect();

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
            Assert.Equal("SUBSTR(a, b, c)", F(SqlFunction.Substring, "a", "b", "c"));
        }

        [Fact]
        public void 取左N字符_用SUBSTR位置1()
        {
            Assert.Equal("SUBSTR(a, 1, b)", F(SqlFunction.Left, "a", "b"));
        }

        [Fact]
        public void 取右N字符_用SUBSTR负位置()
        {
            Assert.Equal("SUBSTR(a, -b)", F(SqlFunction.Right, "a", "b"));
        }

        [Fact]
        public void 查找子串_用INSTR_参数序同Oracle()
        {
            // ⭐ SQLite 的 INSTR(目标串, 子串) —— 与 Oracle 同序，与 SQL Server 反序。
            Assert.Equal("INSTR(b, a)", F(SqlFunction.CharIndex, "a", "b"));
        }

        [Fact]
        public void 替换_用REPLACE()
        {
            Assert.Equal("REPLACE(a, b, c)", F(SqlFunction.Replace, "a", "b", "c"));
        }

        /// <summary>
        /// <b>没有原生 REVERSE ⇒ 递归 CTE 逐字符累加</b>（D363）。
        /// <para>
        /// ★ 刻意<b>不用 <c>group_concat</c></b>：它的拼接顺序没有 <c>ORDER BY</c> 保证
        /// （聚合 ORDER BY 要 3.44+，不在基线内）。累加式只取 <c>i = 0</c> 那一行，
        /// 与输出行顺序无关 —— 这条断言把「改成 group_concat」当场钉红。
        /// </para>
        /// </summary>
        [Fact]
        public void 反转_用递归CTE逐字符累加()
        {
            Assert.Equal(
                "(WITH RECURSIVE waahdbl_reverse_rec(i, acc) AS (SELECT LENGTH(a), ''"
                + " UNION ALL SELECT i - 1, acc || SUBSTR(a, i, 1)"
                + " FROM waahdbl_reverse_rec WHERE i > 0)"
                + " SELECT acc FROM waahdbl_reverse_rec WHERE i = 0)",
                F(SqlFunction.Reverse, "a"));
        }

        [Fact]
        public void 拼接_用双竖线且每个操作数IFNULL()
        {
            // ⭐⭐ SQLite 是五家里唯一用 || 的（"SQLite 的字符串拼接不是 +"）；而 || 遇 NULL 返回 NULL，
            //     与 C# 的 `null + "x"` 得 "x" 不一致 ⇒ D139 起每个操作数裹 IFNULL(x, '')。
            Assert.Equal("(IFNULL(a, '') || IFNULL(b, '') || IFNULL(c, ''))",
                F(SqlFunction.Concat, "a", "b", "c"));
            Assert.DoesNotContain("+", F(SqlFunction.Concat, "a", "b", "c"));
        }

        [Fact]
        public void 拼接_单实参也加括号()
        {
            Assert.Equal("(IFNULL(a, ''))", F(SqlFunction.Concat, "a"));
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
        public void 向上取整_用CEIL()
        {
            Assert.Equal("CEIL(a)", F(SqlFunction.Ceiling, "a"));
        }

        [Fact]
        public void 取模_渲染为百分号运算符()
        {
            Assert.Equal("(a % b)", F(SqlFunction.Mod, "a", "b"));
        }

        // ───────────────────────── 类型转换 / 格式化 ─────────────────────────

        [Fact]
        public void CAST_走白名单类型映射()
        {
            // SQLite 的 CAST 接受任意类型名，真正决定结果的是「类型亲和性」——
            // 这里直接落到四种亲和性关键词（INTEGER / TEXT / NUMERIC / REAL）。
            Assert.Equal("CAST(a AS INTEGER)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(bool) }));
            Assert.Equal("CAST(a AS INTEGER)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(short) }));
            Assert.Equal("CAST(a AS INTEGER)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(int) }));
            Assert.Equal("CAST(a AS INTEGER)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(long) }));
            Assert.Equal("CAST(a AS REAL)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(float) }));
            Assert.Equal("CAST(a AS REAL)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(double) }));
            Assert.Equal("CAST(a AS NUMERIC)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal) }));
            Assert.Equal("CAST(a AS TEXT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(DateTime) }));
        }

        [Fact]
        public void CAST_字符串走TEXT且长度被忽略()
        {
            // SQLite 是动态类型，没有定长语义 ⇒ 长度不生效，但也不存在「截断」，不是降级。
            Assert.Equal("CAST(a AS TEXT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string) }));
            Assert.Equal("CAST(a AS TEXT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string), 1000 }));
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
        public void 日期格式化_用strftime()
        {
            Assert.Equal("strftime('%Y-%m-%d %H:%M:%S', a)",
                FM(SqlFunction.FormatDate, new string[] { "a" }, new object[] { "yyyy-MM-dd HH:mm:ss" }));
            Assert.Equal("strftime('%Y-%m-%d', a)",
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
                "strftime('%H:%M:%S', a)",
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
        public void 当前时间_用datetime函数()
        {
            // ★ strftime(…'%f') 才带毫秒；datetime('now') 只到秒（真库实测）。
            Assert.Equal("strftime('%Y-%m-%d %H:%M:%f','now','localtime')", F(SqlFunction.Now));
            Assert.Equal("strftime('%Y-%m-%d %H:%M:%f','now')", F(SqlFunction.UtcNow));
        }

        [Fact]
        public void 加时间增量_日时分秒用datetime与竖线拼modifier()
        {
            // ⭐ SQLite 的 modifier 本身是字符串（如 '+7 day'），
            //    故用 || 拼出来；n 若是参数则保持参数化。
            Assert.Equal("datetime(dt, n || ' day')",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Day }));
            Assert.Equal("datetime(dt, n || ' hour')",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Hour }));
        }

        [Fact]
        public void 加时间增量_月年夹到目标月末()
        {
            // ★ 真库实测 2026-11-08：SQLite 的 '1 month' 是「推进后规范化」，
            //   2024-01-31 加 1 月得 2024-03-02（越过 2 月末再溢出）；四家都给 2024-02-29。
            //   故月/年要判「目标月放不下这一天」并夹到月末，同时补回原时间部分。
            const string lastDay =
                "date(dt, 'start of month', (n + 1) || ' month', '-1 day')";

            Assert.Equal(
                "CASE WHEN CAST(strftime('%d', dt) AS INTEGER) > CAST(strftime('%d', " + lastDay + ") AS INTEGER)"
                + " THEN " + lastDay + " || ' ' || time(dt) ELSE datetime(dt, n || ' month') END",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Month }));

            // 年 = 12 个月，走同一套夹法。
            const string lastDay12 =
                "date(dt, 'start of month', ((n * 12) + 1) || ' month', '-1 day')";

            Assert.Equal(
                "CASE WHEN CAST(strftime('%d', dt) AS INTEGER) > CAST(strftime('%d', " + lastDay12 + ") AS INTEGER)"
                + " THEN " + lastDay12 + " || ' ' || time(dt) ELSE datetime(dt, (n * 12) || ' month') END",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Year }));
        }

        [Fact]
        public void 加时间增量_周按7天换算()
        {
            // ⚠️ SQLite 没有 week modifier；旧实现落到 default 的 'day'，
            //    DateAdd(x, 2, Week) 只加 2 天（静默少 5 倍）。改为 ×7 天。
            Assert.Equal("datetime(dt, (n * 7) || ' day')",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Week }));
        }

        [Fact]
        public void 时间差_用julianday换算()
        {
            Assert.Equal("CAST((julianday(b) - julianday(a)) * 86400 AS INTEGER)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Second }));
            Assert.Equal("CAST((julianday(b) - julianday(a)) * 86400 / 3600 AS INTEGER)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Hour }));
            Assert.Equal("CAST((julianday(b) - julianday(a)) * 86400 / 60 AS INTEGER)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Minute }));
            Assert.Equal("CAST((julianday(b) - julianday(a)) * 86400 / 86400 AS INTEGER)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Day }));
        }

        [Fact]
        public void 取时间部分_用strftime()
        {
            // ★ 必须 CAST 出 int：strftime 返回 TEXT，而 SQLite 的比较规则「整数 < 文本」
            //   会让 `strftime('%Y', dt) = 2026` **恒假**（静默 0 行，不报错）。真库实测见 V81f。
            Assert.Equal("CAST(strftime('%Y', a) AS INTEGER)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Year }));
            Assert.Equal("CAST(strftime('%m', a) AS INTEGER)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Month }));
            Assert.Equal("CAST(strftime('%d', a) AS INTEGER)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Day }));
            Assert.Equal("CAST(strftime('%H', a) AS INTEGER)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Hour }));
            Assert.Equal("CAST(strftime('%M', a) AS INTEGER)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Minute }));
            Assert.Equal("CAST(strftime('%S', a) AS INTEGER)",
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Second }));
        }

        [Fact]
        public void 取时间部分_不支持周单位()
        {
            // SQLite 实装明确拒绝 Week（strftime 无 ISO 周）。
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Week });
            });

            Assert.Equal("DatePart", ex.Feature);
        }

        [Fact]
        public void 截断到日_用date()
        {
            Assert.Equal("date(a)",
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
        public void 当月最后一天_用date多modifier串联()
        {
            Assert.Equal("date(a, 'start of month', '+1 month', '-1 day')",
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
