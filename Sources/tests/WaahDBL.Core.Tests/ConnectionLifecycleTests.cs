using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>连接获取的生命周期</b>（V90 隐性问题扫描）。
    /// <para>
    /// <b>此前是什么样</b>：<c>EnsureConnection</c> 里 <c>created.Open()</c> 是<b>裸调用</b> ——
    /// 认证失败 / 网络不通 / 库不存在时，异常照抛，但那个<b>已经造出来的连接对象没人释放</b>：
    /// 它还没挂到 <c>_connection</c> 上，<c>Dispose</c> 也走不到它。
    /// </para>
    /// <para>
    /// 后果不是"泄漏一个对象"这么轻：驱动在 <c>Open()</c> 里已经把连接池槽位占上了，
    /// 池化连接的回收要等<b>终结器</b>而不是 <c>Dispose</c> ⇒ 重试登录的场景
    /// （配置错密码、库还没建好、网络抖动）会持续堆积池槽位，最终连正确密码也连不上。
    /// </para>
    /// <para>
    /// <b>同类已修的一处</b>：D164 的版本门禁分支早就是 <c>catch { created.Dispose(); throw; }</c>，
    /// 只有 <c>Open()</c> 这条漏了 —— 同一个方法里两种风格，说明是漏写而不是取舍。
    /// </para>
    /// </summary>
    public class ConnectionLifecycleTests
    {
        /// <summary>打开失败时：异常照抛，但连接必须已被释放。</summary>
        [Fact]
        public void 打开失败_连接被释放_异常照抛()
        {
            ThrowingConnection connection = new ThrowingConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.From<OrderProbe>().ToList();
                });

                Assert.Contains("登录失败", ex.Message);
            }

            Assert.True(connection.IsDisposed, "Open() 失败的连接必须被 Dispose，否则池槽位要等终结器才回收。");
        }

        /// <summary>打开失败后不把半成品挂上去：下一次调用会重新走工厂（而不是拿到一个坏连接）。</summary>
        [Fact]
        public void 打开失败_不会留下半成品连接()
        {
            int created = 0;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs)
            {
                created++;
                return new ThrowingConnection();
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<OrderProbe>().ToList(); });
                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<OrderProbe>().ToList(); });

                // 每次都重新造：证明失败的那次没有被缓存成 _connection。
                Assert.Equal(2, created);
            }
        }

        /// <summary>
        /// <b>连接被驱动关掉后，下一次查询必须自愈重建</b>（E3）。
        /// <para>
        /// <b>修之前</b>：<c>EnsureConnection</c> 只看 <c>_connection != null</c> 就返回，
        /// <b>不检查 <c>State</c></b>。驱动因致命错误关闭连接后（服务端踢连接 / 池回收 / 网络断），
        /// 之后每一条查询都在「连接已关闭」上失败，而库里<b>没有任何自愈路径</b> ——
        /// 唯一出路是 Dispose 整个 Context 重建（长生命周期应用里等于丢掉了所有本地状态）。
        /// </para>
        /// <para>
        /// 断言的是<b>行为</b>而不是「查询没抛」：假连接即使 <c>State</c> 是 Closed 也照样返回数据，
        /// 只断言结果等于什么都没验证。必须看 <c>created.Count</c>（真的造了新对象）
        /// 与旧对象的 <c>DisposeCount</c>（旧连接被释放，不是只丢引用）。
        /// </para>
        /// </summary>
        [Fact]
        public void 连接被关闭_下次查询自动重建()
        {
            List<FakeConnection> created = new List<FakeConnection>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                created.Add(connection);
                return connection;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.From<OrderProbe>().ToList();
                Assert.Single(created);

                // 模拟驱动把连接关掉（不是 Dispose，只是关了 —— 对象还在，State 变 Closed）。
                created[0].Kick();

                db.From<OrderProbe>().ToList();

                Assert.Equal(2, created.Count);          // 真的重建了，不是复用坏连接
                Assert.Equal(1, created[0].DisposeCount); // 旧连接被释放，不是只丢引用
                Assert.Equal(1, created[1].OpenCount);    // 新连接被打开过
            }
        }

        /// <summary>
        /// <b>重建只发生一次</b>：自愈后状态恢复 Open，不会每次查询都重造连接。
        /// <para>
        /// 这条防的是「判断写反」这类回归：例如把条件写成 <c>state != Closed</c> 就会不停重建，
        /// 而单次自愈的用例仍然是绿的（它只跑了一次后续查询）。
        /// </para>
        /// </summary>
        [Fact]
        public void 连接重建后_后续查询不再重复重建()
        {
            List<FakeConnection> created = new List<FakeConnection>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                created.Add(connection);
                return connection;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.From<OrderProbe>().ToList();
                created[0].Kick();

                db.From<OrderProbe>().ToList();
                db.From<OrderProbe>().ToList();
                db.From<OrderProbe>().ToList();

                Assert.Equal(2, created.Count);
            }
        }

        /// <summary>
        /// <b>有活动事务时不重建</b>（E3 刻意划的边界）。
        /// <para>
        /// 事务绑在具体连接上，换新连接<b>接不回来</b>；此时重建只会把
        /// 「连接已关闭」换成一条更难懂的错，甚至让人误以为事务还在。
        /// 让它如实失败、由调用方回滚重来，比「看起来自愈了、事务其实没了」安全得多。
        /// </para>
        /// </summary>
        [Fact]
        public void 连接已关闭但在事务中_不重建()
        {
            List<FakeConnection> created = new List<FakeConnection>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                created.Add(connection);
                return connection;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.From<OrderProbe>().ToList();
                Assert.Single(created);

                using (WaahDBL.Execution.WaahDBLTransaction transaction = db.BeginTransaction())
                {
                    created[0].Kick();

                    db.From<OrderProbe>().ToList();

                    // 没有造新连接：事务期内的 Closed 不触发自愈。
                    Assert.Single(created);
                }
            }
        }

        /// <summary>
        /// <b><c>Broken</c> 刻意不自愈</b>（E3 刻意划的第二条边界）。
        /// <para>
        /// <c>Broken</c> 在 ADO.NET 里语义模糊：有的驱动从不返回它，有的返回后连接仍可继续用。
        /// 自动重建可能把「连接正在被污染 / 事务状态已不可知」这类真实问题<b>掩盖</b>掉。
        /// 只自愈 <c>Closed</c>（明确的终态），其余一律如实暴露。
        /// </para>
        /// </summary>
        [Fact]
        public void 连接处于Broken_刻意不自愈()
        {
            List<FakeConnection> created = new List<FakeConnection>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                created.Add(connection);
                return connection;
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.From<OrderProbe>().ToList();
                created[0].Break();

                db.From<OrderProbe>().ToList();

                Assert.Single(created);
                Assert.Equal(1, created[0].OpenCount);
            }
        }

        private sealed class ThrowingConnection : DbConnection
        {
            private ConnectionState _state = ConnectionState.Closed;

            internal bool IsDisposed { get; private set; }

            public override string ConnectionString { get; set; }

            public override string Database
            {
                get { return "fake"; }
            }

            public override string DataSource
            {
                get { return "fake"; }
            }

            public override string ServerVersion
            {
                get { return "16.0"; }
            }

            public override ConnectionState State
            {
                get { return _state; }
            }

            public override void Open()
            {
                // 模拟「认证失败」：驱动在 Open 内部已经向池要了一个物理连接。
                throw new InvalidOperationException("登录失败：用户名或密码不正确。");
            }

            public override void Close()
            {
                _state = ConnectionState.Closed;
            }

            public override void ChangeDatabase(string databaseName)
            {
                throw new System.NotSupportedException();
            }

            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
            {
                throw new System.NotSupportedException();
            }

            protected override DbCommand CreateDbCommand()
            {
                throw new System.NotSupportedException();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    IsDisposed = true;
                }

                base.Dispose(disposing);
            }
        }
    }
}
