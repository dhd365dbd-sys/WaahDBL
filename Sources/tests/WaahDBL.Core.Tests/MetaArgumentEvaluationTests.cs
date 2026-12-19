using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>语义标记实参（日期单位 / FormatDate 格式串）在「非字面量」形态下的翻译行为</b>（D177）。
    /// <para>
    /// 表达式树里 <c>Sql.Func.DateAdd(x.Dt, 7, unit)</c> 的 <c>unit</c> 若是<b>局部变量</b>，
    /// 它就是一个「闭包字段访问」而不是 <c>ConstantExpression</c>。旧实现只认常量字面量，
    /// 于是把单位当成了<b>数据参数</b> —— provider 拿到的 metaArguments 是 <c>null</c>，
    /// 在渲染器里抛 <c>NullReferenceException</c>（报文既不说哪个函数、也不说该怎么改）。
    /// </para>
    /// <para>
    /// 现在的口径：<b>只读变量按编译期常量求值</b>（读一个局部量不碰数据库、也不调用户代码）；
    /// <b>求不出来就构建期否决</b>，报文点明「必须是编译期常量」。刻意<b>不求值方法调用</b> ——
    /// 与 D169 的 NULL 判定同一条线：查询链本身也是方法调用，在这里求值等于偷偷查库。
    /// </para>
    /// </summary>
    public class MetaArgumentEvaluationTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>单位来自局部变量时，渲染结果与写死字面量<b>逐字相同</b>。</summary>
        [Fact]
        public void 单位用局部变量_与字面量逐字相同()
        {
            DateUnit unit = DateUnit.Month;

            using (WaahDBLContext db = CreateContext())
            {
                string fromVariable = db.From<OrderProbe>()
                    .Select(o => Sql.Func.DatePart(unit, o.CreatedAt))
                    .ToRendered().Sql;

                string fromLiteral = db.From<OrderProbe>()
                    .Select(o => Sql.Func.DatePart(DateUnit.Month, o.CreatedAt))
                    .ToRendered().Sql;

                Assert.Equal(fromLiteral, fromVariable);
                Assert.Contains("DATEPART(month,", fromVariable);

                // 关键否定断言：单位**没有**被当成数据参数（否则会多出 @p0）。
                Assert.DoesNotContain("@p", fromVariable);
            }
        }

        /// <summary>单位来自方法调用结果 ⇒ 构建期显式否决（不是渲染期 NRE）。</summary>
        [Fact]
        public void 单位来自方法调用_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Select(o => Sql.Func.DatePart(NextUnit(), o.CreatedAt)).ToRendered();
                });

                Assert.Contains("编译期常量", ex.Message);
            }
        }

        /// <summary>FormatDate 的格式串来自方法调用 ⇒ 同样构建期否决（报文点明是格式串）。</summary>
        [Fact]
        public void 格式串来自方法调用_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>().Select(o => Sql.Func.FormatDate(o.CreatedAt, NextFormat())).ToRendered();
                });

                Assert.Contains("格式串", ex.Message);
            }
        }

        /// <summary>故意做成「运行期才知道值」的形态（方法调用，翻译期不该求值）。</summary>
        private static DateUnit NextUnit()
        {
            return DateTime.Now.Second % 2 == 0 ? DateUnit.Day : DateUnit.Month;
        }

        /// <summary>同上：格式串在运行期才确定。</summary>
        private static string NextFormat()
        {
            return DateTime.Now.Second % 2 == 0 ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss";
        }
    }
}
