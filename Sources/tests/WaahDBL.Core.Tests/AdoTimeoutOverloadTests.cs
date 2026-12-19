using System;
using System.Data;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>Ado 三个非泛型超时重载</b>（D334）—— 补「入口级部分覆盖」的最后一格。
    /// <para>
    /// <b>缺口</b>：<c>ExecuteScalar&lt;T&gt;</c> 的超时重载、<c>ExecuteNonQuery</c> 的超时重载
    /// 都有真库断言（<c>25-Ado/06-HelperExtensionsTests</c>），但下面这三个
    /// <b>非泛型</b>重载没有独立用例：
    /// </para>
    /// <list type="bullet">
    /// <item><c>ExecuteScalar(string, int commandTimeout, …)</c>（Ado.cs:432）</item>
    /// <item><c>ExecuteScalarRaw(CommandType, string, int commandTimeout, …)</c>（Ado.cs:529）</item>
    /// <item><c>ExecuteScalarRaw(string, int?)</c> 家族（Ado.cs:538 起）</item>
    /// </list>
    /// <para>
    /// <b>为什么用桩而不是真库</b>：这一位验的是「<c>commandTimeout</c> 参数有没有下传到
    /// <c>DbCommand.CommandTimeout</c>」—— 纯接线问题，<c>FakeConnection.LastCommandTimeout</c>
    /// 能精确断言；真库反而要等 1 秒且只能证明「抛了」。
    /// </para>
    /// </summary>
    public class AdoTimeoutOverloadTests
    {
        private static WaahDBLContext CreateContext(out FakeConnection connection)
        {
            FakeConnection local = new FakeConnection();

            System.Data.DataTable table = new System.Data.DataTable();
            table.Columns.Add("v", typeof(int));
            table.Rows.Add(42);
            local.ReaderResult = table;
            local.ScalarResult = 42;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return local; };

            connection = local;
            return new WaahDBLContext(options);
        }

        /// <summary><c>ExecuteScalar(sql, commandTimeout)</c> 把超时下传。</summary>
        [Fact]
        public void ExecuteScalar_带超时_下传到DbCommand()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                db.Ado.ExecuteScalar("SELECT 1", 7);

                Assert.Equal(7, connection.LastCommandTimeout);
            }
        }

        /// <summary><c>ExecuteScalarRaw(commandType, sql, commandTimeout)</c> 把超时下传。</summary>
        [Fact]
        public void ExecuteScalarRaw_带CommandType与超时_下传到DbCommand()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                db.Ado.ExecuteScalarRaw(CommandType.Text, "SELECT 1", 11);

                Assert.Equal(11, connection.LastCommandTimeout);
            }
        }

        /// <summary><c>ExecuteScalarRaw(sql)</c>（无超时）不设超时 —— 保持驱动默认。</summary>
        [Fact]
        public void ExecuteScalarRaw_不带超时_不下传覆盖值()
        {
            FakeConnection connection;
            using (WaahDBLContext db = CreateContext(out connection))
            {
                db.Ado.ExecuteScalarRaw("SELECT 1");

                // 不设超时时停在 .NET 的默认值 30 秒（不是 0）—— 证明没有硬塞一个别的数。
                Assert.Equal(30, connection.LastCommandTimeout);
            }
        }

        /// <summary>
        /// <b>对照：全局 <c>options.CommandTimeout</c> 与重载参数不冲突</b> ——
        /// 只设全局时，非泛型重载不覆盖它。
        /// </summary>
        [Fact]
        public void 只设全局超时_非泛型重载不覆盖它_对照()
        {
            FakeConnection connection;

            FakeConnection local = new FakeConnection();
            System.Data.DataTable table = new System.Data.DataTable();
            table.Columns.Add("v", typeof(int));
            table.Rows.Add(42);
            local.ReaderResult = table;
            local.ScalarResult = 42;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.CommandTimeout = 12;   // 全局 12 秒
            options.ConnectionFactory = delegate(string cs) { return local; };

            connection = local;
            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.Ado.ExecuteScalarRaw("SELECT 1");

                Assert.Equal(12, connection.LastCommandTimeout);
            }
        }
    }
}
