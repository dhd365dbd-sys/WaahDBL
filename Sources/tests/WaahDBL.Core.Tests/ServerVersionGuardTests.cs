using System;
using WaahDBL.Expressions;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 连接期服务端版本门禁（D164）。
    /// <para>
    /// <b>它防的是什么</b>：SQL Server 的分页统一渲染成 <c>OFFSET … FETCH</c>（2012+）。
    /// 本库不生成 <c>ROW_NUMBER()</c> 回退 —— 那要把整条查询再包一层派生表并伪造排序列。
    /// 所以连到 2012 之前的实例时，必须在<b>连接期</b>给出说人话的异常，
    /// 而不是让用户拿到一条语法错的 SQL 去数据库端猜。
    /// </para>
    /// <para>
    /// <b>三条边界</b>：低于 ⇒ 抛；达到 ⇒ 放行；版本串解析不出来 ⇒ <b>放行</b>
    /// （驱动格式各异，一道防误杀的门禁不该因为串长得奇怪就拦下正常环境）。
    /// </para>
    /// </summary>
    public class ServerVersionGuardTests
    {
        private static readonly Version Minimum = new Version(11, 0);

        private static FakeConnection Connection(string serverVersion)
        {
            return new FakeConnection { ServerVersionValue = serverVersion };
        }

        [Fact]
        public void 低于最低版本_抛且报文说清原因()
        {
            using (FakeConnection connection = Connection("10.50.4000"))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(
                    () => ServerVersionGuard.RequireCore(connection, "SqlServer", Minimum, "分页需要 OFFSET … FETCH"));

                Assert.Contains("10.50.4000", error.Message);
                Assert.Contains("11.0", error.Message);
                // 报文必须点明「不生成 ROW_NUMBER 回退」—— 那是用户最可能追问的点。
                Assert.Contains("ROW_NUMBER", error.Message);
            }
        }

        [Fact]
        public void 达到最低版本_放行()
        {
            using (FakeConnection connection = Connection("16.00.1000"))
            {
                ServerVersionGuard.RequireCore(connection, "SqlServer", Minimum, null);
            }
        }

        [Fact]
        public void 恰好等于最低版本_放行()
        {
            using (FakeConnection connection = Connection("11.0.0"))
            {
                ServerVersionGuard.RequireCore(connection, "SqlServer", Minimum, null);
            }
        }

        [Fact]
        public void 版本串解析不出_放行而不是误杀()
        {
            using (FakeConnection connection = Connection("not-a-version"))
            {
                ServerVersionGuard.RequireCore(connection, "SqlServer", Minimum, null);
            }

            using (FakeConnection connection = Connection(""))
            {
                ServerVersionGuard.RequireCore(connection, "SqlServer", Minimum, null);
            }
        }

        [Fact]
        public void 未声明最低版本_不检查()
        {
            using (FakeConnection connection = Connection("1.0"))
            {
                // minimum = null ⇒ 不限制（其余四家都没有这个方法该管的东西）。
                ServerVersionGuard.RequireCore(connection, "PostgreSQL", null, null);
            }
        }

        /// <summary>
        /// <b>门禁只在连接打开时跑</b>：<c>ToRendered()</c> 不连库、不受版本影响 ——
        /// 否则「同一段代码在不同实例上渲染出不同 SQL」，文本断言与缓存全会漂。
        /// 这条用「低版本连接 + 纯渲染」验证：渲染成功，且没有碰过连接。
        /// </summary>
        [Fact]
        public void 纯渲染不触发版本门禁()
        {
            FakeConnection connection = Connection("10.50.4000");

            using (WaahDBLContext db = new WaahDBLContext(new WaahDBLOptions
            {
                Dialect = new TestDialect(),
                ConnectionString = "fake",
                ConnectionFactory = delegate { return connection; }
            }))
            {
                string sql = db.From<OrderProbe>().Select(o => o.Id).Take(2).ToRendered().Sql;

                Assert.Contains("LIMIT 2", sql);
                Assert.Empty(connection.SqlLog);
            }
        }
    }
}
