using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BinaryGrouping
{
    /// <summary>
    /// 结合性命中载体：<c>waahdbltest.smoke_arith</c>（三列整数）。种子固定 <c>(12, 2, 3)</c>：
    /// 这组值让每条算式都<b>整除</b>，从而只测括号、不掺进整数除法的方言分叉（⚠️5）。
    /// </summary>
    [Table("smoke_arith", Schema = RealDbTargets.TestSchema)]
    public class SmokeArithRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>左操作数（12）。</summary>
        [Column(Name = "a")]
        public int A { get; set; }

        /// <summary>中间操作数（2）。</summary>
        [Column(Name = "b")]
        public int B { get; set; }

        /// <summary>右操作数（3）。</summary>
        [Column(Name = "c")]
        public int C { get; set; }
    }

    /// <summary>
    /// <b>二元运算结合性的真库契约</b>（D185）。
    /// <para>
    /// <b>为什么必须有这一层</b>：金样只能证明「SQL 文本里有没有括号」，
    /// 证明不了「数据库认不认这个括号」。本组用例让数据库<b>算</b>出来的值说话 ——
    /// 修复前五家都把 <c>12 - (2 + 3)</c> 算成 <b>13</b>（期望 7），
    /// 且 <c>WHERE</c> 版本返回 0 行。这是静默错结果，单元测试用假连接抓不到。
    /// </para>
    /// <para>
    /// <b>种子选值理由</b>：<c>(12, 2, 3)</c> 让 <c>12 / (2*3)</c>、<c>12 % (2+3)</c> 都整除，
    /// 于是 MySQL / Oracle 的「<c>/</c> 是精确除法」这条分叉（⚠️5）不会干扰断言 ——
    /// 本文件红了就只可能是括号问题。
    /// </para>
    /// </summary>
    public class BinaryGroupingResultTests
    {
        private const string TableName = "smoke_arith";

        /// <summary>减法右嵌套加法：<c>12 - (2 + 3)</c> 必须是 7（无括号是 13）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 减法_右嵌套加法_结果正确(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                int value = db.From<SmokeArithRow>()
                    .Select(x => x.A - (x.B + x.C))
                    .Single();

                Assert.True(value == 7,
                    RealDbTargets.DisplayName(engine) + "：12 - (2 + 3) 应得 7，实得 " + value
                    + "（13 = 括号被吞，渲染成 12 - 2 + 3）。");
            });
        }

        /// <summary>减法右嵌套减法：<c>12 - (2 - 3)</c> 必须是 13（无括号是 7）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 减法_右嵌套减法_结果正确(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                int value = db.From<SmokeArithRow>()
                    .Select(x => x.A - (x.B - x.C))
                    .Single();

                Assert.True(value == 13,
                    RealDbTargets.DisplayName(engine) + "：12 - (2 - 3) 应得 13，实得 " + value
                    + "（7 = 括号被吞，渲染成 12 - 2 - 3）。");
            });
        }

        /// <summary>除法右嵌套乘法：<c>12 / (2 * 3)</c> 必须是 2（无括号是 18）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 除法_右嵌套乘法_结果正确(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                int value = db.From<SmokeArithRow>()
                    .Select(x => x.A / (x.B * x.C))
                    .Single();

                Assert.True(value == 2,
                    RealDbTargets.DisplayName(engine) + "：12 / (2 * 3) 应得 2，实得 " + value
                    + "（18 = 括号被吞，渲染成 12 / 2 * 3）。");
            });
        }

        /// <summary>取模右嵌套加法：<c>12 % (2 + 3)</c> 必须是 2（无括号是 3）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 取模_右嵌套加法_结果正确(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                int value = db.From<SmokeArithRow>()
                    .Select(x => x.A % (x.B + x.C))
                    .Single();

                Assert.True(value == 2,
                    RealDbTargets.DisplayName(engine) + "：12 % (2 + 3) 应得 2，实得 " + value
                    + "（3 = 括号被吞，渲染成 12 % 2 + 3）。");
            });
        }

        /// <summary>
        /// 谓词里的同一形态：<c>WHERE a - (b + c) = 7</c> 必须命中这一行。
        /// <para>
        /// 这条比投影更狠：括号被吞时它不是「值不对」而是<b>查不到数据</b> ——
        /// 调用方看到的是一张空表，没有任何异常或错误值可循。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词_减法右嵌套加法_命中行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeArithRow>()
                    .Where(x => x.A - (x.B + x.C) == 7)
                    .Count();

                Assert.True(hits == 1,
                    RealDbTargets.DisplayName(engine) + "：WHERE 12 - (2 + 3) = 7 应命中 1 行，实得 "
                    + hits + " 行。");
            });
        }

        /// <summary>谓词里的除法形态：<c>WHERE a / (b * c) = 2</c> 必须命中这一行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词_除法右嵌套乘法_命中行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeArithRow>()
                    .Where(x => x.A / (x.B * x.C) == 2)
                    .Count();

                Assert.True(hits == 1,
                    RealDbTargets.DisplayName(engine) + "：WHERE 12 / (2 * 3) = 2 应命中 1 行，实得 "
                    + hits + " 行。");
            });
        }

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeArithRow>().Values(new List<SmokeArithRow>
                    {
                        new SmokeArithRow { Id = 1, A = 12, B = 2, C = 3 }
                    }).Execute();

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            }
            catch
            {
                // 表本来就不存在 —— 清理阶段不关心原因。
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [a] int NOT NULL, [b] int NOT NULL, [c] int NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `a` int NOT NULL, `b` int NOT NULL, `c` int NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"a\" NUMBER(10) NOT NULL,"
                        + " \"b\" NUMBER(10) NOT NULL, \"c\" NUMBER(10) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"a\" INTEGER NOT NULL,"
                        + " \"b\" INTEGER NOT NULL, \"c\" INTEGER NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"a\" int NOT NULL,"
                        + " \"b\" int NOT NULL, \"c\" int NOT NULL)";
            }
        }
    }
}
