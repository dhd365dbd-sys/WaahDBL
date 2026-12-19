using System;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>用例载体：整数、金额、字符串各一列。</summary>
    [Table("t_repeat")]
    public class RepeatProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>金额列（SafeDivide 用）。</summary>
        [Column(Name = "qty")]
        public decimal Qty { get; set; }

        /// <summary>字符串列（ExactEquals 用）。</summary>
        [Column(Name = "code")]
        public string Code { get; set; }
    }

    /// <summary>
    /// <b>「渲染期重复引用实参」位置的统一守卫</b>（D217 / D219）。
    /// <para>
    /// 本库有四处会<b>把同一个实参写两次以上</b>：
    /// </para>
    /// <list type="bullet">
    /// <item><c>Greatest</c> / <c>Least</c>：PG 的 NULL 守卫（每个 2 次）、SQL Server 的比较链（首个 3 次）—— 见 <c>ExtremumCoreTests</c>；</item>
    /// <item><c>SafeDivide</c>：<b>分母</b> 2 次（<c>a / NULLIF(b, 0)</c>）；</item>
    /// <item><c>ExactEquals</c>：SQL Server 上<b>两侧各 2 次</b>（比较 + <c>DATALENGTH</c>）；</item>
    /// <item>布尔值位三支 CASE：操作数恒为列引用，<b>不需要</b>守卫（已核对来源是 <c>ColumnNode</c>）。</item>
    /// </list>
    /// <para>
    /// 判据统一为：实参子树里出现 <c>Sql.Raw</c> ⇒ 构建期否决。原因不是「Raw 一定随机」，
    /// 而是<b>内容不可知</b>，无法证明重复求值同值；列/常量/参数重复求值没有区别，不拦。
    /// </para>
    /// </summary>
    public class RepeatedEvaluationGuardTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, 30, false, true, true,
                SetOperationGroupingModel.IntersectTighter, true);
            return new WaahDBLContext(options);
        }

        // ───────────────────────── SafeDivide ─────────────────────────

        [Fact]
        public void SafeDivide_分母是Raw_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<RepeatProbe>()
                        .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, Sql.Raw<decimal>("RANDOM()")) })
                        .ToRendered();
                });

                Assert.Contains("Sql.Func.SafeDivide", ex.Message);
                Assert.Contains("分母", ex.Message);
                Assert.Contains("两次", ex.Message);
                Assert.Contains("出路", ex.Message);
            }
        }

        [Fact]
        public void SafeDivide_带兜底时_分母是Raw同样否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<RepeatProbe>()
                        .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, Sql.Raw<decimal>("RANDOM()"), -1m) })
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void SafeDivide_分子是Raw_放行()
        {
            // 分子在渲染结果里只出现一次（`a / NULLIF(b,0)`），重复求值风险不存在 ⇒ 不拦。
            // 这条是「守卫按位置精确生效」的反证：不能图省事把整个 API 都禁掉。
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<RepeatProbe>()
                    .Select(x => new { V = Sql.Func.SafeDivide(Sql.Raw<decimal>("100.0"), x.Qty) })
                    .ToRendered().Sql;

                Assert.Contains("NULLIF(", sql);
            }
        }

        [Fact]
        public void SafeDivide_普通实参照常渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<RepeatProbe>()
                    .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, 4m) })
                    .ToRendered().Sql;

                Assert.Contains("NULLIF(", sql);
            }
        }

        // ───────────────────────── ExactEquals ─────────────────────────

        [Fact]
        public void ExactEquals_左值是Raw_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<RepeatProbe>()
                        .Where(x => Sql.Func.ExactEquals(Sql.Raw<string>("RANDOM()"), "abc"))
                        .ToRendered();
                });

                Assert.Contains("Sql.Func.ExactEquals", ex.Message);
                Assert.Contains("两侧各出现两次", ex.Message);
            }
        }

        [Fact]
        public void ExactEquals_右值是Raw_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<RepeatProbe>()
                        .Where(x => Sql.Func.ExactEquals(x.Code, Sql.Raw<string>("RANDOM()")))
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void ExactEquals_普通实参照常渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<RepeatProbe>()
                    .Where(x => Sql.Func.ExactEquals(x.Code, "abc"))
                    .ToRendered().Sql;

                // 右侧是参数化的（不会出现字面量），所以只断言「渲染成功且是相等比较」。
                Assert.False(string.IsNullOrEmpty(sql));
                Assert.Contains("=", sql);
            }
        }

        // ───────────────────────── Reverse（D363） ─────────────────────────

        /// <summary>
        /// <b>实参是 <c>Sql.Raw</c> ⇒ 构建期否决</b>：Oracle 的 <c>LISTAGG</c> 展开、
        /// SQLite 的递归展开都会把实参写两次以上（量长度 + 逐字符取），
        /// SQLite 的递归成员还会<b>每行再求值</b> —— 与 <c>ExactEquals</c> 同一判据。
        /// </summary>
        [Fact]
        public void Reverse_实参是Raw_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<RepeatProbe>()
                        .Select(x => new { V = Sql.Func.Reverse(Sql.Raw<string>("RANDOM()")) })
                        .ToRendered();
                });

                Assert.Contains("Sql.Func.Reverse", ex.Message);
                Assert.Contains("两次", ex.Message);
                Assert.Contains("出路", ex.Message);
            }
        }

        /// <summary>列作实参 ⇒ 照常渲染（不能图省事把整个函数禁掉）。</summary>
        [Fact]
        public void Reverse_普通实参照常渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<RepeatProbe>()
                    .Select(x => new { V = Sql.Func.Reverse(x.Code) })
                    .ToRendered().Sql;

                Assert.Contains("REVERSE(", sql);
            }
        }
    }
}
