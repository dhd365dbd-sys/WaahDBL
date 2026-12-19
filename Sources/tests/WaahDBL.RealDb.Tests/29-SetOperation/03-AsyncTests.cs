using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SetOperation
{
    /// <summary>
    /// 集合运算链的异步终态在真库上的语义（D166）。
    /// <para>
    /// <b>三个方法都必须与同步版给出同样的答案</b>：异步只该改变「谁在等」，
    /// 不该改变「等到了什么」。所以这里对同一个查询同时跑同步与异步，逐项比对。
    /// </para>
    /// <para>
    /// ★ <b>SQLite 也会跑这一组</b>：它的驱动没有真异步（<c>SupportsTrueAsyncExecution = false</c>），
    /// <c>await</c> 实际是同步执行 —— 但<b>结果必须一致</b>。这条用例保证「伪异步」不会悄悄改变语义，
    /// 至于它会阻塞线程，那是使用者自己该承担的（见 <c>ISetQuery.ToListAsync</c> 的说明）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SetOperationAsyncRealDbTests
    {
        /// <summary>结果行（只取 id，便于按集合断言）。</summary>
        public sealed class IdRow
        {
            /// <summary>业务实体 id。</summary>
            public int Id { get; set; }
        }

        private static IProjection<IdRow> Range(WaahDBLContext db, int from, int to)
        {
            return db.From<Person>()
                .Where(p => p.BusinessEntityId >= from && p.BusinessEntityId <= to)
                .Select(p => new IdRow { Id = p.BusinessEntityId });
        }

        private static void Seed(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
            }
        }

        /// <summary>
        /// <c>ToListAsync</c>：A = 1..6，B = 4..9 ⇒ UNION 去重 9 行，且与同步版逐项相同。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task ToListAsync_与同步版结果一致(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<IdRow> a = Range(db, 1, 6);
                IProjection<IdRow> b = Range(db, 4, 9);

                List<int> sync = a.Union(b).ToList().Select(r => r.Id).OrderBy(x => x).ToList();
                List<IdRow> asyncRows = await a.Union(b).ToListAsync();
                List<int> asyncIds = asyncRows.Select(r => r.Id).OrderBy(x => x).ToList();

                Assert.Equal(9, sync.Count);
                Assert.Equal(sync, asyncIds);
            }
        }

        /// <summary><c>CountAsync</c>：与同步版同为 9（集合运算的行数，与成员各取多少无关）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task CountAsync_与同步版结果一致(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<IdRow> a = Range(db, 1, 6);
                IProjection<IdRow> b = Range(db, 4, 9);

                long sync = a.Union(b).Count();
                long asyncCount = await a.Union(b).CountAsync();

                Assert.Equal(9L, sync);
                Assert.Equal(sync, asyncCount);
            }
        }

        /// <summary>
        /// <c>AnyAsync</c>：有结果 ⇒ true；两边都为空 ⇒ false。
        /// 两个方向都断 —— 只断 true 的话，「渲染成恒真」会漏过。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task AnyAsync_与同步版结果一致(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<IdRow> hitLeft = Range(db, 1, 6);
                IProjection<IdRow> hitRight = Range(db, 4, 9);

                Assert.True(await hitLeft.Union(hitRight).AnyAsync());

                IProjection<IdRow> emptyLeft = Range(db, 100, 200);
                IProjection<IdRow> emptyRight = Range(db, 300, 400);

                Assert.False(await emptyLeft.Union(emptyRight).AnyAsync());
            }
        }
    }
}
