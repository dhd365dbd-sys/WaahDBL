using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1 SELECT 的终结与聚合</b> —— 不物化整张表，只取一个数或一个布尔。
    /// <para>
    /// 这类语句走的是与 <c>ToList()</c> 完全不同的物化路径（标量读取），驱动层的
    /// 类型映射问题（<c>decimal</c> 精度、<c>bit</c> → <c>bool</c>、<c>COUNT</c> 的返回类型）
    /// 只在这条路径上暴露。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TerminalTests
    {
        /// <summary>
        /// §1.2 最基本的「连得上、表在、能数」：<c>Count()</c>。
        /// <para>
        /// 顺带断言投影是<b>逐列列出</b>而不是 <c>SELECT *</c>：<c>*</c> 会让列顺序随表结构变，
        /// 物化时按序号取值就会错位 —— 这类错误在单表用例里看不出来，到 JOIN 才炸。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 终结符_Count(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Person>();

                Assert.Equal(12L, query.Count());

                string sql = query.ToRendered().Sql;
                Assert.Contains("FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, "smoke_person"), sql);
                Assert.DoesNotContain("*", sql);
            }
        }

        /// <summary>
        /// §9.6 聚合一族：<c>COUNT</c> / <c>SUM</c> / <c>MIN</c> / <c>MAX</c> / <c>AVG</c>。
        /// <para>
        /// <b>AVG 用整型列 <c>safetystocklevel</c></b>（9900 ÷ 12 = 825）：Oracle 的 <c>AVG(NUMBER)</c>
        /// 返回 38 位精度，驱动 <c>GetValue</c> 在 <c>DecimalConv</c> 里直接溢出 —— 实测连原始值都读不到。
        /// 那是驱动对高精度 NUMBER 的固有限制，不是本库能修的；而 <c>SUM</c> / <c>MIN</c> / <c>MAX</c>
        /// 仍走 <c>decimal</c> 的 <c>listprice</c>，定点聚合的覆盖没有丢。
        /// <para>
        /// 断言到 3 位小数：<c>decimal</c> 在四家是定点、在 SQLite 是 <c>REAL</c>（浮点），
        /// 末位会有误差；断言本意是「聚合接对了列、算对了数」，不必替驱动保证第 4 位。
        /// </para>
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 聚合_Count_Sum_Min_Max_Avg(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Product>();

                // 自建 12 行 listprice：1000 / 1500 / 2.29 / 2.29 / 0×4 / 12 / 18.5 / 0 / 0
                // ⇒ SUM = 2535.08、AVG = 211.25666…、MIN = 0、MAX = 1500。全部可手算。
                Assert.Equal(12L, query.Count());
                Assert.Equal(2535.0800m, query.Sum(p => p.ListPrice));
                Assert.Equal(0.0000m, query.Min(p => p.ListPrice));
                Assert.Equal(1500.0000m, query.Max(p => p.ListPrice));
                // AVG 走整型列：Oracle 的 AVG(NUMBER) 返回 38 位精度，驱动 GetValue
                // 直接在 DecimalConv 里溢出（实测 InvalidCastException + OverflowException），
                // 连原始值都读不到 —— 与本库无关，是驱动对该类型的固有限制。
                // 整型列（smallint）的 AVG 精度低，五家都能读回；decimal 的聚合覆盖由上面的
                // SUM / MIN / MAX 承担。
                Assert.Equal(825m, query.Average(p => p.SafetyStockLevel), 3);
            }
        }

        /// <summary>
        /// §1.8 存在性与首行：<c>FirstOrDefault</c> / <c>Any</c> / <c>All</c>。
        /// <para>
        /// <c>All</c> 的译法是 <c>NOT EXISTS (… NOT pred)</c> 或 <c>NOT (… OR NOT pred)</c>，
        /// 空集时必须为 <c>true</c>（C# 语义）—— 这条用例里的表非空，验的是常规路径；
        /// 空集语义由 Where 那一族的 NULL 用例间接覆盖。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 终结符_FirstOrDefault_Any_All(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var firstable = db.From<Person>().Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId });

                Person first = firstable.FirstOrDefault();
                bool any = db.From<Person>().Where(p => p.BusinessEntityId == 999999).Any();
                bool all = db.From<Person>().All(p => p.BusinessEntityId > 0);

                string actual = (first == null
                        ? "null"
                        : first.BusinessEntityId.ToString(CultureInfo.InvariantCulture))
                    + " | " + any + " | " + all;

                Assert.Equal("1 | False | True", actual);
            }
        }

        /// <summary>
        /// <b>逃生口</b>：<c>SqlScalar</c> 直出 SQL。
        /// <para>
        /// ORM 覆盖不到的原生语句必须有一条「不被翻译、直接执行」的路。这条用例证明它真的
        /// 走到数据库、真的把标量读回来 —— 而不是在某处被拼进 LINQ 管道。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 逃生口_标量查询(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                string sql = "SELECT COUNT(*) FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, "smoke_person");
                Assert.Equal(12L, db.Ado.SqlScalar<long>(sql));
            }
        }

        /// <summary>
        /// <b><c>All()</c> 把 UNKNOWN 算作「不满足」：与 C# / LINQ 一致</b>（D218，改判自 D191）。
        /// <para>
        /// 旧实现 <c>SELECT COUNT(*) … WHERE NOT p</c> 对 NULL 行不计数，于是「有 NULL 行」
        /// 被当成「全部满足」（C# 里 <c>null &gt; 5</c> 是 <c>false</c>、<c>All</c> 应为 <c>false</c>）。
        /// 现改为 <c>COUNT(*) - COUNT(CASE WHEN p THEN 1 END)</c>：
        /// 后者只数 <c>p</c> 为 TRUE 的行，两者之差 = 「不为真」的行数（含 UNKNOWN），为 0 才是 All。
        /// </para>
        /// <para>
        /// 这条用例正是旧注释里预告的「变红那一刻」：五引擎同时改判，机制断言也一并反过来
        /// （`!(p)` 仍然数不到 NULL 行 —— 那是 SQL 三值逻辑本身的性质，与本 API 的语义无关）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 终结符_All_把UNKNOWN算作不满足(DbEngine engine)
        {
            const string table = "smoke_ord_all";

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(db, engine, table);
                db.Ado.ExecuteSql(CreateDdl(engine, table));

                try
                {
                    db.InsertInto<NullProbeRow>()
                        .Values(new List<NullProbeRow>
                        {
                            new NullProbeRow { Id = 1, N = 10 },
                            new NullProbeRow { Id = 2, N = null },
                            new NullProbeRow { Id = 3, N = 20 }
                        })
                        .Execute();

                    bool viaSql = db.From<NullProbeRow>().All(x => x.N > 5);

                    List<NullProbeRow> rows = db.From<NullProbeRow>().Select(x => x).ToList();
                    bool viaMemory = rows.All(x => x.N > 5);

                    long notTrue = db.From<NullProbeRow>().Where(x => !(x.N > 5)).Count();

                    // D218：SQL 与内存现在给同一个答案 —— NULL 行算「不满足」。
                    Assert.False(viaSql);
                    Assert.False(viaMemory);

                    // 机制对照：`WHERE NOT p` 仍然数不到 NULL 行（三值逻辑：NOT UNKNOWN = UNKNOWN），
                    // 所以「用取反谓词计数」这条老路永远做不到 C# 语义 —— 这正是要换成
                    // `COUNT(*) - COUNT(CASE WHEN p THEN 1 END)` 的原因。
                    Assert.Equal(0L, notTrue);

                    // 全部为 TRUE 时仍应是 true（不是「一律返回 false」）。
                    // ★ 用「非空主键 > 0」这种**真条件**：原来写的是
                    //   `x.N != null || x.N == null` —— 对永真式的同义反复，
                    //   读的人看不出在测什么，写的人下次也不会再写它。
                    //   换掉后判别力不变（All 若把 UNKNOWN 也算 false，这里照样红），
                    //   但条件本身能看懂。
                    Assert.True(db.From<NullProbeRow>().All(x => x.Id > 0));
                }
                finally
                {
                    DropQuietly(db, engine, table);
                }
            }
        }

        /// <summary><c>smoke_ord_all</c> 的实体：<c>n</c> 可空，用来制造 UNKNOWN 谓词。</summary>
        [Table("smoke_ord_all", Schema = RealDbTargets.TestSchema)]
        public class NullProbeRow
        {
            /// <summary>主键。</summary>
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            /// <summary>可空整数列。</summary>
            [Column(Name = "n")]
            public int? N { get; set; }
        }

        private static void DropQuietly(WaahDBLContext db, DbEngine engine, string table)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, table));
            }
            catch
            {
                // 第一次跑的时候表还不存在。
            }
        }

        private static string CreateDdl(DbEngine engine, string table)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + table + "] ([id] int NOT NULL PRIMARY KEY, [n] int NULL)";
                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + table + "` (`id` int NOT NULL PRIMARY KEY, `n` int NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + table + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"n\" NUMBER(10) NULL)";
                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + table + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY, \"n\" INTEGER NULL)";
                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + table + "\" (\"id\" int NOT NULL PRIMARY KEY, \"n\" int NULL)";
            }
        }
    }
}
