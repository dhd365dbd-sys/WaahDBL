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
    /// <b>SQLite 的 <c>ReturnIdentity</c> 端到端验证</b>。
    /// <para>
    /// 走 <c>INSERT … VALUES (…),(…) RETURNING id</c>（SQLite 3.35+）。
    /// 与 PostgreSQL 同形，但多一道<b>版本门禁</b>（见 <c>SqliteDialect.EnsureReturningSupported</c>）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SqliteBulkReturningIdentityTests
    {
        private const string DdlDrop = "DROP TABLE IF EXISTS ret_bulk";

        private const string DdlCreate =
            "CREATE TABLE ret_bulk ("
            + "id INTEGER PRIMARY KEY AUTOINCREMENT, "
            + "name TEXT, "
            + "amount NUMERIC)";

        [Table("ret_bulk")]
        public class SqliteBulkProbe
        {
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }

            [Column(Name = "amount")]
            public decimal Amount { get; set; }
        }

        /// <summary>
        /// <b>公共 API 全链路</b>：500 行 → 实体 Id 全部回填并逐行核对。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 公共API_ReturnIdentity_回填实体Id()
        {
            const int rowCount = 500;

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<SqliteBulkProbe> rows = new List<SqliteBulkProbe>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        rows.Add(new SqliteBulkProbe
                        {
                            Name = "row-" + i.ToString(CultureInfo.InvariantCulture),
                            Amount = 1.23456m + i
                        });
                    }

                    BulkResult result = db.InsertInto<SqliteBulkProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                    Assert.Equal(IdentitySource.Native, result.IdentitySource);
                    Assert.NotNull(result.Identities);
                    Assert.Equal(rowCount, result.Identities.Count);
                    Assert.Equal(rowCount, result.AffectedRows);

                    // ★ D356：通道由方言声明（SQLite 本来就没有原生通道，恒走多行 VALUES）。
                    Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);

                    for (int i = 0; i < rows.Count; i++)
                    {
                        Assert.True(rows[i].Id > 0, "第 " + i.ToString(CultureInfo.InvariantCulture) + " 行 Id 未回填。");
                        Assert.Equal(result.Identities[i], (long)rows[i].Id);
                    }

                    // 逐行核对。
                    for (int i = 0; i < rows.Count; i++)
                    {
                        object storedName = db.Ado.ExecuteScalar(
                            "SELECT name FROM ret_bulk WHERE id = "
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
        /// <b>对照：<c>ReturnIdentity = false</c> 时不回填</b>。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 对照_默认不回填Id()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<SqliteBulkProbe> rows = new List<SqliteBulkProbe>();
                    rows.Add(new SqliteBulkProbe { Name = "x", Amount = 1m });

                    // ★ SQLite 没有原生批量通道，默认策略（ForceBulkCopy）会抛 ——
                    //   这是既有行为（不是本功能引入的）。所以对照要用 ForceMultiRow：
                    //   它走多行 VALUES，但<b>不带</b> RETURNING ⇒ 验证「默认不回填」。
                    BulkResult result = db.InsertInto<SqliteBulkProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow });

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
