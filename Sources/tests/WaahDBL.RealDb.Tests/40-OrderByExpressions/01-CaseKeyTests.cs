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
    /// <b>ORDER BY 的条件表达式</b>用例载体：<c>waahdbltest.smoke_ord</c>。
    /// <para>
    /// 五条固定数据，刻意让「条件分组」与「主键序」不同向，这样一旦排序键没生效，
    /// 主键序列会立刻暴露（只断行数等于什么都没测）。
    /// </para>
    /// </summary>
    [Table("smoke_ord", Schema = RealDbTargets.TestSchema)]
    public class SmokeOrdRow
    {
        /// <summary>主键（同时作为稳定的 tie-breaker）。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>条件列：Paid / New / NULL 三种。</summary>
        [Column(Name = "status")]
        public string Status { get; set; }

        /// <summary>数值列。</summary>
        [Column(Name = "qty")]
        public int Qty { get; set; }
    }

    /// <summary>
    /// <b>SELECT 的 ORDER BY 与条件表达式（CASE WHEN / 三元）一起用</b>。
    /// <para>
    /// 目标契约：<c>ORDER BY</c> 的<b>键可以是任意标量表达式</b>，不必是裸列 ——
    /// 最常见的写法就是「按业务优先级排」（Paid 排前面），而 SQL 里这件事只能靠
    /// <c>CASE WHEN … THEN 0 ELSE 1 END</c> 表达。
    /// </para>
    /// <para>
    /// 本组同时钉住三条容易静默错的边界：
    /// ① 条件里出现 <b>NULL</b> 时（<c>NULL = 'Paid'</c> 是 UNKNOWN）必须落到 ELSE 分支；
    /// ② 条件键与 <c>.Desc()</c> / <c>NullPosition</c> 标记可以组合；
    /// ③ 条件键与分页（<c>Take</c>）组合时，先排序再截断。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class OrderByCaseKeyTests
    {
        private const string TableName = "smoke_ord";

        // ─────────────────────────── 用例 ───────────────────────────

        /// <summary>
        /// <b>CASE WHEN 搜索式</b>：Paid 组在前，其余（含 NULL）在后；组内按 id。
        /// <para>期望序列 <c>1,3,2,4,5</c> —— 注意 4 号的 status 是 NULL，它必须落到 ELSE 组。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_CASE_WHEN_按业务优先级排(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => x)
                    .OrderBy<SmokeOrdRow>(x => new object[]
                    {
                        Sql.CaseWhen(x.Status == "Paid", 0).Else(1).End(),
                        x.Id
                    })
                    .ToList();

                Assert.Equal("1,3,2,4,5", Ids(rows));
            });
        }

        /// <summary>
        /// <b>三元运算符</b>（<c>x.Qty &gt; 100 ? 0 : 1</c>）—— 与 CASE WHEN 同义，
        /// 是 C# 里最顺手的写法，必须同样可用。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_三元运算符(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => x)
                    .OrderBy<SmokeOrdRow>(x => new object[] { x.Qty > 100 ? 0 : 1, x.Id })
                    .ToList();

                Assert.Equal("1,4,5,2,3", Ids(rows));
            });
        }

        /// <summary>
        /// <b>CASE 简单式</b>（<c>Sql.Case(x.Status).When("Paid", 0).Else(1)</c>）——
        /// 与搜索式产物不同（<c>CASE col WHEN …</c>），必须同样可用。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_CASE简单式(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => x)
                    .OrderBy<SmokeOrdRow>(x => new object[]
                    {
                        Sql.Case(x.Status).When("Paid", 0).Else(1).End(),
                        x.Id
                    })
                    .ToList();

                Assert.Equal("1,3,2,4,5", Ids(rows));
            });
        }

        /// <summary>
        /// <b>条件键 + <c>.Desc()</c></b>：方向标记必须作用在整条 CASE 上（而不是 CASE 里某一列）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_带Desc标记(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => x)
                    .OrderBy<SmokeOrdRow>(x => new object[]
                    {
                        Sql.CaseWhen(x.Status == "Paid", 0).Else(1).End().Desc(),
                        x.Id
                    })
                    .ToList();

                Assert.Equal("2,4,5,1,3", Ids(rows));
            });
        }

        /// <summary>
        /// <b>条件键 + 分页</b>：先按 CASE 排序、再 <c>Take(2)</c> ⇒ 前两条必须是 Paid 组的 1、3。
        /// <para>这条防的是「条件键被塞进派生表 / 被分页逻辑丢掉」这类只错顺序的静默问题。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_与分页组合(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => x)
                    .OrderBy<SmokeOrdRow>(x => new object[]
                    {
                        Sql.CaseWhen(x.Status == "Paid", 0).Else(1).End(),
                        x.Id
                    })
                    .Take(2)
                    .ToList();

                Assert.Equal("1,3", Ids(rows));
            });
        }

        /// <summary>
        /// <b>投影链上按结果列写条件键</b>（<c>Select</c> 之后的 natural 写法）：
        /// <c>r.Status</c> 是结果列别名，而 CASE 把它包在里面。
        /// <para>
        /// 这是最关键的一条：SQL Server <b>不允许</b>在 ORDER BY 的表达式里用列别名
        /// （<c>ORDER BY CASE WHEN [Status] …</c> ⇒ 无效列名），Oracle / PG / MySQL 允许。
        /// 契约要求五家一致 ⇒ 渲染时必须把别名展开成投影里的真实列。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_投影链按结果列(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => new { x.Id, x.Status })
                    .OrderBy(r => new object[]
                    {
                        Sql.CaseWhen(r.Status == "Paid", 0).Else(1).End(),
                        r.Id
                    })
                    .ToList()
                    .Select(r => new SmokeOrdRow { Id = r.Id })
                    .ToList();

                Assert.Equal("1,3,2,4,5", Ids(rows));
            });
        }

        /// <summary>
        /// <b>排序列不在结果集里</b>（<c>Select</c> 只投 Id，但按 Status 条件排）：
        /// 非 DISTINCT 时五库都允许 ORDER BY 引用 FROM 里的列。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_排序列不在投影里(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<int> ids = db.From<SmokeOrdRow>()
                    .Select(x => new { x.Id })
                    .OrderBy<SmokeOrdRow>(x => new object[]
                    {
                        Sql.CaseWhen(x.Status == "Paid", 0).Else(1).End(),
                        x.Id
                    })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                Assert.Equal("1,3,2,4,5", string.Join(",", ids));
            });
        }

        /// <summary>
        /// <b>布尔键</b>（<c>r.Qty &gt; 100</c>）：五家里只有 PG / MySQL 能直接
        /// <c>ORDER BY &lt;谓词&gt;</c>，SQL Server 与 Oracle 没有布尔类型，SQLite 视作 0/1。
        /// <para>契约：本库把它规范成 <c>CASE WHEN … THEN 1 ELSE 0 END</c>，五家同义。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_布尔表达式(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => x)
                    .OrderBy<SmokeOrdRow>(x => new object[] { x.Qty > 100, x.Id })
                    .ToList();

                Assert.Equal("2,3,1,4,5", Ids(rows));
            });
        }

        /// <summary>
        /// <b>投影链 + 改名别名</b>（<c>Select(x =&gt; new { Kind = x.Status })</c> 后按 <c>r.Kind</c> 写条件键）。
        /// <para>
        /// 与上一条的区别在于<b>别名不再等于物理列名</b>：此时 SQL Server 也解析不出
        /// <c>[Kind]</c>（无效列名），PG 更是明确「输出列名必须独立成项，不能参与表达式」。
        /// ⇒ 别名出现在表达式里，五家都不可移植，必须展开成投影里的真实表达式。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_投影链改名别名(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<int> ids = db.From<SmokeOrdRow>()
                    .Select(x => new { Kind = x.Status, x.Id })
                    .OrderBy(r => new object[]
                    {
                        Sql.CaseWhen(r.Kind == "Paid", 0).Else(1).End(),
                        r.Id
                    })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                Assert.Equal("1,3,2,4,5", string.Join(",", ids));
            });
        }

        /// <summary>
        /// <b>DISTINCT + 条件键 = 构建期否决</b>。
        /// <para>
        /// 四家（SQL Server 错误 145 / Oracle ORA-01791 / PostgreSQL "must appear in select list" /
        /// MySQL 错误 3065）都要求 <c>SELECT DISTINCT</c> 的 <c>ORDER BY</c> 项出现在结果集里，
        /// 而 <c>CASE WHEN …</c> 表达式不是结果列 ⇒ 该 SQL 在四家都跑不起来。
        /// 按本库铁律：构建期否决并给出改法，而不是生成一条「四家报错、SQLite 侥幸能跑」的 SQL。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_Distinct之后_构建期否决(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<SmokeOrdRow>()
                        .Select(x => new { x.Status })
                        .Distinct()
                        .OrderBy(r => new object[]
                        {
                            Sql.CaseWhen(r.Status == "Paid", 0).Else(1).End()
                        })
                        .ToList();
                });
            }
        }

        /// <summary>
        /// <b>投影链上的布尔键</b>（<c>r.Qty &gt; 100</c>）：与源表列路径同一条规范化规则，
        /// 必须也变成 <c>CASE WHEN … THEN 1 ELSE 0 END</c>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_投影链布尔表达式(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<int> ids = db.From<SmokeOrdRow>()
                    .Select(x => new { x.Id, x.Qty })
                    .OrderBy(r => new object[] { r.Qty > 100, r.Id })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                Assert.Equal("2,3,1,4,5", string.Join(",", ids));
            });
        }

        /// <summary>
        /// <b>DISTINCT 的绕法</b>：把条件投影成一列，再按那个结果列排 —— 五家都能跑。
        /// <para>
        /// 这条与「DISTINCT + 条件键 = 构建期否决」是一对：否决的同时必须给出<b>真的能用</b>的出路，
        /// 否则用户只能去写原生 SQL。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 条件键_Distinct_投影成列后可行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<string> order = db.From<SmokeOrdRow>()
                    .Select(x => new
                    {
                        x.Status,
                        Rank = Sql.CaseWhen(x.Status == "Paid", 0).Else(1).End()
                    })
                    .Distinct()
                    .OrderBy(r => new object[] { r.Rank, r.Status })
                    .ToList()
                    .Select(r => r.Status ?? "∅")
                    .ToList();

                // 三个去重后的分组：Paid(0) / New(1) / NULL(1)，后两者按 Status 升序 ⇒ New 在 ∅ 前？
                // （各库对 NULL 的默认排位不同，故这里只断言「Paid 一定在最前」这一无争议的部分。）
                Assert.Equal("Paid", order[0]);
                Assert.Equal(3, order.Count);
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
                db.Ado.ExecuteSql(CreateDdl(engine));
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
        }

        private static string CreateDdl(DbEngine engine)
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

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("IF OBJECT_ID('waahdbltest." + TableName + "') IS NOT NULL"
                            + " DROP TABLE [waahdbltest].[" + TableName + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`");
                        break;

                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName
                            + "\"'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.Sqlite:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\"");
                        break;

                    default:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                        break;
                }
            }
            catch
            {
                // 表不存在 / 无权限：清理是尽力而为，真正的失败由用例本体报出。
            }
        }
    }
}
