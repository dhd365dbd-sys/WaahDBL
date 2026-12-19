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
    /// <b>SQL Server 的 <c>ReturnIdentity</c> 端到端验证</b>。
    /// <para>
    /// 这是五家里唯一<b>必须靠行号</b>的实现：<c>OUTPUT</c> 的行顺序文档明确不保证
    /// （并行计划 / 触发器 / 约束检查都可能打乱）。所以走
    /// <c>staging(带 row_no) → SqlBulkCopy → INSERT … OUTPUT … INTO #output → 按 row_no 排序</c>。
    /// </para>
    /// <para>
    /// ★ <b>本条用例特别要钉的是「顺序」</b>：即使 <c>OUTPUT</c> 打乱了返回顺序，
    /// 回填后 <c>rows[i].Id</c> 也必须对应 <c>row-{i}</c>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SqlServerBulkReturningIdentityTests
    {
        private const string DdlDrop =
            "IF OBJECT_ID('[waahdbltest].[ss_bulk_ret]') IS NOT NULL DROP TABLE [waahdbltest].[ss_bulk_ret]";

        private const string DdlCreate =
            "CREATE TABLE [waahdbltest].[ss_bulk_ret] ("
            + "[id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, "
            + "[name] nvarchar(50) NULL, "
            + "[amount] decimal(18,2) NULL)";

        [Table("ss_bulk_ret", Schema = "waahdbltest")]
        public class SqlServerBulkProbe
        {
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }

            [Column(Name = "amount")]
            public decimal Amount { get; set; }
        }

        /// <summary>
        /// <b>公共 API 全链路</b>：500 行 → 实体 Id 全部回填，且顺序与输入一致。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 公共API_ReturnIdentity_回填实体Id()
        {
            const int rowCount = 500;

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<SqlServerBulkProbe> rows = new List<SqlServerBulkProbe>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        rows.Add(new SqlServerBulkProbe
                        {
                            Name = "row-" + i.ToString(CultureInfo.InvariantCulture),
                            Amount = 1.23456m + i
                        });
                    }

                    BulkResult result = db.InsertInto<SqlServerBulkProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                    Assert.Equal(IdentitySource.Native, result.IdentitySource);
                    Assert.NotNull(result.Identities);
                    Assert.Equal(rowCount, result.Identities.Count);
                    Assert.Equal(rowCount, result.AffectedRows);

                    // ★ D356：SQL Server 走的是「SqlBulkCopy 灌 staging + MERGE … OUTPUT」，
                    //   既不是纯原生通道也不是纯多行 VALUES。这里报 NativeBulk 才是不准。
                    Assert.Equal(BulkPath.StagingMerge, result.PathUsed);

                    for (int i = 0; i < rows.Count; i++)
                    {
                        Assert.True(rows[i].Id > 0, "第 " + i.ToString(CultureInfo.InvariantCulture) + " 行 Id 未回填。");
                        Assert.Equal(result.Identities[i], (long)rows[i].Id);
                    }

                    // ★ 逐行核对：即使 OUTPUT 打乱了顺序，回填后的 Id 也必须对应原行。
                    for (int i = 0; i < rows.Count; i++)
                    {
                        object storedName = db.Ado.ExecuteScalar(
                            "SELECT [name] FROM [waahdbltest].[ss_bulk_ret] WHERE [id] = "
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
        /// <b>对照：<c>ReturnIdentity = false</c> 走原生 <c>SqlBulkCopy</c>，不回填</b>。
        /// <para>证明新选项默认关闭时仍走原来的最快通道。</para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 对照_默认走SqlBulkCopy不回填Id()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<SqlServerBulkProbe> rows = new List<SqlServerBulkProbe>();
                    rows.Add(new SqlServerBulkProbe { Name = "x", Amount = 1m });

                    BulkResult result = db.InsertInto<SqlServerBulkProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig());

                    Assert.Equal(IdentitySource.None, result.IdentitySource);
                    Assert.Null(result.Identities);
                    Assert.Equal(0, rows[0].Id);

                    // 走的是原生通道（不是多行 VALUES）。
                    Assert.Equal(BulkPath.NativeBulk, result.PathUsed);
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }

        // ───────────── D359：用户表里真有一列叫 row_no ─────────────

        private const string DdlDropClash =
            "IF OBJECT_ID('[waahdbltest].[ss_ret_rn]') IS NOT NULL DROP TABLE [waahdbltest].[ss_ret_rn]";

        private const string DdlCreateClash =
            "CREATE TABLE [waahdbltest].[ss_ret_rn] ("
            + "[id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, "
            + "[row_no] int NOT NULL, "
            + "[name] nvarchar(50) NULL)";

        /// <summary>业务表里<b>自带</b>一列 <c>row_no</c> —— 与内部辅助序号列撞名。</summary>
        [Table("ss_ret_rn", Schema = "waahdbltest")]
        public class RowNoClashProbe
        {
            /// <summary>自增主键。</summary>
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            /// <summary>业务列，名字恰好是 <c>row_no</c>。</summary>
            [Column(Name = "row_no")]
            public int RowNo { get; set; }

            /// <summary>业务名。</summary>
            [Column(Name = "name")]
            public string Name { get; set; }
        }

        /// <summary>
        /// <b>业务列叫 <c>row_no</c> 时也要能回写 Id</b>（D359）。
        /// <para>
        /// 修前：辅助列名写死 <c>row_no</c>，而 <c>SELECT TOP 0 …</c> 已经把同名列复制进 staging，
        /// <c>ALTER TABLE … ADD row_no</c> 直接报「列名在表中必须唯一」—— 能力本可用却失败。
        /// </para>
        /// <para>
        /// ★ 断言两件事：① Id 回填（不抛）；② <b>业务列的值原样落库且没被辅助列挤掉</b>
        /// （10/20/30 按 Id 逐行对回去）—— 后者防的是「辅助列把业务列顶掉」这种更坏的修法。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 业务列叫row_no_也能回写Id()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(DdlDropClash);
                db.Ado.ExecuteSql(DdlCreateClash);

                try
                {
                    List<RowNoClashProbe> rows = new List<RowNoClashProbe>
                    {
                        new RowNoClashProbe { Name = "a", RowNo = 10 },
                        new RowNoClashProbe { Name = "b", RowNo = 20 },
                        new RowNoClashProbe { Name = "c", RowNo = 30 }
                    };

                    BulkResult result = db.InsertInto<RowNoClashProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                    Assert.Equal(rows.Count, result.Identities.Count);

                    for (int i = 0; i < rows.Count; i++)
                    {
                        Assert.True(rows[i].Id > 0, "第 " + i.ToString(CultureInfo.InvariantCulture) + " 行 Id 未回填。");
                        Assert.Equal(result.Identities[i], (long)rows[i].Id);
                    }

                    // 业务列必须原样落库，且与该 Id 对应的是同一行。
                    for (int i = 0; i < rows.Count; i++)
                    {
                        object stored = db.Ado.ExecuteScalar(
                            "SELECT [row_no] FROM [waahdbltest].[ss_ret_rn] WHERE [id] = "
                            + rows[i].Id.ToString(CultureInfo.InvariantCulture));

                        Assert.Equal(rows[i].RowNo, Convert.ToInt32(stored, CultureInfo.InvariantCulture));
                    }
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDropClash);
                }
            }
        }
    }
}
