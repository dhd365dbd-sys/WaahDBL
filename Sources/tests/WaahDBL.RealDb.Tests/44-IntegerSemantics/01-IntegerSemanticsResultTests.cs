using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.IntegerSemantics
{
    /// <summary>
    /// 整数语义载体：<c>waahdbltest.smoke_intsem</c>。
    /// <para>
    /// 四行种子专为「正负 + 整除/不整除」设计：<c>(7,2)</c>、<c>(-7,2)</c>、<c>(10,3)</c>、<c>(7,-2)</c> ——
    /// 前三列的 <c>a / b</c> 在 C# 里都是 <c>3 / -3 / 3 / -3</c>（向零截断）；
    /// <c>amt</c> 取 <c>1.5 / -1.5 / 2.5 / 0</c>，覆盖 <c>(int)</c> 的四种取整边界。
    /// </para>
    /// </summary>
    [Table("smoke_intsem", Schema = RealDbTargets.TestSchema)]
    public class SmokeIntSemRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被除数。</summary>
        [Column(Name = "a")]
        public int A { get; set; }

        /// <summary>除数。</summary>
        [Column(Name = "b")]
        public int B { get; set; }

        /// <summary>小数列（(int) 截断与小数除法的载体）。</summary>
        [Column(Name = "amt")]
        public decimal Amt { get; set; }

        /// <summary>字符串列（仅占位，保证 Oracle 建表结构与另四家一致）。</summary>
        [Column(Name = "s")]
        public string S { get; set; }
    }

    /// <summary>
    /// <b>整数语义的真库契约</b>（D186）。
    /// <para>
    /// 修复前的实测症状（五库）：
    /// <list type="bullet">
    /// <item>MySQL：<c>7/2</c> 读回 <b>4</b>（3.5 被银行家舍入）、<c>-7/2</c> 读回 <b>-4</b>、
    /// <c>WHERE a/b = 3</c> 返回 <b>0 行</b>（应 2 行）；</item>
    /// <item>Oracle：<c>10/3</c> 读回时驱动直接抛 <c>InvalidCastException</c>（循环小数）、
    /// <c>WHERE a/b = 3</c> 返回 <b>0 行</b>；</item>
    /// <item><c>(int)amt</c> 五家都返回 <b>2 / -2 / 2</b>（应 1 / -1 / 2）——CAST 被透明消解，
    /// 读回时又按银行家舍入；<c>WHERE (int)amt = 1</c> 返回 <b>0 行</b>。</item>
    /// </list>
    /// </para>
    /// </summary>
    public class IntegerSemanticsResultTests
    {
        private const string TableName = "smoke_intsem";

        /// <summary>
        /// <b>整数除法</b>：<c>a / b</c> 必须向零截断（C# 语义）。
        /// <para>7/2=3、-7/2=-3、10/3=3、7/-2=-3；MySQL / Oracle 修复前分别是 4 / -4 / 3 / -4。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 整数除法_向零截断(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(3, Divide(db, 1));
                Assert.Equal(-3, Divide(db, 2));
                Assert.Equal(3, Divide(db, 3));
                Assert.Equal(-3, Divide(db, 4));
            });
        }

        /// <summary>
        /// <b>整数除法的谓词</b>：<c>WHERE a / b = 3</c> 必须命中 7/2 与 10/3 两行。
        /// <para>修复前 MySQL / Oracle 返回 0 行 —— 调用方只会看到一张空表。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 整数除法_谓词命中两行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeIntSemRow>().Where(x => x.A / x.B == 3).Count();

                Assert.True(hits == 2,
                    RealDbTargets.DisplayName(engine) + "：WHERE a / b = 3 应命中 2 行（7/2、10/3），实得 "
                    + hits + " 行。");
            });
        }

        /// <summary>
        /// <b>显式转换</b>：<c>(int)amt</c> 必须向零截断（1.5→1、-1.5→-1、2.5→2、0→0）。
        /// <para>修复前五家都返回 2 / -2 / 2 / 0 —— 用户写的截断意图整个丢失。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 显式转换_向零截断(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(1, Truncated(db, 1));
                Assert.Equal(-1, Truncated(db, 2));
                Assert.Equal(2, Truncated(db, 3));
                Assert.Equal(0, Truncated(db, 4));
            });
        }

        /// <summary>显式转换在谓词里：<c>WHERE (int)amt = 1</c> 必须命中 1.5 那一行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 显式转换_谓词命中一行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeIntSemRow>().Where(x => (int)x.Amt == 1).Count();

                Assert.True(hits == 1,
                    RealDbTargets.DisplayName(engine) + "：WHERE (int)amt = 1 应命中 1 行，实得 " + hits + " 行。");
            });
        }

        /// <summary>
        /// <b>对照：小数除法不受影响</b>。C# 的 <c>decimal / int</c> 不截断，
        /// 若把截断规则误加到小数除法上，1.5 / 2 会变成 0。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 小数除法_保留小数(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(0.75m, Half(db, 1));
                Assert.Equal(-0.75m, Half(db, 2));
                Assert.Equal(1.25m, Half(db, 3));
                Assert.Equal(0m, Half(db, 4));
            });
        }

        private static int Divide(WaahDBLContext db, int id)
        {
            return db.From<SmokeIntSemRow>().Where(x => x.Id == id).Select(x => x.A / x.B).Single();
        }

        private static int Truncated(WaahDBLContext db, int id)
        {
            return db.From<SmokeIntSemRow>().Where(x => x.Id == id).Select(x => (int)x.Amt).Single();
        }

        private static decimal Half(WaahDBLContext db, int id)
        {
            return db.From<SmokeIntSemRow>().Where(x => x.Id == id).Select(x => x.Amt / 2).Single();
        }

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeIntSemRow>().Values(new List<SmokeIntSemRow>
                    {
                        new SmokeIntSemRow { Id = 1, A = 7, B = 2, Amt = 1.5m, S = "x" },
                        new SmokeIntSemRow { Id = 2, A = -7, B = 2, Amt = -1.5m, S = "x" },
                        new SmokeIntSemRow { Id = 3, A = 10, B = 3, Amt = 2.5m, S = "x" },
                        new SmokeIntSemRow { Id = 4, A = 7, B = -2, Amt = 0m, S = "x" }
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
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [a] int NOT NULL, [b] int NOT NULL, [amt] decimal(9,2) NOT NULL, [s] nvarchar(50) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `a` int NOT NULL, `b` int NOT NULL, `amt` decimal(9,2) NOT NULL, `s` varchar(50) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"a\" NUMBER(10) NOT NULL, \"b\" NUMBER(10) NOT NULL, \"amt\" NUMBER(9,2) NOT NULL,"
                        + " \"s\" VARCHAR2(50) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"a\" INTEGER NOT NULL, \"b\" INTEGER NOT NULL, \"amt\" NUMERIC NOT NULL, \"s\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"a\" int NOT NULL, \"b\" int NOT NULL, \"amt\" numeric(9,2) NOT NULL, \"s\" varchar(50) NULL)";
            }
        }
    }
}
