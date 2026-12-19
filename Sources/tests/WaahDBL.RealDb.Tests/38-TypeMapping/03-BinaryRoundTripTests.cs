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
    /// byte[] 往返用的表：<c>waahdbltest.smoke_bin</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_bin</c>）。
    /// <para>
    /// 列类型按方言取「不设上限的二进制」：SQL Server <c>varbinary(max)</c>、PG <c>bytea</c>、
    /// MySQL <c>longblob</c>、Oracle <c>BLOB</c>、SQLite <c>BLOB</c>。
    /// </para>
    /// </summary>
    [Table("smoke_bin", Schema = RealDbTargets.TestSchema)]
    public class SmokeBinRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测二进制列。</summary>
        [Column(Name = "payload")]
        public byte[] Payload { get; set; }
    }

    /// <summary>
    /// <b>byte[] 的三条通道与「大对象」边界（先写用例、再决定改法 —— 本轮只取证）</b>。
    /// <para>
    /// 二进制是最容易出现「小值能跑、大值报错」的类型：
    /// </para>
    /// <list type="bullet">
    /// <item>Oracle 的 <c>RAW</c> 上限 <b>2000 字节</b>，超过必须走 <c>BLOB</c>；
    /// ODP.NET 在 <c>DbType.Binary</c> + 大值时如何选类型决定了「100 KB 能不能写」；</item>
    /// <item>Oracle 的 <c>BLOB</c> <b>不能用 <c>=</c> 比较</b>（<c>ORA-00932: 应为 - 却获得 BLOB</c>），
    /// 而本库的 <c>Where(x =&gt; x.Payload == bytes)</c> 会渲染成 <c>= :p</c> —— 这条要量出来；</item>
    /// <item>原生批量通道（<c>ExecuteBulk</c>）的数组绑定与单行参数绑定是两套代码。</item>
    /// </list>
    /// </summary>
    public class BinaryRoundTripTests
    {
        private const string TableName = "smoke_bin";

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

        private static byte[] Bytes(int length, byte seed)
        {
            byte[] buffer = new byte[length];
            for (int i = 0; i < length; i++)
            {
                buffer[i] = (byte)((i + seed) % 256);
            }

            return buffer;
        }

        /// <summary><b>16 字节往返</b>（等价于一个 MD5/GUID 的体积，五家都该稳过）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 小二进制_十六字节往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                byte[] value = Bytes(16, 7);
                db.InsertInto<SmokeBinRow>().Values(new List<SmokeBinRow>
                {
                    new SmokeBinRow { Id = 1, Payload = value }
                }).Execute();

                byte[] read = db.From<SmokeBinRow>().Where(x => x.Id == 1).Select(x => x.Payload).Single();

                Assert.Equal(value, read);
            });
        }

        /// <summary>
        /// <b>2000 字节</b>：Oracle <c>RAW</c> 的上限正好是 2000 —— 这一格是「刚好还能用 RAW」的边界。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 中二进制_两千字节往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                byte[] value = Bytes(2000, 11);
                db.InsertInto<SmokeBinRow>().Values(new List<SmokeBinRow>
                {
                    new SmokeBinRow { Id = 1, Payload = value }
                }).Execute();

                byte[] read = db.From<SmokeBinRow>().Where(x => x.Id == 1).Select(x => x.Payload).Single();

                Assert.Equal(value, read);
            });
        }

        /// <summary>
        /// <b>100 KB</b>：超过 Oracle <c>RAW</c> 上限 50 倍，必须走 <c>BLOB</c> 通道。
        /// <para>读回必须<b>逐字节相同</b>（顺带验证大对象的读取路径不是「读前 N 字节」）。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 大二进制_一百KB往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                byte[] value = Bytes(100 * 1024, 23);
                db.InsertInto<SmokeBinRow>().Values(new List<SmokeBinRow>
                {
                    new SmokeBinRow { Id = 1, Payload = value }
                }).Execute();

                byte[] read = db.From<SmokeBinRow>().Where(x => x.Id == 1).Select(x => x.Payload).Single();

                Assert.Equal(value.Length, read.Length);
                Assert.Equal(value, read);
            });
        }

        /// <summary>
        /// <b>二进制相等谓词</b>：<c>Where(x =&gt; x.Payload == bytes)</c>。
        /// <para>
        /// 四家命中 1 行；<b>Oracle 在构建期被否决</b>（D178）—— 实测它的 <c>BLOB</c> 会让
        /// <c>"payload" = :p0</c> 直接 <c>ORA-00932: 应为 -, 但却获得 BLOB</c>，
        /// 故本库改成不发 SQL、直接抛 <see cref="WaahDBL.NotSupportedException"/> 并给出绕法。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 二进制相等谓词(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                byte[] hit = Bytes(16, 3);
                byte[] miss = Bytes(16, 9);

                db.InsertInto<SmokeBinRow>().Values(new List<SmokeBinRow>
                {
                    new SmokeBinRow { Id = 1, Payload = hit },
                    new SmokeBinRow { Id = 2, Payload = miss }
                }).Execute();

                if (!db.Dialect.Capabilities.SupportsBinaryEquality)
                {
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<SmokeBinRow>().Where(x => x.Payload == hit).ToList();
                    });

                    Assert.Contains("BLOB", ex.Message);
                    return;
                }

                int[] ids = db.From<SmokeBinRow>().Where(x => x.Payload == hit)
                    .Select(x => x.Id).ToList().ToArray();

                Assert.Equal(new[] { 1 }, ids);
            });
        }

        /// <summary>
        /// <b>二进制判空</b>：<c>Payload == null</c> 走 <c>IS NULL</c>，<b>不受门禁影响</b>（五家都可用）。
        /// <para>这条守的是「门禁别开太大」—— 判空是合法且常用的写法。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 二进制判空可用(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeBinRow>().Values(new List<SmokeBinRow>
                {
                    new SmokeBinRow { Id = 1, Payload = Bytes(8, 1) }
                }).Execute();

                // 列是 NOT NULL，所以「等于 null」必为 0 行；要证的是「不抛、SQL 能跑」。
                Assert.Equal(0L, db.From<SmokeBinRow>().Where(x => x.Payload == null).Count());
                Assert.Equal(1L, db.From<SmokeBinRow>().Where(x => x.Payload != null).Count());
            });
        }

        /// <summary>
        /// <b>原生批量通道</b>（<c>ExecuteBulk</c>，20 行 × 2 KB）：每行的字节都要原样落库。
        /// <para>SQLite 无原生批量通道，按能力跳过。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 原生批量通道_二十行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                if (!(db.Dialect is IBulkInsertDialect))
                {
                    return;
                }

                List<SmokeBinRow> rows = new List<SmokeBinRow>();
                for (int i = 0; i < 20; i++)
                {
                    rows.Add(new SmokeBinRow { Id = i + 1, Payload = Bytes(2048, (byte)i) });
                }

                BulkResult result = db.InsertInto<SmokeBinRow>()
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig());

                Assert.Equal(20, result.AffectedRows);

                for (int i = 0; i < rows.Count; i++)
                {
                    byte[] read = db.From<SmokeBinRow>().Where(x => x.Id == rows[i].Id)
                        .Select(x => x.Payload).Single();

                    Assert.Equal(rows[i].Payload, read);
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
                        + " ([id] int NOT NULL PRIMARY KEY, [payload] varbinary(max) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `payload` longblob NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"payload\" BLOB NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"payload\" BLOB NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"payload\" bytea NOT NULL)";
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
