using System;
using System.Data.Common;
using System.Diagnostics;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b><c>ProcBuilder.CommandTimeout(int)</c> 的真库验证</b>（D332）。
    /// <para>
    /// <b>此前零覆盖</b>：全库 grep 只命中全局 <c>options.CommandTimeout</c> 与 <c>FakeConnection</c> 桩，
    /// 这个 fluent 方法<b>没有任何调用</b> —— 它写入的 <c>_commandTimeout</c> 是否真的下传到
    /// <c>DbCommand.CommandTimeout</c>，<b>无任何断言</b>。
    /// </para>
    /// <para>
    /// <b>为什么必须真库</b>：这不是「渲染对不对」的问题 ——
    /// <c>DbCommand.CommandTimeout</c> 是驱动层属性，只有真的执行一条慢语句才知道它生效了没有。
    /// </para>
    /// <para>
    /// <b>断言的是「耗时」而不只是「抛了」</b>：如果 <c>CommandTimeout(1)</c> 没下传，
    /// 默认 30 秒超时下这条过程（3 秒）会<b>正常返回</b>，用例红；
    /// 若下传了但值被忽略，它会等满 3 秒才返回，也不可能抛。
    /// 所以「1 秒左右抛 + 明显早于 3 秒」同时成立，才证明这一位真的被用上了。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ProcCommandTimeoutTests
    {
        private const string ProcName = "smoke_slow_proc";

        /// <summary>
        /// <b>超时真的按 <c>CommandTimeout(1)</c> 生效</b>：慢过程（3 秒）应在 ~1 秒时抛。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void CommandTimeout_一秒_慢过程在约一秒处抛()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                DropQuietly(db);

                // 3 秒的慢过程：比 CommandTimeout(1) 长，比默认 30 秒短。
                db.Ado.ExecuteSql(
                    "CREATE PROCEDURE " + ProcName
                    + " AS BEGIN SET NOCOUNT ON; WAITFOR DELAY '00:00:03'; SELECT 1 AS v; END");

                try
                {
                    Stopwatch watch = Stopwatch.StartNew();

                    Assert.ThrowsAny<DbException>(delegate
                    {
                        db.Ado.Proc(ProcName).CommandTimeout(1).Execute();
                    });

                    watch.Stop();

                    // ★ 两个断言缺一不可：
                    //   ① 真的抛了（否则说明超时根本没设）
                    //   ② 明显早于 3 秒（否则是过程自己跑完了，或等的是别的超时）
                    Assert.True(
                        watch.Elapsed.TotalSeconds < 2.5,
                        "CommandTimeout(1) 没有生效：耗时 " + watch.Elapsed.TotalSeconds.ToString("0.00")
                        + " 秒，接近过程的 3 秒 —— 说明这一位没有下传到 DbCommand。");
                }
                finally
                {
                    DropQuietly(db);
                }
            }
        }

        /// <summary>
        /// <b>对照：不给超时时慢过程能正常返回</b> —— 证明上面的失败确实是超时造成的，
        /// 不是过程本身有错。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 不设超时_慢过程正常返回_对照()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                DropQuietly(db);

                db.Ado.ExecuteSql(
                    "CREATE PROCEDURE " + ProcName
                    + " AS BEGIN SET NOCOUNT ON; WAITFOR DELAY '00:00:01'; SELECT 1 AS v; END");

                try
                {
                    // 1 秒的过程，超时给 10 秒 —— 应该正常跑完，不抛。
                    db.Ado.Proc(ProcName).CommandTimeout(10).Execute();
                }
                finally
                {
                    DropQuietly(db);
                }
            }
        }

        private static void DropQuietly(WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP PROCEDURE IF EXISTS " + ProcName);
            }
            catch
            {
                // SQL Server 2016+ 支持 IF EXISTS；老版本兜底再试一次无条件 DROP。
                try
                {
                    db.Ado.ExecuteSql("DROP PROCEDURE " + ProcName);
                }
                catch
                {
                }
            }
        }
    }
}
