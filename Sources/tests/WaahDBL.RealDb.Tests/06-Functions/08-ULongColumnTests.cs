using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b><c>ulong</c> 列在五家的往返</b>（P37）。
    /// <para>
    /// 载体是 <c>decimal(20,0)</c>（见 <c>TypeRegistry</c>）：<c>ulong.MaxValue</c> 是
    /// 18446744073709551615（20 位），<b>装不进 long</b>，而 <c>DbType.UInt64</c> 五家都不支持。
    /// </para>
    /// <para>
    /// <b>SQLite 的列必须是 TEXT</b>：它的 NUMERIC 亲和性会把「20 位整数文本」转成 REAL，
    /// 于是 18446744073709551615 变成 1.8446744073709552e19 —— <b>静默丢精度</b>。
    /// TEXH/BLOB 亲和性才保得住原文。
    /// </para>
    /// </summary>
    public class ULongColumnTests
    {
        private const string TableName = "smoke_ulong";

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class ULongProbeRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "big")]
            public ulong Big { get; set; }

            [Column(Name = "opt_big")]
            public ulong? OptBig { get; set; }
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
                    return "CREATE TABLE " + Rel(engine)
                        + " ([id] int NOT NULL PRIMARY KEY, [big] decimal(20,0) NOT NULL, [opt_big] decimal(20,0) NULL)";
                case DbEngine.PostgreSql:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"big\" numeric(20,0) NOT NULL, \"opt_big\" numeric(20,0) NULL)";
                case DbEngine.MySql:
                    // 唯一有原生无符号 64 位的一家 —— 正好证明载体 decimal 也塞得进去。
                    return "CREATE TABLE " + Rel(engine)
                        + " (`id` int NOT NULL PRIMARY KEY, `big` BIGINT UNSIGNED NOT NULL, `opt_big` BIGINT UNSIGNED NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"big\" NUMBER(20) NOT NULL, \"opt_big\" NUMBER(20) NULL)";
                default:
                    // ★ 必须 TEXT：NUMERIC 亲和性会把它转成 REAL，20 位整数直接丢精度。
                    return "CREATE TABLE " + Rel(engine)
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"big\" TEXT NOT NULL, \"opt_big\" TEXT NULL)";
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

        private static List<ULongProbeRow> Rows()
        {
            return new List<ULongProbeRow>
            {
                new ULongProbeRow { Id = 1, Big = ulong.MaxValue, OptBig = ulong.MaxValue },
                new ULongProbeRow { Id = 2, Big = 42, OptBig = null },
                new ULongProbeRow { Id = 3, Big = 0, OptBig = 0 },
            };
        }

        /// <summary>
        /// <b>往返</b>：<c>ulong.MaxValue</c> / 42 / 0 写进去读回来必须逐位相同（含可空列与 NULL）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ulong最大值_往返不丢精度(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<ULongProbeRow>().Values(Rows()).Execute();

                    // V46 之后 OrderBy 在 IProjection 上（先 Select 再排序）。
                    List<ULongProbeRow> loaded = db.From<ULongProbeRow>("u")
                        .Select(u => u)
                        .OrderBy<ULongProbeRow>(u => new object[] { u.Id })
                        .ToList();

                    Assert.Equal(3, loaded.Count);
                    Assert.Equal(ulong.MaxValue, loaded[0].Big);
                    Assert.Equal(ulong.MaxValue, loaded[0].OptBig.Value);
                    Assert.Equal((ulong)42, loaded[1].Big);
                    Assert.Null(loaded[1].OptBig);
                    Assert.Equal((ulong)0, loaded[2].Big);
                    Assert.Equal((ulong)0, loaded[2].OptBig.Value);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>当条件用</b>：<c>Where(x =&gt; x.Big == ulong.MaxValue)</c> 必须命中一行。
        /// <para>这条同时验证「比较常量也按 decimal 载体绑」（不然会绑成负数或溢出）。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ulong最大值_等值查询命中(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<ULongProbeRow>().Values(Rows()).Execute();

                    long hit = db.From<ULongProbeRow>("u")
                        .Where(u => u.Big == ulong.MaxValue)
                        .Count();

                    Assert.Equal(1L, hit);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>批量通道</b>（多行 VALUES）：走 <c>ExecuteBulk(ForceMultiRow)</c> 同样要能往返。
        /// <para>原生通道各家的列类型是 decimal / NUMBER(20) / BIGINT UNSIGNED，与单行一致。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ulong_批量多行通道往返(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    WaahDBL.Dialect.BulkResult result = db.InsertInto<ULongProbeRow>()
                        .Values(Rows())
                        .ExecuteBulk(new WaahDBL.Dialect.BulkConfig
                        {
                            Strategy = WaahDBL.Dialect.BulkStrategy.ForceMultiRow
                        });

                    Assert.Equal(3, result.AffectedRows);
                    Assert.Equal(ulong.MaxValue,
                        db.From<ULongProbeRow>("u").Where(u => u.Id == 1).First().Big);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }
    }
}
