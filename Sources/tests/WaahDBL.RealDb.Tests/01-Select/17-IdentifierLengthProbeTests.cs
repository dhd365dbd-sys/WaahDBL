using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>Oracle 的标识符长度上限：带引号 vs 不带引号</b>（探针用例）。
    /// <para>
    /// <b>问题</b>：<c>OracleDialect.MaxIdentifierLength = 30</c>（<b>不带引号</b>标识符的上限，
    /// 12.2 之前），但本库的列别名一律<b>带引号</b>渲染（<c>"别名"</c>）——
    /// 而 Oracle 12.2+ 的带引号标识符上限是 <b>128</b>。
    /// 于是 31–128 字符的列别名被无谓改写成 <c>C01/C02</c>，用户看到的列名不是自己写的。
    /// </para>
    /// <para>
    /// <b>这条用例的作用</b>：把「Oracle 到底接不接受 40 字符的带引号别名」变成<b>事实</b>，
    /// 而不是从文档推断。它是改 <c>MaxIdentifierLength</c> 之前必须先有的证据。
    /// </para>
    /// </summary>
    public class IdentifierLengthProbeTests
    {
        /// <summary>
        /// <b>40 字符的带引号别名，Oracle 直接接受</b>（远低于直传上限 30 的两倍）。
        /// <para>若这条绿 ⇒「30」这个位对**列别名**是过严的，需要拆成两位。</para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_带引号别名40字符_可用()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                string alias = new string('a', 40);

                // 不带引号会 ORA-00972（30 字节），带引号则到 128。
                db.Ado.ExecuteSql("SELECT 1 AS \"" + alias + "\" FROM dual");
            }
        }

        /// <summary>
        /// <b>130 字符的带引号别名 ⇒ 应被库拒绝</b>（超过 128）。
        /// <para>
        /// 这条守的是「拆位时不要把上限拆成无限」—— 128 仍然是硬约束，
        /// 只是它作用在**带引号**那一侧。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_带引号别名130字符_被拒()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Oracle))
            {
                string alias = new string('a', 130);

                Assert.ThrowsAny<System.Exception>(delegate
                {
                    db.Ado.ExecuteSql("SELECT 1 AS \"" + alias + "\" FROM dual");
                });
            }
        }
    }
}
