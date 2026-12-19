using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.NumericTypes
{
    /// <summary>
    /// <b>无符号整数</b>用例载体：<c>waahdbltest.smoke_uint</c>。
    /// <para>
    /// 载体列一律是<b>能装下 0–4294967295 的有符号大整数</b>：SS/PG/MySQL <c>bigint</c>、
    /// Oracle <c>NUMBER(19)</c>、SQLite <c>INTEGER</c>。
    /// </para>
    /// </summary>
    [Table("smoke_uint", Schema = RealDbTargets.TestSchema)]
    public class SmokeUIntRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>无符号整数列（最大值 4294967295，超出 <c>int</c> 的范围）。</summary>
        [Column(Name = "u")]
        public uint U { get; set; }

        /// <summary>可空无符号整数列。</summary>
        [Column(Name = "un")]
        public uint? Un { get; set; }
    }

    /// <summary>
    /// <b><c>uint</c> 的跨五方言契约</b>（先写用例、再决定改法）。
    /// <para>
    /// 契约：<c>uint</c> 以 <b>long 载体</b> 存取（写：<c>(long)value</c> + <c>DbType.Int64</c>；
    /// 读：<c>long</c>/<c>decimal</c> → <c>uint</c>，<b>越界抛</b>）。
    /// 不用 <c>DbType.UInt32</c>：真库实测 SS「没有从 DbType UInt32 到已知 SqlDbType 的映射」、
    /// PG「DbType.UInt32 isn't supported」、Oracle 直接 <c>ArgumentException</c> —— 三家都拒，
    /// 而 <c>uint</c> 的值域（0–4294967295）用 <c>long</c> 装得下且无损。
    /// </para>
    /// </summary>
    public class UIntContractTests
    {
        private const string TableName = "smoke_uint";

        /// <summary><b>边界往返</b>：0 / 1 / <c>uint.MaxValue</c>（4294967295）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 无符号整数_边界往返(DbEngine engine)
        {
            RoundTrip(engine, 0u);
            RoundTrip(engine, 1u);
            RoundTrip(engine, uint.MaxValue);
        }

        /// <summary><b>谓词与排序</b>：<c>u &gt; 100u</c> 与按 <c>u</c> 排序 —— 都由数据库完成。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 无符号整数_谓词与排序(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeUIntRow>().Values(new List<SmokeUIntRow>
                {
                    new SmokeUIntRow { Id = 1, U = 300u },
                    new SmokeUIntRow { Id = 2, U = 50u },
                    new SmokeUIntRow { Id = 3, U = uint.MaxValue }
                }).Execute();

                List<int> ids = db.From<SmokeUIntRow>()
                    .Where(x => x.U > 100u)
                    .Select(x => x)
                    .OrderBy<SmokeUIntRow>(x => new object[] { x.U.Desc() })
                    .ToList()
                    .Select(x => x.Id)
                    .ToList();

                // uint.MaxValue > 300 > 100；50 被过滤掉。
                Assert.Equal("3,1", string.Join(",", ids));
            });
        }

        /// <summary>
        /// <b>可空往返</b>：先插一条 NULL、再插一条有值 —— 这个顺序专门踩 Oracle 多行插入
        /// （<c>SELECT :p FROM dual UNION ALL SELECT :q FROM dual</c>）的「无类型 NULL 凑不成同列」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 无符号整数_可空往返(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeUIntRow>().Values(new List<SmokeUIntRow>
                {
                    new SmokeUIntRow { Id = 1, U = 1u, Un = null },
                    new SmokeUIntRow { Id = 2, U = 2u, Un = uint.MaxValue }
                }).Execute();

                List<SmokeUIntRow> rows = db.From<SmokeUIntRow>()
                    .Select(x => x)
                    .OrderBy<SmokeUIntRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Null(rows[0].Un);
                Assert.Equal(uint.MaxValue, rows[1].Un);
                Assert.Equal(1L, db.From<SmokeUIntRow>().Where(x => x.Un == null).Count());
            });
        }

        /// <summary>
        /// <b>三条通道逐值相同</b>：单行 / 多行 VALUES / 原生批量（<c>ExecuteBulk</c>）。
        /// <para>
        /// 这条是类型映射的固定检查项 —— D178 就在批量通道上抓到过「Guid 写坏、毫秒丢失」：
        /// 批量通道走另一套类型映射（Oracle 数组绑定 / PG COPY / SS 与 MySQL 的 DataTable），
        /// 与渲染层分叉时<b>不报错、只是值不对</b>（MySQL 的 bulk 还会「复制 5 行、插入 0 行」）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 无符号整数_批量通道保真(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                List<SmokeUIntRow> rows = new List<SmokeUIntRow>();
                for (int i = 0; i < 6; i++)
                {
                    rows.Add(new SmokeUIntRow
                    {
                        Id = i + 1,
                        U = i == 0 ? 0u : (uint)(i * 1234567),
                        Un = i % 2 == 0 ? (uint?)null : uint.MaxValue - (uint)i
                    });
                }

                if (db.Dialect is IBulkInsertDialect)
                {
                    db.InsertInto<SmokeUIntRow>().Values(rows).ExecuteBulk(new BulkConfig());
                }
                else
                {
                    db.InsertInto<SmokeUIntRow>().Values(rows).Execute();
                }

                List<SmokeUIntRow> read = db.From<SmokeUIntRow>()
                    .Select(x => x)
                    .OrderBy<SmokeUIntRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(rows.Count, read.Count);
                for (int i = 0; i < rows.Count; i++)
                {
                    Assert.Equal(rows[i].U, read[i].U);
                    Assert.Equal(rows[i].Un, read[i].Un);
                }
            });
        }

        /// <summary>
        /// <b>读回越界必须抛</b>：列里存了 <c>4294967296</c>（&gt; <c>uint.MaxValue</c>）时，
        /// 映射到 <c>uint</c> 属性<b>不能静默截断</b>（<c>unchecked</c> 转换会得 0）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 无符号整数_读回越界抛(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.Ado.ExecuteSql("INSERT INTO " + Table(engine) + " (" + Q(engine, "id") + ", "
                    + Q(engine, "u") + ") VALUES (1, 4294967296)");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<SmokeUIntRow>().Where(x => x.Id == 1).Select(x => x).ToList();
                });

                Assert.Contains("uint", ex.Message);
                Assert.Contains("4294967296", ex.Message);
            });
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static void RoundTrip(DbEngine engine, uint value)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeUIntRow>().Values(new List<SmokeUIntRow>
                {
                    new SmokeUIntRow { Id = 1, U = value }
                }).Execute();

                uint read = db.From<SmokeUIntRow>().Where(x => x.Id == 1).Select(x => x.U).Single();

                Assert.Equal(value, read);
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
                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            // 载体必须是「能装下 0–4294967295 的有符号大整数」：bigint / NUMBER(19) / INTEGER。
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [u] bigint NOT NULL, [un] bigint NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `u` bigint NOT NULL, `un` bigint NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"u\" NUMBER(19) NOT NULL, \"un\" NUMBER(19) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"u\" INTEGER NOT NULL, \"un\" INTEGER NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"u\" bigint NOT NULL, \"un\" bigint NULL)";
            }
        }

        private static string Table(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer: return "[waahdbltest].[" + TableName + "]";
                case DbEngine.MySql: return "`waahdbltest`.`" + TableName + "`";
                case DbEngine.Oracle:
                case DbEngine.Sqlite: return "\"waahdbltest_" + TableName + "\"";
                default: return "\"waahdbltest\".\"" + TableName + "\"";
            }
        }

        private static string Q(DbEngine engine, string name)
        {
            if (engine == DbEngine.SqlServer) return "[" + name + "]";
            if (engine == DbEngine.MySql) return "`" + name + "`";
            return "\"" + name + "\"";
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
                // 尽力清理；失败由用例本体报出。
            }
        }
    }
}
