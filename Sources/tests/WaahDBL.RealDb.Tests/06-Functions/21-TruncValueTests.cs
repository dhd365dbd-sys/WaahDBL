using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>数值截断 <c>TRUNC</c>（D339）</b>—— 五家写法完全不同，SQLite 靠展开。
    /// <para>
    /// <b>五家的实现</b>：
    /// SQL Server <c>ROUND(x, n, 1)</c>（第三参非零 = 截断）、
    /// PostgreSQL / Oracle <c>TRUNC(x, n)</c>、
    /// MySQL <c>TRUNCATE(x, n)</c>、
    /// <b>SQLite 没有这个函数</b> ⇒ <c>CAST(x*10^n AS INTEGER)/10^n</c>。
    /// </para>
    /// <para>
    /// <b>为什么必须真库</b>：这个函数的方言差异是**语义级**的 ——
    /// SQL Server 用 <c>ROUND</c> 的第三参模拟，写错就变成四舍五入；
    /// SQLite 的 <c>CAST</c> 展开依赖「浮点乘 10^n 再朝零取整」，精度边界只有真库能暴露。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TruncValueTests
    {
        /// <summary>
        /// <b>截断朝零，不是四舍五入</b> —— 负数上两者分岔（<c>-1.9</c>：截断 -1 / 四舍五入 -2）。
        /// <para>这是 <c>Trunc</c> 与 <c>Round</c> 唯一的区别，也是最容易写错的地方。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Trunc_朝零截断_负数是关键(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var row = db.From<Person>()
                    .Where(p => p.BusinessEntityId == 1)
                    .Select(p => new
                    {
                        Neg = Sql.Func.Trunc(p.BusinessEntityId - 2.9m),   // -1.9 → -1
                        Pos = Sql.Func.Trunc(p.BusinessEntityId + 0.9m)    //  1.9 →  1
                    })
                    .ToList()
                    .Single();

                // 朝向零：-1.9 截成 -1（四舍五入会给 -2）。
                Assert.Equal(-1m, row.Neg);
                Assert.Equal(1m, row.Pos);
            }
        }

        /// <summary>
        /// <b>截断到 n 位</b>：<c>1.239 → 1.23</c>（第三位直接丢掉，不进位）。
        /// <para>
        /// 取 1.239 而不是 1.229：后者在浮点上可能落在 1.228999… 一侧，
        /// 那测的是 SQLite 的 REAL 精度，不是本库的展开 —— 那类边界单独记在账本里。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Trunc_截断到两位(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                decimal value = db.From<Person>()
                    .Where(p => p.BusinessEntityId == 1)
                    .Select(p => new { V = Sql.Func.Trunc(p.BusinessEntityId + 0.239m, 2) })
                    .ToList()
                    .Single()
                    .V;

                Assert.Equal(1.23m, value);
            }
        }

        /// <summary>
        /// <b>对照：<c>Round</c> 在同一批值上是四舍五入</b> —— 证明 <c>Trunc</c> 不是
        /// 悄悄复用了 <c>Round</c>（SQL Server 的实现确实是同一个函数，但第三参不同）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Round与Trunc在负数上分岔_对照(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var row = db.From<Person>()
                    .Where(p => p.BusinessEntityId == 1)
                    .Select(p => new
                    {
                        R = Sql.Func.Round(p.BusinessEntityId - 1.6m, 0),   // -0.6 → -1（四舍五入）
                        T = Sql.Func.Trunc(p.BusinessEntityId - 1.6m)       // -0.6 →  0（朝零）
                    })
                    .ToList()
                    .Single();

                Assert.Equal(-1m, row.R);
                Assert.Equal(0m, row.T);
            }
        }
    }
}
