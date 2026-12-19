using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>Upsert「冲突即跳过」的守卫测试用实体（复合主键，非自增）。</summary>
    [Table("t_gap_upsert", Schema = "dbo")]
    public class DoNothingProbe
    {
        [Column(Name = "lot_no", IsPrimary = true, Length = 50)]
        public string LotNo { get; set; }

        [Column(IsPrimary = true)]
        public int Seq { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }
    }

    /// <summary>
    /// <c>.DoNothing()</c> 的<b>互斥守卫</b>（D136）。
    /// <para>
    /// 为什么守卫要放在<b>构建期</b>而不是渲染期：三种写法（<c>DoNothing</c> / <c>WhenMatched</c> /
    /// <c>OnlyUpdateWhenChanged</c>）两两组合里有三对是「没有可执行含义」的。若不拦，
    /// 渲染器只能挑一个听 —— 那就是「用户写了 A 和 B，库悄悄只做 A」。这类静默取舍比报错难查得多。
    /// </para>
    /// <para>
    /// 本组在 Core 层跑（不碰渲染、不碰真库）：守卫在方法调用的那一刻就抛，与方言无关。
    /// </para>
    /// </summary>
    public class UpsertDoNothingGuardTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void DoNothing之后再WhenMatched_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<DoNothingProbe>()
                        .Values(new DoNothingProbe { LotNo = "A", Seq = 1, Qty = 1m })
                        .DoNothing()
                        .WhenMatched((e, i) => new DoNothingProbe { Qty = i.Qty });
                });

                Assert.Contains("互斥", ex.Message);
            }
        }

        [Fact]
        public void WhenMatched之后再DoNothing_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<DoNothingProbe>()
                        .Values(new DoNothingProbe { LotNo = "A", Seq = 1, Qty = 1m })
                        .WhenMatched((e, i) => new DoNothingProbe { Qty = i.Qty })
                        .DoNothing();
                });

                Assert.Contains("互斥", ex.Message);
            }
        }

        [Fact]
        public void DoNothing之后再OnlyUpdateWhenChanged_抛并说明区别()
        {
            using (WaahDBLContext db = CreateContext())
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<DoNothingProbe>()
                        .Values(new DoNothingProbe { LotNo = "A", Seq = 1, Qty = 1m })
                        .DoNothing()
                        .OnlyUpdateWhenChanged();
                });

                // 文案要讲清两者的区别：一个有更新分支、一个没有。否则用户不知道该怎么改。
                Assert.Contains("互斥", ex.Message);
                Assert.Contains("没有更新分支", ex.Message);
            }
        }

        [Fact]
        public void OnlyUpdateWhenChanged之后再DoNothing_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<DoNothingProbe>()
                        .Values(new DoNothingProbe { LotNo = "A", Seq = 1, Qty = 1m })
                        .OnlyUpdateWhenChanged()
                        .DoNothing();
                });
            }
        }

        /// <summary>
        /// 只调 <c>DoNothing()</c> 不抛（互斥守卫不能过宽 —— 否则这条能力根本用不了）。
        /// </summary>
        [Fact]
        public void DoNothing单独使用_不抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Upsert<DoNothingProbe>()
                    .Values(new DoNothingProbe { LotNo = "A", Seq = 1, Qty = 1m })
                    .DoNothing();
            }
        }
    }
}
