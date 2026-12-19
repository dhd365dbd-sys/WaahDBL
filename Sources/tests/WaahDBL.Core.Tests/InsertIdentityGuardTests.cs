using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>自增列显式插值：一律构建期否决，且报文必须给出可操作的手工步骤</b>（V90）。
    /// <para>
    /// 决策背景：经四家主流 ORM 调研（EF Core 官方 backlog 未做、FreeSql 只让 SQL 带值不开开关、
    /// SqlSugar 直接忽略、Hibernate 只能改用 ASSIGNED），<b>没有一家提供安全的自增插值</b>，
    /// 也没有一家处理「计数器推进」。本库据此不提供开关，只把「怎么自己做」写进报文。
    /// </para>
    /// <para>
    /// 这条测试锁的是<b>报文质量</b>：用户被卡住时，报错必须能直接照着做 ——
    /// 只说「本库不代劳」等于没给东西。所以断言里逐个检查五家方言的关键字都在。
    /// </para>
    /// </summary>
    public class InsertIdentityGuardTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 显式列含自增列_构建期否决并给出手工步骤()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    // 抛在 Columns(...) 那一刻（构建期），连 Values 都不用写。
                    db.InsertInto<OrderProbe>().Columns(o => new { o.Id, o.Qty });
                });

                Assert.Equal("INSERT", ex.Feature);
                Assert.Contains("不能包含自增列", ex.Message);

                // ① 为什么不做（给用户判断依据，而不是一句「不支持」）
                Assert.Contains("主流 ORM", ex.Message);

                // ② 开关步骤：SQL Server 是唯一真正需要开关的；其余两家给的是 OVERRIDING SYSTEM VALUE
                Assert.Contains("IDENTITY_INSERT", ex.Message);
                Assert.Contains("OVERRIDING SYSTEM VALUE", ex.Message);

                // ③ 计数器推进（用户最担心的「数据无法区分」）：四家各自的写法都要在
                Assert.Contains("计数器", ex.Message);
                Assert.Contains("DBCC CHECKIDENT", ex.Message);
                Assert.Contains("setval", ex.Message);
                Assert.Contains("AUTO_INCREMENT", ex.Message);

                // ④ 推荐出路永远排第一
                Assert.Contains("去掉该列", ex.Message);

                // 构建期否决 ⇒ 一条 SQL 都不该发
                Assert.Empty(connection.SqlLog);
            }
        }
    }
}
