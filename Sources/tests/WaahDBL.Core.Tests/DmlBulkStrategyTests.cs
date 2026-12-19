using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 批量 Update/Delete 的 L2↔L3 自适应通道裁决（V75）。
    /// <para>
    /// 用「实现了 <see cref="IUpdateDeleteBulkDialect"/> 的最小测试方言」驱动核心层，
    /// 验证 <see cref="DmlBulkStrategy"/> + <see cref="BulkThreshold"/> 的裁决：
    /// 小批量恒 L2、海量且方言支持 L3 走 L3、方言不支持回退 L2、隐式提交 DDL + 事务回退 L2。
    /// </para>
    /// </summary>
    public class DmlBulkStrategyTests
    {
        /// <summary>最小 L3 方言：记录 L3 是否被触发，返回固定 SQL。委托 TestDialect 提供渲染器。</summary>
        private sealed class BulkCapableDialect : IDialect, IQueryRendererProvider, IUpdateDeleteBulkDialect, ISavepointDialect
        {
            private readonly TestDialect _inner = new TestDialect();

            public bool BulkLoadCalled { get; private set; }
            public bool StagingDdlCommits { get; set; }

            // ── IDialect（委托 inner） ──
            public string Name { get { return _inner.Name; } }
            public DialectCapabilities Capabilities { get { return _inner.Capabilities; } }
            public string ParameterPrefix { get { return _inner.ParameterPrefix; } }
            public int MaxInParameterCount { get { return _inner.MaxInParameterCount; } }
            public string QuoteIdentifier(string name) { return _inner.QuoteIdentifier(name); }
            public string SelectPagination(int take) { return _inner.SelectPagination(take); }
            public string SelectPagination(int skip, int take) { return _inner.SelectPagination(skip, take); }
            public string LikeEscapeClause(char escapeChar) { return _inner.LikeEscapeClause(escapeChar); }

            // ── IQueryRendererProvider ──
            public IQueryRenderer CreateRenderer() { return _inner.CreateRenderer(); }

            // ── ISavepointDialect（委托 inner，供 BeginTransaction 通过） ──
            public string TranslateSavepoint(string name) { return ((ISavepointDialect)_inner).TranslateSavepoint(name); }
            public string TranslateRollbackToSavepoint(string name) { return ((ISavepointDialect)_inner).TranslateRollbackToSavepoint(name); }
            public string TranslateReleaseSavepoint(string name) { return ((ISavepointDialect)_inner).TranslateReleaseSavepoint(name); }

            // ── IUpdateDeleteBulkDialect ──
            bool IUpdateDeleteBulkDialect.StagingDdlImplicitCommit
            {
                get { return StagingDdlCommits; }
            }

            string IUpdateDeleteBulkDialect.NewStagingTableName(string targetSchema)
            {
                return "#stg_test";
            }

            string IUpdateDeleteBulkDialect.RenderCreateStagingTable(string tempTableName, IList<ColumnInfo> columns)
            {
                return "CREATE TABLE " + tempTableName + " (id int)";
            }

            string IUpdateDeleteBulkDialect.RenderDropStagingTable(string tempTableName)
            {
                return "DROP TABLE " + tempTableName;
            }

            void IUpdateDeleteBulkDialect.BulkLoad(
                DbConnection connection, DbTransaction transaction,
                string tempTableName, IList<ColumnInfo> columns, IList<object> entities)
            {
                BulkLoadCalled = true;
            }

            RenderedSql IUpdateDeleteBulkDialect.RenderUpdateFromStaging(
                string targetSchema, string targetTable, string tempTableName,
                IList<ColumnInfo> keys, IList<ColumnInfo> setColumns)
            {
                return new RenderedSql("UPDATE [staging]", new List<ParameterSpec>());
            }

            RenderedSql IUpdateDeleteBulkDialect.RenderSelectFromStaging(
                string targetSchema, string targetTable, string tempTableName,
                IList<ColumnInfo> keys, IList<ColumnInfo> columns)
            {
                return new RenderedSql("SELECT * FROM [t] JOIN [staging]", new List<ParameterSpec>());
            }

            RenderedSql IUpdateDeleteBulkDialect.RenderDeleteFromStaging(
                string targetSchema, string targetTable, string tempTableName,
                IList<ColumnInfo> keys)
            {
                return new RenderedSql("DELETE [staging]", new List<ParameterSpec>());
            }
        }

        private static WaahDBLContext CreateContext(FakeConnection connection, IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static List<OrderProbe> BuildRows(int count)
        {
            List<OrderProbe> rows = new List<OrderProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderProbe { Id = i + 1, LotNo = "L" + i, Qty = 10m, Status = "New" });
            }

            return rows;
        }

        // ───────── 支持 L3 的方言 ─────────

        [Fact]
        public void Auto_行数低于阈值_走L2分块()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            BulkCapableDialect dialect = new BulkCapableDialect();

            using (WaahDBLContext db = CreateContext(connection, dialect))
            {
                // 默认阈值 1000，3 行 → L2 分块（一条 IN 更新，返回 1 次 NonQueryResult）。
                int n = db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .Values(BuildRows(3))
                    .Execute();

                Assert.Equal(1, n);
                Assert.False(dialect.BulkLoadCalled);
                // L2 走的是 UPDATE ... SET ... WHERE IN，不是 staging。
                Assert.Contains("UPDATE", connection.SqlLog[0]);
            }
        }

        [Fact]
        public void Auto_行数达阈值_走L3临时表()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;
            BulkCapableDialect dialect = new BulkCapableDialect();

            using (WaahDBLContext db = CreateContext(connection, dialect))
            {
                // 阈值降到 2，3 行 → L3。
                int n = db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .BulkThreshold(2)
                    .Values(BuildRows(3))
                    .Execute();

                Assert.Equal(3, n);
                Assert.True(dialect.BulkLoadCalled);
            }
        }

        [Fact]
        public void ForceChunked_行数达阈值_仍走L2()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;
            BulkCapableDialect dialect = new BulkCapableDialect();

            using (WaahDBLContext db = CreateContext(connection, dialect))
            {
                int n = db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .BulkStrategy(DmlBulkStrategy.ForceChunked)
                    .BulkThreshold(1)
                    .Values(BuildRows(3))
                    .Execute();

                Assert.Equal(3, n);
                Assert.False(dialect.BulkLoadCalled);
            }
        }

        [Fact]
        public void ForceTempTable_行数低于阈值_仍走L3()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            BulkCapableDialect dialect = new BulkCapableDialect();

            using (WaahDBLContext db = CreateContext(connection, dialect))
            {
                // ForceTempTable 忽略阈值，1 行也走 L3。
                int n = db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .BulkStrategy(DmlBulkStrategy.ForceTempTable)
                    .Values(BuildRows(1))
                    .Execute();

                Assert.Equal(1, n);
                Assert.True(dialect.BulkLoadCalled);
            }
        }

        [Fact]
        public void 隐式提交DDL_有活动事务_回退L2()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;
            BulkCapableDialect dialect = new BulkCapableDialect();
            dialect.StagingDdlCommits = true;   // 模拟 Oracle：建表 DDL 隐式提交。

            using (WaahDBLContext db = CreateContext(connection, dialect))
            {
                using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                {
                    int n = db.Update<OrderProbe>()
                        .Set(o => o.Status)
                        .BulkThreshold(1)
                        .Values(BuildRows(3))
                        .Execute();

                    Assert.Equal(3, n);
                    // 有事务 + 隐式提交 DDL → 回退 L2（不走 L3）。
                    Assert.False(dialect.BulkLoadCalled);
                }
            }
        }

        // ───────── 不支持 L3 的方言（TestDialect 不实现 IUpdateDeleteBulkDialect） ─────────

        [Fact]
        public void Auto_方言不支持L3_回退L2()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;
            TestDialect dialect = new TestDialect();   // 不实现 IUpdateDeleteBulkDialect。

            using (WaahDBLContext db = CreateContext(connection, dialect))
            {
                int n = db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .BulkThreshold(1)
                    .Values(BuildRows(3))
                    .Execute();

                Assert.Equal(3, n);
                // 方言不支持 L3 → 静默回退 L2（分块 UPDATE）。
                Assert.Contains("UPDATE", connection.SqlLog[0]);
            }
        }

        [Fact]
        public void ForceTempTable_方言不支持L3_抛异常()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;
            TestDialect dialect = new TestDialect();   // 不实现 IUpdateDeleteBulkDialect。

            using (WaahDBLContext db = CreateContext(connection, dialect))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<OrderProbe>()
                        .Set(o => o.Status)
                        .BulkStrategy(DmlBulkStrategy.ForceTempTable)
                        .Values(BuildRows(3))
                        .Execute();
                });
            }
        }
    }
}
