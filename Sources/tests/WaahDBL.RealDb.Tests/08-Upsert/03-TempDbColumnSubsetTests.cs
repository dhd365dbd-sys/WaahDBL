using System;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b>SQL Server 的 Upsert 临时表建表形态与其余三家不一致</b>（D308 / B16）。
    /// <para>
    /// <b>事实</b>：<c>SqlServerDialect.RenderCreateStagingTable</c> 是
    /// <c>SELECT TOP 0 * INTO #tmp FROM target</c> —— 忽略 <c>columns</c> 参数，
    /// 复制<b>目标表的全部列</b>。而 MySQL / Oracle / PG 都按<b>插入列</b>显式建窄表。
    /// </para>
    /// <para>
    /// <b>后果</b>：<c>SELECT … INTO</c> 复制列名与类型，但<b>不复制 DEFAULT 约束</b>。
    /// 于是「插入列是子集 + 目标表有『NOT NULL 且靠 DEFAULT』的列」时：
    /// staging 表里那一列是 NOT NULL 却没默认值，灌数只提供插入列 ⇒
    /// 报「不能将 NULL 插入 …」，而同样数据走 L2 分块路径是成功的。
    /// </para>
    /// <para>
    /// <b>修法</b>：把 <c>*</c> 换成插入列清单 ——
    /// <c>SELECT TOP 0 [a],[b],[c] INTO #tmp FROM target</c>。
    /// 类型仍由 <c>SELECT INTO</c> 从源列推断（保持与目标表一致），
    /// 但不再带上无关列，于是目标表的 DEFAULT 正常生效。
    /// </para>
    /// </summary>
    public class TempDbColumnSubsetTests
    {
        private const string Table = "smoke_upsert_defaultcol";

        /// <summary>只映射三个业务列：<c>status</c> 不在实体里，靠库的 DEFAULT。</summary>
        [Table(Table, Schema = RealDbTargets.TestSchema)]
        public class DefaultColumnProbe
        {
            [Column(Name = "lot_no", IsPrimary = true, Length = 50)]
            public string LotNo { get; set; }

            [Column(Name = "seq", IsPrimary = true)]
            public int Seq { get; set; }

            [Column(Name = "qty", Precision = 18, Scale = 2)]
            public decimal Qty { get; set; }
        }

        /// <summary>
        /// <b>插入列是子集 + 目标表有 NOT NULL DEFAULT 列 ⇒ 临时表通道应成功</b>。
        /// <para>
        /// 修前（<c>SELECT TOP 0 * INTO</c>）：staging 表复制了 <c>status</c>（NOT NULL、无默认）
        /// ⇒ 灌数时该列无值 ⇒ 报「不能将 NULL 插入 status」。
        /// 修后（只复制插入列）：staging 表没有 <c>status</c> ⇒ MERGE 不碰它 ⇒ 目标表的 DEFAULT 生效。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 临时表通道_插入列是子集_目标表有NOTNULL默认值列_应成功且默认值生效()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(
                    "IF OBJECT_ID('" + RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table) + "') IS NULL "
                    + "CREATE TABLE " + RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table) + " ("
                    + "[lot_no] nvarchar(50) NOT NULL,"
                    + "[seq] int NOT NULL,"
                    + "[qty] decimal(18,2) NOT NULL,"
                    // ★ 关键：NOT NULL + DEFAULT，且**不在实体映射里**（不在插入列中）。
                    + "[status] int NOT NULL CONSTRAINT [DF_" + Table + "_status] DEFAULT 7,"
                    + "PRIMARY KEY ([lot_no], [seq]))");

                string rel = RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table);

                try
                {
                    db.Ado.ExecuteSql("DELETE FROM " + rel);

                    db.Upsert<DefaultColumnProbe>()
                        .Values(new DefaultColumnProbe { LotNo = "SUBSET-1", Seq = 1, Qty = 1.5m })
                        .Config(c => c.UseTempDB = true)
                        .Execute();

                    // 行落库了，且 status 由库的 DEFAULT 填成 7（不是 0、不是 NULL）。
                    int status = db.Ado.ExecuteScalar<int>(
                        "SELECT [status] FROM " + rel + " WHERE [lot_no] = 'SUBSET-1' AND [seq] = 1");

                    Assert.Equal(7, status);

                    decimal qty = db.Ado.ExecuteScalar<decimal>(
                        "SELECT [qty] FROM " + rel + " WHERE [lot_no] = 'SUBSET-1' AND [seq] = 1");

                    Assert.Equal(1.5m, qty);
                }
                finally
                {
                    db.Ado.ExecuteSql("DELETE FROM " + rel);
                }
            }
        }

        /// <summary>
        /// <b>对照：同样的数据走多行 VALUES 路径本来就成功</b>（<c>UseTempDB = false</c>）。
        /// <para>
        /// 这条不是为了再测一遍常规路径，而是证明「失败只发生在临时表通道」——
        /// 同一个实体、同一张表、同一份数据，两种通道两种结局，正是 P-01 的形状。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 对照_同样数据走多行VALUES路径成功()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(
                    "IF OBJECT_ID('" + RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table) + "') IS NULL "
                    + "CREATE TABLE " + RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table) + " ("
                    + "[lot_no] nvarchar(50) NOT NULL,"
                    + "[seq] int NOT NULL,"
                    + "[qty] decimal(18,2) NOT NULL,"
                    + "[status] int NOT NULL CONSTRAINT [DF_" + Table + "_status] DEFAULT 7,"
                    + "PRIMARY KEY ([lot_no], [seq]))");

                string rel = RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table);

                try
                {
                    db.Ado.ExecuteSql("DELETE FROM " + rel);

                    db.Upsert<DefaultColumnProbe>()
                        .Values(new DefaultColumnProbe { LotNo = "SUBSET-2", Seq = 1, Qty = 2.5m })
                        .Execute();

                    int status = db.Ado.ExecuteScalar<int>(
                        "SELECT [status] FROM " + rel + " WHERE [lot_no] = 'SUBSET-2' AND [seq] = 1");

                    Assert.Equal(7, status);
                }
                finally
                {
                    db.Ado.ExecuteSql("DELETE FROM " + rel);
                }
            }
        }

        /// <summary>
        /// <b>同步与异步走同一条临时表通道，落库结果必须一致</b>（D305 的回归护栏）。
        /// <para>
        /// D305 把临时表通道改成「单份编排 + useAsync 只决定单条命令怎么执行」。
        /// 这条用例证明：<b>换了执行方式，语义没变</b> ——
        /// 同一批数据先同步 upsert、再异步 upsert 同一批（幂等），两次回读的值必须相同。
        /// </para>
        /// <para>
        /// 为什么必须真库：Core 的测试渲染器不支持 <c>UpsertNode</c>，离线测不到这条通道的完整往返。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public async System.Threading.Tasks.Task 临时表通道_同步与异步结果一致()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(
                    "IF OBJECT_ID('" + RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table) + "') IS NULL "
                    + "CREATE TABLE " + RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table) + " ("
                    + "[lot_no] nvarchar(50) NOT NULL,"
                    + "[seq] int NOT NULL,"
                    + "[qty] decimal(18,2) NOT NULL,"
                    + "[status] int NOT NULL CONSTRAINT [DF_" + Table + "_status] DEFAULT 7,"
                    + "PRIMARY KEY ([lot_no], [seq]))");

                string rel = RealDbTargets.Rel(DbEngine.SqlServer, RealDbTargets.TestSchema, Table);

                try
                {
                    db.Ado.ExecuteSql("DELETE FROM " + rel);

                    DefaultColumnProbe row = new DefaultColumnProbe { LotNo = "SYNC-ASYNC", Seq = 1, Qty = 3.25m };

                    // ① 同步
                    db.Upsert<DefaultColumnProbe>()
                        .Values(row)
                        .Config(c => c.UseTempDB = true)
                        .Execute();

                    decimal afterSync = db.Ado.ExecuteScalar<decimal>(
                        "SELECT [qty] FROM " + rel + " WHERE [lot_no] = 'SYNC-ASYNC' AND [seq] = 1");

                    // ② 异步（同一批，幂等）
                    await db.Upsert<DefaultColumnProbe>()
                        .Values(row)
                        .Config(c => c.UseTempDB = true)
                        .ExecuteAsync();

                    decimal afterAsync = db.Ado.ExecuteScalar<decimal>(
                        "SELECT [qty] FROM " + rel + " WHERE [lot_no] = 'SYNC-ASYNC' AND [seq] = 1");

                    int status = db.Ado.ExecuteScalar<int>(
                        "SELECT [status] FROM " + rel + " WHERE [lot_no] = 'SYNC-ASYNC' AND [seq] = 1");

                    Assert.Equal(3.25m, afterSync);
                    Assert.Equal(afterSync, afterAsync);
                    Assert.Equal(7, status);   // DEFAULT 在两条路径上都生效
                }
                finally
                {
                    db.Ado.ExecuteSql("DELETE FROM " + rel);
                }
            }
        }
    }
}
