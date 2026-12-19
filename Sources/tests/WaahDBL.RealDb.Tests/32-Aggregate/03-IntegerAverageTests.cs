using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Aggregate
{
    /// <summary>
    /// <b><c>Average</c> 在整型列上必须返回真正的小数</b>（V90）。
    /// <para>
    /// <b>为什么这条必须上真库</b>：SQL 文本在五家几乎一样（都只是 <c>AVG(col)</c>），
    /// 差异藏在<b>数据库自己的类型推断</b>里 —— SQL Server 的 <c>AVG</c> 返回<b>输入类型</b>，
    /// 于是 <c>AVG(int)</c> 直接把小数截掉；其余四家都返回小数。
    /// 金样断言（文本）永远发现不了这种「同一句话、不同结果」。
    /// </para>
    /// <para>
    /// <b>修复前实测</b>（五库跑 <c>Average(x =&gt; (decimal)x.Qty)</c>，qty 取值 1、2）：
    /// SQL Server <c>1</c>；Oracle / SQLite <c>1.5</c>；PG <c>1.5000000000000000</c>；MySQL <c>1.5000</c>。
    /// </para>
    /// <para>
    /// <b>根因是两件事叠在一起</b>：① <c>Average</c> 的签名要求写 <c>(decimal)</c>，
    /// 所以<b>每个调用者都写了转换</b>；② 翻译器把「数值族之间的 Convert」当无操作丢掉
    /// （`int → decimal` 在 SQL 里通常确实无需转换）—— 于是这个意图到不了 SQL，
    /// SQL Server 用户静默拿到截断值。
    /// </para>
    /// <para>
    /// <b>修法</b>：能力位 <c>AverageOverIntegralTruncates</c>（仅 SQL Server 为真）为真时，
    /// 在<b>聚合参数位置</b>补一个 <c>* 1.0</c>（字面量，不占参数编号）。
    /// 其余四家该位为假，SQL 文本<b>逐字不变</b>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class IntegerAverageTests
    {
        /// <summary>
        /// <b>整型列的平均值必须是 1.5，不能是 1</b>（五家真跑）。
        /// <para>
        /// 用 <c>smoke_bom.qty</c>（int）：种子是 1..7，取 id ≤ 2 即 1、2 ⇒ 平均 1.5。
        /// 刻意不用全表（1..7 平均正好 4.0，截断也看不出来）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 整型列Average_返回小数而不是截断值(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTreeScratch.Recreate(engine, db);

                try
                {
                    decimal avg = db.From<BomTable>()
                        .Where(x => x.Id <= 2)
                        .Average(x => (decimal)x.Qty);

                    Assert.Equal(1.5m, avg);
                }
                finally
                {
                    RealDbTreeScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>decimal 列不受影响</b>（对照组）：只有整型列才需要提升，
        /// 对本来就是小数的列再乘一次是多余动作（也会让 SQL 变脏）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Decimal列Average_结果不变(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    // 走实体直传（不用裸 SQL）：bool / datetime 在五家的字面量写法不同，
                    // 参数绑定才是跨方言安全的。
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Qty, x.Flag, x.Created })
                        .Values(new List<Scratch>
                        {
                            new Scratch { Qty = 1.5m, Flag = false, Created = new DateTime(2026, 1, 1) },
                            new Scratch { Qty = 2.5m, Flag = false, Created = new DateTime(2026, 1, 1) }
                        })
                        .Execute();

                    decimal avg = db.From<Scratch>().Average(x => x.Qty);

                    Assert.Equal(2.0m, avg);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
