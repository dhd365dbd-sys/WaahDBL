using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>窄整数列（<c>byte</c> / <c>sbyte</c> / <c>ushort</c>）在五家的往返</b>（P37）。
    /// <para>
    /// 载体是 <c>int</c>（三者全值域都装得下，且五家都支持）。
    /// 真库这一层的价值在**边界值**：255 / -128 / 65535 这些数一旦被某家截断，
    /// 只会差 1 或变成负数，金样（文本）看不出来。
    /// </para>
    /// </summary>
    public class NarrowIntegerColumnTests
    {
        private const string TableName = "smoke_narrow_int";

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class NarrowProbeRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "b")]
            public byte B { get; set; }

            [Column(Name = "sb")]
            public sbyte Sb { get; set; }

            [Column(Name = "us")]
            public ushort Us { get; set; }
        }

        private static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    // SQL Server 没有有符号 byte：sbyte 用 smallint 承载。
                    return "CREATE TABLE " + Rel(engine)
                        + " ([id] int NOT NULL PRIMARY KEY, [b] tinyint NOT NULL, [sb] smallint NOT NULL, [us] int NOT NULL)";
                case DbEngine.PostgreSql:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"b\" smallint NOT NULL, \"sb\" smallint NOT NULL, \"us\" integer NOT NULL)";
                case DbEngine.MySql:
                    return "CREATE TABLE " + Rel(engine)
                        + " (`id` int NOT NULL PRIMARY KEY, `b` TINYINT UNSIGNED NOT NULL,"
                        + " `sb` TINYINT NOT NULL, `us` SMALLINT UNSIGNED NOT NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"b\" NUMBER(3) NOT NULL,"
                        + " \"sb\" NUMBER(3) NOT NULL, \"us\" NUMBER(5) NOT NULL)";
                default:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"b\" INTEGER NOT NULL,"
                        + " \"sb\" INTEGER NOT NULL, \"us\" INTEGER NOT NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                if (engine == DbEngine.Oracle)
                {
                    db.Ado.ExecuteSql(
                        "BEGIN EXECUTE IMMEDIATE 'DROP TABLE " + Rel(engine) + "'; "
                        + "EXCEPTION WHEN OTHERS THEN NULL; END;");
                }
                else
                {
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + Rel(engine));
                }
            }
            catch
            {
                // 清理失败不顶原始异常。
            }
        }

        /// <summary>
        /// <b>上边界往返</b>：255 / 127 / 65535 写进去读回来一个不能差。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窄整数上边界_往返不丢(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<NarrowProbeRow>().Values(new NarrowProbeRow
                    {
                        Id = 1,
                        B = byte.MaxValue,
                        Sb = sbyte.MaxValue,
                        Us = ushort.MaxValue,
                    }).Execute();

                    NarrowProbeRow row = db.From<NarrowProbeRow>("n").Where(n => n.Id == 1).First();

                    Assert.Equal(byte.MaxValue, row.B);
                    Assert.Equal(sbyte.MaxValue, row.Sb);
                    Assert.Equal(ushort.MaxValue, row.Us);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>下边界往返</b>：0 / -128 / 0 —— 负值专抓「被当成无符号后回绕」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窄整数下边界_往返不丢(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<NarrowProbeRow>()
                        .Values(new List<NarrowProbeRow>
                        {
                            new NarrowProbeRow { Id = 2, B = 0, Sb = sbyte.MinValue, Us = 0 },
                        })
                        .Execute();

                    NarrowProbeRow row = db.From<NarrowProbeRow>("n").Where(n => n.Id == 2).First();

                    Assert.Equal((byte)0, row.B);
                    Assert.Equal(sbyte.MinValue, row.Sb);
                    Assert.Equal((ushort)0, row.Us);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }
    }
}
