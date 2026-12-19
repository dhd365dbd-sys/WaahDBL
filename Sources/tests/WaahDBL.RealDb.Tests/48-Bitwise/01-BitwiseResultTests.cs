using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Bitwise
{
    /// <summary>位运算载体：<c>waahdbltest.smoke_bits</c>。</summary>
    [Table("smoke_bits", Schema = RealDbTargets.TestSchema)]
    public class SmokeBitsRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>位标志列（含负值，验补码语义）。</summary>
        [Column(Name = "flags")]
        public int Flags { get; set; }
    }

    /// <summary>
    /// <b>按位与 / 按位或的真库契约</b>（D189）。
    /// <para>
    /// 修复前 <c>x.Flags &amp; 3</c> 在<b>构建期</b>就抛「不支持的表达式形态：And」——
    /// 五家都跑不到数据库。
    /// </para>
    /// <para>
    /// 现在 SQL Server / PostgreSQL / MySQL / SQLite 直接用 <c>&amp;</c> / <c>|</c>；
    /// Oracle 用 <c>BITAND(a, b)</c> 与恒等式 <c>a + b - BITAND(a, b)</c>。
    /// 本组用例锁两件事：<b>正数</b>与<b>负数补码</b>下的结果在五家一致。
    /// </para>
    /// </summary>
    public class BitwiseResultTests
    {
        private const string TableName = "smoke_bits";

        /// <summary>6 &amp; 3 = 2；-6 &amp; 3 = 2（补码下两者低位相同）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 按位与_正负一致(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(2, And(db, 1));
                Assert.Equal(2, And(db, 2));
            });
        }

        /// <summary>6 | 3 = 7；-6 | 3 = -5（Oracle 的 <c>a + b - BITAND(a, b)</c> 在负数上同样成立）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 按位或_正负一致(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(7, Or(db, 1));
                Assert.Equal(-5, Or(db, 2));
            });
        }

        /// <summary>谓词形态：<c>WHERE (flags &amp; 3) = 2</c> 必须命中两行（6 与 -6 的低两位都是 10）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 按位与_谓词命中两行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeBitsRow>().Where(x => (x.Flags & 3) == 2).Count();

                Assert.True(hits == 2,
                    RealDbTargets.DisplayName(engine) + "：WHERE (flags & 3) = 2 应命中 2 行，实得 " + hits + " 行。");
            });
        }

        private static int And(WaahDBLContext db, int id)
        {
            return db.From<SmokeBitsRow>().Where(x => x.Id == id).Select(x => x.Flags & 3).Single();
        }

        private static int Or(WaahDBLContext db, int id)
        {
            return db.From<SmokeBitsRow>().Where(x => x.Id == id).Select(x => x.Flags | 3).Single();
        }

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeBitsRow>().Values(new List<SmokeBitsRow>
                    {
                        new SmokeBitsRow { Id = 1, Flags = 6 },
                        new SmokeBitsRow { Id = 2, Flags = -6 }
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
                        + " ([id] int NOT NULL PRIMARY KEY, [flags] int NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `flags` int NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"flags\" NUMBER(10) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"flags\" INTEGER NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"flags\" int NOT NULL)";
            }
        }
    }
}
