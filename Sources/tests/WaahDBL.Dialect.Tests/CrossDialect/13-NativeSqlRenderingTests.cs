using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 原生 SQL 与存储过程的跨方言行为（主计划 §5.6）。
    /// </summary>
    public class NativeSqlRenderingTests
    {
        [Fact]
        public void Oracle_占位符_冒号翻译()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 走公开 API 执行原生 SQL，断言命令文本里的 @ 占位符已被翻译为 :（不连真库）。
                db.Ado.ExecuteSql(
                    "UPDATE t SET qty = qty + 1 WHERE sn = @sn",
                    new { sn = "ABC123" });

                Assert.Equal(
                    "UPDATE t SET qty = qty + 1 WHERE sn = :sn",
                    FakeConnection.LastSql);
            }
        }

        [Fact]
        public void Proc_Sqlite_抛异常()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").In("@SN", "abc").Execute();
                });
            }
        }

        [Fact]
        public void Proc_SqlServer_走CommandType存储过程()
        {
            FakeConnection.Reset();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.Ado.Proc("dbo.usp_EMS_BARCODE_MATERIAL_ReWriteBySN_V2DESC")
                    .In("@SN", "SN001")
                    .In("@User", "MES")
                    .Execute();

                // 存储过程不生成 EXEC 文本——走 provider 的 CommandType.StoredProcedure，
                // 命令文本就是过程名本身（provider 负责拼 EXEC/CALL/匿名块）。
                Assert.Equal(
                    "dbo.usp_EMS_BARCODE_MATERIAL_ReWriteBySN_V2DESC",
                    FakeConnection.LastSql);
                Assert.Equal(CommandType.StoredProcedure, FakeConnection.LastCommandType);
            }
        }

        [Fact]
        public void Proc_MySql_Out参数_抛异常()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").In("@SN", "sn").Out<int>("@Ret").ExecuteWithOutput<int>();
                });
            }
        }

        private sealed class FakeConnection : DbConnection
        {
            public static string LastSql { get; set; }
            public static CommandType LastCommandType { get; set; }

            public static void Reset()
            {
                LastSql = null;
                LastCommandType = CommandType.Text;
            }

            public override string ConnectionString { get; set; }
            public override string Database { get { return "fake"; } }
            public override string DataSource { get { return "fake"; } }
            public override string ServerVersion { get { return "0"; } }
            public override ConnectionState State { get { return ConnectionState.Open; } }
            public override void Open() { }
            public override void Close() { }
            public override void ChangeDatabase(string databaseName) { }
            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) { return null; }
            protected override DbCommand CreateDbCommand() { return new FakeCommand(); }
        }

        private sealed class FakeCommand : DbCommand
        {
            public override string CommandText { get; set; }
            public override int CommandTimeout { get; set; }
            public override CommandType CommandType { get; set; }
            public override bool DesignTimeVisible { get; set; }
            public override UpdateRowSource UpdatedRowSource { get; set; }
            protected override DbConnection DbConnection { get { return null; } set { } }
            protected override DbParameterCollection DbParameterCollection { get { return new FakeParamCollection(); } }
            protected override DbTransaction DbTransaction { get { return null; } set { } }
            public override void Cancel() { }
            public override int ExecuteNonQuery()
            {
                FakeConnection.LastSql = CommandText;
                FakeConnection.LastCommandType = CommandType;
                return 0;
            }
            public override object ExecuteScalar() { return null; }
            public override void Prepare() { }
            protected override DbParameter CreateDbParameter() { return new FakeParameter(); }
            protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) { throw new System.NotSupportedException(); }
        }

        private sealed class FakeParamCollection : DbParameterCollection
        {
            public override int Count { get { return 0; } }
            public override object SyncRoot { get { return this; } }
            public override int Add(object value) { return 0; }
            public override void AddRange(Array values) { }
            public override void Clear() { }
            public override bool Contains(object value) { return false; }
            public override bool Contains(string value) { return false; }
            public override void CopyTo(Array array, int index) { }
            public override System.Collections.IEnumerator GetEnumerator() { return new object[0].GetEnumerator(); }
            public override int IndexOf(object value) { return -1; }
            public override int IndexOf(string parameterName) { return -1; }
            public override void Insert(int index, object value) { }
            public override void Remove(object value) { }
            public override void RemoveAt(int index) { }
            public override void RemoveAt(string parameterName) { }
            protected override DbParameter GetParameter(int index) { return null; }
            protected override DbParameter GetParameter(string parameterName) { return null; }
            protected override void SetParameter(int index, DbParameter value) { }
            protected override void SetParameter(string parameterName, DbParameter value) { }
        }

        private sealed class FakeParameter : DbParameter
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
    }
}
