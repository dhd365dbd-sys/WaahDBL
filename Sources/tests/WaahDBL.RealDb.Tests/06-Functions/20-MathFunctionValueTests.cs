using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>数学标量函数（D338）</b>：<c>Sqrt</c> / <c>Exp</c> / <c>Log</c> / <c>Sign</c>。
    /// <para>
    /// <b>为什么这四个</b>：它们是「五家都有、语法同形」的交集 —— 不需要降级策略。
    /// <b>但 <c>Log</c> 有个陷阱</b>：<b>同名的函数语义不同</b> ——
    /// </para>
    /// <list type="bullet">
    /// <item>SQL Server / MySQL 的 <c>LOG(x)</c> = <b>自然对数</b>；</item>
    /// <item>PostgreSQL / Oracle / SQLite 的 <c>LOG(x)</c> = <b>以 10 为底</b>，
    /// 自然对数是 <c>LN(x)</c>。</item>
    /// </list>
    /// <para>
    /// 写错不会报错，只会<b>静默算成 log10</b>（<c>Log(2.718…) = 0.434</c> 而不是 <c>1</c>）。
    /// 所以本用例断言的是**数值**，不是 SQL 文本 —— 文本对了值也可能是错的。
    /// </para>
    /// <para>
    /// ★ SQLite 的数学函数（<c>sqrt</c>/<c>exp</c>/<c>ln</c>/<c>sign</c>）需要
    /// <b>3.35+ 且编译时开 <c>SQLITE_ENABLE_MATH_FUNCTIONS</c></b>。
    /// 本用例在 SQLite 上会实测这一点 —— 不满足就红，那是「能力位缺失」而不是用例写错。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class MathFunctionValueTests
    {
        /// <summary>
        /// <b>四个函数的数值正确</b>（五引擎）。
        /// <para>用 <c>BusinessEntityId = 1</c> 造出 <c>Sqrt(16)=4</c>、<c>Sign(-1)=-1</c>。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 数学函数_数值正确(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var row = db.From<Person>()
                    .Where(p => p.BusinessEntityId == 1)
                    .Select(p => new
                    {
                        Root = Sql.Func.Sqrt(p.BusinessEntityId + 15),   // sqrt(16) = 4
                        One = Sql.Func.Exp(0),                            // e^0 = 1
                        Zero = Sql.Func.Log(1),                           // ln(1) = 0
                        Negative = Sql.Func.Sign(p.BusinessEntityId - 2)  // sign(-1) = -1
                    })
                    .ToList()
                    .Single();

                Assert.Equal(4.0, (double)row.Root, 6);
                Assert.Equal(1.0, (double)row.One, 6);
                Assert.Equal(0.0, (double)row.Zero, 6);
                Assert.Equal(-1, row.Negative);
            }
        }

        /// <summary>
        /// <b><c>Log</c> 必须是自然对数，不是 log10</b>。
        /// <para>
        /// <c>Ln(e) = 1</c>，而 <c>Log10(e) ≈ 0.4343</c> —— 两者差得很远，不会误判。
        /// 这一条是这组函数里唯一有**方言语义分岔**的，所以单独钉一次。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Log_是自然对数_不是log10(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                decimal value = db.From<Person>()
                    .Where(p => p.BusinessEntityId == 1)
                    // e = Exp(1) —— 用库自己的 Exp 造，避免硬编码 2.71828 的精度问题。
                    .Select(p => new { V = Sql.Func.Log(Sql.Func.Exp(1)) })
                    .ToList()
                    .Single()
                    .V;

                // ln(e) = 1。若是 log10(e) 会得到 0.4343，差得很远。
                Assert.Equal(1.0, (double)value, 5);
            }
        }

        /// <summary>
        /// <b><c>Sign</c> 的三个取值</b>：负数 -1、零 0、正数 1。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Sign_三个取值(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var row = db.From<Person>()
                    .Where(p => p.BusinessEntityId == 1)
                    .Select(p => new
                    {
                        Neg = Sql.Func.Sign(p.BusinessEntityId - 2),
                        Zero = Sql.Func.Sign(p.BusinessEntityId - 1),
                        Pos = Sql.Func.Sign(p.BusinessEntityId)
                    })
                    .ToList()
                    .Single();

                Assert.Equal(-1, row.Neg);
                Assert.Equal(0, row.Zero);
                Assert.Equal(1, row.Pos);
            }
        }
    }
}
