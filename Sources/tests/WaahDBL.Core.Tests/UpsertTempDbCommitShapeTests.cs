using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>Upsert <c>UseTempDB</c> 的事务收尾形态</b>（D348）。
    /// <para>
    /// <b>缺口</b>：<c>UpsertTempDbCancellationTests</c> 的两条用例都是取消路径
    /// （在建表前 / 灌数后抛，<b>一次 MERGE 都没发</b>），而
    /// <c>08-Upsert/07-AsyncSymmetryTests</c> 断言的是原子性 ——
    /// <b>没有一条断言「自开的事务收尾走的是 <c>CommitAsync</c> 还是同步 <c>Commit</c>」</b>。
    /// </para>
    /// <para>
    /// <b>本轮先补了渲染能力</b>（D348 的主体）：`TestQueryRenderer` 此前不认识 `UpsertNode`，
    /// 所以 Core 层<b>根本渲染不出 UPSERT</b>，这类断言无从下手。
    /// 现在它支持 <c>INSERT … ON CONFLICT … DO UPDATE</c>（含哨兵列 → <c>EXCLUDED.</c> 映射）。
    /// </para>
    /// </summary>
    public class UpsertTempDbCommitShapeTests
    {
        public class Probe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "sn")]
            public string Sn { get; set; }
        }

        /// <summary>支持 UseTempDB 路径的最小方言（与 <c>UpsertTempDbCancellationTests</c> 同形态）。</summary>
        private sealed class CommitProbeDialect : TestDialect, IUpsertBulkDialect
        {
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
            }
        }

        /// <summary>
        /// <b>异步入口自开的事务必须用 <c>CommitAsync</c> 收尾</b>。
        /// <para>
        /// ★ 用 <c>LastTransaction</c> 而不是 <c>ActiveTransaction</c>：
        /// 后者在提交后被置 null。
        /// </para>
        /// </summary>
        [Fact]
        public async Task UseTempDB_异步_收尾走CommitAsync()
        {
            CommitProbeDialect dialect = new CommitProbeDialect();
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                await db.Upsert<Probe>()
                    .Values(new Probe { Id = 1, Sn = "A" })
                    .Config(c => c.UseTempDB = true)
                    .ExecuteAsync();
            }

            FakeTransaction transaction = connection.LastTransaction;
            Assert.NotNull(transaction);

            Assert.True(
                transaction.CommittedAsync,
                "异步入口没有走 CommitAsync —— 异步路径里调了同步 Commit（阻塞线程）。");
            Assert.False(
                transaction.Committed,
                "同步 Commit 也被调用了 —— 要么重复提交，要么收尾形态不确定。");
        }

        /// <summary>
        /// <b>对照：同步入口走同步 <c>Commit</c></b>。
        /// <para>防「把异步改成同步」的过度修正 —— 两个入口各走各的才对。</para>
        /// </summary>
        [Fact]
        public void UseTempDB_同步_收尾走Commit()
        {
            CommitProbeDialect dialect = new CommitProbeDialect();
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                db.Upsert<Probe>()
                    .Values(new Probe { Id = 1, Sn = "A" })
                    .Config(c => c.UseTempDB = true)
                    .Execute();
            }

            FakeTransaction transaction = connection.LastTransaction;
            Assert.NotNull(transaction);

            Assert.True(transaction.Committed);
            Assert.False(transaction.CommittedAsync);
        }

        private static WaahDBLContext CreateContext(CommitProbeDialect dialect, FakeConnection connection)
        {
            dialect.Capabilities.SupportsUpsert = true;
            dialect.Capabilities.SupportsUpsertSkipUnchanged = false;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }
    }
}
