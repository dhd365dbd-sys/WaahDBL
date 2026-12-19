using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.SqlServer;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Dialect.Tests.SqlServer
{
    /// <summary>
    /// SQL Server 标量函数映射测试：<see cref="SqlFunction"/> 全部 26 个枚举值
    /// 在该方言下翻译成什么文本。
    /// <para>
    /// 直接调 <see cref="IFunctionDialect.RenderFunction"/>，不经 builder 链 ——
    /// 因为本测试的目的是钉"函数名映射表"，而不是钉整条 SQL 的组装。
    /// 组装形态由 Golden 测试负责，两层分工明确。
    /// </para>
    /// <para>
    /// 版本基线 2012+：<c>CONCAT</c>（2012+）与 <c>OFFSET…FETCH</c>（2012+）为下限。
    /// </para>
    /// </summary>
    public class SqlServerFunctionTests
    {
        private static readonly IFunctionDialect Dialect = new SqlServerDialect();

        /// <summary>用占位实参渲染（实参文本对函数名映射无影响）。</summary>
        private static string F(SqlFunction function, params string[] arguments)
        {
            return Dialect.RenderFunction(function, new List<string>(arguments), null);
        }

        /// <summary>带元数据实参渲染（DateAdd / DateDiff / DatePart / DateTrunc / Cast / FormatDate 用）。</summary>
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
        public void 长度_用LEN而非LENGTH()
        {
            // ⭐ SQL Server 独有：LEN。但 LEN 不数尾随空格（LEN('abc  ') = 3），
            //    与其余四家的 LENGTH 语义不同 —— D208 用哨兵把这条差异补齐：
            //    `(LEN(a + '|') - 1)` 才是「字符数」。
            Assert.Equal("(LEN(a + '|') - 1)", F(SqlFunction.Length, "a"));
        }

        [Fact]
        public void 取子串_用SUBSTRING()
        {
            Assert.Equal("SUBSTRING(a, b, c)", F(SqlFunction.Substring, "a", "b", "c"));
        }

        [Fact]
        public void 取左右N字符_用LEFT与RIGHT()
        {
            // SQL Server 是少数原生有 LEFT/RIGHT 的方言。
            Assert.Equal("LEFT(a, b)", F(SqlFunction.Left, "a", "b"));
            Assert.Equal("RIGHT(a, b)", F(SqlFunction.Right, "a", "b"));
        }

        [Fact]
        public void 查找子串_用CHARINDEX_参数序为搜索串在前()
        {
            // ⭐ 注意参数顺序与 PG 的 POSITION(a IN b) / MySQL 的 LOCATE 不同：
            //    CHARINDEX(搜索串, 目标串) —— 第一个实参是被找的子串。
            Assert.Equal("CHARINDEX(a, b)", F(SqlFunction.CharIndex, "a", "b"));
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
            // ⭐ SQL Server 走 CONCAT(...) 函数形态；SQLite 走 || 运算符。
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
            // ⭐ SQL Server / PG / MySQL 用 CEILING；Oracle / SQLite 用 CEIL。
            Assert.Equal("CEILING(a)", F(SqlFunction.Ceiling, "a"));
        }

        [Fact]
        public void 取模_渲染为百分号运算符()
        {
            // ⭐ 注意：这里是 SqlFunction.Mod（用户显式调用取模函数）走 %。
            //    Oracle 的取模是 MOD(a,b) 函数形态，且当前渲染器统一输出 %
            //    —— 这是账本 D52 的未闭合项，见 OracleFunctionTests 的对应断言。
            Assert.Equal("(a % b)", F(SqlFunction.Mod, "a", "b"));
        }

        // ───────────────────────── 类型转换 / 格式化 ─────────────────────────

        [Fact]
        public void CAST_走白名单类型映射()
        {
            // SQL Server 是原型方言：ANSI 关键词照抄就对（另外四家都有实质差异）。
            Assert.Equal("CAST(a AS BIT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(bool) }));
            Assert.Equal("CAST(a AS SMALLINT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(short) }));
            Assert.Equal("CAST(a AS INT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(int) }));
            Assert.Equal("CAST(a AS BIGINT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(long) }));
            Assert.Equal("CAST(a AS REAL)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(float) }));
            Assert.Equal("CAST(a AS FLOAT)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(double) }));
            Assert.Equal("CAST(a AS DECIMAL)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(decimal) }));
            Assert.Equal("CAST(a AS DATETIME)",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(DateTime) }));
        }

        [Fact]
        public void CAST_字符串无长度不假默认()
        {
            // 不再默认 varchar(50)：那会让更长的值**静默截断**（项目铁律：不静默降级）。
            Assert.Equal("CAST(a AS VARCHAR(MAX))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string) }));
        }

        [Fact]
        public void CAST_长度与精度参与关键词()
        {
            Assert.Equal("CAST(a AS VARCHAR(1000))",
                FM(SqlFunction.Cast, new string[] { "a" }, new object[] { typeof(string), 1000 }));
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
        public void 日期格式化_用CONVERT_style120()
        {
            Assert.Equal("CONVERT(varchar(19), a, 120)",
                FM(SqlFunction.FormatDate, new string[] { "a" }, new object[] { "yyyy-MM-dd HH:mm:ss" }));
            Assert.Equal("CONVERT(varchar(10), a, 120)",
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
                "FORMAT(a, 'HH:mm:ss')",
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
        public void 当前时间_用SYSDATETIME与SYSUTCDATETIME()
        {
            Assert.Equal("SYSDATETIME()", F(SqlFunction.Now));
            Assert.Equal("SYSUTCDATETIME()", F(SqlFunction.UtcNow));
        }

        [Fact]
        public void 加时间增量_用DATEADD_单位关键词为小写()
        {
            Assert.Equal("DATEADD(day, n, dt)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Day }));
            Assert.Equal("DATEADD(year, n, dt)",
                FM(SqlFunction.DateAdd, new string[] { "dt", "n" }, new object[] { DateUnit.Year }));
        }

        [Fact]
        public void 时间差_分段合成秒数_不用会溢出的DATEDIFF_second()
        {
            // ⭐ SQL Server 原生 DATEDIFF 是"边界计数"，本项目折成秒数再除以单位秒数。
            //    但**不能**直接 DATEDIFF(second, …)：它返回 int，超过 ≈68 年就
            //    "The datediff function resulted in an overflow"（DateDiff(Day, 生日, 今天) 都会炸）。
            //    故改成「整日 × 86400 + b 当日秒 − a 当日秒」，整日先 CAST 成 bigint。
            const string total =
                "(CAST(DATEDIFF(day, a, b) AS bigint) * 86400"
                + " + DATEDIFF(second, CAST(b AS date), b)"
                + " - DATEDIFF(second, CAST(a AS date), a))";

            Assert.Equal(total,
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Second }));
            Assert.Equal("(" + total + " / 3600)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Hour }));
            Assert.Equal("(" + total + " / 60)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Minute }));
            Assert.Equal("(" + total + " / 86400)",
                FM(SqlFunction.DateDiff, new string[] { "a", "b" }, new object[] { ElapsedUnit.Day }));
        }

        [Fact]
        public void 取时间部分_年月日用同名函数()
        {
            Assert.Equal("YEAR(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Year }));
            Assert.Equal("MONTH(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Month }));
            Assert.Equal("DAY(a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Day }));
        }

        /// <summary>
        /// <b>时/分/秒走 <c>DATEPART</c></b>（D138）：SQL Server <b>没有</b>
        /// <c>HOUR()</c> / <c>MINUTE()</c> / <c>SECOND()</c> 这三个函数，
        /// 只有 <c>DATEPART(hour, …)</c> 这一条路。修前这里直接抛
        /// <c>NotSupportedException</c>，连带 <c>x.Col.Hour</c> 也被否决。
        /// </summary>
        [Fact]
        public void 取时间部分_时分秒走DATEPART()
        {
            Assert.Equal("DATEPART(hour, a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Hour }));
            Assert.Equal("DATEPART(minute, a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Minute }));
            Assert.Equal("DATEPART(second, a)", FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Second }));
        }

        /// <summary>Week 仍不支持（WEEK / ISO_WEEK 口径跨库不一致），构建期抛。</summary>
        [Fact]
        public void 取时间部分_周仍抛异常()
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
            {
                FM(SqlFunction.DatePart, new string[] { "a" }, new object[] { DateUnit.Week });
            });

            Assert.Equal("DatePart", ex.Feature);
        }

        [Fact]
        public void 截断到日_用CAST_AS_DATE()
        {
            Assert.Equal("CAST(a AS DATE)",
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
        public void 当月最后一天_用EOMONTH()
        {
            Assert.Equal("EOMONTH(a)", F(SqlFunction.EoMonth, "a"));
        }

        // ───────────────────────── 覆盖率闸门 ─────────────────────────

        [Fact]
        public void 函数族总数_是40()
        {
            // 防漂移闸门：新增 SqlFunction 枚举值时，五库的函数测试都必须同步补断言。
            // 实测口径（dotnet test 输出）：36 个成员 ——
            //   Coalesce,NullIf,Length,Lower,Upper,TrimEnd,TrimStart,Substring,Round,Abs,
            //   Ceiling,Floor,Concat,Trim,Left,Right,CharIndex,Replace,Power,Mod,
            //   Cast,FormatDate,Now,UtcNow,DateAdd,DateDiff,DatePart,DateTrunc,EoMonth,
            //   Greatest,Least（D214，行内极值）
            string[] names = Enum.GetNames(typeof(SqlFunction));

            Assert.True(
                names.Length == 40,
                "SqlFunction 现有成员：" + string.Join(",", names)
                + "。数量为 " + names.Length + "，五库函数测试需同步核对。");
        }
    }
}
