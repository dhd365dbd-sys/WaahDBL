using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// CAST 目标尺寸（长度/精度）的构建期守卫（主计划 §4.14.2；矩阵见 V34 文档）。
    /// <para>
    /// 职责分界：<b>哪一类目标</b>由 <c>CastTypeMap</c> 裁决，<b>用哪个关键词</b>由各 provider 裁决。
    /// 所以本文件只测守卫——能读出来的尺寸、读不出来的尺寸、根本不该带尺寸的类型；
    /// 「尺寸最终落到哪个字符串」由 <c>WaahDBL.Dialect.Tests</c> 的五家金样负责。
    /// </para>
    /// </summary>
    public class CastTargetTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 尺寸实参只允许string与decimal()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => Sql.Func.Cast(o.Id).As<int>(5) > 0)
                            .ToRendered();
                    });

                Assert.Equal("CAST", ex.Feature);
                Assert.Contains("int", ex.Message);
                Assert.Contains("decimal", ex.Message);
            }
        }

        [Fact]
        public void DateTime不接受尺寸实参()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => Sql.Func.Cast(o.CreatedAt).As<DateTime>(3) > DateTime.MinValue)
                            .ToRendered();
                    });

                Assert.Equal("CAST", ex.Feature);
                Assert.Contains("DateTime", ex.Message);
            }
        }

        [Fact]
        public void 字符串长度必须为正()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => Sql.Func.Cast(o.LotNo).As<string>(-1) == "x")
                            .ToRendered();
                    });

                Assert.Equal("CAST", ex.Feature);
                Assert.Contains("长度", ex.Message);
                Assert.Contains("-1", ex.Message);
            }
        }

        [Fact]
        public void 精度必须为正()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => Sql.Func.Cast(o.Qty).As<decimal>(0) > 0m)
                            .ToRendered();
                    });

                Assert.Equal("CAST", ex.Feature);
                Assert.Contains("精度", ex.Message);
            }
        }

        [Fact]
        public void 小数位数不得超过精度()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => Sql.Func.Cast(o.Qty).As<decimal>(18, 40) > 0m)
                            .ToRendered();
                    });

                Assert.Equal("CAST", ex.Feature);
                Assert.Contains("小数位数", ex.Message);
                Assert.Contains("40", ex.Message);
            }
        }

        [Fact]
        public void 尺寸必须是编译期字面量()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 刻意用非 const 局部量：它在表达式树里是「闭包字段访问」，
                // 构建期读不出数值 —— 此时抛，而不是猜一个长度（不静默降级）。
                int runtimeLength = 1000;

                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe>()
                            .Where(o => Sql.Func.Cast(o.LotNo).As<string>(runtimeLength) == "x")
                            .ToRendered();
                    });

                Assert.Equal("CAST", ex.Feature);
                Assert.Contains("编译期字面量", ex.Message);
            }
        }
    }
}
