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
    /// <b>Guid 主键的批量 Update</b>（staging 表路径）用的表 —— 与 <c>smoke_guid</c> 分开：
    /// 批量 Update 靠<b>主键</b>匹配，所以主键本身必须是 Guid。
    /// </summary>
    [Table("smoke_guidpk", Schema = RealDbTargets.TestSchema)]
    public class SmokeGuidPkRow
    {
        /// <summary>Guid 主键（批量 Update 的匹配键）。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public Guid Id { get; set; }

        /// <summary>被更新的文本列。</summary>
        [Column(Name = "tag", Length = 40)]
        public string Tag { get; set; }
    }

    /// <summary>
    /// <b>staging（临时表）通道里的 Guid</b>：批量 Update / Delete 走「建临时表 + 灌键 + JOIN 目标表」。
    /// <para>
    /// 这条路径与「单行 SQL 参数」「原生批量插入」都不相同：临时表的列类型由
    /// <c>OracleDialect.RenderColumnType</c> 决定（Guid → <c>VARCHAR2(36)</c>），而灌进去的值由
    /// <c>ResolveOracleDbType</c> 决定（Guid → <c>RAW</c>）。<b>类型约定必须与列一致</b>，
    /// 否则 JOIN 永远不命中 —— 表现是「批量更新成功返回 0 行」，不报错。
    /// </para>
    /// </summary>
    public class GuidStagingChannelTests
    {
        private const string TableName = "smoke_guidpk";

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

        /// <summary>
        /// <b>按 Guid 主键批量 Update（走 staging）</b>：3 行里改 2 行，必须精确命中 2 行且值落位。
        /// <para>
        /// 期望：返回 2、库中那 2 行的 Tag 变了、第 3 行不变。
        /// 若 staging 里写进去的键形态与列不同（例如 RAW 落成 32 位十六进制文本），
        /// JOIN 一条也匹配不上 —— 返回 0 且不报错。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 按Guid主键批量更新(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Guid a = Guid.NewGuid();
                Guid b = Guid.NewGuid();
                Guid c = Guid.NewGuid();

                db.InsertInto<SmokeGuidPkRow>().Values(new List<SmokeGuidPkRow>
                {
                    new SmokeGuidPkRow { Id = a, Tag = "a" },
                    new SmokeGuidPkRow { Id = b, Tag = "b" },
                    new SmokeGuidPkRow { Id = c, Tag = "c" }
                }).Execute();

                int updated = db.Update<SmokeGuidPkRow>()
                    .Set(x => x.Tag)
                    .BulkThreshold(1)          // 2 行 ≥ 阈值 ⇒ 走 L3（staging）；无 L3 的方言回退 L2。
                    .Values(new List<SmokeGuidPkRow>
                    {
                        new SmokeGuidPkRow { Id = a, Tag = "A" },
                        new SmokeGuidPkRow { Id = b, Tag = "B" }
                    })
                    .Execute();

                Assert.Equal(2, updated);
                Assert.Equal("A", db.From<SmokeGuidPkRow>().Where(x => x.Id == a).Select(x => x.Tag).Single());
                Assert.Equal("B", db.From<SmokeGuidPkRow>().Where(x => x.Id == b).Select(x => x.Tag).Single());
                Assert.Equal("c", db.From<SmokeGuidPkRow>().Where(x => x.Id == c).Select(x => x.Tag).Single());
            });
        }

        /// <summary><b>按 Guid 主键批量 Delete（走 staging）</b>：删 2 行、留 1 行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 按Guid主键批量删除(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Guid a = Guid.NewGuid();
                Guid b = Guid.NewGuid();
                Guid c = Guid.NewGuid();

                db.InsertInto<SmokeGuidPkRow>().Values(new List<SmokeGuidPkRow>
                {
                    new SmokeGuidPkRow { Id = a, Tag = "a" },
                    new SmokeGuidPkRow { Id = b, Tag = "b" },
                    new SmokeGuidPkRow { Id = c, Tag = "c" }
                }).Execute();

                int deleted = db.Delete<SmokeGuidPkRow>()
                    .BulkThreshold(1)
                    .Values(new List<SmokeGuidPkRow>
                    {
                        new SmokeGuidPkRow { Id = a },
                        new SmokeGuidPkRow { Id = b }
                    })
                    .Execute();

                Assert.Equal(2, deleted);
                Assert.Equal(1L, db.From<SmokeGuidPkRow>().Count());
                Assert.Equal("c", db.From<SmokeGuidPkRow>().Single().Tag);
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] uniqueidentifier NOT NULL PRIMARY KEY, [tag] nvarchar(40) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` char(36) NOT NULL PRIMARY KEY, `tag` varchar(40) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" VARCHAR2(36) NOT NULL PRIMARY KEY, \"tag\" VARCHAR2(40) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" TEXT NOT NULL PRIMARY KEY, \"tag\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" uuid NOT NULL PRIMARY KEY, \"tag\" varchar(40) NULL)";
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
