using System;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <c>Sql.Func.Greatest</c> / <c>Least</c>（D214）的核心层断言：
    /// 参数展开完整、显式 <c>object</c> 被否决、结构落成 <c>FunctionNode</c>。
    /// <para>
    /// 方言差异（谁原生、谁要改写）由 <c>Dialect.Tests</c> 的金样与真库用例覆盖；
    /// 这里只保证「核心层没有偷偷丢掉实参」。
    /// </para>
    /// </summary>
    /// <summary>用例载体：一列整数、一列字符串。</summary>
    [Table("t_extremum")]
    public class ExtremumProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>字符串列（用于极值比较）。</summary>
        [Column(Name = "code")]
        public string Code { get; set; }
    }

    public class ExtremumCoreTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, 30, false, true, true,
                SetOperationGroupingModel.IntersectTighter, true);
            return new WaahDBLContext(options);
        }

        [Fact]
        public void Greatest_两个实参_渲染成函数调用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<ExtremumProbe>()
                    .Select(x => new { V = Sql.Func.Greatest(x.Id, 5) })
                    .ToRendered().Sql;

                Assert.Contains("GREATEST(", sql);
                Assert.Contains(", ", sql);
            }
        }

        [Fact]
        public void Greatest_params实参_逐个展开且顺序不变()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 第 3 个参数是 params T[] rest：必须展开成独立实参，不能被当成一个数组参数。
                string sql = db.From<ExtremumProbe>()
                    .Select(x => new { V = Sql.Func.Greatest(x.Id, 5, 6, 7) })
                    .ToRendered().Sql;

                Assert.Contains("GREATEST(", sql);

                // 三个常量 + 一个列 ⇒ 三个绑定参数（列不进参数）。
                int parameters = 0;
                for (int i = 0; i < sql.Length; i++)
                {
                    if (sql[i] == '@' || sql[i] == ':')
                    {
                        parameters++;
                    }
                }

                Assert.Equal(3, parameters);
            }
        }

        [Fact]
        public void Least_两个实参_渲染成函数调用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<ExtremumProbe>()
                    .Select(x => new { V = Sql.Func.Least(x.Id, 5) })
                    .ToRendered().Sql;

                Assert.Contains("LEAST(", sql);
            }
        }

        [Fact]
        public void 显式object泛型_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<ExtremumProbe>()
                        .Select(x => new { V = Sql.Func.Greatest<object>(x.Id, "2") })
                        .ToRendered();
                });

                Assert.Contains("同一个类型", ex.Message);
                Assert.Contains("'2'", ex.Message);   // 报文要给出「换库换结果」的实测证据
                Assert.Contains("出路", ex.Message);
            }
        }

        [Fact]
        public void 显式object泛型_Least同样否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<ExtremumProbe>()
                        .Select(x => new { V = Sql.Func.Least<object>(x.Id, "2") })
                        .ToRendered();
                });
            }
        }
    
        [Fact]
        public void Raw实参_构建期否决()
        {
            // D217：实参在 PG 的 NULL 守卫 / SQL Server 的比较链里会被写两次以上，
            // Raw 的内容不可知（可能是 RANDOM()），重复求值就会静默算出另一个值。
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<ExtremumProbe>()
                        .Select(x => new { V = Sql.Func.Greatest(x.Id, Sql.Raw<int>("RANDOM()")) })
                        .ToRendered();
                });

                Assert.Contains("Sql.Raw", ex.Message);
                Assert.Contains("两次", ex.Message);
                Assert.Contains("出路", ex.Message);
            }
        }

        [Fact]
        public void Raw实参_藏在params里也否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<ExtremumProbe>()
                        .Select(x => new { V = Sql.Func.Least(x.Id, 1, Sql.Raw<int>("RANDOM()")) })
                        .ToRendered();
                });

                Assert.Contains("Sql.Func.Least", ex.Message);
                Assert.Contains("Sql.Raw", ex.Message);
            }
        }
    }
}
