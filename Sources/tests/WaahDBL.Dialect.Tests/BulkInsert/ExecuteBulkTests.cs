using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.MySql;
using Xunit;

namespace WaahDBL.Dialect.Tests.BulkInsert
{
    /// <summary>
    /// 批量插入驱动专有通道（V71/V72）的能力门禁 + 三段策略 + 降级测试。
    /// <para>
    /// <c>ExecuteBulk()</c> 走驱动专有 API（SqlBulkCopy / COPY / …），真库冒烟由 RealDb 测；
    /// 这里锁「不碰真库也能验证」的部分：方言无通道时的三段策略处置、BulkResult 可观测性、
    /// 不写列自动排除自增列。
    /// </para>
    /// </summary>
    public class ExecuteBulkTests
    {
        // ── 方言无通道（SQLite）三段策略 ──

        [Fact]
        public void Sqlite_无通道_ForceBulkCopy默认_抛WaahDBLBulkException()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionFactory = delegate(string cs) { return new RecordingConnection(); };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBLBulkException ex = Assert.Throws<WaahDBLBulkException>(delegate
                {
                    db.InsertInto<BulkProbe>()
                        .Values(new[] { new BulkProbe { Name = "A" } })
                        .ExecuteBulk(null);
                });

                Assert.Equal(BulkPhase.Handshake, ex.Phase);
            }
        }

        [Fact]
        public void Sqlite_无通道_ForceMultiRow_走多行VALUES_不降级()
        {
            RecordingConnection connection = new RecordingConnection();
            connection.NonQueryResult = 2;
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                BulkResult result = db.InsertInto<BulkProbe>()
                    .Values(new[] {
                        new BulkProbe { Name = "A" },
                        new BulkProbe { Name = "B" }
                    })
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow });

                Assert.Equal(2, result.AffectedRows);
                Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                Assert.False(result.WasFallback);   // 主动选择 ForceMultiRow，不是「降级」
                Assert.Single(connection.SqlLog);
                Assert.Contains("INSERT INTO", connection.SqlLog[0]);
                Assert.Contains("VALUES", connection.SqlLog[0]);
            }
        }

        [Fact]
        public void Sqlite_无通道_Auto_降级_且WasFallback可观测()
        {
            RecordingConnection connection = new RecordingConnection();
            connection.NonQueryResult = 3;
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                BulkResult result = db.InsertInto<BulkProbe>()
                    .Values(new[] {
                        new BulkProbe { Name = "A" },
                        new BulkProbe { Name = "B" },
                        new BulkProbe { Name = "C" }
                    })
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                Assert.Equal(3, result.AffectedRows);
                Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                Assert.True(result.WasFallback);
                Assert.NotNull(result.FallbackReason);
                Assert.Contains("Sqlite", result.FallbackReason);
            }
        }

        // ── 不写列自动排除自增列 ──

        [Fact]
        public void 不写列_自动排除自增列_含于降级SQL()
        {
            RecordingConnection connection = new RecordingConnection();
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.InsertInto<BulkProbe>()
                    .Values(new[] { new BulkProbe { Name = "A" } })
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow });

                string sql = connection.SqlLog[0];
                // BulkProbe.Id 是自增主键，应被排除；只插 name 列。
                Assert.DoesNotContain("\"Id\"", sql);
                Assert.Contains("\"name\"", sql);
            }
        }

        // ── 有通道但通道内部失败 ──

        [Fact]
        public void SqlServer_有通道_连接类型不符_ForceBulkCopy_抛WaahDBLBulkException()
        {
            // SqlServer 实现了 IBulkInsertDialect，ExecuteBulk 会尝试走 bulk 通道。
            // 连接非 SqlConnection → SqlBulkCopy 路径抛「连接类型不符」。
            // 该异常非 BulkHandshakeException（归类为 Executing），ForceBulkCopy 策略下抛 WaahDBLBulkException。
            RecordingConnection connection = new RecordingConnection();
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBLBulkException ex = Assert.Throws<WaahDBLBulkException>(delegate
                {
                    db.InsertInto<BulkProbe>()
                        .Values(new[] { new BulkProbe { Name = "A" } })
                        .ExecuteBulk(null);
                });

                Assert.Equal(BulkPhase.Executing, ex.Phase);
            }
        }

        [Fact]
        public void SqlServer_有通道_连接类型不符_Auto_不降级_抛异常()
        {
            // Auto 策略下，连接类型不符属执行期失败（非握手），降级不安全 → 仍抛。
            RecordingConnection connection = new RecordingConnection();
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<WaahDBLBulkException>(delegate
                {
                    db.InsertInto<BulkProbe>()
                        .Values(new[] { new BulkProbe { Name = "A" } })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });
                });
            }
        }

        [Fact]
        public void Auto_执行期失败_但用户钩子允许_降级()
        {
            // IsSafeToFallback 钩子优先于内建判据：用户显式声明「该异常可降级」→ 即便阶段是 Executing 也降级。
            RecordingConnection connection = new RecordingConnection();
            connection.NonQueryResult = 5;
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                BulkResult result = db.InsertInto<BulkProbe>()
                    .Values(new[] { new BulkProbe { Name = "A" } })
                    .ExecuteBulk(new BulkConfig
                    {
                        Strategy = BulkStrategy.Auto,
                        IsSafeToFallback = delegate(Exception ex, BulkPhase phase) { return true; }
                    });

                Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                Assert.True(result.WasFallback);
            }
        }

        /// <summary>带自增主键的极简实体。</summary>
        [Table("bulk_probe")]
        private sealed class BulkProbe
        {
            [Column(IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            [Column(Name = "name", Length = 50)]
            public string Name { get; set; }
        }

        // ── 事务版（V73）──────────────────────────────────────────────

        /// <summary>
        /// <c>ExecuteBulkInTransaction</c> 对 SQLite（SupportsTransactionalBulk=false）走多行 VALUES 通道，
        /// 且返回的 <see cref="BulkResult.PathUsed"/> = MultiRowValues、AffectedRows 正确。
        /// </summary>
        [Fact]
        public void ExecuteBulkInTransaction_走多行VALUES_可观测()
        {
            RecordingConnection connection = new RecordingConnection();
            connection.NonQueryResult = 3;
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                BulkResult result = db.InsertInto<BulkProbe>()
                    .Values(new[] {
                        new BulkProbe { Name = "A" },
                        new BulkProbe { Name = "B" },
                        new BulkProbe { Name = "C" }
                    })
                    .ExecuteBulkInTransaction(null);

                Assert.Equal(3, result.AffectedRows);
                Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                Assert.False(result.WasFallback);   // 事务版是主动选择 VALUES 通道，非「降级」

                // 数据经多行 VALUES 下发（含 INSERT INTO）。
                Assert.Single(connection.SqlLog);
                Assert.Contains("INSERT INTO", connection.SqlLog[0]);
            }
        }

        // ── 事务版：回滚 / 绑定 / 能力位守卫（V73 缺口2/3 回归）──────────────

        /// <summary>
        /// <c>ExecuteBulkInTransaction</c> 在 VALUES 通道执行期失败时，必须回滚而非提交，
        /// 保证整批不落地（原子性）。用支持事务的假连接验证 Rollback 被调用、Commit 未被调用。
        /// </summary>
        [Fact]
        public void ExecuteBulkInTransaction_执行失败_回滚不提交()
        {
            TransactionalRecordingConnection connection = new TransactionalRecordingConnection
            {
                ThrowOnExecute = true
            };
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<BulkProbe>()
                        .Values(new[] {
                            new BulkProbe { Name = "A" },
                            new BulkProbe { Name = "B" }
                        })
                        .ExecuteBulkInTransaction(null);
                });
            }

            Assert.True(connection.ActiveTransaction.WasRolledBack);
            Assert.False(connection.ActiveTransaction.WasCommitted);
        }

        /// <summary>
        /// <c>ExecuteBulkInTransaction</c> 走 VALUES 通道时，内部命令必须绑定到本方法开启的活动事务，
        /// 证明 bulk 写入参与事务原子性（而非自动提交）。
        /// </summary>
        [Fact]
        public void ExecuteBulkInTransaction_命令绑定活动事务()
        {
            TransactionalRecordingConnection connection = new TransactionalRecordingConnection();
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.InsertInto<BulkProbe>()
                    .Values(new[] {
                        new BulkProbe { Name = "A" },
                        new BulkProbe { Name = "B" }
                    })
                    .ExecuteBulkInTransaction(null);
            }

            // 至少有一条命令，且命令的事务正是上下文开启的（同一假事务对象）。
            Assert.NotEmpty(connection.CommandLog);
            Assert.NotNull(connection.CommandLog[connection.CommandLog.Count - 1].LastCommandTransaction);
            Assert.Same(
                connection.ActiveTransaction,
                connection.CommandLog[connection.CommandLog.Count - 1].LastCommandTransaction);
        }

        /// <summary>
        /// 事务内对「原生通道事务不安全」的方言（MySQL，SupportsTransactionalBulk=false）调用
        /// <c>ExecuteBulk(ForceBulkCopy)</c>，必须经能力位守卫在握手期拦截并抛错（而非静默降级/自提交）。
        /// 此测试同时锁死「改用 SupportsTransactionalBulk 能力位替代方言名字符串比较」的重构不被回退。
        /// </summary>
        [Fact]
        public void MySQL_事务内_ForceBulkCopy_经能力位拦截_抛异常()
        {
            TransactionalRecordingConnection connection = new TransactionalRecordingConnection();
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                var tx = db.BeginTransaction();   // 让活动事务非 null，触发守卫
                Assert.Throws<WaahDBLBulkException>(delegate
                {
                    db.InsertInto<BulkProbe>()
                        .Values(new[] { new BulkProbe { Name = "A" } })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });
                });
                tx.Rollback();   // 清理活动事务，避免 Dispose 时残留
            }
        }

        /// <summary>记录 SQL 文本的假连接（不连真库，仅验证命令下发）。</summary>
        private sealed class RecordingConnection : DbConnection
        {
            public readonly List<string> SqlLog = new List<string>();
            public int NonQueryResult = 1;

            public override string ConnectionString { get; set; }
            public override string Database { get { return "fake"; } }
            public override string DataSource { get { return "fake"; } }
            public override string ServerVersion { get { return "0"; } }
            public override ConnectionState State { get { return ConnectionState.Open; } }
            public override void Open() { }
            public override void Close() { }
            public override void ChangeDatabase(string databaseName) { }
            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) { return null; }
            protected override DbCommand CreateDbCommand() { return new RecordingCommand(this); }
        }

        private sealed class RecordingCommand : DbCommand
        {
            private readonly RecordingConnection _owner;

            public RecordingCommand(RecordingConnection owner)
            {
                _owner = owner;
            }

            public override string CommandText { get; set; }
            public override int CommandTimeout { get; set; }
            public override CommandType CommandType { get; set; }
            public override bool DesignTimeVisible { get; set; }
            public override UpdateRowSource UpdatedRowSource { get; set; }
            protected override DbConnection DbConnection { get { return _owner; } set { } }
            protected override DbParameterCollection DbParameterCollection { get { return new RecordingParams(); } }
            protected override DbTransaction DbTransaction { get; set; }
            public override void Cancel() { }
            public override int ExecuteNonQuery()
            {
                _owner.SqlLog.Add(CommandText);
                return _owner.NonQueryResult;
            }
            public override object ExecuteScalar() { return null; }
            public override void Prepare() { }
            protected override DbParameter CreateDbParameter() { return new RecordingParameter(); }
            protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) { throw new System.NotSupportedException(); }
        }

        private sealed class RecordingParams : DbParameterCollection
        {
            private readonly List<DbParameter> _list = new List<DbParameter>();

            public override int Count { get { return _list.Count; } }
            public override object SyncRoot { get { return this; } }
            public override int Add(object value) { _list.Add((DbParameter)value); return _list.Count - 1; }
            public override void AddRange(Array values) { }
            public override void Clear() { _list.Clear(); }
            public override bool Contains(object value) { return _list.Contains((DbParameter)value); }
            public override bool Contains(string value) { return false; }
            public override void CopyTo(Array array, int index) { }
            public override System.Collections.IEnumerator GetEnumerator() { return _list.GetEnumerator(); }
            public override int IndexOf(object value) { return _list.IndexOf((DbParameter)value); }
            public override int IndexOf(string parameterName) { return -1; }
            public override void Insert(int index, object value) { _list.Insert(index, (DbParameter)value); }
            public override void Remove(object value) { _list.Remove((DbParameter)value); }
            public override void RemoveAt(int index) { _list.RemoveAt(index); }
            public override void RemoveAt(string parameterName) { }
            protected override DbParameter GetParameter(int index) { return _list[index]; }
            protected override DbParameter GetParameter(string parameterName) { return null; }
            protected override void SetParameter(int index, DbParameter value) { _list[index] = value; }
            protected override void SetParameter(string parameterName, DbParameter value) { }
        }

        private sealed class RecordingParameter : DbParameter
        {
            public override DbType DbType { get; set; }
            public override ParameterDirection Direction { get; set; }
            public override bool IsNullable { get; set; }
            public override string ParameterName { get; set; }
            public override string SourceColumn { get; set; }
            public override object Value { get; set; }
            public override bool SourceColumnNullMapping { get; set; }
            public override int Size { get; set; }
            public override void ResetDbType() { }
        }

        // ── 支持事务的假连接（V73 回归新增，不连真库）──────────────────────

        /// <summary>支持事务的假连接：BeginTransaction 返回可追踪 Commit/Rollback 的假事务，
        /// 命令会回写其被绑定的事务，用于验证 ExecuteBulkInTransaction 的回滚语义与命令绑定。</summary>
        private sealed class TransactionalRecordingConnection : DbConnection
        {
            public readonly List<string> SqlLog = new List<string>();
            public readonly List<TransactionalRecordingCommand> CommandLog = new List<TransactionalRecordingCommand>();
            public int NonQueryResult = 1;
            public bool ThrowOnExecute { get; set; }
            public FakeDbTransaction ActiveTransaction { get; private set; }

            public override string ConnectionString { get; set; }
            public override string Database { get { return "fake"; } }
            public override string DataSource { get { return "fake"; } }
            public override string ServerVersion { get { return "0"; } }
            public override ConnectionState State { get { return ConnectionState.Open; } }
            public override void Open() { }
            public override void Close() { }
            public override void ChangeDatabase(string databaseName) { }
            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
            {
                ActiveTransaction = new FakeDbTransaction(this);
                return ActiveTransaction;
            }
            protected override DbCommand CreateDbCommand()
            {
                TransactionalRecordingCommand cmd = new TransactionalRecordingCommand(this);
                CommandLog.Add(cmd);
                return cmd;
            }
        }

        private sealed class FakeDbTransaction : DbTransaction
        {
            private readonly TransactionalRecordingConnection _owner;
            public FakeDbTransaction(TransactionalRecordingConnection owner) { _owner = owner; }
            public override IsolationLevel IsolationLevel { get { return IsolationLevel.ReadCommitted; } }
            protected override DbConnection DbConnection { get { return _owner; } }
            public bool WasCommitted { get; private set; }
            public bool WasRolledBack { get; private set; }
            public override void Commit() { WasCommitted = true; }
            public override void Rollback() { WasRolledBack = true; }
        }

        private sealed class TransactionalRecordingCommand : DbCommand
        {
            private readonly TransactionalRecordingConnection _owner;
            public TransactionalRecordingCommand(TransactionalRecordingConnection owner) { _owner = owner; }
            public override string CommandText { get; set; }
            public override int CommandTimeout { get; set; }
            public override CommandType CommandType { get; set; }
            public override bool DesignTimeVisible { get; set; }
            public override UpdateRowSource UpdatedRowSource { get; set; }
            protected override DbConnection DbConnection { get { return _owner; } set { } }
            protected override DbParameterCollection DbParameterCollection { get { return new RecordingParams(); } }
            protected override DbTransaction DbTransaction { get; set; }
            public DbTransaction LastCommandTransaction { get { return DbTransaction; } }
            public override void Cancel() { }
            public override int ExecuteNonQuery()
            {
                _owner.SqlLog.Add(CommandText);
                if (_owner.ThrowOnExecute) throw new InvalidOperationException("simulated bulk failure");
                return _owner.NonQueryResult;
            }
            public override object ExecuteScalar() { return null; }
            public override void Prepare() { }
            protected override DbParameter CreateDbParameter() { return new RecordingParameter(); }
            protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) { throw new System.NotSupportedException(); }
        }
    }
}
