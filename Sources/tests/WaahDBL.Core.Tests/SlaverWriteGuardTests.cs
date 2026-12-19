using System;
using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>写出口不得带 <c>UseSlaver()</c></b>（B47 / D325）。
    /// <para>
    /// <b>缺陷</b>：<c>PlanConnection</c> 的 ③ 级（显式覆盖）优先于 ④ 级（语句类别），
    /// 而 <c>PlanOverride</c> 对「副本」一律返回<b>只读</b>连接 —— 它<b>不看 kind</b>。
    /// 于是 <c>db.UseSlaver().Ado.ExecuteSql("UPDATE …")</c> 把写发到副本：
    /// 真物理副本报「只读事务」，<b>可写副本 / 读写分离代理上则静默写进另一个库</b>。
    /// </para>
    /// <para>
    /// <b>为什么在出口层拦而不是 PlanConnection</b>：Ado 的所有出口都报
    /// <c>SqlStatementKind.Unknown</c>，而 Unknown 必须映射成 Write（保守）。
    /// 若在 ③ 级按 kind 拦，会把 <c>UseSlaver().Ado.ExecuteReader("SELECT")</c>
    /// 这种<b>正确的读副本用法</b>一起误伤 —— 所以只拦「明确是写」的那几个 API。
    /// </para>
    /// </summary>
    public class SlaverWriteGuardTests
    {
        private const string Main = "main-connection";
        private const string Replica = "replica-connection";

        private static WaahDBLContext CreateRouted()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = Main;
            options.ReadConnectionString = Replica;
            options.ConnectionFactory = delegate(string cs)
            {
                System.Data.DataTable table = new System.Data.DataTable();
                table.Columns.Add("Id", typeof(int));
                return new FakeConnection { ReaderResult = table };
            };

            return new WaahDBLContext(options);
        }

        /// <summary><b><c>UseSlaver().Ado.ExecuteNonQuery</c> 必须抛</b>（它是明确的写语义）。</summary>
        [Fact]
        public void UseSlaver_ExecuteNonQuery_抛()
        {
            using (WaahDBLContext db = CreateRouted())
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.UseSlaver().Ado.ExecuteNonQuery("DELETE FROM t WHERE id = 1");
                });

                Assert.Contains("UseMaster", ex.Message);
            }
        }

        /// <summary>
        /// <b><c>ExecuteSql</c> 不拦</b>（B47 / D325 的有意取舍）。
        /// <para>
        /// <c>ExecuteSql</c> 的语义是「执行任意 SQL」，它跑 <c>SELECT</c> 是读副本的合法用法
        /// （既有用例 <c>RouteOverrideScopeTests</c> 正是这么用的）。按首关键字猜读写违反 P-05
        /// —— 猜成「读」就是写落副本，属于「写错数据」而不是「丢性能」。
        /// 所以这里钉住的是「不拦」这个决定，而不是「应该拦」。
        /// </para>
        /// </summary>
        [Fact]
        public void UseSlaver_ExecuteSql不拦_读副本是合法用法()
        {
            using (WaahDBLContext db = CreateRouted())
            {
                // 不抛即可（本用例只锁「不拦」这条决定；路由去向由 RouteOverrideScopeTests 覆盖）。
                db.UseSlaver().Ado.ExecuteSql("SELECT 1");
            }
        }

        /// <summary>
        /// <b>对照：<c>UseSlaver().Ado.ExecuteReader("SELECT …")</c> 不受影响</b>。
        /// <para>
        /// 这条是防「一刀切」—— 读副本正是 <c>UseSlaver()</c> 存在的理由，
        /// 拦写不能把读一起拦了。
        /// </para>
        /// </summary>
        [Fact]
        public void UseSlaver_ExecuteReader读语句_正常走副本()
        {
            List<string> seen = new List<string>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = Main;
            options.ReadConnectionString = Replica;
            options.ConnectionFactory = delegate(string cs)
            {
                seen.Add(cs);
                System.Data.DataTable table = new System.Data.DataTable();
                table.Columns.Add("Id", typeof(int));
                return new FakeConnection { ReaderResult = table };
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                using (System.Data.Common.DbDataReader reader = db.UseSlaver().Ado.ExecuteReader("SELECT Id FROM t"))
                {
                    while (reader.Read())
                    {
                    }
                }

                Assert.Contains(Replica, seen);
                Assert.DoesNotContain(Main, seen);
            }
        }

        /// <summary><b>对照：<c>UseMaster()</c> + 写仍然可用</b>（修不能把正确用法拦掉）。</summary>
        [Fact]
        public void UseMaster_写语句_正常执行()
        {
            List<string> seen = new List<string>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = Main;
            options.ReadConnectionString = Replica;
            options.ConnectionFactory = delegate(string cs)
            {
                seen.Add(cs);
                return new FakeConnection { NonQueryResult = 1 };
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                int affected = db.UseMaster().Ado.ExecuteSql("UPDATE orders SET status = 'X' WHERE id = 1");

                Assert.Equal(1, affected);
                Assert.Contains(Main, seen);
                Assert.DoesNotContain(Replica, seen);
            }
        }
    }
}
