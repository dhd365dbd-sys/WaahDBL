using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.7 ORDER BY 与分页</b> —— 行的顺序与切片的边界。
    /// <para>
    /// 这一族是整个 DML 层最容易「文本对、结果错」的地方：行数对、值对，只是<b>顺序</b>不同，
    /// 肉眼几乎看不出来。所以断言一律是<b>主键序列</b>，不是行数。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class OrderByPagingTests
    {
        /// <summary>
        /// §1.7 <b>只取前 N 行、不写 OrderBy</b>：五家都必须能执行并返回 N 行（V85）。
        /// <para>
        /// 这条钉的是<b>接受面</b>，不是顺序：SQL Server 原先用
        /// <c>OFFSET 0 ROWS FETCH NEXT n ROWS ONLY</c>，而该语法依附 <c>ORDER BY</c>，
        /// 于是同一句 <c>.Take(n)</c> 在其余四家能跑、在 SS 上被构建期否决。
        /// V85 改出前缀 <c>TOP (n)</c> 之后这条 SQL 本身就合法
        /// （真库实测 <c>SELECT TOP (2) …</c> 无排序直接出 2 行）。
        /// </para>
        /// <para>
        /// 断言只数行数、不断主键序列：没有 <c>ORDER BY</c> 就没有确定顺序，
        /// 断具体值等于把「本次恰好怎么排」固化成契约 —— 那是假稳定。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 只取前N行_不写OrderBy_五家都能执行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Person>().Select(p => p).Take(5);

                Assert.Equal(5, query.ToList().Count);
            }
        }

        /// <summary>
        /// §1.7 分页 <c>Page(3, 4)</c>：第 3 页、每页 4 条 ⇒ 第 9–12 行。
        /// <para>
        /// 断言具体主键而不是「有 4 行」：<c>OFFSET</c> 少算一页仍然返回 4 行，
        /// 只有主键序列能证明偏移量算对了。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分页_Page_偏移量(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Person>()
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId })
                    .Page(3, 4);

                Assert.Equal(
                    "9,10,11,12",
                    ResultWriter.Ids(query.ToList().Select(x => x.BusinessEntityId)));
            }
        }

        /// <summary>
        /// §1.7 排序：<b>显式</b>指定 <c>NullPosition.First</c> 时三库必须完全一致。
        /// <para>
        /// 这条与 <see cref="排序_默认NULL方向_已知差异"/> 是一对：<b>说清楚了就一致，
        /// 没说就各按各的默认值</b>。差别只在于有没有显式指定。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 排序_显式NULL位置(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Product>()
                    .Select(p => new { p.ProductId, p.Color })
                    .OrderBy(r => new object[] { r.Color.Asc(NullPosition.First), r.ProductId })
                    .Take(6);

                List<string> cells = new List<string>();
                foreach (var row in query.ToList())
                {
                    cells.Add(row.ProductId + ":" + (row.Color == null ? "-" : row.Color));
                }

                Assert.Equal("1:-,2:-,3:-,4:-,316:Black,317:Black", string.Join(",", cells));
            }
        }

        /// <summary>
        /// §1.7 <b>默认</b> NULL 排序方向 —— <b>D188 起五库一致</b>。
        /// <para>
        /// 历史：不写 <c>NullPosition</c> 时，SQL Server / MySQL / SQLite 把 NULL 排在 ASC <b>最前</b>，
        /// PostgreSQL / Oracle 排在<b>最后</b> —— 同一句 <c>OrderBy</c> 取到的行不同，分页会漏行/重行。
        /// </para>
        /// <para>
        /// 现在按 C# 的 <c>Comparer&lt;T&gt;.Default</c> 语义统一（NULL 最小）：SQL Server / MySQL /
        /// SQLite 的默认本就如此（SQL 逐字节不变），PG / Oracle 由渲染层补 <c>NULLS FIRST</c>。
        /// 本用例正是当初写下的「若将来钉死默认值，改成一致断言」的兑现。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 排序_默认NULL方向_五库一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<Product>()
                    .Select(p => new { p.ProductId, p.Color })
                    .OrderBy(r => new object[] { r.Color })
                    .Take(3);

                List<string> head = query.ToList()
                    .Select(x => x.Color == null ? "-" : x.Color)
                    .ToList();

                string sql = query.ToRendered().Sql;

                // D188：PG / Oracle 把 NULL 当最大值，渲染层必须补排位；另三家的默认已经与 C# 一致，
                //   不补（SQL 逐字节不变），否则只是无谓的语法噪音。
                if (engine == DbEngine.PostgreSql || engine == DbEngine.Oracle)
                {
                    Assert.Contains("NULLS FIRST", sql);
                }
                else
                {
                    Assert.DoesNotContain("NULLS", sql);
                }

                // 无论哪家，前三行都必须是 NULL —— 与 C# 的 OrderBy(x => x.Color) 一致。
                Assert.Equal(3, head.Count);
                Assert.Equal("-,-,-", string.Join(",", head));
            }
        }
    }
}
