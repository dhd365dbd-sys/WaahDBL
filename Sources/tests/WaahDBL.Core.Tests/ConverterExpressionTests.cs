using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>带 <c>[ValueConverter]</c> 的列在表达式里能做什么、不能做什么</b>（P37）。
    /// <para>
    /// 结论（与 FreeSql / SqlSugar 一致）：<b>比较可以，算术与聚合不行</b>。
    /// FreeSql 的 MapType 文档原话是「仅仅是 CURD 方便，Equals == 判断可以使用，
    /// 无法实现 + - * / 等操作」；SqlSugar 的 <c>ISugarValueConverter.ParameterValue</c>
    /// 同样只换参数值、不改写算式。
    /// </para>
    /// <para>
    /// 差别在出错方式：它们是"悄悄按库侧单位算"，本库按「构建期否决、绝不静默降级」改成抛。
    /// 理由：<c>Amount</c> 是 decimal「元」、库里存 int「分」时，
    /// <c>x.Amount * 2 &gt; 10m</c> 会算成 <c>分*2 &gt; 10</c> —— 差 100 倍且不报错。
    /// </para>
    /// </summary>
    public class ConverterExpressionTests
    {
        /// <summary>元（模型侧）×100 ↔ 分（库侧）。</summary>
        public sealed class CentsConverter : ValueConverter<decimal, int>
        {
            public CentsConverter()
                : base(delegate(decimal v) { return (int)(v * 100m); }, delegate(int v) { return v / 100m; })
            {
            }
        }

        [Table("tb_cents", Schema = "dbo")]
        public class CentsRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "amount")]
            [ValueConverter(typeof(CentsConverter))]
            public decimal Amount { get; set; }
        }

        private static WaahDBLContext Create()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>比较是支持的</b>：<c>x.Amount == 1.5m</c> 的参数要按库侧形状出库（150 分），
        /// 不是 1.5 —— 否则永远查不到。
        /// </summary>
        [Fact]
        public void 等于比较_参数按库侧形状出库()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<CentsRow>("c")
                    .Where(x => x.Amount == 1.5m)
                    .ToRendered();

                Assert.Equal(150, rendered.Parameters[0].Value);
                Assert.Equal(typeof(int), rendered.Parameters[0].Value.GetType());
            }
        }

        /// <summary>不等比较同理（同一个转换入口）。</summary>
        [Fact]
        public void 不等比较_参数按库侧形状出库()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<CentsRow>("c")
                    .Where(x => x.Amount != 1.5m)
                    .ToRendered();

                Assert.Equal(150, rendered.Parameters[0].Value);
            }
        }

        /// <summary>
        /// <b>算术必须构建期拒绝</b>：静默按库侧单位算会差 100 倍。报错要给出三条出路。
        /// </summary>
        [Fact]
        public void 乘除加减_构建期拒绝并给三条出路()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException times = Assert.Throws<NotSupportedException>(
                    delegate { db.From<CentsRow>("c").Where(x => x.Amount * 2 > 10m).ToRendered(); });

                Assert.Contains("ValueConverter", times.Message);
                Assert.Contains("库侧单位", times.Message);
                Assert.Contains("Sql.Raw", times.Message);

                // 减法同样拦（不是只有乘法危险）
                Assert.Throws<NotSupportedException>(
                    delegate { db.From<CentsRow>("c").Where(x => x.Amount - 1m > 0m).ToRendered(); });
            }
        }

        /// <summary>
        /// <b>聚合（表达式树形态）必须拒绝</b>：<c>Sql.Sum</c> 在库侧算，结果不回转换器。
        /// </summary>
        [Fact]
        public void 聚合_表达式树形态_拒绝()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate
                    {
                        db.From<CentsRow>("c").Select(x => new { S = Sql.Sum(x.Amount) }).ToRendered();
                    });

                Assert.Contains("ValueConverter", ex.Message);
            }
        }

        /// <summary>
        /// <b>聚合（终态形态）同样拒绝</b>：<c>db.From&lt;T&gt;().Sum(...)</c> 走的是另一个入口 ——
        /// 一处拦一漏就是"同一件事两个出口"。
        /// </summary>
        [Fact]
        public void 聚合_终态形态_拒绝()
        {
            using (WaahDBLContext db = Create())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { db.From<CentsRow>().Sum(x => x.Amount); });

                Assert.Contains("ValueConverter", ex.Message);
            }
        }

        /// <summary>
        /// <b>没有转换器的列照常可以算</b>（防"过度否决"）：同一实体上的 Id 参与算术没问题。
        /// </summary>
        [Fact]
        public void 无转换器的列_算术不受影响()
        {
            using (WaahDBLContext db = Create())
            {
                string sql = db.From<CentsRow>("c").Where(x => x.Id * 2 > 10).ToRendered().Sql;

                Assert.Contains("*", sql);
            }
        }
    }
}
