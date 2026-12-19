using System;
using System.Data;
using System.Data.Common;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Connection
{
    /// <summary>
    /// <b>连接被驱动关闭后自动重建</b>（E3 的真库验证）。
    /// <para>
    /// <b>为什么这条必须上真库</b>：核心层的用例用的是假连接，它验证的是「我们的判断逻辑」；
    /// 而 E3 依赖一个<b>驱动行为假设</b> —— 「连接被关掉之后 <c>State</c> 读出来是
    /// <see cref="ConnectionState.Closed"/>」。这个假设如果对某个驱动不成立
    /// （例如它把状态留在 Open，或直接抛异常），自愈就永远不会触发，
    /// 而假连接上一切正常。所以要在真驱动上把这条断言做出来。
    /// </para>
    /// <para>
    /// <b>怎么造「僵尸连接」</b>：不 Dispose，只 <c>Close()</c> ——
    /// 对象还在、字段还在，但底层连接已经归还。
    /// 这正是服务端踢连接 / 池回收 / 网络断之后的样子。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ConnectionSelfHealTests
    {
        /// <summary>
        /// <b>连接被关闭后，下一次查询必须自愈</b>。
        /// <para>
        /// 修之前：<c>EnsureConnection</c> 只看 <c>_connection != null</c>，
        /// 于是第二次查询会拿着已关闭的连接去执行，报「连接已关闭」且无法恢复。
        /// </para>
        /// <para>
        /// 断言三件事：① 关闭后 <c>State</c> 真的是 <c>Closed</c>（驱动行为假设成立）；
        /// ② 后续查询不抛且结果与前一次一致（自愈真的发生，且连的是同一个库）；
        /// ③ 旧连接已被释放（由核心层用例覆盖，这里不重复）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 连接被关闭后_查询仍能继续()
        {
            DbEngine engine = DbEngine.SqlServer;
            DbConnection captured = null;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine, delegate(WaahDBLOptions options)
            {
                // 包一层工厂只为「拿到连接引用」；行为与不包完全一致。
                Func<string, DbConnection> inner = options.ConnectionFactory;
                options.ConnectionFactory = delegate(string cs)
                {
                    DbConnection connection = inner(cs);
                    captured = connection;
                    return connection;
                };
            }))
            {
                RealDbScratch.EnsureExists(engine, db);

                try
                {
                    long first = db.From<Scratch>().Count();

                    Assert.NotNull(captured);
                    Assert.Equal(ConnectionState.Open, captured.State);

                    // 模拟驱动因致命错误把连接关掉：对象还在，底层连接已归还。
                    captured.Close();
                    Assert.Equal(ConnectionState.Closed, captured.State);

                    // E3：应当重建并继续，而不是在「连接已关闭」上失败。
                    long second = db.From<Scratch>().Count();

                    Assert.Equal(first, second);
                    Assert.Equal(ConnectionState.Open, captured.State);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
