using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>Ado 读器路径的三个资源/异步缺陷</b>（B38–B40 / D317）。
    /// <para>共同根因：<c>OutputParameterReader</c> 是「只补了同步那一半」的装饰器 ——</para>
    /// <list type="bullet">
    /// <item><b>B38</b>：不释放持有的 <c>DbCommand</c>（成功路径没有 using，命令无人认领）；</item>
    /// <item><b>B39</b>：不重写 <c>ReadAsync</c> / <c>DisposeAsync</c> ⇒ 调方的异步调用退化成同步（D240 在第二层重演）；</item>
    /// <item><b>B40</b>：<c>ExecuteXmlReader</c> 不登记读器作用域 ⇒ <c>EnsureNoOpenReader</c> 对 XML 路径失效。</item>
    /// </list>
    /// </summary>
    public class AdoReaderResourceTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>B38：成功取读器、关闭后命令必须释放</b>。
        /// <para>
        /// 修前 <c>CommandDisposeCount == 0</c>：<c>ExecuteReader</c> 把命令交给装饰器后就不管了，
        /// 而装饰器只转发读器、不碰命令 ⇒ 每条成功路径泄漏一个 <c>DbCommand</c>
        /// （附带参数集合与连接句柄）。失败路径反而是释放的 —— 说明作者知道要放，只是漏了这一支。
        /// </para>
        /// </summary>
        [Fact]
        public void 成功取读器_关闭后命令必须释放()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (DbDataReader reader = db.Ado.ExecuteReader("SELECT id FROM t"))
                {
                    Assert.True(reader.Read());
                }

                Assert.Equal(1, connection.CommandDisposeCount);
            }
        }

        /// <summary>
        /// <b>B39：<c>await reader.DisposeAsync()</c> 必须真的走异步释放</b>。
        /// <para>
        /// 修前：外层装饰器没重写 <c>DisposeAsync</c> ⇒ 基类默认「调同步 Dispose + 返回已完成 ValueTask」，
        /// 于是内层的异步释放链<b>整条被跳过</b>（<c>CommandAsyncDisposeCount</c> 为 0）。
        /// </para>
        /// </summary>
        [Fact]
        public async Task 异步释放读器_装饰器自己重写了DisposeAsync()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                DbDataReader reader = await db.Ado.ExecuteReaderAsync(
                    "SELECT id FROM t", CancellationToken.None);

                // ★ 判据是「谁声明了这个方法」：
                //   修前装饰器没重写 ⇒ `DeclaringType` 是 `DbDataReader`（基类默认实现 =
                //   「调同步 Dispose + 返回已完成 ValueTask」）⇒ 内层的异步释放链整条被跳过。
                //   修后 ⇒ `DeclaringType` 是 `OutputParameterReader` 自己。
                //
                //   为什么不用「内层计数」：`DataTableReader` 是 sealed、无法继承打点，
                //   而写一个完整的 `DbDataReader` 转发壳（~60 行）只为一个断言不划算。
                //   结构性断言在这里同样精确 —— 它咬住的正是「有没有重写」这个事实。
                System.Reflection.MethodInfo disposeAsync = reader.GetType().GetMethod("DisposeAsync");
                Assert.NotNull(disposeAsync);
                Assert.Equal("OutputParameterReader", disposeAsync.DeclaringType.Name);

                System.Reflection.MethodInfo readAsync = reader.GetType().GetMethod(
                    "ReadAsync", new Type[] { typeof(CancellationToken) });
                Assert.NotNull(readAsync);
                Assert.Equal("OutputParameterReader", readAsync.DeclaringType.Name);

                await reader.DisposeAsync();
            }
        }

        /// <summary>
        /// <b>B39：<c>ReadAsync</c> 必须转发到内层</b>（否则每一行都退化成同步读 + 多分配一个 Task）。
        /// <para>用 <see cref="Assert.True(reader.ReadAsync())"/> 只验证它能正常返回；</para>
        /// </summary>
        [Fact]
        public async Task 异步读行_正常返回()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                DbDataReader reader = await db.Ado.ExecuteReaderAsync(
                    "SELECT id FROM t", CancellationToken.None);

                Assert.True(await reader.ReadAsync(CancellationToken.None));
                await reader.DisposeAsync();
            }
        }

        /// <summary>
        /// <b>B40：XML 读器存活期间，开事务必须被 <c>EnsureNoOpenReader</c> 拦下</b>。
        /// <para>
        /// 修前 XML 路径没登记作用域 ⇒ 守卫看不见这个读器：
        /// 真驱动上要么在事务处报一个离成因很远的错，要么静默放行。
        /// </para>
        /// <para>★ 只有 SQL Server 支持 XML 读器；替身用 <see cref="XmlCapableDialect"/>。</para>
        /// </summary>
        [Fact]
        public void XML读器未关闭_开事务被拦()
        {
            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new XmlCapableDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                using (System.Xml.XmlReader xml = db.Ado.ExecuteXmlReader("SELECT x FOR XML AUTO"))
                {
                    // EnsureNoOpenReader 抛的是 InvalidOperationException（状态错误，不是能力缺失）。
                    InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                    {
                        using (Execution.WaahDBLTransaction tx = db.BeginTransaction())
                        {
                        }
                    });

                    Assert.Contains("读器", ex.Message);
                }
            }
        }

        private static DataTable BuildTable()
        {
            DataTable table = new DataTable();
            table.Columns.Add("id", typeof(int));
            table.Rows.Add(1);
            return table;
        }

        /// <summary>
        /// <b>B43：异步释放读器时，命令也必须走 <c>DisposeAsync</c></b>。
        /// <para>
        /// 这是 D317 修 B38 时<b>引入的回归</b>（P37 重演）：把命令释放写进了共用的
        /// <c>Complete()</c>，于是 <c>await reader.DisposeAsync()</c> 里也是同步 <c>Dispose()</c> ——
        /// 内层读器已经 <c>await _inner.DisposeAsync()</c> 了，命令那一格却退回同步。
        /// 修法：命令释放从 <c>Complete()</c> 拆成 <c>ReleaseCommand</c> / <c>ReleaseCommandAsync</c> 一对。
        /// </para>
        /// <para>判据用两个独立计数：异步释放只加 <c>CommandAsyncDisposeCount</c>，同步只加 <c>CommandDisposeCount</c>。</para>
        /// </summary>
        [Fact]
        public async Task 异步释放读器_命令也走DisposeAsync()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                DbDataReader reader = await db.Ado.ExecuteReaderAsync(
                    "SELECT id FROM t", CancellationToken.None);

                await reader.DisposeAsync();

                // ★ 只断言「走了 DisposeAsync」：
                //   `DbCommand.DisposeAsync()` 的基类实现内部仍会调用同步 `Dispose()`
                //   ⇒ `CommandDisposeCount` 也会 +1（这是 .NET 的默认行为，不是缺陷）。
                //   关键区别在修前：那时**只有**同步计数 +1、异步计数恒 0。
                Assert.Equal(1, connection.CommandAsyncDisposeCount);
            }
        }

        /// <summary>支持 XML 命令的替身方言（其余四家按能力位拒绝，见 <c>IXmlCommandDialect</c>）。</summary>
        private sealed class XmlCapableDialect : TestDialect, IXmlCommandDialect
        {
            public System.Xml.XmlReader ExecuteXmlReader(DbCommand command)
            {
                // 返回一个「已读完」的 XML 读器：本用例只关心作用域，不关心内容。
                return System.Xml.XmlReader.Create(new System.IO.StringReader("<r><x>1</x></r>"));
            }
        }
    }
}
