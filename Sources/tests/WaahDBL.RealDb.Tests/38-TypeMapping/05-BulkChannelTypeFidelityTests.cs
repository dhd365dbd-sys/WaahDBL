using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TypeMapping
{
    /// <summary>
    /// <b>原生批量通道的类型保真度</b>用的表：<c>waahdbltest.smoke_bulktype</c>。
    /// <para>
    /// 三条通道写同一份数据：单行 SQL、常规多行 VALUES、原生批量（<c>ExecuteBulk</c>）。
    /// 断言口径只有一条 —— <b>三条通道落库的值必须一模一样</b>。
    /// 这是「同一份实体、同一张表，换个通道值就变」这类缺陷唯一的发现方式。
    /// </para>
    /// </summary>
    [Table("smoke_bulktype", Schema = RealDbTargets.TestSchema)]
    public class SmokeBulkTypeRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>带毫秒的时间列（全精度时间的最常见形态）。</summary>
        [Column(Name = "dt")]
        public DateTime Dt { get; set; }

        /// <summary>6 位小数的小数列。</summary>
        [Column(Name = "amt", Precision = 18, Scale = 6)]
        public decimal Amt { get; set; }

        /// <summary>布尔列（Oracle 无原生布尔，落 NUMBER(1)）。</summary>
        [Column(Name = "flag")]
        public bool Flag { get; set; }
    }

    /// <summary>
    /// <b>批量通道 vs 单行通道：同一份数据必须落成同样的值</b>（先写用例、再决定改法）。
    /// <para>
    /// 这里刻意不写「Oracle 会丢毫秒」之类的预判：用例只说「三条通道结果相同」，
    /// 由实测决定谁是异类。
    /// </para>
    /// </summary>
    public class BulkChannelTypeFidelityTests
    {
        private const string TableName = "smoke_bulktype";

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static List<SmokeBulkTypeRow> Rows()
        {
            List<SmokeBulkTypeRow> rows = new List<SmokeBulkTypeRow>();

            for (int i = 0; i < 10; i++)
            {
                rows.Add(new SmokeBulkTypeRow
                {
                    Id = i + 1,
                    Dt = new DateTime(2024, 1, 15, 6, 30, 15, 250 + i, DateTimeKind.Unspecified),
                    Amt = 1000.123456m + i,
                    Flag = i % 2 == 0
                });
            }

            return rows;
        }

        /// <summary>
        /// <b>单行插入</b>（基线）：ms / 6 位小数 / 布尔都要原样往返。
        /// <para>这条是另外两条的对照组 —— 它红了说明问题不在批量通道。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 基线_单行插入保真(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                SmokeBulkTypeRow row = Rows()[0];
                db.InsertInto<SmokeBulkTypeRow>().Values(new List<SmokeBulkTypeRow> { row }).Execute();

                SmokeBulkTypeRow read = db.From<SmokeBulkTypeRow>().Where(x => x.Id == row.Id).Single();

                Assert.Equal(row.Dt, read.Dt);
                Assert.Equal(row.Amt, read.Amt);
                Assert.Equal(row.Flag, read.Flag);
            });
        }

        /// <summary>
        /// <b>常规多行 VALUES</b>（L2，逐行走参数绑定）：10 行全部保真。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多行VALUES通道_保真(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeBulkTypeRow> rows = Rows();
                db.InsertInto<SmokeBulkTypeRow>().Values(rows).Execute();

                AssertAll(db, rows);
            });
        }

        /// <summary>
        /// <b>原生批量通道</b>（<c>ExecuteBulk</c>）：10 行全部保真，且与多行 VALUES <b>逐值相同</b>。
        /// <para>SQLite 无原生通道，按能力跳过。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 原生批量通道_保真(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                if (!(db.Dialect is IBulkInsertDialect))
                {
                    return;
                }

                List<SmokeBulkTypeRow> rows = Rows();
                db.InsertInto<SmokeBulkTypeRow>().Values(rows).ExecuteBulk(new BulkConfig());

                AssertAll(db, rows);
            });
        }

        private static void AssertAll(WaahDBLContext db, IList<SmokeBulkTypeRow> rows)
        {
            Assert.Equal(rows.Count, (int)db.From<SmokeBulkTypeRow>().Count());

            List<SmokeBulkTypeRow> read = db.From<SmokeBulkTypeRow>()
                .Select(x => x).ToList();

            Dictionary<int, SmokeBulkTypeRow> byId = read.ToDictionary(x => x.Id);
            for (int i = 0; i < rows.Count; i++)
            {
                SmokeBulkTypeRow expected = rows[i];
                SmokeBulkTypeRow actual = byId[expected.Id];

                Assert.Equal(expected.Dt, actual.Dt);
                Assert.Equal(expected.Amt, actual.Amt);
                Assert.Equal(expected.Flag, actual.Flag);
            }
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [dt] datetime2(3) NOT NULL, [amt] decimal(18,6) NOT NULL, [flag] bit NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `dt` datetime(3) NOT NULL, `amt` decimal(18,6) NOT NULL, `flag` tinyint(1) NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"dt\" TIMESTAMP(3) NOT NULL, \"amt\" NUMBER(18,6) NOT NULL, \"flag\" NUMBER(1) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"dt\" TEXT NOT NULL, \"amt\" NUMERIC NOT NULL, \"flag\" INTEGER NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"dt\" timestamp(3) NOT NULL, \"amt\" numeric(18,6) NOT NULL, \"flag\" boolean NOT NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; "
                            + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`");
                        break;

                    default:
                        db.Ado.ExecuteSql(engine == DbEngine.Sqlite
                            ? "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\""
                            : "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                        break;
                }
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定。
            }
        }
    }
}
