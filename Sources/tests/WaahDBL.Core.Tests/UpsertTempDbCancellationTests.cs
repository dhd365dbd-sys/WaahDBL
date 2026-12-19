using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>Upsert 临时表通道的取消语义</b>（D305 / B13）。
    /// <para>
    /// <b>缺陷</b>：<c>ExecuteAsync</c> 的 <c>UseTempDB</c> 分支此前是
    /// <c>return ExecuteWithTempDb();</c> —— 建表 / 灌数 / MERGE / 删表<b>四次同步往返</b>
    /// 全在调用线程上跑完，并且<b>一次都不看 CancellationToken</b>。
    /// 一个已经取消的 upsert 会照常把这四次往返跑完。
    /// </para>
    /// <para>
    /// <b>修法</b>：裁决与编排收成一份 <c>ExecuteWithTempDbCore(useAsync, ct)</c>；
    /// 三个 SQL 往返走 <c>ExecuteNonQueryAsync(ct)</c>，灌数（BulkCopy 无原生异步）如实同步，
    /// 但<b>每次往返之前</b>都 <c>ThrowIfCancellationRequested</c>。
    /// </para>
    /// </summary>
    public class UpsertTempDbCancellationTests
    {
        [Table("t_upsert_cancel")]
        public class Probe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "sn", Length = 32)]
            public string Sn { get; set; }
        }

        /// <summary>
        /// 有 Upsert 临时表能力的方言替身：记录每次往返。
        /// <para>
        /// <c>OnBulkLoad</c> 用来在<b>灌数那一步</b>触发取消 —— 这是唯一能构造出
        /// 「灌完了但还没 MERGE」这个时刻的办法（取消令牌的 Cancel 是同步的）。
        /// </para>
        /// </summary>
        private sealed class TempDbProbeDialect : TestDialect, IUpsertBulkDialect
        {
            public int BulkLoadCalls;
            public Action OnBulkLoad;

            bool IUpsertBulkDialect.StagingDdlImplicitCommit
            {
                get { return false; }
            }

            string IUpsertBulkDialect.NewStagingTableName()
            {
                return "#upsert_staging";
            }

            string IUpsertBulkDialect.RenderCreateStagingTable(
                string target, string tempTableName, IList<ColumnInfo> columns)
            {
                return "CREATE TABLE " + tempTableName;
            }

            string IUpsertBulkDialect.RenderDropStagingTable(string tempTableName)
            {
                return "DROP TABLE " + tempTableName;
            }

            void IUpsertBulkDialect.BulkLoad(
                DbConnection connection, DbTransaction transaction,
                string tempTableName, IList<ColumnInfo> columns, IList<object> entities)
            {
                BulkLoadCalls++;

                if (OnBulkLoad != null)
                {
                    OnBulkLoad();
                }
            }
        }

        private static WaahDBLContext CreateContext(TempDbProbeDialect dialect, FakeConnection connection)
        {
            dialect.Capabilities.SupportsUpsert = true;
            dialect.Capabilities.SupportsUpsertSkipUnchanged = false;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>已取消 ⇒ 一次往返都不发生</b>。
        /// <para>
        /// 判据必须落在「几次往返」上，而不是「抛了异常」：修前它也会抛（在最后一次
        /// <c>CreateCommand</c> 里某个恰好检查取消的地方），但那时四次往返已经跑完了。
        /// </para>
        /// </summary>
        [Fact]
        public async Task UseTempDB_已取消_零往返()
        {
            TempDbProbeDialect dialect = new TempDbProbeDialect();
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(delegate
                {
                    return db.Upsert<Probe>()
                        .Values(new Probe { Id = 1, Sn = "A" })
                        .Config(c => c.UseTempDB = true)
                        .ExecuteAsync(cts.Token);
                });

                // ★ 一条 SQL 都没发、一次灌数都没发生。
                Assert.Equal(0, dialect.BulkLoadCalls);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>灌数之后被取消 ⇒ 连 MERGE 语句都不生成</b>（staging 仍要清理）。
        /// <para>
        /// 这是「取消」最要紧的一档：建表和灌数已经做了，如果照常 MERGE，
        /// 数据就<b>真的落库了</b> —— 用户以为取消了，实际写进去了。
        /// </para>
        /// <para>
        /// ★ 断言取 <see cref="OperationCanceledException"/>（而不是「MERGE 没发」）是因为
        /// Core 的测试渲染器不支持 <see cref="SqlNode.UpsertNode"/> —— 如果取消检查落在
        /// <c>StatementCompiler.Compile</c> 之后，这里收到的会是「渲染器不认识 UpsertNode」。
        /// 所以这条用例同时钉住了<b>检查的位置</b>：必须在渲染之前。
        /// </para>
        /// </summary>
        [Fact]
        public async Task UseTempDB_灌数后取消_不发MERGE但清理staging()
        {
            TempDbProbeDialect dialect = new TempDbProbeDialect();
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                // 灌数完成的那一刻取消 —— 下一条语句应该是 MERGE，它必须被拦。
                dialect.OnBulkLoad = delegate { cts.Cancel(); };

                await Assert.ThrowsAnyAsync<OperationCanceledException>(delegate
                {
                    return db.Upsert<Probe>()
                        .Values(new Probe { Id = 1, Sn = "A" })
                        .Config(c => c.UseTempDB = true)
                        .ExecuteAsync(cts.Token);
                });

                // 灌数确实发生过（证明我们测的是「中途取消」，不是「一开始就取消」）。
                Assert.Equal(1, dialect.BulkLoadCalls);

                // ★ staging 必须清理（DROP 用 CancellationToken.None —— 收尾 SQL 不响应取消）。
                Assert.Contains(connection.SqlLog, delegate(string sql)
                {
                    return sql.StartsWith("DROP", StringComparison.OrdinalIgnoreCase);
                });
            }
        }

        // ★ 这里**故意没有**「同步入口跑完四次往返」的用例：
        //   Core 的测试渲染器不支持 UpsertNode，同步路径必然在渲染处失败 —— 写出来只会测到渲染器。
        //   同步路径的覆盖在别处：
        //   · `BulkColumnLengthGuardTests.Upsert临时表通道_超长值在灌数前否决`（守卫链仍在）
        //   · 真库 `08-Upsert/02-TempDbPathTests`（四家方言的 UseTempDB 语义，含 DoNothing）
    }
}
