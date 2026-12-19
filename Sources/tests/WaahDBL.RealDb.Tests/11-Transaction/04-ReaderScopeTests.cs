using System;
using System.Data;
using System.Data.Common;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Transaction
{
    /// <summary>
    /// <b><c>Ado.ExecuteReader</c> 的读器作用域</b>（D258）。
    /// <para>
    /// <b>为什么这条重要</b>：<c>EnsureNoOpenReader</c> 的价值全在「知道有没有读器开着」。
    /// 流式查询（<c>Stream()</c>）早就登记了作用域，而 <c>Ado.ExecuteReader</c> 一直没登记 ——
    /// 于是 <c>using (reader) { db.BeginTransaction(); }</c> 这种写法<b>不会被拦</b>，
    /// 计数恒为 0，守卫形同虚设。到驱动那一层才报错，且报错位置离成因很远。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ReaderScopeTests
    {
        /// <summary>
        /// <b>异步版 <c>ExecuteReaderAsync</c> 同样登记作用域</b>（D260）。
        /// <para>
        /// 这条同时守两件事：① 异步入口存在且可用；② 它与同步版<b>语义一致</b>
        /// —— 读器活着时开事务必须被拒。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async System.Threading.Tasks.Task ExecuteReaderAsync未关闭_开事务被拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string sql = engine == DbEngine.Oracle ? "SELECT 1 FROM dual" : "SELECT 1";

                using (DbDataReader reader = await db.Ado.ExecuteReaderAsync(CommandType.Text, sql))
                {
                    Assert.True(await reader.ReadAsync());

                    Assert.Throws<InvalidOperationException>(delegate { db.BeginTransaction(); });
                }

                using (WaahDBLTransaction transaction = db.BeginTransaction())
                {
                    transaction.Rollback();
                }
            }
        }

        /// <summary>
        /// <b>读器未关时开事务 ⇒ 被守卫拒绝；关掉之后 ⇒ 正常。</b>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteReader未关闭_开事务被拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // Oracle 的 SELECT 必须带 FROM（无表时用 dual）。
                string sql = engine == DbEngine.Oracle ? "SELECT 1 FROM dual" : "SELECT 1";

                using (DbDataReader reader = db.Ado.ExecuteReader(CommandType.Text, sql))
                {
                    Assert.True(reader.Read());

                    // ★ 核心断言：守卫必须看得见这个读器。
                    Assert.Throws<InvalidOperationException>(delegate { db.BeginTransaction(); });
                }

                // 读器释放后，事务恢复可用（作用域在 Close/Dispose 里归零）。
                using (WaahDBLTransaction transaction = db.BeginTransaction())
                {
                    transaction.Rollback();
                }
            }
        }
    }
}
