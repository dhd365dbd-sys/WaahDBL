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
    /// Guid 往返用的表：<c>waahdbltest.smoke_guid</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_guid</c>）。
    /// <para>
    /// 列类型按方言取各自的「GUID 落法」：SQL Server <c>uniqueidentifier</c>、
    /// PG <c>uuid</c>、MySQL <c>char(36)</c>、Oracle <c>VARCHAR2(36)</c>、SQLite <c>TEXT</c>。
    /// 只有 SQL Server 有原生类型，其余四家都靠字符串（或 Oracle 的 RAW）承载 ——
    /// 差异正是这组用例要量的东西。
    /// </para>
    /// </summary>
    [Table("smoke_guid", Schema = RealDbTargets.TestSchema)]
    public class SmokeGuidRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测 Guid 列。</summary>
        [Column(Name = "g")]
        public Guid G { get; set; }

        /// <summary>打标用的文本（批量通道要能按行核对，靠它定位）。</summary>
        [Column(Name = "tag", Length = 40)]
        public string Tag { get; set; }
    }

    /// <summary>
    /// <b>Guid 的三条通道（先写用例、再决定改法 —— 本轮只取证）</b>。
    /// <para>
    /// 三条通道的参数绑定<b>实现完全不同</b>，因此必须分别验：
    /// </para>
    /// <list type="number">
    /// <item><b>单行 SQL 参数</b>：走渲染器的 <c>NormalizeValueAndDbType</c> —— Oracle 上
    /// <c>DbType.Guid</c> 会被改写成 <c>DbType.String</c> + <c>guid.ToString()</c>（因为
    /// <c>uniqueidentifier</c> 在真库里落成 <c>VARCHAR2(36)</c> 字符串）。</item>
    /// <item><b>谓词比较</b>：参数形态同上，但比的是<b>列</b>，能验证「写进去的形态」与「比较的形态」是否一致。</item>
    /// <item><b>原生批量通道</b>（<c>ExecuteBulk</c>）：Oracle 走数组绑定，类型由
    /// <c>OracleDialect.ResolveOracleDbType</c> 决定 —— 那里 <c>Guid</c> 映射成
    /// <c>OracleDbType.Raw</c>（16 字节），而列是 <c>VARCHAR2(36)</c>。
    /// <b>两条通道的类型约定必须一致，否则「单行能写、批量写坏」这种最难查的事就会发生。</b></item>
    /// </list>
    /// </summary>
    public class GuidRoundTripTests
    {
        private const string TableName = "smoke_guid";

        private static readonly Guid Fixed = new Guid("11111111-2222-3333-4444-555555555555");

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

        /// <summary><b>单行插入 + 读回</b>：写进去的 Guid 与读回来<b>逐位相同</b>（含连字符格式）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 单行插入读回(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeGuidRow>().Values(new List<SmokeGuidRow>
                {
                    new SmokeGuidRow { Id = 1, G = Fixed, Tag = "one" }
                }).Execute();

                Guid read = db.From<SmokeGuidRow>().Where(x => x.Id == 1).Select(x => x.G).Single();

                Assert.Equal(Fixed, read);
            });
        }

        /// <summary><b>谓词相等比较</b>：<c>Where(x =&gt; x.G == guid)</c> 必须命中自己写进去的那一行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词相等比较(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Guid other = Guid.NewGuid();
                db.InsertInto<SmokeGuidRow>().Values(new List<SmokeGuidRow>
                {
                    new SmokeGuidRow { Id = 1, G = Fixed, Tag = "one" },
                    new SmokeGuidRow { Id = 2, G = other, Tag = "two" }
                }).Execute();

                string tag = db.From<SmokeGuidRow>().Where(x => x.G == Fixed).Select(x => x.Tag).Single();

                Assert.Equal("one", tag);
            });
        }

        /// <summary><b>Guid.Empty 往返</b>（全零）：最容易被当成 NULL 或空串的一格。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 空Guid往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeGuidRow>().Values(new List<SmokeGuidRow>
                {
                    new SmokeGuidRow { Id = 1, G = Guid.Empty, Tag = "empty" }
                }).Execute();

                Guid read = db.From<SmokeGuidRow>().Where(x => x.Id == 1).Select(x => x.G).Single();

                Assert.Equal(Guid.Empty, read);
                Assert.Equal(1L, db.From<SmokeGuidRow>().Where(x => x.G == Guid.Empty).Count());
            });
        }

        /// <summary><b>Update 的 Where 用 Guid 定位</b>（写路径的另一半）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 用Guid条件更新(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeGuidRow>().Values(new List<SmokeGuidRow>
                {
                    new SmokeGuidRow { Id = 1, G = Fixed, Tag = "one" },
                    new SmokeGuidRow { Id = 2, G = Guid.NewGuid(), Tag = "two" }
                }).Execute();

                // 单语句形态：实体直传批量（.Values(…)) 与 .Where(…) 互斥（构建期否决）。
                int updated = db.Update<SmokeGuidRow>()
                    .Where(x => x.G == Fixed)
                    .Set(x => x.Tag, "updated")
                    .Execute();

                Assert.Equal(1, updated);
                Assert.Equal("updated", db.From<SmokeGuidRow>().Where(x => x.Id == 1).Select(x => x.Tag).Single());
            });
        }

        /// <summary>
        /// <b>原生批量通道</b>（<c>ExecuteBulk</c>，50 行）：写进去的每一个 Guid 都要能原样读回，
        /// 且能按 Guid 谓词精确命中。
        /// <para>
        /// <b>为什么要单列一条</b>：Oracle 的数组绑定把 <c>Guid</c> 当 <c>RAW</c>（16 字节）传，
        /// 而列是 <c>VARCHAR2(36)</c> —— 与单行 SQL 通道（渲染器把 Guid 改写成字符串）的约定不同。
        /// 若两条通道不一致，就会出现「少量插入正确、批量插入写坏」—— 这种缺陷只在数据量上来后爆发。
        /// </para>
        /// <para>SQLite 没有原生批量通道（未实现 <see cref="IBulkInsertDialect"/>），按能力跳过。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 原生批量通道_五十行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                if (!(db.Dialect is IBulkInsertDialect))
                {
                    return;   // 该方言无原生批量通道（SQLite），本用例无对象可测。
                }

                List<SmokeGuidRow> rows = new List<SmokeGuidRow>();
                for (int i = 0; i < 50; i++)
                {
                    rows.Add(new SmokeGuidRow { Id = i + 1, G = Guid.NewGuid(), Tag = "bulk" + i });
                }

                BulkResult result = db.InsertInto<SmokeGuidRow>()
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig());

                Assert.Equal(50, result.AffectedRows);
                Assert.Equal(50L, db.From<SmokeGuidRow>().Count());

                // 逐行核对：按 Guid 谓词命中，且读回值与原值逐位相同。
                for (int i = 0; i < rows.Count; i++)
                {
                    SmokeGuidRow expected = rows[i];
                    SmokeGuidRow actual = db.From<SmokeGuidRow>().Where(x => x.Id == expected.Id).Single();

                    Assert.Equal(expected.G, actual.G);

                    Assert.Equal(1L, db.From<SmokeGuidRow>().Where(x => x.G == expected.G).Count());
                }
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [g] uniqueidentifier NOT NULL, [tag] nvarchar(40) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `g` char(36) NOT NULL, `tag` varchar(40) NULL)";

                case DbEngine.Oracle:
                    // Oracle 无原生 GUID：与 OracleRenderer 的约定一致，落成 VARCHAR2(36) 字符串。
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"g\" VARCHAR2(36) NOT NULL, \"tag\" VARCHAR2(40) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"g\" TEXT NOT NULL, \"tag\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"g\" uuid NOT NULL, \"tag\" varchar(40) NULL)";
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
