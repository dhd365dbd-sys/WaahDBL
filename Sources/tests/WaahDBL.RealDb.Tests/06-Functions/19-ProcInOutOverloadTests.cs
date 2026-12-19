using System;
using System.Data;
using System.Data.Common;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b><c>ProcBuilder.InOut(name, value, DbType, size?)</c> 4 参重载的真库用例</b>（D333）。
    /// <para>
    /// <b>缺口</b>：<c>Core.Tests/ProcParameterDeclarationTests</c> 覆盖了 2 参、3 参与 <c>null</c> 否决，
    /// 但<b>显式声明 <c>DbType</c></b> 的 4 参重载没有独立用例 ——
    /// 它在 <c>ProcBuilder.cs:144</c>，走的是同一个 <c>InOutCore</c>，
    /// 但「共享路径」不等于「这条重载的参数真被声明成 OUT」。
    /// </para>
    /// <para>
    /// <b>为什么必须真库</b>：OUT 参数是否真的绑上，只有驱动说了算 ——
    /// <c>DbType</c> 写错时 SQL Server 会报「参数不是 OUTPUT 参数」，
    /// 而 <c>FakeConnection</c> 永远不会发现。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ProcInOutOverloadTests
    {
        private const string ProcName = "smoke_inout_proc";

        /// <summary>
        /// <b>4 参重载（显式 <c>DbType</c>）声明的 OUT 参数能读回值</b>：过程把入参 ×2。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void InOut_显式DbType_能读回输出值()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                DropQuietly(db);

                db.Ado.ExecuteSql(
                    "CREATE PROCEDURE " + ProcName + " @x int OUTPUT"
                    + " AS BEGIN SET NOCOUNT ON; SET @x = @x * 2; END");

                try
                {
                    int result = db.Ado.Proc(ProcName)
                        .InOut("x", 5, DbType.Int32)
                        .ExecuteWithOutput<int>("x");

                    Assert.Equal(10, result);
                }
                finally
                {
                    DropQuietly(db);
                }
            }
        }

        /// <summary>
        /// <b>4 参重载的 <c>size</c> 变体</b>（字符串 + 显式长度）：
        /// 过程把入参前后加标记，证明 <c>size</c> 被正确声明（长度不够会被截断或报错）。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void InOut_显式DbType加size_字符串参数可用()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                DropQuietly(db);

                db.Ado.ExecuteSql(
                    "CREATE PROCEDURE " + ProcName + " @s nvarchar(50) OUTPUT"
                    + " AS BEGIN SET NOCOUNT ON; SET @s = '[' + @s + ']'; END");

                try
                {
                    string result = db.Ado.Proc(ProcName)
                        .InOut("s", "abc", DbType.String, 50)
                        .ExecuteWithOutput<string>("s");

                    Assert.Equal("[abc]", result);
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
