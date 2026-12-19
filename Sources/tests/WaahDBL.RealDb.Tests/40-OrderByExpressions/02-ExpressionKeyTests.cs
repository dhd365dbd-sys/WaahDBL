using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.OrderByExpressions
{
    /// <summary>
    /// <b>ORDER BY 排序列的第二张表</b>：<c>waahdbltest.smoke_ord2</c>（多表排序键用例需要 join）。
    /// </summary>
    [Table("smoke_ord2", Schema = RealDbTargets.TestSchema)]
    public class SmokeOrd2Row
    {
        /// <summary>与 <see cref="SmokeOrdRow"/> 同值的主键（一对一 join）。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>用于条件排序的标签列。</summary>
        [Column(Name = "label")]
        public string Label { get; set; }
    }

    /// <summary>
    /// <b>排序键的表达式族</b>（D181）：函数 / 算术 / 聚合 / 复合查询 / 多表别名。
    /// <para>
    /// 与 <see cref="OrderByCaseKeyTests"/> 互补：那组钉「CASE 条件键」的语义（含 NULL 落 ELSE），
    /// 本组钉的是<b>键可以是任意标量表达式</b>这条本身 —— 只要语法能过、语义能算，
    /// 就不该因为「键不是裸列」而被拒绝或被渲染坏。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class OrderByExpressionKeyTests
    {
        private const string TableName = "smoke_ord";
        private const string Table2Name = "smoke_ord2";

        /// <summary>
        /// <b>函数 + 算术键</b>：<c>ABS(qty - 300)</c> 的距离排序 —— 300 的两条（1、5）在前。
        /// <para>这一类键在旧实现里已经能翻，本用例防止 D181 的改动把它弄坏（回归位）。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表达式键_函数与算术(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => x)
                    .OrderBy<SmokeOrdRow>(x => new object[]
                    {
                        Sql.Func.Abs(x.Qty - 300),
                        x.Id
                    })
                    .ToList();

                Assert.Equal("1,5,4,2,3", Ids(rows));
            });
        }

        /// <summary>
        /// <b>聚合键 + 条件</b>：<c>GROUP BY status</c> 后按 <c>CASE WHEN SUM(qty) &gt;= 400 …</c> 排序。
        /// <para>
        /// 这条最容易出「投影列展开」的连带问题：展开后的键是 <c>SUM(qty)</c> 这类聚合表达式，
        /// 而 SQL 的 GROUP BY 查询允许 ORDER BY 直接用聚合（不要求在投影里）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表达式键_分组后按聚合条件(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<string> order = db.From<SmokeOrdRow>()
                    .GroupBy(x => new object[] { x.Status })
                    .Select(x => new { x.Status, Total = Sql.Sum(x.Qty) })
                    .OrderBy(r => new object[]
                    {
                        Sql.CaseWhen(r.Total >= 400, 0).Else(1).End(),
                        r.Status
                    })
                    .ToList()
                    .Select(r => r.Status ?? "∅")
                    .ToList();

                // Paid 400 / New 400 落 0 组（按 Status 升序：New 在前），NULL 组 200 落 1 组。
                Assert.Equal("New|Paid|∅", string.Join("|", order));
            });
        }

        /// <summary>
        /// <b>复合查询（UNION）后按条件键排序 = 构建期否决</b>。
        /// <para>
        /// compound 的 <c>ORDER BY</c> 只能引用<b>结果列本身</b>：真库实测四家拒绝
        /// （SQL Server「ORDER BY items must appear in the select list…」、Oracle <c>ORA-01785</c>、
        /// PostgreSQL <c>0A000</c>、SQLite「does not match any column in the result set」），
        /// 只有 MySQL 放行 ⇒ 若放行就是「只有 MySQL 能跑」的静默差异，故构建期否决。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表达式键_复合查询之后_构建期否决(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<SmokeOrdRow>().Where(x => x.Id <= 3)
                        .Select(x => new { x.Id, x.Status })
                        .Union(db.From<SmokeOrdRow>().Where(x => x.Id >= 4)
                            .Select(x => new { x.Id, x.Status }))
                        .OrderBy(r => new object[]
                        {
                            Sql.CaseWhen(r.Status == "Paid", 0).Else(1).End(),
                            r.Id
                        })
                        .ToList();
                });

                Assert.Contains("结果列", ex.Message);
            }
        }

        /// <summary>
        /// <b>绕法可行</b>：把条件<b>投影成一列</b>（两侧同名），再按该结果列排序 ——
        /// 这是被否决后唯一能表达「按业务优先级排」的写法，必须真的能跑。
        /// <para>
        /// 顺带钉住另一件事：<c>CASE</c> 出现在 <b>SELECT 列表</b>里是合法的（限制只在 ORDER BY 侧）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表达式键_复合查询_投影成列后可行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<int> ids = db.From<SmokeOrdRow>().Where(x => x.Id <= 3)
                    .Select(x => new
                    {
                        x.Id,
                        Rank = Sql.CaseWhen(x.Status == "Paid", 0).Else(1).End()
                    })
                    .Union(db.From<SmokeOrdRow>().Where(x => x.Id >= 4)
                        .Select(x => new
                        {
                            x.Id,
                            Rank = Sql.CaseWhen(x.Status == "Paid", 0).Else(1).End()
                        }))
                    .OrderBy(r => new object[] { r.Rank, r.Id })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                Assert.Equal("1,3,2,4,5", string.Join(",", ids));
            });
        }

        /// <summary>
        /// <b>多表投影后的条件键</b>：两张表 join 后按 <c>r.Label</c> 写 CASE。
        /// <para>
        /// 关键点：展开出来的表达式带<b>表别名</b>（<c>"b"."label"</c>）。如果展开时把别名丢掉，
        /// 两表同名列就会变成「列名不明确」（SQL Server 报 ambiguous column）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表达式键_多表投影(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<int> ids = db.From<SmokeOrdRow, SmokeOrd2Row>("a", "b")
                    .InnerJoin<SmokeOrdRow, SmokeOrd2Row>((a, b) => a.Id == b.Id)
                    .Select((a, b) => new { a.Id, b.Label })
                    .OrderBy(r => new object[]
                    {
                        Sql.CaseWhen(r.Label == "high", 0).Else(1).End(),
                        r.Id
                    })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                // label: 1=high, 2=low, 3=high, 4=low, 5=high ⇒ high 组 1,3,5 在前。
                Assert.Equal("1,3,5,2,4", string.Join(",", ids));
            });
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static string Ids(IList<SmokeOrdRow> rows)
        {
            return string.Join(",", rows.Select(x => x.Id));
        }

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateOrdDdl(engine));
                db.Ado.ExecuteSql(CreateDdl(engine, Table2Name, "label"));
                Seed(db);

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

        private static void Seed(WaahDBLContext db)
        {
            db.InsertInto<SmokeOrdRow>().Values(new List<SmokeOrdRow>
            {
                new SmokeOrdRow { Id = 1, Status = "Paid", Qty = 300 },
                new SmokeOrdRow { Id = 2, Status = "New", Qty = 100 },
                new SmokeOrdRow { Id = 3, Status = "Paid", Qty = 100 },
                new SmokeOrdRow { Id = 4, Status = null, Qty = 200 },
                new SmokeOrdRow { Id = 5, Status = "New", Qty = 300 }
            }).Execute();

            db.InsertInto<SmokeOrd2Row>().Values(new List<SmokeOrd2Row>
            {
                new SmokeOrd2Row { Id = 1, Label = "high" },
                new SmokeOrd2Row { Id = 2, Label = "low" },
                new SmokeOrd2Row { Id = 3, Label = "high" },
                new SmokeOrd2Row { Id = 4, Label = "low" },
                new SmokeOrd2Row { Id = 5, Label = "high" }
            }).Execute();
        }

        /// <summary><c>smoke_ord</c>：与 <c>OrderByCaseKeyTests</c> 同一张表（id / status / qty）。</summary>
        private static string CreateOrdDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [status] varchar(20) NULL, [qty] int NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `status` varchar(20) NULL, `qty` int NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"status\" VARCHAR2(20) NULL, \"qty\" NUMBER(10) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"status\" TEXT NULL, \"qty\" INTEGER NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"status\" varchar(20) NULL, \"qty\" int NOT NULL)";
            }
        }

        /// <summary>第二张表：id + 一个字符串列（用于多表排序键）。</summary>
        private static string CreateDdl(DbEngine engine, string table, string textColumn)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + table + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [" + textColumn + "] varchar(20) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + table + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `" + textColumn + "` varchar(20) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + table + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"" + textColumn + "\" VARCHAR2(20) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + table + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"" + textColumn + "\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + table + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"" + textColumn + "\" varchar(20) NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            DropOne(engine, db, TableName);
            DropOne(engine, db, Table2Name);
        }

        private static void DropOne(DbEngine engine, WaahDBLContext db, string table)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("IF OBJECT_ID('waahdbltest." + table + "') IS NOT NULL"
                            + " DROP TABLE [waahdbltest].[" + table + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + table + "`");
                        break;

                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + table
                            + "\"'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.Sqlite:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest_" + table + "\"");
                        break;

                    default:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest\".\"" + table + "\"");
                        break;
                }
            }
            catch
            {
                // 尽力清理；失败由用例本体报出。
            }
        }
    }
}
