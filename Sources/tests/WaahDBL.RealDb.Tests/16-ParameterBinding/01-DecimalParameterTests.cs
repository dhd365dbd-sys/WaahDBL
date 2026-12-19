using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ParameterBinding
{
    /// <summary>
    /// <b>decimal 参数的绑定形态</b> —— 专钉 SQLite 的「小数按 REAL 存」适配。
    /// <para>
    /// <b>为什么需要这一组</b>：<c>Microsoft.Data.Sqlite</c> 对 <c>decimal</c> 值的处理是绑成
    /// <b>TEXT</b>（SQLite 没有十进制类型）。这会造成一个<b>只在特定比较形态下才暴露</b>的静默错误：
    /// </para>
    /// <list type="bullet">
    /// <item>左侧是<b>列</b>（<c>price &gt; 60m</c>）：SQLite 的列亲和性（REAL）会把 TEXT 转回 REAL，
    /// 结果正确 —— 所以单看这类用例，缺陷完全看不出来；</item>
    /// <item>左侧是<b>表达式</b>（<c>qty*price &gt; 60m</c>、<c>SUM(…) &gt; 60m</c>）：表达式没有
    /// 列亲和性，按 SQLite 的类型序（NULL &lt; INTEGER/REAL &lt; TEXT &lt; BLOB）判定
    /// <c>REAL &gt; TEXT</c> <b>恒 false</b> —— 查询静默返回空集，不报错、不告警。</item>
    /// </list>
    /// <para>
    /// 修复：<see cref="WaahDBL.Dialect.IDecimalStorageDialect"/> 让方言声明「小数以 REAL 存储」，
    /// 绑定时把 <c>decimal</c> 的<b>值</b>也转成 <c>double</c>（只改 <c>DbType</c> 无效 ——
    /// <c>SqliteParameter</c> 是按 <c>Value</c> 的 CLR 类型决定绑定形态的）。
    /// </para>
    /// <para>
    /// <b>为什么断言「表达式 vs 参数」而不是「列 vs 参数」</b>：后者在缺陷存在时也<b>通过</b>，
    /// 钉不住任何东西。这正是本组用例存在的全部理由。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DecimalParameterTests
    {
        /// <summary>
        /// <b>算术表达式与实际 decimal 参数比较</b>：<c>qty * price &gt; 60m</c>。
        /// <para>
        /// 明细的 <c>qty*price</c>：20 / 15 / 30 / 100 / 50 / 80 ⇒ 大于 60 的只有
        /// <c>100</c>（Cherry×2）与 <c>80</c>（Durian×1），共 <b>2 条</b>。
        /// </para>
        /// <para>
        /// 缺陷存在时（SQLite decimal 绑 TEXT）这条会静默返回 <b>0 条</b>：左侧是表达式、
        /// 无列亲和性，<c>REAL &gt; TEXT</c> 恒 false。其余四库本来就正常 ——
        /// 所以这条用例的真正价值是把「只有 SQLite 会坏」这件事钉成可回归的断言。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 算术表达式与decimal参数比较_大于阈值(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    List<OrderItem> rows = db.From<OrderItem>("i")
                        .Where(i => i.Qty * i.Price > 60m)
                        .Select(i => i)
                        .OrderBy<OrderItem>(i => new object[] { i.Id })
                        .ToList();

                    Assert.Equal(2, rows.Count);
                    Assert.Equal("Cherry,Durian", string.Join(",", rows.Select(r => r.ProductName)));
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>对照组：列与实际 decimal 参数比较</b>（<c>price &gt; 60m</c>）。
        /// <para>
        /// 这条在缺陷存在时也<b>通过</b>（列亲和性把 TEXT 转回 REAL），正是它的价值：
        /// 与上一条并排放在一起，说明「只测列比较」会漏掉这类缺陷，
        /// 从而解释为什么上一条必须用<b>表达式</b>。
        /// </para>
        /// <para>明细单价 10 / 15 / 50 / 80 ⇒ 大于 60 的只有 80，<b>1 条</b>。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 列与decimal参数比较_大于阈值_对照组(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    List<OrderItem> rows = db.From<OrderItem>("i")
                        .Where(i => i.Price > 60m)
                        .Select(i => i)
                        .ToList();

                    OrderItem only = Assert.Single(rows);
                    Assert.Equal("Durian", only.ProductName);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>decimal 参数参与相等比较</b>（表达式侧）：<c>qty * price == 50m</c>。
        /// <para>明细的 <c>qty*price</c>：20 / 15 / 30 / 100 / 50 / 80 ⇒ 等于 50 的 <b>1 条</b>（Cherry×1）。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 算术表达式与decimal参数相等比较(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    List<OrderItem> rows = db.From<OrderItem>("i")
                        .Where(i => i.Qty * i.Price == 50m)
                        .Select(i => i)
                        .ToList();

                    OrderItem only = Assert.Single(rows);
                    Assert.Equal(50m, only.Qty * only.Price);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }
    }
}
