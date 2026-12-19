using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ExactString
{
    /// <summary>精确字符串载体：<c>waahdbltest.smoke_exact</c>。</summary>
    [Table("smoke_exact", Schema = RealDbTargets.TestSchema)]
    public class SmokeExactRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>字符串列（大小写与尾随空格都参与比较）。</summary>
        [Column(Name = "s")]
        public string S { get; set; }
    }

    /// <summary>
    /// <b>精确字符串相等</b>（D190）：<c>Sql.Func.ExactEquals</c> 与 C# 的
    /// <c>string.Equals(a, b, StringComparison.Ordinal)</c> 等价 —— 区分大小写、区分尾随空格。
    /// <para>
    /// <b>为什么需要它</b>：普通的 <c>==</c> 走<b>列的 collation</b>，五库默认不同。
    /// 真库实测（2026-11-09，表里 1="abc"、2="abc "（尾随空格）、3="ABC"）：
    /// </para>
    /// <list type="bullet">
    /// <item>SQL Server：<c>S == "abc"</c> 命中 <b>3</b> 行（大小写不敏感 + 忽略尾随空格）；</item>
    /// <item>MySQL：<c>2</c> 行（大小写不敏感）；</item>
    /// <item>PostgreSQL / Oracle / SQLite：<c>1</c> 行（逐字节）。</item>
    /// </list>
    /// <para>
    /// 本组用例锁两件事：<b>ExactEquals 在五库都只命中 1 行</b>（可移植的精确比较），
    /// 以及<b>普通 == 的差异仍然存在</b>（不被悄悄改掉 —— 那是数据库的既有语义）。
    /// </para>
    /// </summary>
    public class ExactStringEqualsTests
    {
        private const string TableName = "smoke_exact";

        /// <summary>精确相等：五库都应只命中 <c>"abc"</c> 一行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 精确相等_五库均只命中一行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<int> ids = db.From<SmokeExactRow>()
                    .Where(x => Sql.Func.ExactEquals(x.S, "abc"))
                    .Select(x => x.Id)
                    .ToList();

                Assert.True(ids.Count == 1 && ids[0] == 1,
                    RealDbTargets.DisplayName(engine) + "：ExactEquals(s, \"abc\") 应只命中 id=1，实际 ["
                    + string.Join(",", ids) + "]。");
            });
        }

        /// <summary>
        /// <b>对照</b>：普通 <c>==</c> 的命中数仍随方言变（SS 3 / MySQL 2 / 其余 1）——
        /// 这是列的 collation 语义，本库不改；需要精确比较时用 <c>ExactEquals</c>。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 普通相等_命中数随方言不同(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeExactRow>().Where(x => x.S == "abc").Count();

                long expected;
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        expected = 3;
                        break;
                    case DbEngine.MySql:
                        expected = 2;
                        break;
                    default:
                        expected = 1;
                        break;
                }

                Assert.True(hits == expected,
                    RealDbTargets.DisplayName(engine) + "：普通 == 的命中数期望 " + expected + "（该方言的 collation 语义），实际 "
                    + hits + "。若这里变了，说明列的 collation 或本库的渲染发生了变化 —— "
                    + "需要精确比较请用 Sql.Func.ExactEquals。");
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
                    db.InsertInto<SmokeExactRow>().Values(new List<SmokeExactRow>
                    {
                        new SmokeExactRow { Id = 1, S = "abc" },
                        new SmokeExactRow { Id = 2, S = "abc " },
                        new SmokeExactRow { Id = 3, S = "ABC" }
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
                        + " ([id] int NOT NULL PRIMARY KEY, [s] nvarchar(20) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `s` varchar(20) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"s\" VARCHAR2(20) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"s\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"s\" varchar(20) NULL)";
            }
        }
    }
}
