using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>取模 <c>%</c> 的真库值语义</b>（D331）—— 补「渲染测过、真库零跑」的缺口。
    /// <para>
    /// <b>为什么必须真库</b>：Oracle 没有 <c>%</c> 运算符，渲染层把它展开成
    /// <c>a - b*TRUNC(a / b)</c>。这个展开式<b>看着对</b>（<c>TRUNC</c> 朝零截断 = C# 语义），
    /// 但 <c>MOD</c> 是 <b>FLOOR 语义</b>（<c>MOD(-15,4) = 1</c>，而 <c>-15 % 4 = -3</c>）——
    /// 用错函数就静默算错，而且只在负数上分岔。
    /// </para>
    /// <para>
    /// <b>此前只有渲染断言</b>（<c>33-ModuloRenderingTests</c>）：证明文本是
    /// <c>a - b*TRUNC(a/b)</c>，<b>没有</b>证明数据库算出来是 −3 而不是 1。
    /// 这正是项目铁律「渲染对 ≠ 真跑过」的教科书场景。
    /// </para>
    /// <para>
    /// <b>四种符号组合都要测</b>：C# 的 <c>%</c> 符号随<b>被除数</b>，
    /// 所以 <c>-15 % 4 = -3</c>、<c>15 % -4 = 3</c>。
    /// 只测正数的话，<c>MOD</c> 和 <c>TRUNC</c> 两种实现都会通过。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ModuloValueTests
    {
        /// <summary>
        /// <b>负数取模的符号必须与 C# 一致</b>（五引擎）。
        /// <para>
        /// 用 <c>BusinessEntityId</c>（种子行 id = 1）加常量偏移，构造出
        /// <c>-15</c> 与 <c>15</c> 两组被除数、<c>±4</c> 两组除数。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 取模_负数符号与CSharp一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var row = db.From<Person>()
                    .Where(p => p.BusinessEntityId == 1)
                    .Select(p => new
                    {
                        // 1 - 16 = -15
                        NegByPos = (p.BusinessEntityId - 16) % 4,
                        // 1 + 14 = 15
                        PosByPos = (p.BusinessEntityId + 14) % 4,
                        NegByNeg = (p.BusinessEntityId - 16) % -4,
                        PosByNeg = (p.BusinessEntityId + 14) % -4
                    })
                    .ToList()
                    .Single();

                // C# 语义：符号随被除数。
                Assert.Equal(-3, row.NegByPos);   // -15 %  4 = -3（MOD 会给 1）
                Assert.Equal(3, row.PosByPos);    //  15 %  4 =  3
                Assert.Equal(-3, row.NegByNeg);   // -15 % -4 = -3
                Assert.Equal(3, row.PosByNeg);    //  15 % -4 =  3
            }
        }

        /// <summary>
        /// <b>取模参与 <c>WHERE</c> 时的筛选结果</b> —— 不只是「算出来的值对」，
        /// 还要证明它在谓词里按同一语义筛。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 取模_谓词筛选(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                // 12 行种子，id 1..12：(id - 16) % 4 == -3 的行是 1、5、9（差 4 同行余）。
                long count = db.From<Person>()
                    .Where(p => (p.BusinessEntityId - 16) % 4 == -3)
                    .Count();

                Assert.Equal(3L, count);
            }
        }
    }
}
