using System;
using System.Collections.Generic;
using System.Globalization;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// <b>PostgreSQL 的 <c>BulkInsertReturningIdentity</c> 端到端验证</b>。
    /// <para>
    /// 这条用例直接调方言实现（不经过 <c>InsertBuilder</c>），目的是先证明
    /// 「<c>INSERT … VALUES … RETURNING id</c> 能拿到与输入逐行对齐的全部 Id」——
    /// 那是上层集成的<b>唯一前提</b>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class PostgreSqlBulkReturningIdentityTests
    {
        private const string DdlDrop = "DROP TABLE IF EXISTS \"waahdbltest\".\"pg_bulk_ret\"";

        private const string DdlCreate =
            "CREATE TABLE \"waahdbltest\".\"pg_bulk_ret\" ("
            + "\"Id\" serial PRIMARY KEY, "
            + "\"Name\" varchar(50), "
            + "\"Amount\" numeric(18,2))";

        [Table("pg_bulk_ret", Schema = "waahdbltest")]
        public class BulkReturnProbe
        {
            // ★ 列名与属性名一致（不写 [Column(Name=…)]）：`ColumnInfo.ForProjection` 用的是
            //   **属性名**，而实体映射用的是 `[Column(Name)]` —— 两者不一致会导致
            //   「同一张表、两条用例要求不同大小写」的冲突（真库报 42703 字段不存在）。
            [Column(IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }

            public decimal Amount { get; set; }
        }

        private static ColumnInfo ColumnOf(string propertyName)
        {
            return ColumnInfo.ForProjection(typeof(BulkReturnProbe).GetProperty(propertyName));
        }

        /// <summary>
        /// <b>1000 行、含精度截断 → 返回 1000 个 Id，且逐行对齐</b>。
        /// <para>
        /// 验证方式：每行 <c>name = "row-{i}"</c>，回填后按 <c>id</c> 查回 <c>name</c>，
        /// 必须仍是 <c>"row-{i}"</c>。这同时证明了「顺序」与「精度截断不影响回填」。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void 批量RETURNING_返回全部Id且逐行对齐()
        {
            const int rowCount = 1000;

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<object> entities = new List<object>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        entities.Add(new BulkReturnProbe
                        {
                            Name = "row-" + i.ToString(CultureInfo.InvariantCulture),
                            // 会被 numeric(18,2) 截断 —— 用来证明回填不依赖值。
                            Amount = 1.23456m + i
                        });
                    }

                    IBulkInsertIdentityDialect dialect =
                        (IBulkInsertIdentityDialect)db.Dialect;

                    System.Data.Common.DbConnection connection = db.GetOpenConnection();

                    IReadOnlyList<long> ids = dialect.BulkInsertReturningIdentity(
                        connection,
                        null,
                        "waahdbltest",
                        "pg_bulk_ret",
                        new List<ColumnInfo> { ColumnOf("Name"), ColumnOf("Amount") },
                        entities,
                        ColumnOf("Id"));

                    // 1. 数量必须精确等于实体数。
                    Assert.Equal(rowCount, ids.Count);

                    // 2. Id 严格递增（自增列在同一语句内连续分配）。
                    for (int i = 1; i < ids.Count; i++)
                    {
                        Assert.True(ids[i] > ids[i - 1], "Id 未递增，位置 " + i.ToString(CultureInfo.InvariantCulture));
                    }

                    // 3. ★ 逐行对齐：ids[i] 对应 "row-{i}"。
                    for (int i = 0; i < ids.Count; i++)
                    {
                        object storedName = db.Ado.ExecuteScalar(
                            "SELECT \"Name\" FROM \"waahdbltest\".\"pg_bulk_ret\" WHERE \"Id\" = "
                            + ids[i].ToString(CultureInfo.InvariantCulture));

                        Assert.Equal(
                            "row-" + i.ToString(CultureInfo.InvariantCulture),
                            Convert.ToString(storedName, CultureInfo.InvariantCulture));
                    }
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }
        /// <summary>
        /// <b>公共 API 全链路：<c>.ExecuteBulk(new BulkConfig { ReturnIdentity = true })</c></b>。
        /// <para>
        /// 这是用户真正会写的代码。断言四件事：
        /// ① <c>BulkResult.IdentitySource == Native</c>；
        /// ② <c>Identities</c> 数量 == 实体数；
        /// ③ <b>实体本身的 Id 被回填</b>（不是只返回列表）；
        /// ④ 库里 <c>Id</c> 对应的行确实是那一行（逐行核对 Name）。
        /// </para>
        /// <para>
        /// ★ <b><c>PathUsed</c> 必须是 <c>MultiRowValues</c></b>：回写 Id 与原生 <c>COPY</c> 互斥，
        /// 这是有意的取舍，必须可观测。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void 公共API_ReturnIdentity_回填实体Id()
        {
            const int rowCount = 500;

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<BulkReturnProbe> rows = new List<BulkReturnProbe>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        rows.Add(new BulkReturnProbe
                        {
                            Name = "row-" + i.ToString(CultureInfo.InvariantCulture),
                            Amount = 1.23456m + i
                        });
                    }

                    BulkResult result = db.InsertInto<BulkReturnProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                    // ① 来源必须是 Native（数据库原子返回）。
                    Assert.Equal(IdentitySource.Native, result.IdentitySource);

                    // ② Id 列表与实体数一致。
                    Assert.NotNull(result.Identities);
                    Assert.Equal(rowCount, result.Identities.Count);
                    Assert.Equal(rowCount, result.AffectedRows);

                    // ★ D356：通道必须可观测 —— 回写 Id 与原生 COPY 互斥，走的是多行 VALUES。
                    //   这条断言的存在理由：值由方言声明（IBulkInsertIdentityDialect.PathUsed），
                    //   上层若写死一个值，这里会红。
                    Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);

                    // ③ 实体被回填。
                    for (int i = 0; i < rows.Count; i++)
                    {
                        Assert.True(rows[i].Id > 0, "第 " + i.ToString(CultureInfo.InvariantCulture) + " 行的 Id 未回填。");
                        Assert.Equal(result.Identities[i], (long)rows[i].Id);
                    }

                    // ④ 逐行核对：该 Id 对应的行就是那一行。
                    for (int i = 0; i < rows.Count; i++)
                    {
                        object storedName = db.Ado.ExecuteScalar(
                            "SELECT \"Name\" FROM \"waahdbltest\".\"pg_bulk_ret\" WHERE \"Id\" = "
                            + rows[i].Id.ToString(CultureInfo.InvariantCulture));

                        Assert.Equal(
                            "row-" + i.ToString(CultureInfo.InvariantCulture),
                            Convert.ToString(storedName, CultureInfo.InvariantCulture));
                    }
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }

        /// <summary>
        /// <b>对照：<c>ReturnIdentity = false</c> 时不回填、<c>Identities</c> 为 null</b>。
        /// <para>证明新选项<b>默认关闭</b>且不改变原有行为。</para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void 对照_默认不回填Id()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<BulkReturnProbe> rows = new List<BulkReturnProbe>();
                    rows.Add(new BulkReturnProbe { Name = "x", Amount = 1m });

                    BulkResult result = db.InsertInto<BulkReturnProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig());

                    Assert.Equal(IdentitySource.None, result.IdentitySource);
                    Assert.Null(result.Identities);
                    Assert.Equal(0, rows[0].Id);
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }
    }
}
